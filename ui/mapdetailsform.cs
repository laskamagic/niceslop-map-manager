using NiceSlop.Core;
using CoreLib = NiceSlop.Core.Core;

namespace NiceSlop.UI;

/// <summary>
/// Отдельное окно "Карта - ...": крупная обложка, все имена внутри VPK,
/// сведения об источнике и датах, кнопки действий. Окно не модальное и
/// обновляется, когда главное окно сообщает об изменении данных карты.
/// </summary>
public sealed class MapDetailsForm : Form
{
    private readonly MainForm _main;
    private readonly string _pid;
    private readonly FlowLayoutPanel _body;
    private readonly DarkScrollPanel _host;
    private readonly MapMediaView _mediaView;
    private int _contentWidth = 600;
    private bool _building;
    internal string Pid => _pid;
    public int ShownRevision { get; private set; } = -1;
    public string ShownLanguage { get; private set; } = "";

    public MapDetailsForm(MainForm main, string pid)
    {
        _main = main;
        _pid = pid;
        Text = main.Tr("details_title", ("title", main.MapDisplayTitle(pid)));
        BackColor = Theme.Bg;
        ForeColor = Theme.Text;
        Font = Theme.Body;
        AutoScaleMode = AutoScaleMode.Dpi;
        MinimumSize = new Size(600, 520);
        StartPosition = FormStartPosition.CenterParent;
        Icon = main.AppIcon;
        Theme.EnableDarkTitleBar(this);

        _body = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            BackColor = Theme.Bg,
            Padding = new Padding(20, 14, 20, 14),
            Margin = new Padding(0),
        };
        _host = new DarkScrollPanel(_body) { Dock = DockStyle.Fill, BackColor = Theme.Bg };
        Controls.Add(_host);
        // Галерея живёт всё время открытия окна: смена языка и избранного не
        // должна заново декодировать VPK или сбрасывать выбранный кадр.
        _mediaView = new MapMediaView(main);
        // При изменении ширины окна (в том числе в узком окне) подписи пересобираются под новую ширину.
        _host.Resize += (_, _) => HandleHostResize();
        _mediaView.ContentChanged += () =>
        {
            if (IsDisposed)
            {
                return;
            }
            if (Visible && !_main.HasSavedWindow("map"))
            {
                FitHeight();
            }
            else
            {
                _host.RefreshLayout();
            }
        };

        Build();
        // При первом открытии подгоняем высоту под содержимое; если пользователь
        // уже менял размер этого окна, сохраняем выбранный им размер.
        Shown += (_, _) =>
        {
            HandleHostResize();
            if (!_main.HasSavedWindow("map"))
            {
                FitHeight();
            }
        };
        FormClosed += (_, _) => main.OnMapDetailsClosed(pid, this);
    }

    /// <summary>Создаёт подпись с переносом и точной высотой под ширину 600.</summary>
    private static Label MakeLabel(string text, Font font, Color color, int width,
        bool sub = false, Color? back = null)
    {
        // Длинные пути без пробелов переносятся посимвольно, чтобы строка была видна целиком.
        string wrapped = TextWrap.WrapForWidth(text, font, width);
        var label = new Label
        {
            Text = wrapped,
            AutoSize = false,
            Width = width,
            ForeColor = color,
            BackColor = back ?? Theme.Bg,
            Font = font,
            UseMnemonic = false,
            Margin = new Padding(0, 2, 0, 2),
        };
        var measured = TextRenderer.MeasureText(wrapped.Length == 0 ? " " : wrapped, font,
            new Size(width, int.MaxValue), TextFormatFlags.WordBreak | TextFormatFlags.NoPadding |
                                          TextFormatFlags.TextBoxControl);
        label.Height = Math.Max(font.Height + 2, measured.Height + 4);
        return label;
    }

    /// <summary>Продвигает общее слайдшоу: обложка, кадры и радар сменяют друг друга автоматически.</summary>
    public void AdvanceMediaShow() => _mediaView.AdvanceSlideshow();

    /// <summary>Перечитывает данные карты из главного окна и перестраивает содержимое.</summary>
    public void RefreshFromMain()
    {
        if (IsDisposed)
        {
            return;
        }
        if (!_main.Maps.ContainsKey(_pid))
        {
            Close();
            return;
        }
        int scrollY = _host.ScrollPosition;
        Build();
        ShownRevision = _main.RevisionOf(_pid);
        ShownLanguage = _main.Lang;
        if (Visible)
        {
            if (!_main.HasSavedWindow("map"))
            {
                FitHeight();
            }
            _host.RefreshLayout();
            _host.ScrollPosition = scrollY;
        }
    }

    // Доступная ширина содержимого = ширина области прокрутки минус боковые отступы 20+20.
    private int CurrentContentWidth()
    {
        return Math.Max(260, _host.ViewportWidth - _body.Padding.Horizontal);
    }

    // Пересобирает окно под новую ширину, сохраняя позицию прокрутки.
    private void HandleHostResize()
    {
        if (IsDisposed || _building || !IsHandleCreated)
        {
            return;
        }
        int desired = CurrentContentWidth();
        if (Math.Abs(desired - _contentWidth) < 2)
        {
            return;
        }
        int scroll = _host.ScrollPosition;
        _contentWidth = desired;
        Build();
        _host.RefreshLayout();
        _host.ScrollPosition = scroll;
    }

    /// <summary>Подгоняет высоту окна под содержимое, но не выше рабочего стола.</summary>
    private void FitHeight()
    {
        if (IsDisposed || !IsHandleCreated)
        {
            return;
        }
        _body.PerformLayout();
        _host.RefreshLayout();
        // Считаем фактическую сумму высот строк, а не устаревший AutoSize-размер,
        // иначе после асинхронной загрузки галереи окно вырастает с лишним запасом.
        int total = DarkScrollPanel.MeasureContentHeight(_body);
        int maxHeight = Math.Max(360, Screen.FromControl(this).WorkingArea.Height - 90);
        int target = Math.Clamp(total + 2, 520, maxHeight);
        if (ClientSize.Height != target)
        {
            ClientSize = new Size(ClientSize.Width, target);
            // После изменения высоты окно может выйти за край экрана: возвращаем его внутрь.
            var bounds = Storage.DesktopBounds();
            var rect = Storage.ClampWindowRect(Left, Top, Width, Height, bounds);
            Location = rect.Location;
        }
        _host.RefreshLayout();
    }

    private void Build()
    {
        _building = true;
        try
        {
            BuildCore();
        }
        finally
        {
            _building = false;
        }
        _host.RefreshLayout();
    }

    private void BuildCore()
    {
        _body.SuspendLayout();
        foreach (Control control in _body.Controls.Cast<Control>().ToList())
        {
            _body.Controls.Remove(control);
            if (!ReferenceEquals(control, _mediaView))
            {
                control.Dispose();
            }
        }
        if (!_main.Maps.TryGetValue(_pid, out var map))
        {
            _body.ResumeLayout();
            _host.RefreshLayout();
            return;
        }
        int width = _contentWidth;
        void Add(Control control, int top = 0, int bottom = 0)
        {
            control.Width = width;
            control.Margin = new Padding(0, top, 0, bottom);
            _body.Controls.Add(control);
        }

        string pid = map.Id;
        Text = _main.Tr("details_title", ("title", _main.MapDisplayTitle(pid)));

        // Вместо одной обложки Steam показываем галерею: у установленной карты
        // в неё добавляются официальные кадры и радар, упакованные в VPK.
        _mediaView.Width = width;
        _mediaView.Margin = new Padding(0, 0, 0, 8);
        _body.Controls.Add(_mediaView);
        string folder = _main.EmbeddedMediaSource(map);
        _mediaView.Bind(pid, map.Installed && folder.Length > 0, folder, map.VpkSize, map.LocalTs ?? 0, _main.SelectedMapName(pid));

        string state = CoreLib.StatusOf(map, _main.Cfg.SizeMatchPercent, _main.Cfg.SizeMatchMinBytes);
        string modeKey = CoreLib.IsMode(map.Mode) ? map.Mode : "OTHER";
        var chips = new Panel { Height = 26, BackColor = Theme.Bg, Margin = new Padding(0) };
        var modeBadge = new Label
        {
            Text = _main.ModeText(modeKey),
            AutoSize = true,
            BackColor = Theme.ModeColor(modeKey),
            ForeColor = Theme.Ink,
            Font = Theme.Chip,
            Padding = new Padding(8, 2, 8, 2),
            Location = new Point(0, 1),
            UseMnemonic = false,
        };
        var statusBadge = new Label
        {
            Text = _main.StatusText(state),
            AutoSize = true,
            BackColor = Theme.StatusColor(state),
            ForeColor = Theme.Ink,
            Font = Theme.Chip,
            Padding = new Padding(8, 2, 8, 2),
            Location = new Point(modeBadge.PreferredWidth + 8, 1),
            UseMnemonic = false,
        };
        chips.Controls.Add(modeBadge);
        chips.Controls.Add(statusBadge);
        if (_main.IsBusy(pid))
        {
            var busy = new Label
            {
                Text = _main.Tr("downloading"),
                AutoSize = true,
                ForeColor = Theme.Upd,
                BackColor = Theme.Bg,
                Font = Theme.Chip,
                Location = new Point(statusBadge.Right + 10, 3),
            };
            chips.Controls.Add(busy);
        }
        var idLabel = new Label
        {
            Text = $"ID {pid}",
            AutoSize = false,
            Size = new Size(180, 24),
            TextAlign = ContentAlignment.MiddleRight,
            ForeColor = Theme.Sub,
            BackColor = Theme.Bg,
            Font = Theme.Mono,
            Location = new Point(width - 180, 1),
            UseMnemonic = false,
        };
        // ID показываем только у настоящих addon-карт: Workshop и CS2 из папки игры.
        idLabel.Visible = _main.ShowMapId(map);
        chips.Controls.Add(idLabel);
        Add(chips, 4, 2);

        Add(MakeLabel(_main.MapTitleOf(map), Theme.Heading, Theme.Text,
            width), 6, 2);

        string selectedName = _main.SelectedMapName(pid);
        var sections = _main.NameSections(map);
        if (sections.Count == 0)
        {
            Add(MakeLabel(_main.Tr("map_name_unknown"), Theme.Body, Theme.Sub, width), 0, 4);
        }
        else
        {
            foreach (var (key, names) in sections)
            {
                Add(MakeLabel(_main.Tr(key, ("n", names.Count)), Theme.Small, Theme.Sub, width), 4, 1);
                foreach (var name in names)
                {
                    bool current = name == selectedName;
                    var button = new FlatButton((current ? "● " : "○ ") + name, FlatButtonKind.Item)
                    {
                        AutoSize = false,
                        Height = 29,
                        TextAlign = ContentAlignment.MiddleLeft,
                        Margin = new Padding(0),
                    };
                    button.SetSelected(current);
                    string chosen = name;
                    button.Click += (_, _) =>
                    {
                        _main.SelectMapName(pid, chosen);
                        RefreshFromMain();
                    };
                    Add(button, 1, 1);
                }
            }
        }

        if (!map.InfoBacked || !string.IsNullOrEmpty(map.Author))
        {
            Add(MakeLabel($"{_main.Tr("author")}: {(string.IsNullOrEmpty(map.Author) ? "…" : map.Author)}",
                Theme.Body, Theme.Sub, width), 6, 1);
        }
        var coauthors = map.Coauthors.Where(name => !string.IsNullOrWhiteSpace(name)).ToList();
        if (coauthors.Count > 0)
        {
            Add(MakeLabel($"{_main.Tr("coauthors")}: {string.Join(", ", coauthors)}", Theme.Body, Theme.Text, width), 0, 1);
        }
        if (!map.InfoBacked)
        {
            Add(MakeLabel($"{_main.Tr("download_source")}: {_main.DownloadSourceText(map)}", Theme.Body, Theme.Text, width), 0, 3);
        }
        string gameLabel = MapGames.Label(map.Game);
        if (map.Installed && gameLabel.Length > 0)
        {
            Add(MakeLabel($"{_main.Tr("game")}: {gameLabel}", Theme.Body, Theme.Text, width), 0, 1);
        }
        foreach (var line in _main.DetailDataLines(map, includeAdded: true))
        {
            Add(MakeLabel(line, Theme.Body, Theme.Sub, width), 0, 1);
        }
        string note = _main.NoteFor(map, state);
        if (note.Length > 0)
        {
            Add(MakeLabel(note, Theme.Body, Theme.Upd, width), 1, 2);
        }

        // Первый ряд кнопок: запуск, скачивание, обновление сведений, избранное.
        var firstRow = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            BackColor = Theme.Bg,
            Margin = new Padding(0),
            Padding = new Padding(0),
            MaximumSize = new Size(width - 4, 0),
        };
        var (available, launchReason) = _main.LaunchAvailability(pid);
        var launch = new FlatButton(_main.Tr("launch_game"), FlatButtonKind.Accent)
        {
            Enabled = available,
            Margin = new Padding(0, 0, 6, 4),
        };
        launch.Click += (_, _) => _main.LaunchGame(pid);
        var download = new FlatButton(state == "missing" ? _main.Tr("download") : _main.Tr("update"), FlatButtonKind.Accent)
        {
            Enabled = _main.CanDownload(pid),
            Margin = new Padding(0, 0, 6, 4),
        };
        download.Click += (_, _) => _main.QueueOne(pid);
        var refresh = new FlatButton(_main.Tr("refresh_one_meta")) { Margin = new Padding(0, 0, 6, 4) };
        refresh.Click += (_, _) =>
        {
            if (map.InfoBacked)
            {
                _main.ScanGameMaps();
            }
            else
            {
                _main.RefreshMapMeta(pid);
            }
        };
        var favorite = new FlatButton(_main.Tr(map.Favorite ? "favorite_remove" : "favorite_add"))
        {
            Margin = new Padding(0, 0, 6, 4),
        };
        favorite.Click += (_, _) =>
        {
            _main.ToggleFavorite(pid);
            RefreshFromMain();
        };
        firstRow.Controls.AddRange(new Control[] { launch, download, refresh, favorite });
        Add(firstRow, 10, 0);

        // Второй ряд: группы, Workshop, папка, удаление и закрытие.
        var secondRow = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = true,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            BackColor = Theme.Bg,
            Margin = new Padding(0),
            Padding = new Padding(0),
            MaximumSize = new Size(width - 4, 0),
        };
        var groups = new FlatButton(_main.Tr("groups_for_map_btn")) { Margin = new Padding(0, 0, 6, 4) };
        groups.Click += (_, _) =>
        {
            _main.ShowMapGroupsFor(pid);
            RefreshFromMain();
        };
        var workshop = new FlatButton(_main.Tr("workshop")) { Enabled = pid.All(char.IsDigit), Margin = new Padding(0, 0, 6, 4) };
        workshop.Click += (_, _) => _main.OpenWorkshop(pid);
        var open = new FlatButton(_main.Tr("open_folder")) { Enabled = map.Installed, Margin = new Padding(0, 0, 6, 4) };
        open.Click += (_, _) => _main.OpenFolder(pid);
        var delete = new FlatButton(_main.Tr("delete"), FlatButtonKind.Danger)
        {
            Enabled = map.Installed && !map.Builtin,
            Margin = new Padding(0, 0, 6, 4),
        };
        delete.Click += (_, _) => _main.DeleteOne(pid);
        var close = new FlatButton(_main.Tr("close")) { Margin = new Padding(0, 0, 6, 4) };
        close.Click += (_, _) => Close();
        secondRow.Controls.AddRange(new Control[] { groups, workshop, open, delete, close });
        Add(secondRow, 6, 4);
        if (launchReason.Length > 0)
        {
            Add(MakeLabel(launchReason, new Font("Segoe UI", 9f, FontStyle.Regular, GraphicsUnit.Point),
                Theme.Upd, width), 2, 2);
        }
        CancelButton = close;
        _body.ResumeLayout(true);
    }
}
