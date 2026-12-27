using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;

namespace Arthur.LmuOverlay
{
    public static class Theme
    {
        // WEC Broadcast / Le Mans Pitwall — Deep Carbon Obsidian + Endurance Amber
        public static readonly Color Background = ColorTranslator.FromHtml("#0B0C0F");
        public static readonly Color Sidebar = ColorTranslator.FromHtml("#0E1015");
        public static readonly Color Surface = ColorTranslator.FromHtml("#14171E");
        public static readonly Color SurfaceRaised = ColorTranslator.FromHtml("#1C202A");
        public static readonly Color Grid = ColorTranslator.FromHtml("#282D38");
        public static readonly Color Text = ColorTranslator.FromHtml("#F4F6F9");
        public static readonly Color Muted = ColorTranslator.FromHtml("#9098A8");
        public static readonly Color Accent = ColorTranslator.FromHtml("#FF7A18");
        public static readonly Color AccentDim = ColorTranslator.FromHtml("#2E1A0C");
        public static readonly Color Throttle = ColorTranslator.FromHtml("#1EE37A");
        public static readonly Color Brake = ColorTranslator.FromHtml("#FF3B4E");
        public static readonly Color Rpm = ColorTranslator.FromHtml("#FF7A18");
        public static readonly Color Fuel = ColorTranslator.FromHtml("#F5B82E");
        public static readonly Color Player = ColorTranslator.FromHtml("#2E1A0B");
        public static readonly Color TyreSoft = ColorTranslator.FromHtml("#D8DDE6");
        public static readonly Color TyreMedium = ColorTranslator.FromHtml("#FFCC00");
        public static readonly Color TyreHard = ColorTranslator.FromHtml("#EE2828");
        public static readonly Color TyreWet = ColorTranslator.FromHtml("#1AA7FF");
        public const string BodyFont = "Segoe UI", DataFont = "Consolas", DisplayFont = "Bahnschrift";
        public static Color ClassColor(string name)
        {
            string s = (name ?? "").ToUpperInvariant();
            if (s.Contains("HYPER") || s.Contains("LMH") || s.Contains("LMDH")) return ColorTranslator.FromHtml("#FF3B4E");
            if (s.Contains("LMP3")) return ColorTranslator.FromHtml("#1FD8E6");
            if (s.Contains("LMP")) return ColorTranslator.FromHtml("#2D9CFF");
            return Accent;
        }
    }
    public sealed class ViewOptions
    {
        public int DeltaReference,DeltaOpacity,DeltaRange=2,DeltaThickness=16,WheelStyle;
        public int BrakingOpacity=20;
        public bool BrakingAutoHideIdle=false,BrakingShowPlayerRing=false;
        public bool PedalsShowTelemetry=true,PedalsShowBars=true,PedalsShowWheel=true,PedalsShowGear=true;
        public bool PedalsShowAbsTrace=true,PedalsCleanExpanded=true;
        public double HistorySeconds=PedalDesign.HistorySeconds, ShiftRpm, SteeringRange, WheelMaximumRotation, CarMaximumRotation;
        public int PedalOpacity=92, TableOpacity=92, SteeringGain=100;
        public bool PulseShift=true;
        public bool OnlyMyClass=false;
    }
    public sealed partial class Painter : IDisposable
    {
        public const int PedalsWidth=760, PedalsHeight=280, TableWidth=800;
        // Dense timing rows with larger data; player's class + TOP 3 of other classes.
        public const int StandingsRowHeight=32;
        // Runtime panels use explicit pixel typography, independent of the
        // panel's aspect ratio. Null keeps the export renderer's DPI scaling.
        public PanelAppearance Appearance;
        readonly Dictionary<string,Font> fonts=new Dictionary<string,Font>();
        readonly Dictionary<int,SolidBrush> brushes=new Dictionary<int,SolidBrush>();
        readonly Dictionary<string,Image> flags=new Dictionary<string,Image>();
        readonly Stream flagStream;
        readonly ZipArchive flagArchive;
        readonly Stream brandStream;
        readonly ZipArchive brandArchive;
        readonly Dictionary<string,Image> brands=new Dictionary<string,Image>();
        readonly Stream tyreStream;
        readonly ZipArchive tyreArchive;
        readonly Dictionary<string,Image> tyreIcons=new Dictionary<string,Image>();
        readonly Bitmap[] wheelArtworks=new Bitmap[WheelStyle.Count];
        public Painter()
        {
            flagStream=Assembly.GetExecutingAssembly().GetManifestResourceStream("Flags.zip");
            if(flagStream!=null) flagArchive=new ZipArchive(flagStream,ZipArchiveMode.Read);
            brandStream=Assembly.GetExecutingAssembly().GetManifestResourceStream("CarLogos.zip");
            if(brandStream!=null) brandArchive=new ZipArchive(brandStream,ZipArchiveMode.Read);
            tyreStream=Assembly.GetExecutingAssembly().GetManifestResourceStream("TyreIcons.zip");
            if(tyreStream!=null) tyreArchive=new ZipArchive(tyreStream,ZipArchiveMode.Read);
        }
        Font Font(float size,bool bold,bool mono)
        {
            string family=mono ? Theme.DataFont : Appearance==null ? Theme.BodyFont : Appearance.FontFamily;
            string key=family+"/"+size.ToString(System.Globalization.CultureInfo.InvariantCulture)+"/"+bold+"/"+mono;
            Font f;
            if(!fonts.TryGetValue(key,out f))
            {
                // Free resizing can visit many fractional sizes. Keep native GDI font handles bounded.
                if(fonts.Count>=256) { foreach(var old in fonts.Values) old.Dispose();fonts.Clear(); }
                f=new Font(family,size,bold ? FontStyle.Bold : FontStyle.Regular,GraphicsUnit.Pixel);fonts.Add(key,f);
            }
            return f;
        }
        SolidBrush Brush(Color c)
        {
            SolidBrush b;
            if(!brushes.TryGetValue(c.ToArgb(),out b)) { b=new SolidBrush(c); brushes.Add(c.ToArgb(),b); }
            return b;
        }
        static Color Alpha(Color c,int alpha) { return Color.FromArgb(Math.Max(0,Math.Min(255,alpha)),c); }
        static GraphicsPath Rounded(float x,float y,float w,float h,float r)
        {
            return PitGeometry.Rounded(x,y,w,h,r);
        }
        void Box(Graphics g,Color c,float x,float y,float w,float h,float radius=0)
        {
            if(!Format.Finite(x) || !Format.Finite(y) || !Format.Finite(w) || !Format.Finite(h) || w<=0 || h<=0) return;
            if(radius<=0) g.FillRectangle(Brush(c),x,y,w,h);
            else using(var p=Rounded(x,y,w,h,Math.Min(radius,Math.Min(w,h)/2))) g.FillPath(Brush(c),p);
        }
        static void DrawSpaced(Graphics g,string text,Font font,Brush brush,RectangleF box,StringFormat sf,float letterSpacingEm)
        {
            if(string.IsNullOrEmpty(text)) return;
            float spacing=Math.Max(0,font.Size*letterSpacingEm),total=0;
            using(var one=new StringFormat(StringFormat.GenericTypographic) { Alignment=StringAlignment.Near,LineAlignment=StringAlignment.Center,Trimming=StringTrimming.None,FormatFlags=StringFormatFlags.NoWrap|StringFormatFlags.MeasureTrailingSpaces })
            {
                for(int i=0;i<text.Length;i++) total+=g.MeasureString(text[i].ToString(),font,int.MaxValue,one).Width;
                if(text.Length>1) total+=spacing*(text.Length-1);
                float x=box.X;
                if(sf.Alignment==StringAlignment.Center) x=box.X+(box.Width-total)/2;
                else if(sf.Alignment==StringAlignment.Far) x=box.Right-total;
                for(int i=0;i<text.Length;i++)
                {
                    string glyph=text[i].ToString();
                    if(text[i]!=' ') g.DrawString(glyph,font,brush,new RectangleF(x,box.Y,Math.Max(1,box.Right-x),box.Height),one);
                    x+=g.MeasureString(glyph,font,int.MaxValue,one).Width+spacing;
                }
            }
        }
        void Text(Graphics g,string text,float x,float y,float w,float h,float size,Color c,bool bold=false,bool mono=false,StringAlignment align=StringAlignment.Near,float letterSpacingEm=0)
        {
            // Keep glyphs proportional under independent width/height resizing; preserve opaque text.
            var state=g.Save();PointF[] points={new PointF(x,y),new PointF(x+w,y+h)};
            float scale;
            using(var transform=g.Transform)
            { var m=transform.Elements;scale=Math.Min((float)Math.Sqrt(m[0]*m[0]+m[1]*m[1]),(float)Math.Sqrt(m[2]*m[2]+m[3]*m[3]));transform.TransformPoints(points); }
            g.ResetTransform();float pixels=(float)Math.Round(size*(Appearance==null ? scale : Appearance.FontPercent/100f)*4)/4;
            var box=new RectangleF(points[0].X,points[0].Y,points[1].X-points[0].X,points[1].Y-points[0].Y);
            // Small cards must not turn a full lap time into an ellipsis or
            // let enlarged glyphs overlap a neighbouring column.
            g.SetClip(box,CombineMode.Intersect);
            using(var sf=new StringFormat { Alignment=align,LineAlignment=StringAlignment.Center,Trimming=StringTrimming.EllipsisCharacter,FormatFlags=StringFormatFlags.NoWrap })
            {
                var font=Font(Math.Max(6,pixels),bold,mono);
                if(Appearance!=null)
                {
                    float fit=Math.Min(1,Math.Max(1,box.Height-2)/font.GetHeight(g));
                    if(mono || letterSpacingEm>0)
                    {
                        float width=letterSpacingEm>0
                            ? g.MeasureString(text,font,int.MaxValue,StringFormat.GenericTypographic).Width+Math.Max(0,text.Length-1)*font.Size*letterSpacingEm
                            : g.MeasureString(text,font,int.MaxValue,sf).Width*1.04f;
                        fit=Math.Min(fit,Math.Max(1,box.Width-2)/Math.Max(1,width));
                    }
                    if(fit<1) font=Font(Math.Max(4,(float)Math.Floor(font.Size*fit*4)/4),bold,mono);
                }
                var shadow=box;shadow.Offset(Math.Max(1f,scale),Math.Max(1f,scale));
                var shadowBrush=Brush(Color.FromArgb(210,0,0,0));
                if(letterSpacingEm>0) DrawSpaced(g,text,font,shadowBrush,shadow,sf,letterSpacingEm);
                else g.DrawString(text,font,shadowBrush,shadow,sf);
                if(letterSpacingEm>0) DrawSpaced(g,text,font,Brush(c),box,sf,letterSpacingEm);
                else g.DrawString(text,font,Brush(c),box,sf);
            }
            g.Restore(state);
        }
        void Line(Graphics g,Color c,float x1,float y1,float x2,float y2,float width=1)
        { using(var p=new Pen(c,width)) { p.StartCap=p.EndCap=LineCap.Round; g.DrawLine(p,x1,y1,x2,y2); } }
        void Prepare(Graphics g)
        {
            if(brushes.Count>=256) { foreach(var old in brushes.Values) old.Dispose(); brushes.Clear(); }
            g.SmoothingMode=SmoothingMode.AntiAlias; g.TextRenderingHint=TextRenderingHint.AntiAliasGridFit;
        }
        int EffectiveOpacity(int fallback)
        { return Appearance!=null && Appearance.Opacity>=0 ? Appearance.Opacity : fallback; }
        void Shell(Graphics g,int w,int h,int opacity,bool unlocked)
        {
            Shell(g,w,h,opacity,unlocked,Theme.Accent);
        }
        void Shell(Graphics g,int w,int h,int opacity,bool unlocked,Color topAccent)
        {
            int a=(int)(255*opacity/100.0);
            using(var path=PitGeometry.Chamfer(.5f,.5f,w-1,h-1,14f,6f))
            {
                g.FillPath(Brush(Alpha(Theme.Background,a)),path);
                var st=g.Save();
                g.SetClip(path,CombineMode.Intersect);
                // Subtle top pitwall gloss sheen + solid WEC broadcast top accent bar
                float sheenH=Math.Min(56,h);
                if(sheenH>=2f)
                {
                    using(var sheen=new LinearGradientBrush(new PointF(0,0),new PointF(0,sheenH),Alpha(Color.White,(int)(12*opacity/100.0)),Color.Transparent))
                        g.FillRectangle(sheen,0,0,w,sheenH);
                }
                g.FillRectangle(Brush(Alpha(unlocked ? Theme.Accent : topAccent,Math.Min(255,Math.Max(180,a)))),0,0,w-14,2.5f);
                g.Restore(st);
                using(var p=new Pen(unlocked ? Theme.Accent : Alpha(Theme.Grid,210),unlocked ? 2f : 1f))
                    g.DrawPath(p,path);
            }
            if(unlocked) for(int i=0;i<3;i++) Line(g,Theme.Accent,w-7-i*5,h-6,w-6,h-7-i*5,2);
        }
        public static int TableHeight(Frame f) { return TableHeight(f,false); }
        public static int TableHeight(Frame f,bool onlyOwn)
        {
            var groups=RaceView.Build(f,onlyOwn);
            if(groups.Count==0) return 180;
            int h=118+groups[0].Drivers.Count*StandingsRowHeight;
            for(int i=1;i<groups.Count;i++) h+=8+24+groups[i].Drivers.Count*StandingsRowHeight;
            return h;
        }
        Image Flag(string code)
        {
            if(string.IsNullOrEmpty(code) || flagArchive==null) return null;
            Image img;
            if(flags.TryGetValue(code,out img)) return img;
            var entry=flagArchive.GetEntry(code+".png");
            if(entry!=null) using(var stream=entry.Open()) using(var original=Image.FromStream(stream)) img=new Bitmap(original);
            flags[code]=img; return img;
        }
        void CarLogo(Graphics g,Driver driver,float x,float y)
        {
            string make=CarIdentity.Make(driver);Image logo=null;
            if(make.Length>0 && brandArchive!=null && !brands.TryGetValue(make,out logo))
            {
                var entry=brandArchive.GetEntry(make+".png");
                if(entry!=null) using(var stream=entry.Open()) using(var original=Image.FromStream(stream)) logo=new Bitmap(original);
                brands[make]=logo;
            }
            if(logo!=null)
            {
                var state=g.Save();PointF[] pts={new PointF(x,y),new PointF(x+24,y+24)};
                using(var m=g.Transform) m.TransformPoints(pts);g.ResetTransform();
                g.InterpolationMode=InterpolationMode.HighQualityBicubic;
                float size=Math.Min(pts[1].X-pts[0].X,pts[1].Y-pts[0].Y);
                float scale=size/Math.Max(logo.Width,logo.Height),w=logo.Width*scale,h=logo.Height*scale;
                g.DrawImage(logo,pts[0].X+(pts[1].X-pts[0].X-w)/2,pts[0].Y+(pts[1].Y-pts[0].Y-h)/2,w,h);g.Restore(state);
            }
            else
            {
                using(var pen=new Pen(Theme.Muted,1.2f)) { g.DrawRectangle(pen,x+3,y+9,18,8);g.DrawLines(pen,new[]{new PointF(x+6,y+9),new PointF(x+9,y+5),new PointF(x+15,y+5),new PointF(x+19,y+9)}); }
            }
        }
        static Color TyreColor(string code)
        { return code=="S" ? ColorTranslator.FromHtml("#EEF1F6") : code=="M" ? Theme.TyreMedium : code=="H" ? Theme.TyreHard : code=="W" ? Theme.TyreWet : Theme.Muted; }
        Image TyreIcon(string code)
        {
            if(string.IsNullOrEmpty(code) || tyreArchive==null) return null;
            Image img;
            if(tyreIcons.TryGetValue(code,out img)) return img;
            var entry=tyreArchive.GetEntry(code+".png");
            if(entry!=null) using(var stream=entry.Open()) using(var original=Image.FromStream(stream)) img=new Bitmap(original);
            tyreIcons[code]=img; return img;
        }
        void TyreBadge(Graphics g,string code,float x,float y,float size)
        {
            var icon=TyreIcon(code);
            if(icon!=null)
            {
                var state=g.Save();PointF[] pts={new PointF(x,y),new PointF(x+size,y+size)};
                using(var m=g.Transform) m.TransformPoints(pts);g.ResetTransform();
                g.InterpolationMode=InterpolationMode.HighQualityBicubic;
                float side=Math.Min(pts[1].X-pts[0].X,pts[1].Y-pts[0].Y);
                g.DrawImage(icon,pts[0].X+(pts[1].X-pts[0].X-side)/2,pts[0].Y+(pts[1].Y-pts[0].Y-side)/2,side,side);
                g.Restore(state);
                return;
            }
            Color color=TyreColor(code);
            using(var pen=new Pen(color,2f)) g.DrawEllipse(pen,x+1,y+1,size-2,size-2);
            Text(g,code,x,y,size,size,11.5f,color,true,true,StringAlignment.Center);
        }
        void Tyre(Graphics g,Driver driver,float x,float y)
        {
            string front=TyreCompound.Code(driver.TyreFront),rear=TyreCompound.Code(driver.TyreRear);
            if(front=="?" && rear=="?") { Text(g,"—",x,y,54,26,14,Theme.Muted,true,true,StringAlignment.Center); return; }
            if(front==rear || rear=="?") { TyreBadge(g,front,x+13.5f,y-0.5f,27); return; }
            if(front=="?") { TyreBadge(g,rear,x+13.5f,y-0.5f,27); return; }
            // Mixed compounds: left = front, right = rear.
            TyreBadge(g,front,x+1f,y+0.5f,25); TyreBadge(g,rear,x+28f,y+0.5f,25);
        }
        string DriverName(Graphics g,Driver d)
        {
            string name=d.Name.Length>0 ? d.Name : "Piloto sem nome";
            float width=178,pixels=19f;
            if(Appearance!=null) { using(var matrix=g.Transform) width*=Math.Abs(matrix.Elements[0]);pixels*=Appearance.FontPercent/100f; }
            Font font=Font(pixels,true,false);
            if(g.MeasureString(name,font).Width<=width) return name;
            int space=name.IndexOf(' ');
            if(space>0 && space<name.Length-1) { name=name.Substring(0,1)+". "+name.Substring(space+1);if(g.MeasureString(name,font).Width<=width) return name; }
            int[] starts=System.Globalization.StringInfo.ParseCombiningCharacters(name);
            for(int n=starts.Length-1;n>0;n--)
            {
                string shortened=name.Substring(0,starts[n])+"…";
                if(g.MeasureString(shortened,font).Width<=width) return shortened;
            }
            return "…";
        }
        public void Standings(Graphics g,Frame f,ViewOptions o,bool unlocked)
        {
            Prepare(g);bool onlyOwn=o!=null && o.OnlyMyClass;
            int height=TableHeight(f,onlyOwn);
            var groups=RaceView.Build(f,onlyOwn);var best=RaceView.Best(f,true);
            Color classAccent=groups.Count>0 ? Theme.ClassColor(groups[0].Name) : Theme.Accent;
            Shell(g,TableWidth,height,EffectiveOpacity(o.TableOpacity),unlocked,classAccent);

            // Top WEC Broadcast Timing Tower Header + Weather/Track Condition
            string condition=Format.TrackCondition(f);
            bool hasWeather=condition.Length>0;
            Box(g,Theme.Accent,14,11,3.5f,22,0);
            Text(g,f.Track.Length>0 ? f.Track.ToUpper(Format.Br) : "LE MANS ULTIMATE",24,7,hasWeather ? 268 : 422,28,18.5f,Theme.Text,true,false,StringAlignment.Near,.03f);
            if(hasWeather)
            {
                bool wet=Format.IsWetTrack(f);
                Color wc=wet ? Theme.TyreWet : Theme.Fuel;
                Box(g,Alpha(wc,26),298,10,148,22,2);
                using(var pen=new Pen(Alpha(wc,120),1f)) g.DrawRectangle(pen,298,10,148,22);
                g.FillEllipse(Brush(wc),306,17.5f,7,7);
                Text(g,condition,317,10,126,22,10.5f,wet ? ColorTranslator.FromHtml("#7DD3FF") : Theme.Text,true,true,StringAlignment.Center);
            }
            Box(g,Alpha(Theme.SurfaceRaised,225),454,10,140,22,2);
            using(var pen=new Pen(Alpha(Theme.Grid,200),1f)) g.DrawRectangle(pen,454,10,140,22);
            Text(g,Format.Session(f.Session).ToUpper(Format.Br),460,10,128,22,10.5f,Theme.Accent,true,false,StringAlignment.Center,.065f);
            Text(g,f.Connected ? Format.Clock(f.Remaining) : "—",602,5,182,30,24.5f,Theme.Text,true,true,StringAlignment.Far);

            // Best Lap & Live Status Sub-strip
            Text(g,"MELHOR",14,36,64,22,10,Theme.Muted,true,false,StringAlignment.Near,.08f);
            Text(g,best==null ? "—" : Format.Lap(best.BestLap),80,33,138,27,18.5f,Theme.Text,true,true);
            Text(g,best==null ? "Aguardando a primeira volta" : "P"+best.ClassPosition+"  "+best.Name,224,36,412,22,13.5f,Theme.Muted);
            bool onAir=f.HasTelemetry && !f.Stale;
            Color badgeColor=unlocked ? Theme.Accent : onAir ? Theme.Throttle : Theme.Muted;
            Box(g,Alpha(badgeColor,24),644,38,140,19,2);
            using(var pen=new Pen(Alpha(badgeColor,120),1f)) g.DrawRectangle(pen,644,38,140,19);
            if(onAir && !unlocked) g.FillEllipse(Brush(Theme.Throttle),652,44.5f,6,6);
            Text(g,unlocked ? "POSICIONAR" : f.Stale ? "PAUSADO" : onAir ? "AO VIVO" : "AGUARDANDO",656,38,124,19,9.5f,badgeColor,true,false,StringAlignment.Center,.06f);

            if(groups.Count==0)
            {
                Text(g,"AGUARDANDO SUA CLASSE",16,88,768,33,21,Theme.Text,true);
                Text(g,"Entre na pista para identificar seu carro.",16,125,768,26,15,Theme.Muted);return;
            }
            var first=groups[0];Color ccFirst=Theme.ClassColor(first.Name);
            Box(g,Alpha(Theme.SurfaceRaised,225),10,63,780,25,2);
            Box(g,ccFirst,10,63,5,25,0);
            Box(g,Alpha(ccFirst,38),15,63,155,25,0);
            Text(g,first.Name.ToUpper(Format.Br),24,62,190,27,15,ccFirst,true,false,StringAlignment.Near,.05f);
            Text(g,first.Total+" PILOTOS",224,62,210,27,11.5f,Theme.Muted,true,false,StringAlignment.Near,.04f);
            Text(g,"SUA CLASSE",580,62,200,27,11,Theme.Muted,true,false,StringAlignment.Far,.07f);

            string[] headers={"POS","+/−","PILOTO / CARRO","ÚLTIMA","MELHOR","PNEU","DELTA","PEN.","BOX"};
            float[] hx={12,52,122,304,404,506,566,672,736};float[] hw={38,36,178,94,94,54,100,58,48};
            for(int i=0;i<headers.Length;i++)
            {
                var align=i==5 ? StringAlignment.Center : i>=3 ? StringAlignment.Far : StringAlignment.Near;
                Text(g,headers[i],hx[i],90,hw[i],21,10.5f,Theme.Muted,true,false,align,.06f);
            }
            Line(g,Alpha(Theme.Grid,180),10,111,790,111,1f);

            float y=112;
            for(int gi=0;gi<groups.Count;gi++)
            {
                var group=groups[gi];Color cc=Theme.ClassColor(group.Name);
                if(gi>0)
                {
                    y+=8;
                    Box(g,Alpha(Theme.SurfaceRaised,225),10,y,780,24,2);
                    Box(g,cc,10,y,5,24,0);
                    Box(g,Alpha(cc,34),15,y,145,24,0);
                    Text(g,group.Name.ToUpper(Format.Br),24,y,190,24,13.5f,cc,true,false,StringAlignment.Near,.05f);
                    Text(g,"TOP "+group.Drivers.Count+" DE "+group.Total,224,y,210,24,11,Theme.Muted,true,false,StringAlignment.Near,.04f);
                    Text(g,"OUTRA CLASSE",580,y,200,24,10,Theme.Muted,true,false,StringAlignment.Far,.07f);
                    y+=24;
                }
                int previous=0,row=0;
                foreach(var d in group.Drivers)
                {
                    if(previous>0 && d.ClassPosition>previous+1) Line(g,Alpha(cc,150),10,y,790,y,1.2f);
                    if(d.IsPlayer)
                    {
                        Box(g,Alpha(Theme.Player,245),10,y,780,StandingsRowHeight,0);
                        Box(g,Theme.Accent,10,y,4,StandingsRowHeight,0);
                        Line(g,Alpha(Theme.Accent,130),10,y,790,y,1f);
                        Line(g,Alpha(Theme.Accent,130),10,y+StandingsRowHeight-1,790,y+StandingsRowHeight-1,1f);
                    }
                    else if(row%2==0) Box(g,Alpha(Theme.Surface,150),10,y,780,StandingsRowHeight,0);
                    Text(g,d.ClassPosition>0 ? d.ClassPosition.ToString() : "—",14,y,38,StandingsRowHeight,20f,d.IsPlayer ? Theme.Accent : d.ClassPosition==1 ? cc : Theme.Text,true,true);
                    string posDelta=!d.PositionChange.HasValue ? "—" : d.PositionChange.Value>0 ? "▲"+d.PositionChange.Value : d.PositionChange.Value<0 ? "▼"+Math.Abs(d.PositionChange.Value) : "0";
                    Color dc=!d.PositionChange.HasValue || d.PositionChange.Value==0 ? Theme.Muted : d.PositionChange.Value>0 ? Theme.Throttle : Theme.Brake;
                    Text(g,posDelta,52,y,38,StandingsRowHeight,15f,dc,true);
                    CarLogo(g,d,92,y+4);
                    Text(g,DriverName(g,d),122,y,178,StandingsRowHeight,19f,Theme.Text,true);
                    Text(g,Format.Lap(d.LastLap),304,y,94,StandingsRowHeight,17.5f,Theme.Text,true,true,StringAlignment.Far);
                    Text(g,Format.Lap(d.BestLap),404,y,94,StandingsRowHeight,17.5f,Theme.Text,true,true,StringAlignment.Far);
                    Tyre(g,d,506,y+3);
                    string deltaText=Format.ClassDelta(f,group,d);
                    Color deltaColor=deltaText=="LÍDER" ? cc : deltaText.StartsWith("−") ? Theme.Throttle : Theme.Text;
                    Text(g,deltaText,566,y,100,StandingsRowHeight,18.5f,deltaColor,true,true,StringAlignment.Far);
                    Text(g,Format.Penalty(d),672,y,58,StandingsRowHeight,15f,d.Penalties>0 ? Theme.Fuel : Theme.Muted,true,true,StringAlignment.Far);
                    Text(g,d.InPits ? "BOX" : d.PitStops.ToString(),736,y,48,StandingsRowHeight,16.5f,d.InPits ? Theme.Fuel : Theme.Text,true,true,StringAlignment.Far);
                    y+=StandingsRowHeight;previous=d.ClassPosition;row++;
                }
            }
        }
        void Trace(Graphics g,PlotWindow plot,bool brake,float x,float y,float w,float h)
        {
            var data=plot.Samples;
            if(data.Count<2) return;
            float topPad=8f,bottomPad=4f,innerH=Math.Max(10f,h-topPad-bottomPad),bottomY=y+h-bottomPad;
            var pts=new PointF[data.Count];
            for(int i=0;i<pts.Length;i++) pts[i]=new PointF(x+(float)plot.X(data[i].Time)*w,bottomY-(float)(brake ? data[i].Brake : data[i].Throttle)*innerH);
            Color c=brake ? Theme.Brake : Theme.Throttle;
            // Subtle broadcast telemetry area fill beneath the curve
            if(h>=2f)
            {
                using(var fillPath=new GraphicsPath())
                {
                    fillPath.AddLines(pts);
                    fillPath.AddLine(pts[pts.Length-1].X,bottomY,pts[0].X,bottomY);
                    fillPath.CloseFigure();
                    using(var area=new LinearGradientBrush(new PointF(x,y),new PointF(x,bottomY),Alpha(c,46),Alpha(c,4)))
                        g.FillPath(area,fillPath);
                }
            }
            using(var p=new Pen(c,2.6f)) { p.LineJoin=LineJoin.Round; p.StartCap=p.EndCap=LineCap.Round; g.DrawLines(p,pts); }
        }
        // Progressive yellow ABS / wheel-lockup telemetry trace:
        // - LMP2 / Hypercar / GTE (no ABS): rises progressively 0..100% with real braking wheel lockup.
        // - GT3 (with ABS): follows actual brake height when mABSActive fires (instead of slamming to 100%),
        //   plus progressive lockup whenever tyres slip heavily. Red brake line stays 100% intact.
        void TraceAbs(Graphics g,PlotWindow plot,float x,float y,float w,float h,bool fillPass)
        {
            var data=plot.Samples;
            int n=data.Count;
            if(n<2) return;
            float topPad=8f,bottomPad=4f,innerH=Math.Max(10f,h-topPad-bottomPad),bottomY=y+h-bottomPad;
            Color absYellow=ColorTranslator.FromHtml("#FFD426");

            // Bridge tiny <60ms ABS valve chatter gaps so ABS modulation reads cleanly.
            var effAbs=new bool[n];
            for(int i=0;i<n;i++) effAbs[i]=data[i].AbsActive;
            int lastTrue=-1;
            for(int i=0;i<n;i++)
            {
                if(effAbs[i])
                {
                    if(lastTrue>=0 && i-lastTrue>1 && data[i].Time-data[lastTrue].Time<=0.06)
                        for(int k=lastTrue+1;k<i;k++) effAbs[k]=true;
                    lastTrue=i;
                }
            }

            var vals=new double[n];
            var nudge=new bool[n];
            bool any=false;
            for(int i=0;i<n;i++)
            {
                double lk=Format.Clamp(data[i].BrakeLock,0,1);
                if(effAbs[i])
                {
                    double brk=Format.Clamp(data[i].Brake,0.08,1.0);
                    vals[i]=Math.Max(lk,brk);
                    nudge[i]=vals[i]<=brk+0.02;
                }
                else
                {
                    vals[i]=lk;
                }
                if(vals[i]>0.005) any=true;
            }
            if(!any) return;

            if(fillPass && h<2f) return;

            Pen pen=null;
            try
            {
                if(!fillPass)
                {
                    pen=new Pen(Alpha(absYellow,235),3.2f);
                    pen.LineJoin=LineJoin.Round;
                    pen.StartCap=pen.EndCap=LineCap.Round;
                }
                int i=0;
                while(i<n)
                {
                    if(vals[i]<=0.005) { i++; continue; }
                    int start=i;
                    while(i<n && vals[i]>0.005) i++;
                    int end=i-1;

                    var pts=new List<PointF>(end-start+4);
                    float startX=x+(float)plot.X(data[start].Time)*w;
                    float anchorStartX=start>0 ? x+(float)plot.X(data[start-1].Time)*w : startX;
                    if(fillPass || start>0)
                        pts.Add(new PointF(anchorStartX,bottomY));

                    for(int k=start;k<=end;k++)
                    {
                        float px=x+(float)plot.X(data[k].Time)*w;
                        float py=bottomY-(float)vals[k]*innerH;
                        if(nudge[k]) py=Math.Max(y+2.5f,py-2.6f);
                        pts.Add(new PointF(px,py));
                    }

                    float endX=x+(float)plot.X(data[end].Time)*w;
                    float anchorEndX=end+1<n ? x+(float)plot.X(data[end+1].Time)*w : endX;
                    if(anchorEndX-endX<1.5f && end==start)
                    {
                        var peak=pts[pts.Count-1];
                        pts.Add(new PointF(peak.X+2.5f,peak.Y));
                        anchorEndX=peak.X+2.5f;
                    }
                    if(fillPass || end+1<n)
                        pts.Add(new PointF(anchorEndX,bottomY));

                    if(pts.Count<2) continue;
                    var arr=pts.ToArray();
                    if(fillPass)
                    {
                        using(var fillPath=new GraphicsPath())
                        {
                            fillPath.AddLines(arr);
                            fillPath.CloseFigure();
                            using(var area=new LinearGradientBrush(new PointF(x,y),new PointF(x,bottomY),Alpha(absYellow,54),Alpha(absYellow,6)))
                                g.FillPath(area,fillPath);
                        }
                    }
                    else
                    {
                        g.DrawLines(pen,arr);
                    }
                }
            }
            finally { if(pen!=null) pen.Dispose(); }
        }
        void Wheel(Graphics g,double angle,float cx=571,float cy=153,int style=0,float diameter=160)
        {
            var bmp=GetWheelBitmap(style);
            var state=g.Save();float sx,sy;
            using(var matrix=g.Transform) { var m=matrix.Elements;sx=Math.Abs(m[0]);sy=Math.Abs(m[3]); }
            g.TranslateTransform(cx,cy);float uniform=Math.Min(sx,sy);
            if(sx>0 && sy>0) g.ScaleTransform(uniform/sx,uniform/sy);
            if(Format.Finite(angle)) g.RotateTransform((float)angle);
            g.InterpolationMode=InterpolationMode.HighQualityBicubic;
            float half=diameter/2f;
            g.DrawImage(bmp,-half,-half,diameter,diameter);g.Restore(state);
        }
        void RenderWheelArtwork(Graphics g)
        {
            var state=g.Save();float sx,sy;
            using(var matrix=g.Transform) { var m=matrix.Elements;sx=Math.Abs(m[0]);sy=Math.Abs(m[3]); }
            g.TranslateTransform(571,153);
            float uniform=Math.Min(sx,sy);if(sx>0 && sy>0) g.ScaleTransform(uniform/sx,uniform/sy);
            g.ScaleTransform(.54f,.54f);
            Color rubber=Color.FromArgb(18,24,29),carbon=Color.FromArgb(38,46,52),edge=Color.FromArgb(90,109,120);
            Color metal=Color.FromArgb(66,82,93),red=Color.FromArgb(225,43,58),dark=Color.FromArgb(9,14,18);
            // Open grips and carbon plate follow the user's wheel; the center has no emblem.
            for(int side=-1;side<=1;side+=2)
            {
                var gripState=g.Save();g.ScaleTransform(side,1);
                using(var grip=new GraphicsPath())
                {
                    grip.AddBezier(60,-61,87,-64,109,-41,108,-11);
                    grip.AddBezier(108,-11,111,20,107,47,99,60);
                    grip.AddBezier(99,60,88,63,73,57,76,42);
                    grip.AddBezier(76,42,79,25,85,6,83,-14);
                    grip.AddBezier(83,-14,82,-32,72,-40,58,-39);
                    grip.CloseFigure();g.FillPath(Brush(rubber),grip);
                    using(var pen=new Pen(edge,1.5f)) g.DrawPath(pen,grip);
                }
                using(var cap=new GraphicsPath())
                {
                    cap.AddBezier(61,-61,80,-62,96,-53,102,-38);
                    cap.AddLine(102,-38,84,-30);cap.AddBezier(84,-30,80,-39,69,-40,58,-39);
                    cap.CloseFigure();g.FillPath(Brush(metal),cap);
                }
                // Small perforations stay quiet at the overlay's default scale.
                for(int row=0;row<8;row++) for(int col=0;col<2;col++)
                    g.FillEllipse(Brush(dark),92+col*6,-22+row*8,2.5f,3);
                Line(g,metal,82,26,56,24,7);Line(g,metal,81,51,51,46,6);
                Line(g,edge,103,-18,104,24,1);
                g.Restore(gripState);
            }
            using(var plate=new GraphicsPath())
            {
                plate.AddPolygon(new PointF[] {new PointF(-58,-61),new PointF(58,-61),new PointF(64,-46),new PointF(53,-24),new PointF(61,18),new PointF(51,57),new PointF(15,61),new PointF(4,65),new PointF(-16,61),new PointF(-53,57),new PointF(-62,20),new PointF(-53,-24),new PointF(-64,-46)});
                g.FillPath(Brush(carbon),plate);
                using(var texture=new HatchBrush(HatchStyle.ForwardDiagonal,Color.FromArgb(45,67,79,86),Color.Transparent)) g.FillPath(texture,plate);
                using(var pen=new Pen(edge,1.5f)) g.DrawPath(pen,plate);
            }
            // Unlit hardware arc, D-pad and four geometric face buttons.
            using(var pen=new Pen(dark,7)) g.DrawArc(pen,-20,-42,40,18,195,150);
            using(var pen=new Pen(metal,2)) g.DrawArc(pen,-19,-43,38,18,198,144);
            g.FillEllipse(Brush(dark),-53,-43,34,34);g.FillEllipse(Brush(metal),-49,-39,26,26);
            Box(g,rubber,-40,-39,8,26,1);Box(g,rubber,-49,-30,26,8,1);
            Box(g,dark,23,-45,29,36,8);
            using(var pen=new Pen(Theme.Muted,1.6f))
            {
                g.DrawPolygon(pen,new PointF[] {new PointF(37,-40),new PointF(33,-34),new PointF(41,-34)});
                g.DrawRectangle(pen,27,-29,6,6);g.DrawEllipse(pen,42,-29,6,6);
                g.DrawLine(pen,34,-21,40,-15);g.DrawLine(pen,40,-21,34,-15);
            }
            for(int side=-1;side<=1;side+=2)
            {
                g.FillEllipse(Brush(edge),side*34-9,-4,18,18);
                g.FillEllipse(Brush(red),side*34-7,-2,14,14);
                g.FillEllipse(Brush(edge),side*45-7,16,14,14);
                g.FillEllipse(Brush(rubber),side*45-5,18,10,10);
                foreach(int y in new int[] {-52,9,48})
                {
                    g.FillEllipse(Brush(dark),side*17-3,y-3,6,6);
                    Line(g,metal,side*17-1,y,side*17+1,y,1);
                }
            }
            g.FillEllipse(Brush(dark),-45,24,29,29);
            Line(g,metal,-44,38,-17,38,1.5f);
            Line(g,Theme.Muted,-33,31,-27,31,1.5f);Line(g,Theme.Muted,-30,28,-30,34,1.5f);
            Line(g,Theme.Muted,-33,44,-27,44,1.5f);
            g.FillEllipse(Brush(dark),8,19,37,37);g.FillEllipse(Brush(red),10,21,33,33);
            g.FillEllipse(Brush(rubber),16,27,21,21);Line(g,Theme.Muted,25,35,28,35,2);
            Box(g,dark,-10,33,13,26,2);Line(g,metal,-7,40,0,40,2);Line(g,metal,-7,49,0,49,2);
            g.Restore(state);
        }
        public void Dispose()
        {
            foreach(var w in wheelArtworks) if(w!=null) w.Dispose();
            foreach(var f in fonts.Values) f.Dispose(); foreach(var b in brushes.Values) b.Dispose();
            foreach(var f in flags.Values) if(f!=null) f.Dispose();
            if(flagArchive!=null) flagArchive.Dispose(); if(flagStream!=null) flagStream.Dispose();
            foreach(var b in brands.Values) if(b!=null) b.Dispose();
            if(brandArchive!=null) brandArchive.Dispose();if(brandStream!=null) brandStream.Dispose();
            foreach(var t in tyreIcons.Values) if(t!=null) t.Dispose();
            if(tyreArchive!=null) tyreArchive.Dispose();if(tyreStream!=null) tyreStream.Dispose();
        }
    }
}
