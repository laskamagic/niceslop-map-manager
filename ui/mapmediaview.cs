using NiceSlop.Core;

namespace NiceSlop.UI;

/// <summary>Что сейчас показывает галерея в окне подробностей карты.</summary>
public enum MapMediaMode
{
    Workshop,
    Screenshots,
    Radar,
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
    private readonly Panel _footer;
    private readonly Label _caption;
    private readonly FlatButton _prev;
    private readonly FlatButton _next;
    private readonly Label _counter;

    private MapMediaMode _mode = MapMediaMode.Workshop;
    private LocalMapMedia? _local;
    private CancellationTokenSource? _loadCts;
    private Image? _currentImage;
    private bool _currentOwned;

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

    /// <summary>Текущий выбранный источник изображения; используется в тестах интерфейса.</summary>
    public MapMediaMode Mode => _mode;
    public int ScreenshotCount => _local?.Screenshots.Count ?? 0;
    public int RadarCount => _local?.Radars.Count ?? 0;
    public bool IsLoadingLocal => _loading;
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

        _steamTab = MakeTab();
        _shotsTab = MakeTab();
        _radarTab = MakeTab();
        _steamTab.Click += (_, _) => SelectMode(MapMediaMode.Workshop);
        _shotsTab.Click += (_, _) => SelectMode(MapMediaMode.Screenshots);
        _radarTab.Click += (_, _) => SelectMode(MapMediaMode.Radar);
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
    }

    private static FlatButton MakeTab() => new("", FlatButtonKind.Tab)
    {
        AutoSize = true,
        Margin = new Padding(0, 0, 2, 0),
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
            var loaded = await Task.Run(() => File.Exists(folder) &&
                                              Path.GetExtension(folder).Equals(".vpk", StringComparison.OrdinalIgnoreCase)
                ? LocalMapMedia.LoadFile(folder, preferred, token)
                : LocalMapMedia.Load(folder, preferred, token), token);
            if (IsDisposed || token.IsCancellationRequested || generation != _generation)
            {
                return;
            }
            _local = loaded;
            _loading = false;
            _loaded = true;
            _failed = loaded.Count == 0 && loaded.HadErrors;
            if (loaded.Screenshots.Count > 0)
            {
                _mode = MapMediaMode.Screenshots;
            }
            else if (loaded.Radars.Count > 0)
            {
                _mode = MapMediaMode.Radar;
            }
            else
            {
                _mode = MapMediaMode.Workshop;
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
            _mode = MapMediaMode.Workshop;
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

    private void UpdateTexts()
    {
        _steamTab.SetText(_main.Tr("media_tab_steam"));
        _caption.AccessibleName = _main.Tr("media_gallery");
        _prev.AccessibleName = _main.Tr("media_prev");
        _next.AccessibleName = _main.Tr("media_next");
        Text = _main.Tr("media_gallery");
    }

    private void UpdateModeButtons()
    {
        _hasShots = _local is not null && _local.Screenshots.Count > 0;
        _hasRadar = _local is not null && _local.Radars.Count > 0;
        _hasLocal = _hasShots || _hasRadar;
        _shotsTab.SetText(_main.Tr("media_tab_shots", ("n", _local?.Screenshots.Count ?? 0)));
        _radarTab.SetText(_main.Tr("media_tab_radar", ("n", _local?.Radars.Count ?? 0)));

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
        _showTabs = _hasLocal;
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
        if (_mode == mode)
        {
            return;
        }
        _mode = mode;
        _steamTab.SetActive(_mode == MapMediaMode.Workshop);
        _shotsTab.SetActive(_mode == MapMediaMode.Screenshots);
        _radarTab.SetActive(_mode == MapMediaMode.Radar);
        UpdateFooter();
        RenderPicture();
    }

    /// <summary>
    /// Автоматически переключает обложку, все кадры и радары по кругу. Так все доступные
    /// материалы постоянно демонстрируются в окне подробностей без ручного выбора вкладок.
    /// </summary>
    public void AdvanceSlideshow()
    {
        if (IsDisposed || _loading || _local is null)
        {
            return;
        }
        var sequence = new List<(MapMediaMode Mode, int Index)> { (MapMediaMode.Workshop, 0) };
        for (int index = 0; index < _local.Screenshots.Count; index++)
        {
            sequence.Add((MapMediaMode.Screenshots, index));
        }
        for (int index = 0; index < _local.Radars.Count; index++)
        {
            sequence.Add((MapMediaMode.Radar, index));
        }
        if (sequence.Count <= 1)
        {
            return;
        }
        int current = _mode switch
        {
            MapMediaMode.Screenshots => sequence.FindIndex(item => item.Mode == MapMediaMode.Screenshots && item.Index == _shotIndex),
            MapMediaMode.Radar => sequence.FindIndex(item => item.Mode == MapMediaMode.Radar && item.Index == _radarIndex),
            _ => 0,
        };
        var next = sequence[(Math.Max(0, current) + 1) % sequence.Count];
        _mode = next.Mode;
        _shotIndex = next.Mode == MapMediaMode.Screenshots ? next.Index : _shotIndex;
        _radarIndex = next.Mode == MapMediaMode.Radar ? next.Index : _radarIndex;
        UpdateModeButtons();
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
        if (!_hasLocal || count <= 1 || _mode == MapMediaMode.Workshop)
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
        if (!_hasLocal || count <= 1 || _mode == MapMediaMode.Workshop)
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
        bool pages = _hasLocal && _mode != MapMediaMode.Workshop && count > 1;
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
        else
        {
            text = _main.Tr("media_radar_caption", ("i", index + 1), ("n", count));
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

    private void RenderPicture()
    {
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
