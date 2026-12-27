using System;
using System.Drawing;
using System.Drawing.Drawing2D;

namespace Arthur.LmuOverlay
{
    public sealed partial class Painter
    {
        static readonly Color TyreCold = ColorTranslator.FromHtml("#2B8CFF");
        static readonly Color TyreCool = ColorTranslator.FromHtml("#1FD8C8");
        static readonly Color TyreIdeal = ColorTranslator.FromHtml("#1EE37A");
        static readonly Color TyreWarm = ColorTranslator.FromHtml("#FF9B1A");
        static readonly Color TyreHot = ColorTranslator.FromHtml("#FF3B4E");

        static Color LerpColor(Color a, Color b, double t)
        {
            double k = Format.Clamp(t, 0, 1);
            return Color.FromArgb(
                (int)Math.Round(a.R + (b.R - a.R) * k),
                (int)Math.Round(a.G + (b.G - a.G) * k),
                (int)Math.Round(a.B + (b.B - a.B) * k));
        }

        static Color TyreThermalColor(TyreReading t)
        {
            if (t == null) return Theme.Muted;
            if (t.Detached || t.Flat) return TyreHot;
            if (!Format.Finite(t.Temperature)) return Theme.Muted;
            double opt = Format.Finite(t.Optimal) && t.Optimal > 20 ? t.Optimal : 82.0;
            double diff = t.Temperature - opt;
            if (diff <= -18) return TyreCold;
            if (diff < -8) return LerpColor(TyreCold, TyreCool, (diff + 18) / 10.0);
            if (diff <= 8) return TyreIdeal;
            if (diff < 16) return LerpColor(TyreIdeal, TyreWarm, (diff - 8) / 8.0);
            if (diff < 24) return LerpColor(TyreWarm, TyreHot, (diff - 16) / 8.0);
            return TyreHot;
        }

        static Color DamageColor(double damage)
        { return !Format.Finite(damage) ? Theme.Muted : damage < .02 ? Theme.Throttle : damage < .15 ? Theme.Fuel : Theme.Brake; }

        static string DamagePercent(double damage)
        { return Format.Finite(damage) ? (damage * 100).ToString("0.0", Format.Br) + "%" : "—"; }

        void DrawCarDiagram(Graphics g, Color aeroColor, double aeroDamage)
        {
            // Rear wing & endplates (top-down GT3 / Prototype endurance silhouette centered at x=210)
            Box(g, Alpha(Theme.SurfaceRaised, 235), 174, 315, 72, 9, 2);
            using (var pen = new Pen(Alpha(aeroColor, 200), 1.6f)) g.DrawRectangle(pen, 174, 315, 72, 9);
            Box(g, Alpha(aeroColor, 220), 172, 312, 4, 15, 1);
            Box(g, Alpha(aeroColor, 220), 244, 312, 4, 15, 1);

            // Front splitter
            using (var splitter = new GraphicsPath())
            {
                splitter.AddPolygon(new[]
                {
                    new PointF(182, 84), new PointF(238, 84),
                    new PointF(243, 93), new PointF(177, 93)
                });
                g.FillPath(Brush(Alpha(Theme.SurfaceRaised, 220)), splitter);
                using (var pen = new Pen(Alpha(aeroColor, 195), 1.5f)) g.DrawPath(pen, splitter);
            }

            // Sculpted closed-cockpit car chassis
            using (var body = new GraphicsPath())
            {
                body.AddBezier(184, 92, 198, 82, 222, 82, 236, 92);
                body.AddLine(236, 92, 245, 128);
                body.AddLine(245, 128, 242, 156);
                body.AddLine(242, 156, 246, 204);
                body.AddLine(246, 204, 243, 248);
                body.AddLine(243, 248, 246, 294);
                body.AddLine(246, 294, 237, 312);
                body.AddLine(237, 312, 183, 312);
                body.AddLine(183, 312, 174, 294);
                body.AddLine(174, 294, 177, 248);
                body.AddLine(177, 248, 174, 204);
                body.AddLine(174, 204, 178, 156);
                body.AddLine(178, 156, 175, 128);
                body.CloseFigure();

                using (var bodyFill = new LinearGradientBrush(new PointF(174, 84), new PointF(246, 312), Color.FromArgb(230, 28, 33, 44), Color.FromArgb(230, 16, 19, 26)))
                    g.FillPath(bodyFill, body);
                using (var bodyPen = new Pen(Alpha(aeroColor, 205), 2f))
                    g.DrawPath(bodyPen, body);
            }

            // Front headlight accents
            Line(g, Alpha(Theme.Text, 175), 183, 99, 191, 93, 2f);
            Line(g, Alpha(Theme.Text, 175), 237, 99, 229, 93, 2f);

            // Windshield & cockpit canopy glass
            using (var canopy = new GraphicsPath())
            {
                canopy.AddBezier(190, 148, 202, 134, 218, 134, 230, 148);
                canopy.AddLine(230, 148, 226, 244);
                canopy.AddBezier(226, 244, 218, 255, 202, 255, 194, 244);
                canopy.CloseFigure();
                g.FillPath(Brush(Color.FromArgb(220, 10, 12, 17)), canopy);
                using (var canopyPen = new Pen(Alpha(Theme.Grid, 220), 1.2f)) g.DrawPath(canopyPen, canopy);
            }

            // Centerline aero badge inside cockpit
            Text(g, "AERO", 174, 166, 72, 18, 10f, Theme.Muted, true, false, StringAlignment.Center, .09f);
            Text(g, DamagePercent(aeroDamage), 172, 185, 76, 26, 17.5f, aeroColor, true, true, StringAlignment.Center);
            Text(g, "GERAL", 174, 212, 72, 16, 8.5f, Theme.Muted, true, false, StringAlignment.Center, .07f);

            // Engine deck louvers
            for (int row = 0; row < 3; row++)
                Line(g, Alpha(Theme.Grid, 185), 196, 272 + row * 9, 224, 272 + row * 9, 1.5f);
        }

        void DrawVisualTyre(Graphics g, TyreReading t, float x, float y, float w, float h, Color thermal)
        {
            // Dark tyre rubber housing
            using (var outer = Rounded(x, y, w, h, 6f))
            {
                g.FillPath(Brush(Color.FromArgb(235, 12, 14, 19)), outer);
                var st = g.Save();
                g.SetClip(outer, CombineMode.Intersect);

                if (t != null && (t.Detached || t.Flat))
                {
                    g.FillRectangle(Brush(Alpha(TyreHot, 85)), x, y, w, h);
                    Line(g, TyreHot, x + 5, y + 6, x + w - 5, y + h - 6, 2.4f);
                    Line(g, TyreHot, x + w - 5, y + 6, x + 5, y + h - 6, 2.4f);
                }
                else
                {
                    double wear = t != null && Format.Finite(t.Remaining) ? Format.Clamp(t.Remaining, 0, 1) : 1.0;
                    float fillH = (float)(wear * (h - 4f));
                    if (fillH > 1f)
                    {
                        float fy = y + h - 2f - fillH;
                        if (w >= 2f)
                        {
                            using (var grad = new LinearGradientBrush(new PointF(x, fy), new PointF(x + w, fy), Alpha(thermal, 175), Alpha(thermal, 240)))
                                g.FillRectangle(grad, x + 2, fy, w - 4, fillH);
                        }
                        else
                        {
                            g.FillRectangle(Brush(Alpha(thermal, 210)), x + 2, fy, Math.Max(1f, w - 4), fillH);
                        }
                        // Crisp wear horizon line
                        Line(g, Alpha(Color.White, 160), x + 2, fy, x + w - 2, fy, 1.2f);
                    }
                    // Subtle vertical rubber shoulder sheen
                    g.FillRectangle(Brush(Alpha(Color.White, 22)), x + 3, y + 3, 5, h - 6);
                }
                g.Restore(st);

                using (var border = new Pen(thermal, 2.2f))
                    g.DrawPath(border, outer);
            }

            // Wear percentage badge centered on the tyre block
            string badge = t != null && t.Detached ? "OFF" : t != null && t.Flat ? "FUR" : t == null || !Format.Finite(t.Remaining) ? "—" : (t.Remaining * 100).ToString("0", Format.Br) + "%";
            Box(g, Alpha(Theme.Background, 205), x + 2.5f, y + h / 2 - 10, w - 5, 20, 3);
            Text(g, badge, x + 1, y + h / 2 - 10, w - 2, 20, 11.5f, t != null && (t.Detached || t.Flat) ? TyreHot : Theme.Text, true, true, StringAlignment.Center);
        }

        static Color CompoundPillColor(string code)
        {
            if (code == "S") return Theme.TyreSoft;
            if (code == "M") return Theme.TyreMedium;
            if (code == "H") return Theme.TyreHard;
            if (code == "W") return Theme.TyreWet;
            return Theme.Muted;
        }

        void TyresAndDamage(Graphics g, Frame f, bool live, string state)
        {
            WidgetHeader(g, "PNEUS · DANOS", 420, state.Length > 0 ? state : "Temperatura LMU • desgaste • estratégia");
            var damage = live ? f.Damage : new VehicleDamage();
            var w = f.Widgets ?? new RaceWidgetState();
            Color aero = DamageColor(damage.Aero);

            // Top-right compound badge (S / M / H / W, supports split front/rear compounds)
            var player = f.Drivers != null ? System.Linq.Enumerable.FirstOrDefault(f.Drivers, d => d != null && d.IsPlayer) : null;
            if (live && player != null)
            {
                string cf = TyreCompound.Code(player.TyreFront);
                string cr = TyreCompound.Code(player.TyreRear);
                if (cf != "?" || cr != "?")
                {
                    string tag = cf == cr ? cf : (cf + "/" + cr);
                    Color cc = CompoundPillColor(cf != "?" ? cf : cr);
                    Box(g, Alpha(cc, 34), 352, 11, 54, 21, 3);
                    using (var pen = new Pen(Alpha(cc, 200), 1f)) g.DrawRectangle(pen, 352, 11, 54, 21);
                    Text(g, tag, 352, 11, 54, 21, 10.5f, cc, true, true, StringAlignment.Center);
                }
            }

            // 1. Suspension wishbone arms connecting chassis to each wheel (color-coded by corner damage)
            float[] wheelX = { 122, 264, 122, 264 };
            float[] wheelY = { 102, 102, 232, 232 };
            float wheelW = 34, wheelH = 68;
            for (int i = 0; i < 4; i++)
            {
                bool left = i % 2 == 0;
                Color suspColor = DamageColor(damage.Suspension[i]);
                float wy = wheelY[i] + wheelH / 2f;
                float wxOuter = left ? wheelX[i] + wheelW : wheelX[i];
                float wxInner = left ? 178 : 242;
                Line(g, suspColor, wxOuter, wy - 10, wxInner, wy - 5, 2.4f);
                Line(g, suspColor, wxOuter, wy + 10, wxInner, wy + 5, 2.4f);
                Line(g, Alpha(suspColor, 150), wxOuter, wy, wxInner, wy, 1.4f);
            }

            // 2. Top-down Endurance Car Chassis Diagram in center
            DrawCarDiagram(g, aero, damage.Aero);

            // 3. Four LMU-colored Tyre Blocks + Symmetrical Corner Telemetry Readouts
            string[] names = { "DIANT. ESQ.", "DIANT. DIR.", "TRAS. ESQ.", "TRAS. DIR." };
            string[] shortNames = { "DE", "DD", "TE", "TD" };
            for (int i = 0; i < 4; i++)
            {
                bool left = i % 2 == 0;
                var t = live && f.Tyres.Length > i ? f.Tyres[i] : null;
                Color thermal = TyreThermalColor(t);
                double suspension = damage.Suspension[i];
                Color suspColor = DamageColor(suspension);
                double wearRate = live && w.TyreWearPerLap != null && w.TyreWearPerLap.Length > i ? w.TyreWearPerLap[i] : double.NaN;

                DrawVisualTyre(g, t, wheelX[i], wheelY[i], wheelW, wheelH, thermal);

                // Clean aligned telemetry readout right beside each wheel
                float rx = left ? 10 : 308;
                float ry = wheelY[i] - 12;
                float rw = 102;
                var align = left ? StringAlignment.Far : StringAlignment.Near;

                // Subtle thermal pointer tick linking readout to wheel
                float tickY = wheelY[i] + wheelH / 2f;
                if (left) Line(g, Alpha(thermal, 165), 114, tickY, 120, tickY, 2f);
                else Line(g, Alpha(thermal, 165), 300, tickY, 306, tickY, 2f);

                string titleText = Format.Finite(wearRate) && wearRate > 0.05
                    ? shortNames[i] + " · -" + wearRate.ToString("0.0", Format.Br) + "%/v"
                    : names[i];
                Color titleCol = w.WorstTyreIndex == i && Format.Finite(wearRate) ? Theme.Fuel : Theme.Muted;
                Text(g, titleText, rx, ry, rw, 17, 9.8f, titleCol, true, false, align, .04f);
                string tempText = t == null || !Format.Finite(t.Temperature) ? "—" : t.Temperature.ToString("0") + "°C";
                Text(g, tempText, rx, ry + 16, rw, 29, 24.5f, thermal, true, true, align);

                string pressure = t != null && t.Detached ? "SEM RODA" : t != null && t.Flat ? "FURADO" : t == null || !Format.Finite(t.Pressure) ? "— bar" : t.Pressure.ToString("0.00", Format.Br) + " bar";
                Text(g, pressure, rx, ry + 45, rw, 20, 13.5f, t != null && (t.Flat || t.Detached) ? TyreHot : Theme.Text, true, true, align);

                string suspText = "SUSP " + DamagePercent(suspension);
                Text(g, suspText, rx, ry + 66, rw, 19, 12f, suspColor, true, true, align);
            }

            // 4. LMU Thermal Scale Legend
            Line(g, Alpha(Theme.Grid, 155), 14, 336, 406, 336, 1f);
            string[] legNames = { "FRIO", "IDEAL", "QUENTE", "CRÍTICO" };
            Color[] legColors = { TyreCold, TyreIdeal, TyreWarm, TyreHot };
            float legW = 94;
            float legStart = 210 - (legW * 4) / 2f;
            for (int i = 0; i < 4; i++)
            {
                float lx = legStart + i * legW;
                Box(g, legColors[i], lx + 8, 346, 10, 10, 2);
                Text(g, legNames[i], lx + 22, 342, legW - 24, 18, 10f, Theme.Muted, true, false, StringAlignment.Near, .06f);
            }

            // 5. Tyre Wear & Pit Strategy Strip
            using (var stratBox = PitGeometry.Chamfer(12, 366, 396, 38, 6f, 0f))
            {
                g.FillPath(Brush(Alpha(Theme.Surface, 205)), stratBox);
                using (var sp = new Pen(Alpha(Theme.Grid, 175), 1f)) g.DrawPath(sp, stratBox);
            }
            if (live && w.TyreSamples > 0 && w.WorstTyreIndex >= 0 && w.WorstTyreIndex < 4)
            {
                Color accentStrat = w.TyreChangeRecommended || (Format.Finite(w.TyreLapsToSafeLimit) && w.TyreLapsToSafeLimit < 3.0)
                    ? Theme.Brake
                    : (Format.Finite(w.TyreLapsToSafeLimit) && w.TyreLapsToSafeLimit < 6.5 ? Theme.Fuel : Theme.Throttle);
                Box(g, accentStrat, 12, 366, 3.5f, 38, 0);

                string worstText = "PIOR: " + shortNames[w.WorstTyreIndex] + " (-" + w.WorstTyreWearPerLap.ToString("0.0", Format.Br) + "%/v)";
                Text(g, worstText, 22, 368, 134, 34, 11.5f, Theme.Text, true, true, StringAlignment.Near);

                string lifeText = Format.Finite(w.TyreLapsToSafeLimit)
                    ? "VIDA ~" + w.TyreLapsToSafeLimit.ToString("0.0", Format.Br) + " v"
                    : "VIDA —";
                Text(g, lifeText, 156, 368, 108, 34, 12.5f, accentStrat, true, true, StringAlignment.Center);

                string pitVerdict;
                Color pitCol;
                if (Format.Finite(w.WorstTyreAtFinish))
                {
                    pitVerdict = w.TyreChangeRecommended
                        ? "FIM " + w.WorstTyreAtFinish.ToString("0", Format.Br) + "% · TROCAR"
                        : "FIM " + w.WorstTyreAtFinish.ToString("0", Format.Br) + "% · OK";
                    pitCol = w.TyreChangeRecommended ? Theme.Brake : Theme.Throttle;
                }
                else
                {
                    pitVerdict = "LIMITE 25% (" + w.TyreSamples + "v)";
                    pitCol = Theme.Muted;
                }
                Text(g, pitVerdict, 266, 368, 134, 34, 11.5f, pitCol, true, true, StringAlignment.Far);
            }
            else
            {
                Box(g, Alpha(Theme.Muted, 140), 12, 366, 3.5f, 38, 0);
                Text(g, "ESTRATÉGIA DE PNEUS • aguardando 1 volta limpa para calcular desgaste/volta", 22, 368, 378, 34, 10.5f, Theme.Muted, true, false, StringAlignment.Near);
            }

            // 6. Honest Damage Footer
            string footer = live && f.DetachedParts ? "PEÇA SOLTA • posição não informada" : !live || !damage.Any ? "Suspensão / aero: aguardando leitura" : "Danos do jogo • 0% = íntegro • aero geral";
            Text(g, footer, 14, 408, 392, 22, 11f, live && f.DetachedParts ? Theme.Brake : Theme.Muted, true, false, StringAlignment.Center);
        }
    }
}
