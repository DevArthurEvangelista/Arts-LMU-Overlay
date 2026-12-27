using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace Arthur.LmuOverlay
{
    internal sealed class VoiceStatusOverlay : Form
    {
        string heading = "";
        string detail = "";
        Color accent = Color.DeepSkyBlue;
        readonly Timer watchdog = new Timer { Interval = 200 };
        DateTime expires = DateTime.MinValue;
        public Func<bool> ShouldRemainVisible;
        public event Action<string> Expired;

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= 0x080000A0; // WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW | WS_EX_TRANSPARENT
                return cp;
            }
        }

        public VoiceStatusOverlay()
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            TopMost = true;
            Size = new Size(390, 74);
            BackColor = Theme.Background;
            ForeColor = Theme.Text;
            DoubleBuffered = true;
            watchdog.Tick += delegate
            {
                if (Visible && ((ShouldRemainVisible != null && !ShouldRemainVisible()) || DateTime.UtcNow >= expires))
                {
                    string previous = heading;
                    Clear();
                    var handler = Expired;
                    if (handler != null && !string.IsNullOrEmpty(previous) &&
                        (previous.StartsWith("Ouvindo") || previous.StartsWith("Transcrevendo") || previous.StartsWith("Traduzindo")))
                        handler(previous);
                }
            };
            watchdog.Start();
        }

        public void Display(string title, string description, Color color, double durationSeconds)
        {
            heading = title ?? "";
            detail = description ?? "";
            accent = color;
            bool isListening = heading.StartsWith("Ouvindo");
            expires = DateTime.UtcNow.AddSeconds(durationSeconds > 0 ? durationSeconds : (isListening ? 14 : 95));
            IntPtr fg = Win32.GetForegroundWindow();
            Rectangle area = fg == IntPtr.Zero ? Screen.PrimaryScreen.WorkingArea : Screen.FromHandle(fg).WorkingArea;
            Location = new Point(area.Left + (area.Width - Width) / 2, area.Bottom - Height - 92);
            if (!Visible) Show();
            Invalidate();
        }

        public void Clear()
        {
            if (Visible) Hide();
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x21) { m.Result = new IntPtr(3); return; }
            if (m.Msg == 0x84) { m.Result = new IntPtr(-1); return; }
            base.WndProc(ref m);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) watchdog.Dispose();
            base.Dispose(disposing);
        }

        protected override void OnSizeChanged(EventArgs e)
        {
            base.OnSizeChanged(e);
            if (Width < 20 || Height < 20) return;
            using (var path = PitGeometry.Chamfer(0, 0, Width, Height, 12f, 0f))
            {
                var old = Region;
                Region = new Region(path);
                if (old != null) old.Dispose();
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
            using (var path = PitGeometry.Chamfer(0.5f, 0.5f, Width - 1f, Height - 1f, 12f, 0f))
            {
                using (var bg = new SolidBrush(Theme.Background)) g.FillPath(bg, path);
                using (var border = new Pen(Color.FromArgb(145, accent), 1.5f)) g.DrawPath(border, path);
            }
            using (var bar = new SolidBrush(accent)) g.FillRectangle(bar, 0, 0, 4.5f, Height);
            using (var ring = new Pen(accent, 2.5f)) g.DrawEllipse(ring, 18, 21, 28, 28);
            using (var dot = new SolidBrush(accent)) g.FillEllipse(dot, 27, 30, 10, 10);
            using (var titleFont = new Font(Theme.DisplayFont, 12.5f, FontStyle.Bold))
            using (var detailFont = new Font(Theme.BodyFont, 9f, FontStyle.Regular))
            using (var titleBrush = new SolidBrush(Theme.Text))
            using (var detailBrush = new SolidBrush(Theme.Muted))
            {
                g.DrawString(heading.ToUpper(Format.Br), titleFont, titleBrush, 58f, 11f);
                g.DrawString(detail, detailFont, detailBrush, new RectangleF(58f, 38f, Width - 70, 27f));
            }
        }
    }
}
