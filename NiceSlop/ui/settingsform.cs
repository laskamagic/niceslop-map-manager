using CoreLib = NiceSlop.Core.Core;

namespace NiceSlop.UI;

/// <summary>
/// Окно настроек: язык и хранение, папка карт 730, источники скачивания, Steam
/// и служебные действия. Изменения применяются сразу, а закрытие окна фиксирует
/// их и запускает сохранение настроек. Все блоки строятся одним способом:
/// одинаковый внутренний отступ, одинаковый зазор между элементами и фон по
/// фактической высоте содержимого.
/// </summary>
public sealed class SettingsForm : Form
{
    // Единые размеры раскладки. Зазор совпадает с зазором между соседними
    // кнопками в строке (как раньше между "Найти" и "Выбрать…").
    private const int SectionWidth = 740;
    private const int PadX = 16;
    private const int PadTop = 12;
    private const int PadBottom = 12;
    private const int Gap = 8;
    private const int ButtonHeight = 35;

    private readonly MainForm _main;
    private readonly FlowLayoutPanel _flow;
    private readonly DarkScrollPanel _host;
    private DarkComboBox _langCombo = null!;
    private DarkComboBox _themeCombo = null!;
    private DarkListBox _pathsList = null!;
    private FlatButton _removePathButton = null!;
    private FlatButton _openRootButton = null!;
    private SearchBox _yandexBox = null!;
    private SearchBox _webBox = null!;
    private SearchBox _collectionBox = null!;
    private CheckBox _allowCheck = null!;
    private CheckBox _authorsCheck = null!;
    private Label _pauseLabel = null!;
    // Подпись состояния стоит под каждым полем ссылки отдельно.
    private readonly Dictionary<string, Label> _sourceStatusLabels = new(StringComparer.Ordinal);
    private readonly ToolTip _sourceTips = new();
    private readonly System.Windows.Forms.Timer _timer;
    private bool _suppress;
    private bool _firstLayoutDone;

    public SettingsForm(MainForm main)
    {
        _main = main;
        Text = main.Tr("settings_title");
        BackColor = Theme.Bg;
        ForeColor = Theme.Text;
        Font = Theme.Body;
        // Масштабирование только по DPI: режим Font вместе с назначенным шрифтом
        // 9pt растягивал окно и делал текст крупнее и "толще" задуманного.
        AutoScaleMode = AutoScaleMode.Dpi;
        FormBorderStyle = FormBorderStyle.Sizable;
        MaximizeBox = true;
        MinimizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(820, 720);
        MinimumSize = new Size(802, 560);
        Icon = main.AppIcon;
        Theme.EnableDarkTitleBar(this);

        _flow = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            BackColor = Theme.Bg,
            Padding = new Padding(16, 10, 16, 10),
            Margin = new Padding(0),
        };
        _host = new DarkScrollPanel(_flow) { Dock = DockStyle.Fill, BackColor = Theme.Bg };
        _host.Resize += (_, _) => CenterFlow();
        Controls.Add(_host);

        BuildContent();

        // Таймер обновляет подпись состояния источника и паузы Steam, пока
        // окно открыто: загрузка каталога идёт в фоне и может завершиться.
        _timer = new System.Windows.Forms.Timer { Interval = 300 };
        _timer.Tick += (_, _) => UpdateDynamicLabels();
        _timer.Start();
        FormClosing += (_, _) =>
        {
            _timer.Stop();
            _main.OnSettingsClosed(this);
        };
        FormClosed += (_, _) =>
        {
            _timer.Dispose();
            _sourceTips.Dispose();
        };
    }

    /// <summary>
    /// При первом показе принудительно раскладывает содержимое: до этого
    /// панель прокрутки ещё не знала настоящую ширину, и секции оставались
    /// невидимыми до первого изменения размера окна.
    /// </summary>
    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        // Старые сохранённые размеры окна могли быть уже новой колонки
        // разделов; слегка расширяем окно, чтобы секции и кнопки не обрезались.
        if (Width < 810 && WindowState == FormWindowState.Normal)
        {
            Width = 810;
        }
        CenterFlow();
        _host.RefreshLayout();
        if (!_firstLayoutDone)
        {
            _firstLayoutDone = true;
            // Повторная раскладка после того, как окно получило финальные размеры.
            BeginInvoke(new Action(() =>
            {
                if (IsDisposed)
                {
                    return;
                }
                CenterFlow();
                _host.RefreshLayout();
                _host.ScrollToTop();
            }));
        }
    }

    /// <summary>Центрирует колонку разделов фиксированной ширины при растягивании окна.</summary>
    private void CenterFlow()
    {
        if (_host is null || _host.IsDisposed)
        {
            return;
        }
        int left = Math.Max(PadX, (_host.ViewportWidth - SectionWidth) / 2);
        var padding = new Padding(left, 10, PadX, 10);
        if (_flow.Padding != padding)
        {
            _flow.Padding = padding;
        }
    }

    /// <summary>Создаёт тёмную панель раздела с акцентным заголовком.</summary>
    private Panel Section(string titleKey)
    {
        var panel = new Panel
        {
            Width = SectionWidth,
            Height = 40,
            BackColor = Theme.Head,
            Margin = new Padding(0, 0, 0, Gap),
            Padding = new Padding(0),
        };
        var title = new Label
        {
            Text = _main.Tr(titleKey),
            AutoSize = true,
            ForeColor = Theme.Accent,
            BackColor = Theme.Head,
            Font = new Font("Segoe UI", 8.25f, FontStyle.Bold, GraphicsUnit.Point),
            Location = new Point(PadX, PadTop),
            UseMnemonic = false,
        };
        panel.Controls.Add(title);
        return panel;
    }

    /// <summary>Верхняя граница содержимого секции сразу под её заголовком.</summary>
    private static int ContentTop(Control section)
    {
        int titleBottom = 0;
        foreach (Control child in section.Controls)
        {
            if (child is Label)
            {
                titleBottom = Math.Max(titleBottom, child.Bottom);
            }
        }
        return (titleBottom > 0 ? titleBottom : PadTop + 16) + Gap;
    }

    /// <summary>Добавляет многострочную подпись с точной высотой под ширину.</summary>
    private static Label Wrapped(Control parent, string text, int x, int y, int width, bool sub = false,
        Color? fg = null, float size = 9f, FontStyle style = FontStyle.Regular)
    {
        var font = new Font("Segoe UI", size, style, GraphicsUnit.Point);
        var label = new Label
        {
            Text = text,
            AutoSize = false,
            BackColor = parent.BackColor,
            ForeColor = fg ?? (sub ? Theme.Sub : Theme.Text),
            Font = font,
            UseMnemonic = false,
            Location = new Point(x, y),
            Width = width,
        };
        var measured = TextRenderer.MeasureText(text.Length == 0 ? " " : text, font,
            new Size(width, int.MaxValue), TextFormatFlags.WordBreak | TextFormatFlags.NoPadding |
                                          TextFormatFlags.TextBoxControl);
        label.Height = Math.Max(font.Height + 2, measured.Height + 4);
        parent.Controls.Add(label);
        return label;
    }

    /// <summary>Добавляет обычную однострочную подпись.</summary>
    private static Label Plain(Control parent, string text, int x, int y, bool sub = false, bool bold = false,
        float size = 9f, Color? fg = null)
    {
        var label = new Label
        {
            Text = text,
            AutoSize = true,
            BackColor = parent.BackColor,
            ForeColor = fg ?? (sub ? Theme.Sub : Theme.Text),
            Font = new Font("Segoe UI", size, bold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Point),
            Location = new Point(x, y),
            UseMnemonic = false,
        };
        parent.Controls.Add(label);
        return label;
    }

    /// <summary>Ставит кнопку в строку: высота строки - максимальная из высот кнопок.</summary>
    private static int RowHeight(params Control[] controls)
    {
        int height = ButtonHeight;
        foreach (var control in controls)
        {
            height = Math.Max(height, control.PreferredSize.Height);
        }
        return height;
    }

    /// <summary>Ставит кнопку по вертикальному центру строки заданной высоты.</summary>
    private static void CenterInRow(Control control, int rowTop, int rowHeight)
    {
        control.Location = new Point(control.Left, rowTop + Math.Max(0, (rowHeight - control.PreferredSize.Height) / 2));
    }

    /// <summary>Строит все разделы и нижнюю панель с кнопкой "Закрыть".</summary>
    private void BuildContent()
    {
        _suppress = true;
        int contentWidth = SectionWidth - PadX * 2;

        // Заголовок окна с акцентной полосой слева.
        var header = new Panel { Width = SectionWidth, Height = 36, BackColor = Theme.Bg, Margin = new Padding(0, 0, 0, Gap) };
        header.Controls.Add(new Panel { Location = new Point(0, 6), Size = new Size(4, 24), BackColor = Theme.Accent });
        header.Controls.Add(new Label
        {
            Text = _main.Tr("settings_btn"),
            AutoSize = true,
            ForeColor = Theme.Text,
            BackColor = Theme.Bg,
            Font = Theme.Brand,
            Location = new Point(14, 3),
            UseMnemonic = false,
        });
        _flow.Controls.Add(header);

        // --------------------- язык и расположение хранения ------------------
        var langPanel = Section("section_interface");
        int y = ContentTop(langPanel);
        var langLabel = Plain(langPanel, _main.Tr("lang"), PadX, y + 8);
        _langCombo = new DarkComboBox { Width = 220, Height = 30 };
        foreach (var name in _main.LanguageNames())
        {
            _langCombo.Items.Add(name);
        }
        int langIndex = _langCombo.Items.IndexOf(_main.LanguageName(_main.Lang));
        _langCombo.SelectedIndex = langIndex >= 0 ? langIndex : 0;
        _langCombo.SelectedIndexChanged += (_, _) =>
        {
            if (_suppress || _langCombo.SelectedIndex < 0)
            {
                return;
            }
            string? code = _main.LanguageCodeForName(Convert.ToString(_langCombo.SelectedItem) ?? "");
            if (code is not null && code != _main.Lang)
            {
                // Смена языка перестраивает главное окно и заново открывает
                // настройки; текущий экземпляр окна при этом закрывается.
                _main.SwitchLanguage(code);
            }
        };
        var openData = new FlatButton(_main.Tr("open_data_folder")) { AutoSize = true };
        int langRow = RowHeight(_langCombo, openData);
        _langCombo.Location = new Point(langLabel.Right + 14, y + (langRow - 30) / 2);
        langPanel.Controls.Add(_langCombo);
        openData.Location = new Point(_langCombo.Right + Gap, y + (langRow - openData.PreferredSize.Height) / 2);
        openData.Click += (_, _) => _main.OpenDataFolder();
        langPanel.Controls.Add(openData);
        y += langRow + Gap;
        var themeLabel = Plain(langPanel, _main.Tr("theme_label"), PadX, y + 8);
        _themeCombo = new DarkComboBox { Width = 220, Height = 30, AccessibleName = _main.Tr("theme_label") };
        foreach (var name in _main.ThemeNames())
        {
            _themeCombo.Items.Add(name);
        }
        int themeIndex = _themeCombo.Items.IndexOf(_main.ThemeName(_main.ActiveTheme));
        _themeCombo.SelectedIndex = themeIndex >= 0 ? themeIndex : 0;
        _themeCombo.SelectedIndexChanged += (_, _) =>
        {
            if (_suppress || _themeCombo.SelectedIndex < 0)
            {
                return;
            }
            string code = _main.ThemeCodeForName(Convert.ToString(_themeCombo.SelectedItem) ?? "");
            if (!string.Equals(code, _main.ActiveTheme, StringComparison.Ordinal))
            {
                _main.SwitchTheme(code);
            }
        };
        int themeRow = RowHeight(_themeCombo);
        _themeCombo.Location = new Point(themeLabel.Right + 14, y + (themeRow - 30) / 2);
        langPanel.Controls.Add(_themeCombo);
        y += themeRow + Gap;
        var storage = Wrapped(langPanel, $"{_main.Tr("storage_path")} {_main.Paths.Base}", PadX, y, contentWidth,
            sub: true, size: 9f);
        langPanel.Height = storage.Bottom + PadBottom;
        _flow.Controls.Add(langPanel);

        // ----------------------------- папка 730 -----------------------------
        var pathPanel = Section("section_path");
        y = ContentTop(pathPanel);
        var pathLabel = Plain(pathPanel, _main.Tr("path"), PadX, y);
        y = pathLabel.Bottom + Gap;
        _pathsList = new DarkListBox
        {
            Location = new Point(PadX, y),
            Size = new Size(contentWidth, DarkListBox.RowHeight * 4),
        };
        _pathsList.SelectedIndexChanged += (_, _) =>
        {
            if (!_suppress) RefreshPathButtons();
        };
        pathPanel.Controls.Add(_pathsList);
        y += _pathsList.Height + Gap;

        var addFolder = new FlatButton(_main.Tr("path_add_btn")) { AutoSize = true };
        addFolder.Click += (_, _) => _main.ChoosePath();
        pathPanel.Controls.Add(addFolder);
        // "Удалить" в папках поиска карт - такая же красная опасная кнопка,
        // как остальные кнопки удаления в программе.
        _removePathButton = new FlatButton(_main.Tr("path_remove_btn"), FlatButtonKind.Danger) { AutoSize = true };
        _removePathButton.Click += (_, _) =>
        {
            int index = _pathsList.SelectedIndex;
            if (index >= 0 && index < _pathsList.Items.Count)
            {
                _main.RemoveKnownPath(_pathsList.Items[index]);
            }
        };
        pathPanel.Controls.Add(_removePathButton);
        var autoFind = new FlatButton(_main.Tr("find")) { AutoSize = true };
        autoFind.Click += (_, _) => _main.FindPaths();
        pathPanel.Controls.Add(autoFind);
        _openRootButton = new FlatButton(_main.Tr("open_root"), FlatButtonKind.Normal) { AutoSize = true };
        _openRootButton.Click += (_, _) =>
        {
            string chosen = _pathsList.SelectedItem;
            if (chosen.Length > 0) _main.OpenSearchFolder(chosen);
        };
        pathPanel.Controls.Add(_openRootButton);

        int x = PadX;
        int pathRow = RowHeight(addFolder, _removePathButton, autoFind, _openRootButton);
        // Сначала открыть папку, затем автопоиск, затем удалить: между кнопками один и тот же зазор.
        foreach (var button in new[] { addFolder, _openRootButton, autoFind, _removePathButton })
        {
            button.Location = new Point(x, y + (pathRow - button.PreferredSize.Height) / 2);
            x = button.Right + Gap;
        }
        y += pathRow + Gap;
        // Подсказка под кнопками: какие папки Steam можно добавлять и что подпапки
        // проверяются автоматически.
        var pathHint = Wrapped(pathPanel, _main.Tr("path_hint"), PadX, y, contentWidth, sub: true, size: 9f);
        y = pathHint.Bottom + PadBottom;
        pathPanel.Height = y;
        _flow.Controls.Add(pathPanel);

        // -------------------------- источники карт ----------------------------
        var sourcePanel = Section("section_source");
        y = ContentTop(sourcePanel);
        // Выбора одного способа скачивания больше нет: все источники показаны
        // рядом и работают независимо, у каждого поля своя подпись состояния.
        var sourceNote = Wrapped(sourcePanel, _main.Tr("source_note"), PadX, y, contentWidth, sub: true, size: 9f);
        y = sourceNote.Bottom + Gap;

        // Одна строка поля источника: подпись, описание, поле ввода и кнопка
        // "Загрузить список" строго внутри ширины секции (раньше кнопка
        // вылезала за правый край фона).
        SearchBox AddSourceField(string title, string descriptionKey, string initial, string sourceCode)
        {
            var titleLabel = Plain(sourcePanel, _main.Tr(title), PadX, y, bold: true, size: 9f);
            y = titleLabel.Bottom + 4;
            var desc = Wrapped(sourcePanel, _main.Tr(descriptionKey), PadX, y, contentWidth, sub: true, size: 9f);
            y = desc.Bottom + Gap;
            var load = new FlatButton(_main.Tr("load_list")) { AutoSize = true };
            int buttonWidth = load.PreferredSize.Width;
            int fieldWidth = Math.Max(160, contentWidth - Gap - buttonWidth);
            SearchBox field = new(initial)
            {
                Location = new Point(PadX, y + (ButtonHeight - 30) / 2),
                Size = new Size(fieldWidth, 30),
                AccessibleName = titleLabel.Text,
            };
            if (sourceCode == "web")
            {
                _webBox = field;
            }
            else if (sourceCode == "collection")
            {
                _collectionBox = field;
            }
            else
            {
                _yandexBox = field;
            }
            field.TextChanged += (_, _) =>
            {
                if (_suppress)
                {
                    return;
                }
                if (sourceCode == "web")
                {
                    _main.Cfg.WebCatalogUrl = field.Text.Trim();
                }
                else if (sourceCode == "collection")
                {
                    _main.Cfg.CollectionUrl = field.Text.Trim();
                }
                else
                {
                    _main.Cfg.YandexUrl = field.Text.Trim();
                }
                _main.MarkConfigDirty();
                _main.SourceUrlEdited(sourceCode);
                // Список подключённых источников в левой панели зависит от
                // заполненных ссылок, поэтому обновляем его сразу.
                _main.NotifySourcesChanged();
                RefreshSourceStatuses();
            };
            sourcePanel.Controls.Add(field);
            load.Location = new Point(field.Right + Gap, y);
            load.Click += (_, _) =>
            {
                if (sourceCode == "web")
                {
                    _main.LoadWebCatalog();
                }
                else if (sourceCode == "collection")
                {
                    _main.LoadCollection();
                }
                else
                {
                    _main.LoadCloud();
                }
            };
            sourcePanel.Controls.Add(load);
            y += ButtonHeight + 3;
            // Состояние именно этого источника: загрузка, ошибка или сколько карт загружено.
            var status = Wrapped(sourcePanel, _main.SourceStatusText(sourceCode), PadX, y, contentWidth,
                sub: false, fg: _main.SourceStatusColor(sourceCode), size: 8.5f);
            _sourceStatusLabels[sourceCode] = status;
            _sourceTips.SetToolTip(status, _main.SourceStatusText(sourceCode));
            y = status.Bottom + Gap;
            return field;
        }

        AddSourceField("yandex_short", "yandex_desc", _main.Cfg.YandexUrl, "yandex");
        AddSourceField("source_web", "web_desc", _main.Cfg.WebCatalogUrl, "web");
        AddSourceField("collection_short", "collection_desc", _main.Cfg.CollectionUrl, "collection");

        var updateAll = new FlatButton(_main.Tr("update_all")) { AutoSize = true, Location = new Point(PadX, y) };
        updateAll.Click += (_, _) => _main.UpdateAll();
        sourcePanel.Controls.Add(updateAll);
        // Кнопка справки по веб-каталогу стоит справа от "Скачать все…" с тем же зазором.
        var webHelp = new FlatButton(_main.Tr("web_help_btn")) { AutoSize = true };
        webHelp.Location = new Point(updateAll.Right + Gap, y + (ButtonHeight - webHelp.PreferredSize.Height) / 2);
        webHelp.Click += (_, _) => _main.ShowWebCatalogHelp();
        sourcePanel.Controls.Add(webHelp);
        y += ButtonHeight + Gap;
        var updateNote = Wrapped(sourcePanel, _main.Tr("update_all_note"), PadX, y, contentWidth, sub: true, size: 9f);
        // Фон секции заканчивается ровно с небольшим отступом после последней строки.
        sourcePanel.Height = updateNote.Bottom + PadBottom;
        _flow.Controls.Add(sourcePanel);

        // -------------------------- Steam и обслуживание ---------------------
        var steamPanel = Section("section_steam");
        y = ContentTop(steamPanel);
        _allowCheck = Theme.CheckBox(_main.Tr("allow_foreign"), _main.Cfg.AllowSteamApi, Theme.Head);
        _allowCheck.Location = new Point(PadX, y);
        _allowCheck.CheckedChanged += (_, _) =>
        {
            if (!_suppress)
            {
                _main.SetAllowSteamApi(_allowCheck.Checked);
            }
        };
        steamPanel.Controls.Add(_allowCheck);
        _authorsCheck = Theme.CheckBox(_main.Tr("load_authors"), _main.Cfg.FetchAuthorsFromPages, Theme.Head);
        _authorsCheck.Location = new Point(PadX + _allowCheck.PreferredSize.Width + 24, y);
        _authorsCheck.CheckedChanged += (_, _) =>
        {
            if (!_suppress)
            {
                _main.SetFetchAuthors(_authorsCheck.Checked);
            }
        };
        steamPanel.Controls.Add(_authorsCheck);
        int checkRow = Math.Max(_allowCheck.PreferredSize.Height, _authorsCheck.PreferredSize.Height);
        y += checkRow + Gap;

        var steamUpdate = new FlatButton(_main.Tr("steam_update_btn"), FlatButtonKind.Accent) { AutoSize = true };
        steamUpdate.Location = new Point(PadX, y);
        steamUpdate.Click += (_, _) => _main.UpdateMapsFromSteam();
        steamPanel.Controls.Add(steamUpdate);
        _pauseLabel = Plain(steamPanel, _main.PauseText(), steamUpdate.Right + Gap, y + 8, sub: false, size: 9f, fg: Theme.Upd);
        y += ButtonHeight + Gap;

        var refresh = new FlatButton(_main.Tr("refresh_meta")) { AutoSize = true, Location = new Point(PadX, y) };
        refresh.Click += (_, _) => _main.RefreshMeta();
        steamPanel.Controls.Add(refresh);
        y += ButtonHeight + Gap;

        var deleteAll = new FlatButton(_main.Tr("delete_all"), FlatButtonKind.Danger)
        {
            AutoSize = true,
            Location = new Point(PadX, y),
        };
        deleteAll.Click += (_, _) => _main.DeleteAll();
        steamPanel.Controls.Add(deleteAll);
        y += ButtonHeight + Gap;

        var steamNote = Wrapped(steamPanel, _main.Tr("steam_update_note"), PadX, y, contentWidth, sub: true, size: 9f);
        // Фон тянется чуть ниже последней строки про Steam API/SteamCMD.
        steamPanel.Height = steamNote.Bottom + PadBottom;
        _flow.Controls.Add(steamPanel);

        // ----------------------------- нижняя панель --------------------------
        var footer = new Panel { Width = SectionWidth, Height = ButtonHeight, BackColor = Theme.Bg, Margin = new Padding(0, 0, 0, Gap) };
        var done = new FlatButton(_main.Tr("settings_done"), FlatButtonKind.Accent)
        {
            Size = new Size(110, ButtonHeight),
            AutoSize = false,
            TextAlign = ContentAlignment.MiddleCenter,
            Location = new Point(SectionWidth - PadX - 110, 0),
        };
        done.Click += (_, _) => Close();
        var note = Plain(footer, _main.Tr("settings_note"), PadX, 0, sub: true, size: 9f);
        note.MaximumSize = new Size(Math.Max(120, done.Left - PadX - Gap), 0);
        note.Location = new Point(PadX, Math.Max(0, (ButtonHeight - note.Height) / 2));
        footer.Controls.Add(done);
        footer.Controls.Add(note);
        footer.Height = ButtonHeight + 2;
        AcceptButton = done;
        CancelButton = done;
        _flow.Controls.Add(footer);

        _suppress = false;
        RefreshPaths();
        RefreshSourceStatuses();
    }

    /// <summary>Обновляет многострочный список известных папок 730 без ложного выбора.</summary>
    public void RefreshPaths()
    {
        if (_pathsList is null || _pathsList.IsDisposed)
        {
            return;
        }
        _suppress = true;
        var paths = CoreLib.DedupePaths(_main.SearchPaths)
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .ToList();
        _pathsList.SetItems(paths, -1);
        _suppress = false;
        RefreshPathButtons();
        if (_host is not null && !_host.IsDisposed)
        {
            _host.RefreshLayout();
        }
    }

    private void RefreshPathButtons()
    {
        int index = _pathsList?.SelectedIndex ?? -1;
        if (_removePathButton is not null && !_removePathButton.IsDisposed) _removePathButton.Enabled = index >= 0;
        if (_openRootButton is not null && !_openRootButton.IsDisposed) _openRootButton.Enabled = index >= 0;
    }

    /// <summary>Обновляет подписи состояния под каждым полем ссылки и паузу Steam.</summary>
    private void UpdateDynamicLabels()
    {
        if (IsDisposed)
        {
            return;
        }
        RefreshSourceStatuses();
        if (_pauseLabel is not null && !_pauseLabel.IsDisposed)
        {
            string pause = _main.PauseText();
            if (_pauseLabel.Text != pause)
            {
                _pauseLabel.Text = pause;
            }
        }
    }

    /// <summary>Точечно обновляет состояние каждого источника, не перестраивая окно настроек.</summary>
    public void RefreshSourceStatuses()
    {
        if (IsDisposed)
        {
            return;
        }
        foreach (var (code, label) in _sourceStatusLabels)
        {
            if (label.IsDisposed)
            {
                continue;
            }
            string text = _main.SourceStatusText(code);
            var color = _main.SourceStatusColor(code);
            if (label.Text != text)
            {
                label.Text = text;
                _sourceTips.SetToolTip(label, text);
            }
            if (label.ForeColor != color)
            {
                label.ForeColor = color;
            }
        }
    }
}
