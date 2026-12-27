using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace Arthur.LmuOverlay
{
    public sealed partial class Controller
    {
        readonly BrakingAudioEngine brakingAudio = new BrakingAudioEngine();
        BrakingTracker brakingTracker;
        OverlayWindow brakingPanel;
        PitToggle cockpitBrakingToggle;
        PitToggle pageBrakingToggle;
        Label brakingLiveStatus;
        int brakingCatalogRevision;

        void SyncBrakingToggles()
        {
            bool prev = suppress;
            suppress = true;
            try
            {
                if (cockpitBrakingToggle != null && cockpitBrakingToggle.Checked != settings.BrakingWidget.Visible)
                    cockpitBrakingToggle.Checked = settings.BrakingWidget.Visible;
                if (pageBrakingToggle != null && pageBrakingToggle.Checked != settings.BrakingWidget.Visible)
                    pageBrakingToggle.Checked = settings.BrakingWidget.Visible;
            }
            finally { suppress = prev; }
        }

        void PushBrakingRuntimeOptions(double now)
        {
            if (brakingTracker == null) return;
            IntPtr fg = Win32.GetForegroundWindow();
            bool gameVisible = IsGameVisibleForOverlay(fg, now);
            bool enabled = settings.BrakingWidget != null && settings.BrakingWidget.Visible;
            bool canPlay = enabled
                && !visibility.ManuallyHidden
                && gameVisible
                && OverlayVisibility.OnTrack(Current, now);

            brakingTracker.UpdateOptions(new BrakingRuntimeOptions
            {
                Enabled = enabled,
                AudioMode = BrakingAudioMode.BpaFull,
                VolumePercent = settings.BrakingVolume,
                OffsetMeters = settings.BrakingOffsetMeters,
                ActiveSlot = settings.BrakingActiveSlot,
                OnlyHeavyAndMedium = false,
                AllowSoundPlayback = canPlay,
                AutoSaveEnabled = true,
                CatalogRevision = brakingCatalogRevision
            });
        }

        bool ResolveBrakingContext(out string trackName, out double trackLen, out BrakeCategory category, out bool isWet)
        {
            if (Current != null && Current.Connected && !string.IsNullOrWhiteSpace(Current.Track) && Current.TrackLength >= 500)
            {
                var player = Current.Drivers.FirstOrDefault(x => x.IsPlayer);
                trackName = Current.Track;
                trackLen = Current.TrackLength;
                isWet = Current.Braking != null ? Current.Braking.IsWet : Format.IsWetTrack(Current);
                category = BrakingDatabase.IdentifyCategory(
                    player != null ? player.Class : Current.PlayerClass,
                    player != null && !string.IsNullOrWhiteSpace(player.CarName) ? player.CarName : Current.VehicleModel,
                    player != null ? player.VehicleKey : "");
                return true;
            }
            var cand = brakingTracker != null ? brakingTracker.GetSessionCandidates() : null;
            if (cand != null && cand.HasTrackContext)
            {
                trackName = cand.TrackName;
                trackLen = cand.TrackLengthMeters;
                category = cand.Category;
                isWet = cand.IsWet;
                return true;
            }
            trackName = "";
            trackLen = 0;
            category = BrakeCategory.Lmgt3;
            isWet = false;
            return false;
        }

        static string FormatProfileSummary(BrakingProfile p)
        {
            if (p == null) return "Aguardando 1ª volta limpa";
            return p.Source + " • " + (p.Zones != null ? p.Zones.Length : 0) + " pts";
        }

        void UpdateBrakingStatusText()
        {
            if (brakingLiveStatus == null) return;
            int savedCount = BrakingDatabase.StoredProfileCount;
            bool hasBak = File.Exists(BrakingDatabase.BackupFilePath);
            string bakTag = hasBak ? " • backup .bak ativo" : "";
            string warn = BrakingDatabase.LastStoreWarning;
            string dbLine = !string.IsNullOrEmpty(warn)
                ? warn
                : (savedCount > 0
                    ? "Base definitiva: " + savedCount + " perfil(is) salvos" + bakTag + " (auto-save por circuito, layout e classe)"
                    : "Base vazia — ao completar 1 volta limpa na pista o BPA salva automaticamente.");

            string trackName;
            double trackLen;
            BrakeCategory cat;
            bool isWet;
            if (!ResolveBrakingContext(out trackName, out trackLen, out cat, out isWet))
            {
                brakingLiveStatus.Text = "Aguardando sessão no LMU.\n" + dbLine;
                return;
            }

            var savedMy = BrakingDatabase.GetProfile(trackName, trackLen, cat, BrakingSlot.MyBest, isWet);
            var savedTrack = BrakingDatabase.GetProfile(trackName, trackLen, cat, BrakingSlot.TrackBest, isWet);
            string activeLabel = BrakingSlot.Name(settings.BrakingActiveSlot);
            string condLabel = BrakingDatabase.ConditionName(isWet);

            string headerLine = trackName + " (" + Math.Round(trackLen) + " m)  •  " + BrakingDatabase.CategoryName(cat) + " · " + condLabel + "  •  Usando: " + activeLabel;
            string myLine = "Meu melhor: " + FormatProfileSummary(savedMy);
            string trackLine = "Melhor da pista: " + FormatProfileSummary(savedTrack);

            var b = Current != null ? Current.Braking : null;
            string extraLine = dbLine;
            if (b != null && b.HasReference && b.ActiveOnTrack && Format.Finite(b.LiveDistanceMeters))
            {
                extraLine = "Em uso: " + b.ReferenceSource + "  •  " + Math.Round(b.LiveDistanceMeters) + " m"
                    + (Format.Finite(b.DistanceRemainingMeters) ? " (próx. " + Math.Max(0, Math.Round(b.DistanceRemainingMeters)) + " m)" : "");
            }
            else if (b != null && !string.IsNullOrWhiteSpace(b.StatusText) && !b.HasReference)
            {
                extraLine = b.StatusText;
            }

            brakingLiveStatus.Text = headerLine + "\n" + myLine + "\n" + trackLine + "\n" + extraLine;
        }

        void BuildBrakingPage(SettingsPage page)
        {
            PageHeading(
                page,
                "04 · ASSISTENTE DE FRENAGEM (BPA)",
                "BPA · Ponto de Frenagem e Trail Braking",
                "Círculo limpo sob o retrovisor + 3 bipes + tom contínuo de alívio com base integrada e salvamento automático por circuito, layout, classe e clima.");

            // Single clean minimal card (Enable synced with Cockpit + Active Reference + Volume + Offset + Actions + Live Status)
            var mainCard = new SettingsCard { Height = 336, AccentTop = true, Margin = new Padding(0, 0, 0, 14) };
            page.Controls.Add(mainCard);
            var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 6, BackColor = Theme.Surface, Margin = new Padding(0) };
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 48));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 52));
            foreach (int h in new[] { 38, 38, 38, 38, 46, 92 }) grid.RowStyles.Add(new RowStyle(SizeType.Absolute, h));
            mainCard.Controls.Add(grid);

            pageBrakingToggle = Check("Ativar Assistente de Frenagem (BPA) na pista", settings.BrakingWidget.Visible, v =>
            {
                settings.BrakingWidget.Visible = v;
                if (!v) brakingAudio.CancelPreview();
                SyncBrakingToggles();
                UpdateBrakingStatusText();
                Changed();
            });
            pageBrakingToggle.Dock = DockStyle.Fill;
            pageBrakingToggle.Font = new Font(Theme.BodyFont, 10.6f, FontStyle.Bold);
            grid.Controls.Add(pageBrakingToggle, 0, 0);
            grid.SetColumnSpan(pageBrakingToggle, 2);

            var slotSelect = SettingsUi.Select("Referência de frenagem ativa na pista");
            slotSelect.Items.AddRange(BrakingSlot.Names);
            slotSelect.SelectedIndex = BrakingSlot.Normalize(settings.BrakingActiveSlot);
            slotSelect.SelectedIndexChanged += delegate
            {
                settings.BrakingActiveSlot = BrakingSlot.Normalize(slotSelect.SelectedIndex);
                brakingCatalogRevision++;
                if (brakingTracker != null) brakingTracker.NotifyProfileChanged();
                Changed();
                UpdateBrakingStatusText();
            };
            AddDeltaRow(grid, 1, "Referência ativa na pista", slotSelect);

            var volNum = Number(settings.BrakingVolume, 10, 100, 5, v =>
            {
                settings.BrakingVolume = v;
                Changed();
            }, "Volume dos bipes BPA em porcentagem");
            AddDeltaRow(grid, 2, "Volume dos bipes BPA (%)", volNum);

            var offsetNum = Number(settings.BrakingOffsetMeters, -50, 50, 2, v =>
            {
                settings.BrakingOffsetMeters = v;
                Changed();
            }, "Ajuste fino do ponto de frenagem em metros");
            AddDeltaRow(grid, 3, "Ajuste fino (± metros • negativo = freia antes)", offsetNum);

            var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, BackColor = Theme.Surface, Padding = new Padding(0, 6, 0, 0) };
            actions.Controls.Add(Button("Testar som BPA", () =>
            {
                brakingAudio.PreviewSequence(BrakingAudioMode.BpaFull, settings.BrakingVolume);
            }, PitButtonKind.Primary));
            actions.Controls.Add(Button("Centralizar sob o retrovisor", () =>
            {
                var vp = settings.FollowGameMonitor ? ResolveGameViewport() : Rectangle.Empty;
                var r = vp.IsEmpty ? Screen.PrimaryScreen.WorkingArea : vp;
                var defSize = Painter.WidgetSize(PanelKind.Braking);
                int curW = settings.BrakingWidget.Width > 0 ? settings.BrakingWidget.Width : defSize.Width;
                settings.BrakingWidget.X = r.Left + (r.Width - curW) / 2;
                settings.BrakingWidget.Y = r.Top + 135;
                Changed();
            }, PitButtonKind.Secondary));
            grid.Controls.Add(actions, 0, 4);
            grid.SetColumnSpan(actions, 2);

            brakingLiveStatus = Label("", 86);
            brakingLiveStatus.Dock = DockStyle.Fill;
            brakingLiveStatus.ForeColor = Theme.Muted;
            brakingLiveStatus.Font = new Font(Theme.BodyFont, 8.6f);
            brakingLiveStatus.Padding = new Padding(0, 6, 0, 0);
            grid.Controls.Add(brakingLiveStatus, 0, 5);
            grid.SetColumnSpan(brakingLiveStatus, 2);

            UpdateBrakingStatusText();
        }
    }
}
