using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace ShuffleManager.Core.Database
{
    /// <summary>
    /// iTunesSD for the 3rd and 4th generation shuffle (little-endian).
    /// Structure follows nims11/IPod-Shuffle-4g:
    ///   bdhs header (64) | hths track header (20 + 4n offsets) | n x rths (372) |
    ///   hphs playlist header (20 + 4p offsets) | p x lphs (44 + 4k track indices)
    /// The first playlist is always the master list (type 1) containing every track.
    /// </summary>
    public static class Gen34Database
    {
        public const int DbHeaderSize = 64;
        public const int TrackRecordSize = 0x174; // 372
        public const int PlaylistHeaderSize = 0x14;
        public const int PlaylistRecordHeaderSize = 44;

        // rths field offsets
        private const int T_Start = 8, T_Stop = 12, T_Volume = 16, T_Type = 20, T_Name = 24, T_NameLen = 256,
            T_Bookmark = 280, T_DontSkip = 284, T_Remember = 285, T_UninterruptedAlbum = 286,
            T_Pregap = 288, T_Postgap = 292, T_AlbumId = 312, T_Track = 316, T_Disc = 318, T_Dbid = 328, T_ArtistId = 336;

        public static ShuffleDatabase Read(byte[] d)
        {
            Expect(d, 0, "bdhs");
            var db = new ShuffleDatabase { Format = DbFormat.Gen34 };
            int trackCount = I32(d, 12);
            db.MaxVolume = d[28];
            db.VoiceOverEnabled = d[29] != 0;
            int thOff = I32(d, 36);
            int phOff = I32(d, 40);

            // Keep the header iTunes wrote so a rewrite changes only the fields we own.
            db.RawGen34Header = new byte[DbHeaderSize];
            Buffer.BlockCopy(d, 0, db.RawGen34Header, 0, Math.Min(DbHeaderSize, d.Length));

            Expect(d, thOff, "hths");
            int n = I32(d, thOff + 8);
            if (n != trackCount) trackCount = Math.Min(n, trackCount);
            int thTable = OffsetTable(d, thOff, n, 20);
            for (int i = 0; i < n; i++)
            {
                int o = I32(d, thTable + i * 4);
                Expect(d, o, "rths");
                var raw = new byte[TrackRecordSize];
                Buffer.BlockCopy(d, o, raw, 0, TrackRecordSize);
                string name = Encoding.UTF8.GetString(raw, T_Name, T_NameLen);
                int nul = name.IndexOf('\0');
                if (nul >= 0) name = name.Substring(0, nul);
                int type = I32(raw, T_Type);
                var dbid = new byte[8];
                Buffer.BlockCopy(raw, T_Dbid, dbid, 0, 8);
                db.Tracks.Add(new ShuffleTrack
                {
                    IpodPath = ShuffleTrack.ToIpodPath(name),
                    StartMs = I32(raw, T_Start),
                    StopMs = I32(raw, T_Stop),
                    Volume = I32(raw, T_Volume),
                    FileType = Enum.IsDefined(typeof(ShuffleFileType), type) ? (ShuffleFileType)type : ShuffleTrack.FileTypeFromExtension(name),
                    Bookmarkable = raw[T_Remember] != 0,
                    IncludeInShuffle = raw[T_DontSkip] != 0,
                    AlbumId = I32(raw, T_AlbumId),
                    ArtistId = I32(raw, T_ArtistId),
                    TrackNumber = U16(raw, T_Track),
                    DiscNumber = U16(raw, T_Disc),
                    Dbid = dbid,
                    RawGen34 = raw,
                });
            }

            if (phOff > 0 && phOff + PlaylistHeaderSize <= d.Length)
            {
                Expect(d, phOff, "hphs");
                int p = I32(d, phOff + 8);
                int phTable = OffsetTable(d, phOff, p, PlaylistHeaderSize);
                for (int i = 0; i < p; i++)
                {
                    int o = I32(d, phTable + i * 4);
                    Expect(d, o, "lphs");
                    int songs = I32(d, o + 8);
                    int type = I32(d, o + 24);
                    if (type == 1)
                    {
                        // The master list is rebuilt from the track list; keep its dbid (its voice clip).
                        db.MasterDbid = new byte[8];
                        Buffer.BlockCopy(d, o + 16, db.MasterDbid, 0, 8);
                        continue;
                    }
                    var pl = new ShufflePlaylist { ListType = type };
                    Buffer.BlockCopy(d, o + 16, pl.Dbid, 0, 8);
                    for (int k = 0; k < songs; k++)
                    {
                        int idx = I32(d, o + PlaylistRecordHeaderSize + k * 4);
                        if (idx >= 0 && idx < db.Tracks.Count) pl.TrackPaths.Add(db.Tracks[idx].IpodPath);
                    }
                    db.Playlists.Add(pl);
                }
            }
            return db;
        }

        /// <summary>
        /// Where a header's offset table starts. The table always sits at the end of the
        /// header, so it is found from the header's own length: the reference tool writes a
        /// 20-byte hphs, while iTunes writes a 72-byte one. Falls back to the short layout
        /// if the length field looks wrong.
        /// </summary>
        internal static int OffsetTable(byte[] d, int headerOffset, int count, int minHeader)
        {
            int len = I32(d, headerOffset + 4);
            int table = headerOffset + len - 4 * count;
            if (len >= minHeader + 4 * count && table + 4 * count <= d.Length) return table;
            return headerOffset + minHeader;
        }

        public static byte[] Write(ShuffleDatabase db)
        {
            // Music first, then audiobooks: the header and each playlist store how many entries
            // are "non audiobook/podcast", and the firmware treats the rest as spoken word.
            var tracks = db.Tracks.Where(t => !t.IsAudiobook).Concat(db.Tracks.Where(t => t.IsAudiobook)).ToList();
            int musicCount = tracks.Count(t => !t.IsAudiobook);
            using (var ms = new MemoryStream())
            {
                // --- database header (patched at the end) ---
                ms.Write(new byte[DbHeaderSize], 0, DbHeaderSize);

                // --- track header ---
                int thOff = (int)ms.Position;
                int thLen = 20 + tracks.Count * 4;
                var th = new byte[thLen];
                Ascii(th, 0, "hths");
                W32(th, 4, thLen);
                W32(th, 8, tracks.Count);
                for (int i = 0; i < tracks.Count; i++)
                    W32(th, 20 + i * 4, thOff + thLen + i * TrackRecordSize);
                ms.Write(th, 0, th.Length);

                var index = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < tracks.Count; i++)
                {
                    var rec = BuildTrack(tracks[i]);
                    ms.Write(rec, 0, rec.Length);
                    if (!index.ContainsKey(tracks[i].IpodPath)) index[tracks[i].IpodPath] = i;
                }

                // --- playlists: master first, then the extra lists that still have tracks ---
                // Master first, then normal lists, audiobook lists, and podcasts last (the firmware assumes that).
                var lists = new List<byte[]>();
                var types = new List<int>();
                var all = new List<int>();
                for (int i = 0; i < tracks.Count; i++) all.Add(i);
                lists.Add(BuildPlaylist(1, db.MasterDbid ?? new byte[8], all, tracks));
                types.Add(1);
                foreach (var pl in db.Playlists.OrderBy(p => p.ListType == 4 ? 1 : p.ListType == 3 ? 2 : 0))
                {
                    var idx = new List<int>();
                    foreach (var p in pl.TrackPaths)
                        if (index.TryGetValue(p, out int k) && !idx.Contains(k)) idx.Add(k);
                    if (idx.Count == 0) continue;
                    if (IsZero(pl.Dbid)) pl.Dbid = Md5Prefix("playlist:" + (pl.Name ?? "Playlist"));
                    int type = pl.ListType == 1 ? 2 : pl.ListType;
                    lists.Add(BuildPlaylist(type, pl.Dbid, idx, tracks));
                    types.Add(type);
                }

                int phOff = (int)ms.Position;
                int phLen = PlaylistHeaderSize + lists.Count * 4;
                var ph = new byte[phLen];
                Ascii(ph, 0, "hphs");
                W32(ph, 4, phLen);
                W32(ph, 8, lists.Count);
                // Counts by kind; 0xFFFF when no list of that kind exists (as the reference tool writes it).
                W16(ph, 12, types.Any(t => t == 3) ? types.Count(t => t != 3) : 0xFFFF); // non-podcast lists
                W16(ph, 14, 1);                                                           // master lists
                W16(ph, 16, types.Any(t => t == 4) ? types.Count(t => t != 4) : 0xFFFF); // non-audiobook lists
                int off = phOff + phLen;
                for (int i = 0; i < lists.Count; i++)
                {
                    W32(ph, PlaylistHeaderSize + i * 4, off);
                    off += lists[i].Length;
                }
                ms.Write(ph, 0, ph.Length);
                foreach (var l in lists) ms.Write(l, 0, l.Length);

                var buf = ms.ToArray();
                var hdr = db.RawGen34Header;
                if (hdr != null && hdr.Length == DbHeaderSize && hdr[0] == (byte)'b')
                    Buffer.BlockCopy(hdr, 0, buf, 0, DbHeaderSize); // keeps iTunes' version and unknown fields
                else
                    W32(buf, 4, 0x02000003);
                Ascii(buf, 0, "bdhs");
                W32(buf, 8, DbHeaderSize);
                W32(buf, 12, tracks.Count);
                W32(buf, 16, lists.Count);
                buf[28] = db.MaxVolume;
                buf[29] = (byte)(db.VoiceOverEnabled ? 1 : 0);
                W32(buf, 32, musicCount); // tracks that aren't podcasts or audiobooks
                W32(buf, 36, thOff);
                W32(buf, 40, phOff);
                return buf;
            }
        }

        private static byte[] BuildTrack(ShuffleTrack t)
        {
            var r = new byte[TrackRecordSize];
            if (t.RawGen34 != null && t.RawGen34.Length == TrackRecordSize)
            {
                Buffer.BlockCopy(t.RawGen34, 0, r, 0, TrackRecordSize);
                Array.Clear(r, T_Name, T_NameLen);
            }
            else
            {
                W32(r, T_Pregap, 0x200);
                W32(r, T_Postgap, 0x200);
            }
            Ascii(r, 0, "rths");
            W32(r, 4, TrackRecordSize);
            W32(r, T_Start, t.StartMs);
            W32(r, T_Stop, t.StopMs);
            W32(r, T_Volume, t.Volume < 0 ? 0 : Math.Min(t.Volume, 99));
            W32(r, T_Type, (int)t.FileType);
            var name = Encoding.UTF8.GetBytes(t.IpodPath ?? throw new InvalidOperationException("Track without a path."));
            if (name.Length >= T_NameLen) throw new InvalidOperationException("Path too long for the iPod database: " + t.IpodPath);
            Buffer.BlockCopy(name, 0, r, T_Name, name.Length);
            r[T_DontSkip] = (byte)(t.IncludeInShuffle ? 1 : 0);
            r[T_Remember] = (byte)(t.Bookmarkable ? 1 : 0);
            W32(r, T_AlbumId, t.AlbumId);
            W16(r, T_Track, t.TrackNumber);
            W16(r, T_Disc, t.DiscNumber);
            if (t.Dbid == null || t.Dbid.Length != 8 || IsZero(t.Dbid)) t.Dbid = Md5Prefix(t.IpodPath); // kept: it names the VoiceOver clip
            var dbid = t.Dbid;
            Buffer.BlockCopy(dbid, 0, r, T_Dbid, 8);
            W32(r, T_ArtistId, t.ArtistId);
            return r;
        }

        private static byte[] BuildPlaylist(int type, byte[] dbid, List<int> trackIdx, List<ShuffleTrack> tracks)
        {
            var r = new byte[PlaylistRecordHeaderSize + trackIdx.Count * 4];
            Ascii(r, 0, "lphs");
            W32(r, 4, r.Length);
            W32(r, 8, trackIdx.Count);
            W32(r, 12, trackIdx.Count(i => !tracks[i].IsAudiobook)); // songs that aren't audiobooks or podcasts
            Buffer.BlockCopy(dbid, 0, r, 16, 8);
            W32(r, 24, type);
            for (int i = 0; i < trackIdx.Count; i++) W32(r, PlaylistRecordHeaderSize + i * 4, trackIdx[i]);
            return r;
        }

        /// <summary>First 8 bytes of MD5 over the UTF-8 text: the reference tool's dbid scheme.</summary>
        public static byte[] Md5Prefix(string text)
        {
            using (var md5 = MD5.Create())
            {
                var h = md5.ComputeHash(Encoding.UTF8.GetBytes(text ?? string.Empty));
                var r = new byte[8];
                Buffer.BlockCopy(h, 0, r, 0, 8);
                return r;
            }
        }

        private static bool IsZero(byte[] b)
        {
            if (b == null) return true;
            foreach (var x in b) if (x != 0) return false;
            return true;
        }

        private static void Expect(byte[] d, int o, string magic)
        {
            if (o < 0 || o + 4 > d.Length || d[o] != magic[0] || d[o + 1] != magic[1] || d[o + 2] != magic[2] || d[o + 3] != magic[3])
                throw new InvalidDataException("iTunesSD looks damaged: expected '" + magic + "' at offset " + o + ".");
        }

        internal static int I32(byte[] b, int o) => b[o] | (b[o + 1] << 8) | (b[o + 2] << 16) | (b[o + 3] << 24);
        internal static int U16(byte[] b, int o) => b[o] | (b[o + 1] << 8);
        internal static void W32(byte[] b, int o, int v) { b[o] = (byte)v; b[o + 1] = (byte)(v >> 8); b[o + 2] = (byte)(v >> 16); b[o + 3] = (byte)(v >> 24); }
        internal static void W16(byte[] b, int o, int v) { b[o] = (byte)v; b[o + 1] = (byte)(v >> 8); }
        private static void Ascii(byte[] b, int o, string s) { for (int i = 0; i < s.Length; i++) b[o + i] = (byte)s[i]; }
    }
}
