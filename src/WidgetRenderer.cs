using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;

namespace Arthur.LmuOverlay
{
    public sealed partial class Painter
    {
        public static Size WidgetSize(PanelKind kind)
        {
            if(kind==PanelKind.Braking) return new Size(96,96);
            if(kind==PanelKind.Delta) return new Size(460,154);
            if(kind==PanelKind.TrackMap) return new Size(340,310);
            if(kind==PanelKind.Tyres) return new Size(420,436);
            if(kind==PanelKind.PedalTelemetry) return new Size(466,PedalsHeight);
            if(kind==PanelKind.PedalWheel) return new Size(200,PedalsHeight);
            if(kind==PanelKind.PedalGear) return new Size(126,PedalsHeight);
            return new Size(320,282);
        }
        void WidgetHeader(Graphics g,string title,int width,string note)
        {
            Box(g,Theme.Accent,14,15,3.5f,17,0);
            Text(g,title,24,8,width-40,28,15.5f,Theme.Text,true,false,StringAlignment.Near,.06f);
            Text(g,note,14,35,width-28,22,11.5f,Theme.Muted);
            Line(g,Alpha(Theme.Grid,195),14,61,width-14,61);
        }
        void Metric(Graphics g,string label,string value,float y,Color color,bool primary=false)
        {
            Text(g,label,16,y,136,32,11,Theme.Muted,true,false,StringAlignment.Near,.05f);
            Text(g,value,149,y,155,32,21.5f,color,true,true,StringAlignment.Far);
            Line(g,Alpha(Theme.Grid,125),16,y+32,304,y+32);
        }
        void HeroMetric(Graphics g,string label,string value,Color color)
        {
            using(var hero=PitGeometry.Chamfer(12,69,296,66,9f,0f))
            {
                g.FillPath(Brush(Alpha(Theme.Surface,210)),hero);
                using(var p=new Pen(Alpha(Theme.Grid,185),1f)) g.DrawPath(p,hero);
            }
            Box(g,color==Theme.Brake ? Theme.Brake : Theme.Accent,12,69,3.5f,66,0);
            Text(g,label,22,71,276,21,10.5f,Theme.Muted,true,false,StringAlignment.Near,.07f);
            Text(g,value,18,91,284,41,33,color,true,true,StringAlignment.Far);
        }
        static string Quantity(double number,string suffix)
        { return Format.Finite(number) && number>=0 ? number.ToString("0.0",Format.Br)+suffix : "—"; }
        public void Widget(Graphics g,PanelKind kind,Frame f,ViewOptions o,bool unlocked)
        {
            if(kind==PanelKind.Delta) { DeltaBar(g,f,o,unlocked);return; }
            if(kind==PanelKind.Braking) { BrakingCard(g,f,o,unlocked);return; }
            if(kind==PanelKind.PedalTelemetry || kind==PanelKind.PedalWheel || kind==PanelKind.PedalGear)
            { PedalModule(g,kind,f,null,0,o,unlocked);return; }
            Prepare(g);var size=WidgetSize(kind);Shell(g,size.Width,size.Height,EffectiveOpacity(o.TableOpacity),unlocked);
            bool live=f.HasTelemetry && !f.Stale;var player=f.Drivers.FirstOrDefault(d=>d.IsPlayer);
            string state=unlocked ? "Arraste / redimensione pelas bordas" : f.Stale ? "Leitura pausada" : !live ? "Aguardando seu carro" : "";
            var w=f.Widgets;
            if(kind==PanelKind.LapTimer)
            {
                bool lapInvalid=live && (f.LapInvalid || (f.Delta!=null && f.Delta.Invalid) || (player!=null && player.CountLapFlag==1));
                bool outLap=live && !lapInvalid && player!=null && player.CountLapFlag==0;
                double curLap=f.CurrentLap>=0 ? f.CurrentLap : (player!=null && player.LapStart>=0 && f.Elapsed>=player.LapStart ? f.Elapsed-player.LapStart : -1);
                string heroLabel=lapInvalid ? "VOLTA ATUAL · INVÁLIDA" : outLap ? "VOLTA DE SAÍDA" : "VOLTA ATUAL";
                Color heroColor=lapInvalid ? Theme.Brake : outLap ? Theme.Fuel : Theme.Text;
                bool hasPred=live && !lapInvalid && !outLap && Format.Finite(w.PredictedLap) && w.PredictedLap>0;
                Color predColor=!hasPred ? Theme.Muted : (player!=null && player.BestLap>0 ? (w.PredictedLap<player.BestLap-.0005 ? Theme.Throttle : w.PredictedLap>player.BestLap+.0005 ? Theme.Brake : Theme.Text) : Theme.Throttle);
                WidgetHeader(g,"LAP TIMER",320,state.Length>0 ? state : (f.PlayerClass.Length>0 ? "Sua volta • "+f.PlayerClass : "Sua volta"));
                HeroMetric(g,heroLabel,live && curLap>=0 ? Format.Lap(curLap) : "—",heroColor);
                Metric(g,"ÚLTIMA",player==null ? "—" : Format.Lap(player.LastLap),140,Theme.Text);
                Metric(g,"MELHOR",player==null ? "—" : Format.Lap(player.BestLap),173,Theme.Text);
                Metric(g,"PREVISTA · EST.",hasPred ? Format.Lap(w.PredictedLap) : "—",206,predColor);
                Metric(g,"VOLTAS FEITAS",player==null ? "—" : player.Laps.ToString(),239,Theme.Text);
            }
            else if(kind==PanelKind.Fuel)
            {
                DrawFuelAndVeCard(g,f,w,live,state);
            }
            else if(kind==PanelKind.Tyres)
            {
                TyresAndDamage(g,f,live,state);
            }
            else if(kind==PanelKind.TrackMap)
            {
                WidgetHeader(g,"MAPA DA PISTA",340,state.Length>0 ? state : w.MapCoverage<.85 ? "Formando o traçado com dados reais" : "Todas as classes ao vivo");
                DrawTrackMap(g,f,live);
            }
        }
        static readonly Color VeColor = ColorTranslator.FromHtml("#1FD8E6");

        void DrawDualMetric(Graphics g,string label,string fuelVal,string veVal,float y,Color fuelCol,Color veCol)
        {
            Text(g,label,14,y,106,32,10.5f,Theme.Muted,true,false,StringAlignment.Near,.04f);
            Text(g,fuelVal,118,y,92,32,17.5f,fuelCol,true,true,StringAlignment.Far);
            Text(g,veVal,214,y,92,32,17.5f,veCol,true,true,StringAlignment.Far);
            Line(g,Alpha(Theme.Grid,125),14,y+32,306,y+32);
        }

        void DrawFuelAndVeCard(Graphics g,Frame f,RaceWidgetState w,bool live,string state)
        {
            bool hasVe=live && w.HasVirtualEnergy;
            int samples=Math.Max(w.FuelSamples,w.VeSamples);
            string note=state.Length>0 ? state : samples==0 ? "Consumo: aguardando voltas completas" : "Média "+samples+" v • margem +0,5 v no pit";
            WidgetHeader(g,hasVe ? "COMBUSTÍVEL · VE" : "COMBUSTÍVEL",320,note);

            if(live && w.PitStopsRemaining>=0)
            {
                string pill=w.PitStopsRemaining==0 ? "SEM PIT" : w.PitStopsRemaining==1 ? "1 PIT" : w.PitStopsRemaining+" PITS";
                Color pillCol=w.PitStopsRemaining==0 ? Theme.Throttle : Theme.Fuel;
                Box(g,Alpha(pillCol,36),234,11,74,21,3);
                using(var pen=new Pen(Alpha(pillCol,190),1f)) g.DrawRectangle(pen,234,11,74,21);
                Text(g,pill,234,11,74,21,10f,pillCol,true,true,StringAlignment.Center);
            }

            if(!hasVe)
            {
                double addShow=Format.Finite(w.FuelToAddSafe) ? w.FuelToAddSafe : w.FuelToAdd;
                HeroMetric(g,"NO TANQUE",live ? Quantity(f.Fuel," L") : "—",Theme.Fuel);
                Metric(g,"MÉDIA / VOLTA",live ? Quantity(w.FuelPerLap," L") : "—",140,Theme.Text);
                Color autoCol=live && Format.Finite(w.FuelLaps) && w.FuelLaps<2.5 ? Theme.Brake : Theme.Text;
                Metric(g,"AUTONOMIA · EST.",live ? Quantity(w.FuelLaps," v") : "—",173,autoCol);
                Metric(g,"ATÉ O FIM · EST.",live ? Quantity(w.FuelNeeded," L") : "—",206,Theme.Text);
                Metric(g,"PIT (+0,5v) · EST.",live ? Quantity(addShow," L") : "—",239,Theme.Fuel);
                return;
            }

            // Dual Hero Box: Tank Liters (left) + Virtual Energy % (right)
            using(var leftHero=PitGeometry.Chamfer(12,69,144,66,8f,0f))
            {
                g.FillPath(Brush(Alpha(Theme.Surface,210)),leftHero);
                using(var p=new Pen(Alpha(Theme.Grid,185),1f)) g.DrawPath(p,leftHero);
            }
            Box(g,Theme.Fuel,12,69,3.5f,66,0);
            Text(g,"TANQUE",21,71,126,20,10f,Theme.Muted,true,false,StringAlignment.Near,.06f);
            Text(g,Quantity(f.Fuel," L"),18,93,134,39,25.5f,Theme.Fuel,true,true,StringAlignment.Far);

            using(var rightHero=PitGeometry.Chamfer(164,69,144,66,8f,0f))
            {
                g.FillPath(Brush(Alpha(Theme.Surface,210)),rightHero);
                using(var p=new Pen(Alpha(Theme.Grid,185),1f)) g.DrawPath(p,rightHero);
            }
            Box(g,VeColor,164,69,3.5f,66,0);
            Text(g,"ENERGIA VE",173,71,126,20,10f,Theme.Muted,true,false,StringAlignment.Near,.06f);
            Text(g,Quantity(w.VePercent,"%"),170,93,134,39,25.5f,VeColor,true,true,StringAlignment.Far);

            bool veLimits=w.StintLimiter=="VE";
            bool fuelLimits=w.StintLimiter=="COMB.";
            Color fuelAutoCol=Format.Finite(w.FuelLaps) && w.FuelLaps<2.5 ? Theme.Brake : (fuelLimits ? Theme.Fuel : Theme.Text);
            Color veAutoCol=Format.Finite(w.VeLaps) && w.VeLaps<2.5 ? Theme.Brake : (veLimits ? VeColor : Theme.Text);
            double fuelPit=Format.Finite(w.FuelToAddSafe) ? w.FuelToAddSafe : w.FuelToAdd;
            double vePit=Format.Finite(w.VeToAddSafe) ? w.VeToAddSafe : w.VeToAdd;

            DrawDualMetric(g,"MÉDIA / V",Quantity(w.FuelPerLap," L"),Quantity(w.VePerLap,"%"),140,Theme.Text,VeColor);
            DrawDualMetric(g,"AUTONOMIA",Quantity(w.FuelLaps," v"),Quantity(w.VeLaps," v"),173,fuelAutoCol,veAutoCol);
            DrawDualMetric(g,"ATÉ O FIM",Quantity(w.FuelNeeded," L"),Format.Finite(w.VeNeeded) ? w.VeNeeded.ToString("0",Format.Br)+"%" : "—",206,Theme.Text,Theme.Text);
            DrawDualMetric(g,"PIT (+0,5v)",Format.Finite(fuelPit) ? "+"+fuelPit.ToString("0.0",Format.Br)+" L" : "—",Format.Finite(vePit) ? "+"+vePit.ToString("0",Format.Br)+"%" : "—",239,Theme.Fuel,VeColor);
        }

        static string ShortClassName(string name)
        {
            string s=(name ?? "").Trim().ToUpperInvariant();
            if(s.Contains("HYPER") || s.Contains("LMH") || s.Contains("LMDH")) return "HYP";
            if(s.Contains("LMP3")) return "LMP3";
            if(s.Contains("LMP2")) return "LMP2";
            if(s.Contains("GT3")) return "GT3";
            if(s.Contains("GTE")) return "GTE";
            return s.Length>5 ? s.Substring(0,5) : s;
        }
        void DrawTrackMap(Graphics g,Frame f,bool live)
        {
            var points=f.Widgets.Map;
            if(points.Length<4)
            {
                Text(g,"AGUARDANDO O TRAÇADO",18,124,304,38,18,Theme.Text,true,false,StringAlignment.Center);
                Text(g,"O mapa se forma enquanto os carros rodam.",18,169,304,48,13,Theme.Muted,false,false,StringAlignment.Center);return;
            }
            double minX=points.Min(p=>p.X),maxX=points.Max(p=>p.X),minZ=points.Min(p=>p.Z),maxZ=points.Max(p=>p.Z);
            double scale=Math.Min(276/Math.Max(1,maxX-minX),178/Math.Max(1,maxZ-minZ));
            // True North-Up: LMU +X = East, +Z = North -> invert Z onto screen Y so tracks match real aerial orientation.
            Func<double,double,PointF> xy=(x,z)=>new PointF((float)(170+(x-(minX+maxX)/2)*scale),(float)(170-(z-(minZ+maxZ)/2)*scale));
            using(var outline=new Pen(Theme.Grid,9))
            using(var road=new Pen(Alpha(Theme.Muted,185),3))
            {
                outline.StartCap=outline.EndCap=road.StartCap=road.EndCap=LineCap.Round;
                for(int i=0;i<points.Length;i++)
                {
                    var a=points[i];var b=points[(i+1)%points.Length];
                    int gap=(b.Bin-a.Bin+720)%720;
                    double dist=Math.Sqrt((a.X-b.X)*(a.X-b.X)+(a.Z-b.Z)*(a.Z-b.Z));
                    if(gap<1 || gap>6 || dist>Math.Max(80,f.TrackLength*.02)) continue;
                    var p=xy(a.X,a.Z);var q=xy(b.X,b.Z);g.DrawLine(outline,p,q);g.DrawLine(road,p,q);
                }
            }
            if(live)
            {
                var ordered=f.Drivers.Where(d=>d.FinishStatus<=1 && !d.InGarage)
                    .OrderBy(d=>d.IsPlayer ? 2 : d.Class==f.PlayerClass ? 1 : 0)
                    .ThenByDescending(d=>d.ClassPosition);
                foreach(var d in ordered)
                {
                    if(!Format.Finite(d.WorldX) || !Format.Finite(d.WorldZ) || (d.WorldX==0 && d.WorldZ==0)) continue;
                    var p=xy(d.WorldX,d.WorldZ);if(p.X<12 || p.X>328 || p.Y<70 || p.Y>268) continue;
                    Color cc=Theme.ClassColor(d.Class);
                    if(d.IsPlayer)
                    {
                        g.FillEllipse(Brush(Alpha(Color.White,55)),p.X-14,p.Y-14,28,28);
                        g.FillEllipse(Brush(cc),p.X-11,p.Y-11,22,22);
                        using(var halo=new Pen(Color.White,2.4f)) g.DrawEllipse(halo,p.X-11,p.Y-11,22,22);
                        Text(g,d.ClassPosition>0 ? d.ClassPosition.ToString() : "?",p.X-14,p.Y-11,28,22,13,Color.FromArgb(11,12,15),true,true,StringAlignment.Center);
                    }
                    else
                    {
                        float r=d.Class==f.PlayerClass ? 9.5f : 8.5f;
                        Color fill=d.InPits ? Alpha(cc,125) : cc;
                        g.FillEllipse(Brush(fill),p.X-r,p.Y-r,r*2,r*2);
                        using(var pen=new Pen(Color.FromArgb(11,12,15),1.3f)) g.DrawEllipse(pen,p.X-r,p.Y-r,r*2,r*2);
                        Text(g,d.ClassPosition>0 ? d.ClassPosition.ToString() : "?",p.X-12,p.Y-9,24,18,10.5f,Color.FromArgb(11,12,15),true,true,StringAlignment.Center);
                    }
                }
            }
            // Dynamic multiclass color legend at the bottom
            var activeClasses=f.Drivers.Select(d=>d.Class).Where(c=>!string.IsNullOrEmpty(c)).Distinct().OrderBy(c=>c==f.PlayerClass ? 0 : 1).Take(4).ToList();
            if(activeClasses.Count==0)
            {
                Text(g,"BRANCO: VOCÊ  •  CORES POR CLASSE",12,278,316,24,10.5f,Theme.Muted,true,false,StringAlignment.Center,.05f);
            }
            else
            {
                int items=activeClasses.Count+1;
                float slot=Math.Min(78f,316f/items);
                float startX=170f-(slot*items)/2f;
                for(int i=0;i<activeClasses.Count;i++)
                {
                    float lx=startX+i*slot;
                    Color cc=Theme.ClassColor(activeClasses[i]);
                    g.FillEllipse(Brush(cc),lx+4,286,8,8);
                    Text(g,ShortClassName(activeClasses[i]),lx+15,278,slot-16,24,10.5f,cc,true,true,StringAlignment.Near);
                }
                float px=startX+activeClasses.Count*slot;
                g.FillEllipse(Brush(Theme.ClassColor(f.PlayerClass)),px+4,286,8,8);
                using(var halo=new Pen(Color.White,1.5f)) g.DrawEllipse(halo,px+3.5f,285.5f,9,9);
                Text(g,"VOCÊ",px+16,278,slot-16,24,10.5f,Color.White,true,true,StringAlignment.Near);
            }
        }
    }
}
