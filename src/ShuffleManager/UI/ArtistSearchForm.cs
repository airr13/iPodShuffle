using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using ShuffleManager.Core.Library;
using ShuffleManager.Core.Media;

namespace ShuffleManager.UI
{
    /// <summary>
    /// Find music by artist: discography from MusicBrainz (tags, track numbers, covers), audio found on
    /// YouTube Music via yt-dlp. Ticked songs download to the PC first, then optionally load onto the iPod.
    /// </summary>
    internal sealed class ArtistSearchForm : Form
    {
        private sealed class AlbumEntry
        {
            public MbReleaseGroup Rg;
            public MbAlbumDetails Details;
            public List<TrackRow> Tracks = new List<TrackRow>();
            public bool Loaded, Loading;
            public Image Cover;
            public bool IsTopSongs;
            public string Title => IsTopSongs ? "Top songs" : Rg.Title;
            public int SelectedCount => Tracks.Count(t => t.Checked);
        }

        private sealed class TrackRow
        {
            public AlbumEntry Album;
            public int Disc, Number, TrackCount;
            public string Title, Artist;
            public TimeSpan Length;
            public SearchEntry Match;
            public List<SearchEntry> Alternatives = new List<SearchEntry>();
            public MatchQuality Quality;
            public bool Searched, Searching, Checked, OnIpod, OnPc;
            public string Note;
        }

        private readonly MainForm _main;
        private readonly Settings _settings;
        private readonly ToolManager _tools;
        private readonly MusicBrainzClient _mb = new MusicBrainzClient();
        private readonly SemaphoreSlim _searchGate = new SemaphoreSlim(2, 2);
        private CancellationTokenSource _cts = new CancellationTokenSource();
        private List<MbArtist> _artists = new List<MbArtist>();
        private MbArtist _artist;
        private readonly List<AlbumEntry> _albums = new List<AlbumEntry>();
        private AlbumEntry _topSongs;
        private string _tab = "Albums";
        private AlbumEntry _current;

        private TextBox _query, _saveTo;
        private Button _btnSearch, _btnDownload, _btnSelectAll, _btnChoose, _btnPreview, _btnBrowse;
        private RadioButton _tAlbums, _tSingles, _tTop;
        private ComboBox _artistPick;
        private Label _found, _albumTitle, _albumSub, _summary, _note;
        private ListBox _albumList;
        private ListView _tracks;
        private PictureBox _albumCover;
        private CheckBox _loadAfter;
        private bool _suppressCheck;

        public ArtistSearchForm(MainForm main, Settings settings, ToolManager tools)
        {
            _main = main;
            _settings = settings;
            _tools = tools;
            Text = "Find music by artist";
            Font = Theme.Base;
            BackColor = Theme.Window;
            Size = new Size(1160, 720);
            MinimumSize = new Size(900, 520);
            StartPosition = FormStartPosition.CenterParent;
            ShowIcon = false;
            BuildUi();
            FormClosed += (s, e) => _cts.Cancel();
        }

        private void BuildUi()
        {
            // ---------- top ----------
            var top = new Panel { Dock = DockStyle.Top, Height = 54, BackColor = Theme.Panel, Padding = new Padding(14, 12, 14, 10) };
            var al = Theme.Label("Artist", null, Theme.Muted); al.Location = new Point(14, 18);
            _query = new TextBox { Location = new Point(62, 14), Width = 280, Font = new Font("Segoe UI", 10f) };
            MainForm.SetCue(_query, "Type an artist name");
            _query.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; Search(); } };
            _btnSearch = Theme.Button("Search", true); _btnSearch.Location = new Point(350, 12);
            _btnSearch.Click += (s, e) => Search();
            var show = Theme.Label("Show", null, Theme.Muted); show.Location = new Point(440, 18);
            _tAlbums = Tab("Albums", 480); _tSingles = Tab("Singles & EPs", 560); _tTop = Tab("Top songs", 670);
            _tAlbums.Checked = true;
            _artistPick = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 230, Visible = false, Anchor = AnchorStyles.Top | AnchorStyles.Right };
            _artistPick.SelectedIndexChanged += (s, e) => { if (_artistPick.SelectedItem is MbArtist a && a != _artist) LoadArtist(a); };
            _found = Theme.Label("", Theme.Small, Theme.Muted);
            _found.AutoSize = false;
            _found.AutoEllipsis = true;
            _found.Size = new Size(330, 34);
            _found.TextAlign = ContentAlignment.MiddleRight;
            _found.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            top.Controls.AddRange(new Control[] { al, _query, _btnSearch, show, _tAlbums, _tSingles, _tTop, _artistPick, _found });
            top.Resize += (s, e) =>
            {
                _found.Location = new Point(top.Width - _found.Width - 14, 10);
                _artistPick.Location = new Point(Math.Max(770, _found.Left - _artistPick.Width - 12), 14);
            };

            // ---------- bottom ----------
            var bottom = new Panel { Dock = DockStyle.Bottom, Height = 84, BackColor = Theme.Panel, Padding = new Padding(14, 10, 14, 6) };
            var sl = Theme.Label("Save to", null, Theme.Muted); sl.Location = new Point(14, 18);
            _saveTo = new TextBox { Location = new Point(70, 14), Width = 380, ReadOnly = true, BackColor = Color.White };
            _btnBrowse = Theme.Button("Browse…"); _btnBrowse.Location = new Point(458, 12);
            _btnBrowse.Click += (s, e) => ChooseFolder();
            _loadAfter = new CheckBox { Text = "Load onto iPod after download", AutoSize = true, Location = new Point(560, 17), Checked = _settings.LoadAfterDownload };
            _loadAfter.CheckedChanged += (s, e) => { _settings.LoadAfterDownload = _loadAfter.Checked; _settings.Save(); };
            _summary = Theme.Label("", Theme.Small, Theme.Muted); _summary.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            _btnDownload = Theme.Button("Download", true); _btnDownload.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            _btnDownload.Click += (s, e) => Download();
            _note = Theme.Label("Songs download to your PC first, fully tagged, and then load onto the iPod from there. Only download music you have the rights to.", Theme.Small, Theme.Muted);
            _note.Location = new Point(14, 54);
            bottom.Controls.AddRange(new Control[] { sl, _saveTo, _btnBrowse, _loadAfter, _summary, _btnDownload, _note });
            bottom.Resize += (s, e) =>
            {
                _btnDownload.Location = new Point(bottom.Width - _btnDownload.Width - 14, 12);
                _summary.Location = new Point(_btnDownload.Left - _summary.Width - 12, 19);
            };
            UpdateSaveTo();

            // ---------- body ----------
            // SplitterDistance is set once the form has its real size: on the 150 px default it throws.
            var split = new SplitContainer { Dock = DockStyle.Fill, FixedPanel = FixedPanel.Panel1, BackColor = Theme.Border, SplitterWidth = 1 };
            Load += (s, e) => { try { split.SplitterDistance = Math.Min(360, Math.Max(200, split.Width / 3)); } catch (InvalidOperationException) { } };
            split.Panel1.BackColor = Theme.SidePanel;
            split.Panel2.BackColor = Theme.Panel;

            var albumsHeader = Theme.Label("  ALBUMS · TICK TO DOWNLOAD ALL", Theme.Caps, Theme.Muted);
            albumsHeader.Dock = DockStyle.Top; albumsHeader.AutoSize = false; albumsHeader.Height = 28; albumsHeader.TextAlign = ContentAlignment.MiddleLeft;
            _albumList = new ListBox { Dock = DockStyle.Fill, DrawMode = DrawMode.OwnerDrawFixed, ItemHeight = 62, BorderStyle = BorderStyle.None, BackColor = Theme.SidePanel, IntegralHeight = false };
            _albumList.DrawItem += DrawAlbum;
            _albumList.MouseDown += AlbumMouseDown;
            _albumList.SelectedIndexChanged += (s, e) => { if (_albumList.SelectedItem is AlbumEntry a) ShowAlbum(a); };
            split.Panel1.Controls.Add(_albumList);
            split.Panel1.Controls.Add(albumsHeader);

            var head = new Panel { Dock = DockStyle.Top, Height = 92, Padding = new Padding(12) };
            _albumCover = new PictureBox { Location = new Point(12, 12), Size = new Size(68, 68), SizeMode = PictureBoxSizeMode.Zoom, BackColor = Color.FromArgb(230, 230, 230) };
            _albumTitle = Theme.Label("Search for an artist to begin", new Font("Segoe UI Semibold", 12.5f)); _albumTitle.Location = new Point(92, 18);
            _albumSub = Theme.Label("Albums and singles come from MusicBrainz; audio is found on YouTube Music.", Theme.Small, Theme.Muted); _albumSub.Location = new Point(94, 48);
            _btnSelectAll = Theme.Button("Select all"); _btnSelectAll.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            _btnChoose = Theme.Button("Choose audio…"); _btnChoose.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            _btnPreview = Theme.Button("▶ Preview"); _btnPreview.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            _btnSelectAll.Click += (s, e) => { if (_current != null) { bool all = _current.Tracks.All(t => t.Checked); foreach (var t in _current.Tracks) t.Checked = !all; ShowTracks(); } };
            _btnChoose.Click += (s, e) => ChooseAudio();
            _btnPreview.Click += (s, e) => { var t = SelectedTrack(); if (t?.Match != null) Process.Start(t.Match.Url.StartsWith("http") ? t.Match.Url : "https://www.youtube.com/watch?v=" + t.Match.Id); };
            head.Controls.AddRange(new Control[] { _albumCover, _albumTitle, _albumSub, _btnSelectAll, _btnChoose, _btnPreview });
            head.Resize += (s, e) =>
            {
                _btnPreview.Location = new Point(head.Width - _btnPreview.Width - 12, 26);
                _btnChoose.Location = new Point(_btnPreview.Left - _btnChoose.Width - 8, 26);
                _btnSelectAll.Location = new Point(_btnChoose.Left - _btnSelectAll.Width - 8, 26);
            };

            _tracks = new ListView { Dock = DockStyle.Fill, View = View.Details, CheckBoxes = true, FullRowSelect = true, BorderStyle = BorderStyle.None, HideSelection = false };
            _tracks.Columns.Add("#", 44, HorizontalAlignment.Right);
            _tracks.Columns.Add("Title", 250);
            _tracks.Columns.Add("Time", 55, HorizontalAlignment.Right);
            _tracks.Columns.Add("Audio found", 260);
            _tracks.Columns.Add("", 90);
            _tracks.ItemChecked += (s, e) =>
            {
                if (_suppressCheck) return;
                if (e.Item.Tag is TrackRow t) { t.Checked = e.Item.Checked; _albumList.Invalidate(); UpdateSummary(); }
            };
            _tracks.DoubleClick += (s, e) => ChooseAudio();
            split.Panel2.Controls.Add(_tracks);
            split.Panel2.Controls.Add(head);

            Controls.Add(split);
            Controls.Add(bottom);
            Controls.Add(top);
            UpdateSummary();
        }

        private RadioButton Tab(string text, int x)
        {
            var r = new RadioButton { Text = text, Appearance = Appearance.Button, AutoSize = true, Location = new Point(x, 12), FlatStyle = FlatStyle.Flat, Padding = new Padding(6, 2, 6, 2), Cursor = Cursors.Hand };
            r.FlatAppearance.BorderColor = Color.FromArgb(200, 200, 200);
            r.FlatAppearance.CheckedBackColor = Theme.Selection;
            r.CheckedChanged += (s, e) => { if (r.Checked) { _tab = text; if (_albumList != null) FillAlbumList(); } };
            return r;
        }

        private void UpdateSaveTo() => _saveTo.Text = Path.Combine(_settings.MusicFolder, _settings.DownloadPattern) + ".m4a";

        private void ChooseFolder()
        {
            using (var d = new FolderBrowserDialog { Description = "Where should downloaded songs be saved? (Artist and album folders are created inside it.)", SelectedPath = _settings.MusicFolder })
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                _settings.MusicFolder = d.SelectedPath;
                _settings.Save();
                UpdateSaveTo();
                RefreshOwnership();
            }
        }

        // ---------------------------------------------------------------- search
        private async void Search()
        {
            var q = _query.Text.Trim();
            if (q.Length == 0) return;
            _cts.Cancel();
            _cts = new CancellationTokenSource();
            var ct = _cts.Token;
            _btnSearch.Enabled = false;
            SetFound("Searching…");
            try
            {
                _artists = await _mb.SearchArtistsAsync(q, ct);
                if (_artists.Count == 0) { SetFound("No artist found with that name."); return; }
                _artistPick.Items.Clear();
                foreach (var a in _artists.Take(8)) _artistPick.Items.Add(a);
                // Prefer an exact name match among the confident results.
                var best = _artists.FirstOrDefault(a => a.Score >= 90 && string.Equals(a.Name, q, StringComparison.CurrentCultureIgnoreCase)) ?? _artists[0];
                _artistPick.Visible = _artists.Count(a => a.Score >= 80) > 1;
                _artist = null;
                _artistPick.SelectedItem = best; // triggers LoadArtist
                if (_artist == null) LoadArtist(best);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { SetFound(ex.Message); }
            finally { _btnSearch.Enabled = true; }
        }

        private async void LoadArtist(MbArtist artist)
        {
            _artist = artist;
            var ct = _cts.Token;
            _albums.Clear();
            _topSongs = null;
            _current = null;
            FillAlbumList();
            ShowAlbum(null);
            SetFound("Loading " + artist.Name + "'s releases…");
            try
            {
                var groups = await _mb.GetReleaseGroupsAsync(artist, ct);
                foreach (var g in groups) _albums.Add(new AlbumEntry { Rg = g });
                int albums = _albums.Count(a => !a.Rg.IsSingleOrEp), singles = _albums.Count - albums;
                SetFound(artist.Name + ": " + albums + " albums · " + singles + " singles & EPs");
                FillAlbumList();
                _ = LoadCoversAsync(_albums.ToList(), ct);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { SetFound(ex.Message); }
        }

        private async Task LoadCoversAsync(List<AlbumEntry> list, CancellationToken ct)
        {
            foreach (var a in list)
            {
                if (ct.IsCancellationRequested) return;
                try
                {
                    var bytes = await YouTubeClient.DownloadBytesAsync("https://coverartarchive.org/release-group/" + a.Rg.Id + "/front-250", ct);
                    if (bytes != null) using (var ms = new MemoryStream(bytes)) a.Cover = new Bitmap(Image.FromStream(ms), 88, 88);
                }
                catch (OperationCanceledException) { return; }
                catch { }
                if (!IsDisposed) { _albumList.Invalidate(); if (a == _current) _albumCover.Image = a.Cover; }
            }
        }

        private void FillAlbumList()
        {
            _albumList.BeginUpdate();
            _albumList.Items.Clear();
            if (_tab == "Top songs")
            {
                if (_artist != null)
                {
                    if (_topSongs == null) { _topSongs = new AlbumEntry { IsTopSongs = true, Rg = new MbReleaseGroup { ArtistName = _artist.Name, Title = "Top songs" } }; }
                    _albumList.Items.Add(_topSongs);
                }
            }
            else
            {
                bool singles = _tab != "Albums";
                foreach (var a in _albums.Where(a => a.Rg.IsSingleOrEp == singles)) _albumList.Items.Add(a);
            }
            _albumList.EndUpdate();
            if (_albumList.Items.Count > 0) _albumList.SelectedIndex = 0;
        }

        private void DrawAlbum(object sender, DrawItemEventArgs e)
        {
            if (e.Index < 0) return;
            var a = (AlbumEntry)_albumList.Items[e.Index];
            var g = e.Graphics;
            var b = e.Bounds;
            bool sel = (e.State & DrawItemState.Selected) != 0;
            g.FillRectangle(new SolidBrush(sel ? Theme.Selection : Theme.SidePanel), b);
            g.DrawLine(new Pen(Color.FromArgb(238, 238, 238)), b.Left, b.Bottom - 1, b.Right, b.Bottom - 1);
            var state = !a.Loaded ? (a.Loading ? CheckState.Indeterminate : CheckState.Unchecked) :
                a.Tracks.Count > 0 && a.Tracks.All(t => t.Checked) ? CheckState.Checked : a.Tracks.Any(t => t.Checked) ? CheckState.Indeterminate : CheckState.Unchecked;
            if (a.Loading) state = CheckState.Unchecked;
            CheckBoxRenderer.DrawCheckBox(g, new Point(b.X + 10, b.Y + 24),
                state == CheckState.Checked ? System.Windows.Forms.VisualStyles.CheckBoxState.CheckedNormal :
                state == CheckState.Indeterminate ? System.Windows.Forms.VisualStyles.CheckBoxState.MixedNormal : System.Windows.Forms.VisualStyles.CheckBoxState.UncheckedNormal);
            var coverRect = new Rectangle(b.X + 34, b.Y + 9, 44, 44);
            if (a.Cover != null) g.DrawImage(a.Cover, coverRect);
            else g.FillRectangle(new SolidBrush(Color.FromArgb(215, 220, 226)), coverRect);
            TextRenderer.DrawText(g, a.Title, Theme.Bold, new Rectangle(b.X + 88, b.Y + 11, b.Width - 96, 20), Color.FromArgb(27, 27, 27), TextFormatFlags.EndEllipsis);
            var parts = new List<string>();
            if (!a.IsTopSongs && a.Rg.Year > 0) parts.Add(a.Rg.Year.ToString());
            if (!a.IsTopSongs && a.Rg.SecondaryTypes.Count > 0) parts.Add(string.Join(", ", a.Rg.SecondaryTypes).ToLowerInvariant());
            if (a.Loaded) { parts.Add(a.Tracks.Count + " songs"); int n = a.SelectedCount; if (n > 0) parts.Add(n == a.Tracks.Count ? "all selected" : n + " selected"); }
            else if (a.Loading) parts.Add("loading…");
            TextRenderer.DrawText(g, string.Join(" · ", parts), Theme.Small, new Rectangle(b.X + 88, b.Y + 32, b.Width - 96, 18), Theme.Muted, TextFormatFlags.EndEllipsis);
        }

        private async void AlbumMouseDown(object sender, MouseEventArgs e)
        {
            int idx = _albumList.IndexFromPoint(e.Location);
            if (idx < 0) return;
            var r = _albumList.GetItemRectangle(idx);
            if (e.X > r.X + 30) return; // only the checkbox area toggles
            var a = (AlbumEntry)_albumList.Items[idx];
            if (!a.Loaded) await EnsureLoaded(a, checkAll: true);
            else
            {
                bool all = a.Tracks.All(t => t.Checked);
                foreach (var t in a.Tracks) t.Checked = !all;
            }
            _albumList.Invalidate();
            if (a == _current) ShowTracks();
            UpdateSummary();
        }

        private async Task EnsureLoaded(AlbumEntry a, bool checkAll)
        {
            if (a.Loaded || a.Loading) return;
            a.Loading = true;
            _albumList.Invalidate();
            var ct = _cts.Token;
            try
            {
                if (a.IsTopSongs)
                {
                    var yt = await _tools.EnsureYtDlpAsync(null, ct);
                    var results = await new YouTubeClient(yt).SearchSongsAsync(_artist.Name, 25, ct);
                    int n = 0;
                    foreach (var r in results)
                    {
                        var p = YouTubeTitleParser.Parse(r.Title, r.Channel);
                        var artist = r.IsTopicChannel ? YouTubeTitleParser.CleanChannel(r.Channel) : (p.Artist ?? _artist.Name);
                        a.Tracks.Add(new TrackRow
                        {
                            Album = a, Number = ++n, Title = r.IsTopicChannel ? r.Title : p.Title, Artist = artist, Length = r.Duration,
                            Match = r, Alternatives = new List<SearchEntry> { r }, Searched = true, Quality = r.IsTopicChannel ? MatchQuality.Good : MatchQuality.Check,
                        });
                    }
                }
                else
                {
                    a.Details = await _mb.GetAlbumAsync(a.Rg, ct);
                    foreach (var t in a.Details.Tracks)
                        a.Tracks.Add(new TrackRow { Album = a, Disc = t.Disc, Number = t.Number, TrackCount = t.TrackCount, Title = t.Title, Artist = t.Artist, Length = t.Length });
                }
                a.Loaded = true;
                ComputeOwnership(a);
                if (checkAll) foreach (var t in a.Tracks) t.Checked = !t.OnIpod && !t.OnPc;
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { SetFound(ex.Message); }
            finally { a.Loading = false; if (!IsDisposed) _albumList.Invalidate(); }
        }

        private async void ShowAlbum(AlbumEntry a)
        {
            _current = a;
            if (a == null)
            {
                _albumTitle.Text = _artist == null ? "Search for an artist to begin" : _artist.Name;
                _albumSub.Text = "Pick an album on the left.";
                _albumCover.Image = null;
                _tracks.Items.Clear();
                return;
            }
            _albumTitle.Text = a.Title;
            _albumCover.Image = a.Cover;
            _albumSub.Text = a.IsTopSongs ? _artist.Name + " · most played on YouTube Music" : (a.Rg.ArtistName + (a.Rg.Year > 0 ? " · " + a.Rg.Year : "") + " · loading tracks…");
            _tracks.Items.Clear();
            await EnsureLoaded(a, checkAll: false);
            if (_current != a) return;
            if (!a.IsTopSongs)
                _albumSub.Text = a.Rg.ArtistName + (a.Rg.Year > 0 ? " · " + a.Rg.Year : "") + (a.Details?.Genre != null ? " · " + a.Details.Genre : "") + " · tags and cover from MusicBrainz";
            ShowTracks();
            _ = MatchAlbumAsync(a);
        }

        private void ShowTracks()
        {
            var a = _current;
            _suppressCheck = true;
            _tracks.BeginUpdate();
            var selected = SelectedTrack();
            _tracks.Items.Clear();
            if (a != null)
                foreach (var t in a.Tracks)
                {
                    string found, badge;
                    if (t.OnIpod) { found = "Already on your iPod"; badge = "on iPod"; }
                    else if (t.OnPc) { found = "Already in your downloads folder"; badge = "on PC"; }
                    else if (t.Searching) { found = "Searching…"; badge = ""; }
                    else if (t.Match == null) { found = t.Searched ? "Not found on YouTube" : "Not searched yet"; badge = t.Searched ? "missing" : ""; }
                    else
                    {
                        found = (t.Match.IsTopicChannel ? "Official audio · YouTube Music" : (t.Match.Title + " · " + t.Match.Channel));
                        if (t.Quality == MatchQuality.Check && t.Length > TimeSpan.Zero && t.Match.Duration > TimeSpan.Zero)
                            found += " (length differs by " + Format(TimeSpan.FromSeconds(Math.Abs((t.Match.Duration - t.Length).TotalSeconds))) + ")";
                        badge = t.Quality == MatchQuality.Good ? "match" : "check";
                    }
                    var it = new ListViewItem(new[] { (t.Disc > 0 ? t.Disc + "-" : "") + t.Number, t.Title, t.Length > TimeSpan.Zero ? Format(t.Length) : "", found, badge }) { Tag = t, Checked = t.Checked, UseItemStyleForSubItems = false };
                    var color = badge == "check" || badge == "missing" ? Theme.Warn : Theme.Good;
                    it.SubItems[4].ForeColor = color;
                    _tracks.Items.Add(it);
                    if (t == selected) it.Selected = true;
                }
            _tracks.EndUpdate();
            _suppressCheck = false;
            _albumList.Invalidate();
            UpdateSummary();
        }

        private static string Format(TimeSpan t) => t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"m\:ss");

        private TrackRow SelectedTrack() => _tracks.SelectedItems.Count > 0 ? _tracks.SelectedItems[0].Tag as TrackRow : null;

        // ---------------------------------------------------------------- matching
        private async Task MatchAlbumAsync(AlbumEntry a)
        {
            var todo = a.Tracks.Where(t => !t.Searched && !t.Searching && !t.OnIpod && !t.OnPc).ToList();
            await Task.WhenAll(todo.Select(t => MatchTrackAsync(t, _cts.Token)));
        }

        private async Task MatchTrackAsync(TrackRow t, CancellationToken ct)
        {
            if (t.Searched || t.Searching) return;
            t.Searching = true;
            RefreshIfCurrent(t);
            await _searchGate.WaitAsync(ct).ConfigureAwait(true);
            try
            {
                var yt = await _tools.EnsureYtDlpAsync(null, ct).ConfigureAwait(true);
                var results = await new YouTubeClient(yt).SearchSongsAsync(t.Artist + " " + t.Title, 6, ct).ConfigureAwait(true);
                t.Alternatives = results;
                var (best, q) = AudioMatcher.Best(results, t.Artist, t.Title, t.Length);
                t.Match = best;
                t.Quality = q;
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { t.Note = ex.Message; }
            finally
            {
                t.Searching = false;
                t.Searched = true;
                _searchGate.Release();
                RefreshIfCurrent(t);
            }
        }

        private void RefreshIfCurrent(TrackRow t)
        {
            if (IsDisposed) return;
            if (InvokeRequired) { BeginInvoke(new Action(() => RefreshIfCurrent(t))); return; }
            if (t.Album == _current) ShowTracks();
        }

        private void ChooseAudio()
        {
            var t = SelectedTrack();
            if (t == null || t.Alternatives.Count == 0) return;
            var menu = new ContextMenuStrip();
            foreach (var alt in t.Alternatives)
            {
                var a = alt;
                var item = new ToolStripMenuItem((a == t.Match ? "✓ " : "    ") + a.Title + "  —  " + a.Channel + "  (" + Format(a.Duration) + ")");
                item.Click += (s, e) => { t.Match = a; t.Quality = MatchQuality.Good; ShowTracks(); };
                menu.Items.Add(item);
            }
            var rect = _tracks.GetItemRect(_tracks.SelectedIndices[0]);
            menu.Show(_tracks, new Point(rect.Left + 300, rect.Bottom));
        }

        // ---------------------------------------------------------------- ownership
        private string Destination(TrackRow t) => Path.Combine(_settings.MusicFolder, FileNaming.Expand(_settings.DownloadPattern, ToTags(t)));

        private void ComputeOwnership(AlbumEntry a)
        {
            foreach (var t in a.Tracks)
            {
                t.OnIpod = _main.IsOnIpod(t.Artist, t.Title);
                t.OnPc = File.Exists(Destination(t) + ".m4a");
            }
        }

        /// <summary>Called by the main window when the iPod's contents change.</summary>
        public void RefreshOwnership()
        {
            if (IsDisposed) return;
            foreach (var a in _albums.Concat(_topSongs != null ? new[] { _topSongs } : new AlbumEntry[0]).Where(x => x.Loaded)) ComputeOwnership(a);
            ShowTracks();
        }

        private TrackInfo ToTags(TrackRow t)
        {
            var a = t.Album;
            return new TrackInfo
            {
                Title = t.Title,
                Artist = t.Artist,
                AlbumArtist = a.IsTopSongs ? t.Artist : a.Rg.ArtistName,
                Album = a.IsTopSongs ? null : a.Rg.Title,
                Genre = a.Details?.Genre,
                Year = a.IsTopSongs ? 0 : a.Rg.Year,
                TrackNumber = a.IsTopSongs ? 0 : (uint)Math.Max(0, t.Number),
                TrackCount = a.IsTopSongs ? 0 : (uint)Math.Max(0, t.TrackCount),
                DiscNumber = (uint)Math.Max(0, t.Disc),
                Duration = t.Match?.Duration > TimeSpan.Zero ? t.Match.Duration : t.Length,
            };
        }

        // ---------------------------------------------------------------- download
        private void UpdateSummary()
        {
            var sel = AllSelected();
            var seconds = sel.Sum(t => (t.Match?.Duration ?? t.Length).TotalSeconds);
            var mb = seconds * 256 / 8 / 1024; // ≈ AAC 256 kbps upper bound
            _summary.Text = sel.Count == 0 ? "Tick songs or whole albums" : sel.Count + (sel.Count == 1 ? " song" : " songs") + (seconds > 0 ? " · about " + Math.Ceiling(mb) + " MB" : "");
            _btnDownload.Text = sel.Count == 0 ? "Download" : "Download " + sel.Count + (sel.Count == 1 ? " song" : " songs");
            _btnDownload.Enabled = sel.Count > 0;
            _summary.Parent?.PerformLayout();
            if (_summary.Parent != null) _summary.Location = new Point(_btnDownload.Left - _summary.Width - 12, 19);
        }

        private List<TrackRow> AllSelected() =>
            _albums.Concat(_topSongs != null ? new[] { _topSongs } : new AlbumEntry[0]).SelectMany(a => a.Tracks).Where(t => t.Checked).ToList();

        private async void Download()
        {
            var sel = AllSelected();
            if (sel.Count == 0) return;
            _btnDownload.Enabled = false;
            var ct = _cts.Token;
            try
            {
                var unmatched = sel.Where(t => !t.Searched).ToList();
                if (unmatched.Count > 0)
                {
                    SetFound("Finding audio for " + unmatched.Count + " songs…");
                    await Task.WhenAll(unmatched.Select(t => MatchTrackAsync(t, ct)));
                }
                var ready = sel.Where(t => t.Match != null).ToList();
                var missing = sel.Count - ready.Count;
                bool load = _loadAfter.Checked && _main.HasIpod;
                foreach (var t in ready)
                {
                    var row = t;
                    var url = t.Match.Url.StartsWith("http") ? t.Match.Url : "https://www.youtube.com/watch?v=" + t.Match.Id;
                    var cover = t.Album.IsTopSongs ? null : t.Album.Rg.CoverUrl;
                    _main.QueueDownload(url, ToTags(t), cover, Destination(t), load, path => BeginInvoke(new Action(() => { row.OnPc = true; row.Checked = false; RefreshIfCurrent(row); UpdateSummary(); })));
                    t.Checked = false;
                }
                SetFound("Queued " + ready.Count + " downloads" + (load ? " (they'll load onto the iPod as they finish)" : "") + "." +
                    (missing > 0 ? " " + missing + " songs weren't found on YouTube." : "") + " Progress is in the main window's Activity list.");
                ShowTracks();
                _albumList.Invalidate();
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { SetFound(ex.Message); }
            finally { UpdateSummary(); }
        }

        private void SetFound(string text)
        {
            _found.Text = text;
            new ToolTip().SetToolTip(_found, text);
        }
    }
}
