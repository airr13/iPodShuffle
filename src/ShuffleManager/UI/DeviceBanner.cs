using System;
using System.Drawing;
using System.Windows.Forms;

namespace ShuffleManager.UI
{
    internal enum DevState { None, UsbOnly, Reading, Ready, Busy, Error, Ejected }

    internal enum BannerKind { Idle, Info, Good, Busy, Bad }

    /// <summary>
    /// The full-width strip under the header that says, in one glance, whether the iPod is
    /// connected and what it's doing. Coloured by state, with an optional action button.
    /// </summary>
    internal sealed class DeviceBanner : Panel
    {
        private readonly Label _headline, _detail;
        private readonly Button _action;
        private BannerKind _kind = BannerKind.Idle;
        private int _pulse;
        private readonly Timer _anim = new Timer { Interval = 120 };

        public event Action ActionClicked;

        public DeviceBanner()
        {
            Height = 46;
            DoubleBuffered = true;
            Padding = new Padding(44, 5, 12, 5);
            _headline = new Label { AutoSize = true, Font = new Font("Segoe UI Semibold", 10.5f), Location = new Point(44, 5), BackColor = Color.Transparent };
            _detail = new Label { AutoSize = false, AutoEllipsis = true, Font = Theme.Base, Location = new Point(45, 25), Height = 18, BackColor = Color.Transparent };
            _action = Theme.Button("Eject safely");
            _action.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            _action.Click += (s, e) => ActionClicked?.Invoke();
            Controls.AddRange(new Control[] { _headline, _detail, _action });
            Resize += (s, e) => LayoutParts();
            _anim.Tick += (s, e) => { _pulse = (_pulse + 1) % 16; Invalidate(new Rectangle(10, 0, 30, Height)); };
            Set(BannerKind.Idle, "No iPod connected", "", null);
        }

        public void Set(BannerKind kind, string headline, string detail, string action)
        {
            _kind = kind;
            if (_headline.Text != headline) _headline.Text = headline;
            if (_detail.Text != detail) _detail.Text = detail;
            _action.Visible = action != null;
            if (action != null && _action.Text != action) _action.Text = action;
            var (bg, fg) = Colors(kind);
            BackColor = bg;
            _headline.ForeColor = fg;
            _detail.ForeColor = Color.FromArgb(60, 60, 60);
            bool animate = kind == BannerKind.Info || kind == BannerKind.Busy;
            if (animate && !_anim.Enabled) _anim.Start();
            if (!animate && _anim.Enabled) { _anim.Stop(); _pulse = 0; }
            LayoutParts();
            Invalidate();
        }

        public string Headline => _headline.Text;

        private void LayoutParts()
        {
            if (_action.Visible) _action.Location = new Point(Width - _action.Width - 12, (Height - _action.Height) / 2);
            int right = _action.Visible ? _action.Left - 12 : Width - 12;
            _detail.Width = Math.Max(50, right - _detail.Left);
        }

        private static (Color bg, Color fg) Colors(BannerKind k)
        {
            switch (k)
            {
                case BannerKind.Good: return (Color.FromArgb(230, 244, 234), Theme.Good);
                case BannerKind.Busy: return (Color.FromArgb(255, 244, 206), Theme.Warn);
                case BannerKind.Bad: return (Color.FromArgb(253, 231, 233), Theme.Bad);
                case BannerKind.Info: return (Color.FromArgb(222, 236, 249), Theme.Accent);
                default: return (Color.FromArgb(240, 240, 240), Color.FromArgb(70, 70, 70));
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            var g = e.Graphics;
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            var fg = Colors(_kind).fg;
            using (var stripe = new SolidBrush(fg)) g.FillRectangle(stripe, 0, 0, 5, Height);
            int cx = 24, cy = Height / 2, r = 7;
            if (_kind == BannerKind.Info || _kind == BannerKind.Busy)
            {
                // a small spinner: dots around a circle, one bright
                for (int i = 0; i < 8; i++)
                {
                    double a = i * Math.PI / 4;
                    int alpha = ((i - _pulse / 2 + 8) % 8) == 0 ? 255 : 70;
                    using (var b = new SolidBrush(Color.FromArgb(alpha, fg)))
                        g.FillEllipse(b, (float)(cx + Math.Cos(a) * 8 - 2), (float)(cy + Math.Sin(a) * 8 - 2), 4, 4);
                }
            }
            else
            {
                using (var b = new SolidBrush(fg)) g.FillEllipse(b, cx - r, cy - r, 2 * r, 2 * r);
                using (var p = new Pen(Color.White, 2f))
                {
                    if (_kind == BannerKind.Good) g.DrawLines(p, new[] { new Point(cx - 4, cy), new Point(cx - 1, cy + 3), new Point(cx + 4, cy - 3) });
                    else if (_kind == BannerKind.Bad) { g.DrawLine(p, cx, cy - 4, cx, cy + 1); g.FillEllipse(Brushes.White, cx - 1, cy + 3, 2, 2); }
                    else g.DrawLine(p, cx - 4, cy, cx + 4, cy);
                }
            }
            using (var border = new Pen(Theme.Border)) g.DrawLine(border, 0, Height - 1, Width, Height - 1);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) _anim.Dispose();
            base.Dispose(disposing);
        }
    }
}
