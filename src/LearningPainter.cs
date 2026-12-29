using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Linq;

namespace Arthur.LmuOverlay
{
    // Used both by the native controls and the render verification. No data
    // collection, file IO or live overlay state belongs to these drawings.
    public static class LearningPainter
    {
        static readonly Color CarAColor = Theme.Accent;                              // Orange (Você)
        static readonly Color CarBColor = ColorTranslator.FromHtml("#1FD8E6");       // Electric Cyan (Melhor da pista / Ref)
        static readonly Color AsphaltColor = Color.FromArgb(255, 34, 39, 50);
        static readonly Color AsphaltEdge = Color.FromArgb(145, 76, 86, 106);

        static readonly object FontCacheLock = new object();
        static readonly System.Collections.Generic.Dictionary<string, Font> CachedFonts = new System.Collections.Generic.Dictionary<string, Font>();

        static Font GetCachedFont(float size, bool bold, bool mono)
        {
            string family = mono ? Theme.DataFont : Theme.BodyFont;
            string key = family + "|" + size.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + "|" + (bold ? "1" : "0");
            lock (FontCacheLock)
            {
                Font f;
                if (!CachedFonts.TryGetValue(key, out f))
                {
                    if (CachedFonts.Count > 64)
                    {
                        foreach (var old in CachedFonts.Values) old.Dispose();
                        CachedFonts.Clear();
                    }
                    f = new Font(family, size, bold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Pixel);
                    CachedFonts[key] = f;
                }
                return f;
            }
        }

        static void Text(Graphics g,string text,RectangleF box,float size,Color color,bool bold=false,bool mono=false,StringAlignment align=StringAlignment.Near)
        {
            if(box.Width < 2f || box.Height < 2f) return;
            var f = GetCachedFont(size, bold, mono);
            using(var b=new SolidBrush(color))
            using(var format=new StringFormat { Alignment=align,Trimming=StringTrimming.EllipsisCharacter,FormatFlags=StringFormatFlags.NoWrap,LineAlignment=StringAlignment.Center })
                g.DrawString(text,f,b,box,format);
        }
        static void Setup(Graphics g,Rectangle bounds)
        { g.SmoothingMode=SmoothingMode.AntiAlias;g.TextRenderingHint=TextRenderingHint.AntiAliasGridFit;using(var b=new SolidBrush(Theme.Surface)) g.FillRectangle(b,bounds); }
        public static Color DeltaColor(double delta)
        { return !Format.Finite(delta) ? Theme.Grid : Math.Abs(delta)<.005 ? Theme.Muted : delta<0 ? Theme.Throttle : Theme.Brake; }
        static bool Coordinate(LearningSample p)
        { return p!=null && Format.Finite(p.X) && Format.Finite(p.Z) && Math.Abs(p.X)<1e6 && Math.Abs(p.Z)<1e6 && (Math.Abs(p.X)>1e-6 || Math.Abs(p.Z)>1e-6); }
        static bool CanOverlayB(LearningComparison c)
        { return c!=null && c.A!=null && c.B!=null && (c.A.Session.Id == c.B.Session.Id || c.CoordinatesAligned); }

        sealed class Projection
        {
            readonly double minX,maxZ,scale;
            readonly float x,y;
            public readonly bool Zoomed;
            public Projection(LearningComparison c,Rectangle box,bool zoomFollow,LearningCursorSnapshot snap)
            {
                bool useB = CanOverlayB(c);
                var aSamples = c != null && c.A != null && c.A.Samples != null ? c.A.Samples : new LearningSample[0];
                var bSamples = useB ? (c.AlignedSamplesB != null && c.AlignedSamplesB.Length > 0 ? c.AlignedSamplesB : (c.B.Samples ?? new LearningSample[0])) : new LearningSample[0];
                var points = aSamples.Concat(bSamples).Where(Coordinate).ToArray();
                if(points.Length==0) { scale=1;return; }

                double viewLeft = box.Left + 22, viewTop = box.Top + 42;
                double viewW = Math.Max(40, box.Width - 44), viewH = Math.Max(40, box.Height - 92);

                if(zoomFollow && snap != null && (snap.ValidA || (useB && snap.ValidB)))
                {
                    Zoomed = true;
                    bool bOk = useB && snap.ValidB;
                    double cx = snap.ValidA && bOk ? (snap.AX + snap.BX) * 0.5 : (snap.ValidA ? snap.AX : snap.BX);
                    double cz = snap.ValidA && bOk ? (snap.AZ + snap.BZ) * 0.5 : (snap.ValidA ? snap.AZ : snap.BZ);
                    double sep = snap.ValidA && bOk ? Math.Sqrt((snap.AX - snap.BX) * (snap.AX - snap.BX) + (snap.AZ - snap.BZ) * (snap.AZ - snap.BZ)) : 0;
                    double span = Math.Max(155.0, sep * 2.2 + 80.0);
                    minX = cx - span * 0.5;
                    maxZ = cz + span * 0.5;
                    scale = Math.Min(viewW / span, viewH / span);
                    x = (float)(viewLeft + (viewW - span * scale) * 0.5);
                    y = (float)(viewTop + (viewH - span * scale) * 0.5);
                    return;
                }

                minX=points.Min(p=>p.X);
                double minZ=points.Min(p=>p.Z);
                maxZ=points.Max(p=>p.Z);
                double w=Math.Max(1,points.Max(p=>p.X)-minX),h=Math.Max(1,maxZ-minZ);
                scale=Math.Min(viewW/w,viewH/h);
                x=(float)(viewLeft+(viewW-w*scale)/2);
                y=(float)(viewTop+(viewH-h*scale)/2);
            }
            // LMU world space: +X = East, +Z = North. Flip Z onto screen Y so every circuit renders
            // true North-Up with its real clockwise / counter-clockwise direction (e.g. Portimão, Spa, Monza).
            public PointF Point(double wx,double wz)
            { return new PointF(x+(float)((wx-minX)*scale),y+(float)((maxZ-wz)*scale)); }
            public PointF Point(LearningSample p)
            { return Point(p.X,p.Z); }
        }

        static int Segment(LearningComparison c,double distance)
        { return Math.Max(0,Math.Min(c.Segments.Length-1,(int)(distance/c.Segments[0].End))); }
        static bool MapLink(LearningSample a,LearningSample b)
        { return Coordinate(a) && Coordinate(b) && LearningContinuity.Link(a,b) && Math.Abs(a.X-b.X)+Math.Abs(a.Z-b.Z)<500; }

        public static void Map(Graphics g,Rectangle box,LearningComparison c,int selected)
        { Map(g,box,c,selected,-1.0,false,false); }

        public static void Map(Graphics g,Rectangle box,LearningComparison c,int selected,double cursorDist,bool zoomFollow,bool realTimeGhost)
        {
            Setup(g,box);
            Text(g,zoomFollow ? "MAPA • ZOOM NOS CARROS E LINHAS" : "MAPA • LINHAS, PERDAS E CARROS",new RectangleF(box.X+14,box.Y+7,Math.Max(10,box.Width-190),26),12.5f,Theme.Text,true);

            // Legend pills (VOCÊ orange vs REF cyan)
            if(box.Width >= 260)
            {
                using(var ba=new SolidBrush(CarAColor)) g.FillEllipse(ba,box.Right-172,box.Y+15,9,9);
                Text(g,"VOCÊ (A)",new RectangleF(box.Right-160,box.Y+8,66,24),10.5f,CarAColor,true);
                using(var bb=new SolidBrush(CarBColor)) g.FillEllipse(bb,box.Right-92,box.Y+15,9,9);
                Text(g,"REF (B)",new RectangleF(box.Right-80,box.Y+8,68,24),10.5f,CarBColor,true);
            }

            if(c==null) { Text(g,"Selecione duas voltas (ou importe um .ld) para comparar.",new RectangleF(box.X+20,box.Y+box.Height/2-15,Math.Max(10,box.Width-40),30),14,Theme.Muted);return; }

            LearningCursorSnapshot snap = cursorDist >= 0 ? c.SampleAtDistance(cursorDist, realTimeGhost) : null;
            var project = new Projection(c,box,zoomFollow,snap);
            bool overlayB = CanOverlayB(c);
            var aSamples = c.A != null && c.A.Samples != null ? c.A.Samples : new LearningSample[0];
            var bSamples = overlayB ? (c.AlignedSamplesB != null && c.AlignedSamplesB.Length > 0 ? c.AlignedSamplesB : (c.B.Samples ?? new LearningSample[0])) : new LearningSample[0];

            var clipRect = new Rectangle(box.X+6,box.Y+36,Math.Max(10,box.Width-12),Math.Max(10,box.Height-82));
            var mapState = g.Save();
            g.SetClip(clipRect);

            // 1. Subtle broadcast asphalt track ribbon underneath both racing lines
            float roadWidth = project.Zoomed ? 28f : 11f;
            using(var edgePen=new Pen(AsphaltEdge,roadWidth+2.5f) { StartCap=LineCap.Round,EndCap=LineCap.Round,LineJoin=LineJoin.Round })
            using(var roadPen=new Pen(AsphaltColor,roadWidth) { StartCap=LineCap.Round,EndCap=LineCap.Round,LineJoin=LineJoin.Round })
            {
                for(int i=1;i<aSamples.Length;i++)
                {
                    if(!MapLink(aSamples[i-1],aSamples[i])) continue;
                    var p=project.Point(aSamples[i-1]);var q=project.Point(aSamples[i]);
                    g.DrawLine(edgePen,p,q);
                }
                for(int i=1;i<aSamples.Length;i++)
                {
                    if(!MapLink(aSamples[i-1],aSamples[i])) continue;
                    var p=project.Point(aSamples[i-1]);var q=project.Point(aSamples[i]);
                    g.DrawLine(roadPen,p,q);
                }
            }

            // 2. Selected microsector glow highlight
            if(selected>=0 && selected<c.Segments.Length)
            {
                using(var selPen=new Pen(Color.FromArgb(145,255,255,255),project.Zoomed ? 12f : 9f) { StartCap=LineCap.Round,EndCap=LineCap.Round })
                {
                    for(int i=1;i<aSamples.Length;i++)
                    {
                        var a=aSamples[i-1];var b=aSamples[i];if(!MapLink(a,b)) continue;
                        if(Segment(c,(a.Distance+b.Distance)/2)==selected) g.DrawLine(selPen,project.Point(a),project.Point(b));
                    }
                }
            }

            // 3. Reference Lap (B) racing line in crisp Cyan
            using(var refPen=new Pen(Color.FromArgb(project.Zoomed ? 235 : 195,CarBColor),project.Zoomed ? 3.2f : 2.2f) { StartCap=LineCap.Round,EndCap=LineCap.Round })
            {
                for(int i=1;i<bSamples.Length;i++)
                {
                    if(!MapLink(bSamples[i-1],bSamples[i])) continue;
                    g.DrawLine(refPen,project.Point(bSamples[i-1]),project.Point(bSamples[i]));
                }
            }

            // 4. Player Lap (A) racing line: in zoomed mode crisp Orange to distinguish exact line vs Cyan Ref;
            //    in full overview colored by microsector gain (green) / loss (red) with subtle orange when cursor active!
            using(var aPen=new Pen(CarAColor,project.Zoomed ? 3.4f : 3.2f) { StartCap=LineCap.Round,EndCap=LineCap.Round })
            {
                for(int i=1;i<aSamples.Length;i++)
                {
                    var a=aSamples[i-1];var b=aSamples[i];if(!MapLink(a,b)) continue;
                    if(!project.Zoomed)
                    {
                        int segment=Segment(c,(a.Distance+b.Distance)/2);
                        aPen.Color=DeltaColor(c.Segments[segment].Delta);
                    }
                    g.DrawLine(aPen,project.Point(a),project.Point(b));
                }
            }

            // 5. Start/Finish marker
            var start=c.A.Samples.FirstOrDefault(p=>Coordinate(p) && p.Distance<15);
            if(start!=null)
            {
                var at=project.Point(start);
                using(var b=new SolidBrush(Theme.Text)) g.FillEllipse(b,at.X-4.5f,at.Y-4.5f,9,9);
                bool flipLeft=at.X+68>clipRect.Right-4;
                float lx=flipLeft ? Math.Max(clipRect.Left+4,at.X-68) : at.X+8;
                float ly=Math.Max(clipRect.Top+2,Math.Min(clipRect.Bottom-22,at.Y-11));
                Text(g,"Largada",new RectangleF(lx,ly,60,20),11,Theme.Text,true,false,flipLeft ? StringAlignment.Far : StringAlignment.Near);
            }

            // 6. Top Time-Loss corner badges (#1..#5) on the track map!
            if(c.TopLosses!=null && c.TopLosses.Length>0)
            {
                for(int k=0;k<c.TopLosses.Length;k++)
                {
                    var lz=c.TopLosses[k];
                    var ls=c.SampleAtDistance(lz.FocusMeters,false);
                    if(!ls.ValidA) continue;
                    var pt=project.Point(ls.AX,ls.AZ);
                    if(!clipRect.Contains((int)pt.X,(int)pt.Y)) continue;
                    float rad=project.Zoomed ? 12f : 9.5f;
                    using(var bg=new SolidBrush(Color.FromArgb(235,Theme.Brake)))
                    using(var ring=new Pen(Theme.Text,1.4f))
                    {
                        g.FillEllipse(bg,pt.X-rad,pt.Y-rad,rad*2,rad*2);
                        g.DrawEllipse(ring,pt.X-rad,pt.Y-rad,rad*2,rad*2);
                    }
                    Text(g,"#"+lz.Rank,new RectangleF(pt.X-rad,pt.Y-rad,rad*2,rad*2),project.Zoomed ? 10.5f : 9f,Theme.Text,true,true,StringAlignment.Center);
                    if(project.Zoomed)
                    {
                        float pw=58f,ph=19f;
                        float px=pt.X+rad+5;
                        if(px+pw>clipRect.Right-4) px=Math.Max(clipRect.Left+4,pt.X-rad-5-pw);
                        float py=Math.Max(clipRect.Top+2,Math.Min(clipRect.Bottom-ph-2,pt.Y-ph*0.5f));
                        using(var pillBg=new SolidBrush(Color.FromArgb(228,16,19,26)))
                        using(var pillPen=new Pen(Color.FromArgb(220,Theme.Brake),1.1f))
                        using(var pillPath=PitGeometry.Rounded(px,py,pw,ph,4f))
                        {
                            g.FillPath(pillBg,pillPath);
                            g.DrawPath(pillPen,pillPath);
                        }
                        Text(g,"+"+lz.TimeLostSec.ToString("0.00",Format.Br)+"s",new RectangleF(px,py,pw,ph),10f,Theme.Brake,true,true,StringAlignment.Center);
                    }
                }
            }

            // 7. Animated Top-Down Car Miniatures (REF Car B drawn first, then VOCÊ Car A on top!)
            if(snap != null)
            {
                if(overlayB && snap.ValidB)
                {
                    var ptB = project.Point(snap.BX, snap.BZ);
                    DrawTrackCarMiniature(g, ptB, snap.HeadingB, CarBColor, "REF", Format.Finite(snap.BrakeB) && snap.BrakeB > 0.12, project.Zoomed, clipRect);
                }
                if(snap.ValidA)
                {
                    var ptA = project.Point(snap.AX, snap.AZ);
                    DrawTrackCarMiniature(g, ptA, snap.HeadingA, CarAColor, "VOCÊ", Format.Finite(snap.BrakeA) && snap.BrakeA > 0.12, project.Zoomed, clipRect);
                }
            }

            g.Restore(mapState);

            // 8. Bottom Live Telemetry HUD Strip (instant A vs B metrics at cursor!)
            var hudRect = new Rectangle(box.X+8,box.Bottom-40,Math.Max(10,box.Width-16),34);
            using(var hb=new SolidBrush(Theme.Background))
            using(var hp=new Pen(Theme.Grid,1f))
            {
                g.FillRectangle(hb,hudRect);
                g.DrawRectangle(hp,hudRect);
            }
            if(snap != null && Format.Finite(snap.DistanceA))
            {
                bool compactHud = hudRect.Width < 430;
                string distTxt = snap.DistanceA.ToString("0",Format.Br) + " m";
                string delTxt = LearningFormat.Delta(snap.Delta, 3);
                string aTxt = "A " + (Format.Finite(snap.SpeedA) ? snap.SpeedA.ToString("0") + (compactHud ? "" : " km/h") : "—")
                    + (Format.Finite(snap.BrakeA) ? " F" + (snap.BrakeA * 100).ToString("0") + "%" : "")
                    + (Format.Finite(snap.ThrottleA) ? " A" + (snap.ThrottleA * 100).ToString("0") + "%" : "")
                    + (snap.GearA > 0 ? " M" + snap.GearA : "");
                string bTxt = "B " + (Format.Finite(snap.SpeedB) ? snap.SpeedB.ToString("0") + (compactHud ? "" : " km/h") : "—")
                    + (Format.Finite(snap.BrakeB) ? " F" + (snap.BrakeB * 100).ToString("0") + "%" : "")
                    + (Format.Finite(snap.ThrottleB) ? " A" + (snap.ThrottleB * 100).ToString("0") + "%" : "")
                    + (snap.GearB > 0 ? " M" + snap.GearB : "");

                Text(g, distTxt + "  •  Δ " + delTxt, new RectangleF(hudRect.X + 8, hudRect.Y + 1, Math.Max(10, hudRect.Width - 16), 16), 11f, DeltaColor(snap.Delta), true, true);
                int halfHud = Math.Max(10, (hudRect.Width - 16) / 2);
                Text(g, aTxt, new RectangleF(hudRect.X + 8, hudRect.Y + 16, halfHud, 16), compactHud ? 9.5f : 10f, CarAColor, true, true);
                Text(g, bTxt, new RectangleF(hudRect.X + 8 + halfHud, hudRect.Y + 16, halfHud, 16), compactHud ? 9.5f : 10f, CarBColor, true, true, StringAlignment.Far);
            }
            else
            {
                string caption="Clique no mapa, passe o mouse nos gráficos ou dê Play para ver os 2 carros.";
                if(selected>=0 && selected<c.Segments.Length)
                {
                    var s=c.Segments[selected];caption=s.Start.ToString("0")+"–"+s.End.ToString("0")+" m  •  "+(s.Available ? LearningFormat.Delta(s.Delta) : "sem comparação");
                }
                Text(g,caption,new RectangleF(hudRect.X+8,hudRect.Y+4,hudRect.Width-16,26),11.5f,Theme.Muted,true);
            }
        }

        // Draws an oriented top-down race car miniature (chassis, canopy, rear wing, headlights + glowing brake lights!)
        static void DrawTrackCarMiniature(Graphics g, PointF pos, double headingRad, Color bodyColor, string tag, bool braking, bool zoomed, Rectangle clipRect)
        {
            float len = zoomed ? 28f : 18f;
            float wid = zoomed ? 13.5f : 8.8f;
            float halfL = len * 0.5f;
            float halfW = wid * 0.5f;

            var st = g.Save();
            g.TranslateTransform(pos.X, pos.Y);
            // Screen Y is flipped relative to world +Z (North-Up), so screen heading is -headingRad.
            float deg = Format.Finite(headingRad) ? (float)(-headingRad * 180.0 / Math.PI) : 0f;
            g.RotateTransform(deg);

            // Soft outer halo / drop shadow
            using(var shadow=new SolidBrush(Color.FromArgb(145,0,0,0)))
                g.FillEllipse(shadow,-halfL-3,-halfW-3,len+6,wid+6);

            // Sculpted chassis body (front at +X, rear at -X)
            using(var path=PitGeometry.Rounded(-halfL,-halfW,len,wid,zoomed ? 4.2f : 3f))
            using(var fill=new SolidBrush(bodyColor))
            using(var pen=new Pen(Color.FromArgb(240,255,255,255),zoomed ? 1.4f : 1.1f))
            {
                g.FillPath(fill,path);
                g.DrawPath(pen,path);
            }

            // Dark cockpit canopy glass
            using(var glass=new SolidBrush(Color.FromArgb(225,14,17,24)))
                g.FillEllipse(glass,-halfL*0.25f,-halfW*0.58f,len*0.48f,wid*0.58f*2f);

            // Rear wing
            using(var wing=new SolidBrush(Color.FromArgb(245,18,22,30)))
                g.FillRectangle(wing,-halfL-1.5f,-halfW-0.5f,zoomed ? 3.5f : 2.5f,wid+1f);

            // Front headlights (warm white dots at +X nose)
            using(var hl=new SolidBrush(Color.FromArgb(235,255,248,220)))
            {
                float r=zoomed ? 2.0f : 1.3f;
                g.FillEllipse(hl,halfL-r*1.5f,-halfW+1.2f,r*2,r*2);
                g.FillEllipse(hl,halfL-r*1.5f,halfW-1.2f-r*2,r*2,r*2);
            }

            // Glowing red brake-light flare at -X rear when braking!
            if(braking)
            {
                using(var glow=new SolidBrush(Color.FromArgb(145,255,36,54)))
                    g.FillEllipse(glow,-halfL-6f,-halfW-1f,8f,wid+2f);
                using(var tail=new SolidBrush(Color.FromArgb(255,255,55,70)))
                    g.FillRectangle(tail,-halfL-1f,-halfW+1.2f,2.4f,wid-2.4f);
            }

            g.Restore(st);

            // Clean unrotated pill tag beside the car (clamped inside map clipRect so never cut off at edges)
            float pillW = 38f, pillH = 15f;
            float pillX = pos.X + (tag == "VOCÊ" ? 12f : -48f);
            float pillY = pos.Y - (tag == "VOCÊ" ? 24f : -10f);
            if(pillY < clipRect.Top + 3f) pillY = pos.Y + 12f;
            pillX = Math.Max(clipRect.Left + 3f, Math.Min(clipRect.Right - pillW - 3f, pillX));
            pillY = Math.Max(clipRect.Top + 3f, Math.Min(clipRect.Bottom - pillH - 3f, pillY));
            var pr = new RectangleF(pillX, pillY, pillW, pillH);
            using(var pb=new SolidBrush(Color.FromArgb(215,12,14,20)))
            using(var pp=new Pen(bodyColor,1.1f))
            {
                g.FillRectangle(pb,pr);
                g.DrawRectangle(pp,pr.X,pr.Y,pr.Width,pr.Height);
            }
            Text(g,tag,pr,9f,bodyColor,true,true,StringAlignment.Center);
        }

        public static int HitMap(LearningComparison c,Rectangle box,Point location)
        {
            double dist = HitMapDistance(c, box, location, false, -1, false);
            if(!Format.Finite(dist) || c == null || c.Segments == null || c.Segments.Length == 0) return -1;
            return Segment(c, dist);
        }

        public static double HitMapDistance(LearningComparison c,Rectangle box,Point location,bool zoomFollow,double cursorDist,bool realTimeGhost)
        {
            if(c==null || c.A==null || c.A.Samples==null) return double.NaN;
            var clipRect = new Rectangle(box.X+6,box.Y+36,Math.Max(10,box.Width-12),Math.Max(10,box.Height-82));
            if(!clipRect.Contains(location)) return double.NaN;
            var snap = cursorDist >= 0 ? c.SampleAtDistance(cursorDist, realTimeGhost) : null;
            var p = new Projection(c,box,zoomFollow,snap);

            // First check direct click on any Top-5 Loss badge (#1..#5)
            if(c.TopLosses != null)
            {
                for(int k=0;k<c.TopLosses.Length;k++)
                {
                    var ls = c.SampleAtDistance(c.TopLosses[k].FocusMeters, false);
                    if(!ls.ValidA) continue;
                    var pt = p.Point(ls.AX, ls.AZ);
                    double dx = location.X - pt.X, dy = location.Y - pt.Y;
                    if(dx * dx + dy * dy <= 16 * 16) return Math.Max(0.0, c.TopLosses[k].StartMeters);
                }
            }

            double best=28*28;double result=double.NaN;
            for(int i=1;i<c.A.Samples.Length;i++)
            {
                var a=c.A.Samples[i-1];var b=c.A.Samples[i];if(!MapLink(a,b)) continue;var u=p.Point(a);var v=p.Point(b);
                double dx=v.X-u.X,dy=v.Y-u.Y,len=dx*dx+dy*dy;
                double t=len>0 ? Format.Clamp(((location.X-u.X)*dx+(location.Y-u.Y)*dy)/len,0,1) : 0;
                double ex=location.X-u.X-dx*t,ey=location.Y-u.Y-dy*t,d=ex*ex+ey*ey;
                if(d<best) { best=d;result=a.Distance+(b.Distance-a.Distance)*t; }
            }
            return result;
        }

        public static double HitChartDistance(LearningComparison c, Rectangle box, Point location)
        {
            if(c==null || box.Width<100) return double.NaN;
            float left = box.X + 59f;
            float width = Math.Max(10f, box.Width - 80f);
            if(location.X < left - 12 || location.X > left + width + 12) return double.NaN;
            double frac = Format.Clamp((location.X - left) / width, 0.0, 1.0);
            return frac * c.Length;
        }

        public static void Charts(Graphics g,Rectangle box,LearningComparison c,int selected)
        { Charts(g,box,c,selected,-1.0); }

        public static void Charts(Graphics g,Rectangle box,LearningComparison c,int selected,double cursorDist)
        {
            Setup(g,box);
            if(c==null) { Text(g,"Delta, velocidade e pedais (freio / acelerador) aparecerão aqui.",new RectangleF(box.X+16,box.Y+box.Height/2-15,box.Width-32,30),14,Theme.Muted);return; }

            bool showPedals = (c.HasPedalsA || c.HasPedalsB) && box.Height >= 220;
            if(!showPedals)
            {
                int half=box.Height/2;
                PlotSingle(g,new Rectangle(box.X,box.Y,box.Width,half),c,selected,cursorDist,false);
                PlotSingle(g,new Rectangle(box.X,box.Y+half,box.Width,box.Height-half),c,selected,cursorDist,true);
                return;
            }

            int hDelta = (int)(box.Height * 0.28);
            int hSpeed = (int)(box.Height * 0.34);
            int hPedals = box.Height - hDelta - hSpeed;
            PlotSingle(g,new Rectangle(box.X,box.Y,box.Width,hDelta),c,selected,cursorDist,false);
            PlotSingle(g,new Rectangle(box.X,box.Y+hDelta,box.Width,hSpeed),c,selected,cursorDist,true);
            PlotPedals(g,new Rectangle(box.X,box.Y+hDelta+hSpeed,box.Width,hPedals),c,selected,cursorDist);
        }

        static void DrawCrosshairAndSelection(Graphics g, RectangleF plot, LearningComparison c, int selected, double cursorDist)
        {
            if(selected>=0 && selected<c.Segments.Length)
            {
                var s=c.Segments[selected];
                float x=plot.Left+(float)(s.Start/c.Length)*plot.Width, w=(float)((s.End-s.Start)/c.Length)*plot.Width;
                using(var b=new SolidBrush(Color.FromArgb(55,Theme.Player))) g.FillRectangle(b,x,plot.Top,Math.Max(1,w),plot.Height);
            }
            if(cursorDist>=0 && cursorDist<=c.Length)
            {
                float cx=plot.Left+(float)(cursorDist/c.Length)*plot.Width;
                using(var cp=new Pen(Color.FromArgb(200,255,255,255),1.2f) { DashStyle=DashStyle.Dash })
                    g.DrawLine(cp,cx,plot.Top,cx,plot.Bottom);
            }
        }

        static void PlotSingle(Graphics g,Rectangle box,LearningComparison c,int selected,double cursorDist,bool speed)
        {
            if(box.Width<100 || box.Height<54) return;
            var plot=new RectangleF(box.X+59,box.Y+24,box.Width-80,Math.Max(10,box.Height-44));
            var first=speed ? c.SpeedA : c.Delta;var second=speed ? c.SpeedB : null;
            double max=speed ? c.SpeedA.Concat(c.SpeedB).Where(Format.Finite).DefaultIfEmpty(100).Max()*1.08 : Math.Max(.1,c.Delta.Where(Format.Finite).Select(Math.Abs).DefaultIfEmpty(1).Max()*1.08);
            max=Math.Max(speed ? 50 : .1,max);double min=speed ? 0 : -max;
            string title=speed ? "VELOCIDADE (km/h)   •  Laranja: VOCÊ (A)   •  Ciano: REF (B)" : "DELTA ACUMULADO • A − B (s)   •  Verde: você na frente / Vermelho: perda";
            Text(g,title,new RectangleF(box.X+14,box.Y+2,box.Width-28,20),11f,Theme.Text,true);
            using(var pen=new Pen(Theme.Grid))
            {
                for(int k=0;k<=2;k++)
                {
                    float y=plot.Top+plot.Height*k/2;g.DrawLine(pen,plot.Left,y,plot.Right,y);
                    double value=max-(max-min)*k/2;Text(g,value.ToString(speed ? "0" : "+0.00;-0.00;0.00",Format.Br),new RectangleF(box.X+3,y-9,53,18),10.5f,Theme.Muted,false,true,StringAlignment.Far);
                }
            }
            DrawCrosshairAndSelection(g,plot,c,selected,cursorDist);
            var state=g.Save();g.SetClip(plot);
            using(var pen=new Pen(CarAColor,2f))
            {
                for(int series=0;series<(speed ? 2 : 1);series++)
                {
                    var values=series==0 ? first : second;
                    for(int i=1;i<values.Length;i++)
                    {
                        if(!Format.Finite(values[i-1]) || !Format.Finite(values[i])) continue;
                        int segment=Segment(c,(c.Distance[i-1]+c.Distance[i])/2);
                        if(!speed && !c.Segments[segment].Available) continue;
                        pen.Color=speed ? (series==0 ? CarAColor : CarBColor) : DeltaColor(values[i]);
                        float x1=plot.Left+(float)(c.Distance[i-1]/c.Length)*plot.Width,x2=plot.Left+(float)(c.Distance[i]/c.Length)*plot.Width;
                        float y1=plot.Bottom-(float)((values[i-1]-min)/(max-min))*plot.Height,y2=plot.Bottom-(float)((values[i]-min)/(max-min))*plot.Height;
                        g.DrawLine(pen,x1,y1,x2,y2);
                    }
                }
            }
            g.Restore(state);
            Text(g,"0 m",new RectangleF(plot.Left,plot.Bottom+1,55,17),10f,Theme.Muted,false,true);
            Text(g,(c.Length/2).ToString("0")+" m",new RectangleF(plot.Left+plot.Width/2-28,plot.Bottom+1,84,17),10f,Theme.Muted,false,true);
            Text(g,c.Length.ToString("0")+" m",new RectangleF(plot.Right-64,plot.Bottom+1,64,17),10f,Theme.Muted,false,true,StringAlignment.Far);
        }

        static void PlotPedals(Graphics g,Rectangle box,LearningComparison c,int selected,double cursorDist)
        {
            if(box.Width<100 || box.Height<60) return;
            var plot=new RectangleF(box.X+59,box.Y+24,box.Width-80,Math.Max(10,box.Height-44));
            Text(g,"FREIO & ACELERADOR (%)   •  Sólida: VOCÊ (A)   •  Tracejada: REF (B)",new RectangleF(box.X+14,box.Y+2,box.Width-28,20),11f,Theme.Text,true);
            using(var pen=new Pen(Theme.Grid))
            {
                for(int k=0;k<=2;k++)
                {
                    float y=plot.Top+plot.Height*k/2;g.DrawLine(pen,plot.Left,y,plot.Right,y);
                    int pct=100-k*50;Text(g,pct+"%",new RectangleF(box.X+3,y-9,53,18),10.5f,Theme.Muted,false,true,StringAlignment.Far);
                }
            }
            DrawCrosshairAndSelection(g,plot,c,selected,cursorDist);
            var state=g.Save();g.SetClip(plot);

            // Draw Reference B dashed first so Player A solid sits clearly on top
            if(c.HasPedalsB)
            {
                DrawPedalSeries(g,plot,c.Distance,c.Length,c.ThrottleB,Color.FromArgb(185,30,227,122),true);
                DrawPedalSeries(g,plot,c.Distance,c.Length,c.BrakeB,Color.FromArgb(205,255,115,130),true);
            }
            if(c.HasPedalsA)
            {
                DrawPedalSeries(g,plot,c.Distance,c.Length,c.ThrottleA,Theme.Throttle,false);
                DrawPedalSeries(g,plot,c.Distance,c.Length,c.BrakeA,Theme.Brake,false);
            }

            g.Restore(state);
            Text(g,"0 m",new RectangleF(plot.Left,plot.Bottom+1,55,17),10f,Theme.Muted,false,true);
            Text(g,(c.Length/2).ToString("0")+" m",new RectangleF(plot.Left+plot.Width/2-28,plot.Bottom+1,84,17),10f,Theme.Muted,false,true);
            Text(g,c.Length.ToString("0")+" m",new RectangleF(plot.Right-64,plot.Bottom+1,64,17),10f,Theme.Muted,false,true,StringAlignment.Far);
        }

        static void DrawPedalSeries(Graphics g,RectangleF plot,double[] dist,double length,double[] values,Color color,bool dashed)
        {
            if(values==null || dist==null) return;
            using(var pen=new Pen(color,dashed ? 1.6f : 2.1f))
            {
                if(dashed) pen.DashStyle=DashStyle.Dash;
                for(int i=1;i<values.Length;i++)
                {
                    if(!Format.Finite(values[i-1]) || !Format.Finite(values[i])) continue;
                    float x1=plot.Left+(float)(dist[i-1]/length)*plot.Width;
                    float x2=plot.Left+(float)(dist[i]/length)*plot.Width;
                    float y1=plot.Bottom-(float)Format.Clamp(values[i-1],0,1)*plot.Height;
                    float y2=plot.Bottom-(float)Format.Clamp(values[i],0,1)*plot.Height;
                    g.DrawLine(pen,x1,y1,x2,y2);
                }
            }
        }
    }
}
