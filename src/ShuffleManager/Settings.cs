using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace ShuffleManager
{
    /// <summary>Tiny key=value settings file in %APPDATA%\ShuffleManager\settings.ini.</summary>
    internal sealed class Settings
    {
        private static readonly string FilePath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ShuffleManager", "settings.ini");
        private readonly Dictionary<string, string> _v = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        public static Settings Load()
        {
            var s = new Settings();
            try
            {
                if (File.Exists(FilePath))
                    foreach (var line in File.ReadAllLines(FilePath, Encoding.UTF8))
                    {
                        int i = line.IndexOf('=');
                        if (i > 0) s._v[line.Substring(0, i).Trim()] = line.Substring(i + 1).Trim();
                    }
            }
            catch { }
            return s;
        }

        public void Save()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
                var sb = new StringBuilder();
                foreach (var kv in _v) sb.Append(kv.Key).Append('=').Append(kv.Value).AppendLine();
                File.WriteAllText(FilePath, sb.ToString(), new UTF8Encoding(false));
            }
            catch { }
        }

        private string Get(string k, string d) => _v.TryGetValue(k, out var v) && v.Length > 0 ? v : d;

        public string MusicFolder
        {
            get => Get("MusicFolder", Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyMusic), "Shuffle Manager"));
            set => _v["MusicFolder"] = value;
        }

        /// <summary>Where artist-search downloads go, relative to MusicFolder.</summary>
        public string DownloadPattern { get => Get("DownloadPattern", @"{AlbumArtist}\{Album}\{##} {Title}"); set => _v["DownloadPattern"] = value; }
        public string YouTubePattern { get => Get("YouTubePattern", @"YouTube\{Artist} - {Title}"); set => _v["YouTubePattern"] = value; }
        public string OffloadPattern { get => Get("OffloadPattern", "{Artist} - {Title}"); set => _v["OffloadPattern"] = value; }
        public string LastOffloadFolder { get => Get("LastOffloadFolder", Environment.GetFolderPath(Environment.SpecialFolder.MyMusic)); set => _v["LastOffloadFolder"] = value; }
        public bool LoadAfterDownload { get => Get("LoadAfterDownload", "1") == "1"; set => _v["LoadAfterDownload"] = value ? "1" : "0"; }
        public int AacBitrate { get => int.TryParse(Get("AacBitrate", "256"), out var b) ? b : 256; set => _v["AacBitrate"] = value.ToString(); }
    }
}
