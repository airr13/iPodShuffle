using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using ShuffleManager.Core.Library;
using ShuffleManager.Core.Media;

namespace ShuffleManager.UI
{
    /// <summary>Saved playlists, loading them onto the iPod, and long YouTube audio.</summary>
    internal sealed partial class MainForm
    {
        private PlaylistsForm _playlistsForm;

        internal PlaylistStore Playlists => new PlaylistStore(_settings.PlaylistFolder);
        internal DeviceLibrary CurrentLibrary => _lib;
        internal object LibraryLock => _libLock;
        internal Settings AppSettings => _settings;
        internal event Action LibraryChanged;

        private void RaiseLibraryChanged() { try { LibraryChanged?.Invoke(); } catch { } }

        private void OpenPlaylists()
        {
            if (_playlistsForm == null || _playlistsForm.IsDisposed)
            {
                _playlistsForm = new PlaylistsForm(this);
                _playlistsForm.Show(this);
            }
            else _playlistsForm.Activate();
        }

        /// <summary>Snapshot of the iPod's playlists: name, kind and song count.</summary>
        internal List<(string name, bool audiobooks, int count)> IpodPlaylists()
        {
            var lib = _lib;
            if (lib == null) return new List<(string, bool, int)>();
            lock (_libLock)
                return lib.Database.Playlists.Where(p => !string.IsNullOrWhiteSpace(p.Name))
                    .Select(p => (p.Name, p.ListType == 4, p.TrackPaths.Count)).ToList();
        }

        /// <summary>Is a PC file's song already on the iPod?</summary>
        internal bool IsFileOnIpod(string file, TrackInfo info = null)
        {
            var lib = _lib;
            if (lib == null) return false;
            try { info = info ?? TagService.Read(file); } catch { return false; }
            lock (_libLock) return lib.FindSame(info, file) != null;
        }

        /// <summary>
        /// Copies a saved playlist's songs onto the iPod (skipping ones already there) and makes a
        /// playlist of the same name on the iPod holding exactly those songs, in order.
        /// </summary>
        internal void LoadPlaylistOntoIpod(SavedPlaylist pl)
        {
            if (_lib == null) { SetStatus("Plug in your iPod first."); return; }
            var files = pl.Files.Where(File.Exists).ToList();
            int missing = pl.Files.Count - files.Count;
            if (files.Count == 0) { SetStatus("\"" + pl.Name + "\" has no songs that exist on this PC."); return; }
            QueueLoadIntoPlaylist(files, pl.Name, pl.IsAudiobooks, replace: true);
            SetStatus("Loading playlist \"" + pl.Name + "\": " + files.Count + " songs" + (missing > 0 ? " (" + missing + " files no longer exist on the PC and were skipped)" : "") + ".");
        }

        /// <summary>Loads files (skipping songs already there) and then puts them in an iPod playlist.</summary>
        private void QueueLoadIntoPlaylist(IList<string> files, string playlist, bool audiobooks, bool replace)
        {
            var lib = _lib;
            if (lib == null) return;
            // Space check up front for the files that aren't on the iPod yet.
            long need = 0;
            foreach (var f in files) if (!IsFileOnIpod(f)) need += SafeLength(f);
            long free = 0;
            try { free = _device.FreeBytes; } catch { }
            if (free > 0 && need > free - 2 * 1024 * 1024)
            {
                MessageBox.Show(this, "\"" + playlist + "\" needs " + Format.Size(need) + " more space, but the iPod has " + Format.Size(free) + " free.\n\nRemove some songs from the iPod first.",
                    "Not enough space", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            var results = new LibrarySong[files.Count];
            var existing = new HashSet<string>(SongsSnapshot().Select(s => SongKey(s.Info.DisplayArtist, s.Info.DisplayTitle(s.LocalPath), s.Info.Duration)));
            for (int i = 0; i < files.Count; i++)
            {
                int idx = i;
                EnqueueLoadFile(files[i], null, existing, audiobooks, song => results[idx] = song);
            }
            _jobs.Add(new Job
            {
                Title = (audiobooks ? "Audiobooks playlist" : "Playlist \"" + playlist + "\"") + " on the iPod",
                TouchesDevice = true,
                Work = (j, ct) => Task.Run(() =>
                {
                    var l = _lib ?? throw new IOException("The iPod was disconnected.");
                    var songs = results.Where(x => x != null).ToList();
                    lock (_libLock)
                    {
                        if (replace) l.SetPlaylist(playlist, songs, audiobooks ? 4 : 2);
                        else l.AddToPlaylist(playlist, songs, audiobooks ? 4 : 2);
                    }
                    j.Report("Playlist ready: " + songs.Count + (songs.Count == 1 ? " song" : " songs") + " (saved when all tasks finish)", 1);
                }, ct),
            });
            RefreshList();
            RefreshHeader();
        }

        internal void RemoveIpodPlaylist(string name)
        {
            if (_lib == null) return;
            _jobs.Add(new Job
            {
                Title = "Remove playlist \"" + name + "\" from the iPod",
                TouchesDevice = true,
                Work = (j, ct) => Task.Run(() =>
                {
                    var l = _lib ?? throw new IOException("The iPod was disconnected.");
                    lock (_libLock) l.DeletePlaylist(name);
                    j.Report("Removed (the songs stay on the iPod)", 1);
                }, ct),
            });
        }

        // ---------------- long audio ----------------

        internal async Task<YouTubeInfo> ReadVideoInfoAsync(string url, IProgress<(string, double)> progress, CancellationToken ct)
        {
            var yt = await _tools.EnsureYtDlpAsync(progress, ct).ConfigureAwait(false);
            return await new YouTubeClient(yt).GetInfoAsync(url, ct).ConfigureAwait(false);
        }

        private void OfferLongAudio(YouTubeInfo info)
        {
            var answer = MessageBox.Show(this,
                "\"" + info.VideoTitle + "\" is " + Format.Time(info.Duration) + " long.\n\n" +
                "Save it as long audio? It's a smaller file (about " + Format.Size(LongAudio.EstimateBytes(info.Duration, _settings.LongAudioKbps)) +
                "), the iPod remembers where you stopped, it stays out of shuffle, and it goes in your Audiobooks playlist.\n\n" +
                "Yes = long audio      No = load it as a normal song",
                "Long video", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
            if (answer == DialogResult.Yes) OpenLongAudio(info);
            else if (answer == DialogResult.No) ConfirmYouTube(info, info.SuggestTags());
        }

        private void OpenLongAudio(YouTubeInfo info)
        {
            using (var dlg = new LongAudioForm(this, info, _lib != null))
            {
                if (dlg.ShowDialog(this) != DialogResult.OK || dlg.Video == null) return;
                QueueLongAudio(dlg.Video, dlg.Tags, dlg.Options, dlg.LoadNow);
            }
        }

        private void QueueLongAudio(YouTubeInfo info, TrackInfo tags, LongAudioOptions options, bool loadNow)
        {
            _jobs.Add(new Job
            {
                Title = "Long audio: " + tags.DisplayTitle(),
                Work = async (j, ct) =>
                {
                    var p = new Progress<(string s, double f)>(x => j.Report(x.s, x.f));
                    var folder = LongAudio.FolderFor(_settings.MusicFolder, tags);
                    var files = await _pipe.DownloadLongAudioAsync(info, tags, options, folder, p, ct).ConfigureAwait(false);
                    var store = Playlists;
                    store.AddFiles(store.Audiobooks(), files);
                    j.Title = "Saved " + tags.DisplayTitle() + (files.Count > 1 ? " (" + files.Count + " parts)" : "");
                    j.Report("Saved to Audiobooks", 1);
                    BeginInvoke(new Action(() =>
                    {
                        RaiseLibraryChanged();
                        if (loadNow && _lib != null) QueueLoadIntoPlaylist(files, PlaylistStore.AudiobooksName, audiobooks: true, replace: false);
                    }));
                },
            });
        }
    }
}
