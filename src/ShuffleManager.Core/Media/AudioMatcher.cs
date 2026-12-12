using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace ShuffleManager.Core.Media
{
    public enum MatchQuality { None, Check, Good }

    /// <summary>Picks the YouTube result that best fits a known track (title, artist, length).</summary>
    public static class AudioMatcher
    {
        public static (SearchEntry entry, MatchQuality quality) Best(IEnumerable<SearchEntry> results, string artist, string title, TimeSpan length)
        {
            SearchEntry best = null;
            double bestScore = double.MinValue;
            foreach (var r in results)
            {
                double s = Score(r, artist, title, length);
                if (s > bestScore) { bestScore = s; best = r; }
            }
            if (best == null) return (null, MatchQuality.None);
            bool titleOk = Contains(Normalize(best.Title), Normalize(title));
            bool lengthOk = length <= TimeSpan.Zero || best.Duration <= TimeSpan.Zero || Math.Abs((best.Duration - length).TotalSeconds) <= 6;
            return (best, titleOk && lengthOk ? MatchQuality.Good : MatchQuality.Check);
        }

        internal static double Score(SearchEntry r, string artist, string title, TimeSpan length)
        {
            double s = 0;
            var nt = Normalize(r.Title);
            if (Contains(nt, Normalize(title))) s += 50;
            if (r.IsTopicChannel) s += 25; // official "Artist - Topic" audio
            var ch = Normalize(YouTubeTitleParser.CleanChannel(r.Channel) ?? "");
            var na = Normalize(artist);
            if (na.Length > 0 && (Contains(ch, na) || Contains(nt, na))) s += 20;
            if (length > TimeSpan.Zero && r.Duration > TimeSpan.Zero)
            {
                double diff = Math.Abs((r.Duration - length).TotalSeconds);
                s += diff <= 3 ? 30 : diff <= 8 ? 15 : diff <= 30 ? 0 : -30;
            }
            foreach (var bad in new[] { "live", "cover", "karaoke", "instrumental", "remix", "sped up", "slowed", "8d", "reaction", "nightcore" })
                if (nt.Contains(bad) && !Normalize(title).Contains(bad)) s -= 25;
            return s;
        }

        public static string Normalize(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            var d = s.Normalize(NormalizationForm.FormD);
            var sb = new StringBuilder();
            foreach (var c in d)
                if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark) sb.Append(char.ToLowerInvariant(c));
            var r = Regex.Replace(sb.ToString(), @"[^\p{L}\p{N}]+", " ").Trim();
            return r;
        }

        private static bool Contains(string hay, string needle) => needle.Length > 0 && (" " + hay + " ").Contains(" " + needle + " ");
    }
}
