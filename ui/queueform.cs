using NiceSlop.Core;
using CoreLib = NiceSlop.Core.Core;

namespace NiceSlop.UI;

/// <summary>
/// Окно очереди загрузок: сводка по статусам, карточки заданий с прогрессом
/// и кнопками отмены/удаления, а также очистка завершённых записей.
/// Карточки создаются один раз и дальше обновляются на месте: прогресс,
/// приходящий несколько раз в секунду, не пересоздаёт элементы управления и
/// не подвешивает окно.
/// </summary>
public sealed class QueueForm : Form
{
    private readonly MainForm _main;
    private readonly Label _summary;
    private readonly FlowLayoutPanel _list;
    private readonly DarkScrollPanel _listHost;
    private readonly Panel _emptyPanel;
    private readonly Label _emptyLabel;
    private readonly FlatButton _clearButton;
    private readonly FlatButton _cancelButton;
    private readonly FlatButton _byIdButton;
    private readonly Dictionary<int, RowView> _rows = new();

    /// <summary>Набор ссылок на элементы одной карточки очереди для точечного обновления.</summary>
    private sealed class RowView
    {
        public int Qid;
        public Panel Panel = null!;
        public Label IdLine = null!;
        public Label TitleLine = null!;
        public Label StateLine = null!;
        public Label SourceLine = null!;
        public FlatButton Button = null!;
        public string ButtonText = "";
        public bool ButtonEnabled = true;
        public int Width;
    }

    public QueueForm(MainForm main)
    {
        _main = main;
        Text = main.Tr("queue_title");
        BackColor = Theme.Bg;
        ForeColor = Theme.Text;
        Font = Theme.Body;
        AutoScaleMode = AutoScaleMode.Dpi;
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(660, 510);
        MinimumSize = new Size(540, 360);
        Icon = main.AppIcon;
        Theme.EnableDarkTitleBar(this);

        _summary = Theme.Label("", sub: true, bg: Theme.Bg, size: 9f);
        _summary.AutoSize = false;
        _summary.TextAlign = ContentAlignment.MiddleCenter;
        _summary.Location = new Point(14, 12);
        _summary.Size = new Size(632, 22);
        _summary.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;

        var footer = new Panel
        {
            Dock = DockStyle.Bottom,
            Height = 54,
            BackColor = Theme.Bg,
        };
        _clearButton = new FlatButton(main.Tr("queue_clear_done"))
        {
            Location = new Point(14, 10),
            AutoSize = true,
        };
        _clearButton.Click += (_, _) => main.ClearFinishedQueue();
        _cancelButton = new FlatButton(main.Tr("cancel_current"))
        {
            Location = new Point(14 + _clearButton.PreferredSize.Width + 10, 10),
            AutoSize = true,
        };
        _cancelButton.Click += (_, _) => main.CancelAllDownloads();
        // Третья кнопка идёт сразу после отмены с тем же зазором 10 px, что и
        // между "Очистить завершённые" и "Отменить загрузки".
        _byIdButton = new FlatButton(main.Tr("queue_by_id_btn"))
        {
            Location = new Point(14 + _clearButton.PreferredSize.Width + 10 + _cancelButton.PreferredSize.Width + 10, 10),
            AutoSize = true,
        };
        _byIdButton.Click += (_, _) =>
        {
            main.DownloadByIdViaSteamCmd();
            RefreshQueue();
        };
        var close = new FlatButton(main.Tr("close"), FlatButtonKind.Accent)
        {
            Size = new Size(100, 34),
            Location = new Point(660 - 114, 10),
            Anchor = AnchorStyles.Top | AnchorStyles.Right,
        };
        close.Click += (_, _) => Close();
        footer.Controls.AddRange(new Control[] { _clearButton, _cancelButton, _byIdButton, close });
        footer.Resize += (_, _) =>
        {
            close.Left = Math.Max(0, footer.ClientSize.Width - close.Width - 14);
        };

        _list = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            BackColor = Theme.Bg,
            Padding = new Padding(0),
            Margin = new Padding(0),
        };
        _list.Resize += (_, _) => ResizeRows();
        _listHost = new DarkScrollPanel(_list)
        {
            Location = new Point(12, 42),
            Size = new Size(636, 400),
            Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right,
            BackColor = Theme.Bg,
        };

        _emptyPanel = new Panel
        {
            BackColor = Theme.Bg,
            Location = new Point(12, 42),
            Size = new Size(636, 400),
            Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right,
            Visible = false,
        };
        _emptyLabel = new Label
        {
            Text = main.Tr("queue_empty"),
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleCenter,
            BackColor = Theme.Bg,
            ForeColor = Theme.Sub,
            Font = new Font("Segoe UI", 10f, FontStyle.Regular, GraphicsUnit.Point),
            UseMnemonic = false,
            Padding = new Padding(24),
        };
        _emptyPanel.Controls.Add(_emptyLabel);

        Controls.AddRange(new Control[] { _summary, _listHost, _emptyPanel, footer });
        CancelButton = close;
        FormClosed += (_, _) => main.OnQueueFormClosed(this);
        RefreshQueue();
    }

    /// <summary>
    /// Точечно синхронизирует окно с очередью: новые записи добавляют карточки,
    /// исчезнувшие удаляются, у остальных обновляются только изменившиеся
    /// подписи и кнопка. Тяжёлые операции - под замком очереди на UI-потоке
    /// не выполняются.
    /// </summary>
    public void RefreshQueue()
    {
        if (IsDisposed)
        {
            return;
        }

        var counts = _main.Queue.Counts();
        string summary = _main.Tr("queue_summary",
            ("waiting", counts.Waiting),
            ("downloading", counts.Downloading),
            ("done", counts.Done),
            ("errors", counts.Error),
            ("cancelled", counts.Cancelled));
        if (_summary.Text != summary)
        {
            _summary.Text = summary;
        }
        int summaryWidth = Math.Max(100, ClientSize.Width - 32);
        if (_summary.Width != summaryWidth)
        {
            _summary.Width = summaryWidth;
        }

        var entries = _main.Queue.Entries();
        var wanted = entries.Select(entry => entry.Qid).ToHashSet();
        bool layoutChanged = false;

        // Убираем карточки записей, которых больше нет в очереди (например,
        // после "Очистить завершённые" или удаления строки).
        foreach (var qid in _rows.Keys.Where(qid => !wanted.Contains(qid)).ToList())
        {
            var view = _rows[qid];
            _rows.Remove(qid);
            _list.Controls.Remove(view.Panel);
            view.Panel.Dispose();
            layoutChanged = true;
        }

        bool empty = entries.Count == 0;
        if (_emptyPanel.Visible != empty)
        {
            _emptyPanel.Visible = empty;
        }
        if (_listHost.Visible != !empty)
        {
            _listHost.Visible = !empty;
        }
        ApplyEnabled(_clearButton, entries.Any(entry => DownloadStatus.Terminal.Contains(entry.Status)));
        ApplyEnabled(_cancelButton, _main.HasCancelableWork);

        int rowWidth = Math.Max(360, _listHost.ViewportWidth - 22);
        _list.SuspendLayout();
        foreach (var entry in entries)
        {
            if (!_rows.TryGetValue(entry.Qid, out var view))
            {
                view = BuildRow(entry);
                _rows[entry.Qid] = view;
                _list.Controls.Add(view.Panel);
                layoutChanged = true;
            }
            if (view.Width != rowWidth)
            {
                ApplyWidth(view, rowWidth);
                view.Width = rowWidth;
                layoutChanged = true;
            }
            UpdateRow(view, entry);
        }
        _list.ResumeLayout(layoutChanged);
        if (layoutChanged)
        {
            _listHost.RefreshLayout();
        }
    }

    /// <summary>Меняет Enabled только при реальном изменении, чтобы не мигать кнопкой.</summary>
    private static void ApplyEnabled(Control control, bool enabled)
    {
        if (control.Enabled != enabled)
        {
            control.Enabled = enabled;
        }
    }

    /// <summary>Строит одну карточку очереди: ID, название, состояние, источник и кнопку справа.</summary>
    private RowView BuildRow(DownloadEntry entry)
    {
        var row = new Panel
        {
            Width = 600,
            Height = 108,
            BackColor = Theme.Head,
            Margin = new Padding(0, 0, 0, 6),
        };
        var view = new RowView { Qid = entry.Qid, Panel = row };
        view.IdLine = new Label
        {
            AutoSize = false,
            AutoEllipsis = true,
            ForeColor = Theme.Sub,
            BackColor = Theme.Head,
            Font = Theme.Mono,
            UseMnemonic = false,
        };
        view.TitleLine = new Label
        {
            AutoSize = false,
            AutoEllipsis = true,
            ForeColor = Theme.Text,
            BackColor = Theme.Head,
            Font = Theme.Title,
            UseMnemonic = false,
        };
        view.StateLine = new Label
        {
            AutoSize = false,
            AutoEllipsis = true,
            ForeColor = Theme.Sub,
            BackColor = Theme.Head,
            Font = Theme.Body,
            UseMnemonic = false,
        };
        view.SourceLine = new Label
        {
            AutoSize = false,
            AutoEllipsis = true,
            ForeColor = Theme.Sub,
            BackColor = Theme.Head,
            Font = Theme.Small,
            UseMnemonic = false,
        };
        view.IdLine.Location = new Point(14, 9);
        view.IdLine.Height = 18;
        view.TitleLine.Location = new Point(14, 27);
        view.TitleLine.Height = 23;
        view.StateLine.Location = new Point(14, 52);
        view.StateLine.Height = 19;
        view.SourceLine.Location = new Point(14, 73);
        view.SourceLine.Height = 18;

        int qid = entry.Qid;
        view.Button = new FlatButton(_main.Tr("queue_cancel_btn"))
        {
            AutoSize = false,
            Size = new Size(110, 34),
            TextAlign = ContentAlignment.MiddleCenter,
            TabStop = true,
        };
        view.Button.Click += (_, _) => _main.CancelQueueEntry(qid);

        // Кнопка добавляется последней и поднимается на верх слоёв: ни один
        // текст или индикатор карточки не может её перекрыть или перехватить клик.
        row.Controls.Add(view.IdLine);
        row.Controls.Add(view.TitleLine);
        row.Controls.Add(view.StateLine);
        row.Controls.Add(view.SourceLine);
        row.Controls.Add(view.Button);
        view.Button.BringToFront();
        ApplyWidth(view, 600);
        view.Width = 600;
        return view;
    }

    /// <summary>Раскладывает строки карточки под заданную ширину, оставляя кнопке отдельную колонку.</summary>
    private static void ApplyWidth(RowView view, int width)
    {
        const int buttonWidth = 110;
        const int rightMargin = 14;
        int buttonLeft = width - rightMargin - buttonWidth;
        int textWidth = Math.Max(80, buttonLeft - 14 - 12);
        view.Panel.Width = width;
        view.IdLine.Width = textWidth;
        view.TitleLine.Width = textWidth;
        view.StateLine.Width = textWidth;
        view.SourceLine.Width = textWidth;
        view.Button.Location = new Point(buttonLeft, (view.Panel.Height - view.Button.Height) / 2);
    }

    /// <summary>Обновляет подписи и кнопку существующей карточки, не пересоздавая её.</summary>
    private void UpdateRow(RowView view, DownloadEntry entry)
    {
        string idText = _main.Tr("queue_line_id", ("id", entry.Pid));
        if (view.IdLine.Text != idText)
        {
            view.IdLine.Text = idText;
        }
        string title = string.IsNullOrEmpty(entry.Title) ? $"ID {entry.Pid}" : entry.Title;
        if (view.TitleLine.Text != title)
        {
            view.TitleLine.Text = title;
        }
        var (statusKey, statusColor) = entry.Status switch
        {
            DownloadStatus.Waiting => ("queue_waiting", Theme.Sub),
            DownloadStatus.Downloading => ("queue_downloading", Theme.Accent),
            DownloadStatus.Done => ("queue_done", Theme.Ok),
            DownloadStatus.Error => ("queue_error", Theme.DangerHi),
            DownloadStatus.Cancelled => ("queue_cancelled", Theme.Miss),
            _ => ("queue_waiting", Theme.Sub),
        };
        string statusText = _main.Tr(statusKey);
        string stateBody = statusText;
        if (entry.Status is DownloadStatus.Error or DownloadStatus.Cancelled && !string.IsNullOrEmpty(entry.Message))
        {
            stateBody += " · " + entry.Message;
        }
        string stateLine = _main.Tr("queue_line_state", ("status", stateBody));
        if (view.StateLine.Text != stateLine)
        {
            view.StateLine.Text = stateLine;
        }
        if (view.StateLine.ForeColor != statusColor)
        {
            view.StateLine.ForeColor = statusColor;
        }

        string detail = _main.Tr("queue_line_source", ("source", _main.QueueSourceLabel(entry)));
        if (entry.Status == DownloadStatus.Downloading && (entry.Total > 0 || entry.Done > 0 || entry.Speed > 0))
        {
            detail += " · " + _main.Tr("queue_progress",
                ("done", CoreLib.Human(entry.Done)),
                ("total", CoreLib.Human(entry.Total)),
                ("speed", CoreLib.Human(entry.Speed)));
        }
        if (view.SourceLine.Text != detail)
        {
            view.SourceLine.Text = detail;
        }

        bool pending = DownloadStatus.Pending.Contains(entry.Status);
        string buttonText = pending
            ? _main.Tr(entry.CancelRequested ? "queue_cancelling" : "queue_cancel_btn")
            : _main.Tr("queue_remove_btn");
        if (view.ButtonText != buttonText)
        {
            view.ButtonText = buttonText;
            view.Button.SetText(buttonText);
        }
        bool enabled = !(pending && entry.CancelRequested);
        if (view.ButtonEnabled != enabled)
        {
            view.ButtonEnabled = enabled;
            view.Button.Enabled = enabled;
        }
        view.Button.AccessibleName = buttonText + " " + title;
    }

    /// <summary>Подгоняет ширину карточек под текущую ширину списка с учётом прокрутки.</summary>
    private void ResizeRows()
    {
        if (_rows.Count == 0)
        {
            return;
        }
        int width = Math.Max(360, _list.ClientSize.Width - 22);
        foreach (var view in _rows.Values)
        {
            if (view.Width != width)
            {
                ApplyWidth(view, width);
                view.Width = width;
            }
        }
    }
}
