using System;
using System.Drawing;
using System.Drawing.Drawing2D;

namespace Arthur.LmuOverlay
{
    public static class PedalDesign
    {
        public const int HistorySeconds = 10;
        public const float WheelX = 550, WheelY = 108, ArcRadius = 88;
        public const int Segments = 28;
        public static double RpmRatio(Frame f)
        { return RpmRatio(f, 0); }
        public static double RpmRatio(Frame f, double shiftRpmOverride)
        {
            if (f == null || !f.HasTelemetry || f.Stale) return 0;
            double target = Instruments.ShiftPoint(f, shiftRpmOverride);
            if (target <= 0) target = f.MaxRpm;
            return target > 0 && Format.Finite(f.Rpm) ? Format.Clamp(f.Rpm / target, 0, 1) : 0;
        }
    }

    public sealed partial class Painter
    {
        public static Size PedalsDesignSize(ViewOptions o)
        {
            bool showTel = o == null || o.PedalsShowTelemetry;
            bool showBars = o == null || o.PedalsShowBars;
            bool showWheel = o == null || o.PedalsShowWheel;
            bool showGear = o == null || o.PedalsShowGear;
            if (!showTel && !showWheel && !showGear) { showTel = showBars = showWheel = showGear = true; }

            int width = 12;
            bool any = false;
            if (showTel)
            {
                width += showBars ? 442 : 356;
                any = true;
            }
            if (showWheel)
            {
                if (any) width += 8;
                width += 176;
                any = true;
            }
            if (showGear)
            {
                if (any) width += showWheel ? 8 : 10;
                width += 102;
            }
            width += 12;
            return new Size(width, PedalsHeight);
        }

        public static Size PedalModuleSize(PanelKind kind, ViewOptions o)
        {
            if (kind == PanelKind.PedalTelemetry)
                return new Size((o == null || o.PedalsShowBars) ? 466 : 380, PedalsHeight);
            if (kind == PanelKind.PedalWheel)
                return new Size(200, PedalsHeight);
            if (kind == PanelKind.PedalGear)
                return new Size(126, PedalsHeight);
            return PedalsDesignSize(o);
        }

        void RpmArc(Graphics g, Frame frame, bool flash, float cx, float cy, float radius, double shiftRpmOverride)
        {
            // Uniform scale so free resizing keeps the RPM ring circular around the wheel.
            var state = g.Save();
            float sx, sy;
            using (var matrix = g.Transform) { var m = matrix.Elements; sx = Math.Abs(m[0]); sy = Math.Abs(m[3]); }
            g.TranslateTransform(cx, cy);
            float uniform = Math.Min(sx, sy);
            if (sx > 0 && sy > 0) g.ScaleTransform(uniform / sx, uniform / sy);
            double ratio = PedalDesign.RpmRatio(frame, shiftRpmOverride);
            var circle = new RectangleF(-radius, -radius, radius * 2, radius * 2);
            float inner = radius - 11f;
            using (var guide = new Pen(Alpha(Theme.Grid, 155), 1.2f))
                g.DrawArc(guide, -inner, -inner, inner * 2, inner * 2, 140, 260);
            for (int i = 0; i < PedalDesign.Segments; i++)
            {
                float start = 140 + i * 260f / PedalDesign.Segments;
                Color color = i < 17 ? Theme.Throttle : i < 23 ? Theme.Accent : Theme.Brake;
                bool lit = ratio >= (i + 1) / (double)PedalDesign.Segments;
                using (var pen = new Pen(flash ? Theme.Brake : lit ? color : Alpha(Theme.Grid, 185), 6.5f))
                {
                    pen.StartCap = pen.EndCap = LineCap.Flat;
                    g.DrawArc(pen, circle, start, 260f / PedalDesign.Segments - 2.1f);
                }
            }
            g.Restore(state);
        }

        void InputColumn(Graphics g, float x, float y, float width, float height, double input, Color color, string tag, bool live, bool showLabel)
        {
            Box(g, Alpha(Theme.SurfaceRaised, 210), x, y, width, height, 2);
            using (var pen = new Pen(Alpha(Theme.Grid, 220), 1f))
                g.DrawRectangle(pen, x, y, width, height);
            if (live && Format.Finite(input) && input > 0)
            {
                float fill = height * (float)Format.Clamp(input, 0, 1);
                if (fill >= 0.5f)
                {
                    float topY = y + height - fill;
                    float botY = y + height;
                    var state = g.Save();
                    g.SetClip(new RectangleF(x + 1, y + 1, width - 2, height - 2), CombineMode.Intersect);
                    // GDI+ throws OutOfMemoryException if LinearGradientBrush receives identical endpoints (fill < ~1px).
                    if (botY - topY >= 2f)
                    {
                        using (var grad = new LinearGradientBrush(new PointF(x, topY), new PointF(x, botY), color, Alpha(color, 185)))
                            g.FillRectangle(grad, x, topY, width, fill);
                    }
                    else
                    {
                        g.FillRectangle(Brush(color), x, topY, width, fill);
                    }
                    Line(g, Alpha(Theme.Text, 210), x + 1, topY + 1, x + width - 1, topY + 1, 1.5f);
                    g.Restore(state);
                }
            }
            if (showLabel && !string.IsNullOrEmpty(tag))
                Text(g, tag, x - 6, y - 22, width + 12, 19, 9.5f, Alpha(color, 215), true, false, StringAlignment.Center, .09f);
            float pctY = y + height + 5;
            Text(g, live && Format.Finite(input) ? (Format.Clamp(input, 0, 1) * 100).ToString("0") + "%" : "—", x - 13, pctY, width + 26, 32, 18f, Theme.Text, true, true, StringAlignment.Center);
        }

        void DrawTelemetrySection(Graphics g, Frame f, InputHistory history, double now, ViewOptions o, bool live, bool unlocked, float x, bool showBars, bool clean)
        {
            float gx = x;
            float gw = showBars ? 328f : 356f;
            float gy = clean ? 11f : 58f;
            float gh = clean ? 258f : 169f;

            if (!clean)
            {
                Box(g, Theme.Accent, gx, 18, 3, 15, 0);
                Text(g, "TELEMETRIA · 10 s", gx + 9, 12, 205, 27, 11.5f, Theme.Text, true, false, StringAlignment.Near, .07f);
                if (unlocked)
                {
                    Box(g, Alpha(Theme.Accent, 28), gx + gw - 100, 16, 100, 19, 2);
                    Text(g, "POSICIONAR", gx + gw - 98, 16, 96, 19, 9.5f, Theme.Accent, true, false, StringAlignment.Center, .06f);
                }
                else if (live)
                {
                    Box(g, Alpha(Theme.Throttle, 24), gx + gw - 76, 16, 76, 19, 2);
                    g.FillEllipse(Brush(Theme.Throttle), gx + gw - 69, 22.5f, 5.5f, 5.5f);
                    Text(g, "AO VIVO", gx + gw - 62, 16, 60, 19, 9.5f, Theme.Throttle, true, false, StringAlignment.Center, .05f);
                }
            }

            // 10s input trace chart
            Box(g, Alpha(Theme.Surface, 185), gx, gy, gw, gh, 2);
            using (var border = new Pen(Alpha(Theme.Grid, 190), 1f))
                g.DrawRectangle(border, gx, gy, gw, gh);
            for (int i = 1; i < 4; i++) Line(g, Alpha(Theme.Grid, 95), gx + 1, gy + i * gh / 4, gx + gw - 1, gy + i * gh / 4);
            for (int i = 1; i < 5; i++) Line(g, Alpha(Theme.Grid, 65), gx + i * gw / 5, gy + 1, gx + i * gw / 5, gy + gh - 1);

            var plot = history != null ? history.Plot(now, PedalDesign.HistorySeconds) : new PlotWindow { Start = now, Seconds = PedalDesign.HistorySeconds, Filling = true, Samples = new System.Collections.Generic.List<InputSample>() };
            if (live)
            {
                var state = g.Save();
                g.SetClip(new RectangleF(gx + 1, gy + 1, gw - 2, gh - 2));
                // ABS / lockup yellow trace is always enabled and drawn behind Throttle & Brake
                // so the green/red pedal lines cleanly sit slightly on top of it.
                TraceAbs(g, plot, gx, gy, gw, gh, true);
                TraceAbs(g, plot, gx, gy, gw, gh, false);
                Trace(g, plot, false, gx, gy, gw, gh);
                Trace(g, plot, true, gx, gy, gw, gh);
                g.Restore(state);
            }
            else
            {
                float midY = gy + gh * 0.34f;
                Text(g, f.Stale ? "Leitura pausada" : "Aguardando seu carro", gx + 10, midY, gw - 20, 36, 17, Theme.Text, true, false, StringAlignment.Center);
                Text(g, "Entre na pista para acompanhar.", gx + 10, midY + 38, gw - 20, 28, 12, Theme.Muted, false, false, StringAlignment.Center);
            }

            if (!clean)
            {
                Text(g, plot.Filling ? "0 s" : "−10 s", gx, 237, 100, 24, 10.5f, Theme.Muted, true, true);
                Text(g, plot.Filling ? "10 s" : "AGORA", gx + gw - 100, 237, 100, 24, 10.5f, Theme.Muted, true, true, StringAlignment.Far);
            }

            if (showBars)
            {
                float divX = gx + gw + 9f;
                float barY = clean ? 11f : 58f;
                float barH = clean ? 221f : 169f;
                float barW = 28f;
                Line(g, Alpha(Theme.Grid, 125), divX, barY + 2, divX, clean ? 266f : 227f);
                // Physical pedal order: brake left, throttle right.
                float brakeX = divX + 16f;
                float throttleX = brakeX + 56f;
                InputColumn(g, brakeX, barY, barW, barH, f.Brake, Theme.Brake, "FRE", live, !clean);
                InputColumn(g, throttleX, barY, barW, barH, f.Throttle, Theme.Throttle, "ACE", live, !clean);
            }
        }

        void DrawWheelSection(Graphics g, Frame f, ViewOptions o, bool live, bool shift, bool pulse, float cx, bool clean)
        {
            float cy = clean ? 108f : 129f;
            float radius = clean ? 88f : 82f;
            float wheelDiam = clean ? 172f : 160f;

            if (!clean)
                Text(g, shift ? "TROQUE" : "RPM", cx - 70, 13, 140, 26, 10.5f, shift ? Theme.Brake : Theme.Muted, true, false, StringAlignment.Center, .09f);

            RpmArc(g, f, pulse, cx, cy, radius, o != null ? o.ShiftRpm : 0);
            Wheel(g, Instruments.SteeringDrawing(f, o.SteeringRange, o.SteeringGain, o.CarMaximumRotation), cx, cy, o.WheelStyle, wheelDiam);
            double angle = Instruments.SteeringAngle(f, o.SteeringRange, o.SteeringGain, o.CarMaximumRotation);
            string degrees = Format.Finite(angle) ? (angle > 1 ? "+" : angle < -1 ? "−" : "") + Math.Abs(angle).ToString("0") + "°" : "—";
            Text(g, degrees, cx - 58, clean ? 178f : 183f, 116, 28, 17, Theme.Muted, true, true, StringAlignment.Center);
            Text(g, live ? f.Rpm.ToString("0") : "—", cx - 77, clean ? 215f : 217f, 154, clean ? 52f : 46f, clean ? 36f : 32f, shift ? Theme.Brake : Theme.Text, true, true, StringAlignment.Center);
        }

        void DrawGearSection(Graphics g, Frame f, bool live, bool shift, bool limiter, float x, float w, bool clean)
        {
            float boxY = clean ? 11f : 46f;
            float boxH = clean ? 258f : 181f;
            using (var gearPath = PitGeometry.Chamfer(x, boxY, w, boxH, 10f, 0f))
            {
                g.FillPath(Brush(Alpha(Theme.Surface, 195)), gearPath);
                using (var gp = new Pen(Alpha(limiter ? Theme.Fuel : shift ? Theme.Brake : Theme.Grid, 220), limiter ? 1.8f : 1.2f))
                    g.DrawPath(gp, gearPath);
            }
            Box(g, limiter ? Theme.Fuel : shift ? Theme.Brake : Theme.Accent, x + 4, boxY, Math.Max(1, w - 14), 3.2f, 0);

            string gearText = !live ? "—" : f.Gear == 0 ? "N" : f.Gear < 0 ? "R" : f.Gear.ToString();
            Color gearColor = limiter ? Theme.Fuel : shift ? Theme.Brake : Theme.Text;

            if (clean)
            {
                if (limiter)
                {
                    Box(g, Alpha(Theme.Fuel, 36), x + 8, boxY + 10, w - 16, 21, 2);
                    Text(g, "LIMITADOR", x + 6, boxY + 10, w - 12, 21, 9.5f, Theme.Fuel, true, false, StringAlignment.Center, .06f);
                    Text(g, gearText, x, boxY + 34, w, 128, 96f, gearColor, true, true, StringAlignment.Center);
                }
                else
                {
                    Text(g, gearText, x, boxY + 14, w, 150, 108f, gearColor, true, true, StringAlignment.Center);
                }
                Line(g, Alpha(Theme.Grid, 155), x + 12, boxY + 170, x + w - 12, boxY + 170);
                Text(g, live ? f.Speed.ToString("0") : "—", x - 4, boxY + 180, w + 8, 52, 42f, Theme.Text, true, true, StringAlignment.Center);
                Text(g, "KM/H", x + 8, boxY + 232, w - 16, 22, 10f, Theme.Muted, true, false, StringAlignment.Center, .09f);
            }
            else
            {
                Text(g, limiter ? "LIMITADOR" : "MARCHA", x - 4, 13, w + 8, 26, limiter ? 9.5f : 10.5f, limiter ? Theme.Fuel : Theme.Muted, true, false, StringAlignment.Center, .06f);
                Text(g, gearText, x, 56, w, 112, 88f, gearColor, true, true, StringAlignment.Center);
                Line(g, Alpha(Theme.Grid, 155), x + 13, 174, x + w - 13, 174);
                Text(g, live ? f.Speed.ToString("0") : "—", x - 9, 183, w + 18, 45, 34f, Theme.Text, true, true, StringAlignment.Center);
                Text(g, "KM/H", x + 3, 237, w - 6, 24, 10.5f, Theme.Muted, true, false, StringAlignment.Center, .09f);
            }
        }

        public void PedalModule(Graphics g, PanelKind kind, Frame f, InputHistory history, double now, ViewOptions o, bool unlocked)
        {
            if (kind == PanelKind.Pedals)
            {
                Pedals(g, f, history, now, o, unlocked);
                return;
            }
            Prepare(g);
            if (o == null) o = new ViewOptions();
            bool live = f.HasTelemetry && !f.Stale;
            bool shift = live && Instruments.ShiftNow(f, o.ShiftRpm);
            bool limiter = live && f.PitLimiter;
            bool pulse = shift && (!o.PulseShift || now % .5 < .25);
            bool clean = o.PedalsCleanExpanded;
            Color shellAccent = kind == PanelKind.PedalGear && limiter ? Theme.Fuel
                : (kind != PanelKind.PedalTelemetry && pulse) ? Theme.Brake
                : Theme.Accent;

            var size = PedalModuleSize(kind, o);
            Shell(g, size.Width, size.Height, EffectiveOpacity(o.PedalOpacity), unlocked, shellAccent);

            if (kind == PanelKind.PedalTelemetry)
                DrawTelemetrySection(g, f, history, now, o, live, unlocked, 12f, o.PedalsShowBars, clean);
            else if (kind == PanelKind.PedalWheel)
                DrawWheelSection(g, f, o, live, shift, pulse, size.Width / 2f, clean);
            else if (kind == PanelKind.PedalGear)
                DrawGearSection(g, f, live, shift, limiter, 12f, size.Width - 24f, clean);
        }

        public void Pedals(Graphics g, Frame f, InputHistory history, double now, ViewOptions o, bool unlocked)
        {
            Prepare(g);
            if (o == null) o = new ViewOptions();
            bool showTel = o.PedalsShowTelemetry;
            bool showBars = o.PedalsShowBars;
            bool showWheel = o.PedalsShowWheel;
            bool showGear = o.PedalsShowGear;
            if (!showTel && !showWheel && !showGear) { showTel = showBars = showWheel = showGear = true; }

            bool live = f.HasTelemetry && !f.Stale, shift = live && Instruments.ShiftNow(f, o.ShiftRpm);
            bool limiter = live && f.PitLimiter;
            bool pulse = shift && (!o.PulseShift || now % .5 < .25);
            bool clean = o.PedalsCleanExpanded;
            Color shellAccent = (showGear && limiter) ? Theme.Fuel : ((showWheel || showGear) && pulse) ? Theme.Brake : Theme.Accent;

            var size = PedalsDesignSize(o);
            Shell(g, size.Width, size.Height, EffectiveOpacity(o.PedalOpacity), unlocked, shellAccent);

            float cursorX = 12f;
            bool any = false;

            if (showTel)
            {
                DrawTelemetrySection(g, f, history, now, o, live, unlocked, cursorX, showBars, clean);
                cursorX += showBars ? 442f : 356f;
                any = true;
            }
            if (showWheel)
            {
                if (any) cursorX += 8f;
                DrawWheelSection(g, f, o, live, shift, pulse, cursorX + 88f, clean);
                cursorX += 176f;
                any = true;
            }
            if (showGear)
            {
                if (any) cursorX += showWheel ? 8f : 10f;
                DrawGearSection(g, f, live, shift, limiter, cursorX, 102f, clean);
            }
        }
    }
}
