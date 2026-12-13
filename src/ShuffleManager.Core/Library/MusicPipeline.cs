using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ShuffleManager.Core.Media;

namespace ShuffleManager.Core.Library
{
    public sealed class PreparedFile : IDisposable
    {
        public string Path { get; set; }
        public TrackInfo Info { get; set; }
        public bool IsTemporary { get; set; }
        public bool Converted { get; set; }
        public void Dispose()
        {
            if (IsTemporary) try { File.Delete(Path); } catch { }
        }
    }

    /// <summary>
    /// The paths music takes: PC file → (convert) → iPod, YouTube → PC file, iPod → PC file.
    /// Tags are carried across every step with TagLib#.
    /// </summary>
    public sealed class MusicPipeline
    {
        public ToolManager Tools { get; }
        public string WorkDir { get; }

        public MusicPipeline(ToolManager tools, string workDir = null)
        {
            Tools = tools;
            WorkDir = workDir ?? Path.Combine(Path.GetTempPath(), "ShuffleManager");
        }

        /// <summary>Expands dropped files and folders (recursively) into the audio files we can handle, sorted by path.</summary>
        public static List<string> ExpandSources(IEnumerable<string> paths, List<string> skipped = null)
        {
            var result = new List<string>();
            foreach (var p in paths)
            {
                if (Directory.Exists(p))
                {
                    IEnumerable<string> files;
                    try { files = Directory.EnumerateFiles(p, "*", SearchOption.AllDirectories).ToList(); }
                    catch (Exception) { skipped?.Add(p); continue; }
                    foreach (var f in files.OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
                    {
                        if (System.IO.Path.GetFileName(f).StartsWith(".")) continue;
                        if (AudioFormats.IsSupportedInput(f)) result.Add(f);
                        else if (!IsIgnorable(f)) skipped?.Add(f);
                    }
                }
                else if (File.Exists(p))
                {
                    if (AudioFormats.IsSupportedInput(p)) result.Add(p);
                    else skipped?.Add(p);
                }
            }
            return result.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }

        private static bool IsIgnorable(string f)
        {
            var e = System.IO.Path.GetExtension(f).ToLowerInvariant();
            return e == ".jpg" || e == ".jpeg" || e == ".png" || e == ".txt" || e == ".nfo" || e == ".cue" || e == ".log" || e == ".m3u" || e == ".m3u8" || e == ".ini" || e == ".db" || e == ".sfv" || e == ".pdf";
        }

        /// <summary>True if the file must be converted before the shuffle can play it.</summary>
        public static bool NeedsConversion(string path, TrackInfo info)
        {
            if (!AudioFormats.IsDevicePlayableExtension(path)) return true;
            var codec = (info?.Codec ?? "").ToLowerInvariant();
            if (codec.Contains("alac") || codec.Contains("lossless")) return true; // Apple Lossless in .m4a
            var ext = System.IO.Path.GetExtension(path).ToLowerInvariant();
            if (ext == ".wav" && codec.Length > 0 && !codec.Contains("pcm")) return true;
            return false;
        }

        /// <summary>Returns a file the shuffle can play, converting to AAC (with tags and cover) when needed.</summary>
        public async Task<PreparedFile> PrepareForDeviceAsync(string source, IProgress<(string stage, double fraction)> progress, CancellationToken ct)
        {
            var info = TagService.Read(source, includeCover: false);
            if (!NeedsConversion(source, info)) return new PreparedFile { Path = source, Info = info };

            var ffmpegPath = await Tools.EnsureFfmpegAsync(progress, ct).ConfigureAwait(false);
            Directory.CreateDirectory(WorkDir);
            var tmp = System.IO.Path.Combine(WorkDir, Guid.NewGuid().ToString("N") + ".m4a");
            var ff = new Ffmpeg(ffmpegPath);
            var p = new Progress<double>(f => progress?.Report(("Converting to AAC", f)));
            try
            {
                await ff.ToAacAsync(source, tmp, info.Duration, p, ct).ConfigureAwait(false);
                TagService.Copy(source, tmp);
            }
            catch
            {
                try { File.Delete(tmp); } catch { }
                throw;
            }
            var outInfo = TagService.Read(tmp);
            if (string.IsNullOrWhiteSpace(info.Title)) outInfo.Title = System.IO.Path.GetFileNameWithoutExtension(source);
            return new PreparedFile { Path = tmp, Info = outInfo, IsTemporary = true, Converted = true };
        }

        /// <summary>
        /// Downloads a YouTube video's audio, converts it to an AAC .m4a the shuffle plays, writes the
        /// given tags (and cover from <paramref name="coverUrl"/>, cropped square) and saves it as
        /// <paramref name="destinationWithoutExt"/>.m4a. Returns the saved path.
        /// </summary>
        public async Task<string> DownloadToFileAsync(string url, TrackInfo tags, string coverUrl, string destinationWithoutExt,
            IProgress<(string stage, double fraction)> progress, CancellationToken ct)
        {
            var yt = await Tools.EnsureYtDlpAsync(progress, ct).ConfigureAwait(false);
            var ffPath = await Tools.EnsureFfmpegAsync(progress, ct).ConfigureAwait(false);
            var ff = new Ffmpeg(ffPath);
            var job = System.IO.Path.Combine(WorkDir, "yt-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(job);
            try
            {
                var client = new YouTubeClient(yt);
                var raw = await client.DownloadAudioAsync(url, job, new Progress<double>(f => progress?.Report(("Downloading", f))), ct).ConfigureAwait(false);
                var m4a = System.IO.Path.Combine(job, "audio.m4a");
                var conv = new Progress<double>(f => progress?.Report(("Converting", f)));
                if (System.IO.Path.GetExtension(raw).Equals(".m4a", StringComparison.OrdinalIgnoreCase))
                    await ff.RemuxAacAsync(raw, m4a, tags.Duration, conv, ct).ConfigureAwait(false);
                else
                    await ff.ToAacAsync(raw, m4a, tags.Duration, conv, ct).ConfigureAwait(false);

                var info = tags.Clone();
                if (info.Cover == null && !string.IsNullOrEmpty(coverUrl))
                    info.Cover = await FetchSquareCoverAsync(ff, coverUrl, job, ct).ConfigureAwait(false);
                if (info.Cover != null) info.CoverMime = TagService.GuessMime(info.Cover);
                progress?.Report(("Writing tags", 1));
                TagService.Write(m4a, info);

                var dest = FileNaming.Unique(destinationWithoutExt + ".m4a");
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(dest));
                File.Copy(m4a, dest, false);
                return dest;
            }
            finally
            {
                try { Directory.Delete(job, true); } catch { }
            }
        }

        /// <summary>
        /// Downloads a long video's audio once and writes it as speech-friendly .m4b file(s) into
        /// <paramref name="folder"/>: one file, one per chapter, or fixed-length parts. Each part is
        /// tagged (title, channel as artist, numbered as tracks, cover from the thumbnail).
        /// Returns the saved files in order.
        /// </summary>
        public async Task<List<string>> DownloadLongAudioAsync(YouTubeInfo video, TrackInfo wholeTags, LongAudioOptions options, string folder,
            IProgress<(string stage, double fraction)> progress, CancellationToken ct)
        {
            options = options ?? new LongAudioOptions();
            var yt = await Tools.EnsureYtDlpAsync(progress, ct).ConfigureAwait(false);
            var ffPath = await Tools.EnsureFfmpegAsync(progress, ct).ConfigureAwait(false);
            var ff = new Ffmpeg(ffPath);
            var job = System.IO.Path.Combine(WorkDir, "long-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(job);
            try
            {
                var client = new YouTubeClient(yt);
                var raw = await client.DownloadAudioAsync(video.Url ?? ("https://www.youtube.com/watch?v=" + video.Id), job,
                    new Progress<double>(f => progress?.Report(("Downloading", f))), ct).ConfigureAwait(false);

                byte[] cover = wholeTags.Cover;
                if (cover == null && !string.IsNullOrEmpty(video.ThumbnailUrl))
                    cover = await FetchSquareCoverAsync(ff, video.ThumbnailUrl, job, ct).ConfigureAwait(false);

                var duration = video.Duration > TimeSpan.Zero ? video.Duration : wholeTags.Duration;
                var parts = LongAudio.PlanParts(duration, video.Chapters.Select(c => new YouTubeChapter { Title = c.Title, Start = c.Start, End = c.End }).ToList(), options);
                Directory.CreateDirectory(folder);
                var saved = new List<string>();
                for (int i = 0; i < parts.Count; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    var part = parts[i];
                    var tmp = System.IO.Path.Combine(job, "part" + i + ".m4b");
                    int index = i;
                    var conv = new Progress<double>(f => progress?.Report((parts.Count > 1 ? "Converting part " + (index + 1) + " of " + parts.Count : "Converting", (index + f) / parts.Count)));
                    bool whole = parts.Count == 1;
                    await ff.ToSpeechAacAsync(raw, tmp, options.Kbps, whole ? (TimeSpan?)null : part.Start, whole ? (TimeSpan?)null : part.End, duration, conv, ct).ConfigureAwait(false);
                    var tags = LongAudio.PartTags(wholeTags, part, parts.Count);
                    if (cover != null) { tags.Cover = cover; tags.CoverMime = TagService.GuessMime(cover); }
                    TagService.Write(tmp, tags);
                    var dest = FileNaming.Unique(System.IO.Path.Combine(folder, LongAudio.FileNameFor(wholeTags, part, parts.Count)));
                    File.Copy(tmp, dest, false);
                    saved.Add(dest);
                }
                progress?.Report(("Saved", 1));
                return saved;
            }
            finally
            {
                try { Directory.Delete(job, true); } catch { }
            }
        }

        public async Task<byte[]> FetchSquareCoverAsync(Ffmpeg ff, string coverUrl, string workDir, CancellationToken ct)
        {
            try
            {
                var bytes = await YouTubeClient.DownloadBytesAsync(coverUrl, ct).ConfigureAwait(false);
                if (bytes == null || bytes.Length == 0) return null;
                Directory.CreateDirectory(workDir);
                var src = System.IO.Path.Combine(workDir, "cover-src");
                var dst = System.IO.Path.Combine(workDir, "cover.jpg");
                File.WriteAllBytes(src, bytes);
                await ff.SquareCoverAsync(src, dst, 600, ct).ConfigureAwait(false);
                return File.ReadAllBytes(dst);
            }
            catch (OperationCanceledException) { throw; }
            catch { return null; }
        }

        /// <summary>
        /// Copies songs off the iPod into <paramref name="folder"/>, named by <paramref name="pattern"/>
        /// (default "{Artist} - {Title}"). Files are byte-identical copies, so all tags and art come along.
        /// </summary>
        public static List<string> CopyToPc(IList<LibrarySong> songs, string folder, string pattern, IProgress<(int index, int total, string name, double fraction)> progress, CancellationToken ct)
        {
            pattern = string.IsNullOrWhiteSpace(pattern) ? "{Artist} - {Title}" : pattern;
            var written = new List<string>();
            for (int i = 0; i < songs.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                var s = songs[i];
                if (s.Missing || !File.Exists(s.LocalPath)) continue;
                var rel = FileNaming.Expand(pattern, s.Info, s.LocalPath) + System.IO.Path.GetExtension(s.LocalPath).ToLowerInvariant();
                var dest = FileNaming.Unique(System.IO.Path.Combine(folder, rel));
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(dest));
                int idx = i;
                DeviceLibrary.CopyWithProgress(s.LocalPath, dest, new Progress<double>(f => progress?.Report((idx, songs.Count, System.IO.Path.GetFileName(dest), f))), ct);
                written.Add(dest);
            }
            return written;
        }
    }
}
