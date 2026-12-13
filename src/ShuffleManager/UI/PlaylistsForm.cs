using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using ShuffleManager.Core;
using ShuffleManager.Core.Library;

namespace ShuffleManager.UI
{
    /// <summary>
    /// Saved playlists on the PC. Make and fill playlists from files, folders and downloads; with the
    /// iPod plugged in, "Load onto iPod" copies what's missing and creates the playlist on the iPod.
    /// </summary>
    internal sealed class PlaylistsForm : Form
    {
        private readonly MainForm _main;
        private readonly ListBox _lists;
        private readonly ListView _songs;
        private readonly Label _title, _summary, _ipodState;
        private readonly Button _new, _rename, _delete, _addFiles, _addFolder, _remove, _load, _removeFromIpod;
        private List<SavedPlaylist> _all = new List<SavedPlaylist>();
        private SavedPlaylist _current;
        private int _fillVersion;

        public PlaylistsForm(MainForm main)
        {
            _main = main;
            Text = "Saved playlists";
            Font = Theme.Base;
            BackColor = Theme.Window;
            Size = new Size(980, 620);
            MinimumSize = new Size(760, 440);
            StartPosition = FormStartPosition.CenterParent;
            ShowIcon = false;

            // ---------- left: playlists ----------
            var left = new Panel { Dock = DockStyle.Left, Width = 260, BackColor = Theme.SidePanel, Padding = new Padding(10) };
            var lt = Theme.Label("PLAYLISTS ON THIS PC", Theme.Caps, Theme.Muted); lt.Dock = DockStyle.Top; lt.Padding = new Padding(2, 0, 0, 6);
            _lists = new ListBox { Dock = DockStyle.Fill, BorderStyle = BorderStyle.None, BackColor = Theme.SidePanel, DrawMode = DrawMode.OwnerDrawFixed, ItemHeight = 44, IntegralHeight = false };
            _lists.DrawItem += DrawList;
            _lists.SelectedIndexChanged += (s, e) => ShowPlaylist(_lists.SelectedItem as SavedPlaylist);
            var lb = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 40, Padding = new Padding(0, 6, 0, 0), WrapContents = false };
            _new = Theme.Button("+ New"); _rename = Theme.Button("Rename"); _delete = Theme.Button("Delete");
            _new.Click += (s, e) => NewPlaylist();
            _rename.Click += (s, e) => RenamePlaylist();
            _delete.Click += (s, e) => DeletePlaylist();
            lb.Controls.AddRange(new Control[] { _new, _rename, _delete });
            left.Controls.Add(_lists);
            left.Controls.Add(lt);
            left.Controls.Add(lb);

            // ---------- right: songs ----------
            var right = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Panel };
            var head = new Panel { Dock = DockStyle.Top, Height = 58, Padding = new Padding(14, 8, 14, 4) };
            _title = Theme.Label("", Theme.Title); _title.Location = new Point(14, 8);
            _ipodState = Theme.Label("", Theme.Small, Theme.Muted); _ipodState.Location = new Point(16, 34);
            head.Controls.AddRange(new Control[] { _title, _ipodState });

            var tools = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 42, Padding = new Padding(10, 6, 10, 4), BackColor = Color.FromArgb(247, 247, 247), WrapContents = false };
            _addFiles = Theme.Button("Add files…"); _addFolder = Theme.Button("Add folder…"); _remove = Theme.Button("Remove from playlist");
            _addFiles.Click += (s, e) => AddFiles();
            _addFolder.Click += (s, e) => AddFolder();
            _remove.Click += (s, e) => RemoveSelected();
            var hint = Theme.Label("or drag files and folders here", Theme.Small, Theme.Muted); hint.Margin = new Padding(10, 9, 0, 0);
            tools.Controls.AddRange(new Control[] { _addFiles, _addFolder, _remove, hint });

            _songs = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, HideSelection = false, BorderStyle = BorderStyle.None, AllowDrop = true, Font = Theme.Base };
            _songs.Columns.Add("#", 36, HorizontalAlignment.Right);
            _songs.Columns.Add("Title", 260);
            _songs.Columns.Add("Artist", 160);
            _songs.Columns.Add("Time", 60, HorizontalAlignment.Right);
            _songs.Columns.Add("On iPod", 70);
            _songs.DragEnter += (s, e) => e.Effect = e.Data.GetDataPresent(DataFormats.FileDrop) && _current != null ? DragDropEffects.Copy : DragDropEffects.None;
            _songs.DragDrop += (s, e) => { if (e.Data.GetData(DataFormats.FileDrop) is string[] p) AddPaths(p); };
            _songs.KeyDown += (s, e) => { if (e.KeyCode == Keys.Delete) RemoveSelected(); };
            _songs.SelectedIndexChanged += (s, e) => _remove.Enabled = _songs.SelectedItems.Count > 0;

            var bottom = new Panel { Dock = DockStyle.Bottom, Height = 56, BackColor = Theme.Panel, Padding = new Padding(14, 10, 14, 10) };
            _summary = Theme.Label("", Theme.Small, Theme.Muted); _summary.AutoSize = false; _summary.AutoEllipsis = true; _summary.Location = new Point(14, 20); _summary.Height = 18;
            _load = Theme.Button("Load onto iPod", true); _load.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            _removeFromIpod = Theme.Button("Remove playlist from iPod"); _removeFromIpod.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            _load.Click += (s, e) => { if (_current != null) { _main.LoadPlaylistOntoIpod(_current); RefreshIpodState(); } };
            _removeFromIpod.Click += (s, e) =>
            {
                if (_current == null) return;
                if (MessageBox.Show(this, "Remove the playlist \"" + _current.Name + "\" from the iPod? Its songs stay on the iPod.", "Remove playlist", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) == DialogResult.OK)
                    _main.RemoveIpodPlaylist(_current.Name);
            };
            bottom.Controls.AddRange(new Control[] { _summary, _removeFromIpod, _load });
            bottom.Resize += (s, e) =>
            {
                _load.Location = new Point(bottom.Width - _load.Width - 14, 12);
                _removeFromIpod.Location = new Point(_load.Left - _removeFromIpod.Width - 8, 12);
                _summary.Width = Math.Max(100, _removeFromIpod.Left - 24);
            };

            right.Controls.Add(_songs);
            right.Controls.Add(tools);
            right.Controls.Add(head);
            right.Controls.Add(bottom);

            Controls.Add(right);
            Controls.Add(left);

            _main.LibraryChanged += OnLibraryChanged;
            FormClosed += (s, e) => _main.LibraryChanged -= OnLibraryChanged;
            Load += (s, e) => { ReloadLists(null); };
        }

        private void OnLibraryChanged()
        {
            if (IsDisposed) return;
            if (InvokeRequired) { BeginInvoke(new Action(OnLibraryChanged)); return; }
            ReloadLists(_current?.Name);
        }

        private void ReloadLists(string select)
        {
            try { _all = _main.Playlists.LoadAll(); }
            catch (Exception ex) { _all = new List<SavedPlaylist>(); _summary.Text = "Couldn't read the playlists folder: " + ex.Message; }
            _lists.BeginUpdate();
            _lists.Items.Clear();
            foreach (var p in _all) _lists.Items.Add(p);
            _lists.EndUpdate();
            var idx = select == null ? -1 : _all.FindIndex(p => string.Equals(p.Name, select, StringComparison.OrdinalIgnoreCase));
            if (idx < 0 && _all.Count > 0) idx = 0;
            if (idx >= 0) { _lists.SelectedIndex = idx; ShowPlaylist(_all[idx]); } else ShowPlaylist(null);
        }

        private void DrawList(object sender, DrawItemEventArgs e)
        {
            if (e.Index < 0) return;
            var p = (SavedPlaylist)_lists.Items[e.Index];
            bool sel = (e.State & DrawItemState.Selected) != 0;
            using (var b = new SolidBrush(sel ? Theme.Selection : Theme.SidePanel)) e.Graphics.FillRectangle(b, e.Bounds);
            if (sel) using (var b = new SolidBrush(Theme.Accent)) e.Graphics.FillRectangle(b, e.Bounds.X, e.Bounds.Y, 3, e.Bounds.Height);
            var name = (p.IsAudiobooks ? "🎧 " : "♪ ") + p.Name;
            var onIpod = _main.IpodPlaylists().Any(x => string.Equals(x.name, p.Name, StringComparison.OrdinalIgnoreCase));
            var sub = p.Files.Count + (p.Files.Count == 1 ? " item" : " items") + (onIpod ? " · on iPod" : "");
            TextRenderer.DrawText(e.Graphics, name, Theme.Bold, new Rectangle(e.Bounds.X + 12, e.Bounds.Y + 5, e.Bounds.Width - 16, 18), Color.FromArgb(27, 27, 27), TextFormatFlags.EndEllipsis | TextFormatFlags.Left);
            TextRenderer.DrawText(e.Graphics, sub, Theme.Small, new Rectangle(e.Bounds.X + 12, e.Bounds.Y + 23, e.Bounds.Width - 16, 16), onIpod ? Theme.Good : Theme.Muted, TextFormatFlags.EndEllipsis | TextFormatFlags.Left);
        }

        private void ShowPlaylist(SavedPlaylist p)
        {
            _current = p;
            bool on = p != null;
            _rename.Enabled = _delete.Enabled = _addFiles.Enabled = _addFolder.Enabled = on;
            _rename.Enabled = _delete.Enabled = on && !(p.IsAudiobooks && p.Name.Equals(PlaylistStore.AudiobooksName, StringComparison.OrdinalIgnoreCase));
            _remove.Enabled = false;
            _title.Text = on ? p.Name : "No playlists yet. Press + New to make one.";
            FillSongs();
            RefreshIpodState();
        }

        /// <summary>Fills the song list; tags are read in the background so big playlists open fast.</summary>
        private async void FillSongs()
        {
            int version = ++_fillVersion;
            _songs.BeginUpdate();
            _songs.Items.Clear();
            var p = _current;
            if (p != null)
                for (int i = 0; i < p.Files.Count; i++)
                    _songs.Items.Add(new ListViewItem(new[] { (i + 1).ToString(), Path.GetFileNameWithoutExtension(p.Files[i]), "", "", "" }) { Tag = p.Files[i] });
            _songs.EndUpdate();
            if (p == null) { UpdateSummary(null); return; }
            var files = p.Files.ToList();
            var rows = await Task.Run(() => files.Select(f =>
            {
                if (!File.Exists(f)) return (f, (TrackInfo)null, false, 0L);
                TrackInfo info = null;
                try { info = TagService.Read(f); } catch { }
                return (f, info, _main.IsFileOnIpod(f, info), new FileInfo(f).Length);
            }).ToList());
            if (IsDisposed || version != _fillVersion) return;
            _songs.BeginUpdate();
            for (int i = 0; i < rows.Count && i < _songs.Items.Count; i++)
            {
                var (f, info, onIpod, _) = rows[i];
                var it = _songs.Items[i];
                if (info == null && !File.Exists(f)) { it.SubItems[1].Text += "  (file missing)"; it.ForeColor = Theme.Bad; continue; }
                if (info == null) continue;
                it.SubItems[1].Text = info.DisplayTitle(f);
                it.SubItems[2].Text = info.DisplayArtist;
                it.SubItems[3].Text = info.Duration > TimeSpan.Zero ? Format.Time(info.Duration) : "";
                it.SubItems[4].Text = onIpod ? "✓" : "";
            }
            _songs.EndUpdate();
            UpdateSummary(rows);
        }

        private void UpdateSummary(List<(string f, TrackInfo info, bool onIpod, long size)> rows)
        {
            if (_current == null || rows == null) { _summary.Text = _current == null ? "" : "Reading songs…"; return; }
            long total = rows.Sum(r => r.size);
            long toCopy = rows.Where(r => !r.onIpod).Sum(r => r.size);
            int on = rows.Count(r => r.onIpod), missing = rows.Count(r => r.info == null && !File.Exists(r.f));
            var lib = _main.CurrentLibrary;
            long free = 0;
            try { free = lib?.Device.FreeBytes ?? 0; } catch { }
            var len = TimeSpan.FromTicks(rows.Where(r => r.info != null).Sum(r => r.info.Duration.Ticks));
            _summary.Text = rows.Count + " items · " + Format.Time(len) + " · " + Format.Size(total) +
                (lib != null ? " · " + on + " already on the iPod · " + Format.Size(toCopy) + " to copy · iPod has " + Format.Size(free) + " free" : "") +
                (missing > 0 ? " · " + missing + " files missing" : "");
            _summary.ForeColor = lib != null && toCopy > free ? Theme.Bad : Theme.Muted;
        }

        private void RefreshIpodState()
        {
            var lib = _main.CurrentLibrary;
            _load.Enabled = lib != null && _current != null && _current.Files.Count > 0;
            var onIpod = _current == null ? default((string, bool, int)?) : _main.IpodPlaylists().Where(x => string.Equals(x.name, _current.Name, StringComparison.OrdinalIgnoreCase)).Select(x => ((string, bool, int)?)x).FirstOrDefault();
            _removeFromIpod.Enabled = lib != null && onIpod != null;
            _ipodState.Text = lib == null ? "Plug in your iPod to load this playlist onto it."
                : onIpod != null ? "On the iPod as a " + (onIpod.Value.Item2 ? "audiobook list" : "playlist") + " with " + onIpod.Value.Item3 + " songs. Load again to update it."
                : "Not on the iPod yet.";
            _ipodState.ForeColor = onIpod != null ? Theme.Good : Theme.Muted;
            _lists.Invalidate();
        }

        private void NewPlaylist()
        {
            var name = Ask("New playlist", "Name", "");
            if (name == null) return;
            try { var p = _main.Playlists.Create(name); ReloadLists(p.Name); }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, "New playlist", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
        }

        private void RenamePlaylist()
        {
            if (_current == null) return;
            var name = Ask("Rename playlist", "New name", _current.Name);
            if (name == null || name == _current.Name) return;
            try { _main.Playlists.Rename(_current, name); ReloadLists(name); }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, "Rename", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
        }

        private void DeletePlaylist()
        {
            if (_current == null) return;
            if (MessageBox.Show(this, "Delete the saved playlist \"" + _current.Name + "\"? The song files stay on your PC, and the iPod isn't changed.", "Delete playlist",
                    MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
            try { _main.Playlists.Delete(_current); ReloadLists(null); }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, "Delete", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
        }

        private void AddFiles()
        {
            using (var d = new OpenFileDialog { Multiselect = true, Title = "Add songs to " + _current?.Name, Filter = "Audio|*.mp3;*.m4a;*.m4b;*.aac;*.wav;*.flac;*.ogg;*.opus;*.wma;*.aiff;*.aif|All files|*.*" })
                if (d.ShowDialog(this) == DialogResult.OK) AddPaths(d.FileNames);
        }

        private void AddFolder()
        {
            using (var d = new FolderBrowserDialog { Description = "Add every song in a folder (and its subfolders)" })
                if (d.ShowDialog(this) == DialogResult.OK) AddPaths(new[] { d.SelectedPath });
        }

        private void AddPaths(IEnumerable<string> paths)
        {
            if (_current == null) return;
            try
            {
                int n = _main.Playlists.AddFiles(_current, paths);
                _main.SetStatus(n == 0 ? "Nothing new to add to \"" + _current.Name + "\"." : "Added " + n + (n == 1 ? " song" : " songs") + " to \"" + _current.Name + "\".");
                ReloadLists(_current.Name);
            }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, "Add songs", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
        }

        private void RemoveSelected()
        {
            if (_current == null || _songs.SelectedItems.Count == 0) return;
            var files = _songs.SelectedItems.Cast<ListViewItem>().Select(i => (string)i.Tag).ToList();
            _main.Playlists.RemoveFiles(_current, files);
            ReloadLists(_current.Name);
        }

        private string Ask(string title, string label, string value)
        {
            using (var f = new AskForm(title, label, value))
                return f.ShowDialog(this) == DialogResult.OK && !string.IsNullOrWhiteSpace(f.Value) ? f.Value.Trim() : null;
        }

        private sealed class AskForm : DialogBase
        {
            private readonly TextBox _box;
            public string Value => _box.Text;
            public AskForm(string title, string label, string value) : base(title, "OK")
            {
                ClientSize = new Size(380, 130);
                var l = Theme.Label(label, Theme.Bold); l.Location = new Point(16, 14);
                _box = new TextBox { Location = new Point(16, 36), Width = 348, Text = value ?? "" };
                Controls.AddRange(new Control[] { l, _box });
                Shown += (s, e) => { _box.Focus(); _box.SelectAll(); };
            }
        }
    }
}
