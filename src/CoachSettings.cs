using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Text;
using System.Windows.Forms;

namespace Arthur.LmuOverlay
{
    public sealed partial class Controller
    {
        readonly CoachAudioEngine coachAudio = new CoachAudioEngine();
        SpotterTracker spotterTracker;
        CoachTracker coachTracker;
        Label coachPiperStatus;
        Label coachLiveSummary;
        Label coachTipsFeed;
        PitButton coachInstallBtn;
        PitButton coachTestBtn;
        string coachInstallMessage = "";

        void PushCoachRuntimeOptions(double now)
        {
            IntPtr fg = Win32.GetForegroundWindow();
            bool gameVisible = IsGameVisibleForOverlay(fg, now);
            bool onTrack = gameVisible && OverlayVisibility.OnTrack(Current, now);
            bool active = settings.CoachEnabled;

            if (spotterTracker != null)
            {
                spotterTracker.UpdateOptions(new SpotterRuntimeOptions
                {
                    Enabled = active,
                    VolumePercent = settings.CoachVolume,
                    AllowAudioPlayback = active && onTrack,
                    LateralSpotter = true,
                    AccidentsAndFlags = true,
                    BlueFlagMulticlass = true,
                    TrackLimitsAndDamage = true
                });
            }

            if (coachTracker != null)
            {
                coachTracker.UpdateOptions(new CoachRuntimeOptions
                {
                    Enabled = active,
                    Mode = CoachMode.Auto,
                    VolumePercent = settings.CoachVolume,
                    TopicLockupAndBias = true,
                    TopicTrailAbsAndPoint = true,
                    TopicExitAndCoast = true,
                    TopicTyres = true,
                    AllowAudioPlayback = active && onTrack
                });
            }
        }

        void UpdateCoachStatusText()
        {
            if (coachPiperStatus == null) return;

            string wantedVoice = PiperVoiceCatalog.NormalizeId(settings.CoachVoiceId);
            string friendlyWanted = PiperVoiceCatalog.FriendlyName(wantedVoice);
            bool wantedInstalled = PiperVoiceEngine.IsVoiceInstalled(wantedVoice);
            bool enginePresent = File.Exists(Path.Combine(PiperVoiceEngine.InstallDirectory, "piper.exe"));
            bool installing = PiperVoiceEngine.IsInstalling;
            if (coachInstallBtn != null)
            {
                coachInstallBtn.Enabled = !installing;
                coachInstallBtn.Kind = (!wantedInstalled && !installing) ? PitButtonKind.Primary : PitButtonKind.Secondary;
                coachInstallBtn.Text = installing
                    ? "Baixando voz..."
                    : (wantedInstalled ? "Reinstalar voz" : (enginePresent ? "Baixar voz (~63 MB)" : "Baixar voz (~85 MB)"));
            }

            if (installing && !string.IsNullOrEmpty(coachInstallMessage))
            {
                coachPiperStatus.Text = coachInstallMessage;
                coachPiperStatus.ForeColor = Theme.Accent;
            }
            else if (!string.IsNullOrEmpty(coachInstallMessage))
            {
                coachPiperStatus.Text = coachInstallMessage;
                coachPiperStatus.ForeColor = PiperVoiceEngine.IsInstalled ? Theme.Throttle : Theme.Brake;
            }
            else if (!wantedInstalled && PiperVoiceEngine.IsInstalled)
            {
                coachPiperStatus.Text = "Voz " + friendlyWanted + " ainda não baixada — usando " + PiperVoiceCatalog.FriendlyName(PiperVoiceEngine.InstalledVoiceName) + " até baixar.";
                coachPiperStatus.ForeColor = Theme.Accent;
            }
            else
            {
                coachPiperStatus.Text = coachAudio.EngineSummary;
                coachPiperStatus.ForeColor = PiperVoiceEngine.IsInstalled ? Theme.Throttle : Theme.Accent;
            }

            if (coachLiveSummary != null)
            {
                var st = Current != null ? Current.Coach : null;
                var sp = Current != null ? Current.Spotter : null;
                if (!settings.CoachEnabled)
                {
                    coachLiveSummary.Text = "Coach IA e Spotter desativados. Ative acima para receber orientações em tempo real na pista.";
                    coachLiveSummary.ForeColor = Theme.Muted;
                }
                else if (Current != null && Current.Connected && ((st != null && st.Active) || (sp != null && sp.Active)))
                {
                    string modeTxt = st != null && st.Active ? st.EffectiveModeLabel : "AUTO";
                    int curves = st != null ? st.CornersAnalyzedSession : 0;
                    int fl = st != null ? st.FrontLocksStint : 0;
                    int rl = st != null ? st.RearLocksStint : 0;
                    int tips = st != null ? st.TipsSpokenSession : 0;
                    int spCalls = sp != null ? sp.CallsSpokenSession : 0;
                    coachLiveSummary.Text = "Modo: " + modeTxt
                        + "  •  Curvas: " + curves
                        + "  •  Travamentos (D/T): " + fl + "/" + rl
                        + "  •  Coach: " + tips
                        + "  •  Spotter: " + spCalls;
                    coachLiveSummary.ForeColor = Theme.Text;
                }
                else
                {
                    int previewMode = CoachMode.ResolveEffective(CoachMode.Auto, Current != null ? Current.Session : 0);
                    coachLiveSummary.Text = "Aguardando saída para a pista no LMU  •  Coach + Spotter: ATIVOS (" + CoachMode.ShortLabel(previewMode) + ")";
                    coachLiveSummary.ForeColor = Theme.Muted;
                }
            }

            if (coachTipsFeed != null)
            {
                var merged = new List<CoachTip>();
                if (spotterTracker != null) merged.AddRange(spotterTracker.GetRecentCalls());
                if (coachTracker != null) merged.AddRange(coachTracker.GetRecentTips());
                merged.Sort((a, b) =>
                {
                    int cmp = b.CreatedAtUtcTicks.CompareTo(a.CreatedAtUtcTicks);
                    return cmp != 0 ? cmp : b.CreatedAt.CompareTo(a.CreatedAt);
                });

                if (merged.Count == 0)
                {
                    coachTipsFeed.Text = "Nenhum aviso ainda nesta sessão.\nEntre na pista no LMU para ouvir o Spotter (carros ao lado, bandeiras e acidentes) e o Coach (freio, balanço e pneus).";
                    coachTipsFeed.ForeColor = Theme.Muted;
                }
                else
                {
                    var sb = new StringBuilder();
                    int limit = Math.Min(6, merged.Count);
                    for (int i = 0; i < limit; i++)
                    {
                        var t = merged[i];
                        if (i > 0) sb.Append('\n');
                        sb.Append('[').Append(t.TimeLabel).Append(" · ").Append(t.Category).Append("] ").Append(t.Message);
                    }
                    coachTipsFeed.Text = sb.ToString();
                    coachTipsFeed.ForeColor = Theme.Text;
                }
            }
        }

        void StartPiperVoiceInstall()
        {
            if (PiperVoiceEngine.IsInstalling) return;
            string voiceId = PiperVoiceCatalog.NormalizeId(settings.CoachVoiceId);
            coachInstallMessage = "Iniciando download da voz " + PiperVoiceCatalog.FriendlyName(voiceId) + "...";
            UpdateCoachStatusText();

            PiperVoiceEngine.StartInstallVoiceAsync(
                voiceId,
                progress =>
                {
                    if (IsDisposed || !IsHandleCreated) return;
                    try
                    {
                        BeginInvoke((Action)delegate
                        {
                            coachInstallMessage = progress;
                            UpdateCoachStatusText();
                        });
                    }
                    catch { }
                },
                (ok, msg) =>
                {
                    if (ok && settings.CoachEnabled)
                        PiperVoiceEngine.PrewarmSpotterBankAsync();
                    if (IsDisposed || !IsHandleCreated) return;
                    try
                    {
                        BeginInvoke((Action)delegate
                        {
                            coachInstallMessage = msg;
                            saved.Text = msg;
                            UpdateCoachStatusText();
                        });
                    }
                    catch { }
                });
        }

        void BuildCoachPage(SettingsPage page)
        {
            PageHeading(
                page,
                "05 · COACH IA E SPOTTER",
                "Coach IA e Spotter",
                "Avisos por voz em português: carros ao lado, bandeiras, acidentes e dicas de pilotagem na pista.");

            // Card 1: Clean single master toggle + Neural Voice selector + Volume + Test
            var mainCard = new SettingsCard { Height = 264, AccentTop = true, Margin = new Padding(0, 0, 0, 14) };
            page.Controls.Add(mainCard);
            var vGrid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 6, BackColor = Theme.Surface, Margin = new Padding(0) };
            vGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 42));
            vGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 58));
            foreach (int h in new[] { 38, 38, 38, 32, 34, 46 }) vGrid.RowStyles.Add(new RowStyle(SizeType.Absolute, h));
            mainCard.Controls.Add(vGrid);

            var enableChk = Check("Ativar Coach IA e Spotter na pista", settings.CoachEnabled, v =>
            {
                settings.CoachEnabled = v;
                settings.SpotterEnabled = v;
                if (!v) coachAudio.CancelCoachOnly();
                else if (PiperVoiceEngine.IsInstalled) PiperVoiceEngine.PrewarmSpotterBankAsync();
                Changed();
                UpdateCoachStatusText();
            });
            enableChk.Dock = DockStyle.Fill;
            enableChk.Font = new Font(Theme.BodyFont, 10.6f, FontStyle.Bold);
            vGrid.Controls.Add(enableChk, 0, 0);
            vGrid.SetColumnSpan(enableChk, 2);

            var voiceSelect = SettingsUi.Select("Voz em português");
            voiceSelect.Items.AddRange(PiperVoiceCatalog.DisplayNames);
            voiceSelect.SelectedIndex = PiperVoiceCatalog.IndexOf(settings.CoachVoiceId);
            voiceSelect.SelectedIndexChanged += delegate
            {
                string chosen = PiperVoiceCatalog.VoiceIdAt(voiceSelect.SelectedIndex);
                string friendly = PiperVoiceCatalog.FriendlyName(chosen);
                settings.CoachVoiceId = chosen;
                coachInstallMessage = "";
                PiperVoiceEngine.SelectedVoiceId = chosen;
                if (PiperVoiceEngine.IsVoiceInstalled(chosen))
                {
                    if (settings.CoachEnabled) PiperVoiceEngine.PrewarmSpotterBankAsync();
                    saved.Text = "Voz trocada para " + friendly + ".";
                }
                else
                {
                    saved.Text = "Voz " + friendly + " ainda não baixada — clique em 'Baixar voz'.";
                }
                Changed();
                UpdateCoachStatusText();
            };
            AddDeltaRow(vGrid, 1, "Voz em português", voiceSelect);

            var volNum = Number(settings.CoachVolume, 10, 100, 5, v =>
            {
                settings.CoachVolume = v;
                Changed();
            }, "Volume da voz do Coach e Spotter em porcentagem");
            AddDeltaRow(vGrid, 2, "Volume da voz (%)", volNum);

            var presetNote = Label("Ajusta automaticamente os avisos para Treino, Qualificação (sem carros-fantasma) ou Corrida.", 30);
            presetNote.ForeColor = Theme.Muted;
            presetNote.Font = new Font(Theme.BodyFont, 8.4f);
            presetNote.Dock = DockStyle.Fill;
            vGrid.Controls.Add(presetNote, 0, 3);
            vGrid.SetColumnSpan(presetNote, 2);

            coachPiperStatus = Label("", 32);
            coachPiperStatus.Font = new Font(Theme.BodyFont, 8.8f, FontStyle.Bold);
            coachPiperStatus.Dock = DockStyle.Fill;
            vGrid.Controls.Add(coachPiperStatus, 0, 4);
            vGrid.SetColumnSpan(coachPiperStatus, 2);

            var vActions = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, BackColor = Theme.Surface, Padding = new Padding(0, 4, 0, 0) };
            coachTestBtn = Button("Testar Coach", () =>
            {
                saved.Text = "Reproduzindo frase de teste do Coach...";
                coachAudio.PreviewTest(settings.CoachVolume);
            }, PitButtonKind.Primary);
            vActions.Controls.Add(coachTestBtn);
            vActions.Controls.Add(Button("Testar Spotter", () =>
            {
                saved.Text = "Reproduzindo sequência do Spotter...";
                coachAudio.PreviewSpotterSequence(settings.CoachVolume);
            }, PitButtonKind.Secondary));
            coachInstallBtn = Button("Baixar voz (~85 MB)", StartPiperVoiceInstall, PitButtonKind.Secondary);
            vActions.Controls.Add(coachInstallBtn);
            vGrid.Controls.Add(vActions, 0, 5);
            vGrid.SetColumnSpan(vActions, 2);

            // Card 2: Compact Live Recent Alerts Feed
            var feedCard = new SettingsCard { Height = 232, Margin = new Padding(0, 0, 0, 14) };
            page.Controls.Add(feedCard);
            var fGrid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 4, BackColor = Theme.Surface, Margin = new Padding(0) };
            fGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 60));
            fGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 40));
            foreach (int h in new[] { 26, 26, 118, 34 }) fGrid.RowStyles.Add(new RowStyle(SizeType.Absolute, h));
            feedCard.Controls.Add(fGrid);

            var fTitle = Label("Últimos avisos do Spotter e Coach (ao vivo)", 24);
            fTitle.Font = new Font(Theme.BodyFont, 10.5f, FontStyle.Bold);
            fTitle.Dock = DockStyle.Fill;
            fGrid.Controls.Add(fTitle, 0, 0);
            fGrid.SetColumnSpan(fTitle, 2);

            coachLiveSummary = Label("", 24);
            coachLiveSummary.Font = new Font(Theme.BodyFont, 8.8f, FontStyle.Bold);
            coachLiveSummary.Dock = DockStyle.Fill;
            fGrid.Controls.Add(coachLiveSummary, 0, 1);
            fGrid.SetColumnSpan(coachLiveSummary, 2);

            coachTipsFeed = Label("", 114);
            coachTipsFeed.Font = new Font(Theme.BodyFont, 8.7f);
            coachTipsFeed.ForeColor = Theme.Muted;
            coachTipsFeed.Dock = DockStyle.Fill;
            fGrid.Controls.Add(coachTipsFeed, 0, 2);
            fGrid.SetColumnSpan(coachTipsFeed, 2);

            var feedActions = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, BackColor = Theme.Surface, Padding = new Padding(0, 2, 0, 0) };
            feedActions.Controls.Add(Button("Limpar histórico", () =>
            {
                if (coachTracker != null) coachTracker.ClearRecentTips();
                if (spotterTracker != null) spotterTracker.ClearRecentCalls();
                UpdateCoachStatusText();
            }, PitButtonKind.Subtle));
            fGrid.Controls.Add(feedActions, 0, 3);
            fGrid.SetColumnSpan(feedActions, 2);

            UpdateCoachStatusText();
        }
    }
}
