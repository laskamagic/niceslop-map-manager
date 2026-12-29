using System.Reflection;
using System.Net.Http;
using System.Text.Json.Nodes;
using NiceSlop.Core;
using CoreLib = NiceSlop.Core.Core;

namespace NiceSlop.UI;

/// <summary>
/// Главное окно NiceSlop: map manager. Здесь собраны панели интерфейса, а работа с
/// файлами, сетью и загрузками разнесена по partial-файлам этого же класса.
/// </summary>
public sealed partial class MainForm : Form
{
    // ------------------------------- состояние приложения --------------------
    private readonly RuntimePaths _paths;
    private AppState _state = new();
    private readonly HttpClient _http;
    private SteamGate _gate = null!;
    private Task<BootstrapData>? _bootstrapTask;
    private bool _initialized;
    private Label? _loadingLabel;
    private readonly DownloadQueue _queue = new();
    private readonly List<LogEntry> _logs = new();
    private readonly Dictionary<string, int> _rev = new();
    private readonly HashSet<string> _infoBackedIds = new(StringComparer.Ordinal);
    private List<GameMapFolder> _gameFolders = new();
    private readonly Dictionary<string, string> _selectedMapNames = new(StringComparer.Ordinal);
    private readonly HashSet<string> _pending = new(StringComparer.Ordinal);
    private readonly HashSet<string> _busyMeta = new(StringComparer.Ordinal);
    private readonly HashSet<string> _peopleInflight = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _imgInflight = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (Image Image, long Mtime)> _thumbCache = new();
    private long _thumbCacheBytes;
    private readonly Dictionary<string, Image> _mapIconCache = new(StringComparer.Ordinal);
    // Медиа для всех представлений: обложка, встроенные кадры и радар в фоне читаются один раз.
    private readonly Dictionary<string, LocalMapMedia> _embeddedMedia = new(StringComparer.Ordinal);
    private readonly HashSet<string> _mediaLoading = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Bitmap> _mediaRenderCache = new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> _mediaRenderCost = new(StringComparer.Ordinal);
    private long _mediaRenderBytes;
    // Фоновые задачи отрисовки кадров: ключ включает эпоху сброса кэша.
    private readonly HashSet<string> _mediaPreparing = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _renderGate = new(2, 2);
    private int _mediaEpoch;
    // Пока пользователь тянет рамку, новые растры не готовятся: показываем
    // масштабированный кэш, а финальный размер отрисуем после паузы.
    private long _lastResizeTick;
    private bool _resizeRenderPending;
    private const int ResizeSettleMs = 180;
    // Пределы кэшей растров: при превышении старые ссылки отпускаются сборщику мусора.
    private const long ThumbCacheBudgetBytes = 48L * 1024 * 1024;
    private const long MediaRenderBudgetBytes = 48L * 1024 * 1024;
    private readonly SemaphoreSlim _mediaGate = new(2, 2);
    private int _mediaTick;
    private readonly SemaphoreSlim _saveGate = new(1, 1);
    private readonly Dictionary<string, MapDetailsForm> _detailWindows = new(StringComparer.Ordinal);
    private SnowOverlayForm? _snowOverlay;

    private Dictionary<string, LanguageInfo> _languages = new();
    private List<string> _languageMessages = new();
    private DocumentSyncReport? _docsReport;
    private string _lang = "ru";
    private string _viewMode = "list";
    private string _modeFilter = "ALL";
    private bool _favoriteOnly;
    private string? _customGroupId;
    private string? _sourceFilter;
    private string _selectedPid = "";
    private string _searchQuery = "";
    private string _localRoot = "";
    private string _cloudSource = "yandex";
    private int _page = 1;
    private int _pageCount = 1;
    private List<MapInfo> _filteredRows = new();
    private List<MapRow> _currentRows = new();
    private List<string> _detectedPaths = new();
    private readonly List<long> _scanDurations = new();
    private int _scanDone;
    private int _scanTotal;
    private string? _activePid;
    private int _batchCurrent;
    private int _batchTotal;
    private int _cloudGen;
    // Независимое состояние каждого подключённого источника: загрузка, ошибка,
    // URL успешно прочитанного каталога. Раньше состояние было одно на все поля.
    private readonly HashSet<string> _catalogLoading = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _catalogErrors = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _catalogLoadedUrls = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _catalogGeneration = new(StringComparer.Ordinal);
    private int _scanGen;
    private int _gameScanGen;
    private int _pathsGen;
    private CancellationTokenSource? _scanCts;
    private CancellationTokenSource? _gameScanCts;
    private bool _steamUpdateWaiting;
    private bool _steamUpdateRunning;
    private int _steamOk;
    private int _steamFailed;
    private bool _migrationStarted;
    private bool _started;
    private bool _closing;
    private bool _suppressUi;
    private int _pauseShown = -1;
    private Icon? _appIcon;
    private Image? _aboutImage;
    private readonly string _appTitle;

    // ------------------------------- окна и диалоги -------------------------
    private SettingsForm? _settingsForm;
    private HelpForm? _helpForm;
    private LogForm? _logForm;
    private WebHelpForm? _webHelpForm;
    private QueueForm? _queueForm;
    private (string Yandex, string Web, string Collection)? _settingsOpenUrls;
    private MapGroupsForm? _groupForm;

    // ------------------------------- элементы интерфейса --------------------
    private Panel _topBar = null!;
    private Panel _mainArea = null!;
    private Panel _groupsOuter = null!;
    private Panel _groupsPanel = null!;
    private DarkScrollPanel _groupsHost = null!;
    private FlowLayoutPanel _groupsFlow = null!;
    private Panel _detailOuter = null!;
    private Panel _detailPanel = null!;
    private DarkScrollPanel _detailScroll = null!;
    private FlowLayoutPanel _detailBody = null!;
    private Panel _pageBar = null!;
    private Panel _bottomBar = null!;
    private MapView _mapView = null!;
    private DarkComboBox _modeCombo = null!;
    private DarkComboBox _viewCombo = null!;
    private SearchBox _searchBox = null!;
    private FlatButton _queueButton = null!;
    private Label _countLabel = null!;
    private string _countsText = "";
    private Label _statusLabel = null!;
    private FlowLayoutPanel _pageControls = null!;
    // Постоянные кнопки пагинации: создаются один раз и только меняют подписи,
    // активное состояние и видимость. Раньше они пересоздавались при каждом
    // обновлении кадров, из-за чего номера страниц мигали.
    private FlatButton? _pagePrevButton;
    private FlatButton? _pageNextButton;
    private readonly List<FlatButton> _pageNumberButtons = new();
    private Label? _pageInfoLabel;
    private System.Windows.Forms.Timer _searchTimer = null!;
    private System.Windows.Forms.Timer _saveTimer = null!;
    private System.Windows.Forms.Timer _clockTimer = null!;
    private System.Windows.Forms.Timer _mediaTimer = null!;
    private System.Windows.Forms.Timer? _prewarmTimer;
    private bool _refreshingGroups;
    private bool _refreshingPage;
    private string _detailSig = "";
    private bool _detailDirty = true;
    private string _detailPidShown = "";
    private bool _rowsDirty = true;
    private bool _countsDirty = true;
    private bool _resetScroll = true;
    private bool _frameScheduled;
    private bool _cfgDirty;
    private bool _cacheDirty;
    private bool _saving;
    private bool _restoreMaximized;

    // ------------------------------- открытые свойства для диалогов ---------
    internal RuntimePaths Paths => _paths;
    internal AppConfig Cfg => _state.Config;
    internal Dictionary<string, MapInfo> Maps => _state.Maps;
    internal Dictionary<string, CloudEntry> Cloud => _state.Cloud;
    internal List<GroupModel> CustomGroups => _state.Config.CustomGroups;
    internal DownloadQueue Queue => _queue;
    internal string Lang => _lang;
    internal string LogHistoryText => string.Join(Environment.NewLine, _logs.Select(entry => entry.Text));
    internal IReadOnlyList<LogEntry> LogEntries => _logs;
    internal Icon? AppIcon => _appIcon;
    internal bool IsShuttingDown => _closing;
    internal SteamGate Gate => _gate;
    internal IReadOnlyList<string> KnownPaths => _detectedPaths;
    internal IReadOnlyList<string> SearchPaths => CoreLib.ActiveSearchPaths(
        _state.Config.SearchPaths, _detectedPaths, _state.Config.ExcludedSearchPaths);
    internal string LocalRoot => _localRoot;
    internal int RevisionOf(string pid) => _rev.GetValueOrDefault(pid);
    internal bool HasSavedWindow(string kind) => _state.Config.WindowPositions.TryGetValue(kind, out var position) && position.Length >= 2;

    public MainForm()
    {
        _appTitle = AppInfo.DisplayTitle;
        _paths = RuntimePaths.Discover();
        // Показываем тёмное окно сразу. Тяжёлое чтение документов, индекса, языков
        // и истории журнала идёт в фоне; интерфейс строится после него.
        _http = Networking.CreateHttpClient();
        _state = new AppState { Config = Storage.LoadConfigOnly(_paths) };
        Theme.Apply(_state.Config.Theme);
        _appIcon = LoadIconResource();
        Text = _appTitle;
        BackColor = Theme.Bg;
        ForeColor = Theme.Text;
        Font = Theme.Body;
        DoubleBuffered = true;
        AutoScaleMode = AutoScaleMode.Dpi;
        // Минимальная ширина рассчитана так, чтобы все элементы шапки
        // помещались целиком и не перекрывались даже без паузы Steam.
        MinimumSize = new Size(1200, 680);
        Icon = _appIcon;
        KeyPreview = true;

        // Начальный размер повторяет прежний: до 1280x840, но не больше экрана.
        var area = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1920, 1080);
        int initialW = Math.Max(1040, Math.Min(1280, area.Width - 60));
        int initialH = Math.Max(680, Math.Min(840, area.Height - 110));
        ClientSize = new Size(initialW, initialH);
        StartPosition = FormStartPosition.CenterScreen;
        Theme.EnableDarkTitleBar(this);
        // Положение и размер главного окна берём из настроек, если они уже сохранялись.
        RestoreMainWindowBounds();

        // Пока данные читаются в фоне, окно остаётся тёмным: без белых панелей,
        // пустых списков и системных полей. Подпись нейтральная, без перевода.
        _loadingLabel = new Label
        {
            Dock = DockStyle.Fill,
            Text = "NICESLOP: MAP MANAGER\n…",
            TextAlign = ContentAlignment.MiddleCenter,
            BackColor = Theme.Bg,
            ForeColor = Theme.Sub,
            Font = new Font("Segoe UI", 12f, FontStyle.Regular, GraphicsUnit.Point),
            UseMnemonic = false,
        };
        Controls.Add(_loadingLabel);

        // Таймер поиска выполняет фильтрацию с небольшой задержкой, чтобы не
        // перестраивать список на каждый введённый символ.
        _searchTimer = new System.Windows.Forms.Timer { Interval = 240 };
        _searchTimer.Tick += (_, _) =>
        {
            _searchTimer.Stop();
            ApplySearch();
        };

        // Таймер сохранения объединяет частые изменения в одну запись на диск.
        _saveTimer = new System.Windows.Forms.Timer { Interval = 700 };
        _saveTimer.Tick += (_, _) =>
        {
            _saveTimer.Stop();
            _ = SaveSnapshotAsync();
        };

        // Часы обновляют подсказку о паузе Steam и подпись состояния.
        _clockTimer = new System.Windows.Forms.Timer { Interval = 250 };
        _clockTimer.Tick += (_, _) =>
        {
            UpdatePauseLabel();
            PumpResizeRender();
        };
        // Медиа-слайдшоу списка и карточек: каждое изображение держится 6 секунд.
        _mediaTimer = new System.Windows.Forms.Timer { Interval = MediaRotationIntervalMs };
        _mediaTimer.Tick += (_, _) => AdvanceMediaShow();
        Resize += (_, _) =>
        {
            _lastResizeTick = Environment.TickCount64;
            _resizeRenderPending = true;
        };

        // Загрузка стартует до показа окна и не занимает UI-поток.
        _bootstrapTask = Task.Run(LoadBootstrapData);
        Shown += async (_, _) => await InitializeAsync();
        Move += (_, _) => PositionSnowOverlay();
        Resize += (_, _) => PositionSnowOverlay();
        VisibleChanged += (_, _) => PositionSnowOverlay();
        FormClosing += OnFormClosing;
    }

    /// <summary>Данные, прочитанные из профиля в фоновом потоке до построения интерфейса.</summary>
    private sealed record BootstrapData(
        DocumentSyncReport Docs,
        Dictionary<string, LanguageInfo> Languages,
        List<string> LanguageMessages,
        AppState State,
        List<LogEntry> Logs);

    /// <summary>Тяжёлое чтение профиля, языков, документов и истории журнала вне UI-потока.</summary>
    private BootstrapData LoadBootstrapData()
    {
        var docs = Storage.SyncDocuments(_paths);
        Languages.EnsureLanguageFiles(_paths.Languages);
        var loaded = Languages.LoadLanguages(_paths.Languages);
        var state = Storage.LoadState(_paths);
        state.Config = AppConfig.Normalize(state.Config);
        var logs = LogBook.LoadHistory(_paths)
            .Select(line => new LogEntry(line, LogClassifier.Classify(line)))
            .ToList();
        return new BootstrapData(docs, loaded.Registry, loaded.Messages, state, logs);
    }

    /// <summary>Применяет загруженные данные и строит тёмный интерфейс уже после показа окна.</summary>
    private async Task InitializeAsync()
    {
        if (_initialized || _bootstrapTask is null)
        {
            return;
        }
        try
        {
            var data = await _bootstrapTask;
            if (_closing || IsDisposed)
            {
                return;
            }
            _docsReport = data.Docs;
            _languages = data.Languages;
            _languageMessages = data.LanguageMessages;
            Languages.SetActiveRegistry(_languages);
            _state = data.State;
            _state.Config = AppConfig.Normalize(_state.Config);
            Theme.Apply(_state.Config.Theme);
            BackColor = Theme.Bg;
            ForeColor = Theme.Text;
            Theme.RefreshTitleBar(this);
            _lang = _languages.ContainsKey(_state.Config.Language) ? _state.Config.Language : "ru";
            _state.Config.Language = _lang;
            _modeFilter = CoreLib.Modes.Contains(_state.Config.ModeFilter) ? _state.Config.ModeFilter : "ALL";
            _viewMode = _state.Config.ViewMode is "grid" ? "grid" : "list";
            _localRoot = Storage.NormalizeRoot(_state.LocalRoot);
            _state.LocalRoot = _localRoot;
            // Каталоги всех ранее загруженных источников: карты из них должны быть
            // видны при выборе соответствующего источника даже после перезапуска.
            AttachStoredSourceCatalogs();
            _gate = new SteamGate(
                _state.Config.SteamPageGapSeconds,
                _state.Config.SteamApiGapSeconds,
                _state.Config.PreviewGapSeconds);
            // История из файла хранит только текст: уровень события уже определён в фоне.
            _logs.AddRange(data.Logs);

            // При первом запуске без настроек источник по умолчанию - Яндекс.Диск,
            // но если в кэше уже есть облачные записи, подсказка в настройках
            // показывает фактический источник последней загрузки.
            var firstCloud = _state.Cloud.Values.FirstOrDefault();
            if (firstCloud is not null && firstCloud.Source is "yandex" or "web" or "steam")
            {
                _cloudSource = firstCloud.Source;
            }

            if (_restoreMaximized)
            {
                _restoreMaximized = false;
                WindowState = FormWindowState.Maximized;
            }
            SuspendLayout();
            try
            {
                // BuildUi сам освобождает подпись загрузки и старые элементы.
                BuildUi();
            }
            finally
            {
                ResumeLayout(true);
            }
            _loadingLabel = null;
            UpdateSnowOverlay();
            _initialized = true;
            _clockTimer.Start();
            _mediaTimer.Start();
            Startup();
            // Скрытый журнал готовим после первой отрисовки окна, чтобы не
            // задерживать появление интерфейса и не провоцировать белые области.
            SchedulePrewarmLogWindow();
        }
        catch (Exception error)
        {
            if (!_closing && !IsDisposed)
            {
                if (_loadingLabel is not null && !_loadingLabel.IsDisposed)
                {
                    _loadingLabel.Text = "NiceSlop: map manager\n" + error.Message;
                }
                else
                {
                    DarkDialog.Show(this, error.Message, AppInfo.AppName, MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            }
        }
    }

    // ============================== вспомогательные методы ==================

    // Пауза показа одного кадра в общем слайдшоу (миллисекунды).
    private const int MediaRotationIntervalMs = 6000;

    /// <summary>Перевод строки интерфейса с подстановкой именованных аргументов.</summary>
    internal string Tr(string key, params (string Key, object? Value)[] args)
    {
        return Languages.Tr(_lang, key, args);
    }

    /// <summary>Перевод строки без аргументов.</summary>
    internal string Tr(string key) => Languages.Tr(_lang, key);

    /// <summary>Локализованная подпись режима игры (ALL/ZE/ZM/MG_COOP/SURF/KZ_BHOP/OTHER).</summary>
    internal string ModeText(string key) => Languages.ModeLabel(_lang, key);

    /// <summary>Локализованная подпись вида списка (list/grid) из таблицы переводов.</summary>
    internal string ViewLabel(string mode)
    {
        foreach (var code in new[] { _lang, "en", "ru" })
        {
            if (!_languages.TryGetValue(code, out var info))
            {
                continue;
            }
            if (info.Strings["views"] is JsonObject views && views[mode] is JsonValue value &&
                value.TryGetValue<string>(out var text))
            {
                return text;
            }
        }
        return mode;
    }

    internal string LanguageName(string code)
    {
        if (_languages.TryGetValue(code, out var info) && !string.IsNullOrEmpty(info.Name))
        {
            return info.Name;
        }
        return _languages.TryGetValue("ru", out var ru) ? ru.Name : "Russian";
    }

    internal List<string> LanguageNames()
    {
        return _languages.Values.Select(info => string.IsNullOrEmpty(info.Name) ? info.Code : info.Name).ToList();
    }

    internal string? LanguageCodeForName(string name)
    {
        foreach (var (code, info) in _languages)
        {
            if (string.Equals(info.Name, name, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(code, name, StringComparison.OrdinalIgnoreCase))
            {
                return code;
            }
        }
        return null;
    }

    /// <summary>Загружает иконку окна из встроенного ресурса.</summary>
    private static Icon? LoadIconResource()
    {
        try
        {
            using var stream = Assembly.GetExecutingAssembly()
                .GetManifestResourceStream("NiceSlop.icon.ico");
            return stream is null ? null : new Icon(stream);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Возвращает картинку для вкладки "О программе".</summary>
    internal Image? GetAboutImage()
    {
        if (_aboutImage is not null)
        {
            return _aboutImage;
        }
        try
        {
            using var stream = Assembly.GetExecutingAssembly()
                .GetManifestResourceStream("NiceSlop.icon.png");
            if (stream is null)
            {
                return null;
            }
            using var source = Image.FromStream(stream);
            _aboutImage = new Bitmap(source);
        }
        catch
        {
            _aboutImage = null;
        }
        return _aboutImage;
    }

    /// <summary>Заносит строку в журнал, файл и открытое окно журнала с указанием уровня события.</summary>
    internal void Log(string message, LogLevel level = LogLevel.Info)
    {
        string line = $"[{DateTime.Now:HH:mm:ss}] {message}";
        var entry = new LogEntry(line, level);
        _logs.Add(entry);
        if (_logs.Count > 3500)
        {
            _logs.RemoveRange(0, _logs.Count - 3500);
        }
        try
        {
            LogBook.AppendLine(LogBook.LogPath(_paths), line);
        }
        catch
        {
            // Ошибка записи журнала не должна ломать основное действие.
        }
        _logForm?.Append(entry);
    }

    /// <summary>Записывает предупреждение (в журнале подсвечивается оранжевым).</summary>
    internal void LogWarn(string message) => Log(message, LogLevel.Warn);

    /// <summary>Записывает ошибку (в журнале подсвечивается красным).</summary>
    internal void LogError(string message) => Log(message, LogLevel.Error);

    /// <summary>Безопасно добавляет запись журнала из фонового потока.</summary>
    private void PostLog(string message, LogLevel level = LogLevel.Info)
    {
        if (_closing || IsDisposed)
        {
            return;
        }
        try
        {
            BeginInvoke(new Action(() => Log(message, level)));
        }
        catch
        {
            // Окно уже закрывается: запись в журнал не критична.
        }
    }

    /// <summary>Показывает сообщение в строке состояния внизу окна.</summary>
    internal void SetStatus(string text)
    {
        if (IsDisposed || _statusLabel is null || _statusLabel.IsDisposed)
        {
            return;
        }
        _statusLabel.Text = text;
    }

    /// <summary>Задаёт подпись состояния при открытии окна настроек.</summary>
    internal void SetStatusSafe(string text) => SetStatus(text);

    /// <summary>Планирует сохранение настроек и кэшей с задержкой.</summary>
    private void ScheduleSave(int delayMs = 700)
    {
        if (_closing || IsDisposed)
        {
            return;
        }
        _saveTimer.Stop();
        _saveTimer.Interval = Math.Max(30, delayMs);
        _saveTimer.Start();
    }

    internal void MarkConfigDirty()
    {
        _cfgDirty = true;
        ScheduleSave();
    }

    private void TouchCache()
    {
        _cacheDirty = true;
        ScheduleSave();
    }

    /// <summary>Планирует перестройку строк и панели выбранной карты.</summary>
    private void RequestFrame(bool resetScroll = false)
    {
        if (_closing || IsDisposed)
        {
            return;
        }
        if (resetScroll)
        {
            _resetScroll = true;
        }
        _rowsDirty = true;
        _countsDirty = true;
        _detailDirty = true;
        if (_frameScheduled)
        {
            return;
        }
        _frameScheduled = true;
        try
        {
            BeginInvoke(new Action(() =>
            {
                _frameScheduled = false;
                if (!_closing && !IsDisposed)
                {
                    CommitFrame();
                }
            }));
        }
        catch
        {
            _frameScheduled = false;
        }
    }

    /// <summary>Выполняет отложенные обновления списка, счётчиков и панели карты.</summary>
    private void CommitFrame()
    {
        if (_closing || IsDisposed)
        {
            return;
        }
        if (_rowsDirty)
        {
            _rowsDirty = false;
            RebuildRows(_resetScroll);
            _resetScroll = false;
        }
        if (_countsDirty)
        {
            _countsDirty = false;
            UpdateCounts();
        }
        if (_detailDirty)
        {
            RefreshDetailPanel();
        }
        RefreshOpenDetailWindows();
    }

    /// <summary>Увеличивает номер ревизии карты, чтобы обновить её строку и панель.</summary>
    private void BumpRevision(string pid)
    {
        _rev[pid] = _rev.GetValueOrDefault(pid) + 1;
        _detailDirty = true;
    }

    /// <summary>Включает видимость боковых панелей в зависимости от вида списка.</summary>
    private void ApplyViewLayout()
    {
        bool list = _viewMode == "list";
        if (_groupsOuter is not null)
        {
            _groupsOuter.Visible = list;
        }
        if (_detailOuter is not null)
        {
            _detailOuter.Visible = list;
        }
    }

    // ============================== построение интерфейса ===================

    /// <summary>
    /// Полностью перестраивает элементы главного окна. Вызывается при запуске
    /// и при смене языка, чтобы все подписи сразу получили новый перевод.
    /// </summary>
    private void BuildUi()
    {
        _suppressUi = true;
        SuspendLayout();
        // Удаляем прежние элементы, но не трогаем открытые дочерние окна:
        // при смене языка они закрываются отдельно, перед перестройкой.
        foreach (Control control in Controls.Cast<Control>().ToList())
        {
            Controls.Remove(control);
            control.Dispose();
        }
        _detailWindows.Clear();
        ResetGroupPanelCache();
        _pagePrevButton = null;
        _pageNextButton = null;
        _pageInfoLabel = null;
        _pageNumberButtons.Clear();
        _detailSig = "";
        _detailDirty = true;
        _detailPidShown = "";
        _frameScheduled = false;

        // ------------------------------- верхняя панель ----------------------
        _topBar = new Panel
        {
            Dock = DockStyle.Top,
            Height = 56,
            BackColor = Theme.Head,
            Padding = new Padding(14, 13, 14, 13),
        };
        var flow = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            BackColor = Theme.Head,
            AutoScroll = false,
            Padding = new Padding(0),
            Margin = new Padding(0),
        };
        void StyleToolbarButton(FlatButton button, int rightMargin)
        {
            var measured = TextRenderer.MeasureText(button.Text, button.Font);
            button.AutoSize = false;
            button.MinimumSize = Size.Empty;
            button.Padding = new Padding(0);
            button.TextAlign = ContentAlignment.MiddleCenter;
            button.Height = 30;
            button.Width = Math.Max(72, measured.Width + 24);
            button.Margin = new Padding(0, 0, rightMargin, 0);
        }

        var modeLabel = Theme.Label(Tr("mode"), bg: Theme.Head);
        modeLabel.Margin = new Padding(0, 8, 0, 0);
        flow.Controls.Add(modeLabel);

        _modeCombo = new DarkComboBox
        {
            Width = 118,
            Height = 30,
            Margin = new Padding(6, 0, 10, 0),
            AccessibleName = Tr("mode"),
        };
        foreach (var key in CoreLib.Modes)
        {
            _modeCombo.Items.Add(ModeText(key));
        }
        _modeCombo.SelectedIndex = Math.Max(0, Array.IndexOf(CoreLib.Modes, _modeFilter));
        _modeCombo.SelectedIndexChanged += (_, _) =>
        {
            if (_suppressUi || _modeCombo.SelectedIndex < 0)
            {
                return;
            }
            string chosen = CoreLib.Modes[Math.Min(_modeCombo.SelectedIndex, CoreLib.Modes.Length - 1)];
            if (chosen != _modeFilter)
            {
                _modeFilter = chosen;
                _state.Config.ModeFilter = chosen;
                MarkConfigDirty();
                Log(Tr("log_mode", ("mode", ModeText(chosen))));
                _page = 1;
                RequestFrame(true);
            }
        };
        flow.Controls.Add(_modeCombo);

        var searchLabel = Theme.Label(Tr("search"), bg: Theme.Head);
        searchLabel.Margin = new Padding(0, 8, 0, 0);
        flow.Controls.Add(searchLabel);

        _searchBox = new SearchBox(_searchQuery, Tr("search_placeholder"))
        {
            Width = 240,
            Height = 30,
            Margin = new Padding(6, 0, 8, 0),
            AccessibleName = Tr("search"),
        };
        _searchBox.TextChanged += (_, _) =>
        {
            if (_suppressUi)
            {
                return;
            }
            _searchTimer.Stop();
            _searchTimer.Start();
        };
        _searchBox.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Escape)
            {
                _searchBox.Text = "";
                _searchTimer.Stop();
                ApplySearch();
                e.Handled = true;
                e.SuppressKeyPress = true;
            }
            else if (e.KeyCode == Keys.Enter)
            {
                _searchTimer.Stop();
                ApplySearch();
                e.Handled = true;
                e.SuppressKeyPress = true;
            }
        };
        flow.Controls.Add(_searchBox);

        var settingsButton = new FlatButton(Tr("settings_btn"), FlatButtonKind.Accent)
        {
            Margin = new Padding(3, 0, 3, 0),
        };
        StyleToolbarButton(settingsButton, 3);
        settingsButton.Click += (_, _) => ShowSettings();
        flow.Controls.Add(settingsButton);

        var helpButton = new FlatButton(Tr("help_btn"));
        StyleToolbarButton(helpButton, 3);
        helpButton.Click += (_, _) => ShowHelp();
        flow.Controls.Add(helpButton);

        var logButton = new FlatButton(Tr("log_btn"));
        StyleToolbarButton(logButton, 3);
        logButton.Click += (_, _) => ShowLog();
        flow.Controls.Add(logButton);

        _queueButton = new FlatButton(QueueButtonText());
        StyleToolbarButton(_queueButton, 10);
        _queueButton.Click += (_, _) => ShowDownloadQueue();
        flow.Controls.Add(_queueButton);

        var viewLabel = Theme.Label(Tr("view"), bg: Theme.Head);
        viewLabel.Margin = new Padding(0, 8, 0, 0);
        flow.Controls.Add(viewLabel);

        _viewCombo = new DarkComboBox
        {
            Width = 136,
            Height = 30,
            Margin = new Padding(6, 0, 0, 0),
            AccessibleName = Tr("view"),
        };
        _viewCombo.Items.Add(ViewLabel("list"));
        _viewCombo.Items.Add(ViewLabel("grid"));
        _viewCombo.SelectedIndex = _viewMode == "grid" ? 1 : 0;
        _viewCombo.SelectedIndexChanged += (_, _) =>
        {
            if (_suppressUi || _viewCombo.SelectedIndex < 0)
            {
                return;
            }
            SetViewMode(_viewCombo.SelectedIndex == 1 ? "grid" : "list");
        };
        flow.Controls.Add(_viewCombo);

        // Подпись паузы Steam больше не живёт в верхней панели: она выводится
        // в нижней строке сразу после "на диске: …" и не перекрывает "Вид:".
        _topBar.Controls.Add(flow);
        var topGradient = new GradientStrip(3);

        // ------------------------------- основная область --------------------
        _mainArea = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = Theme.Bg,
            Padding = new Padding(10, 8, 6, 0),
        };

        _mapView = new MapView
        {
            Dock = DockStyle.Fill,
            ThumbnailProvider = GetDisplayImage,
            BrandText = "NICESLOP: MAP MANAGER",
            NoPreviewText = Tr("no_preview"),
            DetailsText = Tr("details"),
            AccessibleName = Tr("a11y_map_list"),
        };
        _mapView.SelectionChanged += SelectPid;
        _mapView.DetailsRequested += pid => ShowMapDetails(pid);
        _mapView.FavoriteToggled += ToggleFavorite;

        // Группы слева: внешняя панель задаёт отступ, внутренняя рисует рамку.
        _groupsOuter = new Panel
        {
            Dock = DockStyle.Left,
            // Ширина чуть больше прежней, чтобы названия источников
            // ("Коллекция Steam (N)") помещались в кнопках целиком.
            Width = 220,
            BackColor = Theme.Bg,
            Padding = new Padding(0, 0, 8, 0),
        };
        _groupsPanel = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = Theme.Head,
            Padding = new Padding(10, 12, 10, 12),
        };
        _groupsFlow = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            BackColor = Theme.Head,
            Padding = new Padding(0),
            Margin = new Padding(0),
        };
        _groupsFlow.Resize += (_, _) => ResizeGroupControls();
        // Список групп прокручивается собственной тёмной полосой, как и
        // остальные области окна: белой системной полосы у него больше нет.
        _groupsHost = new DarkScrollPanel(_groupsFlow) { Dock = DockStyle.Fill, BackColor = Theme.Head };
        _groupsPanel.Controls.Add(_groupsHost);
        _groupsOuter.Controls.Add(_groupsPanel);

        // Панель выбранной карты справа: прокручиваемая область с карточкой.
        _detailOuter = new Panel
        {
            Dock = DockStyle.Right,
            Width = 444,
            BackColor = Theme.Bg,
            Padding = new Padding(8, 0, 0, 0),
        };
        _detailPanel = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = Theme.Head,
        };
        _detailBody = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            BackColor = Theme.Head,
            Location = new Point(0, 0),
            Padding = new Padding(0),
            Margin = new Padding(0),
        };
        _detailScroll = new DarkScrollPanel(_detailBody) { Dock = DockStyle.Fill, BackColor = Theme.Head };
        _detailPanel.Controls.Add(_detailScroll);
        _detailOuter.Controls.Add(_detailPanel);

        // Порядок добавления: заполняющий список первым, затем боковые панели.
        // Докинг обрабатывает элементы с конца, поэтому панели получают место,
        // а список заполняет оставшуюся середину.
        _mainArea.Controls.Add(_mapView);
        _mainArea.Controls.Add(_groupsOuter);
        _mainArea.Controls.Add(_detailOuter);

        // ------------------------------- нижняя строка страниц ----------------
        _pageBar = new Panel
        {
            Dock = DockStyle.Bottom,
            Height = 36,
            BackColor = Theme.Bg,
        };
        _countLabel = Theme.Label("", sub: true, bg: Theme.Bg, size: 9f);
        _countLabel.AutoSize = false;
        _countLabel.AutoEllipsis = true;
        _countLabel.Location = new Point(16, 5);
        _countLabel.Size = new Size(520, 26);
        _countLabel.TextAlign = ContentAlignment.MiddleLeft;
        _pageBar.Controls.Add(_countLabel);
        _pageControls = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            BackColor = Theme.Bg,
            Padding = new Padding(0),
            Margin = new Padding(0),
            Anchor = AnchorStyles.Top | AnchorStyles.Right,
        };
        _pageBar.Controls.Add(_pageControls);
        _pageBar.Resize += (_, _) => PositionPageControls();

        // ------------------------------- строка состояния ---------------------
        _bottomBar = new Panel
        {
            Dock = DockStyle.Bottom,
            Height = 36,
            BackColor = Theme.Head,
        };
        var bottomGradient = new GradientStrip(2) { Dock = DockStyle.Top };
        _statusLabel = Theme.Label(Tr("ready"), sub: true, bg: Theme.Head, size: 9f);
        _statusLabel.AutoSize = false;
        _statusLabel.Dock = DockStyle.Fill;
        _statusLabel.TextAlign = ContentAlignment.MiddleLeft;
        _statusLabel.Padding = new Padding(16, 0, 16, 0);
        _bottomBar.Controls.Add(_statusLabel);
        _bottomBar.Controls.Add(bottomGradient);

        // Докинг WinForms обрабатывает элементы с конца коллекции. Поэтому
        // сначала добавляем заполняющую область и нижние панели, а верхние
        // панели - последними: тогда они резервируют своё место и не перекрываются.
        Controls.Add(_mainArea);
        Controls.Add(_pageBar);
        Controls.Add(_bottomBar);
        Controls.Add(topGradient);
        Controls.Add(_topBar);

        // Применяем текущий вид, группы и немедленно показываем список.
        _mapView.SetMode(_viewMode == "grid" ? MapView.MapViewMode.Grid : MapView.MapViewMode.List);
        ApplyViewLayout();
        _suppressUi = false;
        ResumeLayout(true);
        RefreshGroupsPanel();
        UpdateQueueButton();
        CommitFrame();
    }

    // ============================== поиск и вид ==============================

    /// <summary>Применяет введённый поисковый запрос к списку карт.</summary>
    private void ApplySearch()
    {
        if (_searchBox is null || _searchBox.IsDisposed)
        {
            return;
        }
        string query = _searchBox.Text.Trim();
        if (query == _searchQuery)
        {
            return;
        }
        _searchQuery = query;
        _page = 1;
        if (query.Length > 0)
        {
            Log(Tr("log_search", ("query", query)));
        }
        else
        {
            Log(Tr("log_search_cleared"));
        }
        RequestFrame(true);
    }

    /// <summary>Меняет вид списка (список или карточки) и запоминает выбор.</summary>
    internal void SetViewMode(string mode)
    {
        if (mode is not ("list" or "grid") || mode == _viewMode)
        {
            return;
        }
        _viewMode = mode;
        _state.Config.ViewMode = mode;
        MarkConfigDirty();
        Log(Tr("log_view", ("view", ViewLabel(mode))));
        if (_viewCombo is not null && _viewCombo.SelectedIndex != (mode == "grid" ? 1 : 0))
        {
            _suppressUi = true;
            _viewCombo.SelectedIndex = mode == "grid" ? 1 : 0;
            _suppressUi = false;
        }
        if (_mapView is not null)
        {
            _mapView.SetMode(mode == "grid" ? MapView.MapViewMode.Grid : MapView.MapViewMode.List);
        }
        ApplyViewLayout();
        _detailDirty = true;
        RequestFrame(true);
    }

    /// <summary>
    /// Обновляет подпись паузы Steam в нижней строке состояния. Текст паузы
    /// дописывается сразу после "на диске: …", а не выводится поверх "Вид:".
    /// </summary>
    private void UpdatePauseLabel()
    {
        if (_closing || _countLabel is null || _countLabel.IsDisposed)
        {
            return;
        }
        int left = _gate.PauseLeft();
        if (left == _pauseShown)
        {
            return;
        }
        _pauseShown = left;
        ComposeCountsLabel();
    }

    /// <summary>
    /// После окончания перетаскивания рамки перерисовывает видимые кадры в новом
    /// каноническом размере. Во время самой мышиной resize-серии тяжёлая
    /// отрисовка не запускается, поэтому интерфейс остаётся отзывчивым.
    /// </summary>
    private void PumpResizeRender()
    {
        if (!_resizeRenderPending || _closing || IsDisposed)
        {
            return;
        }
        if (Environment.TickCount64 - _lastResizeTick < ResizeSettleMs)
        {
            return;
        }
        _resizeRenderPending = false;
        _mapView?.RefreshMediaFrame();
        RefreshDetailMedia();
    }

    /// <summary>Собирает строку "Карт: … · … · на диске: …" вместе с паузой Steam.</summary>
    private void ComposeCountsLabel()
    {
        if (_countLabel is null || _countLabel.IsDisposed)
        {
            return;
        }
        string pause = _pauseShown > 0 ? Tr("pause", ("s", _pauseShown)) : "";
        string text = _countsText;
        if (pause.Length > 0)
        {
            text = text.Length > 0 ? text + "  ·  " + pause : pause;
        }
        if (_countLabel.Text != text)
        {
            _countLabel.Text = text;
        }
    }

    // ============================== окна и запоминание позиций ==============

    /// <summary>Восстанавливает сохранённые положение и размер главного окна.</summary>
    private void RestoreMainWindowBounds()
    {
        if (!_state.Config.WindowPositions.TryGetValue("main", out var pos) || pos.Length < 2)
        {
            return;
        }
        var desktop = Storage.DesktopBounds();
        StartPosition = FormStartPosition.Manual;
        if (pos.Length >= 4)
        {
            var rect = Storage.ClampWindowRect(pos[0], pos[1], pos[2], pos[3], desktop);
            Bounds = rect;
            _restoreMaximized = pos.Length >= 5 && pos[4] == 1;
        }
        else
        {
            var rect = Storage.ClampWindowRect(pos[0], pos[1], Width, Height, desktop);
            Location = rect.Location;
        }
    }

    /// <summary>Сохраняет в настройках прямоугольник окна и признак "развёрнуто".</summary>
    private bool CaptureWindowBounds(string kind, Form form)
    {
        try
        {
            if (form.IsDisposed)
            {
                return false;
            }
            bool maximized = form.WindowState == FormWindowState.Maximized;
            Rectangle bounds = maximized ? form.RestoreBounds : form.Bounds;
            if (bounds.Width < 100 || bounds.Height < 100 || Math.Abs(bounds.Left) > 90000 || Math.Abs(bounds.Top) > 90000)
            {
                return false;
            }
            _state.Config.WindowPositions[kind] = new[] { bounds.Left, bounds.Top, bounds.Width, bounds.Height, maximized ? 1 : 0 };
            return true;
        }
        catch
        {
            // Ошибка геометрии окна не критична для работы программы.
            return false;
        }
    }

    /// <summary>Запоминает положение и размер окна при закрытии и планирует сохранение.</summary>
    private void RememberWindow(string kind, Form form)
    {
        if (_closing || IsDisposed)
        {
            return;
        }
        if (CaptureWindowBounds(kind, form))
        {
            _cfgDirty = true;
            ScheduleSave();
        }
    }

    /// <summary>Применяет сохранённый прямоугольник окна, если он есть; иначе центрирует.</summary>
    private void ApplySavedWindowBounds(Form form, string kind, int defaultWidth, int defaultHeight)
    {
        form.Icon = _appIcon;
        form.StartPosition = FormStartPosition.CenterParent;
        form.ClientSize = new Size(defaultWidth, defaultHeight);
        if (!_state.Config.WindowPositions.TryGetValue(kind, out var pos) || pos.Length < 2)
        {
            return;
        }
        var desktop = Storage.DesktopBounds();
        form.StartPosition = FormStartPosition.Manual;
        if (pos.Length >= 4)
        {
            var rect = Storage.ClampWindowRect(pos[0], pos[1], pos[2], pos[3], desktop);
            form.Bounds = rect;
            if (pos.Length >= 5 && pos[4] == 1)
            {
                form.Shown += (_, _) => form.WindowState = FormWindowState.Maximized;
            }
        }
        else
        {
            var rect = Storage.ClampWindowRect(pos[0], pos[1], form.Width, form.Height, desktop);
            form.Location = rect.Location;
        }
    }

    /// <summary>Настройка модального окна: иконка, сохранённые размер/позиция и запоминание при закрытии.</summary>
    internal void PrepareModal(Form form, string kind, int width, int height, bool rememberPosition = true)
    {
        ApplySavedWindowBounds(form, kind, width, height);
        if (rememberPosition)
        {
            form.FormClosed += (_, _) =>
            {
                RememberWindow(kind, form);
                ForgetWindow(kind, form);
            };
        }
        // Закрытие пишем именно по FormClosed: событие срабатывает при любом
        // способе закрытия - крестик, кнопка "Закрыть", Alt+F4, закрытие
        // родительского окна или смена языка.
        form.FormClosed += (_, _) => LogWindowClosed(kind, form);
    }

    /// <summary>Настройка модельнess-окна: иконка, сохранённые размер/позиция и запоминание при закрытии.</summary>
    internal void PrepareOwned(Form form, string kind, int width, int height, bool rememberPosition = true)
    {
        ApplySavedWindowBounds(form, kind, width, height);
        if (rememberPosition)
        {
            form.FormClosed += (_, _) =>
            {
                RememberWindow(kind, form);
                ForgetWindow(kind, form);
            };
        }
        form.FormClosed += (_, _) => LogWindowClosed(kind, form);
    }

    /// <summary>Единая запись в журнал о закрытии любого дочернего окна.</summary>
    private void LogWindowClosed(string kind, Form form)
    {
        try
        {
            switch (kind)
            {
                case "settings":
                    Log(Tr("log_settings_close"));
                    break;
                case "help":
                    Log(Tr("log_help_close"));
                    break;
                case "log":
                    // Открытие и закрытие журнала не пишем: это лишние записи,
                    // которые раньше ещё и тормозили само окно журнала.
                    break;
                case "webhelp":
                    Log(Tr("log_web_help_close"));
                    break;
                case "queue":
                    Log(Tr("log_queue_close"));
                    break;
                case "map":
                    {
                        string title = form is MapDetailsForm details
                            ? MapDisplayTitle(details.Pid)
                            : form.Text;
                        Log(Tr("log_detail_close", ("title", title)));
                        break;
                    }
                case "groups":
                    {
                        string title = form is MapGroupsForm groups ? groups.MapTitle : form.Text;
                        Log(Tr("log_groups_close", ("title", title)));
                        break;
                    }
            }
        }
        catch
        {
            // Ошибка записи события закрытия не должна мешать закрытию окна.
        }
    }

    /// <summary>Забывает ссылку на закрытое дочернее окно.</summary>
    internal void ForgetWindow(string kind, Form form)
    {
        switch (kind)
        {
            case "help":
                if (ReferenceEquals(_helpForm, form))
                {
                    _helpForm = null;
                }
                break;
            case "log":
                if (ReferenceEquals(_logForm, form))
                {
                    _logForm = null;
                }
                break;
            case "settings":
                if (ReferenceEquals(_settingsForm, form))
                {
                    _settingsForm = null;
                }
                break;
            case "webhelp":
                if (ReferenceEquals(_webHelpForm, form))
                {
                    _webHelpForm = null;
                }
                break;
            case "queue":
                if (ReferenceEquals(_queueForm, form))
                {
                    _queueForm = null;
                }
                break;
        }
    }

    internal void OnLogFormClosed(LogForm form)
    {
        if (ReferenceEquals(_logForm, form))
        {
            _logForm = null;
            if (!_closing && !IsDisposed && Visible)
            {
                try
                {
                    SchedulePrewarmLogWindow();
                }
                catch
                {
                    // Главное окно уже закрывается - прогревать нечего.
                }
            }
        }
    }

    /// <summary>Создаёт скрытый готовый журнал, чтобы ShowLog только показал уже готовое окно.</summary>
    private void SchedulePrewarmLogWindow()
    {
        if (_closing || IsDisposed)
        {
            return;
        }
        if (_prewarmTimer is null)
        {
            _prewarmTimer = new System.Windows.Forms.Timer { Interval = 220 };
            _prewarmTimer.Tick += (_, _) =>
            {
                _prewarmTimer?.Stop();
                PrewarmLogWindow();
            };
        }
        _prewarmTimer.Stop();
        _prewarmTimer.Start();
    }

    private void PrewarmLogWindow()
    {
        if (_closing || IsDisposed || _logForm is not null && !_logForm.IsDisposed)
        {
            return;
        }
        try
        {
            var form = new LogForm(this);
            _logForm = form;
            PrepareOwned(form, "log", 840, 480, rememberPosition: true);
            _ = form.Handle;
            form.PrepareForFirstShow();
        }
        catch (Exception)
        {
            // Прогрев не обязателен: при ошибке журнал откроется обычным путём.
            if (_logForm is not null)
            {
                var failed = _logForm;
                _logForm = null;
                try { failed.Dispose(); } catch { }
            }
        }
    }

    internal void OnQueueFormClosed(QueueForm form)
    {
        if (ReferenceEquals(_queueForm, form))
        {
            _queueForm = null;
        }
    }

    internal void OnMapDetailsClosed(string pid, MapDetailsForm form)
    {
        if (_detailWindows.TryGetValue(pid, out var existing) && ReferenceEquals(existing, form))
        {
            _detailWindows.Remove(pid);
        }
    }

    /// <summary>Закрывает все дочерние окна перед перестройкой интерфейса.</summary>
    private void CloseChildWindows()
    {
        foreach (var form in new Form?[] { _helpForm, _webHelpForm, _logForm, _queueForm, _settingsForm }
                     .Concat(_detailWindows.Values).ToList())
        {
            if (form is null || form.IsDisposed)
            {
                continue;
            }
            try
            {
                // Журнал обычно только прячется при закрытии пользователем;
                // при смене языка его нужно закрыть по-настоящему, чтобы новый
                // экземпляр получил подписи на новом языке.
                if (form is LogForm logForm)
                {
                    logForm.PreparePermanentClose();
                }
                form.Close();
            }
            catch
            {
                // Закрытие вспомогательного окна не должно мешать смене языка.
            }
        }
        _settingsForm = null;
        _helpForm = null;
        _webHelpForm = null;
        _logForm = null;
        _queueForm = null;
        _detailWindows.Clear();
    }

    // ============================== смена языка ==============================

    /// <summary>Перечитывает файлы языков; новые переводы подхватываются без перезапуска.</summary>
    internal void ReloadLanguages(bool logMessages = true)
    {
        var loaded = Languages.LoadLanguages(_paths.Languages);
        _languages = loaded.Registry;
        _languageMessages = loaded.Messages;
        Languages.SetActiveRegistry(_languages);
        if (logMessages)
        {
            foreach (var message in _languageMessages)
            {
                Log(Tr("log_language_file_error", ("message", message)));
            }
        }
    }

    /// <summary>
    /// Переключает язык интерфейса: закрывает дочерние окна, перестраивает
    /// главное окно и, если настройки были открыты, открывает их заново.
    /// </summary>
    internal void SwitchLanguage(string code)
    {
        if (code == _lang || !_languages.ContainsKey(code))
        {
            return;
        }
        bool settingsWasOpen = _settingsForm is not null && !_settingsForm.IsDisposed;
        if (settingsWasOpen)
        {
            _settingsOpenUrls = (_state.Config.YandexUrl, _state.Config.WebCatalogUrl, _state.Config.CollectionUrl);
            LogPendingUrlChanges();
        }
        CloseChildWindows();
        _lang = code;
        _state.Config.Language = code;
        _state.Config.WorkshopPath = _state.Config.WorkshopPath.Trim();
        MarkConfigDirty();
        BuildUi();
        Log(Tr("log_language_changed", ("language", LanguageName(code))));
        RequestFrame(true);
        if (settingsWasOpen)
        {
            BeginInvoke(new Action(ShowSettings));
        }
    }

    // ============================== смена темы ================================

    internal string ActiveTheme => _state.Config.Theme;

    internal IReadOnlyList<string> ThemeNames() => new[] { Tr("theme_dark"), Tr("theme_light"), Tr("theme_newyear") };

    internal string ThemeName(string code) => Tr(code switch
    {
        Theme.ThemeLight => "theme_light",
        Theme.ThemeNewYear => "theme_newyear",
        _ => "theme_dark",
    });

    internal string ThemeCodeForName(string name)
    {
        foreach (var code in new[] { Theme.ThemeDark, Theme.ThemeLight, Theme.ThemeNewYear })
        {
            if (string.Equals(ThemeName(code), name, StringComparison.Ordinal))
            {
                return code;
            }
        }
        return Theme.ThemeDark;
    }

    /// <summary>
    /// Переключает тему: применяет палитру, перестраивает главное окно и, если
    /// настройки были открыты, открывает их заново с новым оформлением.
    /// </summary>
    internal void SwitchTheme(string code)
    {
        code = code is Theme.ThemeLight or Theme.ThemeNewYear ? code : Theme.ThemeDark;
        if (string.Equals(code, _state.Config.Theme, StringComparison.Ordinal))
        {
            return;
        }
        bool settingsWasOpen = _settingsForm is not null && !_settingsForm.IsDisposed;
        if (settingsWasOpen)
        {
            _settingsOpenUrls = (_state.Config.YandexUrl, _state.Config.WebCatalogUrl, _state.Config.CollectionUrl);
            LogPendingUrlChanges();
        }
        CloseChildWindows();
        _state.Config.Theme = code;
        Theme.Apply(code);
        BackColor = Theme.Bg;
        ForeColor = Theme.Text;
        MarkConfigDirty();
        BuildUi();
        Theme.RefreshTitleBar(this);
        UpdateSnowOverlay();
        Log(Tr("log_theme_changed", ("theme", ThemeName(code))));
        RequestFrame(true);
        if (settingsWasOpen)
        {
            BeginInvoke(new Action(ShowSettings));
        }
    }

    private void PositionSnowOverlay()
    {
        if (_snowOverlay is null || _snowOverlay.IsDisposed)
        {
            return;
        }
        _snowOverlay.SyncToOwner();
    }

    private void UpdateSnowOverlay()
    {
        if (!Theme.SnowEnabled || _closing || IsDisposed)
        {
            if (_snowOverlay is not null)
            {
                try
                {
                    _snowOverlay.Close();
                    _snowOverlay.Dispose();
                }
                catch (Exception)
                {
                    // Окно снега уже закрыто.
                }
                _snowOverlay = null;
            }
            return;
        }
        if (WindowState == FormWindowState.Minimized || !Visible)
        {
            _snowOverlay?.Hide();
            return;
        }
        if (_snowOverlay is null || _snowOverlay.IsDisposed)
        {
            _snowOverlay = new SnowOverlayForm(this);
            _snowOverlay.Show(this);
            _snowOverlay.SyncToOwner();
        }
        else
        {
            _snowOverlay.SyncToOwner();
        }
    }

    /// <summary>Обрабатывает общие горячие клавиши: Ctrl+F - поиск, F5 - обновление сведений.</summary>
    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == (Keys.Control | Keys.F))
        {
            if (_searchBox is not null && !_searchBox.IsDisposed)
            {
                _searchBox.Focus();
                _searchBox.SelectAll();
            }
            return true;
        }
        if (keyData == Keys.F5)
        {
            RefreshMeta();
            return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    /// <summary>Записывает в журнал изменения ссылок, накопившиеся за время открытых настроек.</summary>
    private void LogPendingUrlChanges()
    {
        if (_settingsOpenUrls is null)
        {
            return;
        }
        var previous = _settingsOpenUrls.Value;
        if (previous.Yandex != _state.Config.YandexUrl.Trim())
        {
            Log(Tr("log_url_yandex_changed"));
        }
        if (previous.Web != _state.Config.WebCatalogUrl.Trim())
        {
            Log(Tr("log_url_web_changed"));
        }
        if (previous.Collection != _state.Config.CollectionUrl.Trim())
        {
            Log(Tr("log_url_collection_changed"));
        }
        _settingsOpenUrls = (_state.Config.YandexUrl.Trim(), _state.Config.WebCatalogUrl.Trim(),
            _state.Config.CollectionUrl.Trim());
    }

    /// <summary>Возвращает состояние паузы Steam для окна настроек.</summary>
    internal string PauseText() => _gate.PauseLeft() > 0 ? Tr("pause", ("s", _gate.PauseLeft())) : "";
}
