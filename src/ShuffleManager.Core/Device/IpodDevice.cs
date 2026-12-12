using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using ShuffleManager.Core.Database;

namespace ShuffleManager.Core.Device
{
    /// <summary>
    /// A mounted iPod shuffle (or a folder that looks like one). Owns all file-system
    /// access to iPod_Control: reading/writing iTunesSD with backups, and picking
    /// destination names for new music.
    /// </summary>
    public sealed class IpodDevice
    {
        public const string ControlDir = "iPod_Control";
        public const int MusicFolderCount = 50; // F00..F49, as iTunes does

        public string Root { get; }
        public string ControlPath => Path.Combine(Root, ControlDir);
        public string ITunesPath => Path.Combine(ControlPath, "iTunes");
        public string MusicPath => Path.Combine(ControlPath, "Music");
        public string DatabasePath => Path.Combine(ITunesPath, "iTunesSD");
        public string BackupPath => DatabasePath + ".bak";
        public string BackupFolder => Path.Combine(ITunesPath, "ShuffleManagerBackups");

        /// <summary>Model number from iPod_Control\Device\SysInfo, if the device has one.</summary>
        public string ModelNumber { get; private set; }

        public IpodDevice(string root)
        {
            Root = root ?? throw new ArgumentNullException(nameof(root));
            ModelNumber = ReadSysInfoModel();
        }

        public static bool LooksLikeIpod(string root)
        {
            try { return Directory.Exists(Path.Combine(root, ControlDir)); }
            catch { return false; }
        }

        public bool HasDatabase => File.Exists(DatabasePath) && new FileInfo(DatabasePath).Length > 0;

        /// <summary>Format of the existing database, or Unknown when there is none.</summary>
        public DbFormat DetectFormat()
        {
            if (!HasDatabase) return DbFormat.Unknown;
            return ShuffleDatabase.DetectFormat(File.ReadAllBytes(DatabasePath));
        }

        /// <summary>
        /// Best guess of the format: existing database first, then the SysInfo model number.
        /// Returns Unknown when the caller must ask the user (or use the USB product id).
        /// </summary>
        public DbFormat GuessFormat()
        {
            var f = DetectFormat();
            if (f != DbFormat.Unknown) return f;
            return ShuffleModels.FormatFromModelNumber(ModelNumber);
        }

        public ShuffleDatabase LoadDatabase(DbFormat formatIfMissing)
        {
            if (!HasDatabase) return new ShuffleDatabase { Format = formatIfMissing };
            return ShuffleDatabase.Parse(File.ReadAllBytes(DatabasePath));
        }

        /// <summary>
        /// Writes iTunesSD safely: keeps iTunesSD.bak (previous version) plus a timestamped copy
        /// (last 10 kept), writes to a temp file, swaps it in, then deletes the play-state files so
        /// the device rebuilds them.
        /// </summary>
        public void SaveDatabase(ShuffleDatabase db)
        {
            var bytes = db.Serialize();
            Directory.CreateDirectory(ITunesPath);
            if (HasDatabase) BackupDatabase();

            var tmp = DatabasePath + ".tmp";
            using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                fs.Write(bytes, 0, bytes.Length);
                fs.Flush(true);
            }
            if (File.Exists(DatabasePath))
                File.Replace(tmp, DatabasePath, null);
            else
                File.Move(tmp, DatabasePath);

            DeleteIfExists(Path.Combine(ITunesPath, "iTunesPState"));
            if (db.Format == DbFormat.Gen34) DeleteIfExists(Path.Combine(ITunesPath, "iTunesStats"));
        }

        public void BackupDatabase()
        {
            File.Copy(DatabasePath, BackupPath, true);
            Directory.CreateDirectory(BackupFolder);
            var stamped = Path.Combine(BackupFolder, "iTunesSD-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".bak");
            File.Copy(DatabasePath, stamped, true);
            foreach (var old in Directory.GetFiles(BackupFolder, "iTunesSD-*.bak").OrderByDescending(f => f).Skip(10))
                DeleteIfExists(old);
        }

        public IReadOnlyList<string> ListBackups()
        {
            var list = new List<string>();
            if (File.Exists(BackupPath)) list.Add(BackupPath);
            if (Directory.Exists(BackupFolder))
                list.AddRange(Directory.GetFiles(BackupFolder, "iTunesSD-*.bak").OrderByDescending(f => f));
            return list;
        }

        /// <summary>Restores a backup over iTunesSD. The current database is backed up first, so a restore can be undone.</summary>
        public void RestoreBackup(string backupFile)
        {
            var bytes = File.ReadAllBytes(backupFile);
            var fmt = ShuffleDatabase.DetectFormat(bytes);
            if (fmt == DbFormat.Unknown) throw new InvalidDataException("That backup file isn't a valid iPod database.");
            ShuffleDatabase.Parse(bytes); // validate fully before touching the device
            var tmpCopy = Path.GetTempFileName();
            File.WriteAllBytes(tmpCopy, bytes);
            try
            {
                if (HasDatabase)
                {
                    Directory.CreateDirectory(BackupFolder);
                    File.Copy(DatabasePath, Path.Combine(BackupFolder, "iTunesSD-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-before-restore.bak"), true);
                }
                File.Copy(tmpCopy, DatabasePath, true);
            }
            finally { DeleteIfExists(tmpCopy); }
            DeleteIfExists(Path.Combine(ITunesPath, "iTunesPState"));
            if (fmt == DbFormat.Gen34) DeleteIfExists(Path.Combine(ITunesPath, "iTunesStats"));
        }

        /// <summary>All audio files under iPod_Control\Music, as database paths (for "rebuild from device").</summary>
        public IEnumerable<string> ScanMusicFiles()
        {
            if (!Directory.Exists(MusicPath)) yield break;
            foreach (var dir in Directory.GetDirectories(MusicPath).OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
            {
                foreach (var f in Directory.GetFiles(dir).OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
                {
                    var name = Path.GetFileName(f);
                    if (name.StartsWith(".")) continue;
                    if (!AudioFormats.IsDevicePlayableExtension(f)) continue;
                    yield return ToIpodPath(f);
                }
            }
        }

        public string ToIpodPath(string localPath)
        {
            var full = Path.GetFullPath(localPath);
            var root = Path.GetFullPath(Root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("File is not on the iPod: " + localPath);
            return ShuffleTrack.ToIpodPath(full.Substring(root.Length));
        }

        /// <summary>
        /// Chooses a new, unused, short ASCII path for a song: Music\Fnn\SMxxxxx.ext, using the
        /// folder with the fewest files so no single folder gets huge.
        /// </summary>
        public string AllocateMusicFile(string extension)
        {
            extension = extension.ToLowerInvariant();
            Directory.CreateDirectory(MusicPath);
            string best = null;
            int bestCount = int.MaxValue;
            for (int i = 0; i < MusicFolderCount; i++)
            {
                var dir = Path.Combine(MusicPath, "F" + i.ToString("00"));
                int count = Directory.Exists(dir) ? Directory.GetFiles(dir).Length : 0;
                if (count < bestCount) { best = dir; bestCount = count; }
                if (count == 0) break;
            }
            Directory.CreateDirectory(best);

            int next = 1;
            var rx = new Regex(@"^SM(\d{5})\.", RegexOptions.IgnoreCase);
            foreach (var dir in Directory.GetDirectories(MusicPath))
                foreach (var f in Directory.GetFiles(dir, "SM*"))
                {
                    var m = rx.Match(Path.GetFileName(f));
                    if (m.Success) next = Math.Max(next, int.Parse(m.Groups[1].Value) + 1);
                }
            string path;
            do { path = Path.Combine(best, "SM" + next.ToString("00000") + extension); next++; }
            while (File.Exists(path));
            return path;
        }

        public long FreeBytes => TryDrive()?.AvailableFreeSpace ?? 0;
        public long TotalBytes => TryDrive()?.TotalSize ?? 0;

        private DriveInfo TryDrive()
        {
            try
            {
                var r = Path.GetPathRoot(Path.GetFullPath(Root));
                return string.IsNullOrEmpty(r) ? null : new DriveInfo(r);
            }
            catch { return null; }
        }

        private string ReadSysInfoModel()
        {
            try
            {
                var p = Path.Combine(ControlPath, "Device", "SysInfo");
                if (!File.Exists(p)) return null;
                foreach (var line in File.ReadAllLines(p))
                {
                    var idx = line.IndexOf(':');
                    if (idx > 0 && line.Substring(0, idx).Trim().Equals("ModelNumStr", StringComparison.OrdinalIgnoreCase))
                        return line.Substring(idx + 1).Trim();
                }
            }
            catch { }
            return null;
        }

        private static void DeleteIfExists(string p)
        {
            try { if (File.Exists(p)) File.Delete(p); } catch { }
        }
    }
}
