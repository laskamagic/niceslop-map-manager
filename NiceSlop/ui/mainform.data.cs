using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using NiceSlop.Core;
using CoreLib = NiceSlop.Core.Core;

namespace NiceSlop.UI;

/// <summary>
/// Часть главного окна, отвечающая за данные списка: строки, счётчики,
/// группы, избранное, выбранные имена карт и правую панель выбранной карты.
/// </summary>
public sealed partial class MainForm
{
    // ------------------------------- кэш левой панели -------------------------
    // Ссылки на элементы групп и источников позволяют обновлять подписи и
    // подсветку на месте, не пересоздавая список при каждом изменении.
    private Label? _groupsTitleLabel;
    private FlatButton? _groupAllButton;
    private FlatButton? _groupFavButton;
    private FlatButton? _groupNewButton;
    private Panel? _groupManagePanel;
    private FlatButton? _groupRenameButton;
    private FlatButton? _groupDeleteButton;
    private Label? _groupLimitNote;
    private readonly Dictionary<string, FlatButton> _groupCustomButtons = new(StringComparer.Ordinal);
    private Panel? _sourcesSeparator;
    private Label? _sourcesTitleLabel;
    private Label? _sourcesEmptyLabel;
    private readonly Dictionary<string, FlatButton> _sourceButtons = new(StringComparer.Ordinal);
    private string _groupsStructSig = "";

    // Ссылки на элементы правой панели выбранной карты: панель строится один
    // раз и дальше только обновляет тексты, доступность кнопок и обложку.
    private DetailView? _detailView;

    /// <summary>Ссылки на все элементы правой панели для точечного обновления.</summary>
    private sealed class DetailView
    {
        public string Pid = "";
        public Label Title = null!;
        public PictureBox Cover = null!;
        public Panel Chips = null!;
        public Label ModeBadge = null!;
        public Label StatusBadge = null!;
        public Label IdLabel = null!;
        public Label Busy = null!;
        public Label Author = null!;
        public Label SelectedName = null!;
        public Label LaunchReason = null!;
        public FlatButton Launch = null!;
        public TableLayoutPanel Actions = null!;
        public FlatButton Download = null!;
        public FlatButton Refresh = null!;
        public FlatButton Favorite = null!;
        public FlatButton Groups = null!;
        public FlatButton OpenFolder = null!;
        public FlatButton Workshop = null!;
        public FlatButton Details = null!;
        public FlatButton Delete = null!;
        public FlowLayoutPanel Names = null!;
        public string NamesSig = "";
        public Label[] DataLines = Array.Empty<Label>();
        public Label Note = null!;
        public Panel Spacer = null!;
    }

    /// <summary>Сбрасывает ссылки на элементы левой панели перед полной перестройкой окна.</summary>
    private void ResetGroupPanelCache()
    {
        _groupsTitleLabel = null;
        _groupAllButton = null;
        _groupFavButton = null;
        _groupNewButton = null;
        _groupManagePanel = null;
        _groupRenameButton = null;
        _groupDeleteButton = null;
        _groupLimitNote = null;
        _groupCustomButtons.Clear();
        _sourcesSeparator = null;
        _sourcesTitleLabel = null;
        _sourcesEmptyLabel = null;
        _sourceButtons.Clear();
        _groupsStructSig = "";
        _detailView = null;
        _detailSig = "";
        _detailPidShown = "";
        _detailDirty = true;
    }

    // ============================== строки списка ============================

    /// <summary>Собирает строки текущей страницы и передаёт их виртуальному списку.</summary>
    private void RebuildRows(bool resetScroll)
    {
        IEnumerable<string>? onlyIds = null;
        if (_customGroupId is not null)
        {
            onlyIds = Groups.GroupMapIds(CustomGroups, _customGroupId);
        }
        _filteredRows = CoreLib.FilterAndSort(_state.Maps, _modeFilter, _searchQuery, _favoriteOnly, onlyIds);
        // Выбранный источник показывает все карты этого источника независимо
        // от пользовательских групп и избранного.
        if (_sourceFilter is not null)
        {
            _filteredRows = _filteredRows.Where(map => MapBelongsToSource(map, _sourceFilter)).ToList();
        }
        int total = _filteredRows.Count;
        var visible = _filteredRows.Select(map => map.Id).ToHashSet(StringComparer.Ordinal);
        if (!visible.Contains(_selectedPid))
        {
            _selectedPid = _filteredRows.Count > 0 ? _filteredRows[0].Id : "";
            _detailDirty = true;
            _detailPidShown = "";
        }
        _pageCount = Math.Max(1, (total + 49) / 50);
        bool pageChanged = false;
        if (_page > _pageCount)
        {
            _page = _pageCount;
            pageChanged = true;
        }
        else if (_page < 1)
        {
            _page = 1;
            pageChanged = true;
        }
        int start = (_page - 1) * 50;
        var pageMaps = _filteredRows.Skip(start).Take(50).ToList();
        _currentRows = pageMaps.Select(BuildRow).ToList();
        _mapView.EmptyTitle = EmptyTitle();
        _mapView.EmptySubtitle = EmptySubtitle();
        _mapView.SetRows(_currentRows, _selectedPid, resetScroll || pageChanged);
        UpdatePagination();
    }

    /// <summary>Формирует данные одной строки для списка или плитки.</summary>
    private MapRow BuildRow(MapInfo map)
    {
        string state = CoreLib.StatusOf(map, _state.Config.SizeMatchPercent, _state.Config.SizeMatchMinBytes);
        string modeKey = CoreLib.IsMode(map.Mode) ? map.Mode : "OTHER";
        string modeText = ModeText(modeKey);
        var names = AllMapNames(map);
        string mapText = !string.IsNullOrEmpty(map.MapName)
            ? map.MapName
            : (map.Installed ? Tr("map_name_unknown") : $"ID {map.Id}");
        int other = names.Count - 1;
        if (other > 0)
        {
            mapText += "  " + Tr("bsp_more", ("n", other));
        }
        long size = map.Installed
            ? map.LocalSize
            : (map.WsSize > 0 ? map.WsSize : (map.Cloud?.Size ?? 0));
        bool busy = _pending.Contains(map.Id) || _activePid == map.Id;
        // Источник не подменяет статус: везде используется единая система состояний карты.
        string statusText = StatusText(state);
        return new MapRow
        {
            Id = map.Id,
            Title = MapTitleOf(map),
            GameKey = MapGames.IsKnown(map.Game) ? map.Game : MapGames.Cs2,
            GameText = MapGames.Label(MapGames.IsKnown(map.Game) ? map.Game : MapGames.Cs2),
            ShowId = ShowMapId(map),
            // Превью рисуется провайдером только для видимых строк: не декодируем
            // 50 миниатюр заранее при каждой пересборке страницы.
            Preview = null,
            ModeKey = modeKey,
            ModeText = modeText,
            StatusKey = state,
            StatusText = statusText,
            MapNameText = mapText,
            SizeText = size > 0 ? CoreLib.Human(size) : "",
            Favorite = map.Favorite,
            HasMapName = !string.IsNullOrEmpty(map.MapName),
            Installed = map.Installed,
            Downloading = busy,
        };
    }

    private string EmptyTitle()
    {
        if (_favoriteOnly)
        {
            return Tr("favorites_empty");
        }
        if (_customGroupId is not null)
        {
            return Tr("group_empty");
        }
        if (_sourceFilter is not null)
        {
            bool sourceHasMaps = _state.Maps.Values.Any(map => MapSourceOf(map) == _sourceFilter);
            if (sourceHasMaps && (_searchQuery.Length > 0 || _modeFilter != "ALL"))
            {
                return Tr("no_results");
            }
            return Tr("source_empty");
        }
        if (_state.Maps.Count > 0 && _searchQuery.Length > 0)
        {
            return Tr("no_results");
        }
        if (_state.Maps.Count > 0 && _modeFilter != "ALL")
        {
            return Tr("no_results");
        }
        if (_state.Maps.Count == 0 && string.IsNullOrWhiteSpace(_state.Config.WorkshopPath) &&
            string.IsNullOrWhiteSpace(_state.Config.YandexUrl) &&
            string.IsNullOrWhiteSpace(_state.Config.WebCatalogUrl))
        {
            return Tr("no_path");
        }
        return Tr("empty_title");
    }

    private string EmptySubtitle()
    {
        if (_favoriteOnly || _customGroupId is not null || _sourceFilter is not null)
        {
            return "";
        }
        if (_state.Maps.Count > 0 && (_searchQuery.Length > 0 || _modeFilter != "ALL"))
        {
            return "";
        }
        return Tr("empty");
    }

    /// <summary>Пересчитывает сводные счётчики и обновляет подписи групп и страницы.</summary>
    private void UpdateCounts()
    {
        int total = _state.Maps.Count;
        int installed = _state.Maps.Values.Count(map => map.Installed);
        int updates = _state.Maps.Values.Count(map =>
            CoreLib.StatusOf(map, _state.Config.SizeMatchPercent, _state.Config.SizeMatchMinBytes) == "update");
        long disk = _state.Maps.Values.Where(map => map.Installed).Sum(map => map.LocalSize);
        _countsText = Tr("counts",
            ("n", total), ("i", installed), ("u", updates), ("size", CoreLib.Human(disk)));
        ComposeCountsLabel();
        RefreshGroupsPanel();
    }

    /// <summary>Строка состояния карты для метки в списке и панели.</summary>
    internal string StatusText(string state)
    {
        return state switch
        {
            "ok" => Tr("st_ok"),
            "update" => Tr("st_update"),
            "unverified" => Tr("st_unverified"),
            "local" => Tr("st_local"),
            _ => Tr("st_missing"),
        };
    }

    /// <summary>Возвращает локализованное название способа скачивания.</summary>
    internal string SourceLabel(string source)
    {
        if (source is "collection" or "steam")
        {
            return Tr("source_collection");
        }
        return Tr(source == "yandex" ? "source_yandex" : "source_web");
    }

    /// <summary>Короткое название источника для левой панели и карточек очереди.</summary>
    internal string SourceShortLabel(string source)
    {
        return NormalizeSource(source) switch
        {
            "steam" => Tr("source_short_steam"),
            "web" => Tr("source_short_web"),
            "yandex" => Tr("source_short_yandex"),
            _ => source,
        };
    }

    /// <summary>Приводит имя источника к одному из кодов yandex / web / steam.</summary>
    private static string NormalizeSource(string? source)
    {
        return (source ?? "").Trim().ToLowerInvariant() switch
        {
            "yandex" => "yandex",
            "web" => "web",
            "steam" or "collection" => "steam",
            _ => "",
        };
    }

    /// <summary>
    /// Источник карты: запись текущего каталога, а для установленных карт вне
    /// каталога - отметка источника скачивания из маркера niceslop_info.json.
    /// </summary>
    internal string MapSourceOf(MapInfo map)
    {
        string cloud = NormalizeSource(map.Cloud?.Source);
        if (cloud.Length > 0)
        {
            return cloud;
        }
        return NormalizeSource(map.DownloadSource);
    }

    /// <summary>Число карт библиотеки, относящихся к указанному источнику.</summary>
    internal int CountMapsOfSource(string source)
    {
        string code = NormalizeSource(source);
        if (code.Length == 0)
        {
            return 0;
        }
        // Карта может быть доступна сразу в нескольких каталогах: считаем все
        // доступные из этого источника, а не только основную привязку карты.
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var map in _state.Maps.Values)
        {
            if (MapBelongsToSource(map, code))
            {
                ids.Add(map.Id);
            }
        }
        return ids.Count;
    }

    /// <summary>Доступна ли карта из указанного источника (как основного или в его каталоге).</summary>
    internal bool MapBelongsToSource(MapInfo map, string source)
    {
        string code = NormalizeSource(source);
        if (code.Length == 0)
        {
            return false;
        }
        if (MapSourceOf(map) == code)
        {
            return true;
        }
        return _state.SourceCatalogs.TryGetValue(code, out var catalog) && catalog.ContainsKey(map.Id);
    }

    /// <summary>
    /// Все подключённые источники: заполненные ссылки в настройках или карты,
    /// уже полученные/установленные из этого источника. Порядок постоянный.
    /// </summary>
    internal List<string> ConnectedSources()
    {
        var result = new List<string>();
        bool yandex = !string.IsNullOrWhiteSpace(_state.Config.YandexUrl);
        bool web = !string.IsNullOrWhiteSpace(_state.Config.WebCatalogUrl);
        bool steam = !string.IsNullOrWhiteSpace(_state.Config.CollectionUrl);
        foreach (var map in _state.Maps.Values)
        {
            switch (MapSourceOf(map))
            {
                case "yandex": yandex = true; break;
                case "web": web = true; break;
                case "steam": steam = true; break;
            }
        }
        foreach (var code in _state.SourceCatalogs.Keys)
        {
            if (_state.SourceCatalogs[code] is { Count: > 0 })
            {
                switch (code)
                {
                    case "yandex": yandex = true; break;
                    case "web": web = true; break;
                    case "steam": steam = true; break;
                }
            }
        }
        if (yandex) result.Add("yandex");
        if (web) result.Add("web");
        if (steam) result.Add("steam");
        return result;
    }

    /// <summary>Сообщает главному окну, что ссылки источников в настройках изменились.</summary>
    internal void NotifySourcesChanged()
    {
        if (_closing || IsDisposed)
        {
            return;
        }
        if (_sourceFilter is not null && !ConnectedSources().Contains(_sourceFilter))
        {
            _sourceFilter = null;
            RequestFrame();
            return;
        }
        RefreshGroupsPanel();
    }

    /// <summary>Заголовок карты для диалогов и журнала.</summary>
    internal string MapDisplayTitle(string pid)
    {
        if (_state.Maps.TryGetValue(pid, out var map))
        {
            return MapTitleOf(map);
        }
        return $"ID {pid}";
    }

    /// <summary>
    /// Показывать ли ID карты. Это ID addon-карты: только Workshop и карты, установленные в CS2.
    /// У BSP-карт CSS/CS:GO и у личных VPK собственного addon ID нет.
    /// </summary>
    internal bool ShowMapId(MapInfo map)
    {
        return MapGames.HasAddonId(map, _gameFolders);
    }

    /// <summary>Заголовок карты без искусственного "ID ..." там, где addon ID не существует.</summary>
    internal string MapTitleOf(MapInfo map)
    {
        bool placeholder = string.IsNullOrWhiteSpace(map.Title) ||
                           (map.Title.StartsWith("ID ", StringComparison.Ordinal) && map.Title.EndsWith(map.Id, StringComparison.Ordinal));
        if (!placeholder || ShowMapId(map))
        {
            return string.IsNullOrWhiteSpace(map.Title) ? $"ID {map.Id}" : map.Title;
        }
        if (!string.IsNullOrWhiteSpace(map.RawId))
        {
            return map.RawId;
        }
        if (!string.IsNullOrWhiteSpace(map.MapName))
        {
            return map.MapName;
        }
        return Path.GetFileNameWithoutExtension(map.LocalPath ?? "") is { Length: > 0 } fallback ? fallback : map.Id;
    }

    // ============================== пагинация ================================

    /// <summary>Создаёт постоянный набор кнопок пагинации один раз для текущего окна.</summary>
    private void EnsurePaginationControls()
    {
        if (_pageControls is null || _pageControls.IsDisposed)
        {
            return;
        }
        if (_pagePrevButton is not null && !_pagePrevButton.IsDisposed)
        {
            return;
        }
        _pageControls.SuspendLayout();
        foreach (Control control in _pageControls.Controls.Cast<Control>().ToList())
        {
            _pageControls.Controls.Remove(control);
            control.Dispose();
        }
        _pageNumberButtons.Clear();
        _pagePrevButton = MakePageButton(Tr("page_prev"));
        _pagePrevButton.Click += (_, _) => GoToPage(_page - 1);
        _pageControls.Controls.Add(_pagePrevButton);
        // Семь постоянных кнопок: при малом числе страниц лишние просто скрыты.
        for (int index = 0; index < 7; index++)
        {
            var button = MakePageButton("1");
            int slot = index;
            button.Click += (_, _) =>
            {
                // Номер текущего слота читаем из подписи: при сдвиге окна страниц
                // кнопка остаётся той же и ведёт на актуальную страницу.
                if (slot < _pageNumberButtons.Count && int.TryParse(_pageNumberButtons[slot].Text, out int target))
                {
                    GoToPage(target);
                }
            };
            button.Visible = false;
            _pageNumberButtons.Add(button);
            _pageControls.Controls.Add(button);
        }
        _pageNextButton = MakePageButton(Tr("page_next"));
        _pageNextButton.Click += (_, _) => GoToPage(_page + 1);
        _pageControls.Controls.Add(_pageNextButton);
        _pageInfoLabel = new Label
        {
            Text = "",
            AutoSize = false,
            Size = new Size(10, 27),
            ForeColor = Theme.Sub,
            BackColor = Theme.Bg,
            Font = Theme.Small,
            TextAlign = ContentAlignment.MiddleLeft,
            Margin = new Padding(8, 5, 6, 4),
        };
        _pageControls.Controls.Add(_pageInfoLabel);
        _pageControls.ResumeLayout(false);
    }

    // Однотипная кнопка страницы: номера и стрелки рисуются без многоточия.
    private static FlatButton MakePageButton(string text)
    {
        return new FlatButton(text, FlatButtonKind.Page)
        {
            AutoSize = false,
            // Сначала снимаем минимальную высоту 30 px из конструктора FlatButton,
            // иначе новый Size обрежется до 30. Фактическая высота была 30 px,
            // теперь 27 px (-10 %): между номером и цветной полосой снизу
            // появляется больше воздуха, шрифт и ширина прежние.
            MinimumSize = Size.Empty,
            Size = new Size(34, 27),
            Padding = new Padding(0),
            Font = Theme.Button,
            TextAlign = ContentAlignment.MiddleCenter,
            Margin = new Padding(2, 5, 2, 4),
        };
    }

    /// <summary>
    /// Обновляет подписи, активную страницу и видимость постоянных кнопок.
    /// Элементы не пересоздаются, поэтому пагинация не мигает ни при смене
    /// страницы, ни при обновлении медиа.
    /// </summary>
    private void UpdatePagination()
    {
        if (_pageControls is null || _pageControls.IsDisposed)
        {
            return;
        }
        EnsurePaginationControls();
        if (_pagePrevButton is null || _pageNextButton is null || _pageInfoLabel is null)
        {
            return;
        }
        int total = _filteredRows.Count;
        string info;
        if (total > 0)
        {
            int first = (_page - 1) * 50 + 1;
            int last = Math.Min(total, _page * 50);
            info = Tr("page_info", ("page", _page), ("pages", _pageCount), ("start", first), ("end", last), ("total", total));
        }
        else
        {
            info = Tr("page_info_empty");
        }
        // Показываем до семи страниц без пропусков, а при большем числе -
        // окно из пяти соседних номеров. К краям ведут стрелки.
        int firstShown = 1;
        int shown = _pageCount;
        if (_pageCount > 7)
        {
            firstShown = Math.Clamp(_page - 2, 1, _pageCount - 4);
            shown = 5;
        }
        _refreshingPage = true;
        _pageControls.SuspendLayout();
        try
        {
            if (_pagePrevButton.Enabled != (_page > 1))
            {
                _pagePrevButton.Enabled = _page > 1;
            }
            if (_pageNextButton.Enabled != (_page < _pageCount))
            {
                _pageNextButton.Enabled = _page < _pageCount;
            }
            for (int index = 0; index < _pageNumberButtons.Count; index++)
            {
                var button = _pageNumberButtons[index];
                bool visible = index < shown;
                if (button.Visible != visible)
                {
                    button.Visible = visible;
                }
                if (!visible)
                {
                    continue;
                }
                int pageNumber = firstShown + index;
                string label = pageNumber.ToString();
                if (button.Text != label)
                {
                    button.Text = label;
                }
                // Все кнопки одного вида; активная выделяется через SetActive.
                button.SetActive(pageNumber == _page);
            }
            if (_pageInfoLabel.Text != info)
            {
                _pageInfoLabel.Text = info;
            }
            int infoWidth = TextRenderer.MeasureText(info, Theme.Small).Width + 4;
            if (_pageInfoLabel.Width != infoWidth)
            {
                _pageInfoLabel.Width = infoWidth;
            }
        }
        finally
        {
            _pageControls.ResumeLayout(false);
            _refreshingPage = false;
        }
        PositionPageControls();
    }

    private void PositionPageControls()
    {
        if (_pageControls is null || _pageBar is null || _refreshingPage)
        {
            return;
        }
        _pageControls.PerformLayout();
        _pageControls.Left = Math.Max(0, _pageBar.ClientSize.Width - _pageControls.Width - 2);
        // Кнопки 26 px и одинаковые верхний/нижний отступы центрируют всю строку
        // по высоте панели; нижний зазор оставляет градиентную линию видимой.
        _pageControls.Top = 0;
        // Строка счётчиков не должна заходить на кнопки страниц: раньше при
        // длинном тексте она перекрывала левую часть пагинации и перехватывала
        // клики по стрелке "назад" и предыдущим номерам.
        if (_countLabel is not null && !_countLabel.IsDisposed)
        {
            int available = _pageControls.Left - _countLabel.Left - 12;
            _countLabel.Width = Math.Max(80, available);
        }
        _pageControls.BringToFront();
    }

    /// <summary>Переходит на указанную страницу и прокручивает список в начало.</summary>
    private void GoToPage(int page)
    {
        page = Math.Clamp(page, 1, _pageCount);
        if (page == _page)
        {
            return;
        }
        _page = page;
        Log(Tr("log_page", ("page", _page), ("pages", _pageCount)));
        RequestFrame(true);
    }

    // ============================== группы слева =============================

    /// <summary>
    /// Точечно обновляет левую панель. Элементы пересоздаются только при
    /// изменении состава групп/источников; счётчики и активная подсветка
    /// обновляются на месте, поэтому переключение группы и избранного не мигает.
    /// </summary>
    private void RefreshGroupsPanel()
    {
        if (_groupsFlow is null || _groupsFlow.IsDisposed || _refreshingGroups)
        {
            return;
        }
        _refreshingGroups = true;
        var sources = ConnectedSources();
        string structure = $"{_lang}|{CustomGroups.Count}|" +
                           string.Join(";", CustomGroups.Select(group => group.Id + ":" + group.Name)) + "|" +
                           (CustomGroups.Count >= Groups.MaxGroups ? "1" : "0") + "|" + string.Join(",", sources);
        int scroll = _groupsHost is not null && !_groupsHost.IsDisposed ? _groupsHost.ScrollPosition : 0;
        bool rebuilt = false;
        bool layoutChanged;
        try
        {
            _groupsFlow.SuspendLayout();
            if (structure != _groupsStructSig || _groupAllButton is null || _groupAllButton.IsDisposed)
            {
                RebuildGroupControls(sources, structure);
                rebuilt = true;
            }
            layoutChanged = UpdateGroupControlsState(sources);
            _groupsFlow.ResumeLayout(true);
        }
        finally
        {
            _refreshingGroups = false;
        }
        // Пересчёт высоты и прокрутки нужен только при пересборке или
        // появлении/скрытии кнопок управления группой. Обычное обновление
        // счётчиков (избранное, удаление карты) не трогает раскладку панели.
        if (rebuilt || layoutChanged)
        {
            if (_groupsHost is not null && !_groupsHost.IsDisposed)
            {
                _groupsHost.RefreshLayout();
                if (scroll > 0)
                {
                    _groupsHost.ScrollPosition = scroll;
                }
            }
        }
    }

    /// <summary>Создаёт элементы групп и секции "Источники" заново (только при смене состава).</summary>
    private void RebuildGroupControls(List<string> sources, string structure)
    {
        foreach (Control control in _groupsFlow.Controls.Cast<Control>().ToList())
        {
            _groupsFlow.Controls.Remove(control);
            control.Dispose();
        }
        _groupCustomButtons.Clear();
        _sourceButtons.Clear();
        int width = GroupButtonWidth();

        _groupsTitleLabel = new Label
        {
            Text = Tr("groups_title"),
            AutoSize = true,
            ForeColor = Theme.Accent,
            BackColor = Theme.Head,
            Font = new Font("Segoe UI", 8.25f, FontStyle.Bold, GraphicsUnit.Point),
            Margin = new Padding(0, 0, 0, 6),
            UseMnemonic = false,
        };
        _groupsFlow.Controls.Add(_groupsTitleLabel);

        _groupAllButton = Theme.GroupButton("", (_, _) => SetGroup("all"));
        _groupAllButton.Width = width;
        _groupAllButton.Margin = new Padding(0, 0, 0, 3);
        _groupsFlow.Controls.Add(_groupAllButton);

        _groupFavButton = Theme.GroupButton("", (_, _) => SetGroup("favorites"));
        _groupFavButton.Width = width;
        _groupFavButton.Margin = new Padding(0, 0, 0, 6);
        _groupsFlow.Controls.Add(_groupFavButton);

        foreach (var group in CustomGroups)
        {
            string gid = group.Id;
            var button = Theme.GroupButton("", (_, _) => SetGroup(gid));
            button.Width = width;
            button.Margin = new Padding(0, 0, 0, 3);
            _groupsFlow.Controls.Add(button);
            _groupCustomButtons[gid] = button;
        }

        // Кнопки переименования и удаления создаются один раз и только
        // показываются у выбранной пользовательской группы.
        _groupManagePanel = new Panel
        {
            Width = width,
            Height = 28,
            BackColor = Theme.Head,
            Margin = new Padding(0, 1, 0, 3),
            Visible = false,
        };
        int half = Math.Max(40, (width - 4) / 2);
        _groupRenameButton = new FlatButton(Tr("group_rename_btn"), FlatButtonKind.Small)
        {
            Location = new Point(0, 0),
            Size = new Size(half, 26),
            AutoSize = false,
            TextAlign = ContentAlignment.MiddleCenter,
        };
        _groupRenameButton.Click += (_, _) => RenameCustomGroup();
        _groupDeleteButton = new FlatButton(Tr("group_delete_btn"), FlatButtonKind.Small)
        {
            Location = new Point(half + 4, 0),
            Size = new Size(Math.Max(40, width - half - 4), 26),
            AutoSize = false,
            TextAlign = ContentAlignment.MiddleCenter,
        };
        _groupDeleteButton.Click += (_, _) => DeleteCustomGroup();
        _groupManagePanel.Controls.AddRange(new Control[] { _groupRenameButton, _groupDeleteButton });
        _groupsFlow.Controls.Add(_groupManagePanel);

        _groupNewButton = Theme.GroupButton(Tr("group_new_btn"), (_, _) => CreateCustomGroup(true));
        _groupNewButton.Width = width;
        _groupNewButton.Margin = new Padding(0, 5, 0, 0);
        _groupsFlow.Controls.Add(_groupNewButton);
        if (CustomGroups.Count >= Groups.MaxGroups)
        {
            _groupLimitNote = new Label
            {
                Text = Tr("group_limit_note", ("n", Groups.MaxGroups)),
                AutoSize = true,
                ForeColor = Theme.Sub,
                BackColor = Theme.Head,
                Font = new Font("Segoe UI", 8.25f, FontStyle.Regular, GraphicsUnit.Point),
                Margin = new Padding(2, 2, 0, 0),
                UseMnemonic = false,
            };
            _groupsFlow.Controls.Add(_groupLimitNote);
        }
        else
        {
            _groupLimitNote = null;
        }

        // Секция "Источники" в самом низу левой панели.
        _sourcesSeparator = new Panel
        {
            Width = width,
            Height = 1,
            BackColor = Theme.Line,
            Margin = new Padding(0, 16, 0, 8),
        };
        _groupsFlow.Controls.Add(_sourcesSeparator);
        _sourcesTitleLabel = new Label
        {
            Text = Tr("sources_title"),
            AutoSize = true,
            ForeColor = Theme.Accent,
            BackColor = Theme.Head,
            Font = new Font("Segoe UI", 8.25f, FontStyle.Bold, GraphicsUnit.Point),
            Margin = new Padding(0, 0, 0, 6),
            UseMnemonic = false,
        };
        _groupsFlow.Controls.Add(_sourcesTitleLabel);
        if (sources.Count == 0)
        {
            _sourcesEmptyLabel = new Label
            {
                Text = Tr("sources_empty"),
                AutoSize = true,
                MaximumSize = new Size(width, 0),
                ForeColor = Theme.Sub,
                BackColor = Theme.Head,
                Font = new Font("Segoe UI", 8.25f, FontStyle.Regular, GraphicsUnit.Point),
                Margin = new Padding(0, 0, 0, 3),
                UseMnemonic = false,
            };
            _groupsFlow.Controls.Add(_sourcesEmptyLabel);
        }
        else
        {
            _sourcesEmptyLabel = null;
            foreach (var source in sources)
            {
                string code = source;
                var button = Theme.GroupButton("", (_, _) => SelectSource(code));
                button.Width = width;
                button.Margin = new Padding(0, 0, 0, 3);
                _groupsFlow.Controls.Add(button);
                _sourceButtons[code] = button;
            }
        }
        _groupsStructSig = structure;
    }

    /// <summary>Обновляет подписи со счётчиками и активную подсветку без пересоздания кнопок.</summary>
    private bool UpdateGroupControlsState(List<string> sources)
    {
        bool layoutChanged = false;
        int total = _state.Maps.Count;
        int favorites = _state.Maps.Values.Count(map => map.Favorite);
        bool sourceActive = _sourceFilter is not null;
        if (_groupAllButton is not null)
        {
            _groupAllButton.SetText(Tr("group_all_count", ("n", total)));
            _groupAllButton.SetGroupActive(!sourceActive && !_favoriteOnly && _customGroupId is null);
        }
        if (_groupFavButton is not null)
        {
            _groupFavButton.SetText(Tr("group_favorites_count", ("n", favorites)));
            _groupFavButton.SetGroupActive(!sourceActive && _favoriteOnly);
        }
        foreach (var group in CustomGroups)
        {
            if (!_groupCustomButtons.TryGetValue(group.Id, out var button) || button.IsDisposed)
            {
                continue;
            }
            int count = group.Maps.Count(mapId => _state.Maps.ContainsKey(mapId));
            button.SetText($"{group.Name} ({count})");
            button.SetGroupActive(!sourceActive && group.Id == _customGroupId);
        }
        var current = !sourceActive && _customGroupId is not null ? Groups.Find(CustomGroups, _customGroupId) : null;
        if (_groupManagePanel is not null)
        {
            bool visible = current is not null;
            if (_groupManagePanel.Visible != visible)
            {
                _groupManagePanel.Visible = visible;
                layoutChanged = true;
            }
        }
        if (_groupNewButton is not null)
        {
            bool enabled = CustomGroups.Count < Groups.MaxGroups;
            if (_groupNewButton.Enabled != enabled)
            {
                _groupNewButton.Enabled = enabled;
            }
        }
        foreach (var (code, button) in _sourceButtons)
        {
            if (button.IsDisposed)
            {
                continue;
            }
            int count = CountMapsOfSource(code);
            button.SetText($"{SourceShortLabel(code)} ({count})");
            button.SetGroupActive(sourceActive && _sourceFilter == code);
        }
        _ = sources;
        return layoutChanged;
    }

    private int GroupButtonWidth()
    {
        return Math.Max(120, _groupsFlow.ClientSize.Width - 4);
    }

    /// <summary>Подгоняет ширину кнопок групп при изменении размера панели.</summary>
    private void ResizeGroupControls()
    {
        if (_refreshingGroups || _groupsFlow is null || _groupsFlow.IsDisposed)
        {
            return;
        }
        int width = GroupButtonWidth();
        foreach (Control control in _groupsFlow.Controls)
        {
            if (control is FlatButton button && button.Height >= 36)
            {
                button.Width = width;
            }
            else if (control is Panel manage && manage.Height == 28)
            {
                manage.Width = width;
                int half = Math.Max(40, (width - 4) / 2);
                if (manage.Controls.Count == 2)
                {
                    manage.Controls[0].Width = half;
                    manage.Controls[1].Location = new Point(half + 4, 0);
                    manage.Controls[1].Width = Math.Max(40, width - half - 4);
                }
            }
            else if (control is Panel separator && separator.Height == 1)
            {
                separator.Width = width;
            }
        }
        if (_sourcesEmptyLabel is not null && !_sourcesEmptyLabel.IsDisposed)
        {
            var limit = new Size(width, 0);
            if (_sourcesEmptyLabel.MaximumSize != limit)
            {
                _sourcesEmptyLabel.MaximumSize = limit;
            }
        }
    }

    /// <summary>Переключает активную группу: все карты, избранное или пользовательскую.</summary>
    private void SetGroup(string group)
    {
        string? custom = group is "all" or "favorites" ? null : group;
        if (custom is not null && Groups.Find(CustomGroups, custom) is null)
        {
            return;
        }
        bool favorites = group == "favorites";
        if (favorites == _favoriteOnly && custom == _customGroupId && _sourceFilter is null)
        {
            return;
        }
        _sourceFilter = null;
        _favoriteOnly = favorites;
        _customGroupId = custom;
        _page = 1;
        if (custom is not null)
        {
            Log(Tr("group_custom_log", ("name", Groups.GroupName(CustomGroups, custom))));
        }
        else
        {
            Log(Tr(favorites ? "log_group_favorites" : "log_group_all"));
        }
        RefreshGroupsPanel();
        // Список карт обновляется виртуально и без сброса прокрутки: при смене
        // группы сохраняем позицию (она лишь ограничивается новым числом строк).
        RequestFrame();
    }

    /// <summary>Выбирает источник в левой панели и показывает все его карты со статусом скачивания.</summary>
    private void SelectSource(string source)
    {
        source = NormalizeSource(source);
        if (source.Length == 0 || !ConnectedSources().Contains(source) || _sourceFilter == source)
        {
            return;
        }
        _sourceFilter = source;
        _favoriteOnly = false;
        _customGroupId = null;
        _page = 1;
        Log(Tr("log_source_filter", ("source", SourceShortLabel(source))));
        RefreshGroupsPanel();
        RequestFrame();
    }

    /// <summary>Переводит код ошибки модели групп в понятное сообщение интерфейса.</summary>
    private string GroupErrorMessage(string code, string name = "")
    {
        return code switch
        {
            Groups.ErrorEmpty => Tr("group_error_empty"),
            Groups.ErrorTooLong => Tr("group_error_long", ("n", Groups.MaxNameLength)),
            Groups.ErrorDuplicate => Tr("group_error_duplicate", ("name", name.Trim())),
            Groups.ErrorMissing => Tr("group_error_missing"),
            Groups.ErrorLimit => Tr("group_error_limit", ("n", Groups.MaxGroups)),
            _ => string.IsNullOrEmpty(code) ? Tr("group_error_missing") : code,
        };
    }

    /// <summary>Сохраняет список групп в конфигурации и планирует запись на диск.</summary>
    private void StoreGroups()
    {
        MarkConfigDirty();
    }

    /// <summary>Создаёт пользовательскую группу через диалог ввода имени.</summary>
    internal GroupModel? CreateCustomGroup(bool select)
    {
        if (CustomGroups.Count >= Groups.MaxGroups)
        {
            DarkDialog.Show(this, Tr("group_error_limit", ("n", Groups.MaxGroups)), AppInfo.AppName,
                MessageBoxButtons.OK, MessageBoxIcon.Information);
            return null;
        }
        string? name = InputDialog.Prompt(this, Tr("group_create_title"), Tr("group_create_prompt"), "",
            "OK", Tr("cancel"), Groups.MaxNameLength, Tr("group_name_counter"),
            compact: true, emojiPicker: true, emojiLabel: Tr("group_emoji_btn"));
        if (name is null)
        {
            return null;
        }
        GroupModel group;
        try
        {
            group = Groups.Create(CustomGroups, name);
        }
        catch (GroupError error)
        {
            DarkDialog.Show(this, GroupErrorMessage(error.Code, name), AppInfo.AppName,
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return null;
        }
        StoreGroups();
        Log(Tr("group_log_created", ("name", group.Name)));
        RefreshGroupsPanel();
        if (select)
        {
            SetGroup(group.Id);
        }
        return group;
    }

    /// <summary>Переименовывает выбранную пользовательскую группу.</summary>
    private void RenameCustomGroup()
    {
        var group = _customGroupId is not null ? Groups.Find(CustomGroups, _customGroupId) : null;
        if (group is null)
        {
            return;
        }
        string oldName = group.Name;
        string? name = InputDialog.Prompt(this, Tr("group_rename_title"), Tr("group_rename_prompt"), oldName,
            "OK", Tr("cancel"), Groups.MaxNameLength, Tr("group_name_counter"), compact: true);
        if (name is null)
        {
            return;
        }
        try
        {
            Groups.Rename(CustomGroups, group.Id, name);
        }
        catch (GroupError error)
        {
            DarkDialog.Show(this, GroupErrorMessage(error.Code, name), AppInfo.AppName,
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        StoreGroups();
        Log(Tr("group_log_renamed", ("old", oldName), ("new", name.Trim())));
        RefreshGroupsPanel();
        RequestFrame();
    }

    /// <summary>Удаляет выбранную группу после подтверждения; сами карты остаются.</summary>
    private void DeleteCustomGroup()
    {
        var group = _customGroupId is not null ? Groups.Find(CustomGroups, _customGroupId) : null;
        if (group is null)
        {
            return;
        }
        var answer = DarkDialog.Show(this, Tr("group_delete_text", ("name", group.Name)),
            Tr("group_delete_title"), MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2);
        if (answer != DialogResult.Yes)
        {
            return;
        }
        string name = group.Name;
        Groups.Delete(CustomGroups, group.Id);
        _customGroupId = null;
        _favoriteOnly = false;
        _page = 1;
        StoreGroups();
        Log(Tr("group_log_deleted", ("name", name)));
        RefreshGroupsPanel();
        RequestFrame(true);
    }

    /// <summary>Устанавливает точный состав групп для одной карты и сохраняет его.</summary>
    internal List<string> SetMapGroupsFor(string pid, IEnumerable<string> selectedIds)
    {
        if (!_state.Maps.TryGetValue(pid, out var map))
        {
            return new List<string>();
        }
        var names = Groups.SetMapGroups(CustomGroups, pid, selectedIds);
        StoreGroups();
        BumpRevision(pid);
        Log(Tr("group_log_maps_saved", ("name", MapDisplayTitle(pid)),
            ("groups", names.Count > 0 ? string.Join(", ", names) : Tr("group_none"))));
        RefreshGroupsPanel();
        RequestFrame();
        return names;
    }

    /// <summary>Открывает модальный диалог выбора групп для карты.</summary>
    internal void ShowMapGroupsFor(string pid)
    {
        if (!_state.Maps.ContainsKey(pid))
        {
            return;
        }
        using var form = new MapGroupsForm(this, pid);
        _groupForm = form;
        Log(Tr("log_groups_open", ("title", MapDisplayTitle(pid))));
        PrepareModal(form, "groups", 470, 410, rememberPosition: true);
        try
        {
            form.ShowDialog(this);
        }
        finally
        {
            _groupForm = null;
        }
    }

    // ============================== избранное ================================

    /// <summary>Переключает избранное у карты и обновляет связанные панели.</summary>
    internal void ToggleFavorite(string pid)
    {
        if (!_state.Maps.TryGetValue(pid, out var map))
        {
            return;
        }
        bool value = !map.Favorite;
        map.Favorite = value;
        BumpRevision(pid);
        TouchCache();
        Log(Tr(value ? "log_favorite_on" : "log_favorite_off", ("name", MapDisplayTitle(pid))));
        // Точечно: счётчики групп и подпись обновляются на месте, у карточки
        // меняется только звёздочка, обложка не пересоздаётся.
        UpdateCounts();
        if (_favoriteOnly)
        {
            // В фильтре "Избранное" карта появилась или исчезла - нужен новый набор строк.
            RequestFrame();
        }
        else
        {
            UpdateMapRow(pid);
        }
        RefreshDetailPanel();
        if (_detailWindows.TryGetValue(pid, out var window) && !window.IsDisposed)
        {
            window.RefreshFromMain();
        }
    }

    /// <summary>Пересобирает данные одной строки и просит список перерисовать только её.</summary>
    private void UpdateMapRow(string pid)
    {
        if (_mapView is null || _mapView.IsDisposed || !_state.Maps.TryGetValue(pid, out var map))
        {
            return;
        }
        int index = _currentRows.FindIndex(row => row.Id == pid);
        if (index < 0)
        {
            return;
        }
        _currentRows[index] = BuildRow(map);
        _mapView.SetRows(_currentRows, _selectedPid, false);
    }

    // ============================== имена карт ===============================

    /// <summary>Проверяет, является ли имя карты скайбоксом.</summary>
    internal static bool IsSkyboxName(string? name)
    {
        string low = (name ?? "").Trim().ToLowerInvariant();
        return low.Length > 0 && (low.Contains("skybox") || low.EndsWith("_sky") ||
                                  low.EndsWith("_3dsky") || low.EndsWith("3dsky"));
    }

    /// <summary>Играбельные имена карты в исходном порядке без дублей.</summary>
    internal List<string> NormalMapNames(MapInfo map)
    {
        var result = new List<string>();
        foreach (var value in map.MapNames)
        {
            string name = (value ?? "").Trim();
            if (name.Length > 0 && !IsSkyboxName(name) && !result.Contains(name))
            {
                result.Add(name);
            }
        }
        return result;
    }

    internal List<string> SkyboxNames(MapInfo map)
    {
        var result = new List<string>();
        foreach (var value in map.Skyboxes)
        {
            string name = (value ?? "").Trim();
            if (name.Length > 0 && !result.Contains(name))
            {
                result.Add(name);
            }
        }
        return result;
    }

    internal List<string> PrefabNames(MapInfo map)
    {
        var result = new List<string>();
        foreach (var value in map.Prefabs)
        {
            string name = (value ?? "").Trim();
            if (name.Length > 0 && !result.Contains(name))
            {
                result.Add(name);
            }
        }
        return result;
    }

    internal List<string> AllMapNames(MapInfo map)
    {
        return NormalMapNames(map).Concat(SkyboxNames(map)).Concat(PrefabNames(map)).ToList();
    }

    /// <summary>Секции имён для панели и окна подробностей: карты, skybox, prefabs.</summary>
    internal List<(string Key, List<string> Names)> NameSections(MapInfo map)
    {
        var sections = new List<(string Key, List<string> Names)>();
        bool bsp = string.Equals(Path.GetExtension(map.LocalPath ?? ""), ".bsp", StringComparison.OrdinalIgnoreCase) ||
                   map.LocalKind is "core-bsp" or "bsp-file";
        var pairs = new (string Key, List<string> Names)[]
        {
            (bsp ? "bsp_file_names_n" : "bsp_names_n", NormalMapNames(map)),
            ("skybox_names_n", SkyboxNames(map)),
            ("prefab_names_n", PrefabNames(map)),
        };
        foreach (var (key, names) in pairs)
        {
            if (names.Count > 0)
            {
                sections.Add((key, names));
            }
        }
        return sections;
    }

    /// <summary>Имя карты, выбранное для запуска: сохранённый выбор или основное имя.</summary>
    internal string SelectedMapName(string pid)
    {
        if (!_state.Maps.TryGetValue(pid, out var map))
        {
            return "";
        }
        var names = AllMapNames(map);
        if (_selectedMapNames.TryGetValue(pid, out var selected) && names.Contains(selected))
        {
            return selected;
        }
        string primary = (map.MapName ?? "").Trim();
        var normal = NormalMapNames(map);
        string chosen = names.Contains(primary) ? primary : (normal.Count > 0 ? normal[0] : (names.Count > 0 ? names[0] : ""));
        if (chosen.Length > 0)
        {
            _selectedMapNames[pid] = chosen;
        }
        return chosen;
    }

    /// <summary>Запоминает выбранное внутреннее имя карты и обновляет панели.</summary>
    internal void SelectMapName(string pid, string name)
    {
        if (!_state.Maps.TryGetValue(pid, out var map))
        {
            return;
        }
        name = (name ?? "").Trim();
        if (name.Length == 0 || !AllMapNames(map).Contains(name))
        {
            return;
        }
        if (_selectedMapNames.TryGetValue(pid, out var old) && old == name)
        {
            return;
        }
        _selectedMapNames[pid] = name;
        _detailDirty = true;
        Log(Tr("log_map_choice", ("name", name)));
        RefreshDetailPanel();
        if (_detailWindows.TryGetValue(pid, out var window) && !window.IsDisposed)
        {
            window.RefreshFromMain();
        }
    }

    // ============================== доступность запуска ======================

    internal (bool Ok, string Reason) LaunchAvailability(string pid)
    {
        if (!_state.Maps.TryGetValue(pid, out var map))
        {
            return (false, "");
        }
        if (_pending.Contains(pid) || _activePid == pid)
        {
            return (false, Tr("launch_reason_pending"));
        }
        if (!map.Installed)
        {
            return (false, Tr("launch_reason_not_installed"));
        }
        if (map.InfoBacked)
        {
            string localName = map.MapName ?? "";
            if (localName.Length == 0 || !CoreLib.IsValidMapName(localName))
            {
                return (false, Tr("launch_reason_no_name"));
            }
            if (!MapGames.IsKnown(map.Game))
            {
                return (false, Tr("launch_reason_game_missing", ("game", MapGames.Label(map.Game))));
            }
            var install = GameMapLibrary.FindInstall(map, _gameFolders);
            if (install is null)
            {
                return (false, Tr("launch_reason_game_missing", ("game", MapGames.Label(map.Game))));
            }
            string steam = CoreLib.FindSteamExe();
            if (string.IsNullOrEmpty(steam))
            {
                return (false, Tr("launch_reason_steam_missing"));
            }
            try
            {
                // Кнопка активна только если собирается допустимая команда Steam с -insecure до +map.
                GameMapLibrary.BuildLaunchCommand(install, map.Game, steam, localName);
            }
            catch (ArgumentException error)
            {
                return (false, error.Message.Contains("insecure", StringComparison.OrdinalIgnoreCase)
                    ? Tr("launch_reason_insecure")
                    : Tr("launch_reason_game_missing", ("game", MapGames.Label(map.Game))));
            }
            return (true, "");
        }
        if (!pid.All(char.IsDigit))
        {
            return (false, Tr("launch_reason_no_id"));
        }
        string name = SelectedMapName(pid);
        if (name.Length == 0 || map.MapSrc != "vpk" || !CoreLib.IsValidMapName(name))
        {
            return (false, Tr("launch_reason_no_name"));
        }
        if (string.IsNullOrEmpty(CoreLib.FindSteamExe()))
        {
            return (false, Tr("launch_reason_steam_missing"));
        }
        return (true, "");
    }

    internal bool CanDownload(string pid)
    {
        return AvailableDownloadSources(pid).Count > 0;
    }

    // Куда эта игра умеет устанавливать скачанные карты.
    private bool DownloadDestinationReady(MapInfo map)
    {
        if (map.Game is MapGames.Css or MapGames.Csgo)
        {
            return _gameFolders.Any(folder => folder.Game == map.Game);
        }
        return map.Game == MapGames.Cs2 && !string.IsNullOrWhiteSpace(_state.Config.WorkshopPath);
    }

    /// <summary>
    /// Запись каталога выбранного источника для карты. Для Steam годится и
    /// собственная запись карты, для Яндекс.Диска/веб-каталога - их каталоги.
    /// </summary>
    internal CloudEntry? CatalogEntryFor(MapInfo map, string source)
    {
        string code = NormalizeSource(source);
        if (code.Length == 0)
        {
            return null;
        }
        if (_state.SourceCatalogs.TryGetValue(code, out var catalog) &&
            catalog.TryGetValue(map.Id, out var entry) && entry is not null)
        {
            return entry;
        }
        if (NormalizeSource(map.Cloud?.Source) == code)
        {
            return map.Cloud;
        }
        return null;
    }

    // SteamCMD умеет скачивать любую публичную Workshop-карту CS2 по числовому ID,
    // даже если её нет в загруженных каталогах Яндекс.Диска или веб-каталога.
    private bool SteamCmdAvailable(MapInfo map)
    {
        return map.Game == MapGames.Cs2 && map.Id.Length > 0 && map.Id.All(char.IsDigit) &&
               DownloadDestinationReady(map);
    }

    /// <summary>Можно ли скачать/обновить карту из указанного источника.</summary>
    internal bool CanDownloadFrom(string pid, string source)
    {
        if (!_state.Maps.TryGetValue(pid, out var map) || IsBusy(pid))
        {
            return false;
        }
        string code = NormalizeSource(source);
        if (code == "steam")
        {
            return SteamCmdAvailable(map);
        }
        if (code is not ("yandex" or "web"))
        {
            return false;
        }
        return DownloadDestinationReady(map) && CatalogEntryFor(map, code) is not null;
    }

    /// <summary>Все доступные способы загрузки карты: steam, yandex, web.</summary>
    internal List<string> AvailableDownloadSources(string pid)
    {
        var result = new List<string>();
        if (!_state.Maps.ContainsKey(pid))
        {
            return result;
        }
        foreach (string code in new[] { "steam", "yandex", "web" })
        {
            if (CanDownloadFrom(pid, code))
            {
                result.Add(code);
            }
        }
        return result;
    }

    /// <summary>Готовая запись облака для выбранного пользователем источника загрузки.</summary>
    internal CloudEntry? BuildDownloadEntry(MapInfo map, string source)
    {
        string code = NormalizeSource(source);
        if (code == "steam")
        {
            var known = CatalogEntryFor(map, "steam");
            if (known is not null && NormalizeSource(known.Source) == "steam")
            {
                return known;
            }
            return new CloudEntry
            {
                Source = "steam",
                Game = map.Game.Length > 0 ? map.Game : MapGames.Cs2,
                Name = $"{map.Id}.zip",
                Title = map.Title,
                Modified = map.WsUpdated,
            };
        }
        return code is "yandex" or "web" ? CatalogEntryFor(map, code) : null;
    }

    /// <summary>Идёт ли для карты загрузка или обновление прямо сейчас.</summary>
    internal bool IsBusy(string pid) => _pending.Contains(pid) || _activePid == pid;

    // ============================== тексты для подробностей =================

    /// <summary>Сведения о размерах и датах: локальная копия, Steam, архив источника.</summary>
    internal List<string> DetailDataLines(MapInfo map, bool includeAdded = true)
    {
        var cloud = map.Cloud;
        long localSize = map.LocalSize;
        string location = MapFileLocation(map);
        string locationLine = $"{Tr("map_file")}: {(location.Length > 0 ? location : "?")}";
        if (map.InfoBacked)
        {
            string localOnly = $"{Tr("size_local")}: {(localSize > 0 ? CoreLib.Human(localSize) : "???")}  ·  " +
                               $"{Tr("local_ver")}: {CoreLib.Fdate(map.LocalTs, "???")}";
            // Игра уже показана отдельной строкой выше; внизу оставляем источник и путь.
            string sourceLine = $"{Tr("download_source")}: {DownloadSourceText(map)}";
            return new List<string> { localOnly, sourceLine, locationLine };
        }
        long steamSize = map.WsSize;
        long archiveSize = cloud?.Size ?? 0;
        string localLine = $"{Tr("size_local")}: {(localSize > 0 ? CoreLib.Human(localSize) : "???")}  ·  " +
                           $"{Tr("local_ver")}: {CoreLib.Fdate(map.LocalTs, "???")}";
        string steamLine = $"{Tr("size_ws")}: {(steamSize > 0 ? CoreLib.Human(steamSize) : "???")}  ·  " +
                           $"{Tr("ws_updated")}: {CoreLib.Fdate(map.WsUpdated, "???")}";
        if (includeAdded)
        {
            steamLine += $"  ·  {Tr("ws_added")}: {CoreLib.Fdate(map.WsCreated, "???")}";
        }
        string archiveLine = $"{Tr("size_cloud")}: {(archiveSize > 0 ? CoreLib.Human(archiveSize) : "???")}  ·  " +
                             $"{Tr("cloud_ver")}: {CoreLib.Fdate(cloud?.Modified, "???")}";
        // Сначала размеры и версии (диск, Steam, архив), затем расположение файла -
        // последней строкой данных прямо перед примечанием о состоянии.
        return new List<string> { localLine, steamLine, archiveLine, locationLine };
    }

    /// <summary>Полный путь к установленному файлу карты: VPK для CS2 или BSP/VPK для локальной карты.</summary>
    internal string MapFileLocation(MapInfo map)
    {
        if (!string.IsNullOrWhiteSpace(map.LocalPath))
        {
            string local = PathStandard.NormalizeExisting(map.LocalPath);
            if (File.Exists(local))
            {
                return local;
            }
            if (Directory.Exists(local))
            {
                if (!string.IsNullOrWhiteSpace(map.VpkName))
                {
                    string vpk = PathStandard.Normalize(Path.Combine(local, map.VpkName));
                    if (File.Exists(vpk))
                    {
                        return vpk;
                    }
                }
                return local;
            }
        }
        if (map.Id.Length > 0 && map.Id.All(char.IsDigit) && !string.IsNullOrWhiteSpace(_state.Config.WorkshopPath))
        {
            string folder = PathStandard.Normalize(Path.Combine(_state.Config.WorkshopPath, map.Id));
            return string.IsNullOrWhiteSpace(map.VpkName)
                ? folder
                : PathStandard.Normalize(Path.Combine(folder, map.VpkName));
        }
        return "";
    }

    /// <summary>Человеческое описание источника установленной копии.</summary>
    internal string DownloadSourceText(MapInfo map)
    {
        if (!map.Installed)
        {
            return Tr("download_source_pending");
        }
        string source = (map.DownloadSource ?? "").Trim().ToLowerInvariant();
        string key = source switch
        {
            "steam" => "download_source_steam",
            "yandex" => "download_source_yandex",
            "web" => "download_source_web",
            "game" => "download_source_game",
            "local" => "download_source_local",
            "installed" => "download_source_installed",
            _ => "download_source_unknown",
        };
        return Tr(key);
    }

    /// <summary>Поясняющая заметка о состоянии карты для панели и подробностей.</summary>
    internal string NoteFor(MapInfo map, string state)
    {
        var cloud = map.Cloud;
        // Ошибка записи niceslop_info важнее прочих заметок: метаданные могли не сохраниться.
        if (!string.IsNullOrEmpty(map.InfoError))
        {
            return map.InfoError;
        }
        if (!string.IsNullOrEmpty(map.Problem))
        {
            return map.Problem;
        }
        // Ошибки чтения файлов карты (занят, повреждён, нет прав) показываются в карточке.
        if (map.ScanErrors is { Count: > 0 })
        {
            return string.Join("\n", map.ScanErrors);
        }
        if (map.InfoBacked)
        {
            return "";
        }
        if (map.Installed && map.HasVpk && string.IsNullOrEmpty(map.MapName) && map.Prefabs.Count > 0)
        {
            return Tr("note_prefab_only");
        }
        if (state == "unverified")
        {
            return Tr("note_unverified");
        }
        if (cloud?.Modified is > 0 && map.WsUpdated is > 0 && cloud.Modified < map.WsUpdated)
        {
            return Tr("note_stale");
        }
        if (state == "update" && map.Installed && string.IsNullOrEmpty(map.LocalSrc))
        {
            return Tr("note_nover");
        }
        if ((map.WsUpdated is null or 0) && map.Installed)
        {
            return Tr("note_nosteam");
        }
        if (map.Installed && map.HasVpk && string.IsNullOrEmpty(map.MapName))
        {
            return Tr("note_nomapname");
        }
        if (cloud is null)
        {
            return Tr("note_nocloud");
        }
        return "";
    }

    // ============================== миниатюры ================================

    // Один кадр общего слайдшоу: 0 - обложка, 1 - кадр VPK, 2 - радар.
    private readonly record struct MediaFrame(int Kind, int Index);

    /// <summary>
    /// Откуда читать встроенные кадры и радар: папка Workshop или конкретный VPK-файл.
    /// Для BSP-карт встроенных материалов VPK нет.
    /// </summary>
    internal string EmbeddedMediaSource(MapInfo map)
    {
        if (map.LocalKind == "workshop" || (map.Id.Length > 0 && map.Id.All(char.IsDigit)))
        {
            if (string.IsNullOrWhiteSpace(_state.Config.WorkshopPath))
            {
                return "";
            }
            string folder = Path.Combine(_state.Config.WorkshopPath, map.Id);
            return Directory.Exists(folder) ? folder : "";
        }
        string path = map.LocalPath ?? "";
        return Path.GetExtension(path).Equals(".vpk", StringComparison.OrdinalIgnoreCase) && File.Exists(path) ? path : "";
    }

    // Список доступных изображений карты в постоянном порядке: обложка, кадры, радар.
    private List<MediaFrame> MediaFrames(string pid)
    {
        var frames = new List<MediaFrame>();
        var media = GetEmbeddedMedia(pid);
        bool hasIcon = media is not null && media.Icons.Count > 0;
        if (Storage.ExistingImagePath(_paths, pid) is not null || hasIcon)
        {
            frames.Add(new MediaFrame(0, 0));
        }
        if (media is not null)
        {
            for (int index = 0; index < media.Screenshots.Count; index++)
            {
                frames.Add(new MediaFrame(1, index));
            }
            for (int index = 0; index < media.Radars.Count; index++)
            {
                frames.Add(new MediaFrame(2, index));
            }
        }
        return frames;
    }

    // Кэш встроенных материалов с фоновой загрузкой. Папки игры только читаются.
    private LocalMapMedia? GetEmbeddedMedia(string pid)
    {
        if (_embeddedMedia.TryGetValue(pid, out var ready))
        {
            return ready.Count > 0 ? ready : null;
        }
        if (_mediaLoading.Contains(pid) || !_state.Maps.TryGetValue(pid, out var map))
        {
            return null;
        }
        string source = EmbeddedMediaSource(map);
        if (source.Length == 0)
        {
            _embeddedMedia[pid] = new LocalMapMedia();
            return null;
        }
        _mediaLoading.Add(pid);
        string preferred = map.MapName ?? "";
        _ = LoadEmbeddedMediaAsync(pid, source, preferred);
        return null;
    }

    private async Task LoadEmbeddedMediaAsync(string pid, string source, string preferred)
    {
        string basePak = Cs2BasePakPath();
        await _mediaGate.WaitAsync().ConfigureAwait(false);
        try
        {
            var loaded = await Task.Run(() =>
                LocalMapMedia.LoadForMapSource(source, preferred, basePak)).ConfigureAwait(false);
            PostToUi(() =>
            {
                _mediaLoading.Remove(pid);
                if (_closing || IsDisposed)
                {
                    return;
                }
                _embeddedMedia[pid] = loaded;
                if (loaded.Icons.Count > 0)
                {
                    InvalidateCoverCaches(pid);
                }
                if (loaded.HadErrors)
                {
                    LogWarn(Tr("log_local_media_error", ("pid", pid)));
                }
                // Медиа догрузилось в фоне: достаточно перерисовать видимые кадры
                // и обложку правой панели, не пересобирая строки и пагинацию.
                _mapView?.RefreshMediaFrame();
                RefreshDetailPanel();
            });
        }
        catch (Exception error)
        {
            PostToUi(() =>
            {
                _mediaLoading.Remove(pid);
                _embeddedMedia[pid] = new LocalMapMedia();
                LogWarn($"{Tr("log_local_media_error", ("pid", pid))}: {error.Message}");
            });
        }
        finally
        {
            _mediaGate.Release();
        }
    }

    /// <summary>Забывает медиа карты после обновления файлов, чтобы кадры и радар прочитались заново.</summary>
    private void InvalidateEmbeddedMedia(string pid)
    {
        // Эпоха делает недействительными уже запущенные фоновые отрисовки старых кадров.
        _mediaEpoch++;
        _embeddedMedia.Remove(pid);
        _mapIconCache.Remove(pid);
        ClearThumbnailCache(pid);
        foreach (var key in _mediaRenderCache.Keys.Where(item => item.StartsWith(pid + "|", StringComparison.Ordinal)).ToList())
        {
            _mediaRenderCache.Remove(key);
            if (_mediaRenderCost.Remove(key, out long cost))
            {
                _mediaRenderBytes = Math.Max(0, _mediaRenderBytes - cost);
            }
        }
    }

    internal string Cs2BasePakPath()
    {
        var cs2 = _gameFolders.FirstOrDefault(folder => folder.Game == MapGames.Cs2);
        if (cs2 is null)
        {
            return "";
        }
        var pak = Path.Combine(cs2.GameDir, "game", "csgo", "pak01_dir.vpk");
        return File.Exists(pak) ? pak : "";
    }

    // Иконка карты пришла из VPK позже обложки: убираем готовые обложки этой карты,
    // чтобы они перерисовались с наложенной иконкой.
    private void InvalidateCoverCaches(string pid)
    {
        _mediaEpoch++;
        _mapIconCache.Remove(pid);
        ClearThumbnailCache(pid);
        foreach (var key in _mediaRenderCache.Keys.Where(item => item.StartsWith(pid + "|", StringComparison.Ordinal)).ToList())
        {
            if (_mediaRenderCache.Remove(key, out var bitmap))
            {
                _mediaRenderBytes = Math.Max(0, _mediaRenderBytes - (long)bitmap.Width * bitmap.Height * 4);
            }
            _mediaRenderCost.Remove(key);
        }
    }

    private void ClearThumbnailCache(string pid)
    {
        foreach (var key in _thumbCache.Keys.Where(item => item.StartsWith(pid + "|", StringComparison.Ordinal)).ToList())
        {
            if (_thumbCache.TryGetValue(key, out var entry) && _thumbCache.Remove(key))
            {
                _thumbCacheBytes = Math.Max(0, _thumbCacheBytes - (long)entry.Image.Width * entry.Image.Height * 4);
            }
        }
    }

    /// <summary>
    /// Следующий такт общего слайдшоу списка, карточек и обложки правой панели.
    /// Окно "Подробнее" живёт своей жизнью: кадры в нём листаются только вручную.
    /// Такт лишь перерисовывает видимые медиа, не пересобирая строки, счётчики
    /// и кнопки страниц.
    /// </summary>
    private void AdvanceMediaShow()
    {
        if (_closing || IsDisposed)
        {
            return;
        }
        _mediaTick++;
        _mapView?.RefreshMediaFrame();
        RefreshDetailMedia();
    }

    /// <summary>Меняет только картинку обложки в правой панели, не трогая подписи и раскладку.</summary>
    private void RefreshDetailMedia()
    {
        if (_detailBody is null || _detailBody.IsDisposed || _viewMode != "list")
        {
            return;
        }
        var view = _detailView;
        if (view is null || view.Cover.IsDisposed || !_state.Maps.ContainsKey(view.Pid))
        {
            return;
        }
        var image = GetDisplayImage(view.Pid, DetailContentWidth, 220);
        if (!ReferenceEquals(view.Cover.Image, image))
        {
            view.Cover.Image = image;
        }
    }

    // Канонический размер растрового кэша: маленькие миниатюры списка точные,
    // остальные округляются вверх до шага 64 px с сохранением пропорций.
    internal static Size CanonicalRenderSize(int width, int height)
    {
        width = Math.Max(1, width);
        height = Math.Max(1, height);
        if (width <= 96 && height <= 96)
        {
            return new Size(width, height);
        }
        const int step = 64;
        int canonicalWidth = ((width + step - 1) / step) * step;
        int canonicalHeight = Math.Max(1, (int)Math.Round(height * (double)canonicalWidth / width));
        return new Size(canonicalWidth, canonicalHeight);
    }

    /// <summary>
    /// Текущее изображение карты для списка, карточек и правой панели. Если обложки нет или
    /// подошёл её такт, показываются встроенные кадры и радар. Декодирование и
    /// масштабирование идут в фоне, а UI тем временем показывает предыдущий кадр
    /// или заглушку: перетаскивание рамки и ротация не подвешивают интерфейс.
    /// </summary>
    internal Image? GetDisplayImage(string pid, int width, int height)
    {
        if (width <= 0 || height <= 0)
        {
            return null;
        }
        // Во время перетаскивания рамки размеры меняются на каждый пиксель.
        // Округляем запрос вверх до нескольких канонических размеров, чтобы
        // не декодировать и не держать в памяти сотни почти одинаковых растров.
        var canonical = CanonicalRenderSize(width, height);
        width = canonical.Width;
        height = canonical.Height;
        var frames = MediaFrames(pid);
        if (frames.Count == 0)
        {
            return null;
        }
        var frame = frames[_mediaTick % frames.Count];
        string key = $"{pid}|{frame.Kind}|{frame.Index}|{width}x{height}";
        if (_mediaRenderCache.TryGetValue(key, out var cached))
        {
            return cached;
        }
        // Пока новый кадр или размер готовится, показываем уже готовый кадр той
        // же карты и размера. Он слегка растянется на несколько пикселей, зато
        // перерисовка остаётся мгновенной.
        var fallback = FindRenderedFallback(pid, width, height) ?? FindAnyRenderedFallback(pid);
        // Во время активного перетаскивания рамки новые растры не запускаем:
        // рисуем уже готовый кадр этой карты, растянутый под текущий размер.
        if (_resizeRenderPending && Environment.TickCount64 - _lastResizeTick < ResizeSettleMs)
        {
            return fallback;
        }
        string? coverPath = null;
        LocalMapImage? data = null;
        Image? icon = null;
        if (frame.Kind == 0)
        {
            coverPath = Storage.ExistingImagePath(_paths, pid);
            icon = GetMapIconImage(pid);
            if (coverPath is null && icon is null)
            {
                return fallback;
            }
        }
        else
        {
            var media = _embeddedMedia.GetValueOrDefault(pid);
            data = frame.Kind == 1
                ? media?.Screenshots.ElementAtOrDefault(frame.Index)
                : media?.Radars.ElementAtOrDefault(frame.Index);
            if (data is null)
            {
                return fallback;
            }
        }
        int epoch = _mediaEpoch;
        string prepKey = $"{epoch}|{key}";
        if (_mediaPreparing.Add(prepKey))
        {
            ScheduleMediaRender(prepKey, frame, coverPath, data, icon, width, height, key, epoch);
        }
        return fallback;
    }

    // Иконка карты готовится один раз в фиксированном размере и затем
    // масштабируется при отрисовке обложки.
    private Image? GetMapIconImage(string pid)
    {
        if (_mapIconCache.TryGetValue(pid, out var cached))
        {
            return cached;
        }
        var media = GetEmbeddedMedia(pid);
        if (media is null || media.Icons.Count == 0)
        {
            return null;
        }
        var icon = MapIconRenderer.Decode(media.Icons[0], 128);
        if (icon is not null)
        {
            _mapIconCache[pid] = icon;
        }
        return icon;
    }

    // Любой готовый растер той же карты и размера - временная замена до прихода нового.
    private Bitmap? FindRenderedFallback(string pid, int width, int height)
    {
        string prefix = pid + "|";
        string suffix = $"|{width}x{height}";
        foreach (var pair in _mediaRenderCache)
        {
            if (pair.Key.StartsWith(prefix, StringComparison.Ordinal) &&
                pair.Key.EndsWith(suffix, StringComparison.Ordinal) && pair.Value is not null)
            {
                return pair.Value;
            }
        }
        return null;
    }

    // Запасной кадр той же карты другого канонического размера - только на время resize.
    private Bitmap? FindAnyRenderedFallback(string pid)
    {
        string prefix = pid + "|";
        foreach (var pair in _mediaRenderCache)
        {
            if (pair.Key.StartsWith(prefix, StringComparison.Ordinal) && pair.Value is not null)
            {
                return pair.Value;
            }
        }
        return null;
    }

    /// <summary>Ставит отрисовку одного кадра в ограниченную очередь фоновых задач.</summary>
    private void ScheduleMediaRender(string prepKey, MediaFrame frame, string? coverPath, LocalMapImage? data,
        Image? icon, int width, int height, string key, int epoch)
    {
        _ = Task.Run(async () =>
        {
            Bitmap? bitmap = null;
            try
            {
                await _renderGate.WaitAsync().ConfigureAwait(false);
                try
                {
                    if (epoch == Volatile.Read(ref _mediaEpoch))
                    {
                        bitmap = frame.Kind == 0
                            ? RenderCoverBitmap(coverPath, icon, width, height)
                            : RenderEmbeddedBitmap(data!, width, height);
                    }
                }
                finally
                {
                    _renderGate.Release();
                }
            }
            catch (Exception)
            {
                bitmap?.Dispose();
                bitmap = null;
            }
            Bitmap? ready = bitmap;
            PostToUi(() =>
            {
                _mediaPreparing.Remove(prepKey);
                if (ready is null)
                {
                    return;
                }
                if (epoch != _mediaEpoch || _closing || IsDisposed)
                {
                    ready.Dispose();
                    return;
                }
                StoreRenderedMedia(key, ready, width, height);
                _mapView?.RefreshMediaFrame();
                if (_detailView is not null && _detailView.Pid == key[..Math.Max(0, key.IndexOf('|'))])
                {
                    RefreshDetailMedia();
                }
            });
        });
    }

    // Кладёт готовый растр в кэш, соблюдая бюджет памяти; старые ссылки отпускает GC.
    private void StoreRenderedMedia(string key, Bitmap bitmap, int width, int height)
    {
        long cost = (long)width * height * 4;
        if (_mediaRenderCache.Count > 480 || _mediaRenderBytes + cost > MediaRenderBudgetBytes)
        {
            _mediaRenderCache.Clear();
            _mediaRenderCost.Clear();
            _mediaRenderBytes = 0;
        }
        _mediaRenderCache[key] = bitmap;
        _mediaRenderCost[key] = cost;
        _mediaRenderBytes += cost;
    }

    // Вписывает встроенный кадр или радар в канонический размер на тёмном/светлом фоне.
    private static Bitmap RenderEmbeddedBitmap(LocalMapImage data, int width, int height)
    {
        using var stream = new MemoryStream(data.Data, writable: false);
        using var source = Image.FromStream(stream, useEmbeddedColorManagement: false, validateImageData: true);
        var bitmap = new Bitmap(width, height, PixelFormat.Format32bppPArgb);
        try
        {
            using var graphics = Graphics.FromImage(bitmap);
            graphics.Clear(data.Kind == LocalMediaKind.Radar && data.UseLightBackdrop
                ? Color.FromArgb(221, 229, 235)
                : Theme.Field);
            graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
            graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
            graphics.CompositingQuality = CompositingQuality.HighQuality;
            float scale = Math.Min(width / (float)source.Width, height / (float)source.Height);
            float drawW = source.Width * scale;
            float drawH = source.Height * scale;
            graphics.DrawImage(source, new RectangleF((width - drawW) / 2f, (height - drawH) / 2f, drawW, drawH));
            return bitmap;
        }
        catch (Exception)
        {
            bitmap.Dispose();
            throw;
        }
    }

    // Рисует обложку из кэша профиля или иконку карты, а поверх непустой обложки -
    // маленькую иконку карты в левом верхнем углу.
    private static Bitmap RenderCoverBitmap(string? path, Image? icon, int width, int height)
    {
        var bitmap = new Bitmap(width, height, PixelFormat.Format32bppPArgb);
        try
        {
            using var graphics = Graphics.FromImage(bitmap);
            graphics.Clear(Theme.Field);
            graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
            graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
            graphics.CompositingQuality = CompositingQuality.HighQuality;
            if (!string.IsNullOrWhiteSpace(path))
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete);
                using var source = Image.FromStream(stream);
                float scale = Math.Max(width / (float)source.Width, height / (float)source.Height);
                float sourceW = width / scale;
                float sourceH = height / scale;
                float sourceX = (source.Width - sourceW) / 2f;
                float sourceY = (source.Height - sourceH) / 2f;
                graphics.DrawImage(source, new Rectangle(0, 0, width, height),
                    new RectangleF(sourceX, sourceY, sourceW, sourceH), GraphicsUnit.Pixel);
            }
            if (icon is not null)
            {
                if (!string.IsNullOrWhiteSpace(path))
                {
                    MapIconRenderer.DrawOverlay(graphics, icon, width, height);
                }
                else
                {
                    MapIconRenderer.DrawCentered(graphics, icon, width, height);
                }
            }
            return bitmap;
        }
        catch (Exception)
        {
            bitmap.Dispose();
            throw;
        }
    }

    /// <summary>Возвращает обложку карты, вписанную в заданный размер (обрезка по центру).</summary>
    internal Image? GetThumbnail(string pid, int width, int height)
    {
        if (width <= 0 || height <= 0)
        {
            return null;
        }
        var canonical = CanonicalRenderSize(width, height);
        width = canonical.Width;
        height = canonical.Height;
        string? path = Storage.ExistingImagePath(_paths, pid);
        var icon = GetMapIconImage(pid);
        if (path is null && icon is null)
        {
            return null;
        }
        long mtime = 0;
        if (path is not null)
        {
            try
            {
                mtime = File.GetLastWriteTimeUtc(path).Ticks;
            }
            catch
            {
                return null;
            }
        }
        string key = $"{pid}|{width}x{height}|{(icon is null ? 0 : 1)}";
        if (_thumbCache.TryGetValue(key, out var cached) && cached.Mtime == mtime && cached.Image is not null)
        {
            return cached.Image;
        }
        try
        {
            var bitmap = RenderCoverBitmap(path, icon, width, height);
            long cost = (long)width * height * 4;
            if (_thumbCache.Count > 320 || _thumbCacheBytes + cost > ThumbCacheBudgetBytes)
            {
                // Не освобождаем принудительно: эти же растры могут показывать
                // правая панель, карточки и галерея подробностей. Ссылки уходят
                // сборщику мусора, а занятые изображения освободятся после смены кадра.
                _thumbCache.Clear();
                _thumbCacheBytes = 0;
            }
            _thumbCache[key] = (bitmap, mtime);
            _thumbCacheBytes += cost;
            return bitmap;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Сбрасывает кэш миниатюр карты после загрузки нового превью.</summary>
    private void InvalidateThumbnails(string pid)
    {
        InvalidateEmbeddedMedia(pid);
        string prefix = pid + "|";
        foreach (var key in _thumbCache.Keys.Where(item => item.StartsWith(prefix, StringComparison.Ordinal)).ToList())
        {
            var image = _thumbCache[key].Image;
            // Не вызываем Dispose: ту же обложку может показывать окно подробностей.
            // После удаления из кэша ссылку освободит сборщик мусора.
            _thumbCacheBytes = Math.Max(0, _thumbCacheBytes - (long)image.Width * image.Height * 4);
            _thumbCache.Remove(key);
        }
    }

    // ============================== правая панель карты =====================

    private const int DetailContentWidth = 391;

    /// <summary>
    /// Обновляет правую панель выбранной карты. Панель строится один раз;
    /// при смене избранного, статуса или ревизии меняются только подписи и
    /// доступность кнопок, а обложка не пересоздаётся.
    /// </summary>
    private void RefreshDetailPanel()
    {
        if (_detailBody is null || _detailBody.IsDisposed || _viewMode != "list")
        {
            return;
        }
        MapInfo? map = _selectedPid.Length > 0 && _state.Maps.TryGetValue(_selectedPid, out var found) ? found : null;
        if (map is null)
        {
            if (_detailView is not null)
            {
                ClearDetailView();
            }
            _detailDirty = false;
            _detailPidShown = "";
            return;
        }
        EnsureDetailView();
        if (_detailView is null)
        {
            return;
        }
        UpdateDetailView(_detailView, map);
        _detailDirty = false;
        _detailSig = $"{map.Id}|{_rev.GetValueOrDefault(map.Id)}|{_lang}";
        _detailPidShown = _selectedPid;
    }

    /// <summary>Полностью очищает правую панель (например, когда карт нет).</summary>
    private void ClearDetailView()
    {
        _detailView = null;
        _detailSig = "";
        if (_detailBody is null || _detailBody.IsDisposed)
        {
            return;
        }
        _detailBody.SuspendLayout();
        foreach (Control control in _detailBody.Controls.Cast<Control>().ToList())
        {
            _detailBody.Controls.Remove(control);
            control.Dispose();
        }
        _detailBody.ResumeLayout();
        if (_detailScroll is not null && !_detailScroll.IsDisposed)
        {
            _detailScroll.RefreshLayout();
        }
    }

    /// <summary>Создаёт подпись правой панели с тёмным фоном; высота задаётся при обновлении.</summary>
    private static Label MakeDetailLabel(Font font, Color color)
    {
        return new Label
        {
            Text = "",
            AutoSize = false,
            Width = DetailContentWidth,
            Height = font.Height + 4,
            ForeColor = color,
            BackColor = Theme.Head,
            Font = font,
            UseMnemonic = false,
        };
    }

    /// <summary>Вычисляет высоту перенесённого текста подписи для ширины панели.</summary>
    private static int DetailLabelHeight(string text, Font font, int width)
    {
        // Длинные пути и имена без пробелов переносятся посимвольно: высота считается по перенесённому тексту.
        string wrapped = TextWrap.WrapForWidth(text, font, width);
        var measured = TextRenderer.MeasureText(string.IsNullOrEmpty(wrapped) ? " " : wrapped, font,
            new Size(width, int.MaxValue), TextFormatFlags.WordBreak | TextFormatFlags.NoPadding |
                                          TextFormatFlags.TextBoxControl);
        return Math.Max(font.Height + 2, measured.Height + 4);
    }

    /// <summary>Обновляет текст, цвет, шрифт и высоту подписи, если они изменились.</summary>
    private static void SetDetailLabel(Label label, string text, Color color, Font font, int width)
    {
        string wrapped = TextWrap.WrapForWidth(text, font, width);
        bool changed = false;
        if (label.Text != wrapped)
        {
            label.Text = wrapped;
            changed = true;
        }
        if (label.ForeColor != color)
        {
            label.ForeColor = color;
            changed = true;
        }
        if (!ReferenceEquals(label.Font, font))
        {
            label.Font = font;
            changed = true;
        }
        int height = DetailLabelHeight(text, font, width);
        if (label.Height != height)
        {
            label.Height = height;
            changed = true;
        }
        if (changed)
        {
            label.Invalidate();
        }
    }

    /// <summary>Показывает или скрывает необязательную подпись (занятость, выбранное имя, заметка).</summary>
    private static void SetOptionalDetailLabel(Label label, string text, Color color, Font font, int width, bool visible)
    {
        if (label.Visible != visible)
        {
            label.Visible = visible;
        }
        if (visible)
        {
            SetDetailLabel(label, text, color, font, width);
        }
    }

    /// <summary>Строит элементы правой панели один раз для текущего экземпляра интерфейса.</summary>
    private void EnsureDetailView()
    {
        if (_detailView is not null && _detailView.Title is not null && !_detailView.Title.IsDisposed)
        {
            return;
        }
        const int width = DetailContentWidth;
        _detailBody.SuspendLayout();
        var view = new DetailView();
        void Add(Control control, int top, int left = 14, int right = 14, int bottom = 0)
        {
            control.Width = width;
            control.Margin = new Padding(left, top, right, bottom);
            _detailBody.Controls.Add(control);
        }

        view.Title = MakeDetailLabel(Theme.Heading, Theme.Text);
        Add(view.Title, 12);

        var cover = new PictureBox
        {
            Height = 220,
            BackColor = Theme.Field,
            SizeMode = PictureBoxSizeMode.StretchImage,
            Margin = new Padding(0),
        };
        // Выбранная карта получает акцентную рамку вокруг обложки.
        cover.Paint += (_, args) =>
        {
            using var pen = new Pen(Theme.Accent, 2f);
            args.Graphics.DrawRectangle(pen, 1, 1, cover.Width - 3, cover.Height - 3);
        };
        view.Cover = cover;
        Add(cover, 6);

        // Метки режима, состояния и ID в одной строке.
        view.Chips = new Panel { Height = 26, BackColor = Theme.Head, Margin = new Padding(0) };
        view.ModeBadge = new Label
        {
            AutoSize = true,
            ForeColor = Theme.Ink,
            Font = Theme.Chip,
            Padding = new Padding(8, 2, 8, 2),
            Location = new Point(0, 1),
            UseMnemonic = false,
        };
        view.StatusBadge = new Label
        {
            AutoSize = true,
            ForeColor = Theme.Ink,
            Font = Theme.Chip,
            Padding = new Padding(8, 2, 8, 2),
            Location = new Point(0, 1),
            UseMnemonic = false,
        };
        view.IdLabel = new Label
        {
            AutoSize = false,
            Size = new Size(120, 24),
            TextAlign = ContentAlignment.MiddleRight,
            ForeColor = Theme.Sub,
            BackColor = Theme.Head,
            Font = Theme.Mono,
            Location = new Point(width - 120, 1),
            UseMnemonic = false,
        };
        view.Chips.Controls.AddRange(new Control[] { view.ModeBadge, view.StatusBadge, view.IdLabel });
        Add(view.Chips, 8);

        view.Busy = MakeDetailLabel(Theme.Chip, Theme.Upd);
        view.Busy.Visible = false;
        Add(view.Busy, 3);

        view.Author = MakeDetailLabel(Theme.Body, Theme.Sub);
        Add(view.Author, 6);

        view.SelectedName = MakeDetailLabel(Theme.MonoBold, Theme.Accent);
        view.SelectedName.Visible = false;
        Add(view.SelectedName, 6);

        view.Launch = new FlatButton("", FlatButtonKind.Accent)
        {
            AutoSize = false,
            Height = 44,
            Font = Theme.Launch,
            TextAlign = ContentAlignment.MiddleCenter,
            Margin = new Padding(0),
        };
        view.Launch.Click += (_, _) =>
        {
            if (_detailView is not null)
            {
                LaunchGame(_detailView.Pid);
            }
        };
        Add(view.Launch, 6);

        view.LaunchReason = MakeDetailLabel(Theme.Body, Theme.Upd);
        view.LaunchReason.Visible = false;
        Add(view.LaunchReason, 2);

        // Сетка из двух колонок: скачать/обновить, сведения, избранное,
        // группы, папка, Workshop, подробности и удаление.
        view.Actions = new TableLayoutPanel
        {
            ColumnCount = 2,
            RowCount = 4,
            Height = 144,
            BackColor = Theme.Head,
            Margin = new Padding(0),
            Padding = new Padding(0),
        };
        view.Actions.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
        view.Actions.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50f));
        for (int row = 0; row < 4; row++)
        {
            view.Actions.RowStyles.Add(new RowStyle(SizeType.Percent, 25f));
        }
        FlatButton ActionButton(bool accent, bool danger, Action click)
        {
            var button = new FlatButton("", accent ? FlatButtonKind.Accent : (danger ? FlatButtonKind.Danger : FlatButtonKind.Normal))
            {
                AutoSize = false,
                Dock = DockStyle.Fill,
                Height = 30,
                TextAlign = ContentAlignment.MiddleCenter,
                Margin = new Padding(2),
            };
            button.Click += (_, _) => click();
            return button;
        }
        view.Download = ActionButton(true, false, () => { if (_detailView is not null) QueueOne(_detailView.Pid); });
        view.Refresh = ActionButton(false, false, () =>
        {
            if (_detailView is null)
            {
                return;
            }
            if (_state.Maps.TryGetValue(_detailView.Pid, out var detailMap) && detailMap.InfoBacked)
            {
                ScanGameMaps();
            }
            else
            {
                RefreshMapMeta(_detailView.Pid);
            }
        });
        view.Favorite = ActionButton(false, false, () => { if (_detailView is not null) ToggleFavorite(_detailView.Pid); });
        view.Groups = ActionButton(false, false, () => { if (_detailView is not null) ShowMapGroupsFor(_detailView.Pid); });
        view.OpenFolder = ActionButton(false, false, () => { if (_detailView is not null) OpenFolder(_detailView.Pid); });
        view.Workshop = ActionButton(false, false, () => { if (_detailView is not null) OpenWorkshop(_detailView.Pid); });
        view.Details = ActionButton(false, false, () => { if (_detailView is not null) ShowMapDetails(_detailView.Pid); });
        view.Delete = ActionButton(false, true, () => { if (_detailView is not null) DeleteOne(_detailView.Pid); });
        var buttons = new[]
        {
            view.Download, view.Refresh, view.Favorite, view.Groups,
            view.OpenFolder, view.Workshop, view.Details, view.Delete,
        };
        for (int index = 0; index < buttons.Length; index++)
        {
            view.Actions.Controls.Add(buttons[index], index % 2, index / 2);
        }
        Add(view.Actions, 6, 12, 12, 0);
        view.Actions.Width = width;

        // Контейнер имён карты (секции и строки выбора) пересобирается только
        // при изменении состава имён, а не при каждом обновлении карточки.
        view.Names = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoSize = false,
            BackColor = Theme.Head,
            Margin = new Padding(0),
            Padding = new Padding(0),
            Width = width,
            Height = 1,
        };
        Add(view.Names, 0);

        view.DataLines = new Label[4];
        for (int index = 0; index < view.DataLines.Length; index++)
        {
            view.DataLines[index] = MakeDetailLabel(Theme.Small, Theme.Sub);
            Add(view.DataLines[index], 3);
        }
        view.Note = MakeDetailLabel(Theme.Small, Theme.Upd);
        view.Note.Visible = false;
        Add(view.Note, 3, 14, 14, 10);

        view.Spacer = new Panel { Height = 10, BackColor = Theme.Head, Margin = new Padding(0) };
        Add(view.Spacer, 0);

        _detailView = view;
        _detailBody.ResumeLayout(true);
    }

    /// <summary>Обновляет данные выбранной карты в уже созданных элементах правой панели.</summary>
    private void UpdateDetailView(DetailView view, MapInfo map)
    {
        const int width = DetailContentWidth;
        string pid = map.Id;
        bool pidChanged = view.Pid != pid;
        view.Pid = pid;

        string title = MapTitleOf(map);
        SetDetailLabel(view.Title, title, Theme.Text, Theme.Heading, width);

        // Обложку перерисовываем только если это другая карта или изменилось
        // само изображение (тот же кэшированный Bitmap повторно не назначаем).
        var image = GetDisplayImage(pid, width, 220);
        if (!ReferenceEquals(view.Cover.Image, image))
        {
            view.Cover.Image = image;
        }

        string state = CoreLib.StatusOf(map, _state.Config.SizeMatchPercent, _state.Config.SizeMatchMinBytes);
        string modeKey = CoreLib.IsMode(map.Mode) ? map.Mode : "OTHER";
        string modeText = ModeText(modeKey);
        if (view.ModeBadge.Text != modeText)
        {
            view.ModeBadge.Text = modeText;
        }
        if (view.ModeBadge.BackColor != Theme.ModeColor(modeKey))
        {
            view.ModeBadge.BackColor = Theme.ModeColor(modeKey);
        }
        view.ModeBadge.Location = new Point(0, 1);
        string statusText = StatusText(state);
        if (view.StatusBadge.Text != statusText)
        {
            view.StatusBadge.Text = statusText;
        }
        if (view.StatusBadge.BackColor != Theme.StatusColor(state))
        {
            view.StatusBadge.BackColor = Theme.StatusColor(state);
        }
        view.StatusBadge.Location = new Point(view.ModeBadge.PreferredWidth + 8, 1);
        string idText = $"ID {pid}";
        bool showId = ShowMapId(map);
        if (view.IdLabel.Visible != showId)
        {
            view.IdLabel.Visible = showId;
        }
        if (showId && view.IdLabel.Text != idText)
        {
            view.IdLabel.Text = idText;
        }

        bool busy = _pending.Contains(pid) || _activePid == pid;
        SetOptionalDetailLabel(view.Busy, Tr("downloading"), Theme.Upd, Theme.Chip, width, busy);

        string authorText = map.InfoBacked
            ? $"{Tr("game")}: {MapGames.Label(map.Game)}"
            : $"{Tr("author")}: {(string.IsNullOrEmpty(map.Author) ? "…" : map.Author)}";
        if (!map.InfoBacked)
        {
            var coauthors = map.Coauthors.Where(name => !string.IsNullOrWhiteSpace(name)).ToList();
            if (coauthors.Count > 0)
            {
                authorText += $"\n{Tr("coauthors")}: {string.Join(", ", coauthors)}";
            }
        }
        SetDetailLabel(view.Author, authorText, Theme.Sub, Theme.Body, width);

        string selectedName = SelectedMapName(pid);
        SetOptionalDetailLabel(view.SelectedName, Tr("launch_selected", ("name", selectedName)), Theme.Accent,
            Theme.MonoBold, width, selectedName.Length > 0);

        var (available, launchReason) = LaunchAvailability(pid);
        if (view.Launch.Enabled != available)
        {
            view.Launch.Enabled = available;
        }
        string launchText = Tr("launch_game");
        if (view.Launch.Text != launchText)
        {
            view.Launch.Text = launchText;
        }
        SetOptionalDetailLabel(view.LaunchReason, launchReason, Theme.Upd, Theme.Body, width, launchReason.Length > 0);

        bool installed = map.Installed;
        bool canDownload = CanDownload(pid);
        view.Download.SetText(state == "missing" ? Tr("download") : Tr("update"));
        SetButtonEnabled(view.Download, canDownload);
        view.Refresh.SetText(Tr("refresh_one_meta"));
        view.Favorite.SetText(Tr(map.Favorite ? "favorite_remove" : "favorite_add"));
        view.Groups.SetText(Tr("groups_for_map_btn"));
        view.OpenFolder.SetText(Tr("open_folder"));
        SetButtonEnabled(view.OpenFolder, installed);
        view.Workshop.SetText(Tr("workshop"));
        SetButtonEnabled(view.Workshop, pid.All(char.IsDigit));
        view.Details.SetText(Tr("details"));
        view.Delete.SetText(Tr("delete"));
        SetButtonEnabled(view.Delete, installed && !map.Builtin);

        UpdateDetailNames(view, map, pid, selectedName, width);

        var lines = DetailDataLines(map, includeAdded: false);
        for (int index = 0; index < view.DataLines.Length; index++)
        {
            var label = view.DataLines[index];
            bool visible = index < lines.Count;
            if (label.Visible != visible)
            {
                label.Visible = visible;
            }
            if (visible)
            {
                SetDetailLabel(label, lines[index], Theme.Sub, Theme.Small, width);
            }
        }
        string note = NoteFor(map, state);
        SetOptionalDetailLabel(view.Note, note, Theme.Upd, Theme.Small, width, note.Length > 0);
        if (note.Length > 0)
        {
            // Нижний внутренний отступ: последняя строка предупреждения не должна обрезаться.
            view.Note.Height = DetailLabelHeight(note, Theme.Small, width) + 8;
        }

        _detailBody.PerformLayout();
        if (pidChanged)
        {
            _detailScroll.ScrollToTop();
        }
        else
        {
            _detailScroll.RefreshLayout();
        }
    }

    /// <summary>Меняет доступность кнопки только при реальном изменении состояния.</summary>
    private static void SetButtonEnabled(Control button, bool enabled)
    {
        if (button.Enabled != enabled)
        {
            button.Enabled = enabled;
        }
    }

    /// <summary>Пересобирает контейнер имён карты только если изменился его состав или выбранное имя.</summary>
    private void UpdateDetailNames(DetailView view, MapInfo map, string pid, string selectedName, int width)
    {
        var sections = NameSections(map);
        string signature = $"{pid}|{selectedName}|{_lang}|" +
                           string.Join("|", sections.Select(section => section.Key + ":" + string.Join(",", section.Names)));
        if (view.NamesSig == signature)
        {
            return;
        }
        view.NamesSig = signature;
        view.Names.SuspendLayout();
        foreach (Control control in view.Names.Controls.Cast<Control>().ToList())
        {
            view.Names.Controls.Remove(control);
            control.Dispose();
        }
        int total = 0;
        void Add(Control control, int top)
        {
            control.Width = width;
            control.Margin = new Padding(0, top, 0, 0);
            view.Names.Controls.Add(control);
            total += top + control.Height + control.Margin.Bottom;
        }
        if (sections.Count == 0)
        {
            var unknown = MakeDetailLabel(Theme.Body, Theme.Sub);
            SetDetailLabel(unknown, Tr("map_name_unknown"), Theme.Sub, Theme.Body, width);
            unknown.Margin = new Padding(0, 4, 0, 0);
            Add(unknown, 4);
        }
        else
        {
            var headerFont = new Font("Segoe UI", 8.25f, FontStyle.Bold, GraphicsUnit.Point);
            foreach (var (key, names) in sections)
            {
                var header = MakeDetailLabel(headerFont, Theme.Accent);
                SetDetailLabel(header, Tr(key, ("n", names.Count)), Theme.Accent, headerFont, width);
                Add(header, 10);
                foreach (var name in names)
                {
                    bool current = name == selectedName;
                    var button = new FlatButton((current ? "● " : "○ ") + name, FlatButtonKind.Item)
                    {
                        AutoSize = false,
                        Height = 27,
                        TextAlign = ContentAlignment.MiddleLeft,
                        Margin = new Padding(0),
                    };
                    button.SetSelected(current);
                    string chosen = name;
                    button.Click += (_, _) => SelectMapName(pid, chosen);
                    Add(button, 2);
                }
            }
        }
        view.Names.Height = Math.Max(1, total);
        view.Names.ResumeLayout(true);
    }
}
