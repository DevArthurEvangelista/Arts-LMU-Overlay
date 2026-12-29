using System;
using System.Drawing;
using System.Drawing.Drawing2D;

namespace Arthur.LmuOverlay
{
    public sealed partial class Painter
    {
        // Trophi.ai-style Brake Point Assist (BPA) minimalist floating circle:
        // - Idle: crisp thin hollow white ring under the rearview mirror
        // - Step 1 (-1.5s): Mint-Green circle
        // - Step 2 (-1.0s): Gold-Yellow circle
        // - Step 3 (-0.5s): Vivid Orange circle
        // - Step 4 (Braking & Trail Braking): Crimson-Red inner circle whose diameter dynamically tracks
        //   the reference brake pressure (0..100%) in real time at 125 Hz — holding large through peak
        //   braking and smoothly shrinking down to a tiny dot through trail-braking release into the apex!
        public void BrakingCard(Graphics g, Frame f, ViewOptions o, bool unlocked)
        {
            Prepare(g);
            var size = WidgetSize(PanelKind.Braking);
            int w = size.Width, h = size.Height;
            var b = f != null && f.Braking != null ? f.Braking : new BrakingState();
            if (o == null) o = new ViewOptions();

            bool live = f != null && f.HasTelemetry && !f.Stale && b.HasReference && b.ActiveOnTrack;
            BrakingStage stage = live ? b.Stage : BrakingStage.Idle;
            int step = live ? b.CountdownStep : 0;
            if (live && step == 0)
            {
                if (stage == BrakingStage.Prepare) step = 2;
                else if (stage == BrakingStage.BrakeNow) step = 4;
            }

            if (!unlocked && o.BrakingAutoHideIdle && stage == BrakingStage.Idle)
                return;

            // Keep the circle perfectly round even if the user resizes the overlay non-squarely
            var state = g.Save();
            float sx, sy;
            using (var matrix = g.Transform)
            {
                var m = matrix.Elements;
                sx = Math.Abs(m[0]);
                sy = Math.Abs(m[3]);
            }
            float cx = w * 0.5f;
            float cy = h * 0.5f;
            g.TranslateTransform(cx, cy);
            float uniform = Math.Min(sx, sy);
            if (sx > 0f && sy > 0f)
                g.ScaleTransform(uniform / sx, uniform / sy);

            float outerR = Math.Min(w, h) * 0.5f - 5f;
            if (outerR <= 4f) { g.Restore(state); return; }
            float innerMaxR = Math.Max(8f, outerR - 3.5f);

            // Subtle circular dark backing (controlled gently by opacity; 0 = 100% transparent glass)
            int brakeOp = EffectiveOpacity(o.BrakingOpacity);
            int tintAlpha = (int)Math.Round(Format.Clamp(brakeOp, 0, 100) * (unlocked ? 1.15 : 0.65));
            if (tintAlpha > 0)
            {
                g.FillEllipse(Brush(Color.FromArgb(Math.Min(140, tintAlpha), 10, 12, 16)),
                    -outerR, -outerR, outerR * 2f, outerR * 2f);
            }

            // Outer reference ring with subtle dark contrast halo so it reads clearly over bright sky & dark track.
            // Subtle dashed muted ring when no reference is loaded yet so the driver knows lap 1 is recording!
            bool waitingRef = !unlocked && !b.HasReference;
            Color ringColor = unlocked ? Theme.Accent
                : waitingRef ? Color.FromArgb(105, 220, 226, 235)
                : stage == BrakingStage.BrakeNow ? Color.FromArgb(235, 255, 255, 255)
                : stage == BrakingStage.Prepare ? Color.FromArgb(225, 255, 255, 255)
                : Color.FromArgb(185, 255, 255, 255);
            using (var haloPen = new Pen(Color.FromArgb(waitingRef ? 60 : 95, 0, 0, 0), 4.6f))
                g.DrawEllipse(haloPen, -outerR, -outerR, outerR * 2f, outerR * 2f);
            using (var ringPen = new Pen(ringColor, unlocked ? 2.4f : 2.1f))
            {
                if (unlocked || waitingRef) ringPen.DashStyle = DashStyle.Dash;
                g.DrawEllipse(ringPen, -outerR, -outerR, outerR * 2f, outerR * 2f);
            }

            double activeBrakeTarget = 0.0;
            if (stage == BrakingStage.Prepare)
            {
                Color dotColor;
                float frac;
                if (step <= 1)
                {
                    // Green (~1.5s before brake point)
                    dotColor = Color.FromArgb(238, 38, 232, 166);
                    frac = 0.78f;
                }
                else if (step == 2)
                {
                    // Yellow (~1.0s before brake point)
                    dotColor = Color.FromArgb(242, 255, 210, 42);
                    frac = 0.85f;
                }
                else
                {
                    // Orange/Amber (~0.5s before brake point)
                    dotColor = Color.FromArgb(248, 255, 128, 28);
                    frac = 0.92f;
                }
                float r = innerMaxR * frac;
                g.FillEllipse(Brush(dotColor), -r, -r, r * 2f, r * 2f);
            }
            else if (stage == BrakingStage.BrakeNow)
            {
                double target = Format.Finite(b.TargetBrakePressure) && b.TargetBrakePressure > 0.0
                    ? Format.Clamp(b.TargetBrakePressure, 0.0, 1.0)
                    : (b.CountdownStep == 0 && b.ZoneProgress <= 0.01 ? 0.92 : 0.0);
                activeBrakeTarget = target;
                // Smooth visually balanced radius scaling so 100% fills the ring and 10% trail brake stays a crisp small dot
                if (target >= 0.03)
                {
                    float r = (float)(innerMaxR * (0.14 + 0.86 * Math.Pow(target, 0.72)));
                    if (r >= 2.0f)
                    {
                        g.FillEllipse(Brush(Color.FromArgb(245, 240, 38, 54)), -r, -r, r * 2f, r * 2f);
                        // Subtle inner core highlight for quick peripheral legibility
                        float coreR = r * 0.45f;
                        if (coreR >= 2.5f)
                            g.FillEllipse(Brush(Color.FromArgb(55, 255, 195, 200)), -coreR, -coreR, coreR * 2f, coreR * 2f);
                    }
                }
            }

            // Optional thin cyan ring showing the driver's live brake pedal pressure to compare directly against the red target
            if (live && o.BrakingShowPlayerRing && (stage == BrakingStage.BrakeNow || stage == BrakingStage.Prepare))
            {
                double playerB = Format.Finite(b.PlayerBrakePressure) ? Format.Clamp(b.PlayerBrakePressure, 0.0, 1.0) : 0.0;
                if (playerB >= 0.04)
                {
                    float pr = (float)(innerMaxR * (0.14 + 0.86 * Math.Pow(playerB, 0.72)));
                    using (var pPen = new Pen(Color.FromArgb(225, 110, 224, 255), 2.0f))
                        g.DrawEllipse(pPen, -pr, -pr, pr * 2f, pr * 2f);
                }
            }

            g.Restore(state);

            // Crisp centered brake pressure percentage inside the BPA circle:
            // - During Prepare (Green/Yellow/Orange): shows expected peak brake % in high-contrast dark ink
            // - During BrakeNow (Red): tracks live shrinking trail-braking target % in crisp white with dark shadow
            // - While waiting for first clean lap (!HasReference): shows subtle "REC" indicator inside the dashed ring
            if (stage == BrakingStage.BrakeNow && activeBrakeTarget >= 0.03)
            {
                int pct = Math.Max(1, Math.Min(100, (int)Math.Round(activeBrakeTarget * 100.0)));
                float fSize = pct >= 100 ? 19f : 22f;
                FlashMonoText(g, pct + "%", 6, 6, w - 12, h - 12, fSize, Color.White, StringAlignment.Center, true);
            }
            else if (stage == BrakingStage.Prepare)
            {
                double previewPeak = Format.Finite(b.PeakBrakePressure) && b.PeakBrakePressure >= 0.05
                    ? Format.Clamp(b.PeakBrakePressure, 0.05, 1.0)
                    : 0.0;
                if (previewPeak >= 0.05)
                {
                    int pct = Math.Max(1, Math.Min(100, (int)Math.Round(previewPeak * 100.0)));
                    float fSize = pct >= 100 ? 18f : 20f;
                    FlashMonoText(g, pct + "%", 6, 6, w - 12, h - 12, fSize, Color.FromArgb(245, 14, 16, 22), StringAlignment.Center, false);
                }
            }
            else if (waitingRef)
            {
                FlashMonoText(g, "REC", 8, 8, w - 16, h - 16, 15f, Color.FromArgb(165, 220, 226, 235), StringAlignment.Center, true);
            }
            else if (unlocked && stage == BrakingStage.Idle)
            {
                FlashMonoText(g, "FREIO", 6, 6, w - 12, h - 12, 16f, Theme.Accent, StringAlignment.Center, true);
            }
        }
    }
}
