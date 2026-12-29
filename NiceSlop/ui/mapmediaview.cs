using NiceSlop.Core;

namespace NiceSlop.UI;

/// <summary>Что сейчас показывает галерея в окне подробностей карты.</summary>
public enum MapMediaMode
{
    Workshop,
    Screenshots,
    Radar,
    Plan,
}

/// <summary>
/// Галерея карты: обложка Steam Workshop и встроенные в VPK кадры и радар.
/// VPK читается в фоне, поэтому окно подробностей открывается сразу. Кадры
/// декодирует ValveResourceFormat; переключатели и подписи принадлежат NiceSlop.
/// </summary>
public sealed class MapMediaView : UserControl
{
    private const int ViewWidth = 600;
    private const int PictureHeight = 300;
    private const int FooterHeight = 34;

    private readonly MainForm _main;
    private readonly Panel _pictureHost;
    private readonly PictureBox _picture;
    private readonly FlowLayoutPanel _tabs;
    private readonly FlatButton _steamTab;
    private readonly FlatButton _shotsTab;
    private readonly FlatButton _radarTab;
    private readonly FlatButton _planTab;
    private readonly MapPlanView _planView;
    private readonly FlowLayoutPanel _projectionBar;
    private readonly Label _projectionCaption;
    private readonly FlatButton _topProjectionTab;
    private readonly FlatButton _frontProjectionTab;
    private readonly FlatButton _sideProjectionTab;
    private readonly Panel _footer;
    private readonly Label _caption;
    private readonly FlatButton _prev;
    private readonly FlatButton _next;
    private readonly Label _counter;

    private MapMediaMode _mode = MapMediaMode.Workshop;
    private LocalMapMedia? _local;
    private CancellationTokenSource? _loadCts;
    private CancellationTokenSource? _planCts;
    private Image? _currentImage;
    private readonly Image?[] _planImages = new Image?[3];
    private bool _currentOwned;
    private MapSchemeData? _planScheme;
    private bool _planLoading;
    private bool _planFailed;
    private MapSchemeProjection _planProjection = MapSchemeProjection.Top;

    private string _pid = "";
    private string _folder = "";
    private string _preferredMap = "";
    private string _sourceKey = "";
    private int _generation;
    private int _shotIndex;
    private int _radarIndex;
    private bool _loading;
    private bool _loaded;
    private bool _failed;
    private bool _installed;
    private bool _needsLoad;
    private bool _showTabs;
    private bool _hasShots;
    private bool _hasRadar;
    private bool _hasLocal;
    private bool _hasPlanSource;

    /// <summary>Текущий выбранный источник изображения; используется в тестах интерфейса.</summary>
    public MapMediaMode Mode => _mode;
    public int ScreenshotCount => _local?.Screenshots.Count ?? 0;
    public int RadarCount => _local?.Radars.Count ?? 0;
    public bool IsLoadingLocal => _loading;
    public bool IsLoadingPlan => _planLoading;
    public MapSchemeProjection Projection => _planProjection;
    /// <summary>Галерея изменила высоту (например, появились вкладки кадров) - окну пора пересчитаться.</summary>
    public event Action? ContentChanged;

    public MapMediaView(MainForm main)
    {
        _main = main;
        BackColor = Theme.Bg;
        Margin = new Padding(0);
        Padding = new Padding(0);

        _pictureHost = new Panel
        {
            Location = new Point(0, 0),
            Size = new Size(ViewWidth, PictureHeight),
            BackColor = Theme.Head,
            Margin = new Padding(0),
        };
        _picture = new PictureBox
        {
            Dock = DockStyle.Fill,
            BackColor = Theme.Field,
            SizeMode = PictureBoxSizeMode.Zoom,
            Margin = new Padding(0),
            TabStop = false,
        };
        // Щелчок по изображению листает кадры: привычное действие для галереи.
        _picture.Click += (_, _) => ShowNext();
        _pictureHost.Controls.Add(_picture);
        _planView = new MapPlanView { BackColor = Theme.Field, Visible = false };
        _planView.EmptyText = main.Tr("media_plan_loading");
        _pictureHost.Controls.Add(_planView);
        _projectionBar = new FlowLayoutPanel
        {
            Location = new Point(0, 0),
            Size = new Size(ViewWidth, 32),
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            BackColor = Theme.Head,
            Margin = new Padding(0),
            Padding = new Padding(6, 1, 0, 0),
            Visible = false,
        };
        _projectionCaption = new Label
        {
            AutoSize = true,
            Text = main.Tr("media_projection"),
            ForeColor = Theme.Sub,
            BackColor = Theme.Head,
            Font = Theme.Small,
            Margin = new Padding(0, 8, 6, 0),
            UseMnemonic = false,
        };
        _topProjectionTab = MakeProjectionTab("Top (X/Y)");
        _frontProjectionTab = MakeProjectionTab("Front (Y/Z)");
        _sideProjectionTab = MakeProjectionTab("Side (X/Z)");
        _topProjectionTab.Click += (_, _) => SelectProjection(MapSchemeProjection.Top);
        _frontProjectionTab.Click += (_, _) => SelectProjection(MapSchemeProjection.Front);
        _sideProjectionTab.Click += (_, _) => SelectProjection(MapSchemeProjection.Side);
        _projectionBar.Controls.Add(_projectionCaption);
        _projectionBar.Controls.Add(_topProjectionTab);
        _projectionBar.Controls.Add(_frontProjectionTab);
        _projectionBar.Controls.Add(_sideProjectionTab);
        _pictureHost.Controls.Add(_projectionBar);

        _steamTab = MakeTab();
        _shotsTab = MakeTab();
        _radarTab = MakeTab();
        _planTab = MakeTab();
        _steamTab.Click += (_, _) => SelectMode(MapMediaMode.Workshop);
        _shotsTab.Click += (_, _) => SelectMode(MapMediaMode.Screenshots);
        _radarTab.Click += (_, _) => SelectMode(MapMediaMode.Radar);
        _planTab.Click += (_, _) => SelectMode(MapMediaMode.Plan);
        _tabs = new FlowLayoutPanel
        {
            Location = new Point(0, 0),
            Size = new Size(ViewWidth, 38),
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            BackColor = Theme.Head,
            Margin = new Padding(0),
            Padding = new Padding(0),
        };
        _tabs.Controls.Add(_steamTab);
        _tabs.Controls.Add(_shotsTab);
        _tabs.Controls.Add(_radarTab);

        _footer = new Panel
        {
            Location = new Point(0, 0),
            Size = new Size(ViewWidth, FooterHeight),
            BackColor = Theme.Bg,
            Margin = new Padding(0),
        };
        _caption = new Label
        {
            AutoSize = false,
            Location = new Point(0, 0),
            Size = new Size(ViewWidth, FooterHeight),
            ForeColor = Theme.Sub,
            BackColor = Theme.Bg,
            Font = Theme.Small,
            TextAlign = ContentAlignment.MiddleLeft,
            UseMnemonic = false,
            AutoEllipsis = true,
        };
        _prev = new FlatButton("‹", FlatButtonKind.Small)
        {
            AutoSize = false,
            Size = new Size(31, 26),
            Padding = new Padding(0),
            TextAlign = ContentAlignment.MiddleCenter,
            Margin = new Padding(0),
        };
        _next = new FlatButton("›", FlatButtonKind.Small)
        {
            AutoSize = false,
            Size = new Size(31, 26),
            Padding = new Padding(0),
            TextAlign = ContentAlignment.MiddleCenter,
            Margin = new Padding(0),
        };
        _counter = new Label
        {
            AutoSize = false,
            Size = new Size(52, 26),
            ForeColor = Theme.Text,
            BackColor = Theme.Bg,
            Font = Theme.Small,
            TextAlign = ContentAlignment.MiddleCenter,
            UseMnemonic = false,
        };
        _prev.Click += (_, _) => ShowPrevious();
        _next.Click += (_, _) => ShowNext();
        _footer.Controls.Add(_caption);
        _footer.Controls.Add(_prev);
        _footer.Controls.Add(_counter);
        _footer.Controls.Add(_next);

        Controls.Add(_tabs);
        Controls.Add(_pictureHost);
        Controls.Add(_footer);
        ApplyLayout();
        UpdateProjectionTabs();
    }

    private static FlatButton MakeTab() => new("", FlatButtonKind.Tab)
    {
        AutoSize = true,
        Margin = new Padding(0, 0, 2, 0),
        TabStop = true,
    };

    private static FlatButton MakeProjectionTab(string text) => new(text, FlatButtonKind.Tab)
    {
        AutoSize = true,
        Margin = new Padding(0, 0, 2, 0),
        Padding = new Padding(10, 4, 10, 4),
        MinimumSize = new Size(0, 27),
        Font = Theme.Small,
        TabStop = true,
    };

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        if (_needsLoad && !_loading)
        {
            StartLoad();
        }
    }

    /// <summary>
    /// Привязывает галерею к карте. При изменении установленной версии или
    /// размера VPK встроенные материалы читаются заново; смена языка лишь
    /// обновляет подписи уже загруженной галереи.
    /// </summary>
    public void Bind(string pid, bool installed, string folder, long vpkSize, long localTs, string? preferredMap)
    {
        if (IsDisposed)
        {
            return;
        }
        string key = string.Join('|', pid, installed ? "1" : "0", folder, vpkSize, localTs);
        bool changed = !string.Equals(key, _sourceKey, StringComparison.Ordinal);
        if (changed)
        {
            CancelLoad();
            CancelPlanLoad();
            ResetPlan();
            _pid = pid;
            _folder = folder ?? "";
            _sourceKey = key;
            _local = null;
            _mode = MapMediaMode.Workshop;
            _shotIndex = 0;
            _radarIndex = 0;
            _loading = false;
            _loaded = false;
            _failed = false;
            _installed = installed;
            _needsLoad = installed && _folder.Length > 0;
            _hasPlanSource = _needsLoad;
            _generation++;
        }
        _preferredMap = preferredMap ?? "";
        UpdateTexts();
        UpdateModeButtons();
        UpdateFooter();
        RenderPicture();
        if (changed && _needsLoad && IsHandleCreated)
        {
            StartLoad();
        }
    }

    private void StartLoad()
    {
        if (_loadCts is not null || !_needsLoad)
        {
            return;
        }
        _needsLoad = false;
        _loading = true;
        _loadCts = new CancellationTokenSource();
        int generation = _generation;
        string folder = _folder;
        string preferred = _preferredMap;
        UpdateModeButtons();
        UpdateFooter();
        RenderPicture();
        _ = LoadLocalAsync(generation, folder, preferred, _loadCts.Token);
    }

    private async Task LoadLocalAsync(int generation, string folder, string preferred, CancellationToken token)
    {
        try
        {
            string basePak = _main.Cs2BasePakPath();
            var loaded = await Task.Run(() =>
                LocalMapMedia.LoadForMapSource(folder, preferred, basePak, token), token);
            if (IsDisposed || token.IsCancellationRequested || generation != _generation)
            {
                return;
            }
            _local = loaded;
            _loading = false;
            _loaded = true;
            _failed = loaded.Count == 0 && loaded.HadErrors;
            if (_mode == MapMediaMode.Workshop)
            {
                if (loaded.Screenshots.Count > 0)
                {
                    _mode = MapMediaMode.Screenshots;
                }
                else if (loaded.Radars.Count > 0)
                {
                    _mode = MapMediaMode.Radar;
                }
            }
            _main.Log(_main.Tr("log_local_media", ("pid", _pid),
                ("shots", loaded.Screenshots.Count), ("radars", loaded.Radars.Count)));
            if (loaded.HadErrors)
            {
                _main.LogWarn(_main.Tr("log_local_media_error", ("pid", _pid)));
            }
            UpdateModeButtons();
            UpdateFooter();
            RenderPicture();
            ContentChanged?.Invoke();
        }
        catch (OperationCanceledException)
        {
            // Закрытие окна или обновление карты отменяет только эту загрузку.
        }
        catch (Exception error)
        {
            if (IsDisposed || generation != _generation)
            {
                return;
            }
            _loading = false;
            _loaded = true;
            _failed = true;
            if (_mode != MapMediaMode.Plan)
            {
                _mode = MapMediaMode.Workshop;
            }
            _main.LogWarn($"{_main.Tr("log_local_media_error", ("pid", _pid))}: {error.Message}");
            UpdateModeButtons();
            UpdateFooter();
            RenderPicture();
            ContentChanged?.Invoke();
        }
    }

    private void CancelLoad()
    {
        _needsLoad = false;
        if (_loadCts is not null)
        {
            _loadCts.Cancel();
            _loadCts.Dispose();
            _loadCts = null;
        }
        _loading = false;
    }

    private void StartPlanLoad()
    {
        if (_planCts is not null || !_hasPlanSource || _planLoading)
        {
            return;
        }
        var cts = new CancellationTokenSource();
        _planCts = cts;
        _planLoading = true;
        _planFailed = false;
        int generation = _generation;
        string folder = _folder;
        string preferred = _preferredMap;
        string sourceKey = _sourceKey;
        UpdateModeButtons();
        UpdateFooter();
        RenderPicture();
        _ = LoadPlanAsync(cts, generation, folder, preferred, sourceKey, cts.Token);
    }

    private async Task LoadPlanAsync(CancellationTokenSource cts, int generation, string folder,
        string preferred, string sourceKey, CancellationToken token)
    {
        try
        {
            var data = await Task.Run(() =>
                MapSchemeBuilder.Build(folder, preferred, sourceKey, token), token);
            if (IsDisposed || token.IsCancellationRequested || generation != _generation)
            {
                return;
            }
            _planScheme = data;
            _planLoading = false;
            _planFailed = false;
            UpdateModeButtons();
            UpdateFooter();
            RenderPicture();
            ContentChanged?.Invoke();
        }
        catch (OperationCanceledException)
        {
            // Переключение карты или закрытие окна отменяет только загрузку плана.
        }
        catch (Exception error)
        {
            if (IsDisposed || generation != _generation)
            {
                return;
            }
            _planScheme = null;
            _planLoading = false;
            _planFailed = true;
            _main.LogWarn($"{_main.Tr("log_map_scheme_error", ("pid", _pid))}: {error.Message}");
            UpdateModeButtons();
            UpdateFooter();
            RenderPicture();
        }
        finally
        {
            if (ReferenceEquals(_planCts, cts))
            {
                _planCts = null;
                cts.Dispose();
            }
        }
    }

    private void CancelPlanLoad()
    {
        _planLoading = false;
        if (_planCts is not null)
        {
            _planCts.Cancel();
            _planCts.Dispose();
            _planCts = null;
        }
    }

    private void ResetPlan()
    {
        _planScheme = null;
        _planLoading = false;
        _planFailed = false;
        _planProjection = MapSchemeProjection.Top;
        for (var index = 0; index < _planImages.Length; index++)
        {
            _planImages[index]?.Dispose();
            _planImages[index] = null;
        }
        UpdateProjectionTabs();
        _planView.SetData(Array.Empty<MapPlanPoint>(), null, null);
    }

    private void UpdateTexts()
    {
        _steamTab.SetText(_main.Tr("media_tab_steam"));
        _caption.AccessibleName = _main.Tr("media_gallery");
        _prev.AccessibleName = _main.Tr("media_prev");
        _next.AccessibleName = _main.Tr("media_next");
        _projectionCaption.Text = _main.Tr("media_projection");
        Text = _main.Tr("media_gallery");
        UpdateProjectionTabs();
    }

    private void UpdateProjectionTabs()
    {
        _topProjectionTab.SetActive(_planProjection == MapSchemeProjection.Top);
        _frontProjectionTab.SetActive(_planProjection == MapSchemeProjection.Front);
        _sideProjectionTab.SetActive(_planProjection == MapSchemeProjection.Side);
    }

    private void SelectProjection(MapSchemeProjection projection)
    {
        if (_planProjection == projection)
        {
            return;
        }
        _planProjection = projection;
        UpdateProjectionTabs();
        UpdateFooter();
        RenderPlan();
    }

    private void UpdateModeButtons()
    {
        _hasShots = _local is not null && _local.Screenshots.Count > 0;
        _hasRadar = _local is not null && _local.Radars.Count > 0;
        _hasLocal = _hasShots || _hasRadar;
        _shotsTab.SetText(_main.Tr("media_tab_shots", ("n", _local?.Screenshots.Count ?? 0)));
        _radarTab.SetText(_main.Tr("media_tab_radar", ("n", _local?.Radars.Count ?? 0)));
        _planTab.SetText(_main.Tr("media_tab_plan"));

        _tabs.SuspendLayout();
        _tabs.Controls.Clear();
        _steamTab.SetActive(_mode == MapMediaMode.Workshop);
        _tabs.Controls.Add(_steamTab);
        if (_hasShots)
        {
            _shotsTab.SetActive(_mode == MapMediaMode.Screenshots);
            _tabs.Controls.Add(_shotsTab);
        }
        if (_hasRadar)
        {
            _radarTab.SetActive(_mode == MapMediaMode.Radar);
            _tabs.Controls.Add(_radarTab);
        }
        if (_hasPlanSource)
        {
            _planTab.SetActive(_mode == MapMediaMode.Plan);
            _tabs.Controls.Add(_planTab);
        }
        _showTabs = _hasLocal || _hasPlanSource;
        _tabs.ResumeLayout(true);
        ApplyLayout();
    }

    private void ApplyLayout()
    {
        int y = 0;
        _tabs.Visible = _showTabs;
        _tabs.Location = new Point(0, 0);
        if (_showTabs)
        {
            y = _tabs.PreferredSize.Height;
            if (y < 32)
            {
                y = 32;
            }
        }
        _pictureHost.Location = new Point(0, y);
        _projectionBar.Location = new Point(0, 0);
        _projectionBar.Size = new Size(ViewWidth, 32);
        _projectionBar.Visible = _mode == MapMediaMode.Plan;
        _planView.Location = new Point(0, _mode == MapMediaMode.Plan ? 32 : 0);
        _planView.Size = new Size(ViewWidth, PictureHeight - (_mode == MapMediaMode.Plan ? 32 : 0));
        y += PictureHeight;
        _footer.Location = new Point(0, y);
        y += FooterHeight;
        if (Height != y)
        {
            Height = y;
        }
        _tabs.Width = ViewWidth;
        _pictureHost.Width = ViewWidth;
        _footer.Width = ViewWidth;
    }

    private void SelectMode(MapMediaMode mode)
    {
        if (mode == MapMediaMode.Screenshots && !_hasShots)
        {
            return;
        }
        if (mode == MapMediaMode.Radar && !_hasRadar)
        {
            return;
        }
        if (mode == MapMediaMode.Plan && !_hasPlanSource)
        {
            return;
        }
        if (_mode == mode)
        {
            if (mode == MapMediaMode.Plan && _planScheme is null && !_planLoading)
            {
                StartPlanLoad();
            }
            return;
        }
        _mode = mode;
        ApplyLayout();
        _steamTab.SetActive(_mode == MapMediaMode.Workshop);
        _shotsTab.SetActive(_mode == MapMediaMode.Screenshots);
        _radarTab.SetActive(_mode == MapMediaMode.Radar);
        _planTab.SetActive(_mode == MapMediaMode.Plan);
        if (mode == MapMediaMode.Plan && _planScheme is null && !_planLoading)
        {
            StartPlanLoad();
            return;
        }
        UpdateFooter();
        RenderPicture();
    }

    private int CurrentCount => _mode switch
    {
        MapMediaMode.Screenshots => _local?.Screenshots.Count ?? 0,
        MapMediaMode.Radar => _local?.Radars.Count ?? 0,
        _ => 1,
    };

    private int CurrentIndex
    {
        get => _mode == MapMediaMode.Radar ? _radarIndex : _shotIndex;
        set
        {
            if (_mode == MapMediaMode.Radar)
            {
                _radarIndex = value;
            }
            else if (_mode == MapMediaMode.Screenshots)
            {
                _shotIndex = value;
            }
        }
    }

    private void ShowPrevious()
    {
        int count = CurrentCount;
        if (!_hasLocal || count <= 1 || _mode is MapMediaMode.Workshop or MapMediaMode.Plan)
        {
            return;
        }
        CurrentIndex = (CurrentIndex - 1 + count) % count;
        UpdateFooter();
        RenderPicture();
    }

    private void ShowNext()
    {
        int count = CurrentCount;
        if (!_hasLocal || count <= 1 || _mode is MapMediaMode.Workshop or MapMediaMode.Plan)
        {
            return;
        }
        CurrentIndex = (CurrentIndex + 1) % count;
        UpdateFooter();
        RenderPicture();
    }

    private void UpdateFooter()
    {
        int count = CurrentCount;
        int index = Math.Clamp(CurrentIndex, 0, Math.Max(0, count - 1));
        bool pages = _hasLocal && _mode is not (MapMediaMode.Workshop or MapMediaMode.Plan) && count > 1;
        string text;
        if (_mode == MapMediaMode.Workshop)
        {
            if (_loading)
            {
                text = _main.Tr("media_loading");
            }
            else if (!_hasLocal && !_installed)
            {
                text = _main.Tr("media_install_hint");
            }
            else if (!_hasLocal && _failed)
            {
                text = _main.Tr("media_failed");
            }
            else if (!_hasLocal && _loaded)
            {
                text = _main.Tr("media_none");
            }
            else if (!_hasLocal && _sourceKey.Length == 0)
            {
                text = "";
            }
            else
            {
                text = _main.Tr("media_steam_caption");
            }
        }
        else if (_mode == MapMediaMode.Screenshots)
        {
            text = _main.Tr("media_shot_caption", ("i", index + 1), ("n", count));
        }
        else if (_mode == MapMediaMode.Radar)
        {
            text = _main.Tr("media_radar_caption", ("i", index + 1), ("n", count));
        }
        else
        {
            text = PlanStatusText();
            _planView.EmptyText = text;
        }
        if (_caption.Text != text)
        {
            _caption.Text = text;
        }
        _prev.Visible = pages;
        _next.Visible = pages;
        _counter.Visible = pages;
        if (pages)
        {
            _next.Location = new Point(ViewWidth - _next.Width, 4);
            _counter.Location = new Point(_next.Left - _counter.Width - 2, 4);
            _prev.Location = new Point(_counter.Left - _prev.Width - 2, 4);
            _counter.Text = $"{index + 1} / {count}";
            _caption.Size = new Size(Math.Max(80, _prev.Left - 8), FooterHeight);
            _prev.Enabled = count > 1;
            _next.Enabled = count > 1;
            _prev.TabStop = true;
            _next.TabStop = true;
        }
        else
        {
            _caption.Size = new Size(ViewWidth, FooterHeight);
            _prev.TabStop = false;
            _next.TabStop = false;
        }
    }

    private string PlanStatusText()
    {
        if (_planLoading || (_planScheme is null && !_planFailed))
        {
            return _main.Tr("media_plan_loading");
        }
        if (_planFailed)
        {
            return _main.Tr("media_plan_failed");
        }
        if (_planScheme is null || !_planScheme.HasGeometry)
        {
            return _main.Tr("media_plan_empty");
        }
        var axes = MapSchemeProjectionInfo.Get(_planProjection);
        var projection = _planScheme.GetProjection(_planProjection);
        if (projection is null || !projection.HasGeometry)
        {
            return _main.Tr("media_plan_empty_projection", ("projection", axes.Title));
        }
        return _main.Tr("media_plan_caption",
            ("projection", axes.Title), ("axis", axes.DepthAxisName));
    }

    private void RenderPicture()
    {
        if (_mode == MapMediaMode.Plan)
        {
            _projectionBar.Visible = true;
            _picture.Visible = false;
            _planView.Visible = true;
            RenderPlan();
            return;
        }
        _projectionBar.Visible = false;
        _picture.Visible = true;
        _planView.Visible = false;
        Image? image = null;
        bool owned = false;
        Color back = Theme.Field;
        if (_mode == MapMediaMode.Workshop)
        {
            image = _main.GetThumbnail(_pid, ViewWidth, PictureHeight);
        }
        else if (_mode == MapMediaMode.Screenshots && _local is { Screenshots.Count: > 0 })
        {
            _shotIndex = Math.Clamp(_shotIndex, 0, _local.Screenshots.Count - 1);
            image = DecodeImage(_local.Screenshots[_shotIndex]);
            owned = image is not null;
            back = Theme.Head;
        }
        else if (_mode == MapMediaMode.Radar && _local is { Radars.Count: > 0 })
        {
            _radarIndex = Math.Clamp(_radarIndex, 0, _local.Radars.Count - 1);
            var radar = _local.Radars[_radarIndex];
            image = DecodeImage(radar);
            owned = image is not null;
            // Прозрачные радары Valve рисует тёмными контурами и в игре кладёт
            // на светлую панель; непрозрачные уже имеют собственный фон.
            back = radar.UseLightBackdrop ? Color.FromArgb(221, 229, 235) : Color.Black;
        }

        var old = _currentImage;
        bool oldOwned = _currentOwned;
        _currentImage = image;
        _currentOwned = owned;
        _picture.BackColor = back;
        _picture.Image = image;
        // Картинка Steam принадлежит кэшу главного окна, а локальные кадры - этой галерее.
        if (oldOwned && !ReferenceEquals(old, image))
        {
            old?.Dispose();
        }
    }

    private void RenderPlan()
    {
        var projection = _planScheme?.GetProjection(_planProjection);
        if (_planLoading || _planFailed || _planScheme is null || !_planScheme.HasGeometry ||
            projection is null || !projection.HasGeometry)
        {
            _planView.SetData(Array.Empty<MapPlanPoint>(), null, null);
            return;
        }
        var image = _planImages[(int)_planProjection];
        if (image is null)
        {
            image = DecodePng(projection.Png);
            if (image is null)
            {
                _planFailed = true;
                UpdateFooter();
                _planView.SetData(Array.Empty<MapPlanPoint>(), null, null);
                return;
            }
            _planImages[(int)_planProjection] = image;
        }
        _planView.SetData(Array.Empty<MapPlanPoint>(), image, null);
    }

    private static Image? DecodePng(byte[] data)
    {
        try
        {
            using var stream = new MemoryStream(data, writable: false);
            using var decoded = Image.FromStream(stream, useEmbeddedColorManagement: false, validateImageData: true);
            return new Bitmap(decoded);
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static Image? DecodeImage(LocalMapImage data)
    {
        try
        {
            using var stream = new MemoryStream(data.Data, writable: false);
            using var decoded = Image.FromStream(stream, useEmbeddedColorManagement: false, validateImageData: true);
            return new Bitmap(decoded);
        }
        catch
        {
            return null;
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            CancelLoad();
            CancelPlanLoad();
            for (var index = 0; index < _planImages.Length; index++)
            {
                _planImages[index]?.Dispose();
                _planImages[index] = null;
            }
            if (_currentOwned)
            {
                _picture.Image = null;
                _currentImage?.Dispose();
            }
            _currentImage = null;
            _currentOwned = false;
        }
        base.Dispose(disposing);
    }
}
