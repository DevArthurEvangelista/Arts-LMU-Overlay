using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace Arthur.LmuOverlay
{
    public interface ICoachSpeaker : IDisposable
    {
        void Speak(string text, int volumePercent, int priority);
        void SpeakSpotter(string text, int volumePercent, int priority);
        void CancelCurrent();
        void CancelCoachOnly();
        bool IsSpeaking { get; }
        bool IsPiperReady { get; }
        string EngineSummary { get; }
    }

    public static class PiperVoiceCatalog
    {
        public const string VoiceCadu = "pt_BR-cadu-medium";
        public const string VoiceFaber = "pt_BR-faber-medium";
        public const string VoiceJeff = "pt_BR-jeff-medium";

        public static readonly string[] Ids =
        {
            VoiceFaber,
            VoiceCadu,
            VoiceJeff
        };

        public static readonly string[] DisplayNames =
        {
            "Faber — Clara e firme (Recomendada)",
            "Cadu — Grave",
            "Jeff — Natural e solta"
        };

        public static string FriendlyName(string voiceId)
        {
            string norm = NormalizeId(voiceId);
            if (string.Equals(norm, VoiceCadu, StringComparison.OrdinalIgnoreCase)) return "Cadu";
            if (string.Equals(norm, VoiceJeff, StringComparison.OrdinalIgnoreCase)) return "Jeff";
            return "Faber";
        }

        public static string NormalizeId(string voiceId)
        {
            if (string.IsNullOrWhiteSpace(voiceId)) return VoiceFaber;
            for (int i = 0; i < Ids.Length; i++)
                if (string.Equals(Ids[i], voiceId.Trim(), StringComparison.OrdinalIgnoreCase))
                    return Ids[i];
            return VoiceFaber;
        }

        public static int IndexOf(string voiceId)
        {
            string norm = NormalizeId(voiceId);
            for (int i = 0; i < Ids.Length; i++)
                if (string.Equals(Ids[i], norm, StringComparison.OrdinalIgnoreCase)) return i;
            return 0;
        }

        public static string VoiceIdAt(int index)
        {
            if (index < 0 || index >= Ids.Length) return VoiceFaber;
            return Ids[index];
        }

        public static string OnnxUrl(string voiceId)
        {
            string norm = NormalizeId(voiceId);
            string speaker = norm == VoiceFaber ? "faber" : norm == VoiceJeff ? "jeff" : "cadu";
            return "https://huggingface.co/rhasspy/piper-voices/resolve/v1.0.0/pt/pt_BR/" + speaker + "/medium/" + norm + ".onnx";
        }

        public static string JsonUrl(string voiceId)
        {
            return OnnxUrl(voiceId) + ".json";
        }
    }

    // Zero-disk-cache Piper neural TTS runner with a small bounded in-RAM LRU cache
    // (max 20 clips / ~2-3 MB RAM, cleared automatically on app exit) plus a tiny
    // dedicated 0-ms RAM bank for fixed lateral Spotter phrases (< 1.5 MB RAM).
    public static class PiperVoiceEngine
    {
        public const int TargetSampleRate = 44100;
        public const string DefaultVoiceName = PiperVoiceCatalog.VoiceFaber;
        public const string PiperReleaseZipUrl = "https://github.com/rhasspy/piper/releases/download/2023.11.14-2/piper_windows_amd64.zip";

        public static readonly string[] FixedSpotterPhrases =
        {
            "Carro na direita.",
            "Carro na esquerda.",
            "Ainda na direita.",
            "Ainda na esquerda.",
            "Três alinhados, você no meio.",
            "Livre na direita.",
            "Livre na esquerda.",
            "Livre."
        };

        const int MaxRamCacheEntries = 20;
        const int MaxRamCacheSamples = TargetSampleRate * 65; // ~11 MB hard ceiling

        static readonly Encoding Utf8NoBom = new UTF8Encoding(false);
        static readonly Regex SampleRateRx = new Regex("\"sample_rate\"\\s*:\\s*(\\d+)", RegexOptions.Compiled);
        static readonly Regex TapPhonemeRx = new Regex("\"ɾ\"\\s*:\\s*\\[\\s*(\\d+)\\s*\\]", RegexOptions.Compiled);
        static readonly Regex TrillPhonemeRx = new Regex("(\"r\"\\s*:\\s*\\[\\s*)(\\d+)(\\s*\\])", RegexOptions.Compiled);
        static readonly HashSet<string> PatchedConfigs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        sealed class CachedClip
        {
            public string Key;
            public float[] Samples;
        }

        static readonly object CacheSync = new object();
        static readonly object ConfigPatchLock = new object();
        static readonly LinkedList<CachedClip> LruList = new LinkedList<CachedClip>();
        static readonly Dictionary<string, LinkedListNode<CachedClip>> LruMap = new Dictionary<string, LinkedListNode<CachedClip>>(StringComparer.Ordinal);
        static readonly Dictionary<string, float[]> SpotterBank = new Dictionary<string, float[]>(StringComparer.Ordinal);
        static int cachedSamplesTotal;
        static int spotterBankGeneration;
        static int spotterPrewarmRunningGen = -1;

        static readonly object InstallSync = new object();
        static bool installing;
        static string selectedVoiceId = DefaultVoiceName;

        static string customDirectoryOverride;

        public static string SelectedVoiceId
        {
            get { lock (CacheSync) return selectedVoiceId; }
            set
            {
                string norm = PiperVoiceCatalog.NormalizeId(value);
                bool changed = false;
                lock (CacheSync)
                {
                    if (!string.Equals(selectedVoiceId, norm, StringComparison.OrdinalIgnoreCase))
                    {
                        selectedVoiceId = norm;
                        LruList.Clear();
                        LruMap.Clear();
                        SpotterBank.Clear();
                        cachedSamplesTotal = 0;
                        spotterBankGeneration++;
                        changed = true;
                    }
                }
                if (changed && IsInstalled) PrewarmSpotterBankAsync();
            }
        }

        public static bool IsVoiceInstalled(string voiceId)
        {
            string norm = PiperVoiceCatalog.NormalizeId(voiceId);
            string[] dirs = string.IsNullOrEmpty(customDirectoryOverride)
                ? new[] { InstallDirectory, Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Piper") }
                : new[] { customDirectoryOverride };
            foreach (string dir in dirs)
            {
                if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) continue;
                if (!File.Exists(Path.Combine(dir, "piper.exe"))) continue;
                string onnx = Path.Combine(dir, norm + ".onnx");
                if (File.Exists(onnx) && File.Exists(onnx + ".json")) return true;
            }
            return false;
        }

        public static int SpotterBankCount
        {
            get { lock (CacheSync) return SpotterBank.Count; }
        }

        public static string CustomDirectoryOverride
        {
            get { return customDirectoryOverride; }
            set { customDirectoryOverride = value; }
        }

        public static string InstallDirectory
        {
            get
            {
                if (!string.IsNullOrEmpty(customDirectoryOverride)) return customDirectoryOverride;
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ArthurLMUOverlay", "Piper");
            }
        }

        public static bool IsInstalling
        {
            get { lock (InstallSync) return installing; }
        }

        public static bool ResolvePaths(out string exePath, out string modelPath, out string configPath)
        {
            exePath = "";
            modelPath = "";
            configPath = "";

            string[] dirs = string.IsNullOrEmpty(customDirectoryOverride)
                ? new[]
                {
                    InstallDirectory,
                    Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Piper")
                }
                : new[] { customDirectoryOverride };

            string wanted = SelectedVoiceId;
            foreach (string dir in dirs)
            {
                if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) continue;
                string candidateExe = Path.Combine(dir, "piper.exe");
                if (!File.Exists(candidateExe)) continue;

                string[] preferredOrder = { wanted, DefaultVoiceName, PiperVoiceCatalog.VoiceCadu, PiperVoiceCatalog.VoiceJeff };
                foreach (string vid in preferredOrder)
                {
                    if (string.IsNullOrEmpty(vid)) continue;
                    string preferredOnnx = Path.Combine(dir, vid + ".onnx");
                    string preferredJson = preferredOnnx + ".json";
                    if (File.Exists(preferredOnnx) && File.Exists(preferredJson))
                    {
                        exePath = candidateExe;
                        modelPath = preferredOnnx;
                        configPath = preferredJson;
                        return true;
                    }
                }

                try
                {
                    string[] models = Directory.GetFiles(dir, "*.onnx");
                    Array.Sort(models, StringComparer.OrdinalIgnoreCase);
                    foreach (string m in models)
                    {
                        string cfg = m + ".json";
                        if (File.Exists(cfg))
                        {
                            exePath = candidateExe;
                            modelPath = m;
                            configPath = cfg;
                            return true;
                        }
                    }
                }
                catch { }
            }
            return false;
        }

        public static bool IsInstalled
        {
            get
            {
                string exe, model, cfg;
                return ResolvePaths(out exe, out model, out cfg);
            }
        }

        public static string InstalledVoiceName
        {
            get
            {
                string exe, model, cfg;
                if (!ResolvePaths(out exe, out model, out cfg)) return "";
                return Path.GetFileNameWithoutExtension(model);
            }
        }

        public static int RamCacheCount
        {
            get { lock (CacheSync) return LruList.Count; }
        }

        public static void ClearRamCache()
        {
            lock (CacheSync)
            {
                LruList.Clear();
                LruMap.Clear();
                SpotterBank.Clear();
                cachedSamplesTotal = 0;
                spotterBankGeneration++;
            }
        }

        public static float[] TryGetSpotterClip(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return null;
            string clean = NormalizeForSpeech(text);
            lock (CacheSync)
            {
                float[] clip;
                return SpotterBank.TryGetValue(clean, out clip) ? clip : null;
            }
        }

        public static float[] SynthesizeSpotter(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return null;
            string clean = NormalizeForSpeech(text);
            if (clean.Length == 0) return null;

            float[] hit = TryGetSpotterClip(clean);
            if (hit != null) return hit;

            string key = "SP|" + clean;
            float[] lruHit = TryGetCached(key);
            if (lruHit != null) return lruHit;

            string exe, model, cfg;
            if (!ResolvePaths(out exe, out model, out cfg)) return null;
            EnsurePtBrPhonemeMapFix(cfg);

            int srcRate = ReadModelSampleRate(cfg);
            byte[] rawPcm = RunPiperRaw(exe, model, clean, "1.00", "0.55", "0.65", 5000);
            if (rawPcm == null || rawPcm.Length < 256) return null;

            float[] resampled = ConvertRawPcm16ToFloat44k(rawPcm, srcRate);
            float[] trimmed = TrimAndNormalize(resampled, false);
            if (trimmed == null || trimmed.Length == 0) return null;

            bool isFixed = false;
            for (int i = 0; i < FixedSpotterPhrases.Length; i++)
                if (string.Equals(FixedSpotterPhrases[i], clean, StringComparison.Ordinal)) { isFixed = true; break; }

            if (isFixed)
            {
                lock (CacheSync) SpotterBank[clean] = trimmed;
            }
            else
            {
                PutCached(key, trimmed);
            }
            return trimmed;
        }

        public static void PrewarmSpotterBankAsync()
        {
            int gen;
            lock (CacheSync)
            {
                if (spotterPrewarmRunningGen == spotterBankGeneration || SpotterBank.Count >= FixedSpotterPhrases.Length) return;
                gen = spotterBankGeneration;
                spotterPrewarmRunningGen = gen;
            }
            ThreadPool.QueueUserWorkItem(delegate
            {
                bool restartNeeded = false;
                try
                {
                    string exe, model, cfg;
                    if (!ResolvePaths(out exe, out model, out cfg)) return;
                    EnsurePtBrPhonemeMapFix(cfg);
                    int srcRate = ReadModelSampleRate(cfg);
                    for (int i = 0; i < FixedSpotterPhrases.Length; i++)
                    {
                        lock (CacheSync)
                        {
                            if (gen != spotterBankGeneration) { restartNeeded = true; return; }
                            if (SpotterBank.ContainsKey(FixedSpotterPhrases[i])) continue;
                        }
                        byte[] raw = RunPiperRaw(exe, model, FixedSpotterPhrases[i], "1.00", "0.55", "0.65", 5000);
                        if (raw == null || raw.Length < 256) continue;
                        float[] clip = TrimAndNormalize(ConvertRawPcm16ToFloat44k(raw, srcRate), false);
                        if (clip == null || clip.Length == 0) continue;
                        lock (CacheSync)
                        {
                            if (gen != spotterBankGeneration) { restartNeeded = true; return; }
                            SpotterBank[FixedSpotterPhrases[i]] = clip;
                        }
                    }
                }
                catch { }
                finally
                {
                    lock (CacheSync)
                    {
                        if (spotterPrewarmRunningGen == gen) spotterPrewarmRunningGen = -1;
                        if (gen != spotterBankGeneration && SpotterBank.Count < FixedSpotterPhrases.Length)
                            restartNeeded = true;
                    }
                    if (restartNeeded) PrewarmSpotterBankAsync();
                }
            });
        }

        // Synthesizes UTF-8 text into 44.1 kHz mono float PCM completely in RAM (no temp files on disk).
        // shortCue=true uses snappier pacing & tighter trim for "Prepara" / "Freia".
        public static float[] Synthesize(string text, bool shortCue)
        {
            if (string.IsNullOrWhiteSpace(text)) return null;
            string clean = NormalizeForSpeech(text);
            if (clean.Length == 0) return null;

            string key = (shortCue ? "S|" : "C|") + clean;
            float[] hit = TryGetCached(key);
            if (hit != null) return hit;

            string exe, model, cfg;
            if (!ResolvePaths(out exe, out model, out cfg)) return null;
            EnsurePtBrPhonemeMapFix(cfg);

            int srcRate = ReadModelSampleRate(cfg);
            string lengthScale = shortCue ? "1.06" : "1.00";
            byte[] rawPcm = RunPiperRaw(exe, model, clean, lengthScale, "0.55", "0.65", shortCue ? 5000 : 8000);
            if (rawPcm == null || rawPcm.Length < 256) return null;

            float[] resampled = ConvertRawPcm16ToFloat44k(rawPcm, srcRate);
            float[] trimmed = TrimAndNormalize(resampled, shortCue);
            if (trimmed == null || trimmed.Length == 0) return null;

            PutCached(key, trimmed);
            return trimmed;
        }

        // Synthesizes an urgent, energized braking cue (e.g. "Freia!") with a subtle +6% vocal
        // pitch lift and crisp 26 ms motorsport pit-radio cue onset so it never sounds flat.
        public static float[] SynthesizeUrgentCue(string text, double pitchMultiplier, bool addRadioPip)
        {
            if (string.IsNullOrWhiteSpace(text)) return null;
            string clean = NormalizeForSpeech(text);
            if (clean.Length == 0) return null;

            string key = "U|" + pitchMultiplier.ToString("0.00", CultureInfo.InvariantCulture) + "|" + (addRadioPip ? "1|" : "0|") + clean;
            float[] hit = TryGetCached(key);
            if (hit != null) return hit;

            string exe, model, cfg;
            if (!ResolvePaths(out exe, out model, out cfg)) return null;
            EnsurePtBrPhonemeMapFix(cfg);

            int srcRate = ReadModelSampleRate(cfg);
            byte[] rawPcm = RunPiperRaw(exe, model, clean, "1.06", "0.70", "0.72", 5000);
            if (rawPcm == null || rawPcm.Length < 256) return null;

            // Subtle pitch shift by scaling source sample rate before resampling to 44.1 kHz
            int shiftedRate = Math.Max(8000, Math.Min(48000, (int)Math.Round(srcRate * Format.Clamp(pitchMultiplier, 0.85, 1.18))));
            float[] resampled = ConvertRawPcm16ToFloat44k(rawPcm, shiftedRate);
            float[] trimmed = TrimAndNormalize(resampled, true);
            if (trimmed == null || trimmed.Length == 0) return null;

            if (addRadioPip)
                trimmed = PrependRadioPip(trimmed);

            PutCached(key, trimmed);
            return trimmed;
        }

        static float[] PrependRadioPip(float[] voice)
        {
            int pipLen = (int)(TargetSampleRate * 0.032);
            int overlap = (int)(TargetSampleRate * 0.010);
            var combined = new float[Math.Max(voice.Length, pipLen - overlap + voice.Length)];
            int attack = Math.Max(12, (int)(TargetSampleRate * 0.003));
            int release = Math.Max(24, (int)(TargetSampleRate * 0.010));
            for (int i = 0; i < pipLen; i++)
            {
                double t = i / (double)TargetSampleRate;
                double env = 1.0;
                if (i < attack) env = i / (double)attack;
                else if (i > pipLen - release) env = (pipLen - i) / (double)release;
                double tone = 0.65 * Math.Sin(2.0 * Math.PI * 1480.0 * t) + 0.35 * Math.Sin(2.0 * Math.PI * 1975.5 * t);
                combined[i] = (float)(tone * 0.42 * env);
            }
            int vStart = pipLen - overlap;
            for (int i = 0; i < voice.Length; i++)
                combined[vStart + i] = (float)Format.Clamp(combined[vStart + i] + voice[i], -0.98, 0.98);
            return combined;
        }

        // Fixes espeak-ng pt-br emitting untrained phoneme "r" (ID 30) instead of trained Brazilian tap "ɾ" (ID 92)
        // in consonant clusters (freia, prepara, travou, três, frente) and final -ar/-er/-or words.
        internal static void EnsurePtBrPhonemeMapFix(string configPath)
        {
            if (string.IsNullOrWhiteSpace(configPath)) return;
            string name = Path.GetFileName(configPath) ?? "";
            if (!name.StartsWith("pt_BR", StringComparison.OrdinalIgnoreCase)) return;

            lock (ConfigPatchLock)
            {
                if (PatchedConfigs.Contains(configPath)) return;
                try
                {
                    if (!File.Exists(configPath)) return;
                    string json = File.ReadAllText(configPath, Encoding.UTF8);
                    Match tapMatch = TapPhonemeRx.Match(json);
                    Match trillMatch = TrillPhonemeRx.Match(json);
                    if (tapMatch.Success && trillMatch.Success)
                    {
                        string tapId = tapMatch.Groups[1].Value;
                        string trillId = trillMatch.Groups[2].Value;
                        if (!string.Equals(tapId, trillId, StringComparison.Ordinal))
                        {
                            string updated = TrillPhonemeRx.Replace(json, "${1}" + tapId + "${3}", 1);
                            string tmp = configPath + ".fix.tmp";
                            File.WriteAllText(tmp, updated, Utf8NoBom);
                            if (File.Exists(configPath)) File.Replace(tmp, configPath, null); else File.Move(tmp, configPath);
                        }
                    }
                    PatchedConfigs.Add(configPath);
                }
                catch { }
            }
        }

        static string NormalizeForSpeech(string text)
        {
            string s = text.Trim();
            s = s.Replace("\r", " ").Replace("\n", " ");
            while (s.IndexOf("  ", StringComparison.Ordinal) >= 0)
                s = s.Replace("  ", " ");
            return s;
        }

        static float[] TryGetCached(string key)
        {
            lock (CacheSync)
            {
                LinkedListNode<CachedClip> node;
                if (!LruMap.TryGetValue(key, out node)) return null;
                LruList.Remove(node);
                LruList.AddFirst(node);
                return node.Value.Samples;
            }
        }

        static void PutCached(string key, float[] samples)
        {
            if (samples == null || samples.Length == 0 || samples.Length > MaxRamCacheSamples) return;
            lock (CacheSync)
            {
                LinkedListNode<CachedClip> existing;
                if (LruMap.TryGetValue(key, out existing))
                {
                    cachedSamplesTotal -= existing.Value.Samples.Length;
                    LruList.Remove(existing);
                    LruMap.Remove(key);
                }

                while (LruList.Count >= MaxRamCacheEntries || (LruList.Count > 0 && cachedSamplesTotal + samples.Length > MaxRamCacheSamples))
                {
                    var last = LruList.Last;
                    if (last == null) break;
                    cachedSamplesTotal -= last.Value.Samples.Length;
                    LruMap.Remove(last.Value.Key);
                    LruList.RemoveLast();
                }

                var node = new LinkedListNode<CachedClip>(new CachedClip { Key = key, Samples = samples });
                LruList.AddFirst(node);
                LruMap[key] = node;
                cachedSamplesTotal += samples.Length;
            }
        }

        static int ReadModelSampleRate(string configPath)
        {
            try
            {
                if (!File.Exists(configPath)) return 22050;
                string head = File.ReadAllText(configPath, Encoding.UTF8);
                Match m = SampleRateRx.Match(head);
                int rate;
                if (m.Success && int.TryParse(m.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out rate) && rate >= 8000 && rate <= 48000)
                    return rate;
            }
            catch { }
            return 22050;
        }

        static byte[] RunPiperRaw(string exePath, string modelPath, string text, string lengthScale, string noiseScale, string noiseW, int timeoutMs)
        {
            Process p = null;
            ManualResetEventSlim done = null;
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = exePath,
                    Arguments = "--model \"" + modelPath + "\" --length_scale " + lengthScale + " --noise_scale " + noiseScale + " --noise_w " + noiseW + " --sentence_silence 0.25 --output_raw",
                    WorkingDirectory = Path.GetDirectoryName(exePath) ?? "",
                    UseShellExecute = false,
                    RedirectStandardInput = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true
                };

                p = Process.Start(psi);
                if (p == null) return null;

                // Drain stderr asynchronously via built-in BeginErrorReadLine so no dangling ThreadPool lambda holds 'p'
                p.ErrorDataReceived += delegate { };
                p.BeginErrorReadLine();

                byte[] payload = Utf8NoBom.GetBytes(text + "\n");
                p.StandardInput.BaseStream.Write(payload, 0, payload.Length);
                p.StandardInput.BaseStream.Flush();
                p.StandardInput.Close();

                var pcm = new MemoryStream(65536);
                Exception readErr = null;
                done = new ManualResetEventSlim(false);
                var stdout = p.StandardOutput.BaseStream;
                var localDone = done;
                ThreadPool.QueueUserWorkItem(delegate
                {
                    try
                    {
                        var buf = new byte[8192];
                        int n;
                        while ((n = stdout.Read(buf, 0, buf.Length)) > 0)
                            pcm.Write(buf, 0, n);
                    }
                    catch (Exception ex) { readErr = ex; }
                    finally { try { localDone.Set(); } catch { } }
                });

                if (!done.Wait(timeoutMs))
                {
                    try { if (!p.HasExited) p.Kill(); } catch { }
                    done.Wait(1000);
                    return null;
                }

                if (!p.WaitForExit(2000))
                {
                    try { if (!p.HasExited) p.Kill(); } catch { }
                    return null;
                }
                if (readErr != null || p.ExitCode != 0) return null;
                return pcm.ToArray();
            }
            catch
            {
                try { if (p != null && !p.HasExited) p.Kill(); } catch { }
                return null;
            }
            finally
            {
                if (p != null) { try { p.Dispose(); } catch { } }
                if (done != null) { try { done.Dispose(); } catch { } }
            }
        }

        internal static float[] ConvertRawPcm16ToFloat44k(byte[] rawPcm, int sourceSampleRate)
        {
            if (rawPcm == null || rawPcm.Length < 4) return null;
            int evenLen = rawPcm.Length & ~1;
            var srcFormat = new WaveFormat(sourceSampleRate, 16, 1);
            using (var ms = new MemoryStream(rawPcm, 0, evenLen, false))
            using (var rawStream = new RawSourceWaveStream(ms, srcFormat))
            {
                ISampleProvider provider = rawStream.ToSampleProvider();
                if (sourceSampleRate != TargetSampleRate)
                    provider = new WdlResamplingSampleProvider(provider, TargetSampleRate);

                int estSamples = (int)Math.Ceiling((evenLen / 2.0) * TargetSampleRate / Math.Max(8000, sourceSampleRate)) + 1024;
                var list = new List<float>(estSamples);
                var chunk = new float[4096];
                int read;
                while ((read = provider.Read(chunk, 0, chunk.Length)) > 0)
                {
                    for (int i = 0; i < read; i++) list.Add(chunk[i]);
                }
                return list.ToArray();
            }
        }

        internal static float[] TrimAndNormalize(float[] samples, bool shortCue)
        {
            if (samples == null || samples.Length == 0) return null;
            float gate = 0.0035f;
            int start = 0;
            while (start < samples.Length && Math.Abs(samples[start]) < gate) start++;
            int end = samples.Length - 1;
            while (end > start && Math.Abs(samples[end]) < gate) end--;

            int leadPad = (int)(TargetSampleRate * (shortCue ? 0.025 : 0.035));
            int tailPad = (int)(TargetSampleRate * (shortCue ? 0.075 : 0.085));
            start = Math.Max(0, start - leadPad);
            end = Math.Min(samples.Length - 1, end + tailPad);

            int len = end - start + 1;
            if (len < (int)(TargetSampleRate * 0.04)) return null;
            int maxLen = (int)(TargetSampleRate * (shortCue ? 1.50 : 12.0));
            if (len > maxLen) len = maxLen;

            float peak = 0.01f;
            for (int i = 0; i < len; i++)
            {
                float a = Math.Abs(samples[start + i]);
                if (a > peak) peak = a;
            }
            float norm = (shortCue ? 0.90f : 0.88f) / peak;
            var outBuf = new float[len];
            int fadeIn = Math.Min(len / 12, (int)(TargetSampleRate * 0.012));
            int fadeOut = Math.Min(len / 8, (int)(TargetSampleRate * 0.028));
            for (int i = 0; i < len; i++)
            {
                float s = samples[start + i] * norm;
                if (i < fadeIn && fadeIn > 0)
                    s *= i / (float)fadeIn;
                if (i >= len - fadeOut && fadeOut > 0)
                    s *= (len - i) / (float)fadeOut;
                outBuf[i] = s;
            }
            return outBuf;
        }

        public static bool StartInstallAsync(Action<string> onProgress, Action<bool, string> onCompleted)
        {
            return StartInstallVoiceAsync(SelectedVoiceId, onProgress, onCompleted);
        }

        public static bool StartInstallVoiceAsync(string voiceId, Action<string> onProgress, Action<bool, string> onCompleted)
        {
            string normVoice = PiperVoiceCatalog.NormalizeId(voiceId);
            lock (InstallSync)
            {
                if (installing) return false;
                installing = true;
            }

            ThreadPool.QueueUserWorkItem(delegate
            {
                string dir = InstallDirectory;
                string tmpZip = Path.Combine(dir, "_piper_download.zip");
                string tmpJson = Path.Combine(dir, normVoice + ".onnx.json.tmp");
                string tmpOnnx = Path.Combine(dir, normVoice + ".onnx.tmp");
                try
                {
                    ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
                    Directory.CreateDirectory(dir);

                    if (!File.Exists(Path.Combine(dir, "piper.exe")))
                    {
                        if (onProgress != null) onProgress("Baixando motor de voz (~22 MB)...");
                        DownloadFile(PiperReleaseZipUrl, tmpZip, (pct, mb) =>
                        {
                            if (onProgress != null) onProgress("Baixando motor de voz: " + pct + "% (" + mb + " MB)...");
                        });

                        if (onProgress != null) onProgress("Extraindo motor de voz...");
                        ExtractPiperZip(tmpZip, dir);
                        TryDelete(tmpZip);
                    }

                    string finalJson = Path.Combine(dir, normVoice + ".onnx.json");
                    string finalOnnx = Path.Combine(dir, normVoice + ".onnx");
                    string friendly = PiperVoiceCatalog.FriendlyName(normVoice);

                    if (onProgress != null) onProgress("Baixando configuração da voz " + friendly + "...");
                    DownloadFile(PiperVoiceCatalog.JsonUrl(normVoice), tmpJson, null);
                    ReplaceFileAtomic(tmpJson, finalJson);
                    lock (ConfigPatchLock) PatchedConfigs.Remove(finalJson);
                    EnsurePtBrPhonemeMapFix(finalJson);

                    if (onProgress != null) onProgress("Baixando voz " + friendly + " (~63 MB)...");
                    DownloadFile(PiperVoiceCatalog.OnnxUrl(normVoice), tmpOnnx, (pct, mb) =>
                    {
                        if (onProgress != null) onProgress("Baixando voz " + friendly + ": " + pct + "% (" + mb + " MB)...");
                    });
                    ReplaceFileAtomic(tmpOnnx, finalOnnx);

                    ClearRamCache();
                    SelectedVoiceId = normVoice;
                    if (!IsInstalled)
                        throw new InvalidOperationException("Arquivos da voz não foram encontrados após a extração.");

                    PrewarmSpotterBankAsync();
                    if (onCompleted != null) onCompleted(true, "Voz " + PiperVoiceCatalog.FriendlyName(InstalledVoiceName) + " instalada e pronta para uso offline!");
                }
                catch (Exception ex)
                {
                    TryDelete(tmpZip);
                    TryDelete(tmpJson);
                    TryDelete(tmpOnnx);
                    if (onCompleted != null) onCompleted(false, "Falha ao baixar voz: " + ex.Message);
                }
                finally
                {
                    lock (InstallSync) installing = false;
                }
            });
            return true;
        }

        static void DownloadFile(string url, string destination, Action<int, long> onProgress)
        {
            TryDelete(destination);
            using (var wc = new WebClient())
            using (var done = new ManualResetEventSlim(false))
            {
                Exception error = null;
                int lastPct = -1;
                long lastReportTicks = 0;
                wc.Headers.Add("User-Agent", "Arts-LMU-Overlay");
                wc.DownloadProgressChanged += delegate(object s, DownloadProgressChangedEventArgs e)
                {
                    if (onProgress == null) return;
                    int pct = e.ProgressPercentage;
                    long nowTicks = Stopwatch.GetTimestamp();
                    if (pct == lastPct || (pct < 100 && (nowTicks - lastReportTicks) < Stopwatch.Frequency / 4))
                        return;
                    lastPct = pct;
                    lastReportTicks = nowTicks;
                    onProgress(pct, e.BytesReceived / (1024 * 1024));
                };
                wc.DownloadFileCompleted += delegate(object s, System.ComponentModel.AsyncCompletedEventArgs e)
                {
                    if (e.Error != null) error = e.Error;
                    else if (e.Cancelled) error = new OperationCanceledException("Download cancelado.");
                    done.Set();
                };
                wc.DownloadFileAsync(new Uri(url), destination);
                done.Wait();
                if (error != null) throw error;
            }
        }

        static void ExtractPiperZip(string zipPath, string targetDir)
        {
            string stage = Path.Combine(targetDir, "_extract_stage");
            if (Directory.Exists(stage)) Directory.Delete(stage, true);
            Directory.CreateDirectory(stage);
            try
            {
                string fullStage = Path.GetFullPath(stage);
                using (var fs = File.OpenRead(zipPath))
                using (var archive = new ZipArchive(fs, ZipArchiveMode.Read))
                {
                    foreach (var entry in archive.Entries)
                    {
                        if (string.IsNullOrEmpty(entry.Name)) continue;
                        string rel = entry.FullName.Replace('/', Path.DirectorySeparatorChar);
                        string dest = Path.GetFullPath(Path.Combine(stage, rel));
                        if (!dest.StartsWith(fullStage, StringComparison.OrdinalIgnoreCase)) continue;
                        string parent = Path.GetDirectoryName(dest);
                        if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
                        using (var src = entry.Open())
                        using (var dst = File.Create(dest))
                            src.CopyTo(dst);
                    }
                }
                string sourceRoot = stage;
                string nested = Path.Combine(stage, "piper");
                if (Directory.Exists(nested) && File.Exists(Path.Combine(nested, "piper.exe")))
                    sourceRoot = nested;

                CopyDirectoryOverwrite(sourceRoot, targetDir);
            }
            finally
            {
                try { if (Directory.Exists(stage)) Directory.Delete(stage, true); } catch { }
            }
        }

        static void CopyDirectoryOverwrite(string srcDir, string dstDir)
        {
            Directory.CreateDirectory(dstDir);
            foreach (string file in Directory.GetFiles(srcDir))
            {
                string dest = Path.Combine(dstDir, Path.GetFileName(file));
                File.Copy(file, dest, true);
            }
            foreach (string sub in Directory.GetDirectories(srcDir))
            {
                string destSub = Path.Combine(dstDir, Path.GetFileName(sub));
                CopyDirectoryOverwrite(sub, destSub);
            }
        }

        static void ReplaceFileAtomic(string tempFile, string finalFile)
        {
            if (File.Exists(finalFile)) File.Delete(finalFile);
            File.Move(tempFile, finalFile);
        }

        static void TryDelete(string path)
        {
            try { if (File.Exists(path)) File.Delete(path); } catch { }
        }
    }

    // Plays neural Piper clips asynchronously and allows immediate mid-sentence cancellation
    // whenever PREPARE / FREIA needs exclusive audio priority.
    public sealed class CoachAudioEngine : ICoachSpeaker
    {
        static readonly WaveFormat OutputFormat = WaveFormat.CreateIeeeFloatWaveFormat(PiperVoiceEngine.TargetSampleRate, 1);

        sealed class InterruptibleClipProvider : ISampleProvider
        {
            readonly float[] data;
            readonly float gain;
            readonly Action onFinished;
            int position;
            int cancelled;
            int notified;

            public InterruptibleClipProvider(float[] samples, float volumeGain, Action finishedCallback)
            {
                data = samples;
                gain = volumeGain;
                onFinished = finishedCallback;
            }

            public WaveFormat WaveFormat { get { return OutputFormat; } }

            public void Cancel() { Interlocked.Exchange(ref cancelled, 1); }

            public int Read(float[] buffer, int offset, int count)
            {
                if (Volatile.Read(ref cancelled) != 0)
                {
                    NotifyOnce();
                    return 0;
                }
                int avail = data.Length - position;
                if (avail <= 0)
                {
                    NotifyOnce();
                    return 0;
                }
                int copy = Math.Min(avail, count);
                for (int i = 0; i < copy; i++)
                    buffer[offset + i] = data[position + i] * gain;
                position += copy;
                if (position >= data.Length) NotifyOnce();
                return copy;
            }

            void NotifyOnce()
            {
                if (Interlocked.Exchange(ref notified, 1) == 0 && onFinished != null)
                    onFinished();
            }
        }

        sealed class PendingSafetyMessage
        {
            public string Text;
            public int VolumePercent;
            public int Priority;
            public DateTime ExpiresUtc;
        }

        readonly object sync = new object();
        WaveOutEvent output;
        MixingSampleProvider mixer;
        InterruptibleClipProvider activeClip;
        PendingSafetyMessage pendingSafety;
        int speechGeneration;
        int previewGeneration;
        int activePriority;
        volatile bool speaking;
        volatile bool disposed;

        public bool IsSpeaking { get { return speaking; } }
        public bool IsPiperReady { get { return PiperVoiceEngine.IsInstalled; } }

        public string EngineSummary
        {
            get
            {
                if (PiperVoiceEngine.IsInstalling) return "Baixando voz em português...";
                if (PiperVoiceEngine.IsInstalled)
                    return "Voz pronta (offline): " + PiperVoiceCatalog.FriendlyName(PiperVoiceEngine.InstalledVoiceName);
                return "Usando voz básica do Windows — clique em Baixar voz para qualidade natural.";
            }
        }

        public void Speak(string text, int volumePercent, int priority)
        {
            SpeakInternal(text, volumePercent, priority, false);
        }

        public void SpeakSpotter(string text, int volumePercent, int priority)
        {
            SpeakInternal(text, volumePercent, priority, true);
        }

        void SpeakInternal(string text, int volumePercent, int priority, bool spotterMode)
        {
            if (string.IsNullOrWhiteSpace(text)) return;
            float gain = (float)Format.Clamp(volumePercent / 100.0, 0.0, 1.0);
            if (gain <= 0.001f) return;

            // 0-ms fast path for pre-warmed Spotter lateral cues directly in RAM!
            float[] instantClip = spotterMode ? PiperVoiceEngine.TryGetSpotterClip(text) : null;

            int gen;
            lock (sync)
            {
                if (disposed) return;
                // Lateral Spotter state-change calls (>= 114: Right/Left/ThreeWide/Clear) ALWAYS preempt prior lateral calls
                // so "Livre na direita." (114) or side-switches are NEVER dropped while "Carro na direita." (115) is finishing!
                bool lateralPreempt = spotterMode && priority >= 114 && activePriority >= 112 && priority >= 114;
                if (speaking && !lateralPreempt && priority <= activePriority)
                {
                    // Queue important non-lateral safety alerts (Flat tyre, FCY, Accident, Blue flag, Track limits) to play right after lateral call ends
                    if (spotterMode && priority >= 101 && priority <= 111)
                    {
                        if (pendingSafety == null || priority >= pendingSafety.Priority)
                        {
                            pendingSafety = new PendingSafetyMessage
                            {
                                Text = text,
                                VolumePercent = volumePercent,
                                Priority = priority,
                                ExpiresUtc = DateTime.UtcNow.AddSeconds(4.0)
                            };
                        }
                    }
                    return;
                }
                if (activeClip != null) { activeClip.Cancel(); activeClip = null; }
                gen = ++speechGeneration;
                activePriority = priority;
                speaking = true;

                if (instantClip != null && instantClip.Length > 0)
                {
                    if (!EnsureMixerLocked())
                    {
                        speaking = false;
                        activePriority = 0;
                        return;
                    }
                    PlayClipLocked(instantClip, gain, gen);
                    return;
                }
            }

            ThreadPool.QueueUserWorkItem(delegate
            {
                float[] clip = null;
                try
                {
                    clip = spotterMode ? PiperVoiceEngine.SynthesizeSpotter(text) : PiperVoiceEngine.Synthesize(text, false);
                    if (clip == null) clip = RenderWindowsFallback(text);
                }
                catch { clip = null; }

                lock (sync)
                {
                    if (disposed || gen != speechGeneration)
                    {
                        if (gen == speechGeneration) { speaking = false; activePriority = 0; }
                        return;
                    }
                    if (clip == null || clip.Length == 0)
                    {
                        speaking = false;
                        activePriority = 0;
                        return;
                    }
                    if (!EnsureMixerLocked())
                    {
                        speaking = false;
                        activePriority = 0;
                        return;
                    }
                    PlayClipLocked(clip, gain, gen);
                }
            });
        }

        void PlayClipLocked(float[] clip, float gain, int gen)
        {
            int capturedGen = gen;
            var provider = new InterruptibleClipProvider(clip, gain, delegate
            {
                PendingSafetyMessage next = null;
                lock (sync)
                {
                    if (capturedGen == speechGeneration)
                    {
                        speaking = false;
                        activePriority = 0;
                        activeClip = null;
                        if (pendingSafety != null)
                        {
                            if (!disposed && DateTime.UtcNow <= pendingSafety.ExpiresUtc)
                                next = pendingSafety;
                            pendingSafety = null;
                        }
                    }
                }
                if (next != null)
                    SpeakSpotter(next.Text, next.VolumePercent, next.Priority);
            });
            activeClip = provider;
            try
            {
                mixer.AddMixerInput(provider);
            }
            catch
            {
                speaking = false;
                activePriority = 0;
                activeClip = null;
                DisposeOutputLocked();
            }
        }

        public void CancelCoachOnly()
        {
            lock (sync)
            {
                // Preserve high-priority Spotter lateral/collision warnings (>= 105)!
                if (activePriority >= 105) return;
                speechGeneration++;
                if (activeClip != null)
                {
                    activeClip.Cancel();
                    activeClip = null;
                }
                speaking = false;
                activePriority = 0;
            }
        }

        public void CancelCurrent()
        {
            Interlocked.Increment(ref previewGeneration);
            lock (sync)
            {
                speechGeneration++;
                pendingSafety = null;
                if (activeClip != null)
                {
                    activeClip.Cancel();
                    activeClip = null;
                }
                speaking = false;
                activePriority = 0;
            }
        }

        public void PreviewTest(int volumePercent)
        {
            CancelCurrent();
            Speak("Travou a dianteira em oitenta por cento de freio, tente limitar perto de setenta e aliviar o pedal suavemente até o ápice.", volumePercent, 100);
        }

        public void PreviewSpotterSequence(int volumePercent)
        {
            CancelCurrent();
            int myPreview = Interlocked.Increment(ref previewGeneration);
            ThreadPool.QueueUserWorkItem(delegate
            {
                string[] lines = { "Carro na direita.", "Ainda na direita.", "Livre na direita." };
                for (int i = 0; i < lines.Length; i++)
                {
                    if (disposed || Volatile.Read(ref previewGeneration) != myPreview) return;
                    SpeakSpotter(lines[i], volumePercent, 115 + i);
                    // Wait cleanly until the sentence finishes playing so no word ever gets clipped!
                    int waited = 0;
                    while (!disposed && Volatile.Read(ref previewGeneration) == myPreview && IsSpeaking && waited < 4500)
                    {
                        Thread.Sleep(40);
                        waited += 40;
                    }
                    if (disposed || Volatile.Read(ref previewGeneration) != myPreview) return;
                    if (i < lines.Length - 1) Thread.Sleep(320);
                }
            });
        }

        [DllImport("winmm.dll")]
        static extern int waveOutGetNumDevs();

        bool EnsureMixerLocked()
        {
            if (disposed) return false;
            if (output != null && mixer != null)
            {
                try
                {
                    if (output.PlaybackState == PlaybackState.Playing) return true;
                }
                catch { }
                DisposeOutputLocked();
            }
            try
            {
                if (waveOutGetNumDevs() <= 0) return false;
                mixer = new MixingSampleProvider(OutputFormat) { ReadFully = true };
                var dev = new WaveOutEvent { DesiredLatency = 55, NumberOfBuffers = 2 };
                dev.PlaybackStopped += delegate
                {
                    lock (sync)
                    {
                        if (ReferenceEquals(output, dev))
                        {
                            speaking = false;
                            activePriority = 0;
                            activeClip = null;
                            pendingSafety = null;
                        }
                    }
                };
                dev.Init(mixer);
                dev.Play();
                output = dev;
                return true;
            }
            catch
            {
                DisposeOutputLocked();
                return false;
            }
        }

        void DisposeOutputLocked()
        {
            if (output != null)
            {
                try { output.Stop(); } catch { }
                try { output.Dispose(); } catch { }
                output = null;
            }
            mixer = null;
        }

        static float[] RenderWindowsFallback(string text)
        {
            try
            {
                Type synthType = Type.GetType("System.Speech.Synthesis.SpeechSynthesizer, System.Speech, Version=4.0.0.0, Culture=neutral, PublicKeyToken=31bf3856ad364e35");
                if (synthType == null) return null;
                using (var synth = (IDisposable)Activator.CreateInstance(synthType))
                {
                    TrySelectPortugueseVoice(synthType, synth);
                    var rateProp = synthType.GetProperty("Rate");
                    if (rateProp != null) rateProp.SetValue(synth, 1, null);
                    var volProp = synthType.GetProperty("Volume");
                    if (volProp != null) volProp.SetValue(synth, 100, null);

                    var setStream = synthType.GetMethod("SetOutputToWaveStream", new[] { typeof(Stream) });
                    var speak = synthType.GetMethod("Speak", new[] { typeof(string) });
                    var setNull = synthType.GetMethod("SetOutputToNull", Type.EmptyTypes);
                    if (setStream == null || speak == null) return null;

                    using (var ms = new MemoryStream())
                    {
                        setStream.Invoke(synth, new object[] { ms });
                        speak.Invoke(synth, new object[] { text });
                        if (setNull != null) setNull.Invoke(synth, null);
                        if (ms.Length <= 64) return null;
                        ms.Position = 0;
                        using (var reader = new WaveFileReader(ms))
                        {
                            ISampleProvider provider = reader.ToSampleProvider();
                            if (provider.WaveFormat.Channels > 1)
                                provider = new StereoToMonoSampleProvider(provider);
                            if (provider.WaveFormat.SampleRate != PiperVoiceEngine.TargetSampleRate)
                                provider = new WdlResamplingSampleProvider(provider, PiperVoiceEngine.TargetSampleRate);
                            var list = new List<float>(PiperVoiceEngine.TargetSampleRate * 2);
                            var chunk = new float[2048];
                            int r;
                            while ((r = provider.Read(chunk, 0, chunk.Length)) > 0)
                            {
                                for (int i = 0; i < r; i++) list.Add(chunk[i]);
                            }
                            return PiperVoiceEngine.TrimAndNormalize(list.ToArray(), false);
                        }
                    }
                }
            }
            catch { return null; }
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
                    var culture = cultureProp != null ? cultureProp.GetValue(info, null) as CultureInfo : null;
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

        public void Dispose()
        {
            Interlocked.Increment(ref previewGeneration);
            lock (sync)
            {
                disposed = true;
                speechGeneration++;
                pendingSafety = null;
                if (activeClip != null) { activeClip.Cancel(); activeClip = null; }
                speaking = false;
                activePriority = 0;
                DisposeOutputLocked();
            }
        }
    }
}
