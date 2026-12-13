using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using ShuffleManager.Core.Database;
using ShuffleManager.Core.Library;

namespace ShuffleManager.UI
{
    /// <summary>Base for small dialogs: consistent font, padding, OK/Cancel row.</summary>
    internal class DialogBase : Form
    {
        protected readonly FlowLayoutPanel Buttons;
        protected readonly Button Ok, Cancel;

        protected DialogBase(string title, string okText = "OK")
        {
            Text = title;
            Font = Theme.Base;
            BackColor = Theme.Window;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = false;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            AutoScaleMode = AutoScaleMode.Font;
            Buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft, Height = 52, Padding = new Padding(12, 10, 12, 10), BackColor = Theme.Window };
            Ok = Theme.Button(okText, true);
            Ok.DialogResult = DialogResult.OK;
            Cancel = Theme.Button("Cancel");
            Cancel.DialogResult = DialogResult.Cancel;
            Buttons.Controls.Add(Ok);
            Buttons.Controls.Add(Cancel);
            Controls.Add(Buttons);
            AcceptButton = Ok;
            CancelButton = Cancel;
        }
    }

    /// <summary>Asks which shuffle generation this is, when it can't be detected.</summary>
    internal sealed class GenerationForm : DialogBase
    {
        public DbFormat Format { get; private set; }
        private readonly RadioButton _g12, _g34;

        public GenerationForm(DbFormat current = DbFormat.Unknown) : base("Which iPod shuffle is this?", "Use this")
        {
            ClientSize = new Size(520, 300);
            var intro = Theme.Label("The app couldn't tell which iPod shuffle this is. The two families store their song list differently, so please pick one:");
            intro.AutoSize = false;
            intro.SetBounds(16, 14, 488, 40);
            _g12 = new RadioButton { Text = "1st or 2nd generation", Font = Theme.Bold, AutoSize = true, Location = new Point(18, 64) };
            var d12 = Theme.Label("1st gen: white stick with a USB plug under the cap.\n2nd gen: small aluminium clip with a round control pad.", Theme.Small, Theme.Muted);
            d12.Location = new Point(38, 88);
            _g34 = new RadioButton { Text = "3rd or 4th generation", Font = Theme.Bold, AutoSize = true, Location = new Point(18, 140) };
            var d34 = Theme.Label("3rd gen: tiny aluminium clip with no buttons (controls on the earphone cable).\n4th gen: square clip with a round control pad and a VoiceOver button on top.", Theme.Small, Theme.Muted);
            d34.Location = new Point(38, 164);
            var note = Theme.Label("If you pick the wrong one, the iPod just shows no songs. Nothing is lost: change it under More ▸ Change iPod generation.", Theme.Small, Theme.Muted);
            note.AutoSize = false;
            note.SetBounds(16, 206, 488, 36);
            Controls.AddRange(new Control[] { intro, _g12, d12, _g34, d34, note });
            _g12.Checked = current == DbFormat.Gen12;
            _g34.Checked = current == DbFormat.Gen34;
            Ok.Click += (s, e) =>
            {
                if (!_g12.Checked && !_g34.Checked) { DialogResult = DialogResult.None; return; }
                Format = _g12.Checked ? DbFormat.Gen12 : DbFormat.Gen34;
            };
        }
    }

    /// <summary>Lists database backups to restore.</summary>
    internal sealed class BackupForm : DialogBase
    {
        public string Selected { get; private set; }

        public BackupForm(IReadOnlyList<string> backups) : base("Restore a backup of the song list", "Restore")
        {
            ClientSize = new Size(480, 330);
            var intro = Theme.Label("Pick the backup to restore. The current song list is backed up first, so you can undo this.");
            intro.AutoSize = false;
            intro.SetBounds(16, 12, 448, 36);
            var list = new ListBox { Location = new Point(16, 52), Size = new Size(448, 220), IntegralHeight = false };
            foreach (var b in backups)
            {
                int count = -1;
                try { count = ShuffleDatabase.Parse(File.ReadAllBytes(b)).Tracks.Count; } catch { }
                var label = File.GetLastWriteTime(b).ToString("ddd d MMM yyyy, HH:mm") + "   ·   " + (count >= 0 ? count + " songs" : "unreadable") + (b.EndsWith("iTunesSD.bak") ? "   (previous version)" : "");
                list.Items.Add(new KeyValuePair<string, string>(b, label));
            }
            list.DisplayMember = "Value";
            if (list.Items.Count > 0) list.SelectedIndex = 0;
            Controls.AddRange(new Control[] { intro, list });
            Ok.Click += (s, e) => Selected = list.SelectedItem is KeyValuePair<string, string> kv ? kv.Key : null;
        }
    }

    internal sealed class SettingsForm : DialogBase
    {
        public SettingsForm(Settings settings) : base("Settings", "Save")
        {
            ClientSize = new Size(600, 340);
            int y = 14;
            TextBox Row(string label, string value, string hint)
            {
                var l = Theme.Label(label, Theme.Bold); l.Location = new Point(16, y);
                var t = new TextBox { Location = new Point(16, y + 20), Width = 528, Text = value };
                var h = Theme.Label(hint, Theme.Small, Theme.Muted); h.Location = new Point(16, y + 44);
                Controls.AddRange(new Control[] { l, t, h });
                y += 66;
                return t;
            }
            var folder = Row("Downloads folder", settings.MusicFolder, "Songs from YouTube and artist search are saved here before they go onto the iPod.");
            var dl = Row("Artist search file names", settings.DownloadPattern, "Tokens: {Artist} {AlbumArtist} {Album} {Title} {Genre} {Year} {#} {##} {Disc}. Use \\ for folders.");
            var off = Row("Names when copying off the iPod", settings.OffloadPattern, "Default \"{Artist} - {Title}\". Add \"{Artist}\\{Album}\\\" in front to sort into folders.");
            var brl = Theme.Label("AAC quality when converting (kbps)", Theme.Bold); brl.Location = new Point(16, y);
            var br = new ComboBox { Location = new Point(16, y + 20), Width = 120, DropDownStyle = ComboBoxStyle.DropDownList };
            br.Items.AddRange(new object[] { "128", "192", "256", "320" });
            br.SelectedItem = settings.AacBitrate.ToString();
            if (br.SelectedIndex < 0) br.SelectedIndex = 2;
            Controls.AddRange(new Control[] { brl, br });
            var spoken = new CheckBox { Text = "Spoken song and playlist names on the iPod (uses Windows' built-in voice)", AutoSize = true, Location = new Point(160, y + 22), Checked = settings.SpokenNames };
            Controls.Add(spoken);
            Ok.Click += (s, e) =>
            {
                settings.SpokenNames = spoken.Checked;
                settings.MusicFolder = folder.Text.Trim();
                settings.DownloadPattern = dl.Text.Trim();
                settings.OffloadPattern = off.Text.Trim();
                settings.AacBitrate = int.Parse((string)br.SelectedItem);
                settings.Save();
            };
        }
    }

    /// <summary>Edits song details (used for YouTube downloads and songs on the iPod).</summary>
    internal sealed class TagEditorForm : DialogBase
    {
        public TrackInfo Result { get; private set; }
        private readonly TextBox _title, _artist, _album, _albumArtist, _track, _trackCount, _year;
        private readonly ComboBox _genre;
        private readonly PictureBox _cover;
        private byte[] _coverBytes;

        public TagEditorForm(TrackInfo info, string title, string sourceText, string okText, string saveAsText = null) : base(title, okText)
        {
            ClientSize = new Size(640, sourceText != null ? 420 : 370);
            int top = 14;
            if (sourceText != null)
            {
                var src = new Label { Text = sourceText, AutoSize = false, BackColor = Color.White, BorderStyle = BorderStyle.FixedSingle, Padding = new Padding(8, 6, 8, 6), ForeColor = Color.FromArgb(70, 70, 70) };
                src.SetBounds(16, top, 608, 44);
                Controls.Add(src);
                top += 58;
            }
            _coverBytes = info.Cover;
            _cover = new PictureBox { Location = new Point(16, top), Size = new Size(170, 170), SizeMode = PictureBoxSizeMode.Zoom, BackColor = Color.FromArgb(230, 230, 230), BorderStyle = BorderStyle.FixedSingle };
            ShowCover();
            var coverNote = Theme.Label(sourceText != null ? "Video thumbnail, cropped square" : "Cover art", Theme.Small, Theme.Muted);
            coverNote.Location = new Point(16, top + 174);
            var change = Theme.Button("Change…"); change.Location = new Point(16, top + 196);
            var remove = Theme.Button("Remove"); remove.Location = new Point(106, top + 196);
            change.Click += (s, e) =>
            {
                using (var d = new OpenFileDialog { Filter = "Images|*.jpg;*.jpeg;*.png", Title = "Choose cover art" })
                    if (d.ShowDialog(this) == DialogResult.OK) { _coverBytes = File.ReadAllBytes(d.FileName); ShowCover(); }
            };
            remove.Click += (s, e) => { _coverBytes = null; ShowCover(); };
            Controls.AddRange(new Control[] { _cover, coverNote, change, remove });

            int x = 206, w = 418, y = top;
            TextBox Field(string label, string value, int width = 0)
            {
                var l = Theme.Label(label); l.Location = new Point(x, y + 4);
                var t = new TextBox { Location = new Point(x + 96, y), Width = width > 0 ? width : w - 96, Text = value ?? "" };
                Controls.Add(l); Controls.Add(t);
                y += 32;
                return t;
            }
            _title = Field("Title", info.Title);
            _artist = Field("Artist", info.Artist);
            _album = Field("Album", info.Album);
            _albumArtist = Field("Album artist", info.AlbumArtist);
            var tl = Theme.Label("Track #"); tl.Location = new Point(x, y + 4);
            _track = new TextBox { Location = new Point(x + 96, y), Width = 50, Text = info.TrackNumber > 0 ? info.TrackNumber.ToString() : "" };
            var of = Theme.Label("of", null, Theme.Muted); of.Location = new Point(x + 152, y + 4);
            _trackCount = new TextBox { Location = new Point(x + 174, y), Width = 50, Text = info.TrackCount > 0 ? info.TrackCount.ToString() : "" };
            Controls.AddRange(new Control[] { tl, _track, of, _trackCount });
            y += 32;
            var gl = Theme.Label("Genre"); gl.Location = new Point(x, y + 4);
            _genre = new ComboBox { Location = new Point(x + 96, y), Width = w - 96, Text = info.Genre ?? "" };
            _genre.Items.AddRange(new object[] { "Alternative", "Blues", "Classical", "Country", "Dance", "Electronic", "Folk", "Hip-Hop", "Indie", "Jazz", "Latin", "Metal", "Pop", "R&B", "Reggae", "Rock", "Soul", "Soundtrack", "World", "Podcast", "Audiobook" });
            Controls.AddRange(new Control[] { gl, _genre });
            y += 32;
            _year = Field("Year", info.Year > 0 ? info.Year.ToString() : "", 70);
            if (saveAsText != null)
            {
                var sl = Theme.Label("Save as"); sl.Location = new Point(x, y + 4);
                var sv = Theme.Label(saveAsText, null, Color.FromArgb(85, 85, 85)); sv.Location = new Point(x + 96, y + 4); sv.MaximumSize = new Size(w - 96, 40);
                Controls.AddRange(new Control[] { sl, sv });
            }
            Ok.Click += (s, e) =>
            {
                if (string.IsNullOrWhiteSpace(_title.Text)) { MessageBox.Show(this, "Please enter a title.", Text); DialogResult = DialogResult.None; return; }
                var r = info.Clone();
                r.Title = _title.Text.Trim();
                r.Artist = _artist.Text.Trim();
                r.Album = _album.Text.Trim();
                r.AlbumArtist = _albumArtist.Text.Trim();
                r.Genre = _genre.Text.Trim();
                r.TrackNumber = uint.TryParse(_track.Text, out var tn) ? tn : 0;
                r.TrackCount = uint.TryParse(_trackCount.Text, out var tc) ? tc : 0;
                r.Year = uint.TryParse(_year.Text, out var yr) ? yr : 0;
                r.Cover = _coverBytes;
                r.CoverMime = _coverBytes != null ? TagService.GuessMime(_coverBytes) : null;
                Result = r;
            };
            Shown += (s, e) => { _title.Focus(); _title.SelectAll(); };
        }

        private void ShowCover()
        {
            _cover.Image?.Dispose();
            _cover.Image = null;
            if (_coverBytes == null) return;
            try { using (var ms = new MemoryStream(_coverBytes)) _cover.Image = new Bitmap(Image.FromStream(ms)); } catch { }
        }
    }
}
