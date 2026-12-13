using System;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Windows.Forms;
using ShuffleManager.Core.Library;
using ShuffleManager.Core.Media;

namespace ShuffleManager.UI
{
    /// <summary>Long YouTube audio: paste a link, check the details, choose how to split it.</summary>
    internal sealed class LongAudioForm : DialogBase
    {
        private readonly MainForm _main;
        private readonly TextBox _link, _title, _speaker;
        private readonly Button _read;
        private readonly Label _about, _size;
        private readonly RadioButton _whole, _chapters, _parts;
        private readonly CheckBox _loadNow;
        private CancellationTokenSource _cts;

        public YouTubeInfo Video { get; private set; }
        public TrackInfo Tags { get; private set; }
        public LongAudioOptions Options { get; private set; }
        public bool LoadNow { get; private set; }

        public LongAudioForm(MainForm main, YouTubeInfo info, bool ipodConnected) : base("Long audio from YouTube", "Download")
        {
            _main = main;
            ClientSize = new Size(600, 452);
            int y = 14;
            var intro = Theme.Label("For talks, lectures, podcasts and audiobooks. Saved as small spoken-word files that remember where you stopped and stay out of shuffle. Only download what you have the rights to.", Theme.Small, Theme.Muted);
            intro.AutoSize = false; intro.SetBounds(16, y, 568, 34);
            y += 40;
            var ll = Theme.Label("YouTube link", Theme.Bold); ll.Location = new Point(16, y);
            _link = new TextBox { Location = new Point(16, y + 20), Width = 470 };
            MainForm.SetCue(_link, "Paste a link to a long video");
            _read = Theme.Button("Read", true); _read.Location = new Point(494, y + 18); _read.Width = 90;
            _read.Click += (s, e) => ReadInfo();
            _link.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; ReadInfo(); } };
            y += 52;
            _about = Theme.Label("", Theme.Small, Theme.Muted); _about.AutoSize = false; _about.SetBounds(16, y, 568, 36);
            y += 40;
            var tl = Theme.Label("Title", Theme.Bold); tl.Location = new Point(16, y);
            _title = new TextBox { Location = new Point(16, y + 20), Width = 568 };
            y += 50;
            var sl = Theme.Label("Speaker or channel (used as the artist)", Theme.Bold); sl.Location = new Point(16, y);
            _speaker = new TextBox { Location = new Point(16, y + 20), Width = 568 };
            y += 54;
            var spl = Theme.Label("Split into", Theme.Bold); spl.Location = new Point(16, y);
            _whole = new RadioButton { Text = "One file", AutoSize = true, Location = new Point(18, y + 22) };
            _chapters = new RadioButton { Text = "One file per chapter", AutoSize = true, Location = new Point(118, y + 22) };
            _parts = new RadioButton { Text = "30-minute parts (skip button jumps ahead)", AutoSize = true, Location = new Point(276, y + 22) };
            var pick = main.AppSettings.LongAudioSplit;
            (pick == "Whole" ? _whole : pick == "Parts" ? _parts : _chapters).Checked = true;
            foreach (var r in new[] { _whole, _chapters, _parts }) r.CheckedChanged += (s, e) => UpdateSize();
            y += 52;
            _size = Theme.Label("", Theme.Small, Theme.Muted); _size.AutoSize = false; _size.SetBounds(16, y, 568, 34);
            y += 36;
            _loadNow = new CheckBox { Text = "Load onto the iPod after downloading (into its Audiobooks playlist)", AutoSize = true, Location = new Point(18, y), Checked = ipodConnected, Enabled = ipodConnected };
            y += 26;
            var where = Theme.Label("Saved in your music folder under Audiobooks, and added to the saved Audiobooks playlist.", Theme.Small, Theme.Muted);
            where.Location = new Point(16, y);
            Controls.AddRange(new Control[] { intro, ll, _link, _read, _about, tl, _title, sl, _speaker, spl, _whole, _chapters, _parts, _size, _loadNow, where });

            Ok.Enabled = false;
            Ok.Click += (s, e) =>
            {
                if (Video == null || string.IsNullOrWhiteSpace(_title.Text)) { DialogResult = DialogResult.None; return; }
                var tags = LongAudio.SuggestTags(Video);
                tags.Title = tags.Album = _title.Text.Trim();
                tags.Artist = tags.AlbumArtist = string.IsNullOrWhiteSpace(_speaker.Text) ? null : _speaker.Text.Trim();
                Tags = tags;
                Options = CurrentOptions();
                LoadNow = _loadNow.Checked && _loadNow.Enabled;
                _main.AppSettings.LongAudioSplit = _whole.Checked ? "Whole" : _parts.Checked ? "Parts" : "Chapters";
                _main.AppSettings.Save();
            };
            FormClosed += (s, e) => _cts?.Cancel();
            if (info != null) ShowVideo(info);
            else _about.Text = "Paste a link and press Read.";
        }

        private LongAudioOptions CurrentOptions() => new LongAudioOptions
        {
            Split = _whole.Checked ? LongAudioSplit.Whole : _parts.Checked ? LongAudioSplit.Parts : LongAudioSplit.Chapters,
            Kbps = _main.AppSettings.LongAudioKbps,
        };

        private async void ReadInfo()
        {
            var url = (_link.Text ?? "").Trim();
            if (!Uri.TryCreate(url, UriKind.Absolute, out _)) { _about.Text = "That doesn't look like a link."; return; }
            _cts?.Cancel();
            _cts = new CancellationTokenSource();
            _read.Enabled = false;
            _about.Text = "Reading the video's details…";
            try
            {
                var info = await _main.ReadVideoInfoAsync(url, new Progress<(string s, double f)>(p => _about.Text = p.s + "…"), _cts.Token);
                if (IsDisposed) return;
                ShowVideo(info);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { if (!IsDisposed) _about.Text = "Couldn't read that video: " + ex.Message; }
            finally { if (!IsDisposed) _read.Enabled = true; }
        }

        private void ShowVideo(YouTubeInfo info)
        {
            Video = info;
            if (string.IsNullOrEmpty(_link.Text)) _link.Text = info.Url ?? "";
            var tags = LongAudio.SuggestTags(info);
            _title.Text = tags.Title;
            _speaker.Text = tags.Artist ?? "";
            _about.Text = "\"" + info.VideoTitle + "\" · " + (info.Channel ?? "unknown channel") + " · " + Format.Time(info.Duration) +
                (info.Chapters.Count > 1 ? " · " + info.Chapters.Count + " chapters" : " · no chapters");
            _chapters.Enabled = info.Chapters.Count > 1;
            if (!_chapters.Enabled && _chapters.Checked) _parts.Checked = true;
            _chapters.Text = info.Chapters.Count > 1 ? "One file per chapter (" + info.Chapters.Count + ")" : "One file per chapter (none)";
            Ok.Enabled = true;
            UpdateSize();
        }

        private void UpdateSize()
        {
            if (Video == null) { _size.Text = ""; return; }
            var o = CurrentOptions();
            var parts = LongAudio.PlanParts(Video.Duration, Video.Chapters.Select(c => new YouTubeChapter { Title = c.Title, Start = c.Start, End = c.End }).ToList(), o);
            _size.Text = "About " + Format.Size(LongAudio.EstimateBytes(Video.Duration, o.Kbps)) + " (" + o.Kbps + " kbps mono)" +
                (parts.Count > 1 ? " in " + parts.Count + " files" : " in one file") + ".";
        }
    }
}
