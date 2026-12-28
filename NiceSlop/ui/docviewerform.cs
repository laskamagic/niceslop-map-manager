using NiceSlop.Core;

namespace NiceSlop.UI;

/// <summary>
/// Встроенная читалка документов readme.md, credits.md и license из папки
/// хранения. Открывает файл внутри программы и не зависит от того, назначено
/// ли в Windows приложение для просмотра Markdown.
/// </summary>
public sealed class DocViewerForm : Form
{
    private readonly DarkReader _reader;

    public DocViewerForm(MainForm main, string name, string path, string text)
    {
        Text = $"{name} - {AppInfo.AppName}";
        BackColor = Theme.Bg;
        ForeColor = Theme.Text;
        Font = Theme.Body;
        AutoScaleMode = AutoScaleMode.Dpi;
        StartPosition = FormStartPosition.CenterParent;
        MinimumSize = new Size(560, 420);
        ClientSize = new Size(840, 680);
        ShowInTaskbar = false;
        Icon = main.AppIcon;
        Theme.EnableDarkTitleBar(this);

        var pathLabel = new Label
        {
            Text = path,
            Dock = DockStyle.Top,
            AutoEllipsis = true,
            Height = 30,
            Padding = new Padding(16, 8, 16, 4),
            BackColor = Theme.Bg,
            ForeColor = Theme.Sub,
            Font = Theme.Small,
            UseMnemonic = false,
        };
        _reader = new DarkReader(text, new Font("Segoe UI", 10.5f, FontStyle.Regular, GraphicsUnit.Point))
        {
            Dock = DockStyle.Fill,
            BackColor = Theme.Field,
            ForeColor = Theme.Text,
            AccessibleName = name,
        };
        var holder = new Panel
        {
            Dock = DockStyle.Fill,
            Padding = new Padding(14, 4, 14, 6),
            BackColor = Theme.Bg,
        };
        holder.Controls.Add(_reader);

        var bottom = new Panel
        {
            Dock = DockStyle.Bottom,
            Height = 56,
            BackColor = Theme.Bg,
        };
        var close = new FlatButton(main.Tr("close"), FlatButtonKind.Accent)
        {
            Size = new Size(110, 34),
            AutoSize = false,
            TextAlign = ContentAlignment.MiddleCenter,
        };
        close.Click += (_, _) => Close();
        bottom.Controls.Add(close);
        bottom.Resize += (_, _) =>
        {
            close.Location = new Point(Math.Max(0, (bottom.ClientSize.Width - close.Width) / 2),
                Math.Max(0, (bottom.ClientSize.Height - close.Height) / 2));
        };
        CancelButton = close;
        AcceptButton = close;

        Controls.Add(holder);
        Controls.Add(bottom);
        Controls.Add(pathLabel);
        Shown += (_, _) =>
        {
            _reader.ScrollToTop();
        };
    }
}
