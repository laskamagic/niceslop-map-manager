namespace NiceSlop.UI;

/// <summary>Окно с объяснением формата веб-каталога.</summary>
public sealed class WebHelpForm : Form
{
    public WebHelpForm(MainForm main)
    {
        Text = main.Tr("web_help_title");
        BackColor = Theme.Bg;
        ForeColor = Theme.Text;
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(780, 620);
        MinimumSize = new Size(600, 420);
        Icon = main.AppIcon;
        Font = Theme.Body;
        AutoScaleMode = AutoScaleMode.Dpi;
        Theme.EnableDarkTitleBar(this);

        var text = new DarkReader(main.Tr("web_help_text"), new Font("Segoe UI", 10f, FontStyle.Regular, GraphicsUnit.Point))
        {
            Dock = DockStyle.Fill,
        };
        var holder = new Panel
        {
            Dock = DockStyle.Fill,
            Padding = new Padding(14),
            BackColor = Theme.Bg,
        };
        holder.Controls.Add(text);

        var bottom = new Panel
        {
            Dock = DockStyle.Bottom,
            Height = 54,
            BackColor = Theme.Bg,
        };
        var close = new FlatButton(main.Tr("close"), FlatButtonKind.Accent)
        {
            Size = new Size(110, 34),
            Anchor = AnchorStyles.None,
        };
        close.Click += (_, _) => Close();
        bottom.Controls.Add(close);
        bottom.Resize += (_, _) =>
        {
            close.Left = Math.Max(0, (bottom.ClientSize.Width - close.Width) / 2);
        };
        CancelButton = close;

        Controls.Add(holder);
        Controls.Add(bottom);
        FormClosed += (_, _) => main.ForgetWindow("webhelp", this);
    }
}
