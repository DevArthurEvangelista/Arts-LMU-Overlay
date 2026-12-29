using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Arthur.LmuOverlay
{
    internal sealed class LearningCanvas : Control
    {
        public LearningComparison Comparison;
        public int Selected = -1;
        public double CursorDistance = -1.0;
        public bool ZoomFollow;
        public bool RealTimeGhost;
        public bool IsMap;
        public Action<int> SelectionChanged;
        public Action<double> CursorScrubbed;
        public Action PlayToggleRequested;
        bool dragging;
        double dragAnchorDist = -1.0;

        public LearningCanvas(bool map)
        {
            IsMap = map;
            Dock = DockStyle.Fill;
            Margin = new Padding(0, 0, 0, 6);
            TabStop = map;
            Cursor = Cursors.Cross;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.Selectable, true);
            AccessibleName = map ? "Mapa dos trechos com miniatura dos carros." : "Gráficos de delta, velocidade e pedais por distância";
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (IsMap) LearningPainter.Map(e.Graphics, ClientRectangle, Comparison, Selected, CursorDistance, ZoomFollow, RealTimeGhost);
            else LearningPainter.Charts(e.Graphics, ClientRectangle, Comparison, Selected, CursorDistance);
            if (Focused) ControlPaint.DrawFocusRectangle(e.Graphics, Rectangle.Inflate(ClientRectangle, -3, -3), Theme.Text, Theme.Surface);
        }

        void HandlePointer(Point loc, bool selectSeg, bool isDragMove)
        {
            if (Comparison == null) return;
            if (IsMap)
            {
                // On zoomed follow camera, dragging moves the camera itself -> only process direct click (no feedback-loop drag!)
                if (isDragMove && ZoomFollow) return;
                double refDist = isDragMove ? dragAnchorDist : CursorDistance;
                double dist = LearningPainter.HitMapDistance(Comparison, ClientRectangle, loc, ZoomFollow, refDist, RealTimeGhost);
                if (Format.Finite(dist))
                {
                    if (CursorScrubbed != null) CursorScrubbed(dist);
                    if (selectSeg && SelectionChanged != null && Comparison.Segments != null && Comparison.Segments.Length > 0)
                    {
                        int seg = Math.Max(0, Math.Min(Comparison.Segments.Length - 1, (int)(dist / Math.Max(1.0, Comparison.Segments[0].End))));
                        SelectionChanged(seg);
                    }
                }
            }
            else
            {
                double dist = LearningPainter.HitChartDistance(Comparison, ClientRectangle, loc);
                if (Format.Finite(dist) && CursorScrubbed != null)
                    CursorScrubbed(dist);
            }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            Focus();
            dragging = true;
            dragAnchorDist = CursorDistance;
            HandlePointer(e.Location, IsMap, false);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (dragging && e.Button == MouseButtons.Left)
                HandlePointer(e.Location, false, true);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            dragging = false;
        }

        protected override bool IsInputKey(Keys keyData)
        { return keyData == Keys.Left || keyData == Keys.Right || keyData == Keys.Space || base.IsInputKey(keyData); }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode == Keys.Space && PlayToggleRequested != null)
            {
                PlayToggleRequested();
                e.Handled = true;
                return;
            }
            if (IsMap && Comparison != null && (e.KeyCode == Keys.Left || e.KeyCode == Keys.Right))
            {
                if (SelectionChanged != null)
                    SelectionChanged(Math.Max(0, Math.Min(Comparison.Segments.Length - 1, Selected + (e.KeyCode == Keys.Left ? -1 : 1))));
                e.Handled = true;
            }
        }

        protected override void OnResize(EventArgs e) { base.OnResize(e); Invalidate(); }
    }

    public sealed class LearningWindow : Form
    {
        static readonly Font WinBodyFont = new Font(Theme.BodyFont, 9.8f);
        static readonly Font WinTitleFont = new Font(Theme.DisplayFont, 21f, FontStyle.Bold);
        static readonly Font WinFieldFont = new Font(Theme.BodyFont, 8.6f);
        static readonly Font WinGridFont = new Font(Theme.DataFont, 10f);
        static readonly Font WinGridHeaderFont = new Font(Theme.BodyFont, 8.8f);
        static readonly Font WinGridTextFont = new Font(Theme.BodyFont, 9.8f);
        static readonly Font WinReplayFont = new Font(Theme.DataFont, 9.5f, FontStyle.Bold);

        sealed class Pilot
        {
            public string Key, Name, Class;
            public bool Own;
            public LearningReferenceEntry ExternalRef;
            public override string ToString()
            {
                if (ExternalRef != null) return ExternalRef.ToString();
                return Name + (Own ? " (você)" : "") + " • " + Class;
            }
        }
        sealed class Catalog { public LearningSession[] Sessions; public string Warning; }
        sealed class LapList { public LearningLapInfo[] Laps; public LearningReferenceEntry[] Refs; public string Warning; }

        readonly LearningStore store;
        readonly LearningReferenceStore refStore = LearningReferenceStore.Default;
        readonly LearningPump recorder;
        readonly ComboBox sessions = Select("Sessão gravada");
        readonly ComboBox pilotA = Select("Piloto da volta A");
        readonly ComboBox lapA = Select("Volta A");
        readonly ComboBox pilotB = Select("Piloto ou referência .ld B");
        readonly ComboBox lapB = Select("Volta de referência B");
        readonly ComboBox segmentSize = Select("Tamanho dos microsetores em metros");
        readonly ComboBox replaySpeed = Select("Velocidade do replay");
        readonly Label status = SettingsUi.Label("", 26);
        readonly Label notice = SettingsUi.Label("", 36);
        readonly Label historyNotice = SettingsUi.Label("", 42);
        readonly Label replayTimeLabel = SettingsUi.Label("0:00.0", 24);
        readonly DataGridView history = Grid("Histórico das voltas");
        readonly DataGridView sectors = Grid("Comparação dos três setores oficiais");
        readonly DataGridView segments = Grid("Microsetores estimados: A menos B");
        readonly DataGridView losses = Grid("Onde você mais perdeu tempo");
        readonly LearningCanvas map = new LearningCanvas(true);
        readonly LearningCanvas charts = new LearningCanvas(false);
        readonly TabControl tabs = new TabControl { Dock = DockStyle.Fill, Margin = new Padding(0) };
        readonly TrackBar scrubber = new TrackBar { Minimum = 0, Maximum = 1000, TickStyle = TickStyle.None, AutoSize = false, Height = 26, Dock = DockStyle.Fill, BackColor = Theme.Surface };
        readonly System.Windows.Forms.Timer refreshTimer = new System.Windows.Forms.Timer { Interval = 2000 };
        readonly System.Windows.Forms.Timer analysisTimer = new System.Windows.Forms.Timer { Interval = 180 };
        readonly System.Windows.Forms.Timer replayTimer = new System.Windows.Forms.Timer { Interval = 33 };

        LearningLapInfo[] laps = new LearningLapInfo[0];
        LearningReferenceEntry[] trackRefs = new LearningReferenceEntry[0];
        bool syncing, loading, analysisBusy, playing, zoomFollow;
        double replayElapsedSec, cursorDistance;
        readonly System.Diagnostics.Stopwatch replayClock = new System.Diagnostics.Stopwatch();
        double lastReplayTickSec;
        int revision = -1, loadRequest, analysisRequest;
        string diskWarning = "", displayedKey = "", loadedSession = "", pendingImportBanner = "";
        PitButton refreshButton, importRefBtn, bestLapBtn, playBtn, zoomBtn, lossesTabBtn, segmentsTabBtn;
        public Action<bool> PopupStateChanged;

        public LearningWindow(LearningStore storage, LearningPump recording)
        {
            store = storage;
            recorder = recording;
            Text = "Análise de Voltas • " + AppInfo.Name;
            AccessibleName = Text;
            Font = WinBodyFont;
            BackColor = Theme.Background;
            ForeColor = Theme.Text;
            AutoScaleMode = AutoScaleMode.Dpi;
            StartPosition = FormStartPosition.CenterScreen;
            WindowChrome.ApplyDarkTitleBar(this);
            var area = Screen.PrimaryScreen.WorkingArea;
            MinimumSize = new Size(Math.Min(1100, Math.Max(680, area.Width - 24)), Math.Min(720, Math.Max(500, area.Height - 40)));
            ClientSize = new Size(Math.Min(1360, Math.Max(MinimumSize.Width, area.Width - 48)), Math.Min(900, Math.Max(MinimumSize.Height, area.Height - 80)));

            var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 5, Padding = new Padding(16, 10, 16, 12) };
            foreach (float size in new[] { 38f, 26f, 58f, 58f }) root.RowStyles.Add(new RowStyle(SizeType.Absolute, size));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            Controls.Add(root);

            var title = SettingsUi.Label("Análise de Voltas & Replay", 34);
            title.Font = WinTitleFont;
            title.Dock = DockStyle.Fill;
            root.Controls.Add(title, 0, 0);

            status.Dock = DockStyle.Fill;
            status.ForeColor = Theme.Muted;
            root.Controls.Add(status, 0, 1);

            var sessionRow = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, Margin = new Padding(0) };
            sessionRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            sessionRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 148));
            sessionRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 144));
            sessionRow.Controls.Add(Field("SESSÃO GRAVADA", sessions), 0, 0);
            importRefBtn = SettingsUi.Button("Importar volta (.ld)", ImportReferenceFiles, PitButtonKind.Primary);
            importRefBtn.Anchor = AnchorStyles.Bottom | AnchorStyles.Right;
            importRefBtn.Margin = new Padding(8, 0, 0, 5);
            sessionRow.Controls.Add(importRefBtn, 1, 0);
            refreshButton = SettingsUi.Button("Atualizar", RefreshCatalog, PitButtonKind.Secondary);
            refreshButton.Anchor = AnchorStyles.Bottom | AnchorStyles.Right;
            refreshButton.Margin = new Padding(8, 0, 0, 5);
            sessionRow.Controls.Add(refreshButton, 2, 0);
            root.Controls.Add(sessionRow, 0, 2);

            var aRow = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, Margin = new Padding(0) };
            aRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 45));
            aRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 55));
            aRow.Controls.Add(Field("SEU PILOTO (A)", pilotA), 0, 0);
            aRow.Controls.Add(Field("SUA VOLTA (A)", lapA), 1, 0);
            root.Controls.Add(aRow, 0, 3);
            root.Controls.Add(tabs, 0, 4);

            BuildHistory();
            BuildComparison();

            foreach (var combo in new[] { sessions, pilotA, lapA, pilotB, lapB, segmentSize, replaySpeed })
            {
                combo.DropDown += delegate { if (PopupStateChanged != null) PopupStateChanged(true); };
                combo.DropDownClosed += delegate { if (PopupStateChanged != null) PopupStateChanged(false); };
            }

            sessions.SelectedIndexChanged += delegate { if (!syncing) LoadLaps(); };
            pilotA.SelectedIndexChanged += delegate { if (!syncing) FillA(null); };
            pilotB.SelectedIndexChanged += delegate { if (!syncing) FillB(null); };
            lapA.SelectedIndexChanged += delegate { if (!syncing) { SelectHistory(); QueueComparison(); } };
            lapB.SelectedIndexChanged += delegate { if (!syncing) QueueComparison(); };
            segmentSize.Items.AddRange(new object[] { 100, 200, 500 });
            segmentSize.SelectedItem = 200;
            segmentSize.SelectedIndexChanged += delegate { if (!syncing) QueueComparison(); };

            replaySpeed.Items.AddRange(new object[] { "0.25×", "0.5×", "1×", "2×" });
            replaySpeed.SelectedIndex = 2; // 1× real time

            history.SelectionChanged += delegate
            {
                if (syncing || history.CurrentRow == null) return;
                var info = history.CurrentRow.Tag as LearningLapInfo;
                if (info != null && lapA.SelectedItem != info) lapA.SelectedItem = info;
            };
            history.CellDoubleClick += delegate(object sender, DataGridViewCellEventArgs e) { if (e.RowIndex >= 0) tabs.SelectedIndex = 1; };

            map.SelectionChanged = SelectSegment;
            map.CursorScrubbed = OnManualScrub;
            map.PlayToggleRequested = ToggleReplay;
            charts.CursorScrubbed = OnManualScrub;
            charts.PlayToggleRequested = ToggleReplay;

            segments.SelectionChanged += delegate
            {
                if (!syncing && segments.CurrentRow != null)
                {
                    int idx = segments.CurrentRow.Index;
                    Highlight(idx);
                    if (map.Comparison != null && idx >= 0 && idx < map.Comparison.Segments.Length)
                        SetCursorDistance(map.Comparison.Segments[idx].Start, false);
                }
            };

            losses.SelectionChanged += delegate
            {
                if (!syncing && losses.CurrentRow != null)
                    JumpToLossRow(losses.CurrentRow.Index, false);
            };
            losses.CellClick += delegate(object sender, DataGridViewCellEventArgs e)
            {
                if (e.RowIndex >= 0) JumpToLossRow(e.RowIndex, true);
            };

            scrubber.Scroll += delegate
            {
                if (syncing || map.Comparison == null) return;
                StopReplay();
                double d = (scrubber.Value / 1000.0) * map.Comparison.Length;
                SetCursorDistance(d, true);
            };

            refreshTimer.Tick += delegate { UpdateStatus(); if (!loading && recorder != null && revision != recorder.Revision) RefreshCatalog(); };
            analysisTimer.Tick += delegate { analysisTimer.Stop(); Analyze(); };
            replayTimer.Tick += OnReplayTick;
            Shown += delegate { RefreshCatalog(); refreshTimer.Start(); };
        }

        static ComboBox Select(string accessible)
        {
            var combo = SettingsUi.Select(accessible);
            combo.DropDown += delegate
            {
                int width = combo.Width;
                foreach (var item in combo.Items) width = Math.Max(width, TextRenderer.MeasureText(item.ToString(), combo.Font).Width + 32);
                combo.DropDownWidth = Math.Min(Screen.FromControl(combo).WorkingArea.Width - 32, width);
            };
            return combo;
        }

        static DataGridView Grid(string name)
        {
            var g = new DataGridView
            {
                Dock = DockStyle.Fill, AccessibleName = name, ReadOnly = true, AllowUserToAddRows = false, AllowUserToDeleteRows = false,
                AllowUserToResizeRows = false, AllowUserToOrderColumns = false, RowHeadersVisible = false, MultiSelect = false,
                SelectionMode = DataGridViewSelectionMode.FullRowSelect, BackgroundColor = Theme.Background, BorderStyle = BorderStyle.None,
                GridColor = Theme.Grid, EnableHeadersVisualStyles = false, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
                ColumnHeadersHeight = 30, ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing
            };
            g.DefaultCellStyle = new DataGridViewCellStyle { BackColor = Theme.Surface, ForeColor = Theme.Text, SelectionBackColor = Theme.Player, SelectionForeColor = Theme.Text, Font = WinGridFont, Padding = new Padding(4, 2, 4, 2) };
            g.ColumnHeadersDefaultCellStyle = new DataGridViewCellStyle { BackColor = Theme.Background, ForeColor = Theme.Muted, SelectionBackColor = Theme.Background, Font = WinGridHeaderFont, Padding = new Padding(4) };
            g.AlternatingRowsDefaultCellStyle.BackColor = Theme.Background;
            g.RowTemplate.Height = 30;
            return g;
        }

        static void Column(DataGridView grid, string text, float weight, bool numeric = true)
        {
            int i = grid.Columns.Add("c" + grid.Columns.Count, text);
            var column = grid.Columns[i];
            column.FillWeight = weight;
            column.MinimumWidth = numeric ? 52 : 84;
            column.SortMode = DataGridViewColumnSortMode.NotSortable;
            if (numeric) column.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleRight;
            else column.DefaultCellStyle.Font = WinGridTextFont;
        }

        static Control Field(string name, Control control)
        {
            var field = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, Margin = new Padding(0, 0, 8, 2) };
            field.RowStyles.Add(new RowStyle(SizeType.Absolute, 21));
            field.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            var label = SettingsUi.Label(name, 21);
            label.Font = WinFieldFont;
            label.ForeColor = Theme.Muted;
            label.Dock = DockStyle.Fill;
            label.Click += delegate { control.Focus(); };
            control.Margin = new Padding(0, 0, 0, 3);
            field.Controls.Add(label, 0, 0);
            field.Controls.Add(control, 0, 1);
            return field;
        }

        void BuildHistory()
        {
            var page = new TabPage("  Histórico  ") { BackColor = Theme.Background, Padding = new Padding(10) };
            tabs.TabPages.Add(page);
            var body = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3 };
            body.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
            body.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            body.RowStyles.Add(new RowStyle(SizeType.Absolute, 46));
            page.Controls.Add(body);
            historyNotice.Dock = DockStyle.Fill;
            historyNotice.ForeColor = Theme.Muted;
            body.Controls.Add(historyNotice, 0, 0);
            body.Controls.Add(history, 0, 1);
            Column(history, "VOLTA", 55);
            Column(history, "TEMPO", 120);
            Column(history, "SETOR 1", 95);
            Column(history, "SETOR 2", 95);
            Column(history, "SETOR 3", 95);
            Column(history, "ESTADO DA VOLTA", 240, false);
            var action = SettingsUi.Button("Comparar esta volta ▶", () => tabs.SelectedIndex = 1, PitButtonKind.Primary);
            action.Anchor = AnchorStyles.Left | AnchorStyles.Bottom;
            action.Margin = new Padding(0, 8, 0, 0);
            body.Controls.Add(action, 0, 2);
        }

        void BuildComparison()
        {
            var page = new TabPage("  Comparar & Replay  ") { BackColor = Theme.Background, Padding = new Padding(10) };
            tabs.TabPages.Add(page);
            var body = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Margin = new Padding(0) };
            body.RowStyles.Add(new RowStyle(SizeType.Absolute, 58));
            body.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
            body.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            page.Controls.Add(body);

            var row = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 4, Margin = new Padding(0) };
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 48));
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 52));
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 146));
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 92));
            row.Controls.Add(Field("COMPARAR COM (PILOTO OU REFERÊNCIA)", pilotB), 0, 0);
            row.Controls.Add(Field("VOLTA B", lapB), 1, 0);
            bestLapBtn = SettingsUi.Button("Melhor válida", () =>
            {
                var selected = pilotB.SelectedItem as Pilot;
                if (selected == null || selected.ExternalRef != null) return;
                var bestLap = LearningComparison.Best(laps.Where(l => l.DriverKey == selected.Key));
                if (bestLap == null) { notice.Text = "Este piloto ainda não tem volta válida gravada."; return; }
                lapB.SelectedItem = bestLap;
            });
            bestLapBtn.Anchor = AnchorStyles.Bottom | AnchorStyles.Left;
            bestLapBtn.Margin = new Padding(0, 0, 8, 5);
            row.Controls.Add(bestLapBtn, 2, 0);
            row.Controls.Add(Field("BLOCO (m)", segmentSize), 3, 0);
            body.Controls.Add(row, 0, 0);

            notice.Dock = DockStyle.Fill;
            notice.ForeColor = Theme.Muted;
            body.Controls.Add(notice, 0, 1);

            var columns = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, Margin = new Padding(0) };
            columns.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 46));
            columns.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 54));
            body.Controls.Add(columns, 0, 2);

            // LEFT COLUMN: Map + Interactive Replay Bar + Official Sectors Grid
            var left = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Margin = new Padding(0, 0, 10, 0) };
            left.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            left.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
            left.RowStyles.Add(new RowStyle(SizeType.Absolute, 152));
            left.Controls.Add(map, 0, 0);

            // Replay Control Strip (Play/Pause + Speed + Scrubber + Zoom Follow)
            var replayBar = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 5, BackColor = Theme.Surface, Padding = new Padding(6, 4, 6, 4), Margin = new Padding(0, 0, 0, 6) };
            replayBar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 88));
            replayBar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 66));
            replayBar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            replayBar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 78));
            replayBar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 118));

            playBtn = SettingsUi.Button("▶ Play", ToggleReplay, PitButtonKind.Primary);
            playBtn.MinimumSize = new Size(80, 28);
            playBtn.Height = 28;
            playBtn.Margin = new Padding(0, 2, 6, 0);
            replayBar.Controls.Add(playBtn, 0, 0);

            replaySpeed.Margin = new Padding(0, 2, 6, 0);
            replayBar.Controls.Add(replaySpeed, 1, 0);

            scrubber.Margin = new Padding(2, 4, 4, 0);
            replayBar.Controls.Add(scrubber, 2, 0);

            replayTimeLabel.Font = WinReplayFont;
            replayTimeLabel.ForeColor = Theme.Text;
            replayTimeLabel.TextAlign = ContentAlignment.MiddleCenter;
            replayTimeLabel.Dock = DockStyle.Fill;
            replayBar.Controls.Add(replayTimeLabel, 3, 0);

            zoomBtn = SettingsUi.Button("Zoom carros", ToggleZoom, PitButtonKind.Secondary);
            zoomBtn.MinimumSize = new Size(110, 28);
            zoomBtn.Height = 28;
            zoomBtn.Margin = new Padding(4, 2, 0, 0);
            replayBar.Controls.Add(zoomBtn, 4, 0);
            left.Controls.Add(replayBar, 0, 1);

            left.Controls.Add(sectors, 0, 2);
            columns.Controls.Add(left, 0, 0);
            Column(sectors, "OFICIAL", 76, false);
            Column(sectors, "VOCÊ (A)", 95);
            Column(sectors, "REF (B)", 95);
            Column(sectors, "A − B", 100);

            // RIGHT COLUMN: 3-Chart Telemetry Stack + Switchable "Top 5 Perdas" / "Microsetores" Grid
            var right = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Margin = new Padding(0) };
            right.RowStyles.Add(new RowStyle(SizeType.Percent, 60));
            right.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));
            right.RowStyles.Add(new RowStyle(SizeType.Percent, 40));
            right.Controls.Add(charts, 0, 0);

            var gridTabs = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, BackColor = Theme.Background, Margin = new Padding(0) };
            lossesTabBtn = SettingsUi.Button("Onde mais perdeu tempo (Top 5)", () => SwitchBottomGrid(true), PitButtonKind.Primary);
            lossesTabBtn.MinimumSize = new Size(210, 28);
            lossesTabBtn.Height = 28;
            lossesTabBtn.Margin = new Padding(0, 3, 8, 0);
            segmentsTabBtn = SettingsUi.Button("Todos os microsetores", () => SwitchBottomGrid(false), PitButtonKind.Subtle);
            segmentsTabBtn.MinimumSize = new Size(150, 28);
            segmentsTabBtn.Height = 28;
            segmentsTabBtn.Margin = new Padding(0, 3, 0, 0);
            gridTabs.Controls.Add(lossesTabBtn);
            gridTabs.Controls.Add(segmentsTabBtn);
            right.Controls.Add(gridTabs, 0, 1);

            var gridHost = new Panel { Dock = DockStyle.Fill, Margin = new Padding(0), BackColor = Theme.Background };
            gridHost.Controls.Add(losses);
            gridHost.Controls.Add(segments);
            segments.Visible = false;
            right.Controls.Add(gridHost, 0, 2);
            columns.Controls.Add(right, 1, 0);

            Column(losses, "#", 36);
            Column(losses, "TRECHO (m)", 104, false);
            Column(losses, "PERDA", 82);
            Column(losses, "DIAGNÓSTICO (CLIQUE PARA FOCAR)", 260, false);

            Column(segments, "TRECHO (m)", 110, false);
            Column(segments, "A (s)", 76);
            Column(segments, "B (s)", 76);
            Column(segments, "A − B", 88);
            Column(segments, "LEITURA", 110, false);
        }

        void SwitchBottomGrid(bool showLosses)
        {
            losses.Visible = showLosses;
            segments.Visible = !showLosses;
            if (lossesTabBtn != null) lossesTabBtn.Kind = showLosses ? PitButtonKind.Primary : PitButtonKind.Subtle;
            if (segmentsTabBtn != null) segmentsTabBtn.Kind = showLosses ? PitButtonKind.Subtle : PitButtonKind.Primary;
        }

        static string FormatReplayClock(double sec)
        {
            if (!Format.Finite(sec) || sec < 0) return "0:00.0";
            if (sec < 0.0005) return "0:00.000";
            return Format.Lap(sec);
        }

        double SpeedMultiplier()
        {
            switch (replaySpeed.SelectedIndex)
            {
                case 0: return 0.25;
                case 1: return 0.5;
                case 3: return 2.0;
                default: return 1.0;
            }
        }

        void ToggleReplay()
        {
            var c = map.Comparison;
            if (c == null) return;
            if (playing) { StopReplay(); return; }
            double minT = Format.Finite(c.FirstValidTimeA) ? c.FirstValidTimeA : 0.0;
            double maxT = Format.Finite(c.LapDurationA) && c.LapDurationA > minT + 1.0 ? c.LapDurationA : 100.0;
            if (replayElapsedSec < minT || replayElapsedSec >= maxT - 0.1) replayElapsedSec = minT;
            playing = true;
            replayClock.Restart();
            lastReplayTickSec = 0.0;
            playBtn.Text = "⏸ Pausar";
            playBtn.Kind = PitButtonKind.Danger;
            replayTimer.Start();
        }

        void StopReplay()
        {
            playing = false;
            replayTimer.Stop();
            replayClock.Stop();
            if (playBtn != null) { playBtn.Text = "▶ Play"; playBtn.Kind = PitButtonKind.Primary; }
        }

        void ToggleZoom()
        {
            zoomFollow = !zoomFollow;
            map.ZoomFollow = zoomFollow;
            zoomBtn.Kind = zoomFollow ? PitButtonKind.Primary : PitButtonKind.Secondary;
            zoomBtn.Text = zoomFollow ? "Mapa inteiro" : "Zoom carros";
            map.Invalidate();
        }

        void OnReplayTick(object sender, EventArgs e)
        {
            var c = map.Comparison;
            if (!playing || c == null) { StopReplay(); return; }
            double nowClock = replayClock.Elapsed.TotalSeconds;
            double dtReal = Format.Clamp(nowClock - lastReplayTickSec, 0.005, 0.10);
            lastReplayTickSec = nowClock;

            double minT = Format.Finite(c.FirstValidTimeA) ? c.FirstValidTimeA : 0.0;
            double maxT = Format.Finite(c.LapDurationA) && c.LapDurationA > minT + 1.0 ? c.LapDurationA : 100.0;
            replayElapsedSec += dtReal * SpeedMultiplier();
            if (replayElapsedSec >= maxT)
                replayElapsedSec = minT;
            double distA = c.DistanceForTime(c.TimeA, replayElapsedSec);
            if (Format.Finite(distA))
                SetCursorDistance(distA, true);
            else
                replayTimeLabel.Text = FormatReplayClock(replayElapsedSec);
        }

        void OnManualScrub(double dist)
        {
            StopReplay();
            SetCursorDistance(dist, true);
        }

        void SetCursorDistance(double dist, bool realTimeGhost)
        {
            var c = map.Comparison;
            if (c == null) return;
            cursorDistance = Format.Clamp(dist, 0.0, c.Length);
            map.CursorDistance = charts.CursorDistance = cursorDistance;
            map.RealTimeGhost = realTimeGhost;
            var snap = c.SampleAtDistance(cursorDistance, realTimeGhost);
            if (!playing && Format.Finite(snap.TimeA)) replayElapsedSec = snap.TimeA;
            replayTimeLabel.Text = Format.Finite(snap.TimeA) ? FormatReplayClock(snap.TimeA) : FormatReplayClock(replayElapsedSec);
            syncing = true;
            int scVal = (int)Math.Round(Format.Clamp(cursorDistance / Math.Max(1.0, c.Length), 0.0, 1.0) * 1000.0);
            if (scrubber.Value != scVal) scrubber.Value = scVal;
            syncing = false;
            map.Invalidate();
            charts.Invalidate();
        }

        void JumpToLossRow(int rowIdx, bool autoZoom)
        {
            var c = map.Comparison;
            if (c == null || c.TopLosses == null || rowIdx < 0 || rowIdx >= c.TopLosses.Length) return;
            StopReplay();
            var lz = c.TopLosses[rowIdx];
            if (autoZoom && !zoomFollow) ToggleZoom();
            SetCursorDistance(Math.Max(0.0, lz.StartMeters), true);
            if (c.Segments != null && c.Segments.Length > 0)
            {
                int seg = Math.Max(0, Math.Min(c.Segments.Length - 1, (int)(lz.FocusMeters / Math.Max(1.0, c.Segments[0].End))));
                Highlight(seg);
            }
        }

        void ImportReferenceFiles()
        {
            if (PopupStateChanged != null) PopupStateChanged(true);
            string[] files = null;
            try
            {
                using (var dlg = new OpenFileDialog())
                {
                    dlg.Title = "Importar voltas de referência MoTeC (.ld / .zip) para Análise e Frenagem";
                    dlg.Filter = "MoTeC / Pacotes|*.ld;*.zip|MoTeC (*.ld)|*.ld|Pacotes (*.zip)|*.zip";
                    dlg.Multiselect = true;
                    dlg.CheckFileExists = true;
                    if (dlg.ShowDialog(this) == DialogResult.OK) files = dlg.FileNames;
                }
            }
            finally { if (PopupStateChanged != null) PopupStateChanged(false); }
            if (files == null || files.Length == 0) return;

            importRefBtn.Enabled = false;
            notice.Text = "Importando telemetria .ld (curvas de frenagem + traçado GPS completo)…";
            Background(() => BrakingBatchImporter.ImportPaths(files, BrakingSlot.TrackBest, false),
                report =>
                {
                    importRefBtn.Enabled = true;
                    displayedKey = "";
                    pendingImportBanner = report != null ? report.Summary() : "Nenhum arquivo compatível.";
                    notice.Text = pendingImportBanner;
                    LoadLaps();
                },
                err =>
                {
                    importRefBtn.Enabled = true;
                    notice.Text = "Falha ao importar .ld: " + err.Message;
                });
        }

        void Post(Action action)
        {
            if (IsDisposed || !IsHandleCreated) return;
            try { BeginInvoke((Action)(() => { if (!IsDisposed) action(); })); } catch (InvalidOperationException) { }
        }

        void Background<T>(Func<T> work, Action<T> success, Action<Exception> failed)
        {
            Task.Factory.StartNew(work).ContinueWith(t =>
            {
                if (t.IsFaulted) { var error = t.Exception.GetBaseException(); Post(() => failed(error)); }
                else { var result = t.Result; Post(() => success(result)); }
            });
        }

        void UpdateStatus()
        {
            if (recorder == null)
            {
                status.Text = "Modo offline • analisando sessões salvas";
                status.ForeColor = Theme.Muted;
                return;
            }
            status.Text = recorder.Error.Length > 0 ? recorder.Error : recorder.Status;
            if (recorder.UnsavedLaps > 0) status.Text += " • " + recorder.UnsavedLaps + " volta(s) não salvas";
            if (recorder.DroppedFrames > 0) status.Text += " • houve intervalos sem amostras";
            status.ForeColor = recorder.Error.Length > 0 ? Theme.Fuel : Theme.Muted;
        }

        void RefreshCatalog()
        {
            if (loading) return;
            loading = true;
            refreshButton.Enabled = false;
            int seenRevision = recorder != null ? recorder.Revision : 0;
            UpdateStatus();
            if (sessions.Items.Count == 0) historyNotice.Text = "Lendo sessões salvas…";
            Background(() => { string warning; var values = store.Sessions(out warning); return new Catalog { Sessions = values, Warning = warning }; }, result =>
            {
                var selected = sessions.SelectedItem as LearningSession;
                string id = selected == null ? null : selected.Id;
                revision = seenRevision;
                diskWarning = result.Warning;
                syncing = true;
                sessions.Items.Clear();
                sessions.Items.AddRange(result.Sessions);
                sessions.SelectedItem = result.Sessions.FirstOrDefault(s => s.Id == id) ?? result.Sessions.FirstOrDefault();
                syncing = false;
                loading = false;
                refreshButton.Enabled = true;
                LoadLaps();
            }, e =>
            {
                loading = false;
                refreshButton.Enabled = true;
                revision = seenRevision;
                notice.Text = "Não foi possível ler as sessões: " + e.Message;
                historyNotice.Text = notice.Text;
            });
        }

        void LoadLaps()
        {
            var session = sessions.SelectedItem as LearningSession;
            int request = ++loadRequest;
            if (session == null)
            {
                loadedSession = "";
                laps = new LearningLapInfo[0];
                trackRefs = new LearningReferenceEntry[0];
                FillPilots();
                historyNotice.Text = !string.IsNullOrEmpty(pendingImportBanner)
                    ? pendingImportBanner + " — Entre na pista no LMU para gravar suas voltas e comparar."
                    : "Ainda não há voltas gravadas. Deixe o Arts aberto e entre na pista; o histórico é salvo automaticamente.";
                return;
            }
            if (loadedSession != session.Id)
            {
                laps = new LearningLapInfo[0];
                trackRefs = new LearningReferenceEntry[0];
                FillPilots();
                ClearComparison("Lendo voltas desta sessão e referências .ld desta pista…");
                loadedSession = session.Id;
            }
            historyNotice.Text = "Lendo voltas salvas…";
            Background(() =>
            {
                string warning;
                var values = store.Laps(session.Id, out warning);
                var refs = refStore.ListForTrack(session.Track, session.Length);
                return new LapList { Laps = values, Refs = refs, Warning = warning };
            }, result =>
            {
                if (request != loadRequest) return;
                laps = result.Laps;
                trackRefs = result.Refs ?? new LearningReferenceEntry[0];
                FillPilots();
                if (result.Warning.Length > 0) historyNotice.Text = result.Warning;
                else if (diskWarning.Length > 0) historyNotice.Text = diskWarning;
            }, e =>
            {
                if (request != loadRequest) return;
                laps = new LearningLapInfo[0];
                trackRefs = new LearningReferenceEntry[0];
                FillPilots();
                historyNotice.Text = "Não foi possível ler as voltas: " + e.Message;
            });
        }

        void FillPilots()
        {
            var oldA = pilotA.SelectedItem as Pilot;
            var oldB = pilotB.SelectedItem as Pilot;
            var oldLapA = lapA.SelectedItem as LearningLapInfo;
            var oldLapB = lapB.SelectedItem as LearningLapInfo;

            var pilotsA = laps.GroupBy(l => l.DriverKey)
                .Select(g => new Pilot { Key = g.Key, Name = g.First().Driver, Class = g.First().Class, Own = g.Any(l => l.IsPlayer) })
                .OrderByDescending(p => p.Own).ThenBy(p => p.Name).ToArray();

            var pilotsBList = new List<Pilot>(pilotsA.Length + trackRefs.Length);
            // Put matching imported .ld references right at the top of Reference B for 1-click pro comparison!
            for (int i = 0; i < trackRefs.Length; i++)
                pilotsBList.Add(new Pilot { Key = "ext:" + trackRefs[i].FileId, Name = trackRefs[i].Driver, Class = BrakingDatabase.CategoryName((BrakeCategory)trackRefs[i].Category), ExternalRef = trackRefs[i] });
            pilotsBList.AddRange(pilotsA);
            var pilotsB = pilotsBList.ToArray();

            syncing = true;
            pilotA.Items.Clear();
            pilotB.Items.Clear();
            pilotA.Items.AddRange(pilotsA);
            pilotB.Items.AddRange(pilotsB);
            pilotA.SelectedItem = pilotsA.FirstOrDefault(p => oldA != null && p.Key == oldA.Key) ?? pilotsA.FirstOrDefault();

            // Auto-select matching class imported .ld reference if available, else fastest same-session pilot
            Pilot defaultB = null;
            var selA = pilotA.SelectedItem as Pilot;
            if (oldB != null) defaultB = pilotsB.FirstOrDefault(p => p.Key == oldB.Key);
            if (defaultB == null && selA != null && trackRefs.Length > 0)
            {
                var catA = BrakingDatabase.IdentifyCategory(selA.Class, "", "");
                defaultB = pilotsB.FirstOrDefault(p => p.ExternalRef != null && p.ExternalRef.Category == (int)catA && !p.ExternalRef.IsWet);
            }
            if (defaultB == null) defaultB = pilotsA.FirstOrDefault(p => selA == null || p.Key != selA.Key) ?? pilotsB.FirstOrDefault();
            pilotB.SelectedItem = defaultB;
            syncing = false;

            FillA(oldLapA == null ? null : oldLapA.Id);
            FillB(oldLapB == null ? null : oldLapB.Id);
        }

        void FillA(string keep)
        {
            var pilot = pilotA.SelectedItem as Pilot;
            var selected = laps.Where(l => pilot != null && l.DriverKey == pilot.Key).OrderByDescending(l => l.Number).ToArray();
            syncing = true;
            lapA.Items.Clear();
            lapA.Items.AddRange(selected);
            lapA.SelectedItem = selected.FirstOrDefault(l => l.Id == keep) ?? LearningComparison.Best(selected) ?? selected.FirstOrDefault(l => l.Completed) ?? selected.FirstOrDefault();
            int scroll = history.FirstDisplayedScrollingRowIndex;
            history.Rows.Clear();
            foreach (var l in selected)
            {
                int row = history.Rows.Add(l.Number, LearningFormat.Time(l), LearningFormat.Seconds(l.Sector1), LearningFormat.Seconds(l.Sector2), LearningFormat.Seconds(l.Sector3), l.State);
                history.Rows[row].Tag = l;
                if (l.Invalid || l.Unscored) history.Rows[row].Cells[5].Style.ForeColor = Theme.Fuel;
            }
            syncing = false;
            SelectHistory();
            if (scroll >= 0 && scroll < history.Rows.Count) history.FirstDisplayedScrollingRowIndex = scroll;
            string refNote = trackRefs.Length > 0 ? " • " + trackRefs.Length + " referência(s) .ld pronta(s) para comparar!" : "";
            historyNotice.Text = selected.Length == 0
                ? "As voltas aparecem ao cruzar a linha ou encerrar a saída."
                : selected.Length + " volta(s) • " + selected[0].Car + refNote;
            QueueComparison();
        }

        void FillB(string keep)
        {
            var pilot = pilotB.SelectedItem as Pilot;
            syncing = true;
            lapB.Items.Clear();
            if (pilot != null && pilot.ExternalRef != null)
            {
                lapB.Items.Add(pilot.ExternalRef);
                lapB.SelectedIndex = 0;
                lapB.Enabled = false;
            }
            else
            {
                lapB.Enabled = true;
                var selected = laps.Where(l => pilot != null && l.DriverKey == pilot.Key).OrderByDescending(l => l.Number).ToArray();
                lapB.Items.AddRange(selected);
                lapB.SelectedItem = selected.FirstOrDefault(l => l.Id == keep) ?? LearningComparison.Best(selected) ?? selected.FirstOrDefault();
            }
            syncing = false;
            QueueComparison();
        }

        void SelectHistory()
        {
            var lap = lapA.SelectedItem as LearningLapInfo;
            syncing = true;
            history.ClearSelection();
            if (lap != null)
            {
                foreach (DataGridViewRow row in history.Rows)
                {
                    if (((LearningLapInfo)row.Tag).Id == lap.Id) { row.Selected = true; history.CurrentCell = row.Cells[0]; break; }
                }
            }
            syncing = false;
        }

        void QueueComparison() { analysisRequest++; analysisTimer.Stop(); analysisTimer.Start(); }

        void ClearComparison(string message)
        {
            StopReplay();
            displayedKey = "";
            map.Comparison = charts.Comparison = null;
            map.Selected = charts.Selected = -1;
            map.CursorDistance = charts.CursorDistance = -1;
            if (playBtn != null) playBtn.Enabled = false;
            if (zoomBtn != null) zoomBtn.Enabled = false;
            if (bestLapBtn != null) bestLapBtn.Enabled = false;
            map.Invalidate();
            charts.Invalidate();
            sectors.Rows.Clear();
            segments.Rows.Clear();
            losses.Rows.Clear();
            notice.Text = !string.IsNullOrEmpty(pendingImportBanner)
                ? pendingImportBanner + " • " + message
                : message;
        }

        void Analyze()
        {
            if (analysisBusy) return;
            var a = lapA.SelectedItem as LearningLapInfo;
            var bLap = lapB.SelectedItem as LearningLapInfo;
            var bRef = lapB.SelectedItem as LearningReferenceEntry;
            if (a == null || (bLap == null && bRef == null))
            {
                ClearComparison("Escolha sua volta A e uma referência B (ou importe um .ld da pista).");
                return;
            }
            int size = (int)segmentSize.SelectedItem;
            string bId = bRef != null ? "ext:" + bRef.FileId + ":" + bRef.SavedUtc.Ticks : bLap.Id;
            string key = a.Id + "/" + bId + "/" + size;
            if (key == displayedKey) return;

            analysisBusy = true;
            int request = analysisRequest;
            ClearComparison("Alinhando traçados e calculando delta, pedais e perdas por curva…");
            Background(() =>
            {
                var first = store.Load(a.SessionId, a.Id);
                var second = bRef != null
                    ? refStore.LoadReference(bRef.FileId)
                    : (a.Id == bLap.Id ? first : store.Load(bLap.SessionId, bLap.Id));
                return LearningComparison.Build(first, second, size, bRef != null);
            }, result =>
            {
                analysisBusy = false;
                if (request != analysisRequest) { analysisTimer.Start(); return; }
                Display(result);
                displayedKey = key;
            }, e =>
            {
                analysisBusy = false;
                if (request != analysisRequest) { analysisTimer.Start(); return; }
                ClearComparison("Não foi possível comparar estas voltas: " + e.Message);
            });
        }

        void Display(LearningComparison comparison)
        {
            StopReplay();
            replayElapsedSec = 0.0;
            syncing = true;
            map.Comparison = charts.Comparison = comparison;
            sectors.Rows.Clear();
            segments.Rows.Clear();
            losses.Rows.Clear();

            var a = comparison.A.Info;
            var b = comparison.B.Info;
            AddSector("Setor 1", a.Sector1, b.Sector1);
            AddSector("Setor 2", a.Sector2, b.Sector2);
            AddSector("Setor 3", a.Sector3, b.Sector3);
            AddSector("Volta", a.OfficialTime ? a.Time : -1, b.OfficialTime ? b.Time : -1);

            foreach (var s in comparison.Segments)
            {
                int index = segments.Rows.Add(s.Start.ToString("0") + "–" + s.End.ToString("0"), LearningFormat.Seconds(s.TimeA), LearningFormat.Seconds(s.TimeB), LearningFormat.Delta(s.Delta), s.Available ? "Estimado" : "Sem dados");
                if (s.Available) segments.Rows[index].Cells[3].Style.ForeColor = LearningPainter.DeltaColor(s.Delta);
            }

            if (comparison.TopLosses != null && comparison.TopLosses.Length > 0)
            {
                foreach (var lz in comparison.TopLosses)
                {
                    int idx = losses.Rows.Add("#" + lz.Rank, lz.StartMeters.ToString("0") + "–" + lz.EndMeters.ToString("0") + " m", "+" + lz.TimeLostSec.ToString("0.00", Format.Br) + " s", lz.Diagnosis);
                    losses.Rows[idx].Cells[2].Style.ForeColor = Theme.Brake;
                }
            }
            else
            {
                losses.Rows.Add("—", "—", "—", "Nenhuma perda significativa detectada nesta comparação.");
            }
            syncing = false;

            string lossSummary = comparison.TopLosses != null && comparison.TopLosses.Length > 0
                ? " • Maior perda: #" + comparison.TopLosses[0].Rank + " (+" + comparison.TopLosses[0].TimeLostSec.ToString("0.00", Format.Br) + "s em " + comparison.TopLosses[0].FocusMeters.ToString("0") + " m)"
                : "";
            string prefixBanner = !string.IsNullOrEmpty(pendingImportBanner) ? pendingImportBanner + " | " : "";
            pendingImportBanner = "";
            if (playBtn != null) playBtn.Enabled = true;
            if (zoomBtn != null) zoomBtn.Enabled = true;
            if (bestLapBtn != null)
            {
                var selB = pilotB.SelectedItem as Pilot;
                bestLapBtn.Enabled = selB != null && selB.ExternalRef == null;
            }
            notice.Text = prefixBanner + "Dê ▶ Play (Espaço), clique em #1–#5 ou arraste nos gráficos" + lossSummary;
            SelectSegment(0);
            replayElapsedSec = Format.Finite(comparison.FirstValidTimeA) ? comparison.FirstValidTimeA : 0.0;
            SetCursorDistance(0.0, true);
        }

        void AddSector(string title, double a, double b)
        {
            double delta = a > 0 && b > 0 ? a - b : double.NaN;
            int row = sectors.Rows.Add(title, LearningFormat.Seconds(a), LearningFormat.Seconds(b), LearningFormat.Delta(delta));
            if (Format.Finite(delta)) sectors.Rows[row].Cells[3].Style.ForeColor = LearningPainter.DeltaColor(delta);
        }

        void Highlight(int index) { map.Selected = charts.Selected = index; map.Invalidate(); charts.Invalidate(); }

        void SelectSegment(int index)
        {
            if (index < 0 || index >= segments.Rows.Count) return;
            syncing = true;
            segments.ClearSelection();
            segments.CurrentCell = segments.Rows[index].Cells[0];
            segments.Rows[index].Selected = true;
            syncing = false;
            Highlight(index);
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            StopReplay();
            if (PopupStateChanged != null) PopupStateChanged(false);
            refreshTimer.Stop();
            analysisTimer.Stop();
            refreshTimer.Dispose();
            analysisTimer.Dispose();
            replayTimer.Dispose();
            base.OnFormClosed(e);
        }
    }
}
