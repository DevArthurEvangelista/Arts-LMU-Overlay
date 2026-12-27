namespace Arthur.LmuOverlay
{
    // One policy for all seven cards, the tray action and the visibility hotkey.
    // Runtime hiding never modifies enabled cards or their saved placement.
    public sealed class OverlayVisibility
    {
        public bool ManuallyHidden { get; private set; }

        public static bool OnTrack(Frame frame,double now)
        {
            if(frame==null || !frame.Connected || !frame.HasTelemetry || frame.Stale ||
                !frame.InRealtime || frame.Phase==9) return false;
            double age=now-frame.ReadAt;
            if(!Format.Finite(age) || age<0 || age>1) return false;
            // SDK: 1 = loading, 2 = monitor/garage, 3 = on track.
            // Zero may also mean an unpopulated optional ApplicationState:
            // fresh telemetry plus mInRealtime remains authoritative then.
            return frame.ApplicationLocation!=1 && frame.ApplicationLocation!=2;
        }

        public bool CanToggle(Frame frame,double now,bool positioning)
        { return !positioning && OnTrack(frame,now); }

        public bool Toggle(Frame frame,double now,bool positioning)
        {
            if(!CanToggle(frame,now,positioning)) return false;
            ManuallyHidden=!ManuallyHidden;return true;
        }

        public bool ShouldShow(bool enabled,Frame frame,double now,bool positioning,bool gameForeground=true,bool controllerForeground=false)
        { return enabled && (positioning || ((gameForeground | controllerForeground) && !ManuallyHidden && OnTrack(frame,now))); }
    }

    // Maps saved panel coordinates proportionally from the monitor they were positioned on
    // onto the active LMU monitor/viewport so moving the game between monitors keeps the layout intact.
    public static class OverlayMonitorMap
    {
        public static System.Drawing.Point Map(System.Drawing.Point savedLocation, System.Drawing.Size panelSize,
            System.Drawing.Rectangle sourceBounds, System.Drawing.Rectangle targetBounds)
        {
            if (targetBounds.Width <= 0 || targetBounds.Height <= 0)
                return savedLocation;
            if (sourceBounds == targetBounds)
                return Clamp(savedLocation, panelSize, targetBounds);
            if (sourceBounds.Width <= 0 || sourceBounds.Height <= 0)
                return Clamp(savedLocation, panelSize, targetBounds);

            int srcSlackX = System.Math.Max(0, sourceBounds.Width - System.Math.Max(1, panelSize.Width));
            int srcSlackY = System.Math.Max(0, sourceBounds.Height - System.Math.Max(1, panelSize.Height));
            int dstSlackX = System.Math.Max(0, targetBounds.Width - System.Math.Max(1, panelSize.Width));
            int dstSlackY = System.Math.Max(0, targetBounds.Height - System.Math.Max(1, panelSize.Height));
            double relX = srcSlackX > 0 ? Format.Clamp((savedLocation.X - sourceBounds.Left) / (double)srcSlackX, 0, 1) : 0.0;
            double relY = srcSlackY > 0 ? Format.Clamp((savedLocation.Y - sourceBounds.Top) / (double)srcSlackY, 0, 1) : 0.0;
            int mappedX = targetBounds.Left + (int)System.Math.Round(relX * dstSlackX);
            int mappedY = targetBounds.Top + (int)System.Math.Round(relY * dstSlackY);
            return Clamp(new System.Drawing.Point(mappedX, mappedY), panelSize, targetBounds);
        }

        public static System.Drawing.Point Clamp(System.Drawing.Point location, System.Drawing.Size panelSize, System.Drawing.Rectangle bounds)
        {
            if (bounds.Width <= 0 || bounds.Height <= 0) return location;
            int maxX = System.Math.Max(bounds.Left, bounds.Right - System.Math.Max(1, panelSize.Width));
            int maxY = System.Math.Max(bounds.Top, bounds.Bottom - System.Math.Max(1, panelSize.Height));
            int x = System.Math.Max(bounds.Left, System.Math.Min(maxX, location.X));
            int y = System.Math.Max(bounds.Top, System.Math.Min(maxY, location.Y));
            return new System.Drawing.Point(x, y);
        }
    }
}
