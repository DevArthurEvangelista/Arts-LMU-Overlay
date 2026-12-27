using System;
using System.Drawing;
using System.Windows.Forms;

namespace Arthur.LmuOverlay
{
    public sealed partial class Controller
    {
        void AddDeltaRow(TableLayoutPanel rows, int n, string title, Control field)
        {
            var label = Label(title, 30);
            label.Dock = DockStyle.Fill;
            label.ForeColor = Theme.Muted;
            label.Font = new Font(Theme.BodyFont, 9f);
            label.Click += delegate { field.Focus(); };
            rows.Controls.Add(label, 0, n);
            field.Margin = new Padding(0, 3, 0, 3);
            rows.Controls.Add(field, 1, n);
        }
    }
}
