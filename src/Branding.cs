using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Reflection;

namespace Arthur.LmuOverlay
{
    public static class AppInfo
    {
        public const string Name = "Arts LMU OVERLAY", Version = "0.14.0", AssemblyVersion = "0.14.0.0";
    }

    public static class BrandArtwork
    {
        public static readonly Rectangle LogoBounds = new Rectangle(0, 0, 512, 512);
        public static readonly Rectangle IconBounds = new Rectangle(0, 0, 512, 512);

        public static Bitmap LoadLogo()
        {
            using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("BrandLogo.png"))
            {
                if (stream == null) throw new InvalidOperationException("A logo do Arts não está no executável.");
                using (var original = Image.FromStream(stream)) return new Bitmap(original);
            }
        }

        public static void Header(Graphics g, Image logo, float width = 684, float height = 84)
        {
            if (width <= 1f || height <= 1f) return;
            g.SmoothingMode = SmoothingMode.HighQuality;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;

            // Subtle top endurance amber bar across header
            using (var topBar = new SolidBrush(Theme.Accent))
                g.FillRectangle(topBar, 0, 0, width, 2.5f);

            // Emblem (sharp chamfered motorsport shield, no circle crop)
            float iconSize = Math.Min(48f, height - 24f);
            float iconY = (height - iconSize) / 2f + 1f;
            if (logo != null && iconSize >= 1f)
                g.DrawImage(logo, new RectangleF(4, iconY, iconSize, iconSize), IconBounds, GraphicsUnit.Pixel);

            float tx = iconSize + 18f;
            using (var primary = new SolidBrush(Theme.Text))
            using (var muted = new SolidBrush(Theme.Muted))
            using (var accent = new SolidBrush(Theme.Accent))
            using (var pillBg = new SolidBrush(Theme.SurfaceRaised))
            using (var pillBorder = new Pen(Theme.Grid, 1f))
            using (var artsFont = new Font(Theme.DisplayFont, 27f, FontStyle.Bold, GraphicsUnit.Pixel))
            using (var subBrandFont = new Font(Theme.DisplayFont, 15f, FontStyle.Bold, GraphicsUnit.Pixel))
            using (var detailFont = new Font(Theme.BodyFont, 11f, FontStyle.Regular, GraphicsUnit.Pixel))
            using (var verFont = new Font(Theme.DataFont, 11f, FontStyle.Bold, GraphicsUnit.Pixel))
            using (var line = new Pen(Theme.Grid, 1f))
            {
                float topTextY = iconY - 1f;
                g.DrawString("ARTS", artsFont, primary, tx, topTextY);
                float artsW = g.MeasureString("ARTS", artsFont, int.MaxValue, StringFormat.GenericTypographic).Width;

                // Slanted Endurance Amber racing slash divider
                float slashX = tx + artsW + 10f;
                PointF[] slash =
                {
                    new PointF(slashX + 6f, topTextY + 6f),
                    new PointF(slashX + 10.5f, topTextY + 6f),
                    new PointF(slashX + 4.5f, topTextY + 25f),
                    new PointF(slashX, topTextY + 25f)
                };
                g.FillPolygon(accent, slash);

                float subX = slashX + 18f;
                g.DrawString("LMU TELEMETRY", subBrandFont, accent, subX, topTextY + 7f);
                float subW = g.MeasureString("LMU TELEMETRY", subBrandFont, int.MaxValue, StringFormat.GenericTypographic).Width;

                // Crisp technical version pill
                string verText = "v" + AppInfo.Version;
                float vx = subX + subW + 14f;
                float vw = g.MeasureString(verText, verFont, int.MaxValue, StringFormat.GenericTypographic).Width + 14f;
                var pill = new RectangleF(vx, topTextY + 6f, vw, 20f);
                g.FillRectangle(pillBg, pill);
                g.DrawRectangle(pillBorder, pill.X, pill.Y, pill.Width, pill.Height);
                using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                    g.DrawString(verText, verFont, muted, pill, sf);

                g.DrawString("WEC Pitwall  •  Telemetria, delta e análise de voltas", detailFont, muted, tx + 1f, topTextY + 30f);
                g.DrawLine(line, 0, height - 1, width, height - 1);
            }
        }
    }

    // This guard belongs to the UI thread. Pause window work through the whole popup lifecycle.
    public sealed class PopupInteraction
    {
        bool open;
        double resumeAt;
        public void Open() { open = true; }
        public void Close(double now) { open = false; resumeAt = now + .4; }
        public bool Blocks(double now) { return open || now < resumeAt; }
    }
}
