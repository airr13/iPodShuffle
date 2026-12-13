using System;
using System.IO;

namespace ShuffleManager.Core.Database
{
    /// <summary>Audio container type as the shuffle firmware understands it.</summary>
    public enum ShuffleFileType
    {
        Mp3 = 1,
        Aac = 2,
        Wav = 4,
    }

    /// <summary>
    /// One track entry in iTunesSD. Holds only what the device database stores;
    /// the rich metadata (title, artist...) lives in the file's tags.
    /// </summary>
    public sealed class ShuffleTrack
    {
        /// <summary>Device path with forward slashes and a leading slash, e.g. "/iPod_Control/Music/F00/SM00001.mp3".</summary>
        public string IpodPath { get; set; }

        public ShuffleFileType FileType { get; set; } = ShuffleFileType.Mp3;

        /// <summary>Playback start offset in ms (0 = from the beginning).</summary>
        public int StartMs { get; set; }

        /// <summary>Playback stop offset in ms. 0 = play to the end. Gen 3/4 tools usually store the duration here.</summary>
        public int StopMs { get; set; }

        /// <summary>Volume adjustment, -100..+100 (0 = unchanged).</summary>
        public int Volume { get; set; }

        /// <summary>Included in shuffle mode. Audiobooks are normally excluded.</summary>
        public bool IncludeInShuffle { get; set; } = true;

        /// <summary>Remember playback position (audiobooks, podcasts).</summary>
        public bool Bookmarkable { get; set; }

        /// <summary>
        /// Audiobook-style track: remembers its position and stays out of shuffle (.m4b files are
        /// always treated this way). Such tracks are written after the music in iTunesSD.
        /// </summary>
        public bool IsAudiobook =>
            (Bookmarkable && !IncludeInShuffle) ||
            string.Equals(Path.GetExtension(IpodPath ?? ""), ".m4b", StringComparison.OrdinalIgnoreCase);

        /// <summary>Marks the track as an audiobook (resume position, not in shuffle) or as music.</summary>
        public void SetAudiobook(bool on)
        {
            Bookmarkable = on;
            IncludeInShuffle = !on;
        }

        public int TrackNumber { get; set; } = 1;
        public int DiscNumber { get; set; }
        public int AlbumId { get; set; }
        public int ArtistId { get; set; }

        /// <summary>8-byte id used by the 4th gen for VoiceOver file names. Never all zero for a track.</summary>
        public byte[] Dbid { get; set; } = new byte[8];

        /// <summary>Gen 3/4 only: raw 372-byte record as read from the device, used to keep unknown fields on rewrite.</summary>
        internal byte[] RawGen34 { get; set; }

        public static ShuffleFileType FileTypeFromExtension(string path)
        {
            switch (Path.GetExtension(path).ToLowerInvariant())
            {
                case ".m4a":
                case ".m4b":
                case ".m4p":
                case ".mp4":
                case ".aac":
                case ".aa":
                    return ShuffleFileType.Aac;
                case ".wav":
                    return ShuffleFileType.Wav;
                default:
                    return ShuffleFileType.Mp3;
            }
        }

        /// <summary>Converts a path relative to the device root ("iPod_Control\Music\F00\a.mp3") to the database form.</summary>
        public static string ToIpodPath(string relativePath)
        {
            var p = relativePath.Replace('\\', '/');
            if (!p.StartsWith("/", StringComparison.Ordinal)) p = "/" + p;
            return p;
        }

        /// <summary>Converts a database path back to a path under the given device root.</summary>
        public string ToLocalPath(string deviceRoot)
        {
            var rel = (IpodPath ?? string.Empty).Replace(':', '/').TrimStart('/').Replace('/', Path.DirectorySeparatorChar);
            return Path.Combine(deviceRoot, rel);
        }

        public override string ToString() => IpodPath;
    }
}
