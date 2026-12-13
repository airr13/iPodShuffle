using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using ShuffleManager.Core;
using ShuffleManager.Core.Database;
using ShuffleManager.Core.Device;
using ShuffleManager.Core.Library;
using ShuffleManager.Core.Media;
using ShuffleManager.Native;

namespace ShuffleManager
{
    /// <summary>
    /// Command-line mode, for scripted checks and real-device testing without the UI:
    ///   ShuffleManager.exe --cli inspect [root]
    ///   ShuffleManager.exe --cli list [root]
    ///   ShuffleManager.exe --cli backup [root] destFolder
    ///   ShuffleManager.exe --cli add [--gen 12|34] [--playlist Name] [--audiobook] [--no-voice] [root] file-or-folder...
    ///   ShuffleManager.exe --cli playlists [root]
    ///   ShuffleManager.exe --cli offload [root] destFolder
    ///   ShuffleManager.exe --cli rebuild [root]
    ///   ShuffleManager.exe --cli restore [root] backupFile
    ///   ShuffleManager.exe --cli eject [root]
    /// root defaults to the first drive with an iPod_Control folder.
    /// </summary>
    internal static class Cli
    {
        [DllImport("kernel32.dll")] private static extern bool AttachConsole(int pid);

        public static int Run(string[] args)
        {
            if (Console.IsOutputRedirected == false) AttachConsole(-1);
            try { Console.OutputEncoding = new System.Text.UTF8Encoding(false); } catch { } // no BOM: it shows as "?" in redirected output
            var a = args.Skip(1).ToList();
            if (a.Count == 0) { Console.WriteLine("Usage: ShuffleManager.exe --cli inspect|list|playlists|backup|add|offload|rebuild|restore|eject [root] ..."); return 2; }
            var cmd = a[0].ToLowerInvariant();
            a.RemoveAt(0);
            DbFormat gen = DbFormat.Unknown;
            int gi = a.FindIndex(x => x == "--gen");
            if (gi >= 0 && gi + 1 < a.Count) { gen = a[gi + 1] == "12" ? DbFormat.Gen12 : a[gi + 1] == "34" ? DbFormat.Gen34 : DbFormat.Unknown; a.RemoveRange(gi, 2); }
            string playlist = null;
            int pi = a.FindIndex(x => x == "--playlist");
            if (pi >= 0 && pi + 1 < a.Count) { playlist = a[pi + 1]; a.RemoveRange(pi, 2); }
            bool audiobook = a.Remove("--audiobook");
            bool noVoice = a.Remove("--no-voice");
            string root = a.Count > 0 && IpodDevice.LooksLikeIpod(a[0]) ? Pop(a) : FindIpod();
            try
            {
                if (cmd == "eject" && root == null) { Console.WriteLine("No iPod found."); return 1; }
                if (root == null) { Console.WriteLine("No iPod found (no drive with an iPod_Control folder)."); return 1; }
                var dev = new IpodDevice(root);
                switch (cmd)
                {
                    case "inspect": return Inspect(dev);
                    case "list": return List(dev, gen);
                    case "backup": return Backup(dev, Need(a, "destination folder"));
                    case "add": return Add(dev, gen, a, playlist, audiobook, !noVoice);
                    case "playlists": return Playlists(dev, gen);
                    case "offload": return Offload(dev, gen, Need(a, "destination folder"));
                    case "rebuild": return Rebuild(dev, gen);
                    case "restore": dev.RestoreBackup(Need(a, "backup file")); Console.WriteLine("Restored."); return 0;
                    case "eject":
                        var err = Ejector.Eject(Path.GetPathRoot(root)[0]);
                        Console.WriteLine(err ?? "Ejected. Safe to unplug.");
                        return err == null ? 0 : 1;
                    default: Console.WriteLine("Unknown command: " + cmd); return 2;
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine("ERROR: " + ex.Message);
                return 1;
            }
        }

        private static string Pop(List<string> a) { var s = a[0]; a.RemoveAt(0); return s; }
        private static string Need(List<string> a, string what) => a.Count > 0 ? a[0] : throw new ArgumentException("Missing " + what + ".");

        private static string FindIpod()
        {
            foreach (var d in DriveInfo.GetDrives())
            {
                try { if (d.IsReady && IpodDevice.LooksLikeIpod(d.RootDirectory.FullName)) return d.RootDirectory.FullName; } catch { }
            }
            return null;
        }

        private static DbFormat ResolveFormat(IpodDevice dev, DbFormat requested, out int gen)
        {
            gen = UsbInfo.AppleProductIds().Select(ShuffleModels.GenerationFromUsbPid).Where(g => g > 0).Distinct().SingleOrDefaultSafe();
            if (requested != DbFormat.Unknown) return requested;
            if (gen > 0) return ShuffleModels.FormatFromGeneration(gen);
            return dev.GuessFormat();
        }

        private static int Inspect(IpodDevice dev)
        {
            var pids = UsbInfo.AppleProductIds();
            Console.WriteLine("Root:            " + dev.Root);
            Console.WriteLine("SysInfo model:   " + (dev.ModelNumber ?? "(none)"));
            Console.WriteLine("Apple USB PIDs:  " + (pids.Count == 0 ? "(none found)" : string.Join(", ", pids.Select(p => "0x" + p.ToString("X4") + " = " + ShuffleModels.GenerationName(ShuffleModels.GenerationFromUsbPid(p))))));
            Console.WriteLine("Database file:   " + (dev.HasDatabase ? new FileInfo(dev.DatabasePath).Length + " bytes" : "(missing)"));
            var fmt = dev.DetectFormat();
            Console.WriteLine("Database format: " + fmt);
            Console.WriteLine("Space:           " + Format.Size(dev.TotalBytes - dev.FreeBytes) + " used of " + Format.Size(dev.TotalBytes) + ", " + Format.Size(dev.FreeBytes) + " free");
            foreach (var f in new[] { "iTunesSD", "iTunesPState", "iTunesStats", "iTunesDB", "iTunesShuffle", "iTunesControl" })
            {
                var p = Path.Combine(dev.ITunesPath, f);
                if (File.Exists(p)) Console.WriteLine("  iTunes\\" + f.PadRight(14) + new FileInfo(p).Length + " bytes");
            }
            if (fmt != DbFormat.Unknown)
            {
                var db = dev.LoadDatabase(fmt);
                Console.WriteLine("Tracks:          " + db.Tracks.Count + "   Playlists (besides master): " + db.Playlists.Count + (fmt == DbFormat.Gen34 ? "   VoiceOver: " + db.VoiceOverEnabled : ""));
                foreach (var t in db.Tracks.Take(15))
                    Console.WriteLine("  " + t.FileType.ToString().PadRight(4) + " " + t.IpodPath + (File.Exists(t.ToLocalPath(dev.Root)) ? "" : "   [FILE MISSING]"));
                if (db.Tracks.Count > 15) Console.WriteLine("  ... " + (db.Tracks.Count - 15) + " more");
                var reser = db.Serialize();
                var orig = File.ReadAllBytes(dev.DatabasePath);
                Console.WriteLine("Re-serialise check: " + (reser.SequenceEqual(orig) ? "identical bytes" : "differs (" + orig.Length + " -> " + reser.Length + " bytes); expected if iTunes wrote it"));
            }
            Console.WriteLine("Backups:         " + dev.ListBackups().Count);
            return 0;
        }

        private static int List(IpodDevice dev, DbFormat gen)
        {
            var lib = DeviceLibrary.Open(dev, ResolveFormat(dev, gen, out _), readOnly: true); // list/offload never write to the iPod
            foreach (var s in lib.Songs)
                Console.WriteLine(s.Track.IpodPath + " | " + s.Info.DisplayArtist + " | " + s.Info.DisplayTitle(s.LocalPath) + " | " + s.Info.DisplayAlbum + " | " + s.Info.DisplayGenre + " | " + s.Info.Year + " | " + Format.Time(s.Info.Duration) + (s.Missing ? " | MISSING" : ""));
            Console.WriteLine(lib.Songs.Count + " songs.");
            return 0;
        }

        private static int Backup(IpodDevice dev, string dest)
        {
            var target = Path.Combine(dest, "iPod_Control-iTunes-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"));
            Directory.CreateDirectory(target);
            foreach (var f in Directory.GetFiles(dev.ITunesPath, "*", SearchOption.AllDirectories))
            {
                var rel = f.Substring(dev.ITunesPath.Length).TrimStart('\\', '/');
                var d = Path.Combine(target, rel);
                Directory.CreateDirectory(Path.GetDirectoryName(d));
                File.Copy(f, d, true);
            }
            var sys = Path.Combine(dev.ControlPath, "Device", "SysInfo");
            if (File.Exists(sys)) File.Copy(sys, Path.Combine(target, "SysInfo"), true);
            Console.WriteLine("Backed up to " + target);
            return 0;
        }

        private static int Add(IpodDevice dev, DbFormat gen, List<string> paths, string playlist, bool audiobook, bool voice)
        {
            var fmt = ResolveFormat(dev, gen, out _);
            if (fmt == DbFormat.Unknown) { Console.WriteLine("Can't tell the generation. Pass --gen 12 or --gen 34."); return 2; }
            var lib = DeviceLibrary.Open(dev, fmt);
            if (voice && SapiSynth.Instance.Available) { lib.Voice = SapiSynth.Instance; Console.WriteLine("Spoken names: " + SapiSynth.Instance.VoiceName); }
            var addedSongs = new List<LibrarySong>();
            var pipe = new MusicPipeline(new ToolManager());
            var files = MusicPipeline.ExpandSources(paths);
            Console.WriteLine("Loading " + files.Count + " files as " + fmt + "...");
            int ok = 0;
            foreach (var f in files)
            {
                try
                {
                    using (var p = pipe.PrepareForDeviceAsync(f, null, CancellationToken.None).GetAwaiter().GetResult())
                    {
                        var song = lib.AddFile(p.Path, p.Info, null, CancellationToken.None, f, audiobook);
                        addedSongs.Add(song);
                        Console.WriteLine("  + " + song.Track.IpodPath + "  <-  " + Path.GetFileName(f) + (p.Converted ? " (converted)" : "") + "  [" + song.Info.DisplayArtist + " - " + song.Info.DisplayTitle() + "]");
                        ok++;
                    }
                }
                catch (Exception ex) { Console.WriteLine("  ! " + Path.GetFileName(f) + ": " + ex.Message); }
            }
            if (playlist != null && addedSongs.Count > 0)
            {
                lib.AddToPlaylist(playlist, addedSongs, audiobook ? 4 : 2);
                Console.WriteLine("Playlist \"" + playlist + "\" (" + (audiobook ? "audiobooks" : "normal") + "): " + lib.FindPlaylist(playlist).TrackPaths.Count + " songs.");
            }
            bool hadDb = dev.HasDatabase;
            lib.Save();
            Console.WriteLine("Saved database: " + lib.Songs.Count + " songs (" + ok + " added). " + (hadDb ? "Previous version backed up to " + dev.BackupPath : "No previous database, so nothing to back up."));
            if (lib.Voice != null) Console.WriteLine("Spoken-name clips written: " + lib.LastClipsWritten);
            return 0;
        }

        private static int Playlists(IpodDevice dev, DbFormat gen)
        {
            var lib = DeviceLibrary.Open(dev, ResolveFormat(dev, gen, out _), readOnly: true);
            if (lib.Database.Playlists.Count == 0) Console.WriteLine("No playlists besides the main song list.");
            foreach (var p in lib.Database.Playlists)
            {
                var clip = Path.Combine(VoiceOver.PlaylistsFolder(dev), VoiceOver.ClipName(p.Dbid) + ".wav");
                Console.WriteLine((p.Name ?? "(unnamed)") + " | type " + p.ListType + (p.ListType == 4 ? " (audiobooks)" : "") + " | " + p.TrackPaths.Count + " songs | spoken name: " + (File.Exists(clip) ? "yes" : "no"));
                foreach (var s in lib.SongsIn(p)) Console.WriteLine("    " + s.Info.DisplayArtist + " - " + s.Info.DisplayTitle(s.LocalPath) + (s.Track.IsAudiobook ? "  [audiobook]" : ""));
            }
            int clips = lib.Songs.Count(s => File.Exists(Path.Combine(VoiceOver.TracksFolder(dev), VoiceOver.ClipName(s.Track.Dbid) + ".wav")));
            Console.WriteLine("Songs with a spoken-name clip: " + clips + " of " + lib.Songs.Count);
            return 0;
        }

        private static int Offload(IpodDevice dev, DbFormat gen, string dest)
        {
            var lib = DeviceLibrary.Open(dev, ResolveFormat(dev, gen, out _), readOnly: true); // list/offload never write to the iPod
            var written = MusicPipeline.CopyToPc(lib.Songs, dest, "{Artist} - {Title}", null, CancellationToken.None);
            foreach (var w in written) Console.WriteLine("  " + w);
            Console.WriteLine(written.Count + " songs copied.");
            return 0;
        }

        private static int Rebuild(IpodDevice dev, DbFormat gen)
        {
            var fmt = ResolveFormat(dev, gen, out _);
            if (fmt == DbFormat.Unknown) { Console.WriteLine("Can't tell the generation. Pass --gen 12 or --gen 34."); return 2; }
            var lib = DeviceLibrary.Open(dev, fmt);
            var (added, removed) = lib.RebuildFromDevice();
            lib.Save();
            Console.WriteLine("Rebuilt: " + added + " added, " + removed + " removed, " + lib.Songs.Count + " songs.");
            return 0;
        }

        private static int SingleOrDefaultSafe(this IEnumerable<int> e)
        {
            var l = e.ToList();
            return l.Count == 1 ? l[0] : 0;
        }
    }
}
