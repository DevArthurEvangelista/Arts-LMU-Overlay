using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Arthur.LmuOverlay
{
    public sealed partial class Controller
    {
        readonly VoiceDictation voiceDictation = new VoiceDictation();
        Label voiceState;
        Label voiceModelBadge;
        Label voicePtEnBindLabel, voicePtBindLabel, voiceEnBindLabel;
        PitButton voiceDownloadModelBtn;
        ComboBox voiceMicrophone;
        ComboBox voiceLanguage;
        bool voiceReleased, voiceCapturing, voicePreviouslyDown, voiceRecordingWasValid;
        bool voiceStartedWithKeyboard, voiceStopRequested, voiceStopStalled, voiceSending;
        bool voiceModelDownloading, voicePendingMain, voicePendingWithKey;
        WebClient activeModelDownload;
        int voiceCaptureTarget; // 0 = main, 1 = pt-en, 2 = pt, 3 = en
        int voiceActiveTriggerSlot; // 0 = main (supports tap-to-cycle), 1 = pt-en, 2 = pt, 3 = en
        string voiceActiveRunMode = VoiceMode.PtToEn;
        double voiceCaptureUntil, voiceStarted, voiceStopAt, voicePendingSince;

        void PostUi(Action action)
        {
            if (IsDisposed || !IsHandleCreated) return;
            try { BeginInvoke((Action)(() => { if (!IsDisposed) action(); })); }
            catch (ObjectDisposedException) { }
            catch (InvalidOperationException) { }
        }

        void CancelModelDownload()
        {
            var dl = activeModelDownload;
            activeModelDownload = null;
            voiceModelDownloading = false;
            if (dl != null)
            {
                try { dl.CancelAsync(); } catch { }
                try { dl.Dispose(); } catch { }
            }
        }

        [DllImport("user32.dll")]
        static extern short GetAsyncKeyState(int key);

        static bool Held(int key)
        {
            return key > 0 && (GetAsyncKeyState(key) & 0x8000) != 0;
        }

        static bool KeyComboDown(int key, int mods)
        {
            if (!Held(key)) return false;
            bool ctrl = Held(17), alt = Held(18), shift = Held(16);
            return ctrl == ((mods & 2) != 0) && alt == ((mods & 1) != 0) && shift == ((mods & 4) != 0);
        }

        static Color VoiceModeColor(string mode)
        {
            string norm = VoiceMode.Normalize(mode);
            if (norm == VoiceMode.PtToEn) return Theme.Accent;
            if (norm == VoiceMode.Pt) return Theme.Throttle;
            return Color.FromArgb(94, 201, 255);
        }

        static int VoiceModeToComboIndex(string mode)
        {
            string norm = VoiceMode.Normalize(mode);
            if (norm == VoiceMode.PtToEn) return 0;
            if (norm == VoiceMode.Pt) return 1;
            return 2;
        }

        static string ComboIndexToVoiceMode(int index)
        {
            if (index == 0) return VoiceMode.PtToEn;
            if (index == 1) return VoiceMode.Pt;
            return VoiceMode.En;
        }

        void SyncVoiceModeDropdown()
        {
            if (voiceLanguage == null || voiceLanguage.IsDisposed) return;
            int idx = VoiceModeToComboIndex(settings.VoiceLanguage);
            if (voiceLanguage.SelectedIndex != idx)
            {
                bool prev = suppress;
                suppress = true;
                try { voiceLanguage.SelectedIndex = idx; }
                finally { suppress = prev; }
            }
        }

        void ShowVoice(string title, string detail, Color color, double seconds)
        {
            if (IsGameForeground(Win32.GetForegroundWindow(), Now))
                voiceOverlay.Display(title, detail, color, seconds);
            else
                voiceOverlay.Clear();
            UpdateVoiceState(title + " • " + detail);
        }

        void VoiceOverlayExpired(string previous)
        {
            voiceRecordingWasValid = false;
            if (!string.IsNullOrEmpty(previous) && previous.StartsWith("Ouvindo") && voiceDictation.Recording)
            {
                voiceStopRequested = true;
                voiceStopAt = Now;
                voiceDictation.Cancel();
            }
            UpdateVoiceState(!string.IsNullOrEmpty(previous) && previous.StartsWith("Ouvindo")
                ? "Gravação encerrada: jogo sem foco ou tempo esgotado."
                : "Transcrição interrompida: jogo sem foco ou limite de tempo.");
        }

        void ResolveBundledWhisperPaths()
        {
            string appWhisperDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Whisper");
            string localWhisperDir = Path.Combine(AppSettings.DirectoryPath, "Whisper");

            string bundledExe = Path.Combine(appWhisperDir, "whisper-cli.exe");
            string localExe = Path.Combine(localWhisperDir, "whisper-cli.exe");
            if (File.Exists(bundledExe)) settings.VoiceWhisperExecutable = bundledExe;
            else if (File.Exists(localExe)) settings.VoiceWhisperExecutable = localExe;
            else if (string.IsNullOrWhiteSpace(settings.VoiceWhisperExecutable) || !File.Exists(settings.VoiceWhisperExecutable))
                settings.VoiceWhisperExecutable = bundledExe;

            string bundledMulti = Path.Combine(appWhisperDir, VoiceMode.MultilingualModelFileName);
            string localMulti = Path.Combine(localWhisperDir, VoiceMode.MultilingualModelFileName);
            string bundledEn = Path.Combine(appWhisperDir, "ggml-small.en.bin");
            if (File.Exists(bundledMulti)) settings.VoiceWhisperModel = bundledMulti;
            else if (File.Exists(localMulti)) settings.VoiceWhisperModel = localMulti;
            else if (!string.IsNullOrWhiteSpace(settings.VoiceWhisperModel) && File.Exists(settings.VoiceWhisperModel))
            {
                // Preserve valid user-installed local model path
            }
            else if (File.Exists(bundledEn)) settings.VoiceWhisperModel = bundledEn;
            else settings.VoiceWhisperModel = bundledMulti;

            // Automatic typing is the fixed default delivery mode.
            settings.VoiceChatPaste = false;
        }

        void UpdateVoiceModelBadge()
        {
            if (voiceModelBadge == null) return;
            ResolveBundledWhisperPaths();
            string path = settings.VoiceWhisperModel ?? "";
            bool exists = !string.IsNullOrWhiteSpace(path) && File.Exists(path);
            bool englishOnly = VoiceMode.IsEnglishOnlyModel(path);
            if (!exists)
            {
                voiceModelBadge.Text = "Pacote de voz PT/EN não instalado (~488 MB, baixado só 1 vez).";
                voiceModelBadge.ForeColor = Theme.Fuel;
            }
            else if (englishOnly)
            {
                voiceModelBadge.Text = "Pacote atual é só em inglês — baixe o pacote PT/EN para falar em português.";
                voiceModelBadge.ForeColor = Theme.Fuel;
            }
            else
            {
                voiceModelBadge.Text = "Reconhecimento de voz pronto (funciona offline em PT e EN).";
                voiceModelBadge.ForeColor = Theme.Throttle;
            }
            if (voiceDownloadModelBtn != null && !voiceModelDownloading)
            {
                voiceDownloadModelBtn.Visible = !exists || englishOnly;
                voiceDownloadModelBtn.Text = "Baixar pacote PT/EN";
                voiceDownloadModelBtn.Enabled = true;
            }
        }

        void UpdateDirectVoiceBindingLabels()
        {
            if (voicePtEnBindLabel != null)
                voicePtEnBindLabel.Text = "PT → EN (fala PT, sai EN): " + FormatVoiceSlotBinding(1);
            if (voicePtBindLabel != null)
                voicePtBindLabel.Text = "PT → PT (fala PT, sai PT): " + FormatVoiceSlotBinding(2);
            if (voiceEnBindLabel != null)
                voiceEnBindLabel.Text = "EN → EN (fala EN, sai EN): " + FormatVoiceSlotBinding(3);
        }

        string FormatVoiceSlotBinding(int slot)
        {
            TrainingWheelBinding wb = GetVoiceWheelBinding(slot);
            int key, mods;
            GetVoiceKeyBinding(slot, out key, out mods);
            string wStr = wb == null ? "sem botão" : wb.ToString();
            string kStr = key == 0 ? "sem tecla" : KeyCapture.Display(key, mods);
            return wStr + " / " + kStr;
        }

        TrainingWheelBinding GetVoiceWheelBinding(int slot)
        {
            if (slot == 1) return settings.VoicePtEnButton;
            if (slot == 2) return settings.VoicePtButton;
            if (slot == 3) return settings.VoiceEnButton;
            return settings.VoiceChatButton;
        }

        void SetVoiceWheelBinding(int slot, TrainingWheelBinding binding)
        {
            if (slot == 1) settings.VoicePtEnButton = binding;
            else if (slot == 2) settings.VoicePtButton = binding;
            else if (slot == 3) settings.VoiceEnButton = binding;
            else settings.VoiceChatButton = binding;
        }

        void GetVoiceKeyBinding(int slot, out int key, out int mods)
        {
            if (slot == 1) { key = settings.VoicePtEnKey; mods = settings.VoicePtEnModifiers; }
            else if (slot == 2) { key = settings.VoicePtKey; mods = settings.VoicePtModifiers; }
            else if (slot == 3) { key = settings.VoiceEnKey; mods = settings.VoiceEnModifiers; }
            else { key = settings.VoiceChatKey; mods = settings.VoiceChatModifiers; }
        }

        void SetVoiceKeyBinding(int slot, int key, int mods)
        {
            if (slot == 1) { settings.VoicePtEnKey = key; settings.VoicePtEnModifiers = mods; }
            else if (slot == 2) { settings.VoicePtKey = key; settings.VoicePtModifiers = mods; }
            else if (slot == 3) { settings.VoiceEnKey = key; settings.VoiceEnModifiers = mods; }
            else { settings.VoiceChatKey = key; settings.VoiceChatModifiers = mods; }
        }

        static string SlotModeName(int slot)
        {
            if (slot == 1) return "PT → EN";
            if (slot == 2) return "PT → PT";
            if (slot == 3) return "EN → EN";
            return "Principal";
        }

        void StartVoiceWheelCapture(int slot)
        {
            voiceCaptureTarget = slot;
            voiceCapturing = true;
            voiceReleased = false;
            voiceCaptureUntil = Now + 20;
            wheel.Refresh();
            UpdateVoiceState("Solte todos os botões e pressione o botão no volante para [" + SlotModeName(slot) + "] (20 s).");
        }

        void DownloadMultilingualModel()
        {
            if (voiceModelDownloading) return;
            // Always download into %LOCALAPPDATA%\ArthurLMUOverlay\Whisper so it works without admin rights
            // and survives app updates or reinstalls without redownloading 488 MB!
            string dir = Path.Combine(AppSettings.DirectoryPath, "Whisper");
            string dest = Path.Combine(dir, VoiceMode.MultilingualModelFileName);
            string tmp = dest + ".tmp";

            voiceModelDownloading = true;
            if (voiceDownloadModelBtn != null)
            {
                voiceDownloadModelBtn.Enabled = false;
                voiceDownloadModelBtn.Text = "Baixando 0%…";
            }
            if (voiceModelBadge != null)
            {
                voiceModelBadge.Text = "Baixando pacote de voz PT/EN (~488 MB)…";
                voiceModelBadge.ForeColor = Theme.Accent;
            }

            try
            {
                Directory.CreateDirectory(dir);
                ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072 | SecurityProtocolType.Tls12;
                var client = new WebClient();
                activeModelDownload = client;
                client.Headers.Add("User-Agent", "ArtsLMUOverlay/0.14");
                int lastPct = -1;
                double lastUiAt = -1;
                client.DownloadProgressChanged += delegate(object s, DownloadProgressChangedEventArgs e)
                {
                    int pct = e.ProgressPercentage;
                    double t = Now;
                    if (pct == lastPct || (pct < 100 && t - lastUiAt < 0.15)) return;
                    lastPct = pct;
                    lastUiAt = t;
                    long mb = e.BytesReceived / (1024 * 1024);
                    PostUi(() =>
                    {
                        if (voiceDownloadModelBtn != null) voiceDownloadModelBtn.Text = "Baixando " + pct + "%…";
                        if (voiceModelBadge != null) voiceModelBadge.Text = "Baixando pacote de voz PT/EN: " + pct + "% (" + mb + " MB)…";
                    });
                };
                client.DownloadFileCompleted += delegate(object s, System.ComponentModel.AsyncCompletedEventArgs e)
                {
                    if (activeModelDownload == client) activeModelDownload = null;
                    client.Dispose();
                    if (e.Cancelled)
                    {
                        try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
                        return;
                    }
                    PostUi(() =>
                    {
                        voiceModelDownloading = false;
                        if (e.Error != null)
                        {
                            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
                            UpdateVoiceModelBadge();
                            UpdateVoiceState("Falha ao baixar pacote de voz: " + e.Error.Message);
                            return;
                        }
                        try
                        {
                            if (File.Exists(dest)) File.Delete(dest);
                            File.Move(tmp, dest);
                            settings.VoiceWhisperModel = dest;
                            QueueSave();
                            UpdateVoiceModelBadge();
                            UpdateVoiceState("Pacote de voz PT/EN instalado e pronto para uso offline!");
                        }
                        catch (Exception ex)
                        {
                            UpdateVoiceModelBadge();
                            UpdateVoiceState("Erro ao salvar pacote de voz: " + ex.Message);
                        }
                    });
                };
                client.DownloadFileAsync(new Uri(VoiceMode.MultilingualModelUrl), tmp);
            }
            catch (Exception ex)
            {
                activeModelDownload = null;
                voiceModelDownloading = false;
                UpdateVoiceModelBadge();
                UpdateVoiceState("Não foi possível iniciar o download: " + ex.Message);
            }
        }

        void BuildVoiceChatPage(SettingsPage page)
        {
            PageHeading(page, "03 · RÁDIO POR VOZ", "Chat por Voz no LMU", "Fale no microfone e o texto é digitado no chat do LMU (com tradução PT → EN offline).");

            // Card 1: Quick Setup + 3 Modes + Multilingual Model Status
            var mainCard = new SettingsCard { Height = 362, AccentTop = true, Margin = new Padding(0, 0, 0, 14) };
            page.Controls.Add(mainCard);
            var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 7, BackColor = Theme.Surface, Margin = new Padding(0) };
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 36));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 64));
            foreach (int h in new[] { 34, 38, 38, 44, 52, 26, 82 }) grid.RowStyles.Add(new RowStyle(SizeType.Absolute, h));
            mainCard.Controls.Add(grid);

            var enableToggle = Check("Ativar chat por voz na pista", settings.VoiceChatEnabled, v =>
            {
                settings.VoiceChatEnabled = v;
                if (!v)
                {
                    voiceRecordingWasValid = false;
                    voiceDictation.Cancel();
                    voiceOverlay.Clear();
                }
                Changed();
            });
            enableToggle.Dock = DockStyle.Fill;
            enableToggle.Font = new Font(Theme.BodyFont, 10.5f, FontStyle.Bold);
            grid.Controls.Add(enableToggle, 0, 0);
            grid.SetColumnSpan(enableToggle, 2);

            var micLbl = Label("Microfone", 30);
            micLbl.ForeColor = Theme.Muted;
            micLbl.Dock = DockStyle.Fill;
            grid.Controls.Add(micLbl, 0, 1);
            voiceMicrophone = SettingsUi.Select("Microfone para chat por voz");
            voiceMicrophone.Margin = new Padding(0, 4, 0, 4);
            grid.Controls.Add(voiceMicrophone, 1, 1);
            try
            {
                foreach (string item in VoiceDictation.Microphones()) voiceMicrophone.Items.Add(item);
                int index = settings.VoiceMicrophone + 1;
                if (index >= 0 && index < voiceMicrophone.Items.Count)
                    voiceMicrophone.SelectedIndex = index;
                else
                {
                    voiceMicrophone.SelectedIndex = 0;
                    settings.VoiceMicrophone = -1;
                }
            }
            catch (Exception e)
            {
                voiceMicrophone.Items.Add("Dispositivo indisponível: " + e.Message);
                voiceMicrophone.SelectedIndex = 0;
            }
            voiceMicrophone.SelectedIndexChanged += delegate { settings.VoiceMicrophone = voiceMicrophone.SelectedIndex - 1; QueueSave(); };

            var langLbl = Label("Idioma e tradução", 30);
            langLbl.ForeColor = Theme.Muted;
            langLbl.Dock = DockStyle.Fill;
            grid.Controls.Add(langLbl, 0, 2);
            voiceLanguage = SettingsUi.Select("Modo de idioma e tradução por voz");
            voiceLanguage.Items.AddRange(new object[]
            {
                "Falar Português → Traduzir para Inglês (PT → EN)",
                "Falar Português → Enviar em Português (PT → PT)",
                "Falar Inglês → Enviar em Inglês (EN → EN)"
            });
            voiceLanguage.SelectedIndex = VoiceModeToComboIndex(settings.VoiceLanguage);
            voiceLanguage.Margin = new Padding(0, 4, 0, 4);
            voiceLanguage.SelectedIndexChanged += delegate
            {
                if (suppress) return;
                settings.VoiceLanguage = ComboIndexToVoiceMode(voiceLanguage.SelectedIndex);
                QueueSave();
                UpdateVoiceState("Modo ativo: " + VoiceMode.ShortBadge(settings.VoiceLanguage) + " (" + VoiceMode.HintText(settings.VoiceLanguage) + ").");
            };
            grid.Controls.Add(voiceLanguage, 1, 2);

            var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, BackColor = Theme.Surface, Padding = new Padding(0, 4, 0, 0) };
            actions.Controls.Add(Button("Vincular botão do volante", () => StartVoiceWheelCapture(0), PitButtonKind.Primary));
            actions.Controls.Add(Button("Vincular tecla", () => BindVoiceKey(0), PitButtonKind.Secondary));
            actions.Controls.Add(Button("Limpar", () =>
            {
                voiceCapturing = false;
                settings.VoiceChatButton = null;
                settings.VoiceChatKey = 0;
                settings.VoiceChatModifiers = 0;
                QueueSave();
                UpdateVoiceState("Vínculos do botão principal removidos.");
            }, PitButtonKind.Subtle));
            grid.Controls.Add(actions, 0, 3);
            grid.SetColumnSpan(actions, 2);

            var modelRow = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, BackColor = Theme.Surface, Margin = new Padding(0) };
            modelRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 65));
            modelRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 35));
            voiceModelBadge = Label("", 46);
            voiceModelBadge.Dock = DockStyle.Fill;
            voiceModelBadge.Font = new Font(Theme.BodyFont, 8.6f);
            modelRow.Controls.Add(voiceModelBadge, 0, 0);
            voiceDownloadModelBtn = Button("Baixar pacote PT/EN", DownloadMultilingualModel, PitButtonKind.Primary);
            voiceDownloadModelBtn.Anchor = AnchorStyles.Right;
            voiceDownloadModelBtn.MinimumSize = new Size(176, 32);
            voiceDownloadModelBtn.Height = 32;
            modelRow.Controls.Add(voiceDownloadModelBtn, 1, 0);
            grid.Controls.Add(modelRow, 0, 4);
            grid.SetColumnSpan(modelRow, 2);

            var usageHint = Label("Na pista: segure o botão para falar e solte para enviar  •  Toque rápido troca PT→EN / PT→PT / EN→EN.", 24);
            usageHint.Dock = DockStyle.Fill;
            usageHint.ForeColor = Theme.Accent;
            usageHint.Font = new Font(Theme.BodyFont, 8.4f, FontStyle.Bold);
            grid.Controls.Add(usageHint, 0, 5);
            grid.SetColumnSpan(usageHint, 2);

            voiceState = Label("", 78);
            voiceState.Dock = DockStyle.Fill;
            voiceState.ForeColor = Theme.Muted;
            voiceState.Font = new Font(Theme.BodyFont, 8.6f);
            grid.Controls.Add(voiceState, 0, 6);
            grid.SetColumnSpan(voiceState, 2);
            UpdateVoiceModelBadge();
            UpdateVoiceState("Vincule um botão do volante ou uma tecla acima para começar.");

            // Card 2 (Collapsible): Optional Direct Shortcuts per Mode
            var directCard = new SettingsCard { Height = 198, Margin = new Padding(0, 0, 0, 14) };
            var directGrid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 4, BackColor = Theme.Surface, Margin = new Padding(0) };
            directGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 55));
            directGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 45));
            foreach (int rh in new[] { 28, 44, 44, 44 }) directGrid.RowStyles.Add(new RowStyle(SizeType.Absolute, rh));
            directCard.Controls.Add(directGrid);

            var dirHint = Label("Opcional: vincule botões/teclas dedicados se preferir acionar um idioma direto sem alternar modo.", 26);
            dirHint.ForeColor = Theme.Muted;
            dirHint.Font = new Font(Theme.BodyFont, 8.4f);
            dirHint.Dock = DockStyle.Fill;
            directGrid.Controls.Add(dirHint, 0, 0);
            directGrid.SetColumnSpan(dirHint, 2);

            voicePtEnBindLabel = AddDirectVoiceShortcutRow(directGrid, 1, 1);
            voicePtBindLabel = AddDirectVoiceShortcutRow(directGrid, 2, 2);
            voiceEnBindLabel = AddDirectVoiceShortcutRow(directGrid, 3, 3);
            UpdateDirectVoiceBindingLabels();

            AddCollapsibleSection(page, "Atalhos diretos opcionais por idioma (PT→EN / PT→PT / EN→EN)", directCard);

            voiceDictation.Completed += text =>
            {
                PostUi(async () =>
                {
                    if (!voiceRecordingWasValid || !settings.VoiceChatEnabled || !IsGameForeground(Win32.GetForegroundWindow(), Now))
                    {
                        AppLog.Write("Voz: transcrição concluída, envio cancelado; válida=" + voiceRecordingWasValid + "; habilitada=" + settings.VoiceChatEnabled + "; jogo em foco=" + IsGameForeground(Win32.GetForegroundWindow(), Now), null);
                        ShowVoice("Não enviado", "O jogo perdeu o foco durante a transcrição.", Color.OrangeRed, 5.0);
                        return;
                    }
                    string cleaned = VoiceTranscriptFilter.Clean(text);
                    if (cleaned.Length == 0)
                    {
                        AppLog.Write("Voz: áudio em branco / sem fala; envio ao chat bloqueado (bruto=" + (text ?? "") + ")", null);
                        ShowVoice("Voz não localizada", "Nenhuma fala foi detectada no áudio.", Theme.Fuel, 4.0);
                        return;
                    }
                    text = cleaned;
                    voiceSending = true;
                    voiceRecordingWasValid = false;
                    string badge = VoiceMode.ShortBadge(voiceActiveRunMode);
                    ShowVoice("Enviando • " + badge, "Preparando o teclado…", Color.DeepSkyBlue, 0.0);
                    AppLog.Write("Voz: início do envio; modo=" + badge + "; entrega=digitar; caracteres=" + text.Length, null);
                    try
                    {
                        bool sent = await VoiceChatKeys.SendAsync(
                            text,
                            () => !IsDisposed && settings.VoiceChatEnabled && OverlayVisibility.OnTrack(Current, Now) && IsGameForeground(Win32.GetForegroundWindow(), Now),
                            false,
                            stage =>
                            {
                                AppLog.Write("Voz: " + stage, null);
                                if (!IsDisposed && IsGameForeground(Win32.GetForegroundWindow(), Now))
                                    ShowVoice("Enviando • " + badge, stage, Color.DeepSkyBlue, 0.0);
                            });
                        if (!IsDisposed)
                        {
                            if (sent) ShowVoice("Concluído • " + badge, "Enviado: " + text, Color.FromArgb(73, 220, 155), 5.0);
                            else ShowVoice("Não enviado", "Envio interrompido. Veja o diagnóstico na configuração.", Color.OrangeRed, 5.0);
                        }
                    }
                    catch (Exception ex)
                    {
                        if (!IsDisposed)
                        {
                            ShowVoice("Falha no envio", ex.Message, Color.OrangeRed, 5.0);
                            AppLog.Write("Chat por voz", ex);
                        }
                    }
                    finally
                    {
                        voiceSending = false;
                        AppLog.Write("Voz: envio finalizado; botão liberado para nova gravação", null);
                    }
                });
            };
            voiceDictation.Error += message =>
            {
                PostUi(() =>
                {
                    if (message == "Áudio curto demais.")
                        ShowVoice("Voz não localizada", "Gravação curta demais; nenhuma fala detectada.", Theme.Fuel, 4.0);
                    else
                        ShowVoice("Falha na voz", message, Color.OrangeRed, 5.0);
                });
            };
        }

        Label AddDirectVoiceShortcutRow(TableLayoutPanel grid, int row, int slot)
        {
            var lbl = Label("", 34);
            lbl.Dock = DockStyle.Fill;
            lbl.Font = new Font(Theme.BodyFont, 8.8f);
            grid.Controls.Add(lbl, 0, row);

            var flow = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, BackColor = Theme.Surface, Padding = new Padding(0, 4, 0, 0) };
            var wBtn = Button("Volante", () => StartVoiceWheelCapture(slot), PitButtonKind.Secondary);
            wBtn.Height = 28; wBtn.MinimumSize = new Size(72, 28);
            var kBtn = Button("Tecla", () => BindVoiceKey(slot), PitButtonKind.Secondary);
            kBtn.Height = 28; kBtn.MinimumSize = new Size(64, 28);
            var cBtn = Button("Limpar", () =>
            {
                SetVoiceWheelBinding(slot, null);
                SetVoiceKeyBinding(slot, 0, 0);
                QueueSave();
                UpdateDirectVoiceBindingLabels();
                UpdateVoiceState("Atalho direto [" + SlotModeName(slot) + "] removido.");
            }, PitButtonKind.Subtle);
            cBtn.Height = 28; cBtn.MinimumSize = new Size(64, 28);
            flow.Controls.Add(wBtn);
            flow.Controls.Add(kBtn);
            flow.Controls.Add(cBtn);
            grid.Controls.Add(flow, 1, row);
            return lbl;
        }

        void BindVoiceKey(int slot)
        {
            capturing = true;
            bool hadTop = TopMost;
            TopMost = false;
            try
            {
                using (var dialog = new KeyCapture { TopMost = true })
                {
                    if (dialog.ShowDialog(this) == DialogResult.OK)
                    {
                        if (dialog.SelectedKey == settings.HotkeyKey && dialog.SelectedModifiers == settings.HotkeyModifiers)
                        {
                            UpdateVoiceState("Essa tecla já oculta os painéis. Escolha outra.");
                            return;
                        }
                        for (int other = 0; other <= 3; other++)
                        {
                            if (other == slot) continue;
                            int ok, om;
                            GetVoiceKeyBinding(other, out ok, out om);
                            if (ok != 0 && ok == dialog.SelectedKey && om == dialog.SelectedModifiers)
                            {
                                UpdateVoiceState("Essa tecla já está vinculada ao modo [" + SlotModeName(other) + "]. Escolha outra.");
                                return;
                            }
                        }
                        SetVoiceKeyBinding(slot, dialog.SelectedKey, dialog.SelectedModifiers);
                        QueueSave();
                        UpdateDirectVoiceBindingLabels();
                        UpdateVoiceState("Tecla vinculada para [" + SlotModeName(slot) + "].");
                    }
                }
            }
            finally { capturing = false; TopMost = hadTop; }
        }

        void UpdateVoiceState(string message)
        {
            if (voiceState != null)
            {
                voiceState.Text = (settings.VoiceChatButton == null ? "Sem botão" : settings.VoiceChatButton.ToString())
                    + " / "
                    + (settings.VoiceChatKey == 0 ? "sem tecla" : KeyCapture.Display(settings.VoiceChatKey, settings.VoiceChatModifiers))
                    + " • Modo: " + VoiceMode.ShortBadge(settings.VoiceLanguage)
                    + "\n" + message;
            }
        }

        bool IsVoiceSlotDown(int slot, System.Collections.Generic.List<WheelButton> buttons, out bool isKey, out bool wheelFound)
        {
            var wb = GetVoiceWheelBinding(slot);
            wheelFound = wb != null && buttons.Any(b => wb.Matches(b));
            bool wheelDown = wheelFound && buttons.Any(b => wb.Matches(b) && b.Pressed);
            int key, mods;
            GetVoiceKeyBinding(slot, out key, out mods);
            bool keyDown = KeyComboDown(key, mods);
            isKey = keyDown && !wheelDown;
            return wheelDown || keyDown;
        }

        bool AnyVoiceBindingConfigured()
        {
            return settings.VoiceChatButton != null || settings.VoiceChatKey != 0
                || settings.VoicePtEnButton != null || settings.VoicePtEnKey != 0
                || settings.VoicePtButton != null || settings.VoicePtKey != 0
                || settings.VoiceEnButton != null || settings.VoiceEnKey != 0;
        }

        string ResolveModeForSlot(int slot)
        {
            if (slot == 1) return VoiceMode.PtToEn;
            if (slot == 2) return VoiceMode.Pt;
            if (slot == 3) return VoiceMode.En;
            return VoiceMode.Normalize(settings.VoiceLanguage);
        }

        void PollVoiceChat(double now)
        {
            var buttons = wheel.ReadButtons(now);
            if (voiceCapturing)
            {
                if (now > voiceCaptureUntil || voiceState == null || !voiceState.Visible) { voiceCapturing = false; UpdateVoiceState("Vinculação cancelada."); }
                else if (Win32.GetForegroundWindow() == Handle)
                {
                    var pressed = buttons.Where(b => b.Pressed).ToList();
                    if (pressed.Count == 0 && buttons.Count > 0) voiceReleased = true;
                    if (voiceReleased && pressed.Count == 1)
                    {
                        var binding = TrainingWheelBinding.From(pressed[0]);
                        bool conflictOtherVoice = false;
                        for (int other = 0; other <= 3; other++)
                        {
                            if (other == voiceCaptureTarget) continue;
                            if (binding.Same(GetVoiceWheelBinding(other))) { conflictOtherVoice = true; break; }
                        }
                        if (binding.Same(settings.TrainingSaveButton) || binding.Same(settings.TrainingRestoreButton))
                            UpdateVoiceState("Este botão já controla o treino por trecho. Escolha outro.");
                        else if (conflictOtherVoice)
                            UpdateVoiceState("Este botão já está vinculado a outro modo de voz. Escolha outro.");
                        else
                        {
                            SetVoiceWheelBinding(voiceCaptureTarget, binding);
                            voiceCapturing = false;
                            QueueSave();
                            UpdateDirectVoiceBindingLabels();
                            UpdateVoiceState("Botão vinculado para [" + SlotModeName(voiceCaptureTarget) + "].");
                        }
                    }
                }
            }
            bool active = !voiceSending && !voiceCapturing && !voiceModelDownloading && settings.VoiceChatEnabled
                && AnyVoiceBindingConfigured()
                && voiceDictation.Available && !WindowInteractionPaused
                && OverlayVisibility.OnTrack(Current, now) && IsGameForeground(Win32.GetForegroundWindow(), now);

            // Check all 4 trigger slots (0 = main with tap-to-cycle, 1 = direct PT->EN, 2 = direct PT->PT, 3 = direct EN->EN)
            int pressedSlot = -1;
            bool pressedWithKey = false;
            for (int slot = 0; slot <= 3; slot++)
            {
                bool isKey, wFound;
                if (IsVoiceSlotDown(slot, buttons, out isKey, out wFound))
                {
                    pressedSlot = slot;
                    pressedWithKey = isKey;
                    break;
                }
            }
            bool anyDown = pressedSlot >= 0;

            if (voicePendingMain)
            {
                bool mainKey, mainWheelFound;
                bool mainDown = IsVoiceSlotDown(0, buttons, out mainKey, out mainWheelFound);
                if (!active || (!voicePendingWithKey && !mainWheelFound))
                {
                    voicePendingMain = false;
                }
                else if (!mainDown)
                {
                    voicePendingMain = false;
                    string nextMode = VoiceMode.Next(settings.VoiceLanguage);
                    settings.VoiceLanguage = nextMode;
                    SyncVoiceModeDropdown();
                    QueueSave();
                    ShowVoice("Modo de Voz: " + VoiceMode.ShortBadge(nextMode), VoiceMode.HintText(nextMode), VoiceModeColor(nextMode), 2.8);
                }
                else if (now - voicePendingSince >= 0.25)
                {
                    voicePendingMain = false;
                    StartVoiceRecordingForSlot(0, voicePendingWithKey, now);
                }
                voicePreviouslyDown = anyDown;
                return;
            }

            if (voiceDictation.Recording)
            {
                bool curIsKey, curWheelFound;
                bool curSlotDown = IsVoiceSlotDown(voiceActiveTriggerSlot, buttons, out curIsKey, out curWheelFound);
                if (voiceStopRequested)
                {
                    if (!voiceStopStalled && now - voiceStopAt > 3.0)
                    {
                        voiceStopStalled = true;
                        voiceRecordingWasValid = false;
                        voiceDictation.Cancel();
                        if (IsGameForeground(Win32.GetForegroundWindow(), now))
                            ShowVoice("Falha na captura", "O microfone não encerrou a gravação.", Color.OrangeRed, 5.0);
                    }
                }
                else if (!active || (!voiceStartedWithKeyboard && !curWheelFound) || now - voiceStarted > 12.0)
                {
                    voiceRecordingWasValid = false;
                    voiceStopRequested = true;
                    voiceStopAt = now;
                    voiceDictation.Cancel();
                    if (IsGameForeground(Win32.GetForegroundWindow(), now))
                        ShowVoice("Gravação cancelada", "Foco, dispositivo ou limite de 12 segundos.", Color.OrangeRed, 5.0);
                    else
                        voiceOverlay.Clear();
                }
                else if (!curSlotDown)
                {
                    voiceRecordingWasValid = true;
                    voiceStopRequested = true;
                    voiceStopAt = now;
                    voiceDictation.Stop();
                    string badge = VoiceMode.ShortBadge(voiceActiveRunMode);
                    string verb = voiceActiveRunMode == VoiceMode.PtToEn ? "Traduzindo" : "Transcrevendo";
                    ShowVoice(verb + " • " + badge, "Aguarde o reconhecimento da fala.", Color.DeepSkyBlue, 0.0);
                }
            }
            else if ((active & anyDown) && !voicePreviouslyDown)
            {
                if (pressedSlot == 0)
                {
                    voicePendingMain = true;
                    voicePendingWithKey = pressedWithKey;
                    voicePendingSince = now;
                }
                else
                {
                    StartVoiceRecordingForSlot(pressedSlot, pressedWithKey, now);
                }
            }
            voicePreviouslyDown = anyDown;
        }

        void StartVoiceRecordingForSlot(int pressedSlot, bool pressedWithKey, double now)
        {
            ResolveBundledWhisperPaths();
            string runMode = ResolveModeForSlot(pressedSlot);
            voiceDictation.ExecutablePath = settings.VoiceWhisperExecutable;
            voiceDictation.ModelPath = settings.VoiceWhisperModel;
            voiceDictation.Microphone = settings.VoiceMicrophone;
            voiceDictation.Language = runMode;
            if (voiceDictation.Start())
            {
                voiceRecordingWasValid = false;
                voiceStopRequested = voiceStopStalled = false;
                voiceActiveTriggerSlot = pressedSlot;
                voiceActiveRunMode = runMode;
                voiceStartedWithKeyboard = pressedWithKey;
                voiceStarted = now;
                string badge = VoiceMode.ShortBadge(runMode);
                string detail = pressedSlot == 0
                    ? "Segure para falar • toque rápido alterna o modo"
                    : "Atalho direto " + badge + " • solte para enviar";
                ShowVoice("Ouvindo • " + badge, detail, VoiceModeColor(runMode), 0.0);
            }
        }

        bool GameRunning()
        {
            if (Now - gameAliveChecked < 0.5) return gameAlive;
            gameAliveChecked = Now;
            gameAlive = false;
            IntPtr foundHwnd = IntPtr.Zero;
            foreach (var process in Process.GetProcessesByName("Le Mans Ultimate"))
            {
                using (process)
                {
                    try
                    {
                        if (foundHwnd == IntPtr.Zero && process.MainWindowHandle != IntPtr.Zero)
                            foundHwnd = process.MainWindowHandle;
                    }
                    catch { }
                    try
                    {
                        if (!process.HasExited)
                            gameAlive = true;
                    }
                    catch (InvalidOperationException) { }
                    catch (System.ComponentModel.Win32Exception)
                    {
                        // EAC / elevated process: process is alive even if HasExited access is restricted.
                        gameAlive = true;
                    }
                }
            }
            if (!gameAlive && Current != null && Current.Connected && Now - Current.ReadAt <= 2.0)
                gameAlive = true;
            cachedGameMainWindow = foundHwnd;
            return gameAlive;
        }
    }
}
