using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace ShuffleManager.Core.Library
{
    /// <summary>A playlist kept on the PC: a name and an ordered list of audio files.</summary>
    public sealed class SavedPlaylist
    {
        public string Name { get; set; }
        /// <summary>Audiobook playlists hold long spoken audio: on the iPod they resume and stay out of shuffle.</summary>
        public bool IsAudiobooks { get; set; }
        public List<string> Files { get; } = new List<string>();
        /// <summary>The .m3u8 file it is stored in.</summary>
        public string Path { get; set; }
        public int MissingCount => Files.Count(f => !File.Exists(f));
        public override string ToString() => Name;
    }

    /// <summary>
    /// Saved playlists as plain .m3u8 files in one folder (by default "Playlists" inside the music
    /// folder), so other players can open them too. Paths inside the music folder are stored
    /// relative to the playlist file, so the whole folder can be moved.
    /// </summary>
    public sealed class PlaylistStore
    {
        public const string AudiobooksName = "Audiobooks";
        private const string KindTag = "#SHUFFLEMANAGER-KIND:";
        public string Folder { get; }

        public PlaylistStore(string folder) { Folder = folder ?? throw new ArgumentNullException(nameof(folder)); }

        public List<SavedPlaylist> LoadAll()
        {
            var list = new List<SavedPlaylist>();
            if (!Directory.Exists(Folder)) return list;
            foreach (var f in Directory.GetFiles(Folder, "*.m3u8").Concat(Directory.GetFiles(Folder, "*.m3u")))
            {
                try { list.Add(Load(f)); } catch { }
            }
            return list.OrderBy(p => p.IsAudiobooks ? 1 : 0).ThenBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        public static SavedPlaylist Load(string path)
        {
            var pl = new SavedPlaylist { Path = path, Name = System.IO.Path.GetFileNameWithoutExtension(path) };
            var baseDir = System.IO.Path.GetDirectoryName(path);
            foreach (var raw in File.ReadAllLines(path, Encoding.UTF8))
            {
                var line = raw.Trim().TrimStart('﻿');
                if (line.Length == 0) continue;
                if (line.StartsWith("#PLAYLIST:", StringComparison.OrdinalIgnoreCase)) { pl.Name = line.Substring(10).Trim(); continue; }
                if (line.StartsWith(KindTag, StringComparison.OrdinalIgnoreCase)) { pl.IsAudiobooks = line.Substring(KindTag.Length).Trim().Equals("audiobooks", StringComparison.OrdinalIgnoreCase); continue; }
                if (line.StartsWith("#")) continue;
                string file = line;
                if (file.StartsWith("file:///", StringComparison.OrdinalIgnoreCase)) file = Uri.UnescapeDataString(file.Substring(8));
                if (!System.IO.Path.IsPathRooted(file)) file = System.IO.Path.GetFullPath(System.IO.Path.Combine(baseDir, file));
                pl.Files.Add(file);
            }
            if (pl.Name.Equals(AudiobooksName, StringComparison.OrdinalIgnoreCase)) pl.IsAudiobooks = true;
            return pl;
        }

        public SavedPlaylist Create(string name, bool audiobooks = false)
        {
            name = (name ?? "").Trim();
            if (name.Length == 0) throw new ArgumentException("Give the playlist a name.");
            if (Find(name) != null) throw new InvalidOperationException("There is already a playlist called \"" + name + "\".");
            var pl = new SavedPlaylist { Name = name, IsAudiobooks = audiobooks || name.Equals(AudiobooksName, StringComparison.OrdinalIgnoreCase) };
            Save(pl);
            return pl;
        }

        public SavedPlaylist Find(string name) =>
            LoadAll().FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));

        /// <summary>The Audiobooks playlist, created on first use.</summary>
        public SavedPlaylist Audiobooks() => Find(AudiobooksName) ?? Create(AudiobooksName, true);

        public void Save(SavedPlaylist pl)
        {
            Directory.CreateDirectory(Folder);
            if (string.IsNullOrEmpty(pl.Path)) pl.Path = FileNaming.Unique(System.IO.Path.Combine(Folder, FileNaming.Sanitize(pl.Name) + ".m3u8"));
            var baseDir = System.IO.Path.GetDirectoryName(pl.Path);
            var sb = new StringBuilder();
            sb.Append("#EXTM3U\r\n#PLAYLIST:").Append(pl.Name).Append("\r\n");
            if (pl.IsAudiobooks) sb.Append(KindTag).Append("audiobooks\r\n");
            foreach (var f in pl.Files)
            {
                TrackInfo info = null;
                try { if (File.Exists(f)) info = TagService.Read(f); } catch { }
                if (info != null)
                    sb.Append("#EXTINF:").Append((int)info.Duration.TotalSeconds).Append(',').Append(info.DisplayArtist).Append(" - ").Append(info.DisplayTitle(f)).Append("\r\n");
                sb.Append(Relative(baseDir, f)).Append("\r\n");
            }
            var tmp = pl.Path + ".tmp";
            File.WriteAllText(tmp, sb.ToString(), new UTF8Encoding(false));
            if (File.Exists(pl.Path)) File.Delete(pl.Path);
            File.Move(tmp, pl.Path);
        }

        public void Rename(SavedPlaylist pl, string newName)
        {
            newName = (newName ?? "").Trim();
            if (newName.Length == 0) throw new ArgumentException("Give the playlist a name.");
            var other = Find(newName);
            if (other != null && !string.Equals(other.Path, pl.Path, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("There is already a playlist called \"" + newName + "\".");
            var old = pl.Path;
            pl.Name = newName;
            pl.Path = null;
            Save(pl);
            if (old != null && !string.Equals(old, pl.Path, StringComparison.OrdinalIgnoreCase)) try { File.Delete(old); } catch { }
        }

        public void Delete(SavedPlaylist pl)
        {
            if (pl.Path != null && File.Exists(pl.Path)) File.Delete(pl.Path);
        }

        /// <summary>Adds audio files (folders are expanded) that aren't in the playlist yet. Returns how many were added.</summary>
        public int AddFiles(SavedPlaylist pl, IEnumerable<string> paths)
        {
            var files = MusicPipeline.ExpandSources(paths);
            int added = 0;
            foreach (var f in files)
            {
                var full = System.IO.Path.GetFullPath(f);
                if (pl.Files.Any(x => string.Equals(x, full, StringComparison.OrdinalIgnoreCase))) continue;
                pl.Files.Add(full);
                added++;
            }
            if (added > 0) Save(pl);
            return added;
        }

        public void RemoveFiles(SavedPlaylist pl, IEnumerable<string> files)
        {
            var set = new HashSet<string>(files, StringComparer.OrdinalIgnoreCase);
            pl.Files.RemoveAll(f => set.Contains(f));
            Save(pl);
        }

        private static string Relative(string baseDir, string file)
        {
            try
            {
                var b = System.IO.Path.GetFullPath(baseDir).TrimEnd(System.IO.Path.DirectorySeparatorChar) + System.IO.Path.DirectorySeparatorChar;
                var parent = System.IO.Path.GetDirectoryName(b.TrimEnd(System.IO.Path.DirectorySeparatorChar));
                var full = System.IO.Path.GetFullPath(file);
                if (full.StartsWith(b, StringComparison.OrdinalIgnoreCase)) return full.Substring(b.Length);
                // One level up covers the usual layout: <music>\Playlists\x.m3u8 next to <music>\Artist\...
                if (parent != null)
                {
                    var p = parent.TrimEnd(System.IO.Path.DirectorySeparatorChar) + System.IO.Path.DirectorySeparatorChar;
                    if (full.StartsWith(p, StringComparison.OrdinalIgnoreCase)) return ".." + System.IO.Path.DirectorySeparatorChar + full.Substring(p.Length);
                }
                return full;
            }
            catch { return file; }
        }
    }
}
