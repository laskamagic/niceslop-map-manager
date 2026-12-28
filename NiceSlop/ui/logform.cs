using NiceSlop.Core;

namespace NiceSlop.UI;

/// <summary>
/// Окно журнала: показывает последние строки лога с цветной подсветкой
/// (ошибки красные, предупреждения оранжевые, обычные события светлые)
/// и дописывает новые сообщения по мере работы программы.
/// </summary>
public sealed class LogForm : Form
{
    private readonly MainForm _main;
    private readonly DarkLogView _text;
    private bool _closeForGood;

    public LogForm(MainForm main)
    {
        _main = main;
        Text = main.Tr("log_title");
        BackColor = Theme.Bg;
        ForeColor = Theme.Text;
        StartPosition = FormStartPosition.Manual;
        AutoScaleMode = AutoScaleMode.Dpi;
        MinimumSize = new Size(680, 460);
        ClientSize = new Size(840, 480);
        Icon = main.AppIcon;
        Theme.EnableDarkTitleBar(this);
        Font = Theme.Body;

        _text = new DarkLogView(new Font("Consolas", 9.5f, FontStyle.Regular, GraphicsUnit.Point))
        {
            Dock = DockStyle.Fill,
        };
        _text.SetEntries(main.LogEntries);

        var bottom = new Panel
        {
            Dock = DockStyle.Bottom,
            Height = 54,
            BackColor = Theme.Bg,
            Padding = new Padding(0, 10, 0, 10),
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

        var holder = new Panel
        {
            Dock = DockStyle.Fill,
            Padding = new Padding(12),
            BackColor = Theme.Bg,
        };
        holder.Controls.Add(_text);
        Controls.Add(holder);
        Controls.Add(bottom);

        FormClosed += (_, _) =>
        {
            main.ForgetWindow("log", this);
            main.OnLogFormClosed(this);
        };
    }

    /// <summary>Добавляет новую цветную строку в конец журнала и прокручивает к ней.</summary>
    public void Append(LogEntry entry)
    {
        if (IsDisposed || _text.IsDisposed)
        {
            return;
        }
        try
        {
            _text.Append(entry);
        }
        catch (ObjectDisposedException)
        {
            // Окно журнала закрывается: дописывать строку уже некуда.
        }
    }

    /// <summary>
    /// Завершает раскладку скрытого окна в настоящем размере: после этого первый
    /// показ не тратит время на измерение тысяч строк в UI-потоке.
    /// </summary>
    internal void PrepareForFirstShow()
    {
        if (IsDisposed)
        {
            return;
        }
        PerformLayout();
        _text.ScrollToEnd();
    }

    /// <summary>Разрешает настоящее закрытие (смена языка или выход из программы).</summary>
    internal void PreparePermanentClose()
    {
        _closeForGood = true;
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        // Обычное закрытие пользователем только прячет окно: следующий клик
        // "Журнал" показывает его мгновенно, без повторной раскладки тысяч строк.
        if (!_closeForGood && !_main.IsShuttingDown && e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            Hide();
            return;
        }
        base.OnFormClosing(e);
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        _text.ScrollToEnd();
    }
}
