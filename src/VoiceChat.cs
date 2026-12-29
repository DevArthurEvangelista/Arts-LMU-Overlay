using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using NAudio.Wave;

namespace Arthur.LmuOverlay
{
    internal sealed class VoiceDictation : IDisposable
    {
        readonly object gate = new object();
        WaveInEvent input;
        WaveFileWriter writer;
        Process activeProcess;
        string recordingPath;
        bool disposed, processing;
        public event Action<string> Completed;
        public event Action<string> Error;
        public bool Recording { get { lock (gate) return input != null; } }
        public bool Available { get { lock (gate) return !disposed; } }
        public string ExecutablePath, ModelPath, Language = VoiceMode.En;
        public int Microphone = -1;
        bool sendOnStop;
        string activeModelPath = "", activeMode = VoiceMode.En;

        public static string[] Microphones()
        {
            int count = WaveInEvent.DeviceCount;
            var result = new string[count + 1];
            result[0] = "Padrão do Windows";
            for (int i = 0; i < count; i++)
            {
                try { result[i + 1] = WaveInEvent.GetCapabilities(i).ProductName; }
                catch { result[i + 1] = "Microfone " + (i + 1); }
            }
            return result;
        }

        public bool Start()
        {
            string mode, resolvedModel, execPath;
            int mic;
            lock (gate)
            {
                if (disposed || input != null || processing) return false;
                mode = VoiceMode.Normalize(Language);
                resolvedModel = VoiceMode.ResolveModelPath(ModelPath, mode);
                execPath = ExecutablePath;
                mic = Microphone;
            }
            if (!File.Exists(execPath) || !File.Exists(resolvedModel))
            {
                Fail("Pacote de voz não instalado. Clique em 'Baixar pacote PT/EN' na aba Chat por Voz.");
                return false;
            }
            if (VoiceMode.RequiresMultilingual(mode) && VoiceMode.IsEnglishOnlyModel(resolvedModel))
            {
                Fail("Pacote atual é somente inglês. Baixe o pacote PT/EN na aba Chat por Voz.");
                return false;
            }
            int devCount = WaveInEvent.DeviceCount;
            if (devCount <= 0)
            {
                Fail("Nenhum microfone encontrado no Windows.");
                return false;
            }
            if (mic < -1 || mic >= devCount)
            {
                Fail("Microfone indisponível. Selecione outro.");
                return false;
            }
            string wavPath = Path.Combine(Path.GetTempPath(), "arts-voice-" + Guid.NewGuid().ToString("N") + ".wav");
            WaveInEvent wave = null;
            WaveFileWriter wavWriter = null;
            try
            {
                wave = new WaveInEvent { DeviceNumber = mic, WaveFormat = new WaveFormat(16000, 16, 1), BufferMilliseconds = 100 };
                wavWriter = new WaveFileWriter(wavPath, wave.WaveFormat);
                wave.DataAvailable += delegate(object s, WaveInEventArgs e)
                {
                    try
                    {
                        lock (gate)
                        {
                            if (writer != null) writer.Write(e.Buffer, 0, e.BytesRecorded);
                        }
                    }
                    catch (Exception ex) { Fail(ex.Message); }
                };
                wave.RecordingStopped += delegate(object s, StoppedEventArgs e)
                {
                    string path;
                    bool shouldSend;
                    string runModel, runMode;
                    lock (gate)
                    {
                        if (input == wave) input = null;
                        if (writer != null) { try { writer.Dispose(); } catch { } writer = null; }
                        path = recordingPath;
                        recordingPath = null;
                        shouldSend = sendOnStop && !disposed && e.Exception == null;
                        runModel = activeModelPath;
                        runMode = activeMode;
                        if (shouldSend) processing = true;
                    }
                    try { wave.Dispose(); } catch { }
                    if (e.Exception != null) { Delete(path); Fail(e.Exception.Message); return; }
                    if (!shouldSend) { Delete(path); return; }
                    ThreadPool.QueueUserWorkItem(_ => Transcribe(path, runModel, runMode));
                };
                lock (gate)
                {
                    if (disposed || input != null || processing)
                    {
                        wavWriter.Dispose();
                        wave.Dispose();
                        Delete(wavPath);
                        return false;
                    }
                    activeModelPath = resolvedModel;
                    activeMode = mode;
                    recordingPath = wavPath;
                    writer = wavWriter;
                    input = wave;
                    sendOnStop = false;
                }
                wave.StartRecording();
                return true;
            }
            catch (Exception e)
            {
                lock (gate)
                {
                    if (input == wave) input = null;
                    if (writer == wavWriter) writer = null;
                    if (recordingPath == wavPath) recordingPath = null;
                }
                if (wave != null) try { wave.Dispose(); } catch { }
                if (wavWriter != null) try { wavWriter.Dispose(); } catch { }
                Delete(wavPath);
                Fail(e.Message);
                return false;
            }
        }

        public void Stop()
        {
            WaveInEvent wave;
            lock (gate)
            {
                wave = input;
                if (wave == null) return;
                sendOnStop = true;
            }
            try { wave.StopRecording(); }
            catch (Exception e) { ForceAbortRecording(wave); Fail(e.Message); }
        }

        public void Cancel()
        {
            WaveInEvent wave;
            Process proc;
            lock (gate)
            {
                wave = input;
                proc = activeProcess;
                sendOnStop = false;
            }
            if (proc != null)
            {
                try { if (!proc.HasExited) proc.Kill(); } catch { }
            }
            if (wave == null) return;
            try { wave.StopRecording(); }
            catch (Exception e) { ForceAbortRecording(wave); Fail(e.Message); }
        }

        void ForceAbortRecording(WaveInEvent wave)
        {
            string path = null;
            WaveFileWriter w = null;
            lock (gate)
            {
                sendOnStop = false;
                if (input == wave) input = null;
                w = writer; writer = null;
                path = recordingPath; recordingPath = null;
            }
            if (wave != null) try { wave.Dispose(); } catch { }
            if (w != null) try { w.Dispose(); } catch { }
            Delete(path);
        }

        static void Delete(string path)
        {
            if (!string.IsNullOrEmpty(path))
                try { File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }

        void Fail(string message)
        {
            var handler = Error;
            if (handler != null) handler(message);
        }

        static string Quote(string v) { return "\"" + v.Replace("\"", "") + "\""; }

        void Transcribe(string path, string modelPath, string mode)
        {
            string prefix = Path.ChangeExtension(path, null);
            string output = prefix + ".txt";
            try
            {
                if (new FileInfo(path).Length < 3200) throw new InvalidDataException("Áudio curto demais.");
                string execPath;
                lock (gate)
                {
                    if (disposed) return;
                    execPath = ExecutablePath;
                }
                var info = new ProcessStartInfo
                {
                    FileName = execPath,
                    Arguments = VoiceMode.BuildWhisperArguments(modelPath, path, prefix, mode),
                    WorkingDirectory = Path.GetDirectoryName(execPath),
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                using (var p = Process.Start(info))
                {
                    if (p == null) throw new IOException("Não foi possível iniciar o Whisper.");
                    lock (gate)
                    {
                        if (disposed) { try { if (!p.HasExited) p.Kill(); } catch { } return; }
                        activeProcess = p;
                    }
                    try
                    {
                        if (!p.WaitForExit(90000))
                        {
                            try { p.Kill(); } catch { }
                            try { p.WaitForExit(2000); } catch { }
                            throw new TimeoutException("Transcrição demorou mais de 90 segundos.");
                        }
                        bool wasDisposed;
                        lock (gate) wasDisposed = disposed;
                        if (wasDisposed) return;
                        if (p.ExitCode != 0) throw new IOException("Whisper encerrou com código " + p.ExitCode + ".");
                    }
                    finally { lock (gate) if (activeProcess == p) activeProcess = null; }
                }
                string rawText = File.Exists(output) ? File.ReadAllText(output, Encoding.UTF8) : "";
                string text = VoiceTranscriptFilter.Clean(rawText);
                bool isDisposed;
                lock (gate) isDisposed = disposed;
                var handler = Completed;
                if (handler != null && !isDisposed) handler(text);
            }
            catch (Exception e)
            {
                bool isDisposed;
                lock (gate) isDisposed = disposed;
                if (!isDisposed) Fail(e.Message);
            }
            finally
            {
                lock (gate) processing = false;
                Delete(path);
                Delete(output);
            }
        }

        public void Dispose()
        {
            lock (gate) disposed = true;
            Cancel();
        }
    }

    public static class VoiceMode
    {
        public const string PtToEn = "pt-en";
        public const string Pt = "pt";
        public const string En = "en";
        public const double QuickTapMaxSeconds = 0.35;
        public const string MultilingualModelFileName = "ggml-small.bin";
        public const string MultilingualModelUrl = "https://huggingface.co/ggerganov/whisper.cpp/resolve/main/ggml-small.bin";

        public static string Normalize(string value)
        {
            if (string.Equals(value, PtToEn, StringComparison.OrdinalIgnoreCase)) return PtToEn;
            if (string.Equals(value, Pt, StringComparison.OrdinalIgnoreCase)) return Pt;
            return En;
        }

        public static string Next(string current)
        {
            string norm = Normalize(current);
            if (norm == PtToEn) return Pt;
            if (norm == Pt) return En;
            return PtToEn;
        }

        public static string ShortBadge(string mode)
        {
            string norm = Normalize(mode);
            if (norm == PtToEn) return "PT → EN";
            if (norm == Pt) return "PT → PT";
            return "EN → EN";
        }

        public static string HintText(string mode)
        {
            string norm = Normalize(mode);
            if (norm == PtToEn) return "Fale em Português → traduzido para Inglês no chat";
            if (norm == Pt) return "Fale em Português → enviado em Português no chat";
            return "Fale em Inglês → enviado em Inglês no chat";
        }

        public static bool RequiresMultilingual(string mode)
        {
            string norm = Normalize(mode);
            return norm == Pt || norm == PtToEn;
        }

        public static bool IsEnglishOnlyModel(string modelPath)
        {
            if (string.IsNullOrWhiteSpace(modelPath)) return false;
            string file = Path.GetFileName(modelPath).ToLowerInvariant();
            return file.EndsWith(".en.bin") || file.Contains(".en-");
        }

        public static string ResolveModelPath(string configuredPath, string mode)
        {
            if (string.IsNullOrWhiteSpace(configuredPath)) return "";
            string dir = Path.GetDirectoryName(configuredPath);
            if (!string.IsNullOrEmpty(dir))
            {
                string multi = Path.Combine(dir, MultilingualModelFileName);
                if (File.Exists(multi) && (RequiresMultilingual(mode) && IsEnglishOnlyModel(configuredPath) || !File.Exists(configuredPath)))
                    return multi;
            }
            return configuredPath;
        }

        static string Quote(string v) { return "\"" + (v ?? "").Replace("\"", "") + "\""; }

        public static string BuildWhisperArguments(string modelPath, string wavPath, string outputPrefix, string mode)
        {
            string norm = Normalize(mode);
            string lang = norm == En ? "en" : "pt";
            string translate = norm == PtToEn ? " -tr" : "";
            return "-m " + Quote(modelPath) + " -f " + Quote(wavPath) + " -l " + lang + translate + " -otxt -of " + Quote(outputPrefix) + " -np";
        }
    }

    public static class VoiceTranscriptFilter
    {
        static readonly string[] NonSpeechTags =
        {
            "blank_audio", "blank audio", "blank-audio", "blankaudio",
            "audio em branco", "áudio em branco", "audio vazio", "áudio vazio",
            "no_speech", "no speech", "sem fala", "sem voz", "voz nao encontrada", "voz não encontrada",
            "silence", "silencio", "silêncio", "quiet",
            "inaudible", "inaudivel", "inaudível", "unintelligible",
            "music", "musica", "música", "singing",
            "noise", "ruido", "ruído", "static", "chiado",
            "wind", "vento", "engine", "motor",
            "clicking", "click", "breathing", "respiração", "respiracao", "sigh", "cough", "coughing"
        };

        static bool IsNonSpeechToken(string inner, bool allowSubstring)
        {
            if (string.IsNullOrWhiteSpace(inner)) return true;
            string norm = NormalizeToken(inner);
            if (norm.Length == 0) return true;
            for (int i = 0; i < NonSpeechTags.Length; i++)
            {
                string tag = NonSpeechTags[i];
                if (norm == tag) return true;
                if (allowSubstring
                    && (tag.Contains("blank") || tag.Contains("branco") || tag.Contains("vazio") || tag.Contains("silenc") || tag.Contains("silênc") || tag.Contains("inaud") || tag.Contains("speech") || tag.Contains("fala"))
                    && norm.Contains(tag))
                    return true;
            }
            return false;
        }

        static string NormalizeToken(string value)
        {
            if (string.IsNullOrEmpty(value)) return "";
            var sb = new StringBuilder(value.Length);
            bool prevSpace = true;
            for (int i = 0; i < value.Length; i++)
            {
                char c = char.ToLowerInvariant(value[i]);
                if (c == '_' || c == '-' || c == ' ')
                {
                    if (!prevSpace) { sb.Append(' '); prevSpace = true; }
                }
                else if (char.IsLetterOrDigit(c))
                {
                    sb.Append(c);
                    prevSpace = false;
                }
            }
            return sb.ToString().Trim();
        }

        static string StripEnclosedNonSpeech(string input, char open, char close)
        {
            int idx = 0;
            var sb = new StringBuilder(input.Length);
            while (idx < input.Length)
            {
                int start = input.IndexOf(open, idx);
                if (start < 0)
                {
                    sb.Append(input, idx, input.Length - idx);
                    break;
                }
                int end = input.IndexOf(close, start + 1);
                if (end < 0)
                {
                    sb.Append(input, idx, input.Length - idx);
                    break;
                }
                sb.Append(input, idx, start - idx);
                string inside = input.Substring(start + 1, end - start - 1);
                if (!IsNonSpeechToken(inside, true))
                    sb.Append(input, start, end - start + 1);
                else
                    sb.Append(' ');
                idx = end + 1;
            }
            return sb.ToString();
        }

        public static string Clean(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return "";
            string s = raw.Replace('\r', ' ').Replace('\n', ' ').Trim();
            if (s.Length == 0) return "";

            s = StripEnclosedNonSpeech(s, '[', ']');
            s = StripEnclosedNonSpeech(s, '(', ')');
            s = StripEnclosedNonSpeech(s, '*', '*');

            // Collapse multiple regular spaces without touching control characters such as '\t'
            var collapsed = new StringBuilder(s.Length);
            bool lastSpace = false;
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (c == ' ')
                {
                    if (!lastSpace && collapsed.Length > 0) collapsed.Append(' ');
                    lastSpace = true;
                }
                else
                {
                    collapsed.Append(c);
                    lastSpace = false;
                }
            }
            string candidate = collapsed.ToString().Trim();
            if (candidate.Length == 0) return "";

            // Reject bare "blank audio", "BLANK_AUDIO", "áudio em branco", "silêncio", etc.
            // Exact match only so real sentences like "Silêncio no rádio" are preserved.
            if (IsNonSpeechToken(candidate, false)) return "";

            // Reject punctuation-only artifacts such as "..." or "-"
            bool hasAlnumOrControl = false;
            for (int i = 0; i < candidate.Length; i++)
            {
                if (char.IsLetterOrDigit(candidate[i]) || char.IsControl(candidate[i]))
                {
                    hasAlnumOrControl = true;
                    break;
                }
            }
            return hasAlnumOrControl ? candidate : "";
        }

        public static bool IsBlankAudio(string raw)
        {
            return Clean(raw).Length == 0;
        }
    }

    internal static class VoiceChatDelivery
    {
        public static async Task<bool> Send(string message, bool paste, Func<bool> focused, Action<string> copy, Func<char, int> map, Action<ushort, bool, bool> key, Func<int, Task> delay, Action<string> stage)
        {
            message = VoiceTranscriptFilter.Clean(message);
            if (message.Length == 0 || message.Length > 180)
            {
                stage("Frase vazia ou acima de 180 caracteres");
                return false;
            }
            if (!focused())
            {
                stage("Cancelado antes de abrir: jogo sem foco");
                return false;
            }
            var plan = new List<int>();
            foreach (char c in message)
            {
                if (char.IsControl(c))
                    throw new ArgumentException("A frase contém um caractere de controle.");
                plan.Add(map(c));
            }
            if (paste) copy(message);
            stage("Abrindo chat");
            if (!(await Tap(13, false, focused, key, delay))) return false;
            await delay(450);
            if (!focused())
            {
                stage("Cancelado após abrir: jogo sem foco");
                return false;
            }
            if (paste)
            {
                stage("Colando texto");
                try
                {
                    key(17, false, false);
                    await delay(50);
                    if (!(await Tap(86, false, focused, key, delay))) return false;
                }
                finally { key(17, true, false); }
            }
            else
            {
                stage("Digitando texto");
                for (int j = 0; j < message.Length; j++)
                {
                    if (!focused())
                    {
                        stage("Digitação cancelada: jogo sem foco");
                        return false;
                    }
                    int mapped = plan[j];
                    var modifiers = new List<ushort>();
                    try
                    {
                        if (mapped >= 0)
                        {
                            if ((mapped & 0x100) != 0) modifiers.Add(16);
                            if ((mapped & 0x200) != 0) modifiers.Add(17);
                            if ((mapped & 0x400) != 0) modifiers.Add(18);
                            foreach (ushort item in modifiers) key(item, false, false);
                            if (modifiers.Count > 0) await delay(20);
                        }
                        if (!(await Tap(mapped < 0 ? (ushort)message[j] : (ushort)(mapped & 0xFF), mapped < 0, focused, key, delay)))
                            return false;
                    }
                    finally
                    {
                        for (int num = modifiers.Count - 1; num >= 0; num--)
                            key(modifiers[num], true, false);
                    }
                }
            }
            await delay(220);
            stage("Confirmando com Enter");
            if (!(await Tap(13, false, focused, key, delay))) return false;
            stage("Sequência concluída; recebimento no jogo não verificado");
            return true;
        }

        static async Task<bool> Tap(ushort code, bool unicode, Func<bool> focused, Action<ushort, bool, bool> key, Func<int, Task> delay)
        {
            if (!focused()) return false;
            int holdMs = (!unicode && code == 13) ? 65 : 24;
            int gapMs = (!unicode && code == 13) ? 40 : 16;
            try
            {
                key(code, false, unicode);
                await delay(holdMs);
            }
            finally { key(code, true, unicode); }
            await delay(gapMs);
            return focused();
        }
    }

    internal static class VoiceChatKeys
    {
        [StructLayout(LayoutKind.Sequential)]
        struct INPUT { public int type; public INPUTUNION u; }

        [StructLayout(LayoutKind.Sequential)]
        struct MOUSEINPUT { public int dx, dy; public uint data, flags, time; public IntPtr extra; }

        [StructLayout(LayoutKind.Explicit)]
        struct INPUTUNION
        {
            [FieldOffset(0)] public KEYBDINPUT ki;
            [FieldOffset(0)] public MOUSEINPUT mi;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct KEYBDINPUT { public ushort vk, scan; public uint flags, time; public IntPtr extra; }

        static int sending;

        [DllImport("user32.dll", SetLastError = true)]
        static extern uint SendInput(uint count, [In] INPUT[] inputs, int size);

        [DllImport("user32.dll")]
        static extern uint MapVirtualKeyEx(uint code, uint kind, IntPtr layout);

        [DllImport("user32.dll")]
        static extern short VkKeyScanEx(char ch, IntPtr layout);

        [DllImport("user32.dll")]
        static extern IntPtr GetKeyboardLayout(uint thread);

        [DllImport("user32.dll")]
        static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);

        [DllImport("user32.dll")]
        static extern short GetAsyncKeyState(int key);

        [DllImport("user32.dll")]
        static extern short GetKeyState(int key);

        static void Key(ushort code, bool up, bool unicode, IntPtr layout)
        {
            uint scan = unicode ? code : MapVirtualKeyEx(code, 4u, layout);
            if (!unicode && scan == 0)
                scan = MapVirtualKeyEx(code, 0u, layout);
            // Send BOTH virtual-key (wVk) and hardware scan code (wScan) without KEYEVENTF_SCANCODE
            // when unicode==false, matching AutoHotkey SendInput so DirectInput (Enter) AND LMU's
            // Coherent GT UI text input box (WM_KEYDOWN / WM_CHAR) both process every keystroke.
            uint flags = (uint)((unicode ? 4 : 0) | (up ? 2 : 0));
            if (!unicode && (scan & 0xFF00) == 0xE000) flags |= 1;
            var v = new INPUT
            {
                type = 1,
                u = new INPUTUNION
                {
                    ki = new KEYBDINPUT
                    {
                        vk = unicode ? (ushort)0 : code,
                        scan = (ushort)(unicode ? scan : (scan & 0xFF)),
                        flags = flags
                    }
                }
            };
            if (SendInput(1u, new[] { v }, Marshal.SizeOf(typeof(INPUT))) != 1)
                throw new InvalidOperationException("O Windows não aceitou a tecla. Verifique se jogo e Arts usam o mesmo nível de permissão. Código: " + Marshal.GetLastWin32Error());
        }

        public static async Task<bool> SendAsync(string message, Func<bool> gameFocused, bool paste, Action<string> stage)
        {
            if (Interlocked.CompareExchange(ref sending, 1, 0) != 0)
                throw new InvalidOperationException("Já existe um envio em andamento.");
            try
            {
                IntPtr window = GetForegroundWindow();
                uint process;
                IntPtr layout = GetKeyboardLayout(GetWindowThreadProcessId(window, out process));
                Func<bool> focused = () => GetForegroundWindow() == window && gameFocused();
                for (int i = 0; i < 40; i++)
                {
                    if (!ModifiersHeld()) break;
                    if (!focused()) return false;
                    await Task.Delay(50);
                }
                if (ModifiersHeld())
                    throw new InvalidOperationException("Solte Ctrl, Alt, Shift ou Windows antes do envio.");
                Func<char, int> map = c =>
                {
                    int mapped = VkKeyScanEx(c, layout);
                    if (mapped >= 0 && char.IsLetter(c) && (GetKeyState(20) & 1) != 0)
                        mapped ^= 0x100;
                    return mapped;
                };
                return await VoiceChatDelivery.Send(
                    message,
                    paste,
                    focused,
                    text =>
                    {
                        var data = new DataObject();
                        data.SetData(DataFormats.UnicodeText, text);
                        Clipboard.SetDataObject(data, true, 5, 40);
                    },
                    map,
                    (code, up, unicode) => Key(code, up, unicode, layout),
                    ms => Task.Delay(ms),
                    stage);
            }
            finally { Interlocked.Exchange(ref sending, 0); }
        }

        static bool ModifiersHeld()
        {
            int[] keys = { 16, 17, 18, 91, 92 };
            for (int i = 0; i < keys.Length; i++)
                if ((GetAsyncKeyState(keys[i]) & 0x8000) != 0) return true;
            return false;
        }
    }
}
