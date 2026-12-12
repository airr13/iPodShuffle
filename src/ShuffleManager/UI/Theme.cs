using System.Drawing;
using System.Windows.Forms;

namespace ShuffleManager.UI
{
    internal static class Theme
    {
        public static readonly Color Accent = Color.FromArgb(0, 103, 192);
        public static readonly Color AccentLight = Color.FromArgb(127, 181, 230);
        public static readonly Color Selection = Color.FromArgb(219, 233, 247);
        public static readonly Color Window = Color.FromArgb(243, 243, 243);
        public static readonly Color Panel = Color.White;
        public static readonly Color SidePanel = Color.FromArgb(250, 250, 250);
        public static readonly Color Border = Color.FromArgb(221, 221, 221);
        public static readonly Color Muted = Color.FromArgb(102, 102, 102);
        public static readonly Color Good = Color.FromArgb(15, 123, 63);
        public static readonly Color Warn = Color.FromArgb(122, 91, 0);
        public static readonly Color Bad = Color.FromArgb(178, 34, 34);

        public static readonly Font Base = new Font("Segoe UI", 9f);
        public static readonly Font Bold = new Font("Segoe UI", 9f, FontStyle.Bold);
        public static readonly Font Title = new Font("Segoe UI Semibold", 12f);
        public static readonly Font Small = new Font("Segoe UI", 8.25f);
        public static readonly Font Caps = new Font("Segoe UI", 7.75f, FontStyle.Bold);

        public static Button Button(string text, bool primary = false)
        {
            var b = new Button
            {
                Text = text,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowOnly,
                FlatStyle = FlatStyle.Flat,
                Font = Base,
                Padding = new Padding(8, 2, 8, 2),
                Height = 30,
                BackColor = primary ? Accent : Color.FromArgb(253, 253, 253),
                ForeColor = primary ? Color.White : Color.FromArgb(27, 27, 27),
                Cursor = Cursors.Hand,
                UseVisualStyleBackColor = false,
            };
            b.FlatAppearance.BorderColor = primary ? Accent : Color.FromArgb(200, 200, 200);
            b.FlatAppearance.MouseOverBackColor = primary ? Color.FromArgb(0, 90, 170) : Color.FromArgb(240, 244, 249);
            return b;
        }

        public static Label Label(string text, Font font = null, Color? color = null) =>
            new Label { Text = text, AutoSize = true, Font = font ?? Base, ForeColor = color ?? Color.FromArgb(27, 27, 27), BackColor = Color.Transparent };
    }

    /// <summary>Panel with a 1px border, used for the cards on the right.</summary>
    internal class CardPanel : Panel
    {
        public CardPanel() { BackColor = Color.FromArgb(252, 252, 252); Padding = new Padding(12); DoubleBuffered = true; }
        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            using (var p = new Pen(Color.FromArgb(224, 224, 224))) e.Graphics.DrawRectangle(p, 0, 0, Width - 1, Height - 1);
        }
    }

    /// <summary>Free-space bar: used (accent), pending (light accent), free (grey).</summary>
    internal sealed class SpaceBar : Control
    {
        public long Total { get; set; }
        public long Used { get; set; }
        public long Pending { get; set; }
        public SpaceBar() { DoubleBuffered = true; Height = 12; }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            using (var bg = new SolidBrush(Color.FromArgb(229, 229, 229))) g.FillRectangle(bg, 0, 0, Width, Height);
            if (Total <= 0) return;
            int u = (int)(Width * System.Math.Min(1.0, (double)Used / Total));
            int p = (int)(Width * System.Math.Min(1.0, (double)(Used + Pending) / Total)) - u;
            using (var a = new SolidBrush(Theme.Accent)) g.FillRectangle(a, 0, 0, u, Height);
            using (var b = new SolidBrush(Pending > 0 && Used + Pending > Total ? Theme.Bad : Theme.AccentLight)) g.FillRectangle(b, u, 0, p, Height);
        }
    }

    /// <summary>Dashed drop target.</summary>
    internal sealed class DropZone : Control
    {
        public bool Hot { get; set; }
        public string Hint { get; set; } = "Drag files or folders here";
        public string SubHint { get; set; } = "MP3, AAC and WAV are copied as they are.\nFLAC, Opus, OGG and WMA are converted.";
        public DropZone() { DoubleBuffered = true; Height = 110; AllowDrop = true; Cursor = Cursors.Hand; }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Hot ? Color.FromArgb(232, 242, 252) : Color.FromArgb(247, 249, 251));
            using (var p = new Pen(Hot ? Theme.Accent : Color.FromArgb(185, 198, 211), 2) { DashStyle = System.Drawing.Drawing2D.DashStyle.Dash })
                g.DrawRectangle(p, 1, 1, Width - 3, Height - 3);
            var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
            using (var big = new Font("Segoe UI", 16f))
                g.DrawString("⇩", big, new SolidBrush(Color.FromArgb(122, 142, 163)), new RectangleF(0, 6, Width, 34), sf);
            g.DrawString(Hint, Theme.Base, new SolidBrush(Color.FromArgb(70, 80, 95)), new RectangleF(0, 38, Width, 20), sf);
            g.DrawString(SubHint, Theme.Small, new SolidBrush(Color.FromArgb(120, 130, 145)), new RectangleF(4, 58, Width - 8, 44), sf);
        }
    }
}
