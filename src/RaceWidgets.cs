using System;
using System.Collections.Generic;
using System.Linq;

namespace Arthur.LmuOverlay
{
    public enum PanelKind { Pedals,Standings,LapTimer,Tyres,Fuel,TrackMap,Delta,Braking,PedalTelemetry,PedalWheel,PedalGear }
    public sealed class TrackPoint
    {
        public int Bin;
        public double X,Z;
    }
    public sealed class RaceWidgetState
    {
        public double FuelPerLap=double.NaN,FuelLaps=double.NaN,EstimatedLaps=double.NaN;
        public double FuelNeeded=double.NaN,FuelToAdd=double.NaN,FuelToAddSafe=double.NaN,PredictedLap=double.NaN;
        public int FuelSamples;

        // Virtual Energy (VE) strategy for WEC Hypercar & LMGT3
        public bool HasVirtualEnergy;
        public double VePercent=double.NaN,VePerLap=double.NaN,VeLaps=double.NaN;
        public double VeNeeded=double.NaN,VeToAdd=double.NaN,VeToAddSafe=double.NaN;
        public int VeSamples;
        public int PitStopsRemaining=-1;
        public string StintLimiter="";

        // Tyre wear strategy (per wheel 0=FL, 1=FR, 2=RL, 3=RR)
        public double[] TyreWearPerLap=new[] { double.NaN, double.NaN, double.NaN, double.NaN };
        public int TyreSamples;
        public int WorstTyreIndex=-1;
        public double WorstTyreWearPerLap=double.NaN;
        public double TyreLapsToSafeLimit=double.NaN; // laps remaining until worst tyre reaches 25% rubber
        public double WorstTyreAtFinish=double.NaN;
        public bool TyreChangeRecommended;

        public TrackPoint[] Map=new TrackPoint[0];
        public double MapCoverage;
    }
    // Single writer: the telemetry worker. Published snapshots are never mutated.
    public sealed class RaceWidgets
    {
        const int Bins=720;
        const double SafeTyreCliffPct=25.0; // LMU grip cliff / puncture risk threshold
        const double SafePitMarginLaps=0.5; // +0.5 lap reserve so you never run dry on the final straight
        string session="";
        int lap=-1;
        double lapStart=-1,startFuel,lastFuel,lastElapsed=-1,lastMap=-1;
        double startVe=double.NaN,lastVe=double.NaN;
        readonly double[] startWear=new[] { double.NaN, double.NaN, double.NaN, double.NaN };
        readonly double[] lastWear=new[] { double.NaN, double.NaN, double.NaN, double.NaN };
        bool completeLap,clean,veClean,tyreClean,everSawVe;
        readonly Queue<double> consumption=new Queue<double>();
        readonly Queue<double> veConsumption=new Queue<double>();
        readonly Queue<double>[] tyreConsumption=new[] { new Queue<double>(), new Queue<double>(), new Queue<double>(), new Queue<double>() };
        readonly TrackPoint[] track=new TrackPoint[Bins];
        TrackPoint[] published=new TrackPoint[0];

        static bool AllTyresFinite(TyreReading[] tyres)
        {
            if(tyres==null || tyres.Length<4) return false;
            for(int i=0;i<4;i++) if(tyres[i]==null || !Format.Finite(tyres[i].Remaining)) return false;
            return true;
        }

        public void Apply(Frame f)
        {
            string key=f.SessionKey+"/"+f.PlayerId;
            if(key!=session || (lastElapsed>=0 && f.TelemetryElapsed>=0 && f.TelemetryElapsed<lastElapsed-.2))
            {
                session=key;lap=-1;lapStart=-1;lastElapsed=-1;completeLap=false;clean=false;veClean=false;tyreClean=false;everSawVe=false;
                startVe=lastVe=double.NaN;
                for(int i=0;i<4;i++) { startWear[i]=lastWear[i]=double.NaN; tyreConsumption[i].Clear(); }
                consumption.Clear();veConsumption.Clear();Array.Clear(track,0,track.Length);published=new TrackPoint[0];lastMap=-1;
            }
            var result=new RaceWidgetState();
            if(!f.HasTelemetry || f.Stale)
            { completeLap=false;lap=-1;result.Map=published;result.MapCoverage=published.Length/(double)Bins;f.Widgets=result;return; }
            var player=f.Drivers.FirstOrDefault(d=>d.IsPlayer);
            bool fuelValid=Format.Finite(f.Fuel) && f.Fuel>=0;
            bool veFinite=Format.Finite(f.VirtualEnergy) && f.VirtualEnergy>=0.0 && f.VirtualEnergy<=1.05;
            if(veFinite && f.VirtualEnergy>0.0005) everSawVe=true;
            bool veValid=everSawVe && veFinite;
            bool tyresValid=AllTyresFinite(f.Tyres);

            if(lap<0)
            {
                lap=f.LapNumber;lapStart=f.LapStart;lastFuel=startFuel=f.Fuel;clean=false;
                lastVe=startVe=veValid ? f.VirtualEnergy : double.NaN;veClean=false;
                for(int i=0;i<4;i++) lastWear[i]=startWear[i]=tyresValid ? f.Tyres[i].Remaining : double.NaN;
                tyreClean=false;
            }
            bool boundary=f.LapNumber!=lap || Math.Abs(f.LapStart-lapStart)>.1;
            bool inPitNow=f.InPitLane || (player!=null && player.InPits);
            bool timeGap=lastElapsed>=0 && (f.TelemetryElapsed-lastElapsed>1);
            bool fuelRefilled=lastElapsed>=0 && fuelValid && Format.Finite(lastFuel) && f.Fuel>lastFuel+.15;
            bool interrupted=timeGap || fuelRefilled || f.TrainingReset;
            if(interrupted || inPitNow || !fuelValid) clean=false;

            bool veRefilled=lastElapsed>=0 && veValid && Format.Finite(lastVe) && f.VirtualEnergy>lastVe+.015;
            if(timeGap || veRefilled || f.TrainingReset || inPitNow || !veValid) veClean=false;

            bool tyresChanged=false;
            if(tyresValid)
            {
                for(int i=0;i<4;i++)
                    if(Format.Finite(lastWear[i]) && f.Tyres[i].Remaining>lastWear[i]+.02) tyresChanged=true;
            }
            if(timeGap || tyresChanged || f.TrainingReset || inPitNow || !tyresValid) tyreClean=false;

            if(boundary)
            {
                double used=startFuel-f.Fuel;
                if(completeLap && clean && !interrupted && f.LapNumber==lap+1 && used>.05 && used<200)
                { consumption.Enqueue(used);while(consumption.Count>5) consumption.Dequeue(); }

                if(completeLap && veClean && !timeGap && !veRefilled && !f.TrainingReset && f.LapNumber==lap+1 && veValid && Format.Finite(startVe))
                {
                    double usedVePct=(startVe-f.VirtualEnergy)*100.0;
                    if(usedVePct>0.2 && usedVePct<60.0)
                    { veConsumption.Enqueue(usedVePct);while(veConsumption.Count>5) veConsumption.Dequeue(); }
                }

                if(completeLap && tyreClean && !timeGap && !tyresChanged && !f.TrainingReset && f.LapNumber==lap+1 && tyresValid)
                {
                    bool allReasonable=true;
                    double[] deltas=new double[4];
                    for(int i=0;i<4;i++)
                    {
                        if(!Format.Finite(startWear[i])) { allReasonable=false; break; }
                        deltas[i]=(startWear[i]-f.Tyres[i].Remaining)*100.0;
                        if(deltas[i]<-0.05 || deltas[i]>35.0) { allReasonable=false; break; }
                    }
                    if(allReasonable && (deltas[0]>0.02 || deltas[1]>0.02 || deltas[2]>0.02 || deltas[3]>0.02))
                    {
                        for(int i=0;i<4;i++)
                        {
                            tyreConsumption[i].Enqueue(Math.Max(0.0,deltas[i]));
                            while(tyreConsumption[i].Count>5) tyreConsumption[i].Dequeue();
                        }
                    }
                }

                completeLap=f.LapNumber==lap+1 && (fuelValid || veValid) && f.LapStart>=0 && f.TelemetryElapsed-f.LapStart<=1;
                clean=completeLap && fuelValid && !inPitNow;
                veClean=completeLap && veValid && !inPitNow;
                tyreClean=completeLap && tyresValid && !inPitNow;
                lap=f.LapNumber;lapStart=f.LapStart;startFuel=f.Fuel;
                startVe=veValid ? f.VirtualEnergy : double.NaN;
                for(int i=0;i<4;i++) startWear[i]=tyresValid ? f.Tyres[i].Remaining : double.NaN;
            }
            lastFuel=f.Fuel;
            if(veValid) lastVe=f.VirtualEnergy;
            if(tyresValid) for(int i=0;i<4;i++) lastWear[i]=f.Tyres[i].Remaining;
            lastElapsed=f.TelemetryElapsed;

            bool lapInvalid=f.LapInvalid || (f.Delta!=null && f.Delta.Invalid) || (player!=null && player.CountLapFlag==1);
            bool outLap=player!=null && player.CountLapFlag==0;
            double curLap=f.CurrentLap>=0 ? f.CurrentLap : (player!=null && player.LapStart>=0 && f.Elapsed>=player.LapStart ? f.Elapsed-player.LapStart : -1);
            double deltaForPred=Format.Finite(f.DeltaBest) ? f.DeltaBest : (f.Delta!=null && f.Delta.Values!=null && f.Delta.Values.Length>0 ? f.Delta.Values[0] : double.NaN);
            if(player!=null && player.BestLap>0 && !lapInvalid && !outLap && Format.Finite(deltaForPred) && curLap>1)
            {
                double predicted=player.BestLap+deltaForPred;
                if(predicted>0 && predicted>=curLap) result.PredictedLap=predicted;
            }

            if(player!=null && Format.IsRace(f.Session))
            {
                if(f.MaxLaps>0) result.EstimatedLaps=Math.Max(0,f.MaxLaps-player.Laps);
                else if(f.Remaining>=0 && player.BestLap>0) result.EstimatedLaps=Math.Floor(f.Remaining/player.BestLap)+1;
            }

            result.FuelSamples=consumption.Count;
            if(consumption.Count>0)
            {
                result.FuelPerLap=consumption.Average();
                if(fuelValid) result.FuelLaps=f.Fuel/result.FuelPerLap;
                if(Format.Finite(result.EstimatedLaps))
                {
                    result.FuelNeeded=result.EstimatedLaps*result.FuelPerLap;
                    if(fuelValid)
                    {
                        result.FuelToAdd=Math.Max(0,result.FuelNeeded-f.Fuel);
                        result.FuelToAddSafe=Math.Max(0,(result.EstimatedLaps+SafePitMarginLaps)*result.FuelPerLap-f.Fuel);
                    }
                }
            }

            // Virtual Energy (VE) calculations
            result.HasVirtualEnergy=everSawVe || veConsumption.Count>0;
            result.VePercent=veValid ? Format.Clamp(f.VirtualEnergy*100.0,0.0,100.0) : (result.HasVirtualEnergy && Format.Finite(f.VirtualEnergy) ? Format.Clamp(f.VirtualEnergy*100.0,0.0,100.0) : double.NaN);
            result.VeSamples=veConsumption.Count;
            if(veConsumption.Count>0)
            {
                result.VePerLap=veConsumption.Average();
                if(Format.Finite(result.VePercent) && result.VePerLap>0.05)
                    result.VeLaps=result.VePercent/result.VePerLap;
                if(Format.Finite(result.EstimatedLaps))
                {
                    result.VeNeeded=result.EstimatedLaps*result.VePerLap;
                    if(Format.Finite(result.VePercent))
                    {
                        result.VeToAdd=Math.Max(0,result.VeNeeded-result.VePercent);
                        result.VeToAddSafe=Math.Max(0,(result.EstimatedLaps+SafePitMarginLaps)*result.VePerLap-result.VePercent);
                    }
                }
            }

            // Tyre wear strategy calculations
            result.TyreSamples=tyreConsumption[0].Count;
            if(tyresValid && result.TyreSamples>0)
            {
                int worstIdx=-1;
                double minLapsLeft=double.PositiveInfinity;
                double maxWearRate=-1;
                for(int i=0;i<4;i++)
                {
                    double rate=tyreConsumption[i].Count>0 ? tyreConsumption[i].Average() : double.NaN;
                    result.TyreWearPerLap[i]=rate;
                    if(!Format.Finite(rate) || rate<=0.01) continue;
                    double curPct=Format.Clamp(f.Tyres[i].Remaining*100.0,0.0,100.0);
                    double lapsLeft=Math.Max(0.0,(curPct-SafeTyreCliffPct)/rate);
                    if(lapsLeft<minLapsLeft-0.05 || (Math.Abs(lapsLeft-minLapsLeft)<=0.05 && rate>maxWearRate))
                    {
                        minLapsLeft=lapsLeft;
                        maxWearRate=rate;
                        worstIdx=i;
                    }
                }
                if(worstIdx>=0)
                {
                    result.WorstTyreIndex=worstIdx;
                    result.WorstTyreWearPerLap=result.TyreWearPerLap[worstIdx];
                    result.TyreLapsToSafeLimit=minLapsLeft;
                    if(Format.Finite(result.EstimatedLaps))
                    {
                        double curPct=Format.Clamp(f.Tyres[worstIdx].Remaining*100.0,0.0,100.0);
                        result.WorstTyreAtFinish=Format.Clamp(curPct-result.EstimatedLaps*result.WorstTyreWearPerLap,0.0,100.0);
                        result.TyreChangeRecommended=result.WorstTyreAtFinish<SafeTyreCliffPct;
                    }
                }
            }

            // Combined Pit Stops & Stint Limiter (Fuel vs Virtual Energy vs Tyres)
            if(Format.Finite(result.EstimatedLaps) && result.EstimatedLaps>0)
            {
                int fuelStops=-1,veStops=-1;
                if(Format.Finite(result.FuelToAddSafe))
                {
                    if(result.FuelToAddSafe<=0.05) fuelStops=0;
                    else fuelStops=f.Capacity>1.0 ? (int)Math.Ceiling(result.FuelToAddSafe/f.Capacity) : 1;
                }
                if(result.HasVirtualEnergy && Format.Finite(result.VeToAddSafe))
                {
                    if(result.VeToAddSafe<=0.2) veStops=0;
                    else veStops=(int)Math.Ceiling(result.VeToAddSafe/100.0);
                }
                if(fuelStops>=0 || veStops>=0)
                    result.PitStopsRemaining=Math.Max(Math.Max(0,fuelStops),Math.Max(0,veStops));
            }

            double limLaps=double.PositiveInfinity;
            string limTag="";
            if(Format.Finite(result.FuelLaps) && result.FuelLaps<limLaps) { limLaps=result.FuelLaps; limTag="COMB."; }
            if(result.HasVirtualEnergy && Format.Finite(result.VeLaps) && result.VeLaps<limLaps) { limLaps=result.VeLaps; limTag="VE"; }
            if(Format.Finite(result.TyreLapsToSafeLimit) && result.TyreLapsToSafeLimit<limLaps) { limLaps=result.TyreLapsToSafeLimit; limTag="PNEU"; }
            result.StintLimiter=limTag;

            // Scoring positions from all active classes build a complete real route faster.
            // Separate missing bins keep unknown track segments visibly absent.
            if(f.TelemetryElapsed-lastMap>=.2 || lastMap<0)
            {
                lastMap=f.TelemetryElapsed;
                if(f.TrackLength>0) foreach(var d in f.Drivers)
                {
                    if(d.InPits || d.InGarage || d.FinishStatus>1 || !Format.Finite(d.LapDistance) ||
                        d.LapDistance<0 || d.LapDistance>=f.TrackLength || !Format.Finite(d.WorldX) || !Format.Finite(d.WorldZ) ||
                        (Math.Abs(d.WorldX)<.001 && Math.Abs(d.WorldZ)<.001)) continue;
                    int bin=Math.Min(Bins-1,(int)(d.LapDistance/f.TrackLength*Bins));
                    track[bin]=new TrackPoint { Bin=bin,X=d.WorldX,Z=d.WorldZ };
                }
                published=track.Where(p=>p!=null).ToArray();
            }
            result.Map=published;result.MapCoverage=published.Length/(double)Bins;f.Widgets=result;
        }
    }
}
