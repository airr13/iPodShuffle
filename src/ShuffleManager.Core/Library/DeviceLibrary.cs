using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using ShuffleManager.Core.Database;
using ShuffleManager.Core.Device;

namespace ShuffleManager.Core.Library
{
    public sealed class LibrarySong
    {
        public ShuffleTrack Track { get; set; }
        public TrackInfo Info { get; set; }
        public string LocalPath { get; set; }
        public long Size { get; set; }
        public bool Missing { get; set; }
    }

    /// <summary>
    /// The songs on a connected iPod: database entries joined with tag metadata.
    /// Tag metadata is cached on the device (iPod_Control\iTunes\ShuffleManager.cache) so opening is fast.
    /// </summary>
    public sealed class DeviceLibrary
    {
        public IpodDevice Device { get; }
        public ShuffleDatabase Database { get; }
        public List<LibrarySong> Songs { get; } = new List<LibrarySong>();
        public bool Dirty { get; private set; }

        private string CachePath => Path.Combine(Device.ITunesPath, "ShuffleManager.cache");
        private string PlaylistNamesPath => Path.Combine(Device.ITunesPath, "ShuffleManager.playlists");

        /// <summary>Speech for VoiceOver clips (4th gen). Null = don't make clips.</summary>
        public ISpeechSynth Voice { get; set; }

        /// <summary>Clips written by the last <see cref="Save"/>.</summary>
        public int LastClipsWritten { get; private set; }

        public const string AudiobooksPlaylist = "Audiobooks";

        private DeviceLibrary(IpodDevice device, ShuffleDatabase db)
        {
            Device = device;
            Database = db;
        }

        /// <param name="readOnly">true leaves the device untouched (no metadata cache is written).</param>
        public static DeviceLibrary Open(IpodDevice device, DbFormat formatIfNoDatabase, IProgress<(int done, int total)> progress = null, bool readOnly = false)
        {
            var db = device.LoadDatabase(formatIfNoDatabase);
            var lib = new DeviceLibrary(device, db);
            var cache = lib.ReadCache();
            lib.ReadPlaylistNames();
            int i = 0;
            foreach (var t in db.Tracks)
            {
                lib.Songs.Add(lib.MakeSong(t, cache));
                progress?.Report((++i, db.Tracks.Count));
            }
            if (!readOnly) lib.WriteCache();
            return lib;
        }

        private LibrarySong MakeSong(ShuffleTrack t, Dictionary<string, (long size, long ticks, TrackInfo info)> cache)
        {
            var local = t.ToLocalPath(Device.Root);
            var song = new LibrarySong { Track = t, LocalPath = local };
            var fi = new FileInfo(local);
            if (!fi.Exists)
            {
                song.Missing = true;
                song.Info = new TrackInfo { Title = Path.GetFileNameWithoutExtension(local) };
                return song;
            }
            song.Size = fi.Length;
            if (cache != null && cache.TryGetValue(t.IpodPath.ToLowerInvariant(), out var c) && c.size == fi.Length && c.ticks == fi.LastWriteTimeUtc.Ticks)
                song.Info = c.info;
            else
                song.Info = TagService.Read(local);
            return song;
        }

        public long TotalBytes => Songs.Sum(s => s.Size);

        /// <summary>
        /// Copies a ready-to-play file (MP3/AAC/WAV) onto the device and adds it to the database (in memory;
        /// call <see cref="Save"/> afterwards).
        /// </summary>
        /// <param name="originalName">The user's original file, used to name untagged songs (its file name becomes the title).</param>
        /// <param name="audiobook">Long spoken audio: stored as .m4b, remembers its position, stays out of shuffle.</param>
        public LibrarySong AddFile(string preparedFile, TrackInfo info, IProgress<double> progress, CancellationToken ct, string originalName = null, bool audiobook = false)
        {
            var ext = Path.GetExtension(preparedFile).ToLowerInvariant();
            if (audiobook && (ext == ".m4a" || ext == ".mp4")) ext = ".m4b";
            if (!AudioFormats.IsDevicePlayableExtension(preparedFile)) throw new InvalidOperationException("Only MP3, AAC and WAV files can go on the shuffle. Convert first.");
            var len = new FileInfo(preparedFile).Length;
            if (len + 2 * 1024 * 1024 > Device.FreeBytes && Device.TotalBytes > 0)
                throw new IOException("The iPod is full: " + Format.Size(len) + " needed, " + Format.Size(Device.FreeBytes) + " free.");

            var dest = Device.AllocateMusicFile(ext);
            try
            {
                CopyWithProgress(preparedFile, dest, progress, ct);
            }
            catch
            {
                try { File.Delete(dest); } catch { }
                throw;
            }
            if (string.IsNullOrWhiteSpace(info.Title) || string.IsNullOrWhiteSpace(info.Artist))
                info = FillFromFileName(dest, info, originalName ?? preparedFile);
            var track = new ShuffleTrack
            {
                IpodPath = Device.ToIpodPath(dest),
                FileType = ShuffleTrack.FileTypeFromExtension(dest),
                TrackNumber = (int)Math.Max(1, info.TrackNumber),
                DiscNumber = (int)info.DiscNumber,
            };
            if (audiobook || ext == ".m4b") track.SetAudiobook(true);
            // A stable id per song: it names the song's VoiceOver clip.
            track.Dbid = Gen34Database.Md5Prefix(track.IpodPath + "|" + info.DisplayArtist + "|" + info.DisplayTitle(dest));
            Database.Tracks.Add(track);
            var song = new LibrarySong { Track = track, Info = info, LocalPath = dest, Size = new FileInfo(dest).Length };
            info.Cover = null; // don't keep artwork in memory
            Songs.Add(song);
            Dirty = true;
            return song;
        }

        /// <summary>Untagged file: take title (and artist/track when the name has them) from the file name and write them into the device copy.</summary>
        private static TrackInfo FillFromFileName(string deviceFile, TrackInfo info, string originalName)
        {
            var guess = FileNaming.GuessFromFileName(originalName);
            var filled = info.Clone();
            if (string.IsNullOrWhiteSpace(filled.Title)) filled.Title = guess.title;
            if (string.IsNullOrWhiteSpace(filled.Artist) && guess.artist != null) filled.Artist = guess.artist;
            if (filled.TrackNumber == 0 && guess.track > 0) filled.TrackNumber = guess.track;
            try
            {
                var withCover = TagService.Read(deviceFile, includeCover: true);
                filled.Cover = withCover.Cover;
                filled.CoverMime = withCover.CoverMime;
                TagService.Write(deviceFile, filled);
                var reread = TagService.Read(deviceFile);
                reread.Title = string.IsNullOrWhiteSpace(reread.Title) ? filled.Title : reread.Title;
                reread.Artist = string.IsNullOrWhiteSpace(reread.Artist) ? filled.Artist : reread.Artist;
                return reread;
            }
            catch (IOException)
            {
                return filled; // the cache still keeps the name even if the format can't hold tags
            }
        }

        public void Remove(IEnumerable<LibrarySong> songs)
        {
            foreach (var s in songs.ToList())
            {
                Database.Tracks.Remove(s.Track);
                Songs.Remove(s);
                foreach (var pl in Database.Playlists) pl.TrackPaths.RemoveAll(p => string.Equals(p, s.Track.IpodPath, StringComparison.OrdinalIgnoreCase));
                try { if (File.Exists(s.LocalPath)) File.Delete(s.LocalPath); } catch { }
            }
            Dirty = true;
        }

        public void UpdateTags(LibrarySong song, TrackInfo info)
        {
            TagService.Write(song.LocalPath, info, writeCover: info.Cover != null);
            song.Info = TagService.Read(song.LocalPath);
            song.Size = new FileInfo(song.LocalPath).Length;
            song.Track.TrackNumber = (int)Math.Max(1, info.TrackNumber);
            song.Track.DiscNumber = (int)info.DiscNumber;
            Dirty = true;
        }

        /// <summary>
        /// Makes the database match the files on the device: entries whose file is gone are dropped,
        /// audio files that aren't in the database are added. Returns (added, removed).
        /// </summary>
        public (int added, int removed) RebuildFromDevice()
        {
            var removed = Songs.Where(s => !File.Exists(s.LocalPath)).ToList();
            foreach (var s in removed) { Database.Tracks.Remove(s.Track); Songs.Remove(s); }
            var known = new HashSet<string>(Database.Tracks.Select(t => t.IpodPath), StringComparer.OrdinalIgnoreCase);
            int added = 0;
            foreach (var p in Device.ScanMusicFiles())
            {
                if (known.Contains(p)) continue;
                var t = new ShuffleTrack { IpodPath = p, FileType = ShuffleTrack.FileTypeFromExtension(p) };
                var song = MakeSong(t, null);
                t.TrackNumber = (int)Math.Max(1, song.Info.TrackNumber);
                Database.Tracks.Add(t);
                Songs.Add(song);
                added++;
            }
            Dirty = true;
            return (added, removed.Count);
        }

        /// <summary>Writes iTunesSD (with backup) and the metadata cache.</summary>
        public void Save()
        {
            if (Database.Format == DbFormat.Unknown) throw new InvalidOperationException("Choose the iPod shuffle generation first.");
            var byTrack = Songs.ToDictionary(s => s.Track);
            ShuffleDatabase.AssignGroupIds(Database.Tracks,
                t => byTrack.TryGetValue(t, out var s) ? s.Info.DisplayAlbum : null,
                t => byTrack.TryGetValue(t, out var s) ? s.Info.DisplayArtist : null);
            Device.SaveDatabase(Database);
            WriteCache();
            WritePlaylistNames();
            Dirty = false;
            LastClipsWritten = 0;
            if (Voice != null && Database.Format == DbFormat.Gen34)
            {
                try
                {
                    LastClipsWritten = VoiceOver.WriteMissing(Device,
                        Songs.Where(x => !x.Missing).Select(x => (x.Track.Dbid, VoiceOver.TrackText(x.Info, x.LocalPath))),
                        Database.Playlists.Where(p => !string.IsNullOrWhiteSpace(p.Name)).Select(p => (p.Dbid, p.Name)),
                        Voice);
                }
                catch (IOException) { /* spoken names are a nicety; the song list is already saved */ }
                catch (UnauthorizedAccessException) { }
            }
        }

        // ---------- playlists on the iPod ----------
        public ShufflePlaylist FindPlaylist(string name) =>
            Database.Playlists.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));

        /// <summary>Gets or creates a playlist on the iPod. Type 2 = normal, 4 = audiobooks.</summary>
        public ShufflePlaylist EnsurePlaylist(string name, int type = 2)
        {
            if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("A playlist needs a name.");
            var pl = FindPlaylist(name);
            if (pl == null)
            {
                pl = new ShufflePlaylist { Name = name.Trim(), ListType = type, Dbid = Gen34Database.Md5Prefix("playlist:" + name.Trim().ToLowerInvariant()) };
                Database.Playlists.Add(pl);
                Dirty = true;
            }
            else if (pl.ListType != type) { pl.ListType = type; Dirty = true; }
            return pl;
        }

        /// <summary>Makes the iPod playlist hold exactly these songs, in this order.</summary>
        public void SetPlaylist(string name, IEnumerable<LibrarySong> songs, int type = 2)
        {
            var pl = EnsurePlaylist(name, type);
            pl.TrackPaths.Clear();
            foreach (var s in songs)
                if (!pl.TrackPaths.Contains(s.Track.IpodPath, StringComparer.OrdinalIgnoreCase)) pl.TrackPaths.Add(s.Track.IpodPath);
            Dirty = true;
        }

        public void AddToPlaylist(string name, IEnumerable<LibrarySong> songs, int type = 2)
        {
            var pl = EnsurePlaylist(name, type);
            foreach (var s in songs)
                if (!pl.TrackPaths.Contains(s.Track.IpodPath, StringComparer.OrdinalIgnoreCase)) pl.TrackPaths.Add(s.Track.IpodPath);
            Dirty = true;
        }

        public void DeletePlaylist(string name)
        {
            var pl = FindPlaylist(name);
            if (pl == null) return;
            Database.Playlists.Remove(pl);
            VoiceOver.DeletePlaylistClip(Device, pl.Dbid);
            Dirty = true;
        }

        public List<LibrarySong> SongsIn(ShufflePlaylist pl)
        {
            var byPath = Songs.GroupBy(s => s.Track.IpodPath, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            return pl.TrackPaths.Select(p => byPath.TryGetValue(p, out var s) ? s : null).Where(s => s != null).ToList();
        }

        /// <summary>Same song already on the iPod (artist, title and length within a few seconds)?</summary>
        public LibrarySong FindSame(TrackInfo info, string fallbackPath = null)
        {
            var key = SongMatch.Key(info, fallbackPath);
            return Songs.FirstOrDefault(s => SongMatch.Key(s.Info, s.LocalPath) == key);
        }

        private void ReadPlaylistNames()
        {
            try
            {
                if (!File.Exists(PlaylistNamesPath)) return;
                foreach (var line in File.ReadAllLines(PlaylistNamesPath, Encoding.UTF8))
                {
                    var f = line.Split('\t');
                    if (f.Length < 2 || line.StartsWith("#")) continue;
                    var pl = Database.Playlists.FirstOrDefault(p => VoiceOver.ClipName(p.Dbid) == f[0]);
                    if (pl != null) pl.Name = Un(f[f.Length - 1]);
                }
            }
            catch { }
        }

        private void WritePlaylistNames()
        {
            try
            {
                var sb = new StringBuilder("#v1\tdbid\ttype\tname\n");
                foreach (var p in Database.Playlists.Where(p => !string.IsNullOrWhiteSpace(p.Name)))
                    sb.Append(VoiceOver.ClipName(p.Dbid)).Append('\t').Append(p.ListType).Append('\t').Append(Esc(p.Name)).Append('\n');
                File.WriteAllText(PlaylistNamesPath, sb.ToString(), new UTF8Encoding(false));
            }
            catch { }
        }

        // ---------- cache: tab separated, one line per song ----------
        private Dictionary<string, (long, long, TrackInfo)> ReadCache()
        {
            var d = new Dictionary<string, (long, long, TrackInfo)>();
            try
            {
                if (!File.Exists(CachePath)) return d;
                foreach (var line in File.ReadAllLines(CachePath, Encoding.UTF8))
                {
                    var f = line.Split('\t');
                    if (f.Length < 13 || f[0] == "#v1") continue;
                    var info = new TrackInfo
                    {
                        Title = Un(f[3]), Artist = Un(f[4]), AlbumArtist = Un(f[5]), Album = Un(f[6]), Genre = Un(f[7]),
                        Year = U(f[8]), TrackNumber = U(f[9]), TrackCount = U(f[10]), DiscNumber = U(f[11]),
                        Duration = TimeSpan.FromMilliseconds(long.TryParse(f[12], out var ms) ? ms : 0),
                    };
                    d[Un(f[0]).ToLowerInvariant()] = (long.Parse(f[1]), long.Parse(f[2]), info);
                }
            }
            catch { d.Clear(); }
            return d;
        }

        private void WriteCache()
        {
            try
            {
                var sb = new StringBuilder("#v1\n");
                foreach (var s in Songs.Where(x => !x.Missing))
                {
                    long ticks = File.GetLastWriteTimeUtc(s.LocalPath).Ticks;
                    var i = s.Info;
                    sb.Append(string.Join("\t", Esc(s.Track.IpodPath), s.Size.ToString(), ticks.ToString(), Esc(i.Title), Esc(i.Artist), Esc(i.AlbumArtist),
                        Esc(i.Album), Esc(i.Genre), i.Year.ToString(), i.TrackNumber.ToString(), i.TrackCount.ToString(), i.DiscNumber.ToString(),
                        ((long)i.Duration.TotalMilliseconds).ToString(CultureInfo.InvariantCulture))).Append('\n');
                }
                Directory.CreateDirectory(Device.ITunesPath);
                File.WriteAllText(CachePath, sb.ToString(), new UTF8Encoding(false));
            }
            catch { /* the cache is only an optimisation */ }
        }

        private static string Esc(string s) => (s ?? "").Replace("\\", "\\\\").Replace("\t", "\\t").Replace("\n", "\\n").Replace("\r", "");
        private static string Un(string s)
        {
            if (s.IndexOf('\\') < 0) return s.Length == 0 ? null : s;
            var sb = new StringBuilder();
            for (int i = 0; i < s.Length; i++)
            {
                if (s[i] == '\\' && i + 1 < s.Length) { i++; sb.Append(s[i] == 't' ? '\t' : s[i] == 'n' ? '\n' : s[i]); }
                else sb.Append(s[i]);
            }
            return sb.ToString();
        }
        private static uint U(string s) => uint.TryParse(s, out var v) ? v : 0;

        public static void CopyWithProgress(string src, string dest, IProgress<double> progress, CancellationToken ct)
        {
            using (var i = new FileStream(src, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16))
            using (var o = new FileStream(dest, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16))
            {
                var buf = new byte[1 << 18];
                long total = i.Length, done = 0;
                int n;
                while ((n = i.Read(buf, 0, buf.Length)) > 0)
                {
                    ct.ThrowIfCancellationRequested();
                    o.Write(buf, 0, n);
                    done += n;
                    progress?.Report(total > 0 ? (double)done / total : 1);
                }
                o.Flush(true);
            }
            if (new FileInfo(dest).Length != new FileInfo(src).Length) throw new IOException("Copy to the iPod was incomplete. The device may have been unplugged.");
        }
    }

    public static class Format
    {
        public static string Size(long bytes)
        {
            if (bytes >= 1L << 30) return (bytes / (double)(1L << 30)).ToString("0.00", CultureInfo.InvariantCulture) + " GB";
            if (bytes >= 1L << 20) return (bytes / (double)(1L << 20)).ToString("0", CultureInfo.InvariantCulture) + " MB";
            if (bytes >= 1L << 10) return (bytes / 1024.0).ToString("0", CultureInfo.InvariantCulture) + " KB";
            return bytes + " B";
        }

        public static string Time(TimeSpan t) => t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"m\:ss");
    }
}
