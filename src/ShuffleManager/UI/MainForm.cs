using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using ShuffleManager.Core;
using ShuffleManager.Core.Database;
using ShuffleManager.Core.Device;
using ShuffleManager.Core.Library;
using ShuffleManager.Core.Media;
using ShuffleManager.Native;

namespace ShuffleManager.UI
{
    internal sealed partial class MainForm : Form
    {
        // ---- state ----
        private readonly Settings _settings = Settings.Load();
        private readonly JobQueue _jobs = new JobQueue();
        private readonly ToolManager _tools = new ToolManager();
        private readonly MusicPipeline _pipe;
        private readonly object _libLock = new object();
        private IpodDevice _device;
        private DeviceLibrary _lib;
        private string _deviceName = "iPod shuffle";
        private string _groupMode = "Album";
        private string _groupFilter;
        private bool _opening;
        private DevState _devState = DevState.None;
        private string _devError, _readingRoot, _failedRoot, _volumeLabel;
        private (int done, int total) _readProgress;
        private volatile bool _saving;
        private bool _usbCheckRunning;
        private DeviceBanner _banner;
        private ArtistSearchForm _artistForm;

        // ---- controls ----
        private Label _devName, _devSub, _spaceText, _spaceFree, _emptyHint, _selLabel, _status, _conn;
        private SpaceBar _space;
        private Button _btnPlaylists, _btnLong;
        private Button _btnRestore, _btnEject, _btnMore, _btnCopy, _btnEdit, _btnRemove, _btnAddFiles, _btnAddFolder, _btnFetch, _btnArtist;
        private RadioButton _rbArtist, _rbAlbum, _rbGenre;
        private ListBox _groups, _activity;
        private ListView _list;
        private TextBox _search, _url;
        private DropZone _drop;
        private ProgressBar _progress;
        private readonly System.Windows.Forms.Timer _uiTimer = new System.Windows.Forms.Timer { Interval = 250 };
        private readonly System.Windows.Forms.Timer _scanTimer = new System.Windows.Forms.Timer { Interval = 4000 };
        private volatile bool _jobsChanged;
        private int _sortColumn = -1;
        private bool _sortDesc;

        private readonly bool _selfTest;

        public MainForm() : this(false) { }

        /// <param name="selfTest">true builds the window without scanning for an iPod (used by --selftest-ui).</param>
        internal MainForm(bool selfTest)
        {
            _selfTest = selfTest;
            _pipe = new MusicPipeline(_tools);
            Text = "Shuffle Manager";
            Font = Theme.Base;
            BackColor = Theme.Window;
            MinimumSize = new Size(1000, 600);
            Size = new Size(1280, 760);
            StartPosition = FormStartPosition.CenterScreen;
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
            AllowDrop = true;
            BuildUi();

            _jobs.Changed += () => _jobsChanged = true;
            _jobs.Drained += OnJobsDrained;
            _uiTimer.Tick += (s, e) => { if (_jobsChanged) { _jobsChanged = false; RefreshActivity(); UpdateBanner(); } };
            _uiTimer.Start();
            if (!_selfTest)
            {
                _scanTimer.Tick += (s, e) => ScanForDevice();
                _scanTimer.Start();
                Shown += (s, e) => ScanForDevice();
            }
            FormClosing += OnClosing;
            SetDevice(null);
        }

        // =====================================================================
        // Layout
        // =====================================================================
        private void BuildUi()
        {
            SuspendLayout();

            // ---------- status strip (bottom) ----------
            var statusBar = new Panel { Dock = DockStyle.Bottom, Height = 30, BackColor = Color.FromArgb(247, 247, 247), Padding = new Padding(12, 6, 12, 6) };
            statusBar.Paint += (s, e) => e.Graphics.DrawLine(new Pen(Theme.Border), 0, 0, statusBar.Width, 0);
            _status = Theme.Label("Ready");
            _status.Dock = DockStyle.Left;
            _status.AutoSize = false;
            _status.Width = 520;
            _status.AutoEllipsis = true;
            _progress = new ProgressBar { Dock = DockStyle.Left, Width = 220, Height = 14, Visible = false, Style = ProgressBarStyle.Continuous };
            _conn = Theme.Label("● No iPod", null, Theme.Muted);
            _conn.Dock = DockStyle.Right;
            statusBar.Controls.Add(_progress);
            statusBar.Controls.Add(_status);
            statusBar.Controls.Add(_conn);

            // ---------- device header (top) ----------
            var header = new Panel { Dock = DockStyle.Top, Height = 74, BackColor = Theme.Panel, Padding = new Padding(14, 10, 14, 10) };
            header.Paint += (s, e) => e.Graphics.DrawLine(new Pen(Theme.Border), 0, header.Height - 1, header.Width, header.Height - 1);
            var icon = new PictureBox { Size = new Size(36, 44), Location = new Point(14, 15), BackColor = Color.Transparent };
            icon.Paint += PaintIpodIcon;
            _devName = Theme.Label("No iPod connected", Theme.Title);
            _devName.Location = new Point(62, 12);
            _devSub = Theme.Label("Plug in your iPod shuffle", Theme.Small, Theme.Muted);
            _devSub.Location = new Point(64, 40);
            _spaceText = Theme.Label("", Theme.Small, Theme.Muted);
            _spaceFree = Theme.Label("", Theme.Small, Theme.Muted);
            _space = new SpaceBar { Width = 360 };
            _btnEject = Theme.Button("⏏  Eject");
            _btnRestore = Theme.Button("↺  Restore backup…");
            _btnMore = Theme.Button("More ▾");
            _btnPlaylists = Theme.Button("☰  Playlists");
            _btnPlaylists.Click += (s, e) => OpenPlaylists();
            _btnEject.Click += (s, e) => EjectDevice();
            _btnRestore.Click += (s, e) => RestoreBackup();
            _btnMore.Click += (s, e) => ShowMoreMenu();
            header.Controls.AddRange(new Control[] { icon, _devName, _devSub, _spaceText, _spaceFree, _space, _btnPlaylists, _btnMore, _btnRestore, _btnEject });
            header.Resize += (s, e) => LayoutHeader(header);

            // ---------- left: groups ----------
            var left = new Panel { Dock = DockStyle.Left, Width = 240, BackColor = Theme.SidePanel, Padding = new Padding(10, 10, 10, 10) };
            left.Paint += (s, e) => e.Graphics.DrawLine(new Pen(Theme.Border), left.Width - 1, 0, left.Width - 1, left.Height);
            var libTitle = Theme.Label("LIBRARY ON IPOD", Theme.Caps, Theme.Muted);
            libTitle.Dock = DockStyle.Top;
            libTitle.Padding = new Padding(2, 0, 0, 6);
            var seg = new TableLayoutPanel { Dock = DockStyle.Top, Height = 30, ColumnCount = 3, RowCount = 1, Margin = new Padding(0) };
            for (int i = 0; i < 3; i++) seg.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.33f));
            _rbArtist = Segment("Artist"); _rbAlbum = Segment("Album"); _rbGenre = Segment("Genre");
            _rbAlbum.Checked = true;
            seg.Controls.Add(_rbArtist, 0, 0); seg.Controls.Add(_rbAlbum, 1, 0); seg.Controls.Add(_rbGenre, 2, 0);
            _groups = new ListBox
            {
                Dock = DockStyle.Fill, BorderStyle = BorderStyle.None, BackColor = Theme.SidePanel, DrawMode = DrawMode.OwnerDrawFixed,
                ItemHeight = 28, IntegralHeight = false,
            };
            _groups.DrawItem += DrawGroupItem;
            _groups.SelectedIndexChanged += (s, e) => { _groupFilter = (_groups.SelectedItem as GroupItem)?.Key; RefreshList(); };
            _groups.MouseDown += GroupsMouseDown;
            _groups.MouseMove += GroupsMouseMove;
            var tip = Theme.Label("Tip: drag an album, artist or genre from this list onto any Explorer folder to copy the whole group off the iPod.", Theme.Small, Theme.Muted);
            tip.AutoSize = false;
            tip.Dock = DockStyle.Bottom;
            tip.Height = 54;
            var spacer = new Panel { Dock = DockStyle.Top, Height = 8 };
            left.Controls.Add(_groups);
            left.Controls.Add(spacer);
            left.Controls.Add(seg);
            left.Controls.Add(libTitle);
            left.Controls.Add(tip);

            // ---------- right: add music, internet, activity ----------
            var right = new Panel { Dock = DockStyle.Right, Width = 290, BackColor = Theme.Panel, Padding = new Padding(12) };
            right.Paint += (s, e) => e.Graphics.DrawLine(new Pen(Theme.Border), 0, 0, 0, right.Height);

            var addCard = new CardPanel { Dock = DockStyle.Top, Height = 214 };
            var addTitle = Theme.Label("Add music", Theme.Bold); addTitle.Location = new Point(12, 10);
            _drop = new DropZone { Location = new Point(12, 36), Width = 240 };
            _drop.Click += (s, e) => AddFilesDialog();
            _btnAddFiles = Theme.Button("Add files…"); _btnAddFiles.Location = new Point(12, 156); _btnAddFiles.Width = 116;
            _btnAddFolder = Theme.Button("Add folder…"); _btnAddFolder.Location = new Point(136, 156); _btnAddFolder.Width = 116;
            _btnAddFiles.Click += (s, e) => AddFilesDialog();
            _btnAddFolder.Click += (s, e) => AddFolderDialog();
            addCard.Controls.AddRange(new Control[] { addTitle, _drop, _btnAddFiles, _btnAddFolder });
            addCard.Resize += (s, e) => { _drop.Width = addCard.Width - 24; _btnAddFiles.Width = _btnAddFolder.Width = (addCard.Width - 32) / 2; _btnAddFolder.Left = 12 + _btnAddFiles.Width + 8; };

            var netCard = new CardPanel { Dock = DockStyle.Top, Height = 186 };
            var netTitle = Theme.Label("From the internet", Theme.Bold); netTitle.Location = new Point(12, 10);
            _url = new TextBox { Location = new Point(12, 36), Width = 240, Font = Theme.Base };
            SetCue(_url, "Paste a YouTube link…");
            _url.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; FetchYouTube(); } };
            _btnFetch = Theme.Button("Fetch audio and edit tags", true); _btnFetch.Location = new Point(12, 66); _btnFetch.Width = 240;
            _btnFetch.Click += (s, e) => FetchYouTube();
            _btnArtist = Theme.Button("🔍  Find songs by artist…"); _btnArtist.Location = new Point(12, 102); _btnArtist.Width = 240;
            _btnArtist.Click += (s, e) => OpenArtistSearch();
            _btnLong = Theme.Button("🎧  Long audio (talks, lectures)…"); _btnLong.Location = new Point(12, 138); _btnLong.Width = 240;
            _btnLong.Click += (s, e) => OpenLongAudio(null);
            netCard.Controls.AddRange(new Control[] { netTitle, _url, _btnFetch, _btnArtist, _btnLong });
            netCard.Resize += (s, e) => { _url.Width = _btnFetch.Width = _btnArtist.Width = _btnLong.Width = netCard.Width - 24; };

            var actCard = new CardPanel { Dock = DockStyle.Fill };
            var actTitle = Theme.Label("Activity", Theme.Bold); actTitle.Location = new Point(12, 10);
            var clear = new LinkLabel { Text = "Clear", AutoSize = true, Font = Theme.Small, LinkColor = Theme.Accent, Anchor = AnchorStyles.Top | AnchorStyles.Right };
            clear.LinkClicked += (s, e) => _jobs.ClearFinished();
            _activity = new ListBox
            {
                Location = new Point(8, 34), BorderStyle = BorderStyle.None, DrawMode = DrawMode.OwnerDrawFixed, ItemHeight = 42,
                BackColor = Color.FromArgb(252, 252, 252), IntegralHeight = false, Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Bottom,
            };
            _activity.DrawItem += DrawActivityItem;
            _activity.DoubleClick += (s, e) => { if (_activity.SelectedItem is Job j && j.Error != null) MessageBox.Show(this, j.Error, j.Title, MessageBoxButtons.OK, MessageBoxIcon.Warning); };
            var cancel = new LinkLabel { Text = "Cancel all", AutoSize = true, Font = Theme.Small, LinkColor = Theme.Accent, Anchor = AnchorStyles.Top | AnchorStyles.Right };
            cancel.LinkClicked += (s, e) => _jobs.CancelAll();
            actCard.Controls.AddRange(new Control[] { actTitle, clear, cancel, _activity });
            actCard.Resize += (s, e) =>
            {
                _activity.Size = new Size(actCard.Width - 16, actCard.Height - 42);
                clear.Location = new Point(actCard.Width - clear.Width - 10, 12);
                cancel.Location = new Point(clear.Left - cancel.Width - 10, 12);
            };

            right.Controls.Add(actCard);
            right.Controls.Add(new Panel { Dock = DockStyle.Top, Height = 12 });
            right.Controls.Add(netCard);
            right.Controls.Add(new Panel { Dock = DockStyle.Top, Height = 12 });
            right.Controls.Add(addCard);

            // ---------- center: toolbar + list ----------
            var center = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Panel };
            var toolbar = new FlowLayoutPanel { Dock = DockStyle.Top, Height = 46, Padding = new Padding(10, 8, 10, 6), BackColor = Color.FromArgb(247, 247, 247), WrapContents = false };
            toolbar.Paint += (s, e) => e.Graphics.DrawLine(new Pen(Theme.Border), 0, toolbar.Height - 1, toolbar.Width, toolbar.Height - 1);
            _search = new TextBox { Width = 220, Font = Theme.Base, Margin = new Padding(0, 4, 8, 0) };
            SetCue(_search, "🔍 Search songs");
            _search.TextChanged += (s, e) => RefreshList();
            _btnCopy = Theme.Button("↧  Copy to PC…");
            _btnEdit = Theme.Button("✎  Edit tags");
            _btnRemove = Theme.Button("🗑  Remove");
            _btnCopy.Click += (s, e) => CopySelectedToPc();
            _btnEdit.Click += (s, e) => EditSelectedTags();
            _btnRemove.Click += (s, e) => RemoveSelected();
            _selLabel = Theme.Label("", Theme.Small, Theme.Muted);
            _selLabel.Margin = new Padding(10, 9, 0, 0);
            toolbar.Controls.AddRange(new Control[] { _search, _btnCopy, _btnEdit, _btnRemove, _selLabel });

            _list = new ListView
            {
                Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, HideSelection = false, BorderStyle = BorderStyle.None,
                AllowDrop = true, ShowGroups = true, HeaderStyle = ColumnHeaderStyle.Clickable, Font = Theme.Base,
            };
            _list.Columns.Add("#", 40, HorizontalAlignment.Right);
            _list.Columns.Add("Title", 230);
            _list.Columns.Add("Artist", 160);
            _list.Columns.Add("Album", 160);
            _list.Columns.Add("Genre", 90);
            _list.Columns.Add("Year", 50);
            _list.Columns.Add("Time", 55, HorizontalAlignment.Right);
            _list.ItemDrag += (s, e) => DragSongsOut(SelectedSongs());
            _list.SelectedIndexChanged += (s, e) => UpdateSelectionUi();
            _list.DoubleClick += (s, e) => EditSelectedTags();
            _list.KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.Delete) RemoveSelected();
                if (e.KeyCode == Keys.A && e.Control) { foreach (ListViewItem i in _list.Items) i.Selected = true; }
            };
            _list.ColumnClick += (s, e) => { _sortDesc = _sortColumn == e.Column && !_sortDesc; _sortColumn = e.Column; RefreshList(); };
            var ctx = new ContextMenuStrip();
            ctx.Items.Add("Copy to PC…", null, (s, e) => CopySelectedToPc());
            ctx.Items.Add("Edit tags…", null, (s, e) => EditSelectedTags());
            ctx.Items.Add("Show file on iPod", null, (s, e) => { var song = SelectedSongs().FirstOrDefault(); if (song != null) Process.Start("explorer.exe", "/select,\"" + song.LocalPath + "\""); });
            ctx.Items.Add(new ToolStripSeparator());
            ctx.Items.Add("Remove from iPod", null, (s, e) => RemoveSelected());
            _list.ContextMenuStrip = ctx;

            _emptyHint = new Label
            {
                Text = "Plug in your iPod shuffle.\nIt will show up here automatically.",
                Font = new Font("Segoe UI", 13f), ForeColor = Theme.Muted, TextAlign = ContentAlignment.MiddleCenter,
                Dock = DockStyle.Fill, BackColor = Theme.Panel, AllowDrop = true,
            };
            center.Controls.Add(_list);
            center.Controls.Add(_emptyHint);
            center.Controls.Add(toolbar);

            foreach (var c in new Control[] { this, _list, _drop, _emptyHint })
            {
                c.DragEnter += OnDragEnter;
                c.DragOver += OnDragEnter;
                c.DragLeave += (s, e) => { _drop.Hot = false; _drop.Invalidate(); };
                c.DragDrop += OnDragDrop;
            }

            _banner = new DeviceBanner { Dock = DockStyle.Top };
            _banner.ActionClicked += OnBannerAction;

            Controls.Add(center);
            Controls.Add(right);
            Controls.Add(left);
            Controls.Add(_banner);
            Controls.Add(header);
            Controls.Add(statusBar);
            ResumeLayout(true);
            LayoutHeader(header);
        }

        private RadioButton Segment(string text)
        {
            var r = new RadioButton
            {
                Text = text, Appearance = Appearance.Button, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter,
                FlatStyle = FlatStyle.Flat, Margin = new Padding(0), Font = Theme.Base, Cursor = Cursors.Hand,
            };
            r.FlatAppearance.BorderColor = Color.FromArgb(204, 204, 204);
            r.FlatAppearance.CheckedBackColor = Theme.Accent;
            r.CheckedChanged += (s, e) =>
            {
                r.ForeColor = r.Checked ? Color.White : Color.FromArgb(27, 27, 27);
                if (r.Checked && _groups != null && _list != null) { _groupMode = text; _groupFilter = null; RefreshGroups(); RefreshList(); }
            };
            return r;
        }

        private void LayoutHeader(Panel header)
        {
            int x = header.Width - 14;
            foreach (var b in new[] { _btnEject, _btnRestore, _btnMore, _btnPlaylists })
            {
                x -= b.Width;
                b.Location = new Point(x, 22);
                x -= 8;
            }
            int spaceLeft = Math.Max(_devSub.Right, _devName.Right) + 40;
            int spaceWidth = Math.Max(160, Math.Min(420, x - spaceLeft - 30));
            _space.Location = new Point(spaceLeft, 32);
            _space.Width = spaceWidth;
            _spaceText.Location = new Point(spaceLeft, 12);
            _spaceFree.Location = new Point(spaceLeft + spaceWidth - _spaceFree.Width, 12);
        }

        private static void PaintIpodIcon(object sender, PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            var r = new Rectangle(1, 1, 33, 41);
            using (var path = RoundRect(r, 7))
            using (var br = new System.Drawing.Drawing2D.LinearGradientBrush(r, Color.FromArgb(217, 221, 226), Color.FromArgb(174, 180, 187), 90f))
            {
                g.FillPath(br, path);
                g.DrawPath(new Pen(Color.FromArgb(154, 160, 167)), path);
            }
            g.FillEllipse(new SolidBrush(Color.FromArgb(238, 240, 242)), 8, 10, 19, 19);
            g.DrawEllipse(new Pen(Color.FromArgb(154, 160, 167)), 8, 10, 19, 19);
        }

        private static System.Drawing.Drawing2D.GraphicsPath RoundRect(Rectangle r, int radius)
        {
            var p = new System.Drawing.Drawing2D.GraphicsPath();
            int d = radius * 2;
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, string lParam);
        internal static void SetCue(TextBox box, string cue)
        {
            box.HandleCreated += (s, e) => SendMessage(box.Handle, 0x1501 /*EM_SETCUEBANNER*/, (IntPtr)1, cue);
        }

        // =====================================================================
        // Device detection
        // =====================================================================
        protected override void WndProc(ref Message m)
        {
            const int WM_DEVICECHANGE = 0x0219, DBT_DEVICEARRIVAL = 0x8000, DBT_DEVICEREMOVECOMPLETE = 0x8004;
            base.WndProc(ref m);
            if (m.Msg == WM_DEVICECHANGE && (m.WParam.ToInt32() == DBT_DEVICEARRIVAL || m.WParam.ToInt32() == DBT_DEVICEREMOVECOMPLETE))
            {
                // Give Windows a moment to mount the volume.
                var t = new System.Windows.Forms.Timer { Interval = 1200 };
                t.Tick += (s, e) => { t.Stop(); t.Dispose(); ScanForDevice(); };
                t.Start();
            }
        }

        private void ScanForDevice()
        {
            if (_opening) return;
            if (_device != null)
            {
                if (Directory.Exists(_device.ControlPath)) { UpdateBanner(); return; }
                bool wasBusy = IsDeviceBusy();
                SetDevice(null);
                _devState = DevState.None;
                SetStatus(wasBusy ? "The iPod was unplugged while it was busy. Plug it back in; the app will check its song list." : "The iPod was unplugged.");
            }
            string root = null;
            try
            {
                foreach (var d in DriveInfo.GetDrives())
                {
                    if (d.DriveType != DriveType.Removable && d.DriveType != DriveType.Fixed) continue;
                    if (!d.IsReady) continue;
                    if (IpodDevice.LooksLikeIpod(d.RootDirectory.FullName)) { root = d.RootDirectory.FullName; break; }
                }
            }
            catch { }
            if (root == null) _failedRoot = null; // the failed drive went away: try again next time it appears
            if (root != null && !string.Equals(root, _failedRoot, StringComparison.OrdinalIgnoreCase))
            {
                OpenDevice(root);
                return;
            }
            if (root == null) CheckUsbOnly();
            UpdateBanner();
        }

        /// <summary>No drive yet: is an iPod shuffle on USB anyway (still mounting, or not mounting)?</summary>
        private async void CheckUsbOnly()
        {
            if (_usbCheckRunning || _device != null) return;
            _usbCheckRunning = true;
            try
            {
                var pids = await Task.Run(() => UsbInfo.AppleProductIds());
                bool shuffle = pids.Any(p => ShuffleModels.GenerationFromUsbPid(p) > 0);
                if (_device != null || _opening) return;
                if (_devState == DevState.Ejected && shuffle) return; // still plugged in after eject: keep saying it's safe
                if (_devState == DevState.Error && _failedRoot != null) return;
                _devState = shuffle ? DevState.UsbOnly : DevState.None;
                UpdateBanner();
            }
            finally { _usbCheckRunning = false; }
        }

        private bool IsDeviceBusy() =>
            _saving || _jobs.Snapshot().Any(j => j.TouchesDevice && (j.State == JobState.Waiting || j.State == JobState.Running));

        private void UpdateBanner()
        {
            if (_banner == null) return;
            if (_device != null && _lib != null && !_opening) _devState = IsDeviceBusy() ? DevState.Busy : DevState.Ready;
            if ((_device == null || _lib == null) && (_devState == DevState.Ready || _devState == DevState.Busy)) _devState = DevState.None;
            string drive = _device != null ? DriveText(_device.Root) : null;
            switch (_devState)
            {
                case DevState.Reading:
                    _banner.Set(BannerKind.Info, "Reading your iPod…",
                        "Found an iPod at " + DriveText(_readingRoot) + (_readProgress.total > 0 ? ". Reading song " + _readProgress.done + " of " + _readProgress.total + "." : ". Reading its song list."), null);
                    break;
                case DevState.Ready:
                case DevState.Busy:
                {
                    long free = 0, total = 0;
                    try { free = _device.FreeBytes; total = _device.TotalBytes; } catch { }
                    var detail = _deviceName + "  ·  " + drive + "  ·  " + _lib.Songs.Count + " songs  ·  " + Format.Size(free) + " free of " + Format.Size(total);
                    if (_devState == DevState.Busy)
                    {
                        int n = _jobs.Snapshot().Count(j => j.TouchesDevice && (j.State == JobState.Waiting || j.State == JobState.Running));
                        _banner.Set(BannerKind.Busy, "iPod connected · busy, don't unplug",
                            (n > 0 ? n + (n == 1 ? " task is" : " tasks are") + " changing the iPod" : "Saving the song list") + ".   " + detail, null);
                    }
                    else
                        _banner.Set(BannerKind.Good, "iPod connected · ready", detail + "  ·  Eject before unplugging", "Eject safely");
                    break;
                }
                case DevState.UsbOnly:
                    _banner.Set(BannerKind.Busy, "iPod found on USB, waiting for its drive",
                        "Windows sees an iPod shuffle but hasn't given it a drive letter yet. If this lasts more than 30 seconds, unplug it, switch it off for 10 seconds, and plug it back in.", "Help");
                    break;
                case DevState.Error:
                    _banner.Set(BannerKind.Bad, "iPod found, but it couldn't be read",
                        "Drive " + DriveText(_failedRoot) + ": " + _devError, "Try again");
                    break;
                case DevState.Ejected:
                    _banner.Set(BannerKind.Good, "Ejected · safe to unplug", "You can unplug your iPod shuffle now. Plug it in again any time; it's detected automatically.", null);
                    break;
                default:
                    _banner.Set(BannerKind.Idle, "No iPod connected", "Plug in your iPod shuffle with its USB cable. It's detected automatically within a few seconds.", null);
                    break;
            }
            var title = "Shuffle Manager";
            if (_devState == DevState.Ready || _devState == DevState.Busy) title += (_devState == DevState.Busy ? " - iPod busy, " : " - iPod connected, ") + drive;
            if (Text != title) Text = title;
            _conn.Text = _devState == DevState.Ready ? "● iPod connected" : _devState == DevState.Busy ? "● iPod busy" : _devState == DevState.Reading ? "● Reading iPod" :
                _devState == DevState.Error ? "● iPod error" : _devState == DevState.UsbOnly ? "● Waiting for iPod drive" : "● No iPod";
            _conn.ForeColor = _devState == DevState.Ready ? Theme.Good : _devState == DevState.Error ? Theme.Bad : _devState == DevState.Busy || _devState == DevState.UsbOnly ? Theme.Warn : Theme.Muted;
        }

        private string DriveText(string root)
        {
            if (string.IsNullOrEmpty(root)) return "?";
            var letter = root.TrimEnd('\\');
            var label = _volumeLabel;
            if (_device == null || !string.Equals(_device.Root, root, StringComparison.OrdinalIgnoreCase))
                try { label = new DriveInfo(root).VolumeLabel; } catch { label = null; }
            return string.IsNullOrWhiteSpace(label) ? letter : label + " (" + letter + ")";
        }

        private void OnBannerAction()
        {
            switch (_devState)
            {
                case DevState.Ready: EjectDevice(); break;
                case DevState.Error:
                    var root = _failedRoot;
                    _failedRoot = null;
                    if (root != null) OpenDevice(root); else ScanForDevice();
                    break;
                case DevState.UsbOnly:
                    MessageBox.Show(this,
                        "Windows can see the iPod on USB but hasn't mounted it as a drive.\n\n" +
                        "1. Unplug the iPod.\n2. Slide its switch to off (no green showing) and wait 10 seconds.\n3. Switch it back on and plug it in again, straight into the PC (not a hub).\n\n" +
                        "If it still doesn't appear, let it charge for 15 minutes first, then try again.",
                        "iPod not mounting", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    break;
            }
        }

        private async void OpenDevice(string root)
        {
            _opening = true;
            _devState = DevState.Reading;
            _readingRoot = root;
            _readProgress = (0, 0);
            UpdateBanner();
            try
            {
                var device = new IpodDevice(root);
                try { _volumeLabel = new DriveInfo(root).VolumeLabel; } catch { _volumeLabel = null; }
                var dbFormat = device.DetectFormat();
                int gen = 0;
                var pids = await Task.Run(() => UsbInfo.AppleProductIds());
                var shuffleGens = pids.Select(ShuffleModels.GenerationFromUsbPid).Where(g => g > 0).Distinct().ToList();
                if (shuffleGens.Count == 1) gen = shuffleGens[0];
                var format = gen > 0 ? ShuffleModels.FormatFromGeneration(gen) : dbFormat;
                if (format == DbFormat.Unknown) format = ShuffleModels.FormatFromModelNumber(device.ModelNumber);
                if (format == DbFormat.Unknown)
                {
                    using (var dlg = new GenerationForm())
                    {
                        if (dlg.ShowDialog(this) != DialogResult.OK)
                        {
                            SetStatus("iPod found, but no generation was chosen.");
                            _devState = DevState.Error; _failedRoot = root; _devError = "no generation was chosen. Press Try again to pick one.";
                            return;
                        }
                        format = dlg.Format;
                    }
                }
                if (gen > 0 && dbFormat != DbFormat.Unknown && dbFormat != format)
                {
                    var answer = MessageBox.Show(this,
                        "This iPod reports itself as a " + ShuffleModels.GenerationName(gen) + ", but its song database is in the " +
                        ShuffleModels.FormatName(dbFormat) + " format.\n\nUse the format that matches the hardware? (Recommended. The old database is backed up first.)",
                        "Shuffle Manager", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
                    if (answer == DialogResult.No) format = dbFormat;
                }

                _deviceName = gen > 0 ? ShuffleModels.GenerationName(gen) : ShuffleModels.FormatName(format);
                SetStatus("Reading the songs on your iPod…");
                _progress.Visible = true;
                var progress = new Progress<(int done, int total)>(p =>
                {
                    _progress.Maximum = Math.Max(1, p.total); _progress.Value = Math.Min(p.done, _progress.Maximum);
                    _readProgress = p;
                    if (p.done % 10 == 0 || p.done == p.total) UpdateBanner();
                });
                var lib = await Task.Run(() =>
                {
                    var l = DeviceLibrary.Open(device, format, progress);
                    if (_settings.SpokenNames && SapiSynth.Instance.Available) l.Voice = SapiSynth.Instance;
                    if (l.Database.Format != format)
                    {
                        // Hardware says another format: convert the database (backed up on save).
                        var tracks = l.Database.Tracks.ToList();
                        l.Database.Format = format;
                        foreach (var t in tracks) t.StopMs = 0;
                        l.Save();
                    }
                    return l;
                });
                _device = device;
                _lib = lib;
                _failedRoot = null;
                _devState = DevState.Ready;
                SetDevice(device);
                int missing = lib.Songs.Count(s => s.Missing);
                SetStatus(lib.Songs.Count + " songs on the iPod." + (missing > 0 ? " " + missing + " song files are missing; use More ▸ Rebuild to tidy up." : ""));
            }
            catch (Exception ex)
            {
                SetStatus("Couldn't open the iPod: " + ex.Message);
                _devState = DevState.Error;
                _devError = ex.Message;
                _failedRoot = root; // don't retry every few seconds; the banner has "Try again"
                if (!_selfTest) MessageBox.Show(this, "Couldn't open the iPod.\n\n" + ex.Message + "\n\nYou can use More ▸ Restore backup if the database was damaged.", "Shuffle Manager", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            finally
            {
                _opening = false;
                _progress.Visible = false;
                if (_devState == DevState.Reading) _devState = _device != null ? DevState.Ready : DevState.None;
                UpdateBanner();
            }
        }

        private void SetDevice(IpodDevice device)
        {
            if (device == null)
            {
                _device = null;
                _lib = null;
                _devName.Text = "No iPod connected";
                _devSub.Text = "Plug in your iPod shuffle";
                _conn.Text = "● No iPod";
                _conn.ForeColor = Theme.Muted;
            }
            else
            {
                _conn.Text = "● iPod connected";
                _conn.ForeColor = Theme.Good;
            }
            bool on = device != null;
            _btnEject.Enabled = _btnRestore.Enabled = _btnCopy.Enabled = _btnEdit.Enabled = _btnRemove.Enabled = on;
            _btnAddFiles.Enabled = _btnAddFolder.Enabled = on;
            _list.Visible = on;
            _emptyHint.Visible = !on;
            _groups.Enabled = on;
            RefreshAll();
            UpdateBanner();
            RaiseLibraryChanged();
        }

        private void RefreshAll()
        {
            RefreshHeader();
            RefreshGroups();
            RefreshList();
        }

        private void RefreshHeader()
        {
            if (_device == null || _lib == null)
            {
                _spaceText.Text = _spaceFree.Text = "";
                _space.Total = 0;
                _space.Invalidate();
                return;
            }
            long total = _device.TotalBytes, free = _device.FreeBytes;
            long pending = _jobs.Snapshot().Where(j => j.State == JobState.Waiting && j.Tag is PendingLoad).Sum(j => ((PendingLoad)j.Tag).Size);
            _devName.Text = _deviceName;
            var root = _device.Root.TrimEnd('\\');
            var lastBackup = _device.ListBackups().Skip(1).FirstOrDefault();
            _devSub.Text = "Drive " + root + " · " + _lib.Songs.Count + " songs" +
                (lastBackup != null ? " · database backed up " + Ago(File.GetLastWriteTime(lastBackup)) : "");
            _spaceText.Text = Format.Size(total - free) + " used of " + Format.Size(total) + (pending > 0 ? " · " + Format.Size(pending) + " waiting" : "");
            _spaceFree.Text = Format.Size(free) + " free";
            _space.Total = total;
            _space.Used = total - free;
            _space.Pending = pending;
            _space.Invalidate();
            LayoutHeader((Panel)_devName.Parent);
        }

        private static string Ago(DateTime t)
        {
            var d = DateTime.Now - t;
            if (d.TotalMinutes < 1) return "just now";
            if (d.TotalMinutes < 60) return (int)d.TotalMinutes + " min ago";
            if (d.TotalHours < 24) return (int)d.TotalHours + " h ago";
            return t.ToString("d MMM yyyy");
        }

        // =====================================================================
        // Library views
        // =====================================================================
        private sealed class GroupItem
        {
            public string Key;
            public string Text;
            public int Count;
            public override string ToString() => Text;
        }

        private string GroupKey(LibrarySong s)
        {
            switch (_groupMode)
            {
                case "Artist": return s.Info.DisplayArtist;
                case "Genre": return s.Info.DisplayGenre;
                default: return s.Info.DisplayAlbum;
            }
        }

        private List<LibrarySong> SongsSnapshot()
        {
            if (_lib == null) return new List<LibrarySong>();
            lock (_libLock) return _lib.Songs.ToList();
        }

        private void RefreshGroups()
        {
            var songs = SongsSnapshot();
            var items = new List<GroupItem> { new GroupItem { Key = null, Text = "All songs", Count = songs.Count } };
            items.AddRange(songs.GroupBy(GroupKey, StringComparer.OrdinalIgnoreCase)
                .OrderBy(g => g.Key.StartsWith("Unknown ") ? 1 : 0).ThenBy(g => g.Key, StringComparer.CurrentCultureIgnoreCase)
                .Select(g => new GroupItem { Key = g.Key, Text = g.Key, Count = g.Count() }));
            var keep = _groupFilter;
            _groups.BeginUpdate();
            _groups.Items.Clear();
            foreach (var i in items) _groups.Items.Add(i);
            var sel = items.FindIndex(i => string.Equals(i.Key, keep, StringComparison.OrdinalIgnoreCase));
            _groups.SelectedIndex = sel >= 0 ? sel : 0;
            _groups.EndUpdate();
        }

        private void DrawGroupItem(object sender, DrawItemEventArgs e)
        {
            if (e.Index < 0) return;
            var item = (GroupItem)_groups.Items[e.Index];
            bool sel = (e.State & DrawItemState.Selected) != 0;
            var g = e.Graphics;
            g.FillRectangle(new SolidBrush(sel ? Theme.Selection : Theme.SidePanel), e.Bounds);
            if (sel) g.FillRectangle(new SolidBrush(Theme.Accent), e.Bounds.X, e.Bounds.Y, 3, e.Bounds.Height);
            var count = item.Count.ToString();
            var cw = TextRenderer.MeasureText(count, Theme.Base).Width;
            TextRenderer.DrawText(g, item.Text, e.Index == 0 ? Theme.Bold : Theme.Base, new Rectangle(e.Bounds.X + 12, e.Bounds.Y, e.Bounds.Width - cw - 20, e.Bounds.Height),
                Color.FromArgb(27, 27, 27), TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.Left);
            TextRenderer.DrawText(g, count, Theme.Base, new Rectangle(e.Bounds.Right - cw - 6, e.Bounds.Y, cw, e.Bounds.Height), Color.FromArgb(136, 136, 136), TextFormatFlags.VerticalCenter);
        }

        private void RefreshList()
        {
            var songs = SongsSnapshot();
            var q = (_search.Text ?? "").Trim();
            IEnumerable<LibrarySong> view = songs;
            if (_groupFilter != null) view = view.Where(s => string.Equals(GroupKey(s), _groupFilter, StringComparison.OrdinalIgnoreCase));
            if (q.Length > 0)
                view = view.Where(s => (s.Info.DisplayTitle(s.LocalPath) + " " + s.Info.DisplayArtist + " " + s.Info.DisplayAlbum + " " + s.Info.DisplayGenre)
                    .IndexOf(q, StringComparison.CurrentCultureIgnoreCase) >= 0);
            var list = view.ToList();
            list = Sort(list);

            _list.BeginUpdate();
            _list.Items.Clear();
            _list.Groups.Clear();
            var groups = new Dictionary<string, ListViewGroup>(StringComparer.OrdinalIgnoreCase);
            foreach (var s in list)
            {
                var key = GroupKey(s);
                if (!groups.TryGetValue(key, out var lvg))
                {
                    var header = key;
                    if (_groupMode == "Album")
                    {
                        var year = s.Info.Year > 0 ? " · " + s.Info.Year : "";
                        header = key + " · " + (string.IsNullOrWhiteSpace(s.Info.AlbumArtist) ? s.Info.DisplayArtist : s.Info.AlbumArtist) + year;
                    }
                    lvg = new ListViewGroup(key, header);
                    groups[key] = lvg;
                    _list.Groups.Add(lvg);
                }
                var it = new ListViewItem(new[]
                {
                    s.Info.TrackNumber > 0 ? s.Info.TrackNumber.ToString() : "",
                    s.Info.DisplayTitle(s.LocalPath) + (s.Missing ? "  (file missing)" : ""),
                    s.Info.DisplayArtist, s.Info.DisplayAlbum, s.Info.DisplayGenre,
                    s.Info.Year > 0 ? s.Info.Year.ToString() : "",
                    s.Info.Duration > TimeSpan.Zero ? Format.Time(s.Info.Duration) : "",
                }, lvg) { Tag = s };
                if (s.Missing) it.ForeColor = Theme.Bad;
                _list.Items.Add(it);
            }
            // Songs still waiting in the queue.
            var waiting = _jobs.Snapshot().Where(j => (j.State == JobState.Waiting || j.State == JobState.Running) && j.Tag is PendingLoad).ToList();
            if (waiting.Count > 0)
            {
                var wg = new ListViewGroup("~waiting", "Waiting to load");
                _list.Groups.Add(wg);
                foreach (var j in waiting)
                {
                    var p = (PendingLoad)j.Tag;
                    _list.Items.Add(new ListViewItem(new[] { "", p.Title + (p.Badge != null ? "   [" + p.Badge + "]" : ""), "", "", "", "", "" }, wg)
                    { ForeColor = Color.FromArgb(110, 110, 110) });
                }
            }
            _list.EndUpdate();
            UpdateSelectionUi();
        }

        private List<LibrarySong> Sort(List<LibrarySong> list)
        {
            Func<LibrarySong, IComparable> key;
            switch (_sortColumn)
            {
                case 1: key = s => s.Info.DisplayTitle(s.LocalPath); break;
                case 2: key = s => s.Info.DisplayArtist; break;
                case 3: key = s => s.Info.DisplayAlbum; break;
                case 4: key = s => s.Info.DisplayGenre; break;
                case 5: key = s => s.Info.Year; break;
                case 6: key = s => s.Info.Duration; break;
                default: key = null; break;
            }
            var ordered = list.OrderBy(GroupKey, StringComparer.CurrentCultureIgnoreCase);
            if (key == null)
                return ordered.ThenBy(s => s.Info.DiscNumber).ThenBy(s => s.Info.TrackNumber).ThenBy(s => s.Info.DisplayTitle(s.LocalPath), StringComparer.CurrentCultureIgnoreCase).ToList();
            return (_sortDesc ? ordered.ThenByDescending(key) : ordered.ThenBy(key)).ToList();
        }

        private List<LibrarySong> SelectedSongs() =>
            _list.SelectedItems.Cast<ListViewItem>().Select(i => i.Tag as LibrarySong).Where(s => s != null).ToList();

        private void UpdateSelectionUi()
        {
            int n = SelectedSongs().Count;
            _selLabel.Text = n == 0 ? "" : n + " selected";
            bool on = _lib != null;
            _btnCopy.Enabled = on && n > 0;
            _btnRemove.Enabled = on && n > 0;
            _btnEdit.Enabled = on && n == 1;
        }

        // =====================================================================
        // Drag and drop
        // =====================================================================
        private void OnDragEnter(object sender, DragEventArgs e)
        {
            if (e.Data.GetDataPresent(VirtualFileDragSource.InternalFormat) || !e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                e.Effect = DragDropEffects.None;
                return;
            }
            e.Effect = _lib != null ? DragDropEffects.Copy : DragDropEffects.None;
            if (!_drop.Hot) { _drop.Hot = true; _drop.Invalidate(); }
        }

        private void OnDragDrop(object sender, DragEventArgs e)
        {
            _drop.Hot = false;
            _drop.Invalidate();
            if (e.Data.GetDataPresent(VirtualFileDragSource.InternalFormat)) return;
            if (e.Data.GetData(DataFormats.FileDrop) is string[] paths && paths.Length > 0)
                BeginInvoke(new Action(() => EnqueueLocal(paths)));
        }

        private Point _groupDragStart;
        private void GroupsMouseDown(object sender, MouseEventArgs e) => _groupDragStart = e.Location;
        private void GroupsMouseMove(object sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left || _lib == null) return;
            var drag = SystemInformation.DragSize;
            if (Math.Abs(e.X - _groupDragStart.X) < drag.Width && Math.Abs(e.Y - _groupDragStart.Y) < drag.Height) return;
            int idx = _groups.IndexFromPoint(_groupDragStart);
            if (idx < 0) return;
            var item = (GroupItem)_groups.Items[idx];
            var songs = SongsSnapshot().Where(s => item.Key == null || string.Equals(GroupKey(s), item.Key, StringComparison.OrdinalIgnoreCase)).ToList();
            DragSongsOut(Sort(songs));
        }

        private void DragSongsOut(List<LibrarySong> songs)
        {
            songs = songs.Where(s => !s.Missing && File.Exists(s.LocalPath)).ToList();
            if (songs.Count == 0) return;
            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var files = new List<VirtualFile>();
            foreach (var s in songs)
            {
                var name = FileNaming.ArtistTitle(s.Info, Path.GetExtension(s.LocalPath), s.LocalPath);
                var unique = FileNaming.Unique(name, n => used.Contains(n));
                used.Add(unique);
                var fi = new FileInfo(s.LocalPath);
                files.Add(new VirtualFile { Name = unique, SourcePath = s.LocalPath, Size = fi.Length, LastWriteUtc = fi.LastWriteTimeUtc });
            }
            var effect = VirtualFileDragSource.DoDrag(files);
            if (effect != DragDropEffects.None) SetStatus("Copied " + files.Count + (files.Count == 1 ? " song" : " songs") + " off the iPod.");
        }

        // =====================================================================
        // Loading onto the iPod
        // =====================================================================
        private sealed class PendingLoad
        {
            public string Title, Badge;
            public long Size;
        }

        private void AddFilesDialog()
        {
            if (_lib == null) return;
            using (var d = new OpenFileDialog
            {
                Multiselect = true, Title = "Choose songs to load onto the iPod",
                Filter = "Audio files|*.mp3;*.m4a;*.m4b;*.wav;*.flac;*.ogg;*.oga;*.opus;*.webm;*.wma;*.aiff;*.aif;*.ape;*.wv;*.aac;*.mp4|All files|*.*",
            })
            {
                if (d.ShowDialog(this) == DialogResult.OK) EnqueueLocal(d.FileNames);
            }
        }

        private void AddFolderDialog()
        {
            if (_lib == null) return;
            using (var d = new FolderBrowserDialog { Description = "Choose a folder of music to load onto the iPod (subfolders included)", ShowNewFolderButton = false })
            {
                if (d.ShowDialog(this) == DialogResult.OK) EnqueueLocal(new[] { d.SelectedPath });
            }
        }

        private async void EnqueueLocal(IEnumerable<string> paths)
        {
            if (_lib == null) { SetStatus("Plug in the iPod first."); return; }
            var skipped = new List<string>();
            SetStatus("Looking for music…");
            var files = await Task.Run(() => MusicPipeline.ExpandSources(paths, skipped));
            if (files.Count == 0)
            {
                SetStatus("No music found there." + (skipped.Count > 0 ? " Skipped " + skipped.Count + " files that aren't audio." : ""));
                return;
            }
            long need = files.Sum(f => { try { return new FileInfo(f).Length; } catch { return 0L; } });
            long free = _device.FreeBytes;
            if (need > free)
            {
                var r = MessageBox.Show(this, "These songs need about " + Format.Size(need) + ", but the iPod only has " + Format.Size(free) + " free.\n\nLoad as many as fit?",
                    "Not enough space", MessageBoxButtons.OKCancel, MessageBoxIcon.Warning);
                if (r != DialogResult.OK) { SetStatus("Nothing loaded."); return; }
            }
            var existing = new HashSet<string>(SongsSnapshot().Select(s => SongKey(s.Info.DisplayArtist, s.Info.DisplayTitle(s.LocalPath), s.Info.Duration)));
            foreach (var f in files) EnqueueLoadFile(f, null, existing);
            SetStatus("Loading " + files.Count + (files.Count == 1 ? " song" : " songs") + "…" + (skipped.Count > 0 ? " Skipped " + skipped.Count + " files that aren't audio." : ""));
            RefreshList();
            RefreshHeader();
        }

        private static string SongKey(string artist, string title, TimeSpan d) =>
            AudioMatcher.Normalize(artist) + "|" + AudioMatcher.Normalize(title) + "|" + (int)Math.Round(d.TotalSeconds / 3.0);

        /// <summary>Queues one PC file for loading. Returns the job.</summary>
        internal Job EnqueueLoadFile(string file, string displayTitle = null, HashSet<string> existing = null, bool audiobook = false, Action<LibrarySong> onLoaded = null)
        {
            var ext = Path.GetExtension(file);
            var pending = new PendingLoad
            {
                Title = displayTitle ?? Path.GetFileNameWithoutExtension(file),
                Badge = AudioFormats.IsDevicePlayableExtension(file) ? null : ext.TrimStart('.').ToUpperInvariant() + " → AAC",
                Size = SafeLength(file),
            };
            var job = new Job
            {
                Title = pending.Title,
                TouchesDevice = true,
                Tag = pending,
                Work = async (j, ct) =>
                {
                    var lib = _lib ?? throw new IOException("The iPod was disconnected.");
                    var info = TagService.Read(file);
                    j.Title = info.DisplayArtist + " - " + info.DisplayTitle(file);
                    if (existing != null && existing.Contains(SongKey(info.DisplayArtist, info.DisplayTitle(file), info.Duration)))
                    {
                        j.Report("Already on the iPod, skipped", 1);
                        if (onLoaded != null) { LibrarySong same; lock (_libLock) same = lib.FindSame(info, file); onLoaded(same); }
                        return;
                    }
                    var p = new Progress<(string stage, double f)>(x => j.Report(x.stage, x.f));
                    using (var prepared = await _pipe.PrepareForDeviceAsync(file, p, ct).ConfigureAwait(false))
                    {
                        j.Report("Copying to iPod", 0);
                        LibrarySong added;
                        lock (_libLock)
                            added = lib.AddFile(prepared.Path, prepared.Info, new Progress<double>(f => j.Report("Copying to iPod", f)), ct, file, audiobook);
                        j.Report(prepared.Converted ? "Converted and loaded" : "Loaded", 1);
                        onLoaded?.Invoke(added);
                    }
                },
            };
            _jobs.Add(job);
            return job;
        }

        private static long SafeLength(string f) { try { return new FileInfo(f).Length; } catch { return 0; } }

        private void OnJobsDrained(bool deviceTouched)
        {
            string message = null;
            try
            {
                var lib = _lib;
                if (lib != null && lib.Dirty)
                {
                    _saving = true;
                    _jobsChanged = true;
                    try { lock (_libLock) lib.Save(); }
                    finally { _saving = false; _jobsChanged = true; }
                    message = "Saved. The iPod's song list is up to date (" + lib.Songs.Count + " songs).";
                }
            }
            catch (Exception ex) { message = "Couldn't save the iPod's song list: " + ex.Message; }
            BeginInvoke(new Action(() =>
            {
                if (message != null) SetStatus(message);
                RefreshAll();
                RaiseLibraryChanged();
                _artistForm?.RefreshOwnership();
            }));
        }

        // =====================================================================
        // Offload, edit, remove
        // =====================================================================
        private void CopySelectedToPc()
        {
            var songs = SelectedSongs();
            if (songs.Count == 0) return;
            using (var d = new FolderBrowserDialog { Description = "Copy " + songs.Count + " songs to… (named \"Artist - Title\")", SelectedPath = _settings.LastOffloadFolder })
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                _settings.LastOffloadFolder = d.SelectedPath;
                _settings.Save();
                var folder = d.SelectedPath;
                var pattern = _settings.OffloadPattern;
                _jobs.Add(new Job
                {
                    Title = "Copy " + songs.Count + " songs to " + folder,
                    Work = (j, ct) => Task.Run(() =>
                    {
                        var written = MusicPipeline.CopyToPc(songs, folder, pattern,
                            new Progress<(int i, int total, string name, double f)>(x => j.Report("Copying " + (x.i + 1) + " of " + x.total + ": " + x.name, (x.i + x.f) / x.total)), ct);
                        j.Title = "Copied " + written.Count + " songs to " + folder;
                    }, ct),
                });
            }
        }

        private void EditSelectedTags()
        {
            var song = SelectedSongs().FirstOrDefault();
            if (song == null || song.Missing) return;
            var info = TagService.Read(song.LocalPath, includeCover: true);
            using (var dlg = new TagEditorForm(info, "Edit song details", null, "Save"))
            {
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                var edited = dlg.Result;
                _jobs.Add(new Job
                {
                    Title = "Update tags: " + edited.DisplayTitle(),
                    TouchesDevice = true,
                    Work = (j, ct) => Task.Run(() => { lock (_libLock) _lib?.UpdateTags(song, edited); }, ct),
                });
            }
        }

        private void RemoveSelected()
        {
            var songs = SelectedSongs();
            if (songs.Count == 0 || _lib == null) return;
            var r = MessageBox.Show(this, "Remove " + songs.Count + (songs.Count == 1 ? " song" : " songs") + " from the iPod?\n\nThe files are deleted from the iPod only. Copies on your PC aren't touched.",
                "Remove songs", MessageBoxButtons.OKCancel, MessageBoxIcon.Question);
            if (r != DialogResult.OK) return;
            _jobs.Add(new Job
            {
                Title = "Remove " + songs.Count + " songs",
                TouchesDevice = true,
                Work = (j, ct) => Task.Run(() => { lock (_libLock) _lib?.Remove(songs); }, ct),
            });
        }

        // =====================================================================
        // Device menu: eject, restore, rebuild, generation
        // =====================================================================
        private async void EjectDevice()
        {
            if (_device == null) return;
            if (_jobs.Pending > 0)
            {
                MessageBox.Show(this, "Please wait until the " + _jobs.Pending + " tasks in Activity finish, or press \"Cancel all\" first.", "Eject", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            var device = _device;
            var lib = _lib;
            _btnEject.Enabled = false;
            SetStatus("Ejecting…");
            string err = null;
            try
            {
                if (lib != null && lib.Dirty) lock (_libLock) lib.Save();
                var root = Path.GetPathRoot(device.Root);
                err = root != null && root.Length >= 2 && root[1] == ':' ? await Task.Run(() => Ejector.Eject(root[0])) : "Eject only works for drive letters.";
            }
            catch (Exception ex) { err = ex.Message; }
            if (err == null)
            {
                SetDevice(null);
                _devState = DevState.Ejected;
                UpdateBanner();
                SetStatus("It's now safe to unplug your iPod.");
            }
            else
            {
                _btnEject.Enabled = true;
                SetStatus(err);
                MessageBox.Show(this, err, "Eject", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        private void RestoreBackup()
        {
            if (_device == null) return;
            var backups = _device.ListBackups();
            if (backups.Count == 0)
            {
                MessageBox.Show(this, "There are no backups yet. A backup is made every time the app changes the iPod's song list.", "Restore backup", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            using (var dlg = new BackupForm(backups))
            {
                if (dlg.ShowDialog(this) != DialogResult.OK || dlg.Selected == null) return;
                try
                {
                    _device.RestoreBackup(dlg.Selected);
                    var root = _device.Root;
                    SetDevice(null);
                    OpenDevice(root);
                    SetStatus("Backup restored. Song files that aren't in that backup stay on the iPod; use More ▸ Rebuild to include them.");
                }
                catch (Exception ex) { MessageBox.Show(this, ex.Message, "Restore backup", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
            }
        }

        private void ShowMoreMenu()
        {
            var m = new ContextMenuStrip();
            var on = _device != null;
            m.Items.Add("Saved playlists…", null, (s, e) => OpenPlaylists());
            m.Items.Add(new ToolStripSeparator());
            m.Items.Add("Rebuild song list from files on the iPod", null, (s, e) => Rebuild()).Enabled = on;
            m.Items.Add("Change iPod generation…", null, (s, e) => ChangeGeneration()).Enabled = on;
            m.Items.Add("Open iPod in Explorer", null, (s, e) => Process.Start("explorer.exe", _device.Root)).Enabled = on;
            m.Items.Add(new ToolStripSeparator());
            m.Items.Add("Open my downloads folder", null, (s, e) => { Directory.CreateDirectory(_settings.MusicFolder); Process.Start("explorer.exe", _settings.MusicFolder); });
            m.Items.Add("Settings…", null, (s, e) => { using (var f = new SettingsForm(_settings)) f.ShowDialog(this); });
            m.Items.Add("About", null, (s, e) => MessageBox.Show(this,
                "Shuffle Manager " + Application.ProductVersion + "\n\nLoads music onto an iPod shuffle and copies it back off, without iTunes.\n" +
                "Uses yt-dlp and ffmpeg (downloaded on first use) and MusicBrainz for song details.\n\n" +
                "Only download music you have the rights to.", "About", MessageBoxButtons.OK, MessageBoxIcon.Information));
            m.Show(_btnMore, new Point(0, _btnMore.Height));
        }

        private void Rebuild()
        {
            if (_lib == null) return;
            _jobs.Add(new Job
            {
                Title = "Rebuild song list from files on the iPod",
                TouchesDevice = true,
                Work = (j, ct) => Task.Run(() =>
                {
                    (int added, int removed) r;
                    lock (_libLock) r = _lib.RebuildFromDevice();
                    j.Title = "Rebuilt song list: " + r.added + " added, " + r.removed + " missing removed";
                }, ct),
            });
        }

        private void ChangeGeneration()
        {
            if (_lib == null) return;
            using (var dlg = new GenerationForm(_lib.Database.Format))
            {
                if (dlg.ShowDialog(this) != DialogResult.OK || dlg.Format == _lib.Database.Format) return;
                lock (_libLock)
                {
                    _lib.Database.Format = dlg.Format;
                    foreach (var t in _lib.Database.Tracks) t.StopMs = 0;
                    _lib.Save();
                }
                _deviceName = ShuffleModels.FormatName(dlg.Format);
                RefreshAll();
                SetStatus("Database rewritten for the " + _deviceName + ". The old one is backed up.");
            }
        }

        // =====================================================================
        // YouTube and artist search
        // =====================================================================
        private void FetchYouTube()
        {
            var url = (_url.Text ?? "").Trim();
            if (url.Length == 0) { SetStatus("Paste a YouTube link first."); _url.Focus(); return; }
            if (!Uri.TryCreate(url, UriKind.Absolute, out _)) { SetStatus("That doesn't look like a link."); return; }
            _url.Clear();
            _jobs.Add(new Job
            {
                Title = "Reading video info",
                Work = async (j, ct) =>
                {
                    var yt = await _tools.EnsureYtDlpAsync(new Progress<(string s, double f)>(x => j.Report(x.s, x.f)), ct).ConfigureAwait(false);
                    var ff = await _tools.EnsureFfmpegAsync(new Progress<(string s, double f)>(x => j.Report(x.s, x.f)), ct).ConfigureAwait(false);
                    j.Report("Reading video info", -1);
                    var info = await new YouTubeClient(yt).GetInfoAsync(url, ct).ConfigureAwait(false);
                    j.Title = info.VideoTitle;
                    if (info.Duration >= LongAudio.Threshold)
                    {
                        j.Report("Long video: choose how to save it", 1);
                        BeginInvoke(new Action(() => OfferLongAudio(info)));
                        return;
                    }
                    var tags = info.SuggestTags();
                    j.Report("Fetching thumbnail", -1);
                    if (!string.IsNullOrEmpty(info.ThumbnailUrl))
                        tags.Cover = await _pipe.FetchSquareCoverAsync(new Ffmpeg(ff), info.ThumbnailUrl, Path.Combine(_pipe.WorkDir, "thumb-" + Guid.NewGuid().ToString("N")), ct).ConfigureAwait(false);
                    j.Report("Waiting for you to check the details", 1);
                    BeginInvoke(new Action(() => ConfirmYouTube(info, tags)));
                },
            });
        }

        private void ConfirmYouTube(YouTubeInfo info, TrackInfo tags)
        {
            var source = "From YouTube: \"" + info.VideoTitle + "\" · channel " + info.Channel +
                (info.UploadDate.HasValue ? " · uploaded " + info.UploadDate.Value.ToString("d MMM yyyy") : "") + " · " + Format.Time(info.Duration);
            var saveAs = info.HasM4aAudio ? "AAC, copied straight from YouTube's M4A stream (no re-encoding)" : "AAC " + _settings.AacBitrate + " kbps (converted from YouTube's Opus audio)";
            using (var dlg = new TagEditorForm(tags, "Check the song details before loading", source, _lib != null ? "Load onto iPod" : "Save to PC", saveAs))
            {
                if (dlg.ShowDialog(this) != DialogResult.OK) return;
                var final = dlg.Result;
                var dest = Path.Combine(_settings.MusicFolder, FileNaming.Expand(_settings.YouTubePattern, final));
                QueueDownload(info.Url ?? ("https://www.youtube.com/watch?v=" + info.Id), final, null, dest, _lib != null);
            }
        }

        /// <summary>Queues a download (YouTube → tagged .m4a on the PC) and optionally loading it onto the iPod afterwards.</summary>
        internal void QueueDownload(string url, TrackInfo tags, string coverUrl, string destinationWithoutExt, bool loadAfter, Action<string> onSaved = null)
        {
            _jobs.Add(new Job
            {
                Title = "Download: " + tags.DisplayArtist + " - " + tags.DisplayTitle(),
                Work = async (j, ct) =>
                {
                    var p = new Progress<(string s, double f)>(x => j.Report(x.s, x.f));
                    var path = await _pipe.DownloadToFileAsync(url, tags, coverUrl, destinationWithoutExt, p, ct).ConfigureAwait(false);
                    j.Title = "Saved " + Path.GetFileName(path);
                    onSaved?.Invoke(path);
                    if (loadAfter && _lib != null)
                        BeginInvoke(new Action(() => EnqueueLoadFile(path, tags.DisplayArtist + " - " + tags.DisplayTitle())));
                },
            });
        }

        private void OpenArtistSearch()
        {
            if (_artistForm == null || _artistForm.IsDisposed)
            {
                _artistForm = new ArtistSearchForm(this, _settings, _tools);
                _artistForm.Show(this);
            }
            else _artistForm.Activate();
        }

        /// <summary>For the artist search: is a song with this artist/title already on the iPod?</summary>
        internal bool IsOnIpod(string artist, string title)
        {
            var a = AudioMatcher.Normalize(artist);
            var t = AudioMatcher.Normalize(title);
            return SongsSnapshot().Any(s => AudioMatcher.Normalize(s.Info.DisplayTitle(s.LocalPath)) == t && AudioMatcher.Normalize(s.Info.DisplayArtist).Contains(a));
        }

        internal bool HasIpod => _lib != null;
        internal JobQueue Jobs => _jobs;

        // =====================================================================
        // Activity + status
        // =====================================================================
        private void RefreshActivity()
        {
            var jobs = _jobs.Snapshot().OrderBy(j => j.State == JobState.Running ? 0 : j.State == JobState.Waiting ? 1 : 2).ThenByDescending(j => j.Finished).ToList();
            _activity.BeginUpdate();
            var top = _activity.TopIndex;
            _activity.Items.Clear();
            foreach (var j in jobs) _activity.Items.Add(j);
            if (top < _activity.Items.Count) _activity.TopIndex = top;
            _activity.EndUpdate();

            var running = jobs.FirstOrDefault(j => j.State == JobState.Running);
            int waiting = jobs.Count(j => j.State == JobState.Waiting);
            if (running != null)
            {
                _progress.Visible = true;
                _progress.Style = running.Progress < 0 ? ProgressBarStyle.Marquee : ProgressBarStyle.Continuous;
                _progress.Maximum = 1000;
                if (running.Progress >= 0) _progress.Value = (int)(Math.Max(0, Math.Min(1, running.Progress)) * 1000);
                _status.Text = running.Stage + ": " + running.Title + (waiting > 0 ? "  (" + waiting + " more waiting)" : "");
            }
            else if (!_opening)
            {
                _progress.Visible = false;
            }
            if (running != null || waiting > 0) { RefreshHeader(); }
            if (jobs.Any(j => j.Tag is PendingLoad && j.State >= JobState.Done && (DateTime.Now - j.Finished).TotalSeconds < 1)) RefreshList();
        }

        private void DrawActivityItem(object sender, DrawItemEventArgs e)
        {
            if (e.Index < 0) return;
            var j = (Job)_activity.Items[e.Index];
            var g = e.Graphics;
            var b = e.Bounds;
            g.FillRectangle(new SolidBrush((e.State & DrawItemState.Selected) != 0 ? Theme.Selection : Color.FromArgb(252, 252, 252)), b);
            Color stageColor = j.State == JobState.Failed ? Theme.Bad : j.State == JobState.Done ? Theme.Good : j.State == JobState.Cancelled ? Theme.Muted : Color.FromArgb(60, 60, 60);
            string prefix = j.State == JobState.Done ? "✓ " : j.State == JobState.Failed ? "✕ " : "";
            TextRenderer.DrawText(g, prefix + j.Title, Theme.Base, new Rectangle(b.X + 4, b.Y + 3, b.Width - 50, 18), Color.FromArgb(27, 27, 27), TextFormatFlags.EndEllipsis);
            TextRenderer.DrawText(g, j.State == JobState.Failed ? (j.Error ?? "Failed") + " (double-click)" : j.Stage, Theme.Small, new Rectangle(b.X + 4, b.Y + 20, b.Width - 50, 16), stageColor, TextFormatFlags.EndEllipsis);
            if (j.State == JobState.Running)
            {
                var pct = j.Progress >= 0 ? (int)(j.Progress * 100) + "%" : "…";
                TextRenderer.DrawText(g, pct, Theme.Small, new Rectangle(b.Right - 44, b.Y + 3, 40, 16), Color.FromArgb(60, 60, 60), TextFormatFlags.Right);
                g.FillRectangle(new SolidBrush(Color.FromArgb(229, 229, 229)), b.X + 4, b.Bottom - 5, b.Width - 8, 3);
                if (j.Progress >= 0) g.FillRectangle(new SolidBrush(Theme.Accent), b.X + 4, b.Bottom - 5, (int)((b.Width - 8) * Math.Min(1, j.Progress)), 3);
            }
        }

        /// <summary>
        /// Opens this window and every dialog off-screen, exercises the view switches and resizes,
        /// and closes them again. Catches start-up crashes in CI without an iPod or a network.
        /// </summary>
        internal static Action<string> SelfTestStep = _ => { };

        internal static List<string> RunUiSelfTest()
        {
            var failures = new List<string>();
            if (!(SynchronizationContext.Current is WindowsFormsSynchronizationContext))
                failures.Add("Self-test isn't running on a WinForms message loop.");
            void Pump() { for (int i = 0; i < 5; i++) { Application.DoEvents(); Thread.Sleep(20); } }
            void Check(string name, Func<Form> make, Action<Form> poke = null)
            {
                SelfTestStep(name);
                try
                {
                    using (var f = make())
                    {
                        f.StartPosition = FormStartPosition.Manual;
                        f.Location = new Point(-4000, -4000);
                        f.ShowInTaskbar = false;
                        SelfTestStep(name + " show");
                        f.Show();
                        Pump();
                        SelfTestStep(name + " poke");
                        poke?.Invoke(f);
                        SelfTestStep(name + " resize");
                        f.Size = new Size(f.MinimumSize.Width > 0 ? f.MinimumSize.Width : 640, f.MinimumSize.Height > 0 ? f.MinimumSize.Height : 480);
                        Pump();
                        SelfTestStep(name + " close");
                        f.Close();
                        Pump();
                        SelfTestStep(name + " closed");
                    }
                }
                catch (Exception ex) { failures.Add(name + ": " + ex); }
            }

            MainForm main = null;
            try
            {
                SelfTestStep("main = new MainForm(true)");
                main = new MainForm(true) { StartPosition = FormStartPosition.Manual, Location = new Point(-4000, -4000), ShowInTaskbar = false };
                main.Show();
                Pump();
                SelfTestStep("main._rbArtist.Checked = true;");
                main._rbArtist.Checked = true; Pump();
                main._rbGenre.Checked = true; Pump();
                main._rbAlbum.Checked = true; Pump();
                main._search.Text = "x"; main._search.Text = ""; Pump();
                SelfTestStep("main.Size = main.MinimumSize;");
                main.Size = main.MinimumSize; Pump();
                main.WindowState = FormWindowState.Maximized; Pump();
                main.WindowState = FormWindowState.Normal; Pump();
            }
            catch (Exception ex) { failures.Add("MainForm: " + ex); }

            // Status banner: every state, then a real open of a fake iPod folder.
            if (main != null)
            {
                string fake = Path.Combine(Path.GetTempPath(), "ShuffleManager-selftest-" + Guid.NewGuid().ToString("N"));
                try
                {
                    SelfTestStep("foreach (DevState st in Enum.GetValues(t");
                    foreach (DevState st in Enum.GetValues(typeof(DevState)))
                    {
                        main._devState = st; main._failedRoot = "C:\\"; main._readingRoot = "C:\\"; main._devError = "test";
                        SelfTestStep("banner " + st);
                        main.UpdateBanner(); Pump();
                        if (st != DevState.Ready && st != DevState.Busy && main._devState != st) failures.Add("Banner: state " + st + " changed to " + main._devState);
                    }
                    main._devState = DevState.None; main._failedRoot = null;
                    Directory.CreateDirectory(Path.Combine(fake, "iPod_Control", "iTunes"));
                    Directory.CreateDirectory(Path.Combine(fake, "iPod_Control", "Music", "F00"));
                    File.WriteAllBytes(Path.Combine(fake, "iPod_Control", "iTunes", "iTunesSD"), new ShuffleDatabase { Format = DbFormat.Gen34 }.Serialize());
                    SelfTestStep("main.OpenDevice(fake");
                    main.OpenDevice(fake + "\\");
                    var until = DateTime.Now.AddSeconds(15);
                    while (main._devState != DevState.Ready && main._devState != DevState.Error && DateTime.Now < until) Pump();
                    if (main._devState != DevState.Ready) failures.Add("Open fake iPod: state " + main._devState + " " + main._devError + " / banner: " + main._banner.Headline);
                    else if (!main._banner.Headline.StartsWith("iPod connected")) failures.Add("Banner after open says: " + main._banner.Headline);
                    SelfTestStep("main.SetDevice(null); main._devState = D");
                    main.SetDevice(null); main._devState = DevState.Ejected; main.UpdateBanner(); Pump();
                    if (main._banner.Headline != "Ejected · safe to unplug") failures.Add("Banner after eject says: " + main._banner.Headline);
                }
                catch (Exception ex) { failures.Add("Banner: " + ex); }
                finally { try { Directory.Delete(fake, true); } catch { } }
            }

            // Windows' voice for spoken names (the CI machine may have none; then it's only reported).
            SelfTestStep("voice");
            try
            {
                if (SapiSynth.Instance.Available)
                {
                    var pcm = SapiSynth.Instance.SpeakPcm("Gym playlist");
                    if (pcm == null || pcm.Length < 4410) failures.Add("Voice: Windows voice gave no audio.");
                    else SelfTestStep("voice ok: " + SapiSynth.Instance.VoiceName + ", " + pcm.Length + " bytes");
                }
                else SelfTestStep("voice: none installed");
            }
            catch (Exception ex) { failures.Add("Voice: " + ex); }

            if (main != null)
            {
                Check("ArtistSearchForm", () => new ArtistSearchForm(main, main._settings, main._tools), f =>
                {
                    foreach (var r in AllControls(f).OfType<RadioButton>()) { r.Checked = true; Pump(); }
                });
                Check("GenerationForm", () => new GenerationForm());
                Check("GenerationForm(Gen34)", () => new GenerationForm(DbFormat.Gen34));
                Check("BackupForm", () => new BackupForm(new List<string>()));
                Check("SettingsForm", () => new SettingsForm(main._settings));
                Check("TagEditorForm", () => new TagEditorForm(new TrackInfo { Title = "Song", Artist = "Artist" }, "Edit song details", "From YouTube: test", "Save", "AAC 256 kbps"));
                Check("PlaylistsForm", () => new PlaylistsForm(main));
                Check("LongAudioForm(empty)", () => new LongAudioForm(main, null, false));
                Check("LongAudioForm(video)", () =>
                {
                    var v = new YouTubeInfo { Id = "x", Url = "https://www.youtube.com/watch?v=x", VideoTitle = "A Long Lecture (Full Audio)", Channel = "Some University", Duration = TimeSpan.FromMinutes(95) };
                    v.Chapters.Add(new YouTubeChapter { Title = "One", Start = TimeSpan.Zero, End = TimeSpan.FromMinutes(50) });
                    v.Chapters.Add(new YouTubeChapter { Title = "Two", Start = TimeSpan.FromMinutes(50), End = TimeSpan.FromMinutes(95) });
                    return new LongAudioForm(main, v, true);
                }, f => { foreach (var r in AllControls(f).OfType<RadioButton>()) { r.Checked = true; Pump(); } });
                Check("TagEditorForm(empty)", () => new TagEditorForm(new TrackInfo(), "Edit song details", null, "Save"));
                SelfTestStep("try { main.Close(); main.Dispose(); }");
                try { main.Close(); main.Dispose(); } catch (Exception ex) { failures.Add("MainForm close: " + ex); }
            }
            return failures;
        }

        private static IEnumerable<Control> AllControls(Control root)
        {
            foreach (Control c in root.Controls)
            {
                yield return c;
                foreach (var d in AllControls(c)) yield return d;
            }
        }

        internal void SetStatus(string text)
        {
            if (InvokeRequired) { BeginInvoke(new Action(() => SetStatus(text))); return; }
            _status.Text = text;
        }

        private void OnClosing(object sender, FormClosingEventArgs e)
        {
            if (_jobs.Pending > 0)
            {
                var r = MessageBox.Show(this, _jobs.Pending + " tasks are still running. Stop them and quit?\n\nSongs already copied are kept; the iPod's song list is saved first.",
                    "Quit", MessageBoxButtons.OKCancel, MessageBoxIcon.Warning);
                if (r != DialogResult.OK) { e.Cancel = true; return; }
                _jobs.CancelAll();
            }
            try { if (_lib != null && _lib.Dirty) lock (_libLock) _lib.Save(); } catch { }
            _settings.Save();
        }
    }
}
