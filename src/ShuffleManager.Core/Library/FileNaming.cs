using System;
using System.IO;
using System.Linq;
using System.Text;

namespace ShuffleManager.Core.Library
{
    /// <summary>Builds readable, Windows-safe file names for songs copied off the iPod or downloaded.</summary>
    public static class FileNaming
    {
        private static readonly char[] Invalid = Path.GetInvalidFileNameChars().Concat(new[] { '<', '>', ':', '"', '/', '\\', '|', '?', '*' }).Distinct().ToArray();
        private static readonly string[] Reserved = { "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9" };

        /// <summary>Removes characters Windows doesn't allow, trims dots/spaces, and caps length.</summary>
        public static string Sanitize(string name, int maxLength = 120)
        {
            if (string.IsNullOrWhiteSpace(name)) return "Unknown";
            var sb = new StringBuilder(name.Length);
            foreach (var c in name)
            {
                if (c < 32) continue;
                sb.Append(Array.IndexOf(Invalid, c) >= 0 ? (c == ':' || c == '/' || c == '\\' || c == '|' ? '-' : '_') : c);
            }
            var s = System.Text.RegularExpressions.Regex.Replace(sb.ToString(), @"\s+", " ").Trim().TrimEnd('.', ' ');
            if (s.Length > maxLength) s = s.Substring(0, maxLength).TrimEnd('.', ' ');
            if (s.Length == 0) s = "Unknown";
            if (Reserved.Contains(s.ToUpperInvariant())) s = "_" + s;
            return s;
        }

        /// <summary>"Artist - Title.ext"</summary>
        public static string ArtistTitle(TrackInfo info, string extension, string fallbackPath = null) =>
            Sanitize(info.DisplayArtist + " - " + info.DisplayTitle(fallbackPath)) + extension.ToLowerInvariant();

        /// <summary>
        /// Expands a pattern such as "{Artist}\{Album}\{##} {Title}" into a relative path (without extension).
        /// Tokens: {Artist} {AlbumArtist} {Album} {Title} {Genre} {Year} {#} {##} {Disc}
        /// </summary>
        public static string Expand(string pattern, TrackInfo info, string fallbackPath = null)
        {
            var albumArtist = string.IsNullOrWhiteSpace(info.AlbumArtist) ? info.DisplayArtist : info.AlbumArtist;
            var parts = pattern.Replace('/', '\\').Split('\\');
            for (int i = 0; i < parts.Length; i++)
            {
                var p = parts[i]
                    .Replace("{Artist}", info.DisplayArtist)
                    .Replace("{AlbumArtist}", albumArtist)
                    .Replace("{Album}", info.DisplayAlbum)
                    .Replace("{Title}", info.DisplayTitle(fallbackPath))
                    .Replace("{Genre}", info.DisplayGenre)
                    .Replace("{Year}", info.Year > 0 ? info.Year.ToString() : "")
                    .Replace("{##}", info.TrackNumber > 0 ? info.TrackNumber.ToString("00") : "")
                    .Replace("{#}", info.TrackNumber > 0 ? info.TrackNumber.ToString() : "")
                    .Replace("{Disc}", info.DiscNumber > 0 ? info.DiscNumber.ToString() : "");
                parts[i] = Sanitize(p.Trim(' ', '-'));
            }
            return string.Join(Path.DirectorySeparatorChar.ToString(), parts);
        }

        /// <summary>
        /// Guesses artist/title/track from a file name such as "01 - Artist - Title.flac" or "03. Title.mp3".
        /// Used only for files that have no tags.
        /// </summary>
        public static (string artist, string title, uint track) GuessFromFileName(string path)
        {
            var name = Path.GetFileNameWithoutExtension(path) ?? "";
            name = name.Replace('_', ' ').Trim();
            uint track = 0;
            var m = System.Text.RegularExpressions.Regex.Match(name, @"^(\d{1,3})(?:\s*[-.)]\s*|\s+)(.+)$");
            if (m.Success && m.Groups[2].Value.Trim().Length > 0)
            {
                track = uint.Parse(m.Groups[1].Value);
                name = m.Groups[2].Value.Trim();
            }
            var parts = System.Text.RegularExpressions.Regex.Split(name, @"\s+[-–—]\s+");
            if (parts.Length >= 2)
                return (parts[0].Trim(), string.Join(" - ", parts.Skip(1)).Trim(), track);
            return (null, name, track);
        }

        /// <summary>Returns <paramref name="path"/>, or "name (2).ext", "name (3).ext"... if it exists.</summary>
        public static string Unique(string path, Func<string, bool> exists = null)
        {
            exists = exists ?? File.Exists;
            if (!exists(path)) return path;
            var dir = Path.GetDirectoryName(path) ?? "";
            var name = Path.GetFileNameWithoutExtension(path);
            var ext = Path.GetExtension(path);
            for (int i = 2; ; i++)
            {
                var p = Path.Combine(dir, name + " (" + i + ")" + ext);
                if (!exists(p)) return p;
            }
        }
    }
}
