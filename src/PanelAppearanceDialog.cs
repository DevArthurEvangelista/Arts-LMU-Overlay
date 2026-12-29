using System;
using System.Drawing;
using System.Windows.Forms;

namespace Arthur.LmuOverlay
{
    // Shared WEC Pitwall native control builders used by the controller and every card editor.
    internal static class SettingsUi
    {
        public static Label Label(string text, int height = 26)
        {
            return new Label
            {
                Text = text,
                AutoSize = false,
                Height = height,
                UseMnemonic = false,
                ForeColor = Theme.Text,
                TextAlign = ContentAlignment.MiddleLeft
            };
        }

        public static PitButton Button(string text, Action action, PitButtonKind kind = PitButtonKind.Secondary)
        {
            var b = new PitButton
            {
                Text = text,
                Kind = kind,
                AutoSize = true,
                MinimumSize = new Size(134, 34),
                Padding = new Padding(10, 2, 10, 2),
                Margin = new Padding(0, 0, 10, 6),
                AccessibleName = text
            };
            b.Click += delegate { action(); };
            return b;
        }

        public static PitToggle Toggle(string text, bool value, Action<bool> action, bool switchOnRight = false)
        {
            var t = new PitToggle
            {
                Text = text,
                Checked = value,
                SwitchOnRight = switchOnRight,
                AccessibleName = string.IsNullOrEmpty(text) ? "Ativar" : text
            };
            t.CheckedChanged += delegate { action(t.Checked); };
            return t;
        }

        public static NumericUpDown Number(int value, int min, int max, int step, Action<int> action, string accessible)
        {
            var n = new NumericUpDown
            {
                Minimum = min,
                Maximum = max,
                Increment = step,
                Value = Math.Max(min, Math.Min(max, value)),
                Width = 88,
                BackColor = Theme.SurfaceRaised,
                ForeColor = Theme.Text,
                AccessibleName = accessible,
                BorderStyle = BorderStyle.FixedSingle,
                TextAlign = HorizontalAlignment.Right,
                Font = UiFonts.Data10Bold
            };
            n.ValueChanged += delegate { action((int)n.Value); };
            return n;
        }

        public static ComboBox Select(string accessible)
        {
            return new PitComboBox
            {
                Dock = DockStyle.Fill,
                AccessibleName = accessible
            };
        }

        public static TextBox TextField(string text, string accessible, bool readOnly = false)
        {
            return new TextBox
            {
                Text = text ?? "",
                ReadOnly = readOnly,
                BackColor = Theme.Background,
                ForeColor = Theme.Text,
                BorderStyle = BorderStyle.FixedSingle,
                Font = UiFonts.Data9,
                AccessibleName = accessible
            };
        }
    }

    public sealed class PanelAppearanceDialog : Form
    {
        readonly PanelAppearance appearance;
        readonly Func<Size> readSize, designSize;
        readonly Action<Size> resize;
        readonly Action changed;
        readonly ComboBox family = SettingsUi.Select("Fonte dos textos");
        readonly NumericUpDown fontSize, width, height;
        readonly Label dimensions = SettingsUi.Label("", 28);
        readonly Label saveState = SettingsUi.Label("As alterações são salvas automaticamente.", 24);
        bool syncing;

        public PanelAppearanceDialog(string name, PanelAppearance value, Func<Size> currentSize, Func<Size> originalSize, Action<Size> setSize, Action appearanceChanged)
        {
            appearance = value; readSize = currentSize; designSize = originalSize; resize = setSize; changed = appearanceChanged;
            Text = "Aparência • " + name; AccessibleName = Text; StartPosition = FormStartPosition.CenterParent;
            Font = new Font(Theme.BodyFont, 10); BackColor = Theme.Background; ForeColor = Theme.Text;
            FormBorderStyle = FormBorderStyle.FixedDialog; MaximizeBox = MinimizeBox = false; ShowInTaskbar = true; TopMost = true;
            AutoScaleMode = AutoScaleMode.Dpi; ClientSize = new Size(580, 448);
            MaximumSize = Screen.PrimaryScreen.WorkingArea.Size;
            WindowChrome.ApplyDarkTitleBar(this);
            Shown += delegate { TopMost = true; BringToFront(); Activate(); };

            var accentTop = new Panel { Dock = DockStyle.Top, Height = 3, BackColor = Theme.Accent };
            Controls.Add(accentTop);

            var root = new TableLayoutPanel { Dock = DockStyle.Fill, AutoScroll = true, Padding = new Padding(22, 16, 22, 18), ColumnCount = 2, RowCount = 0 };
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 48)); root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 52));
            Controls.Add(root);
            root.BringToFront();

            var intro = SettingsUi.Label(name.ToUpper(Format.Br), 30);
            intro.Font = UiFonts.Display16Bold;
            AddWide(root, intro, 32);

            var help = SettingsUi.Label("Ajustes exclusivos deste card, aplicados ao vivo na pista.", 24);
            help.ForeColor = Theme.Muted;
            AddWide(root, help, 24);

            saveState.ForeColor = Theme.Accent;
            saveState.Font = UiFonts.Body9;
            AddWide(root, saveState, 26);

            family.Items.AddRange(PanelAppearance.Families);
            family.SelectedItem = appearance.FontFamily;
            family.AccessibleName = "Fonte dos textos de " + name;
            family.SelectedIndexChanged += delegate { if (!syncing) { appearance.FontFamily = (string)family.SelectedItem; changed(); } };
            AddRow(root, "Fonte dos textos", family);

            fontSize = SettingsUi.Number(appearance.FontPercent, PanelAppearance.MinimumFont, PanelAppearance.MaximumFont, 5, v =>
            {
                if (syncing) return;
                int old = appearance.FontPercent;
                appearance.FontPercent = v;
                changed();
                if (v > old)
                {
                    var need = appearance.SuggestedSize(designSize());
                    var current = readSize();
                    resize(new Size(Math.Max(current.Width, need.Width), Math.Max(current.Height, need.Height)));
                }
                Sync();
            }, "Tamanho das letras de " + name + " em porcentagem");
            AddRow(root, "Tamanho das letras (%)", fontSize);

            var size = readSize();
            width = SettingsUi.Number(size.Width, 1, 16384, 10, v => { if (!syncing) ChangeSize(v, readSize().Height); }, "Largura de " + name + " em pixels");
            height = SettingsUi.Number(size.Height, 1, 16384, 10, v => { if (!syncing) ChangeSize(readSize().Width, v); }, "Altura de " + name + " em pixels");
            AddRow(root, "Largura do painel (px)", width);
            AddRow(root, "Altura do painel (px)", height);

            dimensions.ForeColor = Theme.Muted;
            dimensions.Font = UiFonts.Data9;
            AddWide(root, dimensions, 30);

            var note = SettingsUi.Label("Números mantêm fonte monoespaçada para não tremer na pista.\nAumentar letras amplia o card quando há espaço.", 40);
            note.ForeColor = Theme.Muted;
            note.Font = UiFonts.Body9;
            AddWide(root, note, 46);

            var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, Padding = new Padding(0, 6, 0, 0) };
            actions.Controls.Add(SettingsUi.Button("Ajustar painel às letras", () => { resize(appearance.SuggestedSize(designSize())); Sync(); }, PitButtonKind.Secondary));
            actions.Controls.Add(SettingsUi.Button("Restaurar padrão", () => { appearance.Reset(); changed(); resize(Size.Empty); Sync(); }, PitButtonKind.Subtle));
            var close = SettingsUi.Button("Concluir", Close, PitButtonKind.Primary);
            close.MinimumSize = new Size(106, 34);
            actions.Controls.Add(close);
            AddWide(root, actions, 48);

            AcceptButton = close; CancelButton = close; Sync();
        }

        void AddWide(TableLayoutPanel root, Control item, int height)
        {
            int row = root.RowCount++;
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, height));
            item.Dock = DockStyle.Fill;
            root.Controls.Add(item, 0, row);
            root.SetColumnSpan(item, 2);
        }

        void AddRow(TableLayoutPanel root, string title, Control item)
        {
            int row = root.RowCount++;
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
            var label = SettingsUi.Label(title, 32);
            label.ForeColor = Theme.Muted;
            label.Dock = DockStyle.Fill;
            label.Click += delegate { item.Focus(); };
            root.Controls.Add(label, 0, row);
            item.Margin = new Padding(0, 5, 0, 4);
            root.Controls.Add(item, 1, row);
        }

        void ChangeSize(int w, int h) { resize(new Size(w, h)); Sync(); }
        public void SetSaveState(string text) { saveState.Text = text; }

        void Sync()
        {
            syncing = true;
            try
            {
                var actual = readSize();
                width.Value = Math.Max(1, Math.Min(16384, actual.Width));
                height.Value = Math.Max(1, Math.Min(16384, actual.Height));
                fontSize.Value = appearance.FontPercent;
                family.SelectedItem = appearance.FontFamily;
                dimensions.Text = "Dimensão atual: " + actual.Width + " × " + actual.Height + " px";
            }
            finally { syncing = false; }
        }
    }

    // Compact per-panel gear settings dialog: Opacity + Font Size (+ Delta Reference when editing Delta Central).
    public sealed class PanelGearDialog : Form
    {
        readonly PanelAppearance appearance;
        readonly Func<int> readOpacity;
        readonly Action<int> writeOpacity;
        readonly int minOpacity, defaultOpacity;
        readonly bool showFontSize, hasDeltaReference;
        readonly Func<int> readDeltaRef;
        readonly Action<int> writeDeltaRef;
        readonly Action reloadDeltaRef;
        readonly Action changed;
        readonly Func<Size> readSize, designSize;
        readonly Action<Size> resize;
        readonly NumericUpDown opacityInput, fontInput;
        readonly ComboBox deltaRefCombo;
        readonly Label saveState = SettingsUi.Label("As alterações são aplicadas ao vivo na pista.", 22);
        bool syncing;

        public PanelGearDialog(
            string name,
            PanelAppearance targetAppearance,
            int opacityMin,
            int opacityDefault,
            Func<int> getOpacity,
            Action<int> setOpacity,
            bool allowFontSize,
            bool sharedOpacityActive,
            Func<Size> currentSize,
            Func<Size> originalSize,
            Action<Size> setSize,
            Action onChanged,
            bool includeDeltaRef = false,
            Func<int> getDeltaRef = null,
            Action<int> setDeltaRef = null,
            Action onReloadDeltaRef = null)
        {
            appearance = targetAppearance;
            minOpacity = opacityMin;
            defaultOpacity = opacityDefault;
            readOpacity = getOpacity;
            writeOpacity = setOpacity;
            showFontSize = allowFontSize;
            readSize = currentSize;
            designSize = originalSize;
            resize = setSize;
            changed = onChanged;
            hasDeltaReference = includeDeltaRef;
            readDeltaRef = getDeltaRef;
            writeDeltaRef = setDeltaRef;
            reloadDeltaRef = onReloadDeltaRef;

            Text = "Ajustes • " + name;
            AccessibleName = Text;
            StartPosition = FormStartPosition.CenterParent;
            Font = new Font(Theme.BodyFont, 9.5f);
            BackColor = Theme.Background;
            ForeColor = Theme.Text;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = false;
            ShowInTaskbar = false;
            TopMost = true;
            AutoScaleMode = AutoScaleMode.Dpi;
            int dialogH = 222 + (showFontSize ? 42 : 0) + (hasDeltaReference ? 88 : 0);
            ClientSize = new Size(510, dialogH);
            MaximumSize = Screen.PrimaryScreen.WorkingArea.Size;
            WindowChrome.ApplyDarkTitleBar(this);
            Shown += delegate { TopMost = true; BringToFront(); Activate(); };

            Controls.Add(new Panel { Dock = DockStyle.Top, Height = 3, BackColor = Theme.Accent });

            var root = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(20, 14, 20, 14), ColumnCount = 2, RowCount = 0, BackColor = Theme.Background };
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 46));
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 54));
            Controls.Add(root);
            root.BringToFront();

            var intro = SettingsUi.Label(name.ToUpper(Format.Br), 28);
            intro.Font = UiFonts.Display16Bold;
            AddWide(root, intro, 30);

            saveState.ForeColor = Theme.Muted;
            saveState.Font = UiFonts.Body9;
            saveState.Text = minOpacity == 0
                ? "Alterações aplicadas ao vivo na pista (0% = totalmente transparente)."
                : "Alterações aplicadas ao vivo na pista.";
            AddWide(root, saveState, 24);

            string opTitle = sharedOpacityActive ? "Opacidade compartilhada (%)" : "Opacidade do fundo (%)";
            opacityInput = SettingsUi.Number(readOpacity(), minOpacity, 100, 5, v =>
            {
                if (syncing) return;
                writeOpacity(v);
            }, "Opacidade de " + name + " em porcentagem");
            opacityInput.Anchor = AnchorStyles.Right;
            AddRow(root, opTitle, opacityInput);

            if (showFontSize)
            {
                fontInput = SettingsUi.Number(appearance.FontPercent, PanelAppearance.MinimumFont, PanelAppearance.MaximumFont, 5, v =>
                {
                    if (syncing) return;
                    int old = appearance.FontPercent;
                    appearance.FontPercent = v;
                    changed();
                    if (v > old && designSize != null && readSize != null && resize != null)
                    {
                        var need = appearance.SuggestedSize(designSize());
                        var current = readSize();
                        resize(new Size(Math.Max(current.Width, need.Width), Math.Max(current.Height, need.Height)));
                    }
                }, "Tamanho da fonte de " + name + " em porcentagem");
                fontInput.Anchor = AnchorStyles.Right;
                AddRow(root, "Tamanho da fonte (%)", fontInput);
            }
            else
            {
                var circleHint = SettingsUi.Label("Redimensione o círculo arrastando em 'Posicionar painéis na pista'.", 26);
                circleHint.ForeColor = Theme.Muted;
                circleHint.Font = UiFonts.Body9;
                AddWide(root, circleHint, 28);
            }

            if (hasDeltaReference && readDeltaRef != null && writeDeltaRef != null)
            {
                deltaRefCombo = SettingsUi.Select("Referência de comparação do Delta central");
                deltaRefCombo.Items.AddRange(DeltaMode.Names);
                deltaRefCombo.SelectedIndex = DeltaMode.Normalize(readDeltaRef());
                deltaRefCombo.SelectedIndexChanged += delegate
                {
                    if (!syncing) writeDeltaRef(DeltaMode.Normalize(deltaRefCombo.SelectedIndex));
                };
                AddRow(root, "Referência do delta", deltaRefCombo);

                if (reloadDeltaRef != null)
                {
                    var reloadFlow = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, BackColor = Theme.Background, Padding = new Padding(0, 4, 0, 0) };
                    var reloadBtn = SettingsUi.Button("Recarregar referência salva", reloadDeltaRef, PitButtonKind.Subtle);
                    reloadBtn.Height = 30;
                    reloadBtn.MinimumSize = new Size(190, 30);
                    reloadFlow.Controls.Add(reloadBtn);
                    AddWide(root, reloadFlow, 42);
                }
            }

            var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, FlowDirection = FlowDirection.RightToLeft, BackColor = Theme.Background, Padding = new Padding(0, 10, 0, 0) };
            var close = SettingsUi.Button("Concluir", Close, PitButtonKind.Primary);
            close.MinimumSize = new Size(106, 34);
            var reset = SettingsUi.Button("Restaurar padrão", () =>
            {
                syncing = true;
                try
                {
                    appearance.FontPercent = 100;
                    writeOpacity(defaultOpacity);
                    if (opacityInput != null) opacityInput.Value = Math.Max(minOpacity, Math.Min(100, defaultOpacity));
                    if (fontInput != null) fontInput.Value = 100;
                }
                finally { syncing = false; }
                changed();
            }, PitButtonKind.Subtle);
            reset.MinimumSize = new Size(134, 34);
            actions.Controls.Add(close);
            actions.Controls.Add(reset);
            AddWide(root, actions, 50);

            AcceptButton = close;
            CancelButton = close;
        }

        void AddWide(TableLayoutPanel root, Control item, int height)
        {
            int row = root.RowCount++;
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, height));
            item.Dock = DockStyle.Fill;
            root.Controls.Add(item, 0, row);
            root.SetColumnSpan(item, 2);
        }

        void AddRow(TableLayoutPanel root, string title, Control item)
        {
            int row = root.RowCount++;
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
            var label = SettingsUi.Label(title, 34);
            label.ForeColor = Theme.Muted;
            label.Dock = DockStyle.Fill;
            label.Click += delegate { item.Focus(); };
            root.Controls.Add(label, 0, row);
            item.Margin = new Padding(0, 5, 0, 5);
            root.Controls.Add(item, 1, row);
        }

        public void SetSaveState(string text) { saveState.Text = text; }
    }
}
