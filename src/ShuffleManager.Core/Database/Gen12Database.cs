using System;
using System.IO;
using System.Text;

namespace ShuffleManager.Core.Database
{
    /// <summary>
    /// iTunesSD for the 1st and 2nd generation shuffle.
    /// Layout (all integers big-endian 24-bit):
    ///   header (18 bytes): count, 0x010800, header size 0x12, 9 zero bytes
    ///   entry (558 bytes): 0x00022E, 0x5AA501, start (256 ms units), 0, 0, stop (256 ms units), 0, 0,
    ///                      volume (+100 offset), file type, 0x000200, filename (261 UTF-16LE chars),
    ///                      shuffle flag, bookmark flag, 0
    /// Matches libgpod's itdb_shuffle writer.
    /// </summary>
    public static class Gen12Database
    {
        public const int HeaderSize = 18;
        public const int EntrySize = 558;
        public const int FilenameBytes = 522;

        public static ShuffleDatabase Read(byte[] data)
        {
            if (data.Length < HeaderSize) throw new InvalidDataException("iTunesSD is too short.");
            int count = Get24(data, 0);
            int headerSize = Get24(data, 6);
            if (headerSize != HeaderSize) throw new InvalidDataException("Unexpected iTunesSD header size " + headerSize + ".");
            if (data.Length < HeaderSize + count * EntrySize) throw new InvalidDataException("iTunesSD is truncated.");

            var db = new ShuffleDatabase { Format = DbFormat.Gen12 };
            for (int i = 0; i < count; i++)
            {
                int o = HeaderSize + i * EntrySize;
                int start = Get24(data, o + 6);
                int stop = Get24(data, o + 15);
                int volume = Get24(data, o + 24) - 100;
                int type = Get24(data, o + 27);
                string name = Encoding.Unicode.GetString(data, o + 33, FilenameBytes);
                int nul = name.IndexOf('\0');
                if (nul >= 0) name = name.Substring(0, nul);
                db.Tracks.Add(new ShuffleTrack
                {
                    IpodPath = ShuffleTrack.ToIpodPath(name),
                    StartMs = start * 256,
                    StopMs = stop * 256,
                    Volume = volume,
                    FileType = Enum.IsDefined(typeof(ShuffleFileType), type) ? (ShuffleFileType)type : ShuffleTrack.FileTypeFromExtension(name),
                    IncludeInShuffle = data[o + 555] != 0,
                    Bookmarkable = data[o + 556] != 0,
                });
            }
            return db;
        }

        public static byte[] Write(ShuffleDatabase db)
        {
            if (db.Tracks.Count > 0xFFFFFF) throw new InvalidOperationException("Too many tracks.");
            var buf = new byte[HeaderSize + db.Tracks.Count * EntrySize];
            Put24(buf, 0, db.Tracks.Count);
            Put24(buf, 3, 0x010800);
            Put24(buf, 6, HeaderSize);
            for (int i = 0; i < db.Tracks.Count; i++)
            {
                var t = db.Tracks[i];
                int o = HeaderSize + i * EntrySize;
                Put24(buf, o + 0, EntrySize);
                Put24(buf, o + 3, 0x5AA501);
                Put24(buf, o + 6, Math.Max(0, t.StartMs) / 256);
                Put24(buf, o + 15, Math.Max(0, t.StopMs) / 256);
                Put24(buf, o + 24, Clamp(t.Volume, -100, 100) + 100);
                Put24(buf, o + 27, (int)t.FileType);
                Put24(buf, o + 30, 0x000200);
                var path = t.IpodPath ?? throw new InvalidOperationException("Track without a path.");
                var nameBytes = Encoding.Unicode.GetBytes(path);
                if (nameBytes.Length > FilenameBytes - 2) throw new InvalidOperationException("Path too long for the iPod database: " + path);
                Buffer.BlockCopy(nameBytes, 0, buf, o + 33, nameBytes.Length);
                buf[o + 555] = (byte)(t.IncludeInShuffle ? 1 : 0);
                buf[o + 556] = (byte)(t.Bookmarkable ? 1 : 0);
                buf[o + 557] = 0;
            }
            return buf;
        }

        private static int Clamp(int v, int lo, int hi) => v < lo ? lo : v > hi ? hi : v;

        internal static int Get24(byte[] b, int o) => (b[o] << 16) | (b[o + 1] << 8) | b[o + 2];

        internal static void Put24(byte[] b, int o, int v)
        {
            b[o] = (byte)((v >> 16) & 0xFF);
            b[o + 1] = (byte)((v >> 8) & 0xFF);
            b[o + 2] = (byte)(v & 0xFF);
        }
    }
}
