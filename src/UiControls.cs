using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Arthur.LmuOverlay
{
    internal static class WindowChrome
    {
        [DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

        public static void ApplyDarkTitleBar(Form form)
        {
            if (form == null) return;
            Action apply = delegate
            {
                try
                {
                    if (!form.IsHandleCreated) return;
                    int one = 1;
                    if (DwmSetWindowAttribute(form.Handle, 20, ref one, 4) != 0)
                        DwmSetWindowAttribute(form.Handle, 19, ref one, 4);
                }
                catch { }
            };
            if (form.IsHandleCreated) apply();
            else form.HandleCreated += delegate { apply(); };
        }
    }

    internal static class UiFonts
    {
        public static readonly Font Body9 = new Font(Theme.BodyFont, 9f, FontStyle.Regular);
        public static readonly Font Body95 = new Font(Theme.BodyFont, 9.5f, FontStyle.Regular);
        public static readonly Font Body95Bold = new Font(Theme.BodyFont, 9.5f, FontStyle.Bold);
        public static readonly Font Body10Bold = new Font(Theme.BodyFont, 10f, FontStyle.Bold);
        public static readonly Font Data85Bold = new Font(Theme.DataFont, 8.5f, FontStyle.Bold);
        public static readonly Font Data9 = new Font(Theme.DataFont, 9f, FontStyle.Regular);
        public static readonly Font Data10Bold = new Font(Theme.DataFont, 10f, FontStyle.Bold);
        public static readonly Font Display16Bold = new Font(Theme.DisplayFont, 16f, FontStyle.Bold);
    }

    internal enum PitButtonKind { Secondary, Primary, Danger, Subtle }

    internal sealed class PitButton : Button
    {
        PitButtonKind kind = PitButtonKind.Secondary;
        bool hovered, pressed;

        public PitButtonKind Kind
        {
            get { return kind; }
            set { kind = value; Invalidate(); }
        }

        public PitButton()
        {
            FlatStyle = FlatStyle.Flat;
            FlatAppearance.BorderSize = 0;
            Cursor = Cursors.Hand;
            UseMnemonic = false;
            Font = UiFonts.Body95Bold;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
            MouseEnter += delegate { hovered = true; Invalidate(); };
            MouseLeave += delegate { hovered = false; pressed = false; Invalidate(); };
            MouseDown += delegate(object s, MouseEventArgs me) { if (me.Button == MouseButtons.Left) { pressed = true; Invalidate(); } };
            MouseUp += delegate(object s, MouseEventArgs me) { if (me.Button == MouseButtons.Left) { pressed = false; Invalidate(); } };
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (Width <= 1 || Height <= 1) return;
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

            Color parentBg = Parent != null ? Parent.BackColor : Theme.Background;
            g.Clear(parentBg);

            Color fill, border, fg;
            if (!Enabled)
            {
                fill = Theme.Surface;
                border = Color.FromArgb(32, 36, 46);
                fg = Color.FromArgb(95, 102, 116);
            }
            else if (kind == PitButtonKind.Primary)
            {
                fill = pressed ? Color.FromArgb(214, 92, 8) : hovered ? Color.FromArgb(255, 140, 48) : Theme.Accent;
                border = fill;
                fg = Color.FromArgb(12, 13, 17);
            }
            else if (kind == PitButtonKind.Danger)
            {
                fill = pressed ? Color.FromArgb(140, 28, 40) : hovered ? Color.FromArgb(64, 22, 28) : Color.FromArgb(38, 18, 22);
                border = hovered ? Theme.Brake : Color.FromArgb(120, 42, 52);
                fg = hovered ? Color.White : Color.FromArgb(255, 130, 144);
            }
            else if (kind == PitButtonKind.Subtle)
            {
                fill = pressed ? Theme.SurfaceRaised : hovered ? Theme.SurfaceRaised : Theme.Surface;
                border = hovered ? Theme.Grid : Color.FromArgb(34, 39, 49);
                fg = hovered ? Theme.Text : Theme.Muted;
            }
            else
            {
                fill = pressed ? Theme.Background : hovered ? Color.FromArgb(35, 40, 52) : Theme.SurfaceRaised;
                border = hovered ? Theme.Accent : Theme.Grid;
                fg = Theme.Text;
            }

            var rect = new RectangleF(0.5f, 0.5f, Width - 1f, Height - 1f);
            using (var path = PitGeometry.Rounded(rect.X, rect.Y, rect.Width, rect.Height, 4f))
            using (var b = new SolidBrush(fill))
            using (var p = new Pen(border, 1f))
            {
                g.FillPath(b, path);
                g.DrawPath(p, path);
            }

            if (Focused && ShowFocusCues)
            {
                var fRect = Rectangle.Inflate(ClientRectangle, -3, -3);
                using (var pen = new Pen(kind == PitButtonKind.Primary ? Color.FromArgb(16, 18, 22) : Theme.Accent, 1f) { DashStyle = DashStyle.Dot })
                    g.DrawRectangle(pen, fRect);
            }

            using (var textBrush = new SolidBrush(fg))
            using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap })
                g.DrawString(Text, Font, textBrush, new RectangleF(6, 0, Width - 12, Height), sf);
        }
    }

    internal sealed class PitNavButton : Button
    {
        bool selected, hovered;
        string badge = "";

        public bool Selected
        {
            get { return selected; }
            set { selected = value; Invalidate(); }
        }

        public string Badge
        {
            get { return badge; }
            set { badge = value ?? ""; Invalidate(); }
        }

        public PitNavButton()
        {
            FlatStyle = FlatStyle.Flat;
            FlatAppearance.BorderSize = 0;
            Cursor = Cursors.Hand;
            UseMnemonic = false;
            Font = UiFonts.Body10Bold;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
            MouseEnter += delegate { hovered = true; Invalidate(); };
            MouseLeave += delegate { hovered = false; Invalidate(); };
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (Width <= 1 || Height <= 1) return;
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            g.Clear(Parent != null ? Parent.BackColor : Theme.Sidebar);

            Color fill = !Enabled ? Theme.Sidebar : selected ? Theme.AccentDim : hovered ? Theme.Surface : Theme.Sidebar;
            Color fg = !Enabled ? Color.FromArgb(95, 102, 116) : selected ? Theme.Text : hovered ? Theme.Text : Theme.Muted;
            Color numColor = !Enabled ? Color.FromArgb(72, 78, 92) : selected ? Theme.Accent : Color.FromArgb(92, 100, 115);

            var rect = new RectangleF(0.5f, 0.5f, Width - 1f, Height - 1f);
            using (var path = PitGeometry.Rounded(rect.X, rect.Y, rect.Width, rect.Height, 4f))
            using (var b = new SolidBrush(fill))
                g.FillPath(b, path);

            if (selected)
            {
                using (var bar = new SolidBrush(Theme.Accent))
                    g.FillRectangle(bar, 0, 5, 3.5f, Height - 10);
                using (var border = new Pen(Color.FromArgb(75, Theme.Accent), 1f))
                using (var path = PitGeometry.Rounded(rect.X, rect.Y, rect.Width, rect.Height, 4f))
                    g.DrawPath(border, path);
            }

            if (Focused && ShowFocusCues)
            {
                var fRect = Rectangle.Inflate(ClientRectangle, -3, -3);
                using (var pen = new Pen(Theme.Accent, 1f) { DashStyle = DashStyle.Dot })
                    g.DrawRectangle(pen, fRect);
            }

            float textLeft = 14f;
            if (badge.Length > 0)
            {
                using (var bb = new SolidBrush(numColor))
                using (var sf = new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center })
                    g.DrawString(badge, UiFonts.Data85Bold, bb, new RectangleF(13f, 0, 26f, Height), sf);
                textLeft = 38f;
            }

            using (var tb = new SolidBrush(fg))
            using (var sf = new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap })
                g.DrawString(Text, Font, tb, new RectangleF(textLeft, 0, Math.Max(1, Width - textLeft - 8), Height), sf);
        }
    }

    // Modern pill toggle switch extending native CheckBox for full accessibility and CheckedChanged compatibility.
    internal sealed class PitToggle : CheckBox
    {
        bool hovered;
        bool switchOnRight;

        public bool SwitchOnRight
        {
            get { return switchOnRight; }
            set { switchOnRight = value; Invalidate(); }
        }

        public PitToggle()
        {
            AutoSize = false;
            Height = 28;
            Cursor = Cursors.Hand;
            UseMnemonic = false;
            ForeColor = Theme.Text;
            Font = UiFonts.Body95;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
            MouseEnter += delegate { hovered = true; Invalidate(); };
            MouseLeave += delegate { hovered = false; Invalidate(); };
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (Width <= 1 || Height <= 1) return;
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            g.Clear(Parent != null ? Parent.BackColor : Theme.Surface);

            const float tw = 38f, th = 20f;
            float ty = (Height - th) / 2f;
            float tx = switchOnRight ? Math.Max(0, Width - tw - 2f) : 1f;

            Color trackFill = !Enabled
                ? Color.FromArgb(30, 34, 44)
                : Checked
                    ? (hovered ? Color.FromArgb(255, 140, 48) : Theme.Accent)
                    : (hovered ? Color.FromArgb(52, 58, 72) : Color.FromArgb(38, 43, 54));
            Color trackBorder = !Enabled ? Color.FromArgb(46, 52, 64) : Checked ? trackFill : Color.FromArgb(68, 76, 92);

            using (var track = PitGeometry.Rounded(tx, ty, tw, th, th / 2f))
            using (var b = new SolidBrush(trackFill))
            using (var p = new Pen(trackBorder, 1f))
            {
                g.FillPath(b, track);
                g.DrawPath(p, track);
            }

            float knobSize = 14f;
            float kx = Checked ? tx + tw - knobSize - 3f : tx + 3f;
            float ky = ty + (th - knobSize) / 2f;
            Color knobColor = !Enabled ? Color.FromArgb(98, 106, 120) : Checked ? Color.FromArgb(14, 15, 19) : Color.FromArgb(224, 230, 240);
            using (var kb = new SolidBrush(knobColor))
                g.FillEllipse(kb, kx, ky, knobSize, knobSize);

            if (Focused && ShowFocusCues)
            {
                using (var pen = new Pen(Theme.Accent, 1f) { DashStyle = DashStyle.Dot })
                    g.DrawRectangle(pen, 0, 1, Width - 1, Height - 3);
            }

            if (!string.IsNullOrEmpty(Text))
            {
                RectangleF textRect = switchOnRight
                    ? new RectangleF(0, 0, Math.Max(1, tx - 8f), Height)
                    : new RectangleF(tx + tw + 10f, 0, Math.Max(1, Width - (tx + tw + 12f)), Height);
                using (var tb = new SolidBrush(Enabled ? ForeColor : Color.FromArgb(95, 102, 116)))
                using (var sf = new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap })
                    g.DrawString(Text, Font, tb, textRect, sf);
            }
        }
    }

    // Owner-drawn dark ComboBox so no dropdown ever renders bright Windows gray/white chrome.
    internal sealed class PitComboBox : ComboBox
    {
        public PitComboBox()
        {
            DropDownStyle = ComboBoxStyle.DropDownList;
            DrawMode = DrawMode.OwnerDrawFixed;
            FlatStyle = FlatStyle.Flat;
            BackColor = Theme.SurfaceRaised;
            ForeColor = Theme.Text;
            ItemHeight = 24;
            IntegralHeight = false;
            DropDownHeight = 320;
            Font = UiFonts.Body95;
        }

        protected override void OnDrawItem(DrawItemEventArgs e)
        {
            if (e.Bounds.Width <= 0 || e.Bounds.Height <= 0) return;
            var g = e.Graphics;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            bool selected = (e.State & DrawItemState.Selected) != 0;
            bool editBox = (e.State & DrawItemState.ComboBoxEdit) != 0;
            bool disabled = !Enabled || (e.State & DrawItemState.Disabled) != 0;
            Color bg = disabled ? Theme.Surface : editBox ? Theme.SurfaceRaised : selected ? Theme.AccentDim : Theme.Surface;
            Color fg = disabled ? Color.FromArgb(95, 102, 116) : Theme.Text;

            using (var b = new SolidBrush(bg))
                g.FillRectangle(b, e.Bounds);

            if (!editBox && selected)
            {
                using (var bar = new SolidBrush(Theme.Accent))
                    g.FillRectangle(bar, e.Bounds.X, e.Bounds.Y + 2, 3, e.Bounds.Height - 4);
            }

            if (e.Index >= 0 && e.Index < Items.Count)
            {
                string text = GetItemText(Items[e.Index]);
                var textBounds = new Rectangle(e.Bounds.X + (editBox ? 6 : 10), e.Bounds.Y, Math.Max(1, e.Bounds.Width - 14), e.Bounds.Height);
                using (var tb = new SolidBrush(fg))
                using (var sf = new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap })
                    g.DrawString(text, Font, tb, textBounds, sf);
            }
        }
    }

    // Live telemetry status pill displayed in the top header bar.
    internal sealed class PitStatusPill : Control
    {
        string text = "AGUARDANDO LMU";
        Color dotColor = Theme.Muted;

        public PitStatusPill()
        {
            Height = 28;
            Width = 220;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
            TabStop = false;
        }

        public void SetState(string label, Color color)
        {
            string next = (label ?? "").Trim().ToUpper(Format.Br);
            if (text == next && dotColor == color) return;
            text = next;
            dotColor = color;
            AccessibleName = next;
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (Width <= 1 || Height <= 1) return;
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            g.Clear(Parent != null ? Parent.BackColor : Theme.Background);

            var rect = new RectangleF(0.5f, 0.5f, Width - 1f, Height - 1f);
            using (var path = PitGeometry.Rounded(rect.X, rect.Y, rect.Width, rect.Height, 4f))
            using (var bg = new SolidBrush(Theme.Surface))
            using (var border = new Pen(Color.FromArgb(90, dotColor), 1f))
            {
                g.FillPath(bg, path);
                g.DrawPath(border, path);
            }

            using (var dot = new SolidBrush(dotColor))
                g.FillEllipse(dot, 10f, (Height - 7f) / 2f, 7f, 7f);

            using (var tb = new SolidBrush(Theme.Text))
            using (var sf = new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap })
                g.DrawString(text, UiFonts.Data85Bold, tb, new RectangleF(24f, 0, Math.Max(1, Width - 30f), Height), sf);
        }
    }

    // Crisp vector 8-tooth gear icon button for per-panel Opacity & Font Size quick settings.
    internal sealed class PitGearButton : Button
    {
        bool hovered, pressed;

        public PitGearButton()
        {
            FlatStyle = FlatStyle.Flat;
            FlatAppearance.BorderSize = 0;
            Cursor = Cursors.Hand;
            UseMnemonic = false;
            AutoSize = false;
            Size = new Size(28, 28);
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
            MouseEnter += delegate { hovered = true; Invalidate(); };
            MouseLeave += delegate { hovered = false; pressed = false; Invalidate(); };
            MouseDown += delegate(object s, MouseEventArgs me) { if (me.Button == MouseButtons.Left) { pressed = true; Invalidate(); } };
            MouseUp += delegate(object s, MouseEventArgs me) { if (me.Button == MouseButtons.Left) { pressed = false; Invalidate(); } };
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (Width <= 1 || Height <= 1) return;
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Parent != null ? Parent.BackColor : Theme.Surface);

            Color fill = !Enabled ? Theme.Surface : pressed ? Theme.Background : hovered ? Color.FromArgb(40, 46, 58) : Theme.SurfaceRaised;
            Color border = !Enabled ? Color.FromArgb(34, 39, 49) : hovered ? Theme.Accent : Theme.Grid;
            Color fg = !Enabled ? Color.FromArgb(85, 92, 106) : hovered ? Theme.Accent : Theme.Muted;

            using (var path = PitGeometry.Rounded(0.5f, 0.5f, Width - 1f, Height - 1f, 4f))
            using (var b = new SolidBrush(fill))
            using (var p = new Pen(border, 1f))
            {
                g.FillPath(b, path);
                g.DrawPath(p, path);
            }

            float cx = Width * 0.5f, cy = Height * 0.5f;
            float rOuter = Math.Min(Width, Height) * 0.30f;
            float rRing = rOuter * 0.72f;
            float rHole = rOuter * 0.36f;

            using (var toothPen = new Pen(fg, 2.2f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            {
                for (int i = 0; i < 8; i++)
                {
                    double ang = i * Math.PI * 0.25;
                    float cos = (float)Math.Cos(ang), sin = (float)Math.Sin(ang);
                    g.DrawLine(toothPen, cx + cos * (rRing * 0.78f), cy + sin * (rRing * 0.78f), cx + cos * rOuter, cy + sin * rOuter);
                }
            }
            using (var ringPen = new Pen(fg, 1.9f))
                g.DrawEllipse(ringPen, cx - rRing, cy - rRing, rRing * 2f, rRing * 2f);
            using (var holeBrush = new SolidBrush(fill))
                g.FillEllipse(holeBrush, cx - rHole, cy - rHole, rHole * 2f, rHole * 2f);

            if (Focused && ShowFocusCues)
            {
                using (var pen = new Pen(Theme.Accent, 1f) { DashStyle = DashStyle.Dot })
                    g.DrawRectangle(pen, 2, 2, Width - 5, Height - 5);
            }
        }
    }

    internal static class PitGeometry
    {
        public static GraphicsPath Rounded(float x, float y, float w, float h, float r)
        {
            var p = new GraphicsPath();
            if (!Format.Finite(x) || !Format.Finite(y) || !Format.Finite(w) || !Format.Finite(h) || w <= 0f || h <= 0f)
                return p;
            float rad = Math.Min(Format.Finite(r) ? r : 0f, Math.Min(w, h) / 2f);
            if (rad <= 0.2f) { p.AddRectangle(new RectangleF(x, y, w, h)); return p; }
            float d = rad * 2f;
            p.AddArc(x, y, d, d, 180, 90);
            p.AddArc(x + w - d, y, d, d, 270, 90);
            p.AddArc(x + w - d, y + h - d, d, d, 0, 90);
            p.AddArc(x, y + h - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        // Signature WEC Broadcast chamfered panel (subtle 4px technical corners + hero 45-degree top-right cut).
        public static GraphicsPath Chamfer(float x, float y, float w, float h, float cutTopRight, float cutBottomLeft = 4f)
        {
            var p = new GraphicsPath();
            if (!Format.Finite(x) || !Format.Finite(y) || !Format.Finite(w) || !Format.Finite(h) || w <= 0f || h <= 0f)
                return p;
            float maxCut = Math.Min(w, h) * 0.4f;
            float ctl = Math.Min(4f, maxCut);
            float ctr = Math.Max(ctl, Math.Min(cutTopRight, maxCut));
            float cbr = Math.Min(4f, maxCut);
            float cbl = Math.Max(ctl, Math.Min(cutBottomLeft, maxCut));
            p.AddPolygon(new[]
            {
                new PointF(x + ctl, y),
                new PointF(x + w - ctr, y),
                new PointF(x + w, y + ctr),
                new PointF(x + w, y + h - cbr),
                new PointF(x + w - cbr, y + h),
                new PointF(x + cbl, y + h),
                new PointF(x, y + h - cbl),
                new PointF(x, y + ctl)
            });
            return p;
        }
    }
}
