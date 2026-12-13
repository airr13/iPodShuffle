using System;
using System.Collections.Generic;
using System.Linq;

namespace ShuffleManager.Core.Database
{
    public enum DbFormat
    {
        Unknown = 0,
        /// <summary>1st and 2nd generation: big-endian, 18-byte header, 558-byte entries.</summary>
        Gen12 = 12,
        /// <summary>3rd and 4th generation: little-endian "bdhs" database with playlists.</summary>
        Gen34 = 34,
    }

    public sealed class ShufflePlaylist
    {
        public string Name { get; set; }
        /// <summary>1 = master list, 2 = normal, 3 = podcasts, 4 = audiobooks.</summary>
        public int ListType { get; set; } = 2;
        public byte[] Dbid { get; set; } = new byte[8];
        /// <summary>Tracks by device path, so the list survives reordering of the master track list.</summary>
        public List<string> TrackPaths { get; } = new List<string>();
    }

    /// <summary>In-memory model of iTunesSD, independent of the on-disk format.</summary>
    public sealed class ShuffleDatabase
    {
        public DbFormat Format { get; set; }
        public List<ShuffleTrack> Tracks { get; } = new List<ShuffleTrack>();

        /// <summary>Extra (non-master) playlists. Only written for Gen 3/4.</summary>
        public List<ShufflePlaylist> Playlists { get; } = new List<ShufflePlaylist>();

        /// <summary>Gen 3/4: 0 = no limit.</summary>
        public byte MaxVolume { get; set; }
        public bool VoiceOverEnabled { get; set; }
        /// <summary>Gen 3/4: dbid of the master list. All zero = the iPod's built-in "All songs" voice.</summary>
        public byte[] MasterDbid { get; set; }
        /// <summary>The 64-byte bdhs header as read from the device (3rd/4th gen), reused on write.</summary>
        internal byte[] RawGen34Header { get; set; }

        public static DbFormat DetectFormat(byte[] data)
        {
            if (data == null || data.Length < 18) return DbFormat.Unknown;
            if (data[0] == (byte)'b' && data[1] == (byte)'d' && data[2] == (byte)'h' && data[3] == (byte)'s')
                return DbFormat.Gen34;
            // Gen 1/2: bytes 6..8 hold the header size 0x000012 (big-endian 24-bit).
            int headerSize = (data[6] << 16) | (data[7] << 8) | data[8];
            int count = (data[0] << 16) | (data[1] << 8) | data[2];
            if (headerSize == 0x12 && data.Length >= 18 + count * Gen12Database.EntrySize)
                return DbFormat.Gen12;
            return DbFormat.Unknown;
        }

        public static ShuffleDatabase Parse(byte[] data)
        {
            switch (DetectFormat(data))
            {
                case DbFormat.Gen12: return Gen12Database.Read(data);
                case DbFormat.Gen34: return Gen34Database.Read(data);
                default: throw new InvalidOperationException("The iPod's song database (iTunesSD) is in a format this app doesn't recognise.");
            }
        }

        public byte[] Serialize()
        {
            switch (Format)
            {
                case DbFormat.Gen12: return Gen12Database.Write(this);
                case DbFormat.Gen34: return Gen34Database.Write(this);
                default: throw new InvalidOperationException("Choose the iPod shuffle generation before writing the database.");
            }
        }

        /// <summary>Assigns album/artist ids from tag values, in the style of the reference script (index of first appearance).</summary>
        public static void AssignGroupIds(IList<ShuffleTrack> tracks, Func<ShuffleTrack, string> album, Func<ShuffleTrack, string> artist)
        {
            var albums = new List<string>();
            var artists = new List<string>();
            foreach (var t in tracks)
            {
                var al = album(t) ?? "Unknown";
                var ar = artist(t) ?? "Unknown";
                int ai = albums.IndexOf(al);
                if (ai < 0) { ai = albums.Count; albums.Add(al); }
                int ri = artists.IndexOf(ar);
                if (ri < 0) { ri = artists.Count; artists.Add(ar); }
                t.AlbumId = ai;
                t.ArtistId = ri;
            }
        }

        public ShuffleTrack FindByPath(string ipodPath) =>
            Tracks.FirstOrDefault(t => string.Equals(t.IpodPath, ipodPath, StringComparison.OrdinalIgnoreCase));
    }
}
