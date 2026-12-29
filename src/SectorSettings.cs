using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace Arthur.LmuOverlay
{
    public sealed partial class Controller
    {
        readonly SectorEngine sector;
        readonly LmuOfflineLauncher lmuLauncher = new LmuOfflineLauncher();
        readonly Label sectorStatus = new Label { UseMnemonic = false }, sectorDetail = new Label { UseMnemonic = false }, launchStatus = new Label { UseMnemonic = false };
        PitButton sectorConnect, sectorStop, launchGame, selectGame;
        TextBox gamePath;
        bool exitAfterSector;
        double lastSectorUi = -1;
        string sectorUiError = "";

        bool TrainingKeysAvailable()
        {
            if (settings.HotkeyModifiers == 0 && (settings.HotkeyKey == (int)Keys.F6 || settings.HotkeyKey == (int)Keys.F7))
            {
                sectorUiError = "Altere o atalho de visibilidade: F6/F7 estão reservados ao treino enquanto ele estiver ativo.";
                return false;
            }
            return true;
        }

        void SelectGameFolder()
        {
            capturing = true;
            bool hadTop = TopMost;
            TopMost = false;
            try
            {
                using (var dialog = new FolderBrowserDialog())
                {
                    dialog.Description = "Selecione a pasta que contém Le Mans Ultimate.exe (Steam > Gerenciar > Explorar arquivos locais).";
                    dialog.ShowNewFolderButton = false;
                    if (!string.IsNullOrEmpty(settings.LmuExecutablePath))
                    {
                        try { string dir = Path.GetDirectoryName(settings.LmuExecutablePath); if (Directory.Exists(dir)) dialog.SelectedPath = dir; }
                        catch (ArgumentException) { }
                    }
                    if (dialog.ShowDialog(this) != DialogResult.OK) return;
                    try
                    {
                        string path = LmuLaunchPath.Resolve(dialog.SelectedPath);
                        settings.LmuExecutablePath = path;
                        gamePath.Text = path;
                        sectorUiError = "";
                        QueueSave();
                    }
                    catch (Exception error) { sectorUiError = error.Message; }
                }
            }
            finally { capturing = false; TopMost = hadTop; }
            UpdateSector();
        }

        void BuildSectorPage(SettingsPage page)
        {
            if (string.IsNullOrWhiteSpace(settings.LmuExecutablePath))
            {
                string detected = LmuLaunchPath.TryAutoDetect();
                if (!string.IsNullOrEmpty(detected)) settings.LmuExecutablePath = detected;
            }
            PageHeading(page, "06 · TREINO POR TRECHO", "Treino por Trecho (Offline)", "Salve qualquer ponto antes de uma curva (F6) e volte instantaneamente (F7) para repetir até dominar.");

            // Step 1: Launch Offline without EAC
            var launchCard = new SettingsCard { Height = 224, AccentTop = true, Margin = new Padding(0, 0, 0, 14) };
            page.Controls.Add(launchCard);
            var launchGrid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 5, BackColor = Theme.Surface, Margin = new Padding(0) };
            launchGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            foreach (int rh in new[] { 28, 34, 44, 48, 38 }) launchGrid.RowStyles.Add(new RowStyle(SizeType.Absolute, rh));
            launchCard.Controls.Add(launchGrid);

            var launchTitle = Label("PASSO 1  •  Abrir o LMU para treino offline", 26);
            launchTitle.Font = new Font(Theme.BodyFont, 11f, FontStyle.Bold);
            launchTitle.Dock = DockStyle.Fill;
            launchGrid.Controls.Add(launchTitle, 0, 0);

            gamePath = SettingsUi.TextField(settings.LmuExecutablePath, "Executável do Le Mans Ultimate", true);
            gamePath.Dock = DockStyle.Fill;
            gamePath.Margin = new Padding(0, 3, 0, 3);
            launchGrid.Controls.Add(gamePath, 0, 1);

            var launchActions = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, BackColor = Theme.Surface, Margin = new Padding(0), Padding = new Padding(0, 4, 0, 0) };
            launchGrid.Controls.Add(launchActions, 0, 2);
            selectGame = Button("Selecionar pasta do LMU", SelectGameFolder, PitButtonKind.Secondary);
            launchActions.Controls.Add(selectGame);
            launchGame = Button("Abrir LMU (treino offline)", delegate
            {
                if (!TrainingKeysAvailable()) { UpdateSector(); return; }
                sectorUiError = "";
                lmuLauncher.Start(settings.LmuExecutablePath);
                UpdateSector();
            }, PitButtonKind.Primary);
            launchActions.Controls.Add(launchGame);

            launchStatus.Dock = DockStyle.Fill;
            launchStatus.Font = new Font(Theme.BodyFont, 9f, FontStyle.Bold);
            launchStatus.TextAlign = ContentAlignment.MiddleLeft;
            launchGrid.Controls.Add(launchStatus, 0, 3);

            var launchHint = Label("Abre o LMU sem anti-cheat (só treino offline) e conecta automaticamente. Para jogar online, abra pela Steam.", 34);
            launchHint.ForeColor = Theme.Muted;
            launchHint.Font = new Font(Theme.BodyFont, 8.5f);
            launchHint.Dock = DockStyle.Fill;
            launchGrid.Controls.Add(launchHint, 0, 4);

            // Step 2: Live Connection
            var card = new SettingsCard { Height = 180, Margin = new Padding(0, 0, 0, 14) };
            page.Controls.Add(card);
            var step2Grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, BackColor = Theme.Surface, Margin = new Padding(0) };
            step2Grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            foreach (int rh in new[] { 28, 44, 48, 28 }) step2Grid.RowStyles.Add(new RowStyle(SizeType.Absolute, rh));
            card.Controls.Add(step2Grid);

            var title = Label("PASSO 2  •  Status na pista (F6 salvar / F7 voltar)", 26);
            title.Font = new Font(Theme.BodyFont, 11f, FontStyle.Bold);
            title.Dock = DockStyle.Fill;
            step2Grid.Controls.Add(title, 0, 0);

            var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, BackColor = Theme.Surface, Margin = new Padding(0), Padding = new Padding(0, 4, 0, 0) };
            step2Grid.Controls.Add(actions, 0, 1);
            sectorConnect = Button("Conectar manualmente", delegate
            {
                if (!TrainingKeysAvailable()) { UpdateSector(); return; }
                sectorUiError = "";
                lmuLauncher.Cancel();
                sector.Start();
                UpdateSector();
            }, PitButtonKind.Secondary);
            actions.Controls.Add(sectorConnect);
            sectorStop = Button("Desconectar", delegate
            {
                lmuLauncher.Cancel();
                sector.RequestStop();
                UpdateSector();
            }, PitButtonKind.Danger);
            actions.Controls.Add(sectorStop);

            sectorStatus.Dock = DockStyle.Fill;
            sectorStatus.Font = new Font(Theme.BodyFont, 9.8f, FontStyle.Bold);
            sectorStatus.TextAlign = ContentAlignment.MiddleLeft;
            step2Grid.Controls.Add(sectorStatus, 0, 2);

            var note = Label("O ponto salvo vale para o carro e a sessão atuais. F6/F7 atuam somente com o LMU em foco.", 24);
            note.ForeColor = Theme.Muted;
            note.Font = new Font(Theme.BodyFont, 8.5f);
            note.Dock = DockStyle.Fill;
            step2Grid.Controls.Add(note, 0, 3);

            // Step 3: Steering wheel buttons
            BuildTrainingButtons(page);

            // Collapsible Technical Compatibility & Diagnostics
            var diagCard = new SettingsCard { Height = 192, Margin = new Padding(0, 0, 0, 14) };
            var diagGrid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, BackColor = Theme.Surface, Margin = new Padding(0) };
            diagGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            foreach (int rh in new[] { 54, 54, 44 }) diagGrid.RowStyles.Add(new RowStyle(SizeType.Absolute, rh));
            diagCard.Controls.Add(diagGrid);

            var compatibility = Label("Integração experimental Sector 1.0.0  •  LMU build 14200 / Steam 25661166.\nPermitido apenas em treino offline sem Easy Anti-Cheat. Outros modos são bloqueados por segurança.", 48);
            compatibility.ForeColor = Theme.Muted;
            compatibility.Font = new Font(Theme.BodyFont, 8.6f);
            compatibility.Dock = DockStyle.Fill;
            diagGrid.Controls.Add(compatibility, 0, 0);

            sectorDetail.Dock = DockStyle.Fill;
            sectorDetail.ForeColor = Theme.Muted;
            sectorDetail.Font = new Font(Theme.BodyFont, 8.6f);
            sectorDetail.TextAlign = ContentAlignment.TopLeft;
            diagGrid.Controls.Add(sectorDetail, 0, 1);

            var diagBtnRow = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, BackColor = Theme.Surface, Margin = new Padding(0), Padding = new Padding(0, 4, 0, 0) };
            diagBtnRow.Controls.Add(Button("Abrir pasta de diagnósticos", delegate
            {
                try
                {
                    string dir = Path.Combine(AppSettings.DirectoryPath, "TreinoSector");
                    Directory.CreateDirectory(dir);
                    Process.Start("explorer.exe", "\"" + dir + "\"");
                }
                catch (Exception e) { sectorUiError = e.Message; }
            }, PitButtonKind.Subtle));
            diagGrid.Controls.Add(diagBtnRow, 0, 2);

            AddCollapsibleSection(page, "Compatibilidade e diagnósticos", diagCard);
            UpdateSector();
        }

        void UpdateSector()
        {
            if (sectorConnect == null) return;
            var launch = lmuLauncher.State;
            if (!lmuLauncher.Busy && launch.Phase == "ready")
            {
                lmuLauncher.ConsumeReady();
                if (!exitAfterSector && TrainingKeysAvailable()) { sectorUiError = ""; sector.Start(launch.Identity); }
            }
            bool pending = lmuLauncher.Busy;
            var state = sector.State;
            sectorConnect.Enabled = !sector.Busy && !pending && !exitAfterSector;
            sectorStop.Enabled = sector.Busy || pending;
            selectGame.Enabled = !pending && !sector.Busy && !exitAfterSector;
            launchGame.Enabled = !pending && !sector.Busy && !exitAfterSector && !string.IsNullOrWhiteSpace(settings.LmuExecutablePath);
            launchStatus.Text = sectorUiError.Length > 0 ? sectorUiError : lmuLauncher.State.Message;
            launchStatus.ForeColor = sectorUiError.Length > 0 || lmuLauncher.State.Phase == "error" ? Theme.Brake : Theme.Muted;
            sectorStatus.Text = pending ? "Aguardando o treino offline. Desconectar cancela a espera." : SectorProtocol.Describe(state);
            sectorStatus.ForeColor = state.Phase == "error" ? Theme.Brake : state.Checkpoint ? Theme.Throttle : Theme.Text;
            sectorDetail.Text = sectorUiError.Length > 0 ? sectorUiError : state.Phase == "active" ? state.Message : state.Phase == "error" ? "Os demais painéis continuam funcionando. Consulte o diagnóstico antes de tentar novamente." : "Se ocorrer algum erro, abra a pasta de diagnósticos abaixo.";
        }
    }
}
