using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using ShuffleManager.Core.Library;
using ShuffleManager.Core.Util;

namespace ShuffleManager.Core.Media
{
    public sealed class YouTubeInfo
    {
        public string Id { get; set; }
        public string Url { get; set; }
        public string VideoTitle { get; set; }
        public string Channel { get; set; }
        public string MetaArtist { get; set; }
        public string MetaTrack { get; set; }
        public string MetaAlbum { get; set; }
        public uint Year { get; set; }
        public DateTime? UploadDate { get; set; }
        public TimeSpan Duration { get; set; }
        public string ThumbnailUrl { get; set; }
        public bool HasM4aAudio { get; set; }
        /// <summary>The video's chapters, if the uploader marked any.</summary>
        public List<YouTubeChapter> Chapters { get; } = new List<YouTubeChapter>();

        /// <summary>Pre-filled tags: artist/title split from the video title, channel as fallback.</summary>
        public TrackInfo SuggestTags()
        {
            var p = YouTubeTitleParser.Parse(VideoTitle, Channel, MetaArtist, MetaTrack);
            return new TrackInfo
            {
                Title = p.Title,
                Artist = p.Artist,
                AlbumArtist = p.Artist,
                Album = !string.IsNullOrWhiteSpace(MetaAlbum) ? MetaAlbum : (p.Title + " - Single"),
                Year = Year > 0 ? Year : (uint)(UploadDate?.Year ?? 0),
                TrackNumber = 1,
                TrackCount = string.IsNullOrWhiteSpace(MetaAlbum) ? 1u : 0u,
                Duration = Duration,
            };
        }
    }

    public sealed class YouTubeChapter
    {
        public string Title { get; set; }
        public TimeSpan Start { get; set; }
        public TimeSpan End { get; set; }
    }

    public sealed class SearchEntry
    {
        public string Id { get; set; }
        public string Url { get; set; }
        public string Title { get; set; }
        public string Channel { get; set; }
        public TimeSpan Duration { get; set; }
        public bool IsTopicChannel => Channel != null && Channel.EndsWith(" - Topic", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>yt-dlp wrapper: metadata, audio download and search.</summary>
    public sealed class YouTubeClient
    {
        private readonly string _ytDlp;
        public YouTubeClient(string ytDlpExe) { _ytDlp = ytDlpExe; }

        public async Task<YouTubeInfo> GetInfoAsync(string url, CancellationToken ct)
        {
            var res = await ProcessRunner.RunAsync(_ytDlp, new[] { "-J", "--no-playlist", "--no-warnings", "--encoding", "utf-8", url }, null, ct).ConfigureAwait(false);
            if (res.ExitCode != 0) throw new IOException(FriendlyError(res.StdErr));
            return ParseInfo(Json.Parse(res.StdOut.Trim()));
        }

        internal static YouTubeInfo ParseInfo(object j)
        {
            var info = new YouTubeInfo
            {
                Id = Json.Str(j, "id"),
                Url = Json.Str(j, "webpage_url") ?? Json.Str(j, "original_url"),
                VideoTitle = Json.Str(j, "title"),
                Channel = Json.Str(j, "channel") ?? Json.Str(j, "uploader"),
                MetaArtist = Json.Str(j, "artists.0") ?? Json.Str(j, "artist") ?? Json.Str(j, "creator"),
                MetaTrack = Json.Str(j, "track"),
                MetaAlbum = Json.Str(j, "album"),
                Year = (uint)(Json.Num(j, "release_year") ?? 0),
                Duration = TimeSpan.FromSeconds(Json.Num(j, "duration") ?? 0),
                ThumbnailUrl = Json.Str(j, "thumbnail"),
            };
            var ud = Json.Str(j, "upload_date");
            if (ud != null && DateTime.TryParseExact(ud, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)) info.UploadDate = d;
            info.HasM4aAudio = Json.Arr(j, "formats").Any(f => Json.Str(f, "ext") == "m4a" && Json.Str(f, "vcodec") == "none");
            foreach (var c in Json.Arr(j, "chapters"))
            {
                var start = Json.Num(c, "start_time") ?? 0;
                var end = Json.Num(c, "end_time") ?? 0;
                if (end <= start) continue;
                info.Chapters.Add(new YouTubeChapter { Title = (Json.Str(c, "title") ?? "").Trim(), Start = TimeSpan.FromSeconds(start), End = TimeSpan.FromSeconds(end) });
            }
            return info;
        }

        /// <summary>Downloads the best audio-only stream (M4A preferred). Returns the downloaded file path.</summary>
        public async Task<string> DownloadAudioAsync(string url, string workDir, IProgress<double> progress, CancellationToken ct)
        {
            Directory.CreateDirectory(workDir);
            string finalPath = null;
            var args = new List<string>
            {
                "-f", "bestaudio[ext=m4a]/bestaudio/best", "--no-playlist", "--no-warnings", "--encoding", "utf-8",
                "--no-part", "--no-mtime", "--newline", "--progress", "--no-simulate",
                "--progress-template", "download:[SMPROG] %(progress.downloaded_bytes)s %(progress.total_bytes,progress.total_bytes_estimate)s",
                "--print", "after_move:[SMFILE] %(filepath)s",
                "-o", Path.Combine(workDir, "%(id)s.%(ext)s"), url
            };
            var res = await ProcessRunner.RunAsync(_ytDlp, args, line =>
            {
                if (line.StartsWith("[SMPROG] ", StringComparison.Ordinal))
                {
                    var parts = line.Substring(9).Split(' ');
                    if (parts.Length == 2 && double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var done)
                        && double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var total) && total > 0)
                        progress?.Report(Math.Min(1.0, done / total));
                }
                else if (line.StartsWith("[SMFILE] ", StringComparison.Ordinal)) finalPath = line.Substring(9).Trim();
            }, ct).ConfigureAwait(false);
            if (res.ExitCode != 0) throw new IOException(FriendlyError(res.StdErr));
            if (finalPath == null || !File.Exists(finalPath))
                finalPath = Directory.GetFiles(workDir).OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault();
            if (finalPath == null) throw new IOException("The download finished but no audio file was found.");
            return finalPath;
        }

        /// <summary>
        /// Searches YouTube Music's "Songs" section (official audio uploads). Falls back to a plain
        /// YouTube search if that returns nothing.
        /// </summary>
        public async Task<List<SearchEntry>> SearchSongsAsync(string query, int limit, CancellationToken ct)
        {
            var url = "https://music.youtube.com/search?q=" + Uri.EscapeDataString(query) + "#songs";
            var list = await FlatAsync(url, limit, ct).ConfigureAwait(false);
            if (list.Count == 0) list = await FlatAsync("ytsearch" + limit + ":" + query, limit, ct).ConfigureAwait(false);
            return list;
        }

        private async Task<List<SearchEntry>> FlatAsync(string url, int limit, CancellationToken ct)
        {
            var res = await ProcessRunner.RunAsync(_ytDlp, new[] { "-J", "--flat-playlist", "--no-warnings", "--encoding", "utf-8", "--playlist-end", limit.ToString(), url }, null, ct).ConfigureAwait(false);
            if (res.ExitCode != 0 || string.IsNullOrWhiteSpace(res.StdOut)) return new List<SearchEntry>();
            return ParseFlat(Json.Parse(res.StdOut.Trim()));
        }

        internal static List<SearchEntry> ParseFlat(object j)
        {
            var list = new List<SearchEntry>();
            foreach (var e in Json.Arr(j, "entries"))
            {
                var id = Json.Str(e, "id");
                if (string.IsNullOrEmpty(id)) continue;
                list.Add(new SearchEntry
                {
                    Id = id,
                    Url = Json.Str(e, "url") ?? ("https://www.youtube.com/watch?v=" + id),
                    Title = Json.Str(e, "title"),
                    Channel = Json.Str(e, "channel") ?? Json.Str(e, "uploader"),
                    Duration = TimeSpan.FromSeconds(Json.Num(e, "duration") ?? 0),
                });
            }
            return list;
        }

        public static async Task<byte[]> DownloadBytesAsync(string url, CancellationToken ct)
        {
            using (var http = Http.Create())
            using (var resp = await http.GetAsync(url, ct).ConfigureAwait(false))
            {
                if (!resp.IsSuccessStatusCode) return null;
                return await resp.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
            }
        }

        public static string FriendlyError(string stderr)
        {
            var e = stderr ?? "";
            if (e.Contains("Video unavailable")) return "That video is unavailable (removed, private or blocked in your country).";
            if (e.Contains("Sign in to confirm your age")) return "YouTube requires sign-in to confirm age for this video, so it can't be downloaded here.";
            if (e.Contains("Unsupported URL")) return "That link isn't a video link yt-dlp understands.";
            if (e.Contains("getaddrinfo") || e.Contains("Unable to download webpage")) return "Couldn't reach YouTube. Check your internet connection.";
            var last = e.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).LastOrDefault(l => l.Contains("ERROR")) ?? e.Trim();
            return "yt-dlp failed: " + last.Replace("ERROR: ", "");
        }
    }
}
