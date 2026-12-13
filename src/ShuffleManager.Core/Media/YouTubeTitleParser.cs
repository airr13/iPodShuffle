using System;
using System.Text.RegularExpressions;

namespace ShuffleManager.Core.Media
{
    /// <summary>Turns a video title like "Artist - Song (Official Video) [4K]" into artist and title.</summary>
    public static class YouTubeTitleParser
    {
        private static readonly Regex Noise = new Regex(
            @"\s*[\(\[\{【][^\)\]\}】]*\b(official|video|audio|lyrics?|lyric video|visuali[sz]er|hd|hq|4k|8k|mv|m/v|music video|full song|clip officiel|videoclip|explicit|color coded|audio only|live session)\b[^\)\]\}】]*[\)\]\}】]",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex TrailingNoise = new Regex(
            @"\s*[\|│]\s*(official|lyrics?|video|audio|4k|hd).*$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex Separator = new Regex(@"\s+[-–—~]\s+|\s*[-–—]\s+|\s+[-–—]\s*", RegexOptions.Compiled);

        public sealed class Result
        {
            public string Artist { get; set; }
            public string Title { get; set; }
            public bool Removed { get; set; }
        }

        /// <param name="videoTitle">The video's title.</param>
        /// <param name="channel">Uploader/channel name, used when the title has no "Artist - " part.</param>
        /// <param name="metaArtist">yt-dlp's artist field (YouTube Music metadata), preferred when present.</param>
        /// <param name="metaTrack">yt-dlp's track field, preferred when present.</param>
        public static Result Parse(string videoTitle, string channel = null, string metaArtist = null, string metaTrack = null)
        {
            var r = new Result();
            if (!string.IsNullOrWhiteSpace(metaArtist) && !string.IsNullOrWhiteSpace(metaTrack))
            {
                r.Artist = metaArtist.Trim();
                r.Title = metaTrack.Trim();
                return r;
            }

            var t = (videoTitle ?? "").Trim();
            var cleaned = Noise.Replace(t, "");
            cleaned = TrailingNoise.Replace(cleaned, "");
            cleaned = Regex.Replace(cleaned, @"\s{2,}", " ").Trim().Trim('-', '–', '—', ' ');
            r.Removed = cleaned.Length != t.Length;

            var m = Separator.Match(cleaned);
            if (m.Success && m.Index > 0 && m.Index + m.Length < cleaned.Length)
            {
                r.Artist = cleaned.Substring(0, m.Index).Trim().Trim('"', '\'');
                r.Title = cleaned.Substring(m.Index + m.Length).Trim().Trim('"', '\'');
            }
            else
            {
                r.Title = cleaned.Trim('"', '\'');
                r.Artist = CleanChannel(metaArtist ?? channel);
            }
            if (!string.IsNullOrWhiteSpace(metaTrack)) r.Title = metaTrack.Trim();
            return r;
        }

        /// <summary>Removes "(Official Video)", "[4K]", "| Full Audio" style noise but keeps the rest of the title as is.</summary>
        public static string CleanTitle(string videoTitle)
        {
            var t = (videoTitle ?? "").Trim();
            var cleaned = Noise.Replace(t, "");
            cleaned = TrailingNoise.Replace(cleaned, "");
            cleaned = Regex.Replace(cleaned, @"\s{2,}", " ").Trim().Trim('-', '–', '—', ' ', '|');
            return cleaned.Length > 0 ? cleaned : t;
        }

        /// <summary>"Artist - Topic" / "ArtistVEVO" / "Artist Official" → "Artist".</summary>
        public static string CleanChannel(string channel)
        {
            if (string.IsNullOrWhiteSpace(channel)) return null;
            var c = channel.Trim();
            c = Regex.Replace(c, @"\s*-\s*Topic$", "", RegexOptions.IgnoreCase);
            c = Regex.Replace(c, @"VEVO$", "", RegexOptions.IgnoreCase);
            c = Regex.Replace(c, @"\s*(Official|Music|Official Channel|Official Music)$", "", RegexOptions.IgnoreCase);
            return c.Trim();
        }
    }
}
