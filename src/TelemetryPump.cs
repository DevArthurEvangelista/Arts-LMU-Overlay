using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Threading;

namespace Arthur.LmuOverlay
{
    // Acquisition is independent of the Windows message loop and never overlaps itself.
    public sealed class TelemetryPump : IDisposable
    {
        readonly ITelemetryReader reader;
        readonly Func<double> now;
        readonly Action<string,Exception> error;
        readonly InputCapture capture=new InputCapture();
        readonly RaceWidgets widgets=new RaceWidgets();
        readonly ManualResetEventSlim idle=new ManualResetEventSlim(true);
        System.Threading.Timer timer;
        Frame latest=new Frame();
        int busy,stopping,trainingReset;
        public DeltaTracker Delta;
        public BrakingTracker Braking;
        public SpotterTracker Spotter;
        public CoachTracker Coach;
        public void BreakTraining() { Interlocked.Exchange(ref trainingReset,1); }
        double retryAt;
        public TelemetryPump(Func<double> clock,Action<string,Exception> log) : this(clock,log,new NativeReader(log)) { }
        internal TelemetryPump(Func<double> clock,Action<string,Exception> log,ITelemetryReader source)
        { now=clock;error=log;reader=source; }
        public InputHistory History { get { return capture.History; } }
        public Action<Frame> LearningSample;
        public Frame Latest { get { return Interlocked.CompareExchange(ref latest,null,null); } }
        public void Start() { if(timer==null) timer=new System.Threading.Timer(Poll,null,0,8); }
        void Poll(object state)
        {
            if(Volatile.Read(ref stopping)!=0 || Interlocked.CompareExchange(ref busy,1,0)!=0) return;
            if(Volatile.Read(ref stopping)!=0) { Interlocked.Exchange(ref busy,0);return; }
            idle.Reset();
            try
            {
                double time=now();if(time<retryAt) return;
                Frame f=reader.Read(false);if(f==null) return;
                f.TrainingReset=Interlocked.Exchange(ref trainingReset,0)!=0;
                capture.Accept(f,time);
                if(Delta!=null) Delta.Apply(f);
                widgets.Apply(f);
                if(Braking!=null) Braking.Apply(f);
                if(Spotter!=null) Spotter.Apply(f);
                if(Coach!=null) Coach.Apply(f);
                f.ReadAt=time;
                var learning=LearningSample;if(learning!=null) learning(f);
                Interlocked.Exchange(ref latest,f);
            }
            catch(Exception ex)
            {
                if(ex is ObjectDisposedException && Volatile.Read(ref stopping)!=0) return;
                if(!(ex is InvalidDataException) && !(ex is IOException) && !(ex is InvalidOperationException) && !(ex is ArgumentException) && !(ex is Win32Exception)) throw;
                reader.Dispose();retryAt=now()+1;
                var f=new Frame { Status="Reconectando ao LMU",ReadAt=now() };capture.Accept(f,f.ReadAt);
                var learning=LearningSample;if(learning!=null) learning(f);
                Interlocked.Exchange(ref latest,f);
                if(error!=null) error("Leitura: reconexão automática",ex);
            }
            finally
            {
                if(Volatile.Read(ref stopping)!=0) try { reader.Dispose(); } catch { }
                Interlocked.Exchange(ref busy,0);
                try { idle.Set(); } catch(ObjectDisposedException) { }
            }
        }
        public void Dispose()
        {
            Interlocked.Exchange(ref stopping,1);if(timer!=null) timer.Dispose();
            try { idle.Wait(500); } catch(ObjectDisposedException) { }
            if(Interlocked.CompareExchange(ref busy,1,0)==0)
            {
                try { reader.Dispose(); } finally { Interlocked.Exchange(ref busy,0); }
                idle.Dispose();
            }
        }
    }
}
