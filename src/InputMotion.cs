using System;
using System.Collections.Generic;

namespace Arthur.LmuOverlay
{
    public sealed class PlotWindow
    {
        public double Start,Seconds,Head;
        public bool Filling;
        public List<InputSample> Samples;
        public double X(double time) { return Format.Clamp((time-Start)/Seconds,0,1); }
    }
    public struct InputSample { public double Time,Throttle,Brake,BrakeLock; public bool AbsActive; }
    public sealed class InputHistory
    {
        readonly object gate=new object();
        readonly InputSample[] samples=new InputSample[4096];
        int cursor,count;
        double origin=double.NaN;
        public void Clear() { lock(gate) { cursor=count=0;origin=double.NaN; } }
        public void Add(double time,double throttle,double brake) { Add(time,throttle,brake,false,0); }
        public void Add(double time,double throttle,double brake,bool absActive) { Add(time,throttle,brake,absActive,0); }
        public void Add(double time,double throttle,double brake,bool absActive,double brakeLock)
        {
            lock(gate)
            {
                if(double.IsNaN(origin)) origin=time;
                samples[cursor]=new InputSample { Time=time,Throttle=throttle,Brake=brake,AbsActive=absActive,BrakeLock=Format.Clamp(brakeLock,0,1) };
                cursor=(cursor+1)%samples.Length;count=Math.Min(count+1,samples.Length);
            }
        }
        public List<InputSample> Window(double now,double seconds) { return Plot(now,seconds).Samples; }
        public PlotWindow Plot(double now,double seconds)
        {
            lock(gate)
            {
                seconds=Math.Max(.1,seconds);
                var p=new PlotWindow { Start=double.IsNaN(origin) ? now : Math.Max(origin,now-seconds),Seconds=seconds,
                    Filling=double.IsNaN(origin) || now-origin<seconds,Samples=new List<InputSample>() };
                for(int i=0;i<count;i++)
                {
                    var s=samples[(cursor-count+i+samples.Length)%samples.Length];
                    if(s.Time>=p.Start && s.Time<=now) p.Samples.Add(s);
                }
                p.Head=p.Samples.Count==0 ? 0 : p.X(p.Samples[p.Samples.Count-1].Time);
                return p;
            }
        }
    }
    public sealed class InputCapture
    {
        public readonly InputHistory History=new InputHistory();
        string key="";
        double elapsed=-1,missingSince=-1;
        uint eventId;
        double throttle,brake,brakeLock,steering;
        bool absActive,hasSample;
        double radiusFront=0.33,radiusRear=0.34;
        bool radiusFrontCalibrated,radiusRearCalibrated;

        double ComputeBrakeLock(Frame f)
        {
            if(f==null || f.Tyres==null || f.Tyres.Length<4 || !Format.Finite(f.Speed)) return 0;
            double speedMps = Format.Finite(f.LongitudinalSpeedMps) && f.LongitudinalSpeedMps >= 5.0
                ? f.LongitudinalSpeedMps
                : f.Speed / 3.6;
            if(speedMps<5.0) return 0;

            // Seed initial wheel radius from LMU's static undeflected radius before first rolling calibration.
            if(!radiusFrontCalibrated && Format.Finite(f.Tyres[0].StaticRadius) && f.Tyres[0].StaticRadius>=0.22 && f.Tyres[0].StaticRadius<=0.48)
                radiusFront=f.Tyres[0].StaticRadius;
            if(!radiusRearCalibrated && Format.Finite(f.Tyres[2].StaticRadius) && f.Tyres[2].StaticRadius>=0.22 && f.Tyres[2].StaticRadius<=0.48)
                radiusRear=f.Tyres[2].StaticRadius;

            // Auto-calibrate effective loaded rolling radius per axle during steady straight rolling (tolerates up to 5% G29 resting brake drag).
            bool lowLat=!Format.Finite(f.AccelX) || Math.Abs(f.AccelX)<3.2;
            bool lowLong=!Format.Finite(f.AccelZ) || Math.Abs(f.AccelZ)<4.0;
            if(speedMps>12.0 && f.Brake<0.06 && lowLat && lowLong)
            {
                if(Format.Finite(f.Tyres[0].Rotation) && Format.Finite(f.Tyres[1].Rotation))
                {
                    double r0=Math.Abs(f.Tyres[0].Rotation),r1=Math.Abs(f.Tyres[1].Rotation),rmax=Math.Max(r0,r1);
                    if(rmax>20.0 && Math.Abs(r0-r1)/rmax<0.025)
                    {
                        double rawR=speedMps/((r0+r1)*0.5);
                        if(rawR>=0.22 && rawR<=0.48)
                        {
                            radiusFront=!radiusFrontCalibrated ? rawR : radiusFront+0.02*(rawR-radiusFront);
                            radiusFrontCalibrated=true;
                        }
                    }
                }
                if(f.Throttle<0.95 && Format.Finite(f.Tyres[2].Rotation) && Format.Finite(f.Tyres[3].Rotation))
                {
                    double r2=Math.Abs(f.Tyres[2].Rotation),r3=Math.Abs(f.Tyres[3].Rotation),rmax=Math.Max(r2,r3);
                    if(rmax>20.0 && Math.Abs(r2-r3)/rmax<0.025)
                    {
                        double rawR=speedMps/((r2+r3)*0.5);
                        if(rawR>=0.22 && rawR<=0.48)
                        {
                            radiusRear=!radiusRearCalibrated ? rawR : radiusRear+0.02*(rawR-radiusRear);
                            radiusRearCalibrated=true;
                        }
                    }
                }
            }

            // Evaluate per-axle braking wheel lockup (accounting for vertical tyre compression under heavy 3G braking) AND rear exit wheelspin.
            double frontLock=0,rearLock=0,rearSpin=0;
            double flLock=0,frLock=0;
            bool flKerb=false,frKerb=false;
            if(f.Brake>=0.06)
            {
                for(int i=0;i<4;i++)
                {
                    var w=f.Tyres[i];
                    if(w==null || w.Detached || !Format.Finite(w.Rotation)) continue;
                    double rad=i<2 ? radiusFront : radiusRear;
                    if(Format.Finite(w.VerticalDeflection) && w.VerticalDeflection>0.002 && w.VerticalDeflection<0.06)
                        rad=Math.Max(0.20, rad - w.VerticalDeflection * 0.5);
                    double wheelSpeed=Math.Abs(w.Rotation)*rad;
                    double wheelLock=1.0-(wheelSpeed/speedMps);
                    // SurfaceType 5=RumbleStrip/Kerb, 6=Special (do NOT misclassify grass=2/dirt=3/gravel=4 as kerb)
                    bool onKerb=w.SurfaceType==5 || w.SurfaceType==6;
                    if(i==0) { flLock=wheelLock; flKerb=onKerb; }
                    else if(i==1) { frLock=wheelLock; frKerb=onKerb; }
                    if(i<2) { if(wheelLock>frontLock) frontLock=wheelLock; }
                    else { if(wheelLock>rearLock) rearLock=wheelLock; }
                }
            }
            if(f.Throttle>0.15)
            {
                for(int i=2;i<4;i++)
                {
                    var w=f.Tyres[i];
                    if(w==null || w.Detached || !Format.Finite(w.Rotation)) continue;
                    double wheelSpeed=Math.Abs(w.Rotation)*radiusRear;
                    double spin=(wheelSpeed/speedMps)-1.0;
                    if(spin>rearSpin) rearSpin=spin;
                }
            }
            const double deadzone=0.08;
            f.FrontBrakeLock=frontLock<=deadzone ? 0 : Format.Clamp((frontLock-deadzone)/(1.0-deadzone),0,1);
            f.RearBrakeLock=rearLock<=deadzone ? 0 : Format.Clamp((rearLock-deadzone)/(1.0-deadzone),0,1);
            f.FrontLockSingleWheel=(flLock>0.20 && frLock<0.12) || (frLock>0.20 && flLock<0.12);
            f.FrontLockOnKerb=(flLock>0.20 && flKerb) || (frLock>0.20 && frKerb);
            f.RearWheelspin=rearSpin<=0.10 ? 0 : Format.Clamp((rearSpin-0.10)/0.45,0,1);
            double maxLock=Math.Max(frontLock,rearLock);
            if(maxLock<=deadzone) return 0;
            return Format.Clamp((maxLock-deadzone)/(1.0-deadzone),0,1);
        }

        public void Accept(Frame f,double now)
        {
            if(!f.HasTelemetry || f.Stale)
            {
                if(missingSince<0) missingSince=now;
                if(!f.Connected || now-missingSince>1) { History.Clear();key="";hasSample=false;radiusFrontCalibrated=radiusRearCalibrated=false; }
                return;
            }
            missingSince=-1;
            string next=f.SessionKey+"/"+f.PlayerId;
            if(next!=key || f.TelemetryElapsed<elapsed-.1)
            { History.Clear();hasSample=false;key=next;radiusFrontCalibrated=radiusRearCalibrated=false;radiusFront=0.33;radiusRear=0.34; }
            double lockVal=ComputeBrakeLock(f);
            f.BrakeLock=lockVal;
            if(!hasSample || f.TelemetryElapsed!=elapsed || f.TelemetryEvent!=eventId || f.Throttle!=throttle || f.Brake!=brake || f.Steering!=steering || f.AbsActive!=absActive || Math.Abs(lockVal-brakeLock)>0.005)
            { History.Add(now,f.Throttle,f.Brake,f.AbsActive,lockVal);hasSample=true; }
            elapsed=f.TelemetryElapsed;eventId=f.TelemetryEvent;throttle=f.Throttle;brake=f.Brake;brakeLock=lockVal;steering=f.Steering;absActive=f.AbsActive;
        }
    }
    // Short, time-based display easing. The history keeps the exact acquired pedal samples.
    public sealed class InputMotion
    {
        string key="";
        double throttle,brake,steering,last;
        bool ready;
        public Frame Step(Frame source,double now,bool smooth)
        {
            Frame f=source.Copy();string next=f.SessionKey+"/"+f.PlayerId;
            if(!f.HasTelemetry || f.Stale) { ready=false;return f; }
            if(!ready || key!=next || !smooth || now-last>.25 || now<last)
            { throttle=f.Throttle;brake=f.Brake;steering=f.Steering;ready=true;key=next; }
            else
            {
                double a=1-Math.Exp(-Math.Max(0,now-last)/.035);
                throttle+=a*(f.Throttle-throttle);brake+=a*(f.Brake-brake);
                steering=Format.Finite(f.Steering) && Format.Finite(steering) ? steering+a*(f.Steering-steering) : f.Steering;
                if(Math.Abs(throttle-f.Throttle)<.001) throttle=f.Throttle;
                if(Math.Abs(brake-f.Brake)<.001) brake=f.Brake;
            }
            last=now;f.Throttle=throttle;f.Brake=brake;f.Steering=steering;return f;
        }
    }
    public sealed class PresentationRetry
    {
        public int Failures { get; private set; }
        public double RetryAt { get; private set; }
        public bool Ready(double now) { return now>=RetryAt; }
        public void Failed(double now) { Failures++;RetryAt=now+Math.Min(2,.2*Math.Pow(2,Math.Min(Failures-1,4))); }
        public void Succeeded() { Failures=0;RetryAt=0; }
    }
}
