using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace Arthur.LmuOverlay
{
    internal sealed class SettingsCard : Panel
    {
        public bool AccentLeft;
        public bool AccentTop;
        public Color AccentColor = Theme.Accent;

        public SettingsCard()
        {
            BackColor = Theme.Background;
            Padding = new Padding(18, 14, 18, 14);
            Margin = new Padding(0);
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var r = new RectangleF(0.5f, 0.5f, Width - 1f, Height - 1f);
            if (r.Width < 10 || r.Height < 10) return;

            using (var path = PitGeometry.Rounded(r.X, r.Y, r.Width, r.Height, 4f))
            {
                using (var brush = new SolidBrush(Theme.Surface)) g.FillPath(brush, path);
                var st = g.Save();
                g.SetClip(path, CombineMode.Intersect);
                if (AccentTop)
                {
                    using (var ab = new SolidBrush(AccentColor))
                        g.FillRectangle(ab, 0, 0, Width, 2.5f);
                }
                if (AccentLeft)
                {
                    using (var ab = new SolidBrush(AccentColor))
                        g.FillRectangle(ab, 0, 0, 3.5f, Height);
                }
                g.Restore(st);
                using (var pen = new Pen(Theme.Grid, 1f)) g.DrawPath(pen, path);
            }
        }

        protected override void OnResize(EventArgs e) { base.OnResize(e); Invalidate(); }
    }

    internal sealed class SettingsPage : FlowLayoutPanel
    {
        public SettingsPage()
        {
            Dock = DockStyle.Fill;
            AutoScroll = true;
            FlowDirection = FlowDirection.TopDown;
            WrapContents = false;
            Padding = new Padding(26, 18, 26, 22);
            BackColor = Theme.Background;
            Margin = new Padding(0);
            SizeChanged += delegate { FitChildren(); };
            ControlAdded += delegate { FitChildren(); };
            VisibleChanged += delegate { if (Visible) FitChildren(); };
        }

        public void FitChildren()
        {
            int width = Math.Max(260, ClientSize.Width - Padding.Horizontal - SystemInformation.VerticalScrollBarWidth - 4);
            SuspendLayout();
            foreach (Control c in Controls) c.Width = width;
            ResumeLayout(true);
        }
    }

    internal sealed class WheelPreviewControl : Control
    {
        public WheelPreviewControl()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
            TabStop = false;
        }
    }

    public sealed partial class Controller
    {
        Painter previewPainter;
        Control wheelPreviewBox;
        ToolTip cockpitTips = new ToolTip { InitialDelay = 250, ReshowDelay = 120, AutoPopDelay = 4500 };

        void PageHeading(SettingsPage page, string eyebrow, string title, string description)
        {
            var tag = Label(eyebrow.ToUpper(Format.Br), 18);
            tag.Font = new Font(Theme.DataFont, 8.5f, FontStyle.Bold);
            tag.ForeColor = Theme.Accent;
            tag.Margin = new Padding(0, 0, 0, 2);
            page.Controls.Add(tag);

            var heading = Label(title, 34);
            heading.Font = new Font(Theme.DisplayFont, 21f, FontStyle.Bold);
            heading.Margin = new Padding(0, 0, 0, 2);
            page.Controls.Add(heading);

            var note = Label(description, 36);
            note.ForeColor = Theme.Muted;
            note.Font = new Font(Theme.BodyFont, 9.3f);
            note.Margin = new Padding(0, 0, 0, 12);
            page.Controls.Add(note);
        }

        Control SectionLabel(string text, int topMargin = 8)
        {
            var l = Label(text.ToUpper(Format.Br), 22);
            l.Font = new Font(Theme.DataFont, 8.5f, FontStyle.Bold);
            l.ForeColor = Theme.Muted;
            l.Margin = new Padding(2, topMargin, 0, 6);
            return l;
        }

        void AddCollapsibleSection(SettingsPage page, string label, Control content)
        {
            content.Visible = false;
            PitButton toggleBtn = null;
            toggleBtn = Button("▸  " + label, delegate
            {
                content.Visible = !content.Visible;
                toggleBtn.Text = (content.Visible ? "▾  " : "▸  ") + label;
                page.FitChildren();
                page.PerformLayout();
            }, PitButtonKind.Subtle);
            toggleBtn.AutoSize = false;
            toggleBtn.Height = 34;
            toggleBtn.Margin = new Padding(0, 4, 0, 10);
            page.Controls.Add(toggleBtn);
            page.Controls.Add(content);
        }

        // Uniform sleek tile for all 8 overlay panels (0=Pedals, 1=Standings, 2=LapTimer, 3=Tyres, 4=Fuel, 5=TrackMap, 6=Delta, 7=Braking).
        // Each panel has a crisp vector gear icon (Opacity + Font Size + Delta Reference on Delta) right beside its ON/OFF toggle.
        Control PanelTile(int index, string title, string description)
        {
            var tile = new SettingsCard { Height = 96, AccentTop = index == 0 || index == 1 || index == 6 || index == 7 };
            var body = new TableLayoutPanel { Dock = DockStyle.Fill, BackColor = Theme.Surface, ColumnCount = 2, RowCount = 2, Margin = new Padding(0) };
            body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            body.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 86));
            body.RowStyles.Add(new RowStyle(SizeType.Absolute, 30));
            body.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            tile.Controls.Add(body);

            var label = Label(title, 28);
            label.Font = new Font(Theme.BodyFont, 11f, FontStyle.Bold);
            label.Dock = DockStyle.Fill;
            label.Margin = new Padding(0);
            body.Controls.Add(label, 0, 0);

            var topRight = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                FlowDirection = FlowDirection.RightToLeft,
                WrapContents = false,
                BackColor = Theme.Surface,
                Margin = new Padding(0),
                Padding = new Padding(0)
            };

            bool active = index == 0 ? settings.ShowPedals : index == 1 ? settings.ShowTable : index == 7 ? settings.BrakingWidget.Visible : settings.Widgets[index - 2].Visible;
            var toggle = Check("", active, value =>
            {
                if (index == 0) settings.ShowPedals = value;
                else if (index == 1) settings.ShowTable = value;
                else if (index == 7)
                {
                    settings.BrakingWidget.Visible = value;
                    if (!value) brakingAudio.CancelPreview();
                    SyncBrakingToggles();
                    UpdateBrakingStatusText();
                }
                else settings.Widgets[index - 2].Visible = value;
                Changed();
            }, true);
            if (index == 7) cockpitBrakingToggle = toggle;
            toggle.Width = 44;
            toggle.Height = 28;
            toggle.AccessibleName = "Mostrar na pista: " + title;
            toggle.Margin = new Padding(4, 0, 0, 0);

            var gear = new PitGearButton
            {
                AccessibleName = "Configurar opacidade e fonte de " + title,
                Margin = new Padding(0, 0, 4, 0)
            };
            gear.Click += delegate { OpenPanelGear(index); };
            cockpitTips.SetToolTip(gear, index == 6
                ? "Ajustar opacidade, tamanho da fonte e referência do Delta"
                : index == 7
                    ? "Ajustar opacidade do círculo de frenagem"
                    : "Ajustar opacidade e tamanho da fonte");

            topRight.Controls.Add(toggle);
            topRight.Controls.Add(gear);
            body.Controls.Add(topRight, 1, 0);

            var note = Label(description, 34);
            note.ForeColor = Theme.Muted;
            note.Font = new Font(Theme.BodyFont, 8.8f);
            note.Dock = DockStyle.Fill;
            note.Margin = new Padding(0, 2, 0, 0);
            body.Controls.Add(note, 0, 1);
            body.SetColumnSpan(note, 2);
            return tile;
        }

        void TilePair(SettingsPage page, Control left, Control right, int height)
        {
            var row = new TableLayoutPanel { Height = height, ColumnCount = 3, RowCount = 1, Margin = new Padding(0, 0, 0, 12), BackColor = Theme.Background };
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 12));
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            left.Dock = right.Dock = DockStyle.Fill;
            row.Controls.Add(left, 0, 0);
            row.Controls.Add(right, 2, 0);
            page.Controls.Add(row);
        }

        void BuildControls()
        {
            var shell = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 3, Margin = new Padding(0), BackColor = Theme.Background };
            shell.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 210));
            shell.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            shell.RowStyles.Add(new RowStyle(SizeType.Absolute, 84));
            shell.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            shell.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
            Controls.Add(shell);

            // Top Brand & Live Status Header
            var header = new BrandHeader { Dock = DockStyle.Fill, Margin = new Padding(18, 0, 18, 0) };
            var exit = Button("Encerrar app", ExitApp, PitButtonKind.Danger);
            exit.AutoSize = false;
            exit.Size = new Size(122, 32);
            exit.AccessibleDescription = "Encerra o aplicativo e todos os painéis.";
            header.Controls.Add(headerPill);
            header.Controls.Add(exit);
            header.Resize += delegate
            {
                exit.Location = new Point(header.ClientSize.Width - exit.Width, (header.ClientSize.Height - exit.Height) / 2);
                headerPill.Location = new Point(exit.Left - headerPill.Width - 12, (header.ClientSize.Height - headerPill.Height) / 2);
            };
            shell.Controls.Add(header, 0, 0);
            shell.SetColumnSpan(header, 2);

            // Left Sidebar Rail
            var sidebarHost = new Panel { Dock = DockStyle.Fill, BackColor = Theme.Sidebar, Margin = new Padding(0) };
            sidebarHost.Paint += delegate(object s, PaintEventArgs e)
            {
                using (var pen = new Pen(Theme.Grid, 1f))
                    e.Graphics.DrawLine(pen, sidebarHost.Width - 1, 0, sidebarHost.Width - 1, sidebarHost.Height);
            };
            shell.Controls.Add(sidebarHost, 0, 1);

            var nav = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                FlowDirection = FlowDirection.TopDown,
                WrapContents = false,
                Padding = new Padding(14, 18, 14, 14),
                BackColor = Theme.Sidebar,
                Margin = new Padding(0)
            };
            sidebarHost.Controls.Add(nav);

            var navLabel = Label("PITWALL", 20);
            navLabel.Font = new Font(Theme.DataFont, 8.5f, FontStyle.Bold);
            navLabel.ForeColor = Theme.Muted;
            navLabel.Width = 178;
            navLabel.Margin = new Padding(6, 0, 0, 10);
            nav.Controls.Add(navLabel);

            var host = new Panel { Dock = DockStyle.Fill, Margin = new Padding(0), BackColor = Theme.Background };
            shell.Controls.Add(host, 1, 1);

            var pages = new[] { new SettingsPage(), new SettingsPage(), new SettingsPage(), new SettingsPage(), new SettingsPage(), new SettingsPage(), new SettingsPage() };
            string[] titles = { "Cockpit", "Volante", "Chat por Voz", "Frenagem", "Coach & Spotter", "Treino Offline", "Sistema" };
            string[] badges = { "01", "02", "03", "04", "05", "06", "07" };
            var navigation = new PitNavButton[pages.Length];

            for (int i = 0; i < pages.Length; i++)
            {
                int selected = i;
                host.Controls.Add(pages[i]);
                pages[i].Visible = i == 0;
                var button = new PitNavButton
                {
                    Text = titles[i],
                    Badge = badges[i],
                    Selected = i == 0,
                    AutoSize = false,
                    Size = new Size(180, 39),
                    Margin = new Padding(0, 0, 0, 5),
                    AccessibleName = titles[i],
                    AccessibleDescription = i == 0 ? "Seção selecionada" : "Abrir seção"
                };
                button.Click += delegate
                {
                    for (int j = 0; j < pages.Length; j++)
                    {
                        pages[j].Visible = j == selected;
                        navigation[j].Selected = j == selected;
                        navigation[j].AccessibleDescription = j == selected ? "Seção selecionada" : "Abrir seção";
                    }
                    pages[selected].FitChildren();
                };
                navigation[i] = button;
                nav.Controls.Add(button);
            }

            // Divider + Telemetry Analysis CTA at bottom of nav
            var sep = new Panel { Width = 180, Height = 1, BackColor = Theme.Grid, Margin = new Padding(0, 18, 0, 16) };
            nav.Controls.Add(sep);

            var analysisTag = Label("FERRAMENTAS", 18);
            analysisTag.Font = new Font(Theme.DataFont, 8f, FontStyle.Bold);
            analysisTag.ForeColor = Theme.Muted;
            analysisTag.Width = 178;
            analysisTag.Margin = new Padding(6, 0, 0, 8);
            nav.Controls.Add(analysisTag);

            var learn = Button("Análise de Voltas", OpenLearning, PitButtonKind.Secondary);
            learn.AutoSize = false;
            learn.Size = new Size(180, 40);
            learn.Margin = new Padding(0, 0, 0, 6);
            nav.Controls.Add(learn);

            var learnHelp = Label("Compare suas voltas e encontre tempo por trecho.", 44);
            learnHelp.Width = 176;
            learnHelp.ForeColor = Theme.Muted;
            learnHelp.Font = new Font(Theme.BodyFont, 8.5f);
            learnHelp.Margin = new Padding(4, 0, 0, 0);
            nav.Controls.Add(learnHelp);

            BuildPanelPage(pages[0]);
            BuildDrivingPage(pages[1]);
            BuildVoiceChatPage(pages[2]);
            BuildBrakingPage(pages[3]);
            BuildCoachPage(pages[4]);
            BuildSectorPage(pages[5]);
            BuildSystemPage(pages[6]);

            // Sleek Pitwall Footer Bar
            var footer = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 2,
                RowCount = 1,
                Padding = new Padding(22, 0, 22, 0),
                BackColor = Theme.Sidebar,
                Margin = new Padding(0)
            };
            footer.Paint += delegate(object s, PaintEventArgs e)
            {
                using (var pen = new Pen(Theme.Grid, 1f))
                    e.Graphics.DrawLine(pen, 0, 0, footer.Width, 0);
            };
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 55));
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 45));
            shell.Controls.Add(footer, 0, 2);
            shell.SetColumnSpan(footer, 2);

            status.Dock = saved.Dock = DockStyle.Fill;
            status.Text = "Aguardando o LMU";
            status.ForeColor = Theme.Muted;
            saved.ForeColor = Theme.Muted;
            status.TextAlign = ContentAlignment.MiddleLeft;
            saved.TextAlign = ContentAlignment.MiddleRight;
            status.Font = saved.Font = new Font(Theme.BodyFont, 8.8f);
            footer.Controls.Add(status, 0, 0);
            footer.Controls.Add(saved, 1, 0);
        }

        void BuildPanelPage(SettingsPage page)
        {
            PageHeading(page, "01 · OVERLAY NA PISTA", "Seu Cockpit", "Ative os painéis que quiser ver na pista e clique em ⚙ para ajustar opacidade e fonte.");

            // Top Action + Global Appearance Bar (Posicionar, Monitor, Opacidade compartilhada, Fonte global)
            var actionCard = new SettingsCard { Height = 172, AccentLeft = true, Margin = new Padding(0, 0, 0, 14) };
            page.Controls.Add(actionCard);
            var actionGrid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, BackColor = Theme.Surface, Margin = new Padding(0) };
            actionGrid.RowStyles.Add(new RowStyle(SizeType.Absolute, 38));
            actionGrid.RowStyles.Add(new RowStyle(SizeType.Absolute, 32));
            actionGrid.RowStyles.Add(new RowStyle(SizeType.Absolute, 38));
            actionGrid.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            actionCard.Controls.Add(actionGrid);

            var actionFlow = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, BackColor = Theme.Surface, Margin = new Padding(0) };
            positioning.Visible = false;
            Controls.Add(positioning);
            positioningBtn = Button("Posicionar painéis na pista", delegate { positioning.Checked = !positioning.Checked; }, PitButtonKind.Primary);
            positioningBtn.MinimumSize = new Size(218, 34);
            positioning.CheckedChanged += delegate
            {
                if (positioning.Checked && settings.FollowGameMonitor)
                {
                    var vp = ResolveGameViewport();
                    if (!vp.IsEmpty) { lastGameViewport = vp; ApplyPanelLocations(vp); }
                }
                foreach (var panel in panels) panel.Locked = !positioning.Checked;
                if (positioningBtn != null)
                {
                    positioningBtn.Text = positioning.Checked ? "Concluir posicionamento (Esc)" : "Posicionar painéis na pista";
                    positioningBtn.Kind = positioning.Checked ? PitButtonKind.Danger : PitButtonKind.Primary;
                }
                ApplyVisibility();
            };
            actionFlow.Controls.Add(positioningBtn);
            actionFlow.Controls.Add(Button("Restaurar posições", () => ResetPositions(true), PitButtonKind.Secondary));
            actionGrid.Controls.Add(actionFlow, 0, 0);

            var followChk = Check("Seguir o monitor do LMU automaticamente", settings.FollowGameMonitor, value =>
            {
                settings.FollowGameMonitor = value;
                lastGameViewport = Rectangle.Empty;
                Changed();
            });
            cockpitTips.SetToolTip(followChk, "Ao trocar o LMU de monitor, os painéis acompanham automaticamente sem precisar reajustar.");
            followChk.Dock = DockStyle.Fill;
            actionGrid.Controls.Add(followChk, 0, 1);

            // Global Font + Shared Opacity row right at the top of Cockpit
            var globalRow = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1, BackColor = Theme.Surface, Margin = new Padding(0) };
            globalRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 55));
            globalRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 96));
            globalRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 45));

            var linkOpacityToggle = Check("Opacidade compartilhada", settings.LinkOpacity, value =>
            {
                settings.LinkOpacity = value;
                if (value) SetPanelOpacity(0, GetPanelOpacity(0));
                else Changed();
            });
            linkOpacityToggle.Dock = DockStyle.Fill;
            cockpitTips.SetToolTip(linkOpacityToggle, "Quando ativado, alterar a opacidade em qualquer painel aplica a todos os painéis.");
            globalRow.Controls.Add(linkOpacityToggle, 0, 0);

            var fontLbl = Label("Fonte geral:", 30);
            fontLbl.ForeColor = Theme.Muted;
            fontLbl.TextAlign = ContentAlignment.MiddleRight;
            fontLbl.Dock = DockStyle.Fill;
            fontLbl.Margin = new Padding(0, 0, 8, 0);
            globalRow.Controls.Add(fontLbl, 1, 0);

            var globalFontSelect = SettingsUi.Select("Fonte geral de todos os painéis");
            globalFontSelect.Items.AddRange(PanelAppearance.Families);
            globalFontSelect.SelectedItem = settings.GlobalFontFamily;
            globalFontSelect.Margin = new Padding(0, 4, 0, 4);
            globalFontSelect.SelectedIndexChanged += delegate
            {
                if (!suppress && globalFontSelect.SelectedItem is string)
                    ApplyGlobalFontFamily((string)globalFontSelect.SelectedItem);
            };
            globalRow.Controls.Add(globalFontSelect, 2, 0);
            actionGrid.Controls.Add(globalRow, 0, 2);

            var hint = Label("Use o LMU em Janela sem Bordas  •  " + KeyCapture.Display(settings.HotkeyKey, settings.HotkeyModifiers) + " oculta na pista  •  Ctrl+Alt+L posiciona  •  Esc trava", 24);
            hint.ForeColor = Theme.Accent;
            hint.Font = new Font(Theme.BodyFont, 8.6f, FontStyle.Bold);
            hint.Dock = DockStyle.Fill;
            actionGrid.Controls.Add(hint, 0, 3);

            page.Controls.Add(SectionLabel("PAINÉIS PRINCIPAIS", 2));
            TilePair(page,
                PanelTile(0, "Pedais e Motor", "Gráfico de pedais, ABS, volante, RPM e marcha"),
                PanelTile(1, "Classificação", "Sua classe + Top 3 das outras • clima, logos, pneus e delta"),
                96);

            TilePair(page,
                PanelTile(6, "Delta Central", "Diferença de tempo ao vivo • clique em ⚙ para mudar a referência"),
                PanelTile(7, "Assistente de Frenagem", "Círculo com % ideal de freio + 3 bipes antes da curva"),
                96);

            // Modular Pedals & Engine Builder Card (neatly placed below the 2x2 grid so visual rhythm stays clean)
            var modCard = new SettingsCard { Height = settings.PedalsSplitModules ? 186 : 88, AccentLeft = true, Margin = new Padding(0, 0, 0, 12) };
            page.Controls.Add(modCard);
            var modGrid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 5, BackColor = Theme.Surface, Margin = new Padding(0) };
            modGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            modGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            var modRowTitle = new RowStyle(SizeType.Absolute, 24);
            var modRowSplit = new RowStyle(SizeType.Absolute, 32);
            var modRow1 = new RowStyle(SizeType.Absolute, settings.PedalsSplitModules ? 32 : 0);
            var modRow2 = new RowStyle(SizeType.Absolute, settings.PedalsSplitModules ? 32 : 0);
            var modRowNote = new RowStyle(SizeType.Absolute, settings.PedalsSplitModules ? 28 : 0);
            modGrid.RowStyles.Add(modRowTitle);
            modGrid.RowStyles.Add(modRowSplit);
            modGrid.RowStyles.Add(modRow1);
            modGrid.RowStyles.Add(modRow2);
            modGrid.RowStyles.Add(modRowNote);
            modCard.Controls.Add(modGrid);

            var modTitle = Label("Montagem de Pedais e Motor", 24);
            modTitle.Font = new Font(Theme.BodyFont, 10.5f, FontStyle.Bold);
            modTitle.Dock = DockStyle.Fill;
            modGrid.Controls.Add(modTitle, 0, 0);
            modGrid.SetColumnSpan(modTitle, 2);

            PitToggle telChk = null, barsChk = null, wheelChk = null, gearChk = null;
            Label modNote = null;

            Action updateSplitRows = delegate
            {
                bool on = settings.PedalsSplitModules;
                if (telChk != null) telChk.Visible = on;
                if (barsChk != null) { barsChk.Visible = on; barsChk.Enabled = settings.PedalsShowTelemetry; }
                if (wheelChk != null) wheelChk.Visible = on;
                if (gearChk != null) gearChk.Visible = on;
                if (modNote != null) modNote.Visible = on;
                modRow1.Height = on ? 32 : 0;
                modRow2.Height = on ? 32 : 0;
                modRowNote.Height = on ? 28 : 0;
                modCard.Height = on ? 186 : 88;
                page.FitChildren();
                page.PerformLayout();
            };

            var splitChk = Check("Separar Pedais e Motor em 3 painéis independentes", settings.PedalsSplitModules, value =>
            {
                settings.PedalsSplitModules = value;
                updateSplitRows();
                Changed();
            });
            splitChk.Dock = DockStyle.Fill;
            modGrid.Controls.Add(splitChk, 0, 1);
            modGrid.SetColumnSpan(splitChk, 2);

            telChk = Check("1 · Telemetria 10 s (gráfico)", settings.PedalsShowTelemetry, value =>
            {
                settings.PedalsShowTelemetry = value;
                if (barsChk != null) barsChk.Enabled = value;
                settings.PedalsWidth = 0; settings.PedalsHeight = 0;
                Changed();
            });
            telChk.Dock = DockStyle.Fill;
            telChk.Visible = settings.PedalsSplitModules;
            modGrid.Controls.Add(telChk, 0, 2);

            barsChk = Check("Mostrar barras de Freio e Acelerador", settings.PedalsShowBars, value =>
            {
                settings.PedalsShowBars = value;
                settings.PedalsWidth = 0; settings.PedalsHeight = 0;
                settings.PedalTelemetryWidget.Width = 0; settings.PedalTelemetryWidget.Height = 0;
                Changed();
            });
            barsChk.Enabled = settings.PedalsShowTelemetry;
            barsChk.Visible = settings.PedalsSplitModules;
            barsChk.Dock = DockStyle.Fill;
            modGrid.Controls.Add(barsChk, 1, 2);

            wheelChk = Check("2 · Volante e arco de RPM", settings.PedalsShowWheel, value =>
            {
                settings.PedalsShowWheel = value;
                settings.PedalsWidth = 0; settings.PedalsHeight = 0;
                Changed();
            });
            wheelChk.Visible = settings.PedalsSplitModules;
            wheelChk.Dock = DockStyle.Fill;
            modGrid.Controls.Add(wheelChk, 0, 3);

            gearChk = Check("3 · Marcha, Velocidade e Limitador", settings.PedalsShowGear, value =>
            {
                settings.PedalsShowGear = value;
                settings.PedalsWidth = 0; settings.PedalsHeight = 0;
                Changed();
            });
            gearChk.Visible = settings.PedalsSplitModules;
            gearChk.Dock = DockStyle.Fill;
            modGrid.Controls.Add(gearChk, 1, 3);

            modNote = Label("Use 'Posicionar painéis na pista' para arrastar e redimensionar cada bloco livremente.", 26);
            modNote.ForeColor = Theme.Muted;
            modNote.Font = new Font(Theme.BodyFont, 8.5f);
            modNote.Visible = settings.PedalsSplitModules;
            modNote.Dock = DockStyle.Fill;
            modGrid.Controls.Add(modNote, 0, 4);
            modGrid.SetColumnSpan(modNote, 2);

            page.Controls.Add(SectionLabel("PAINÉIS AUXILIARES", 4));
            TilePair(page,
                PanelTile(2, "Lap Timer", "Volta atual, última, melhor tempo e previsão"),
                PanelTile(3, "Pneus e Danos", "Composto, temperatura, desgaste por volta e danos do carro"),
                96);

            TilePair(page,
                PanelTile(4, "Combustível · VE", "Tanque, Energia Virtual (VE), pit stops e autonomia"),
                PanelTile(5, "Mapa da Pista", "Traçado ao vivo com posição dos carros por classe"),
                96);
        }

        void BuildDrivingPage(SettingsPage page)
        {
            PageHeading(page, "02 · VOLANTE", "Volante na Tela", "Escolha o visual do volante no overlay e calibre a rotação real do seu equipamento.");

            // Hero Wheel Style Card
            var styleCard = new SettingsCard { Height = 162, AccentTop = true, Margin = new Padding(0, 0, 0, 14) };
            page.Controls.Add(styleCard);
            var styleGrid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 3, BackColor = Theme.Surface, Margin = new Padding(0) };
            styleGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            styleGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 142));
            styleGrid.RowStyles.Add(new RowStyle(SizeType.Absolute, 28));
            styleGrid.RowStyles.Add(new RowStyle(SizeType.Absolute, 38));
            styleGrid.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            styleCard.Controls.Add(styleGrid);

            var styleTitle = Label("Visual do volante no overlay", 26);
            styleTitle.Font = new Font(Theme.BodyFont, 11.5f, FontStyle.Bold);
            styleTitle.Dock = DockStyle.Fill;
            styleGrid.Controls.Add(styleTitle, 0, 0);

            var styleSelect = SettingsUi.Select("Estilo visual do volante");
            styleSelect.Items.AddRange(WheelStyle.Names);
            styleSelect.SelectedIndex = WheelStyle.Normalize(settings.WheelStyle);
            styleSelect.Margin = new Padding(0, 4, 16, 0);
            styleGrid.Controls.Add(styleSelect, 0, 1);

            var styleNote = Label("8 modelos para escolher. Gire seu volante físico para testar a resposta ao vivo na prévia ao lado.", 48);
            styleNote.ForeColor = Theme.Muted;
            styleNote.Font = new Font(Theme.BodyFont, 8.8f);
            styleNote.Dock = DockStyle.Fill;
            styleGrid.Controls.Add(styleNote, 0, 2);

            previewPainter = new Painter();
            wheelPreviewBox = new WheelPreviewControl { Dock = DockStyle.Fill, BackColor = Theme.Background, Margin = new Padding(8, 2, 0, 2) };
            wheelPreviewBox.Paint += delegate(object sender, PaintEventArgs e)
            {
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                using (var bg = new SolidBrush(Theme.Background)) e.Graphics.FillRectangle(bg, wheelPreviewBox.ClientRectangle);
                using (var top = new SolidBrush(Theme.Accent)) e.Graphics.FillRectangle(top, 0, 0, wheelPreviewBox.Width, 2);
                using (var border = new Pen(Theme.Grid, 1)) e.Graphics.DrawRectangle(border, 0, 0, wheelPreviewBox.Width - 1, wheelPreviewBox.Height - 1);
                double liveAngle = Display.PhysicalWheel || Display.PhysicalWheelFallback ? Display.PhysicalWheelAngle : Instruments.SteeringDrawing(Display, Options.SteeringRange, Options.SteeringGain, Options.CarMaximumRotation);
                if (!Format.Finite(liveAngle)) liveAngle = 0;
                int pad = 8, side = Math.Max(32, Math.Min(wheelPreviewBox.Width, wheelPreviewBox.Height) - pad * 2);
                previewPainter.DrawWheelPreview(e.Graphics, settings.WheelStyle, new Rectangle((wheelPreviewBox.Width - side) / 2, (wheelPreviewBox.Height - side) / 2, side, side), liveAngle);
            };
            styleGrid.Controls.Add(wheelPreviewBox, 1, 0);
            styleGrid.SetRowSpan(wheelPreviewBox, 3);
            styleSelect.SelectedIndexChanged += delegate { settings.WheelStyle = WheelStyle.Normalize(styleSelect.SelectedIndex); Changed(); wheelPreviewBox.Invalidate(); };

            // Physical Wheel Calibration Card
            var wheelBox = new SettingsCard { Height = 196, Margin = new Padding(0, 0, 0, 14) };
            page.Controls.Add(wheelBox);
            var wheelGrid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, BackColor = Theme.Surface, Margin = new Padding(0) };
            wheelGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            wheelGrid.RowStyles.Add(new RowStyle(SizeType.Absolute, 28));
            wheelGrid.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
            wheelGrid.RowStyles.Add(new RowStyle(SizeType.Absolute, 46));
            wheelGrid.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            wheelBox.Controls.Add(wheelGrid);

            var wheelHeading = Label("Sincronizar com seu volante físico (1:1)", 26);
            wheelHeading.Font = new Font(Theme.BodyFont, 11f, FontStyle.Bold);
            wheelHeading.Dock = DockStyle.Fill;
            wheelGrid.Controls.Add(wheelHeading, 0, 0);

            physicalWheelCheck = Check("Usar rotação real do meu volante (recomendado)", settings.UsePhysicalWheel, value => { settings.UsePhysicalWheel = value; Changed(); });
            physicalWheelCheck.Dock = DockStyle.Fill;
            wheelGrid.Controls.Add(physicalWheelCheck, 0, 1);

            var calRow = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, BackColor = Theme.Surface, Margin = new Padding(0), Padding = new Padding(0, 4, 0, 0) };
            var calBtn = Button("Calibrar volante", CalibrateWheel, PitButtonKind.Primary);
            calRow.Controls.Add(calBtn);
            wheelGrid.Controls.Add(calRow, 0, 2);

            steeringStatus.Dock = DockStyle.Fill;
            steeringStatus.ForeColor = Theme.Muted;
            steeringStatus.Font = new Font(Theme.BodyFont, 8.8f);
            steeringStatus.TextAlign = ContentAlignment.TopLeft;
            wheelGrid.Controls.Add(steeringStatus, 0, 3);
        }

        void BuildSystemPage(SettingsPage page)
        {
            PageHeading(page, "07 · SISTEMA", "Atalhos e Preferências", "Controle rápido na pista e comportamento em segundo plano.");

            // Primary Visibility Hotkey Card
            var keyCard = new SettingsCard { Height = 140, AccentTop = true, Margin = new Padding(0, 0, 0, 14) };
            page.Controls.Add(keyCard);
            var table = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 3, BackColor = Theme.Surface };
            table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 160));
            table.RowStyles.Add(new RowStyle(SizeType.Absolute, 32));
            table.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));
            table.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            keyCard.Controls.Add(table);

            var title = Label("Mostrar / ocultar overlay na pista", 30);
            title.Font = new Font(Theme.BodyFont, 11.5f, FontStyle.Bold);
            title.Dock = DockStyle.Fill;
            table.Controls.Add(title, 0, 0);

            hotkey.Dock = DockStyle.Fill;
            hotkey.ForeColor = Theme.Accent;
            hotkey.Font = new Font(Theme.DataFont, 15f, FontStyle.Bold);
            hotkey.TextAlign = ContentAlignment.MiddleRight;
            table.Controls.Add(hotkey, 1, 0);

            var description = Label("Alterna todos os painéis durante a pilotagem. No menu e na garagem eles se ocultam sozinhos.", 34);
            description.ForeColor = Theme.Muted;
            description.Font = new Font(Theme.BodyFont, 8.8f);
            description.Dock = DockStyle.Fill;
            table.Controls.Add(description, 0, 1);
            table.SetColumnSpan(description, 2);

            var bind = Button("Alterar atalho", BindKey, PitButtonKind.Primary);
            bind.Margin = new Padding(0, 4, 0, 0);
            table.Controls.Add(bind, 0, 2);

            // Global Fixed Hotkeys Card
            var fixedCard = new SettingsCard { Height = 128, Margin = new Padding(0, 0, 0, 14) };
            page.Controls.Add(fixedCard);
            var fixedGrid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 4, BackColor = Theme.Surface };
            fixedGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 155));
            fixedGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            foreach (int h in new[] { 24, 24, 24, 24 }) fixedGrid.RowStyles.Add(new RowStyle(SizeType.Absolute, h));
            fixedCard.Controls.Add(fixedGrid);

            var fixedTitle = Label("OUTROS ATALHOS", 22);
            fixedTitle.Font = new Font(Theme.DataFont, 8.5f, FontStyle.Bold);
            fixedTitle.ForeColor = Theme.Accent;
            fixedGrid.Controls.Add(fixedTitle, 0, 0);
            fixedGrid.SetColumnSpan(fixedTitle, 2);

            AddHotkeyHintRow(fixedGrid, 1, "Ctrl + Alt + O", "Abrir esta janela de configuração");
            AddHotkeyHintRow(fixedGrid, 2, "Ctrl + Alt + L", "Posicionar / travar painéis na pista");
            AddHotkeyHintRow(fixedGrid, 3, "Esc", "Concluir posicionamento");

            // Background & Window Mode Card
            var prefCard = new SettingsCard { Height = 104, Margin = new Padding(0, 0, 0, 14) };
            page.Controls.Add(prefCard);
            var prefGrid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, BackColor = Theme.Surface, Margin = new Padding(0) };
            prefGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            prefGrid.RowStyles.Add(new RowStyle(SizeType.Absolute, 24));
            prefGrid.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            prefCard.Controls.Add(prefGrid);

            var prefTitle = Label("JANELA DO JOGO E BANDEJA", 22);
            prefTitle.Font = new Font(Theme.DataFont, 8.5f, FontStyle.Bold);
            prefTitle.ForeColor = Theme.Accent;
            prefTitle.Dock = DockStyle.Fill;
            prefGrid.Controls.Add(prefTitle, 0, 0);

            var explain = Label("Use o Le Mans Ultimate em Janela sem Bordas. Fechar no X mantém o Arts ativo na bandeja do Windows; para encerrar tudo, clique em Encerrar app.", 44);
            explain.ForeColor = Theme.Muted;
            explain.Font = new Font(Theme.BodyFont, 8.8f);
            explain.Dock = DockStyle.Fill;
            prefGrid.Controls.Add(explain, 0, 1);
        }

        void AddHotkeyHintRow(TableLayoutPanel grid, int row, string combo, string meaning)
        {
            var k = Label(combo, 22);
            k.Font = new Font(Theme.DataFont, 9.5f, FontStyle.Bold);
            k.ForeColor = Theme.Text;
            k.Dock = DockStyle.Fill;
            var m = Label(meaning, 22);
            m.ForeColor = Theme.Muted;
            m.Font = new Font(Theme.BodyFont, 9f);
            m.Dock = DockStyle.Fill;
            grid.Controls.Add(k, 0, row);
            grid.Controls.Add(m, 1, row);
        }
    }
}
