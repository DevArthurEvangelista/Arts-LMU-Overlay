using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace Arthur.LmuOverlay
{
    public enum BrakingStage
    {
        Idle = 0,
        Prepare = 1,
        BrakeNow = 2
    }

    public static class BrakingAudioMode
    {
        public const int BpaFull = 0;
        public const int Beeps = 0;
        public const int Voice = 1;
        public const int BrakeOnly = 2;
        public const int Silent = 3;
        public const int BpaBeeps = 4;

        public static readonly string[] Names =
        {
            "BPA Completo (3 bipes + tom contínuo de alívio — sem voz)",
            "Voz em português (legado: Prepara → Freia)",
            "Apenas ataque no ponto exato (1 bipe)",
            "Apenas visual (sem som)",
            "BPA Apenas 3 bipes (sem tom contínuo)"
        };

        public static int Normalize(int mode)
        {
            return Math.Max(0, Math.Min(4, mode));
        }
    }

    public interface IBrakingSoundPlayer : IDisposable
    {
        void Play(BrakingStage stage, int mode, int volumePercent);
    }

    internal sealed class BufferSampleProvider : ISampleProvider
    {
        readonly float[] samples;
        readonly WaveFormat format;
        readonly float gain;
        int position;

        public BufferSampleProvider(float[] data, WaveFormat waveFormat, float volumeGain)
        {
            samples = data;
            format = waveFormat;
            gain = volumeGain;
        }

        public WaveFormat WaveFormat { get { return format; } }

        public int Read(float[] buffer, int offset, int count)
        {
            int available = samples.Length - position;
            if (available <= 0) return 0;
            int toCopy = Math.Min(available, count);
            for (int i = 0; i < toCopy; i++)
                buffer[offset + i] = samples[position + i] * gain;
            position += toCopy;
            return toCopy;
        }
    }

    internal sealed class SoftClipSampleProvider : ISampleProvider
    {
        readonly ISampleProvider source;
        public SoftClipSampleProvider(ISampleProvider inner) { source = inner; }
        public WaveFormat WaveFormat { get { return source.WaveFormat; } }
        public int Read(float[] buffer, int offset, int count)
        {
            int n = source.Read(buffer, offset, count);
            for (int i = 0; i < n; i++)
            {
                float x = buffer[offset + i];
                if (x > 0.85f || x < -0.85f)
                    buffer[offset + i] = (float)Math.Tanh(x);
            }
            return n;
        }
    }

    // Lock-free continuous motorsport oscillator that tracks target brake pressure (0..1) in real time:
    // holds a clear steady tone while holding peak brake, then smoothly glides down in pitch & level
    // through trail braking until release at the apex. Built-in 360ms watchdog auto-silences on pause.
    internal sealed class BpaContinuousToneProvider : ISampleProvider
    {
        readonly WaveFormat format;
        readonly double sampleRate;
        readonly double gainAttackCoeff;
        readonly double gainReleaseCoeff;
        readonly double freqSlewCoeff;
        readonly long watchdogTicks;

        volatile float targetGain;
        volatile float targetFreqHz = 660f;
        long lastUpdateTicks;
        double currentGain;
        double currentFreqHz = 660.0;
        double phase;

        public BpaContinuousToneProvider(WaveFormat waveFormat)
        {
            format = waveFormat;
            sampleRate = waveFormat.SampleRate;
            gainAttackCoeff = 1.0 - Math.Exp(-1.0 / (sampleRate * 0.007));
            gainReleaseCoeff = 1.0 - Math.Exp(-1.0 / (sampleRate * 0.022));
            freqSlewCoeff = 1.0 - Math.Exp(-1.0 / (sampleRate * 0.015));
            watchdogTicks = (long)(System.Diagnostics.Stopwatch.Frequency * 0.36);
        }

        public WaveFormat WaveFormat { get { return format; } }

        public void SetTarget(double pressure01, bool active, float masterGain)
        {
            if (!active || !Format.Finite(pressure01) || pressure01 < 0.035 || masterGain <= 0.001f)
            {
                targetGain = 0f;
                return;
            }
            double p = Format.Clamp(pressure01, 0.0, 1.0);
            // Smooth pitch curve: 880 Hz at 100% hold -> glides down to ~340 Hz as you feather off into apex
            double freq = 320.0 + 560.0 * Math.Pow(p, 0.72);
            double level = (0.20 + 0.80 * Math.Pow(p, 0.60)) * 0.40 * Format.Clamp(masterGain, 0.0, 1.0);
            // Write timestamp BEFORE volatile targetGain so Read() never observes stale ticks on wake-up
            Interlocked.Exchange(ref lastUpdateTicks, System.Diagnostics.Stopwatch.GetTimestamp());
            targetFreqHz = (float)freq;
            targetGain = (float)level;
        }

        public void Silence()
        {
            targetGain = 0f;
        }

        public int Read(float[] buffer, int offset, int count)
        {
            float tgtGain = targetGain;
            if (tgtGain > 0f)
            {
                long age = System.Diagnostics.Stopwatch.GetTimestamp() - Interlocked.Read(ref lastUpdateTicks);
                if (age > watchdogTicks) tgtGain = 0f;
            }

            if (tgtGain <= 0.0001f && currentGain <= 0.0001)
            {
                for (int i = 0; i < count; i++) buffer[offset + i] = 0f;
                currentGain = 0.0;
                return count;
            }

            double tgtFreq = targetFreqHz;
            // Snap cleanly to new corner's attack frequency on silence -> active transition (no chirp from prior corner!)
            if (currentGain <= 0.0001 && tgtGain > 0.0001f)
            {
                currentFreqHz = tgtFreq;
                phase = 0.0;
            }

            double twoPiOverSr = 2.0 * Math.PI / sampleRate;
            for (int i = 0; i < count; i++)
            {
                double gCoeff = tgtGain > currentGain ? gainAttackCoeff : gainReleaseCoeff;
                currentGain += (tgtGain - currentGain) * gCoeff;
                currentFreqHz += (tgtFreq - currentFreqHz) * freqSlewCoeff;

                phase += twoPiOverSr * currentFreqHz;
                if (phase >= 2.0 * Math.PI) phase -= 2.0 * Math.PI;

                // Warm musical tone (fundamental + gentle 2nd harmonic, never harsh buzz)
                double s = 0.85 * Math.Sin(phase) + 0.13 * Math.Sin(2.0 * phase) + 0.02 * Math.Sin(3.0 * phase);
                buffer[offset + i] = (float)(s * currentGain);
            }
            return count;
        }
    }

    public sealed class BrakingAudioEngine : IBrakingSoundPlayer
    {
        const int SampleRate = 44100;
        static readonly WaveFormat MixerFormat = WaveFormat.CreateIeeeFloatWaveFormat(SampleRate, 1);

        readonly object sync = new object();
        readonly float[] beepStep1;
        readonly float[] beepStep2;
        readonly float[] beepStep3;
        readonly float[] beepAttack;
        readonly float[] beepPrepare;
        readonly float[] beepBrake;
        readonly BpaContinuousToneProvider continuousTone = new BpaContinuousToneProvider(MixerFormat);
        ISampleProvider activeOneShot;
        float[] voicePrepare, voiceBrake;
        bool voiceAttempted;
        bool voiceWarming;
        int voiceGeneration;
        int previewGeneration;
        bool preferPiperVoice;
        WaveOutEvent output;
        MixingSampleProvider mixer;
        volatile bool outputReady;
        long lastInitFailTicks;
        volatile bool disposed;

        public bool PreferPiperVoice
        {
            get { lock (sync) return preferPiperVoice; }
            set
            {
                lock (sync)
                {
                    if (preferPiperVoice == value) return;
                    preferPiperVoice = value;
                    voiceGeneration++;
                    voiceAttempted = false;
                    voiceWarming = false;
                    voicePrepare = null;
                    voiceBrake = null;
                }
            }
        }

        public void InvalidateVoiceClips()
        {
            lock (sync)
            {
                voiceGeneration++;
                voiceAttempted = false;
                voiceWarming = false;
                voicePrepare = null;
                voiceBrake = null;
            }
        }

        public void PrewarmVoiceClipsAsync()
        {
            int gen;
            bool usePiper;
            lock (sync)
            {
                if (disposed || voiceWarming || (voiceAttempted && voicePrepare != null && voiceBrake != null)) return;
                voiceWarming = true;
                gen = voiceGeneration;
                usePiper = preferPiperVoice;
            }
            ThreadPool.QueueUserWorkItem(delegate
            {
                float[] p = null, b = null;
                try
                {
                    if (usePiper && PiperVoiceEngine.IsInstalled)
                    {
                        p = PiperVoiceEngine.Synthesize("Prepara!", true);
                        b = PiperVoiceEngine.SynthesizeUrgentCue("Freia!", 1.07, true);
                    }
                    if (p == null || b == null)
                    {
                        RenderSapiClips(out p, out b);
                    }
                }
                catch { p = b = null; }
                lock (sync)
                {
                    if (gen != voiceGeneration) return;
                    voiceWarming = false;
                    if (disposed) return;
                    if (p != null && b != null)
                    {
                        voicePrepare = p;
                        voiceBrake = b;
                        voiceAttempted = true;
                    }
                }
            });
        }

        public BrakingAudioEngine()
        {
            // Trophi.ai BPA style clean ascending 3-pip countdown (E5 -> G5 -> B5) + crisp attack ping (D6)
            beepStep1 = BuildTone(659.25, 0.068, 0.56f);  // Green (-1.5s)
            beepStep2 = BuildTone(783.99, 0.068, 0.64f);  // Yellow (-1.0s)
            beepStep3 = BuildTone(987.77, 0.072, 0.72f);  // Orange (-0.5s)
            beepAttack = BuildChord(1174.66, 880.0, 0.088, 0.58f); // Red Attack (0.0s -> blends cleanly into continuous tone without clipping)
            beepPrepare = beepStep2;
            beepBrake = BuildBrakeDoubleTone(1318.51, 1567.98); // Standalone sharp cue for BrakeOnly / BpaBeeps
        }

        static float[] BuildTone(double freqHz, double durationSec, float amplitude)
        {
            int count = Math.Max(64, (int)(SampleRate * durationSec));
            var buf = new float[count];
            int attack = Math.Max(16, (int)(SampleRate * 0.005));
            int release = Math.Max(32, (int)(SampleRate * 0.022));
            for (int i = 0; i < count; i++)
            {
                double t = i / (double)SampleRate;
                double env = 1.0;
                if (i < attack)
                    env = 0.5 * (1.0 - Math.Cos(Math.PI * i / attack));
                else if (i > count - release)
                    env = 0.5 * (1.0 + Math.Cos(Math.PI * (i - (count - release)) / release));
                env *= Math.Exp(-2.2 * t / Math.Max(0.02, durationSec));

                double wave = Math.Sin(2.0 * Math.PI * freqHz * t)
                    + 0.20 * Math.Sin(4.0 * Math.PI * freqHz * t);
                buf[i] = (float)(wave * 0.78 * amplitude * env);
            }
            return buf;
        }

        static float[] BuildBrakeDoubleTone(double f1, double f2)
        {
            float[] pulseA = BuildChord(f1, f2, 0.068, 0.96f);
            float[] pulseB = BuildChord(f1 * 1.06, f2 * 1.06, 0.098, 1.0f);
            int gap = (int)(SampleRate * 0.016);
            var combined = new float[pulseA.Length + gap + pulseB.Length];
            Array.Copy(pulseA, 0, combined, 0, pulseA.Length);
            Array.Copy(pulseB, 0, combined, pulseA.Length + gap, pulseB.Length);
            return combined;
        }

        static float[] BuildChord(double f1, double f2, double durationSec, float amplitude)
        {
            int count = Math.Max(64, (int)(SampleRate * durationSec));
            var buf = new float[count];
            int attack = Math.Max(16, (int)(SampleRate * 0.004));
            int release = Math.Max(32, (int)(SampleRate * 0.020));
            for (int i = 0; i < count; i++)
            {
                double t = i / (double)SampleRate;
                double env = 1.0;
                if (i < attack)
                    env = 0.5 * (1.0 - Math.Cos(Math.PI * i / attack));
                else if (i > count - release)
                    env = 0.5 * (1.0 + Math.Cos(Math.PI * (i - (count - release)) / release));

                double wave = 0.62 * Math.Sin(2.0 * Math.PI * f1 * t)
                    + 0.38 * Math.Sin(2.0 * Math.PI * f2 * t)
                    + 0.14 * Math.Sin(4.0 * Math.PI * f1 * t);
                buf[i] = (float)Format.Clamp(wave * 0.85 * amplitude * env, -0.98, 0.98);
            }
            return buf;
        }

        static void RenderSapiClips(out float[] prep, out float[] brk)
        {
            prep = brk = null;
            try
            {
                Type synthType = Type.GetType("System.Speech.Synthesis.SpeechSynthesizer, System.Speech, Version=4.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35");
                if (synthType == null) return;
                using (var synth = (IDisposable)Activator.CreateInstance(synthType))
                {
                    TrySelectPortugueseVoice(synthType, synth);
                    var rateProp = synthType.GetProperty("Rate");
                    if (rateProp != null) rateProp.SetValue(synth, 3, null);
                    var volProp = synthType.GetProperty("Volume");
                    if (volProp != null) volProp.SetValue(synth, 100, null);

                    prep = RenderSpokenWord(synthType, synth, "prepara");
                    brk = RenderSpokenWord(synthType, synth, "freia");
                }
            }
            catch
            {
                prep = brk = null;
            }
        }

        void EnsureVoiceClipsSyncForPreview()
        {
            int gen;
            bool usePiper;
            lock (sync)
            {
                if (disposed || (voiceAttempted && voicePrepare != null && voiceBrake != null)) return;
                gen = voiceGeneration;
                usePiper = preferPiperVoice;
            }
            float[] p = null, b = null;
            if (usePiper && PiperVoiceEngine.IsInstalled)
            {
                try
                {
                    p = PiperVoiceEngine.Synthesize("Prepara!", true);
                    b = PiperVoiceEngine.SynthesizeUrgentCue("Freia!", 1.07, true);
                }
                catch { p = b = null; }
            }
            if (p == null || b == null)
                RenderSapiClips(out p, out b);
            lock (sync)
            {
                if (disposed || gen != voiceGeneration) return;
                if (p != null && b != null)
                {
                    voicePrepare = p;
                    voiceBrake = b;
                    voiceAttempted = true;
                }
            }
        }

        static void TrySelectPortugueseVoice(Type synthType, object synth)
        {
            try
            {
                var getVoices = synthType.GetMethod("GetInstalledVoices", Type.EmptyTypes);
                var selectVoice = synthType.GetMethod("SelectVoice", new[] { typeof(string) });
                if (getVoices == null || selectVoice == null) return;
                var voices = getVoices.Invoke(synth, null) as System.Collections.IEnumerable;
                if (voices == null) return;
                foreach (object v in voices)
                {
                    var enabledProp = v.GetType().GetProperty("Enabled");
                    if (enabledProp != null && !(bool)enabledProp.GetValue(v, null)) continue;
                    var infoProp = v.GetType().GetProperty("VoiceInfo");
                    if (infoProp == null) continue;
                    object info = infoProp.GetValue(v, null);
                    if (info == null) continue;
                    var cultureProp = info.GetType().GetProperty("Culture");
                    var nameProp = info.GetType().GetProperty("Name");
                    var culture = cultureProp != null ? cultureProp.GetValue(info, null) as System.Globalization.CultureInfo : null;
                    string name = nameProp != null ? nameProp.GetValue(info, null) as string : null;
                    if (culture != null && !string.IsNullOrEmpty(name) && culture.Name.StartsWith("pt", StringComparison.OrdinalIgnoreCase))
                    {
                        selectVoice.Invoke(synth, new object[] { name });
                        return;
                    }
                }
            }
            catch { }
        }

        static float[] RenderSpokenWord(Type synthType, object synth, string word)
        {
            var setStream = synthType.GetMethod("SetOutputToWaveStream", new[] { typeof(Stream) });
            var speak = synthType.GetMethod("Speak", new[] { typeof(string) });
            var setNull = synthType.GetMethod("SetOutputToNull", Type.EmptyTypes);
            if (setStream == null || speak == null) return null;

            using (var ms = new MemoryStream())
            {
                setStream.Invoke(synth, new object[] { ms });
                speak.Invoke(synth, new object[] { word });
                if (setNull != null) setNull.Invoke(synth, null);
                if (ms.Length <= 64) return null;
                ms.Position = 0;
                using (var reader = new WaveFileReader(ms))
                {
                    ISampleProvider provider = reader.ToSampleProvider();
                    if (provider.WaveFormat.Channels > 1)
                        provider = new StereoToMonoSampleProvider(provider);
                    if (provider.WaveFormat.SampleRate != SampleRate)
                        provider = new WdlResamplingSampleProvider(provider, SampleRate);

                    var raw = new System.Collections.Generic.List<float>(SampleRate);
                    var chunk = new float[2048];
                    int read;
                    while ((read = provider.Read(chunk, 0, chunk.Length)) > 0)
                    {
                        for (int i = 0; i < read; i++) raw.Add(chunk[i]);
                    }
                    return TrimSilenceAndNormalize(raw.ToArray());
                }
            }
        }

        static float[] TrimSilenceAndNormalize(float[] samples)
        {
            if (samples == null || samples.Length == 0) return null;
            const float gate = 0.018f;
            int start = 0;
            while (start < samples.Length && Math.Abs(samples[start]) < gate) start++;
            int end = samples.Length - 1;
            while (end > start && Math.Abs(samples[end]) < gate) end--;
            start = Math.Max(0, start - (int)(SampleRate * 0.005));
            end = Math.Min(samples.Length - 1, end + (int)(SampleRate * 0.012));
            int len = end - start + 1;
            if (len < (int)(SampleRate * 0.04)) return null;
            int maxLen = (int)(SampleRate * 0.45);
            if (len > maxLen) len = maxLen;

            float peak = 0.01f;
            for (int i = 0; i < len; i++)
            {
                float a = Math.Abs(samples[start + i]);
                if (a > peak) peak = a;
            }
            float norm = 0.92f / peak;
            var trimmed = new float[len];
            for (int i = 0; i < len; i++)
                trimmed[i] = samples[start + i] * norm;
            return trimmed;
        }

        [DllImport("winmm.dll")]
        static extern int waveOutGetNumDevs();

        bool EnsureMixerLocked()
        {
            if (disposed) return false;
            if (outputReady && output != null && mixer != null)
            {
                try
                {
                    if (output.PlaybackState == PlaybackState.Playing) return true;
                }
                catch { }
                DisposeOutputLocked();
            }
            else if (output != null)
            {
                DisposeOutputLocked();
            }

            long nowTicks = System.Diagnostics.Stopwatch.GetTimestamp();
            if (lastInitFailTicks != 0 && (nowTicks - lastInitFailTicks) < System.Diagnostics.Stopwatch.Frequency * 2)
                return false;

            try
            {
                if (waveOutGetNumDevs() <= 0) { lastInitFailTicks = nowTicks; return false; }
                mixer = new MixingSampleProvider(MixerFormat) { ReadFully = true };
                mixer.AddMixerInput(continuousTone);
                output = new WaveOutEvent { DesiredLatency = 60, NumberOfBuffers = 3 };
                output.PlaybackStopped += delegate { outputReady = false; };
                output.Init(new SoftClipSampleProvider(mixer));
                output.Play();
                outputReady = true;
                lastInitFailTicks = 0;
                return true;
            }
            catch
            {
                lastInitFailTicks = nowTicks;
                DisposeOutputLocked();
                return false;
            }
        }

        void DisposeOutputLocked()
        {
            outputReady = false;
            continuousTone.Silence();
            activeOneShot = null;
            if (output != null)
            {
                try { output.Stop(); } catch { }
                try { output.Dispose(); } catch { }
                output = null;
            }
            mixer = null;
        }

        public void ResetAudioDevice()
        {
            lock (sync)
            {
                lastInitFailTicks = 0;
                DisposeOutputLocked();
            }
        }

        public void CancelPreview()
        {
            Interlocked.Increment(ref previewGeneration);
            continuousTone.Silence();
        }

        void PlayOneShotLocked(float[] clip, float gain)
        {
            if (clip == null || !EnsureMixerLocked()) return;
            try
            {
                if (activeOneShot != null)
                    mixer.RemoveMixerInput(activeOneShot);
                var next = new BufferSampleProvider(clip, MixerFormat, gain);
                activeOneShot = next;
                mixer.AddMixerInput(next);
            }
            catch
            {
                DisposeOutputLocked();
            }
        }

        public void PlayBpaStep(int step, int mode, int volumePercent)
        {
            mode = BrakingAudioMode.Normalize(mode);
            if (mode == BrakingAudioMode.Silent) return;
            if (mode == BrakingAudioMode.BrakeOnly && step != 4) return;
            float gain = (float)Format.Clamp(volumePercent / 100.0, 0.0, 1.0);
            if (gain <= 0.001f) return;

            if (mode == BrakingAudioMode.Voice)
            {
                if (step == 2) Play(BrakingStage.Prepare, mode, volumePercent);
                else if (step == 4) Play(BrakingStage.BrakeNow, mode, volumePercent);
                return;
            }

            float[] clip = null;
            if (step == 1) clip = beepStep1;
            else if (step == 2) clip = beepStep2;
            else if (step == 3) clip = beepStep3;
            else if (step == 4) clip = mode == BrakingAudioMode.BpaFull ? beepAttack : beepBrake;
            if (clip == null) return;

            lock (sync)
            {
                if (disposed) return;
                PlayOneShotLocked(clip, gain);
            }
        }

        public void UpdateContinuousBrake(double targetPressure01, bool active, int mode, int volumePercent)
        {
            mode = BrakingAudioMode.Normalize(mode);
            if (disposed || !active || mode != BrakingAudioMode.BpaFull || targetPressure01 < 0.035)
            {
                continuousTone.Silence();
                return;
            }
            float gain = (float)Format.Clamp(volumePercent / 100.0, 0.0, 1.0);
            if (gain <= 0.001f)
            {
                continuousTone.Silence();
                return;
            }
            if (!outputReady || output == null || mixer == null)
            {
                lock (sync)
                {
                    if (disposed || !EnsureMixerLocked()) return;
                }
            }
            continuousTone.SetTarget(targetPressure01, true, gain);
        }

        public void SilenceContinuous()
        {
            continuousTone.Silence();
        }

        float[] ClipForLocked(BrakingStage stage, int mode, out bool needAsyncWarm)
        {
            needAsyncWarm = false;
            mode = BrakingAudioMode.Normalize(mode);
            if (mode == BrakingAudioMode.Silent) return null;
            if (mode == BrakingAudioMode.BrakeOnly && stage != BrakingStage.BrakeNow) return null;

            if (mode == BrakingAudioMode.Voice)
            {
                if (voicePrepare == null || voiceBrake == null)
                    needAsyncWarm = !voiceWarming;
                if (stage == BrakingStage.Prepare) return voicePrepare ?? beepPrepare;
                if (stage == BrakingStage.BrakeNow) return voiceBrake ?? beepBrake;
                return null;
            }

            if (stage == BrakingStage.Prepare) return beepPrepare;
            if (stage == BrakingStage.BrakeNow) return beepBrake;
            return null;
        }

        public void Play(BrakingStage stage, int mode, int volumePercent)
        {
            float gain = (float)Format.Clamp(volumePercent / 100.0, 0.0, 1.0);
            if (gain <= 0.001f) return;

            bool needWarm = false;
            lock (sync)
            {
                if (disposed) return;
                float[] clip = ClipForLocked(stage, mode, out needWarm);
                if (clip == null) return;
                PlayOneShotLocked(clip, gain);
            }
            if (needWarm) PrewarmVoiceClipsAsync();
        }

        public void PreviewSequence(int mode, int volumePercent)
        {
            int normalized = BrakingAudioMode.Normalize(mode);
            if (normalized == BrakingAudioMode.Silent) normalized = BrakingAudioMode.BpaFull;
            int myPreview = Interlocked.Increment(ref previewGeneration);
            ThreadPool.QueueUserWorkItem(delegate
            {
                if (normalized == BrakingAudioMode.BpaFull || normalized == BrakingAudioMode.BpaBeeps)
                {
                    for (int step = 1; step <= 3; step++)
                    {
                        if (disposed || Volatile.Read(ref previewGeneration) != myPreview) return;
                        PlayBpaStep(step, normalized, volumePercent);
                        Thread.Sleep(480);
                    }
                    if (disposed || Volatile.Read(ref previewGeneration) != myPreview) return;
                    PlayBpaStep(4, normalized, volumePercent);
                    if (normalized == BrakingAudioMode.BpaFull)
                    {
                        // Simulate holding 95% peak brake (0.55s) followed by smooth trail-braking release (1.25s)
                        for (int k = 0; k < 45; k++)
                        {
                            if (disposed || Volatile.Read(ref previewGeneration) != myPreview) { SilenceContinuous(); return; }
                            double p = k < 14 ? 0.95 : Math.Max(0.0, 0.95 * Math.Pow(1.0 - (k - 14) / 31.0, 1.25));
                            UpdateContinuousBrake(p, p >= 0.04, normalized, volumePercent);
                            Thread.Sleep(40);
                        }
                        SilenceContinuous();
                    }
                    return;
                }

                if (normalized == BrakingAudioMode.Voice) EnsureVoiceClipsSyncForPreview();
                if (disposed || Volatile.Read(ref previewGeneration) != myPreview) return;
                if (normalized != BrakingAudioMode.BrakeOnly)
                {
                    Play(BrakingStage.Prepare, normalized, volumePercent);
                    Thread.Sleep(normalized == BrakingAudioMode.Voice ? 1350 : 1100);
                    if (disposed || Volatile.Read(ref previewGeneration) != myPreview) return;
                }
                Play(BrakingStage.BrakeNow, normalized, volumePercent);
            });
        }

        public void Dispose()
        {
            Interlocked.Increment(ref previewGeneration);
            lock (sync)
            {
                disposed = true;
                voiceGeneration++;
                DisposeOutputLocked();
            }
        }
    }
}
