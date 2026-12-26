using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.ComponentModel;

namespace NiceSlop.UI;

/// <summary>
/// Готовая строка данных для отрисовки карты. Главное окно собирает её из
/// модели карты и переведённых подписей, поэтому сам список не зависит от
/// сетевого и файлового слоя.
/// </summary>
public sealed class MapRow
{
    public string Id { get; init; } = "";
    public string Title { get; init; } = "";
    public string ModeKey { get; init; } = "OTHER";
    public string ModeText { get; init; } = "";
    public string StatusKey { get; init; } = "missing";
    public string StatusText { get; init; } = "";
    public string GameKey { get; init; } = "";
    public string GameText { get; init; } = "";
    public bool ShowId { get; init; } = true;
    public Image? Preview { get; init; }
    public string MapNameText { get; init; } = "";
    public string SizeText { get; init; } = "";
    public bool Favorite { get; init; }
    public bool HasMapName { get; init; }
    public bool Installed { get; init; }
    public bool Downloading { get; init; }

    /// <summary>Сравнивает все видимые поля строки, чтобы перерисовать только изменившиеся.</summary>
    public bool SameAs(MapRow other)
    {
        return Id == other.Id && Title == other.Title && ModeKey == other.ModeKey &&
               ModeText == other.ModeText && StatusKey == other.StatusKey && StatusText == other.StatusText &&
               GameKey == other.GameKey && GameText == other.GameText && ShowId == other.ShowId &&
               ReferenceEquals(Preview, other.Preview) &&
               MapNameText == other.MapNameText && SizeText == other.SizeText && Favorite == other.Favorite &&
               HasMapName == other.HasMapName && Installed == other.Installed && Downloading == other.Downloading;
    }
}

/// <summary>
/// Виртуальный список карт: рисует только видимые строки (режим "Список")
/// или плитки (режим "Карточки"), сам обрабатывает прокрутку, наведение и
/// нажатия. Список не создаёт по элементу управления на карту, поэтому
/// остаётся быстрым даже на больших коллекциях.
/// </summary>
public sealed class MapView : Control
{
    public enum MapViewMode
    {
        List,
        Grid,
    }

    private enum HitKind
    {
        Row,
        Star,
        Details,
        Tile,
    }

    private readonly record struct HitRegion(RectangleF Rect, HitKind Kind, string Pid);

    // Логические размеры перенесены из прежней версии; при другом DPI всё
    // масштабируется одной матрицей, поэтому пропорции сохраняются.
    private const float RowHeight = 84f;
    private const float RowGap = 6f;
    private const float SidePad = 8f;
    private const float GridGap = 14f;
    private const float ScrollbarWidth = 14f;

    // Размеры подобраны по прежнему интерфейсу, но чуть крупнее ради читаемости;
    // текст рисуется через TextRenderer (ClearType), поэтому он не "мылит".
    private static readonly Font FontTitle = new("Segoe UI", 15f, FontStyle.Bold, GraphicsUnit.Pixel);
    private static readonly Font FontChip = new("Segoe UI", 11f, FontStyle.Bold, GraphicsUnit.Pixel);
    private static readonly Font FontMono = new("Consolas", 13.5f, FontStyle.Regular, GraphicsUnit.Pixel);
    private static readonly Font FontSmall = new("Segoe UI", 12.5f, FontStyle.Regular, GraphicsUnit.Pixel);
    private static readonly Font FontStar = new("Segoe UI", 22f, FontStyle.Regular, GraphicsUnit.Pixel);
    private static readonly Font FontTileTitle = new("Segoe UI", 15f, FontStyle.Bold, GraphicsUnit.Pixel);
    private static readonly Font FontTileSub = new("Consolas", 13f, FontStyle.Regular, GraphicsUnit.Pixel);
    private static readonly Font FontButton = new("Segoe UI", 12f, FontStyle.Regular, GraphicsUnit.Pixel);
    private static readonly Font FontEmptyTitle = new("Segoe UI", 20f, FontStyle.Bold, GraphicsUnit.Pixel);
    private static readonly Font FontEmptySub = new("Segoe UI", 14f, FontStyle.Regular, GraphicsUnit.Pixel);

    private List<MapRow> _rows = new();
    private readonly List<HitRegion> _hits = new();
    private HitRegion? _hover;
    private float _scroll;
    private float _contentHeight;
    private bool _dragging;
    private float _dragOffset;
    private bool _scrollbarHover;
    private Point _mouse;
    private readonly Dictionary<Font, Font> _deviceFonts = new();
    private int _fontScalePercent = 100;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public MapViewMode ViewMode { get; private set; } = MapViewMode.List;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string SelectedPid { get; private set; } = "";
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Func<string, int, int, Image?>? ThumbnailProvider { get; set; }
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string EmptyTitle { get; set; } = "";
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string EmptySubtitle { get; set; } = "";
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string NoPreviewText { get; set; } = "No preview";
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string BrandText { get; set; } = "NICESLOP: MAP MANAGER";
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string DetailsText { get; set; } = "Details";

    public event Action<string>? SelectionChanged;
    public event Action<string>? DetailsRequested;
    public event Action<string>? FavoriteToggled;

    public MapView()
    {
        DoubleBuffered = true;
        ResizeRedraw = true;
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        BackColor = Theme.Bg;
        TabStop = true;
        Cursor = Cursors.Default;
            AccessibleName = "Map list";
    }

    private float DpiScale => DeviceDpi / 96f;
    private float LogicalWidth => ClientSize.Width / DpiScale;
    private float LogicalHeight => ClientSize.Height / DpiScale;
    private float ContentWidth => Math.Max(100f, LogicalWidth - ScrollbarWidth);

    /// <summary>Задаёт новые строки и выбранную карту; при resetScroll прокрутка сбрасывается.</summary>
    public void SetRows(IReadOnlyList<MapRow> rows, string selectedPid, bool resetScroll = false)
    {
        var oldRows = _rows;
        string oldSelected = SelectedPid;
        _rows = rows.ToList();
        SelectedPid = selectedPid;
        if (resetScroll)
        {
            _scroll = 0f;
        }
        float oldScroll = _scroll;
        RecalculateContentHeight();
        ClampScroll();
        bool scrollMoved = Math.Abs(oldScroll - _scroll) > 0.01f;
        if (resetScroll || scrollMoved || oldRows.Count != _rows.Count)
        {
            Invalidate();
            return;
        }
        // Список виртуальный: при точечном изменении (звёздочка избранного,
        // статус одной карты) перерисовываем только затронутые строки/плитки.
        int common = Math.Min(oldRows.Count, _rows.Count);
        int dirty = 0;
        var changed = new List<int>();
        for (int index = 0; index < common; index++)
        {
            if (oldRows[index].Id != _rows[index].Id || !oldRows[index].SameAs(_rows[index]))
            {
                changed.Add(index);
            }
        }
        if (oldSelected != SelectedPid)
        {
            AddIndexByPid(changed, oldRows, oldSelected);
            AddIndexByPid(changed, _rows, SelectedPid);
        }
        dirty = changed.Count;
        if (dirty == 0)
        {
            return;
        }
        if (dirty > Math.Max(4, _rows.Count / 3))
        {
            Invalidate();
            return;
        }
        foreach (int index in changed.Distinct())
        {
            InvalidateIndex(index);
        }
    }

    /// <summary>Добавляет в список индекс строки с указанным ID, если она есть.</summary>
    private static void AddIndexByPid(List<int> changed, IReadOnlyList<MapRow> rows, string pid)
    {
        for (int index = 0; index < rows.Count; index++)
        {
            if (rows[index].Id == pid)
            {
                changed.Add(index);
                return;
            }
        }
    }

    /// <summary>Перерисовывает только прямоугольник строки/плитки с данным индексом.</summary>
    private void InvalidateIndex(int index)
    {
        if (index < 0 || index >= _rows.Count || IsDisposed)
        {
            return;
        }
        var m = Metrics();
        float x;
        float y;
        float width;
        float height;
        if (m.Grid)
        {
            int row = index / m.Cols;
            int col = index % m.Cols;
            x = SidePad + col * (m.TileW + GridGap) - 3f;
            y = SidePad + row * m.Pitch - _scroll - 3f;
            width = m.TileW + 6f;
            height = m.TileH + 8f;
        }
        else
        {
            x = SidePad - 2f;
            y = SidePad + index * m.Pitch - _scroll - 2f;
            width = m.TileW + 8f;
            height = RowHeight + 8f;
        }
        float s = DpiScale;
        int left = Math.Max(0, (int)Math.Floor(x * s));
        int top = Math.Max(0, (int)Math.Floor(y * s));
        int right = Math.Min(ClientSize.Width, (int)Math.Ceiling((x + width) * s));
        int bottom = Math.Min(ClientSize.Height, (int)Math.Ceiling((y + height) * s));
        if (right > left && bottom > top)
        {
            Invalidate(new Rectangle(left, top, right - left, bottom - top));
        }
    }

    /// <summary>Меняет режим отображения и сбрасывает прокрутку в начало списка.</summary>
    public void SetMode(MapViewMode mode)
    {
        if (ViewMode == mode)
        {
            return;
        }
        ViewMode = mode;
        _scroll = 0f;
        _hover = null;
        RecalculateContentHeight();
        Invalidate();
    }

    /// <summary>Обновляет выбранную карту без перестройки списка.</summary>
    public void SetSelected(string pid)
    {
        if (SelectedPid == pid)
        {
            return;
        }
        string old = SelectedPid;
        SelectedPid = pid;
        int oldIndex = _rows.FindIndex(row => row.Id == old);
        int newIndex = _rows.FindIndex(row => row.Id == pid);
        if (oldIndex < 0 && newIndex < 0)
        {
            Invalidate();
            return;
        }
        if (oldIndex >= 0)
        {
            InvalidateIndex(oldIndex);
        }
        if (newIndex >= 0)
        {
            InvalidateIndex(newIndex);
        }
    }

    /// <summary>Сбрасывает кэш наведения после смены данных.</summary>
    public void RefreshHover()
    {
        _hover = null;
        Invalidate();
    }

    /// <summary>Перерисовывает видимые строки или плитки после смены кадра слайдшоу.</summary>
    public void RefreshMediaFrame()
    {
        if (!IsDisposed)
        {
            Invalidate();
        }
    }

    /// <summary>Вычисляет ширину плитки и количество столбцов для текущей ширины.</summary>
    private (bool Grid, int Cols, float TileW, float ImageH, float TileH, float Pitch) Metrics()
    {
        float width = ContentWidth;
        if (ViewMode == MapViewMode.List)
        {
            // Карточка тянется до полосы прокрутки: остаётся только небольшой зазор 4 px.
            return (false, 1, Math.Max(260f, width - SidePad - 1f), 0f, RowHeight, RowHeight + RowGap);
        }

        int cols = width >= 1160f ? 4 : (width >= 850f ? 3 : 2);
        float usable = Math.Max(360f, width - SidePad * 2f - GridGap * (cols - 1));
        float tileW = Math.Max(170f, (float)Math.Floor(usable / cols));
        float imageH = Math.Max(96f, (float)Math.Round(tileW * 9f / 16f));
        float tileH = imageH + 58f;
        return (true, cols, tileW, imageH, tileH, tileH + GridGap);
    }

    private void RecalculateContentHeight()
    {
        var m = Metrics();
        if (m.Grid)
        {
            int rows = (_rows.Count + m.Cols - 1) / m.Cols;
            _contentHeight = rows * m.Pitch + SidePad * 2f;
        }
        else
        {
            _contentHeight = _rows.Count * m.Pitch + SidePad * 2f;
        }
        _contentHeight = Math.Max(_contentHeight, LogicalHeight);
    }

    private void ClampScroll()
    {
        float max = Math.Max(0f, _contentHeight - LogicalHeight);
        _scroll = Math.Clamp(_scroll, 0f, max);
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        RecalculateContentHeight();
        ClampScroll();
        _hover = null;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var g = e.Graphics;
        g.Clear(Theme.Bg);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        // Чёткий ClearType без "зернистости" и утолщения букв.
        g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
        float scale = DpiScale;
        g.ScaleTransform(scale, scale);

        RecalculateContentHeight();
        ClampScroll();
        _hits.Clear();

        // Список пуст: показываем по центру заголовок и пояснение, как в прежнем интерфейсе.
        if (_rows.Count == 0)
        {
            DrawEmpty(g);
            DrawScrollbar(g);
            return;
        }

        var m = Metrics();
        if (m.Grid)
        {
            DrawGrid(g, m);
        }
        else
        {
            DrawList(g, m);
        }
        DrawScrollbar(g);
    }

    private void DrawEmpty(Graphics g)
    {
        float width = ContentWidth;
        float center = width / 2f;
        // Ширина блока всегда меньше области списка: подсказка переносится по
        // словам и целиком помещается при любой ширине окна, а не уходит
        // одной строкой за край. Высоту берём из измерения, а не фиксируем.
        float titleWidth = Math.Max(60f, Math.Min(width - 48f, 720f));
        bool hasSub = !string.IsNullOrEmpty(EmptySubtitle);
        float subWidth = Math.Max(60f, Math.Min(Math.Min(760f, width - 48f), 720f));
        var blockFlags = TextFormatFlags.HorizontalCenter | TextFormatFlags.Top | TextFormatFlags.WordBreak;
        float titleHeight = MeasureBlockHeight(EmptyTitle, FontEmptyTitle, titleWidth, blockFlags);
        float subHeight = hasSub ? MeasureBlockHeight(EmptySubtitle, FontEmptySub, subWidth, blockFlags) : 0f;
        float gap = hasSub ? 14f : 0f;
        float total = titleHeight + gap + subHeight;
        float top = Math.Max(10f, (LogicalHeight - total) / 2f);
        DrawTextBlock(g, EmptyTitle, FontEmptyTitle, Theme.Text,
            center - titleWidth / 2f, top, titleWidth, titleHeight + 2f, blockFlags);
        if (hasSub)
        {
            DrawTextBlock(g, EmptySubtitle, FontEmptySub, Theme.Sub,
                center - subWidth / 2f, top + titleHeight + gap, subWidth, subHeight + 2f, blockFlags);
        }
    }

    /// <summary>Измеряет высоту многострочного блока с переносом слов в логических пикселях.</summary>
    private float MeasureBlockHeight(string text, Font font, float width, TextFormatFlags flags)
    {
        if (string.IsNullOrEmpty(text))
        {
            return 0f;
        }
        var device = DeviceFont(font);
        int deviceWidth = Math.Max(20, (int)Math.Ceiling(width * DpiScale));
        var measured = TextRenderer.MeasureText(text, device, new Size(deviceWidth, int.MaxValue),
            flags | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.TextBoxControl);
        return Math.Max(device.Height, measured.Height + 2) / DpiScale;
    }

    private void DrawList(Graphics g, (bool Grid, int Cols, float TileW, float ImageH, float TileH, float Pitch) m)
    {
        float pitch = m.Pitch;
        float cardWidth = m.TileW;
        int start = Math.Max(0, (int)((_scroll - SidePad) / pitch));
        int end = Math.Min(_rows.Count - 1, (int)((_scroll + LogicalHeight) / pitch));
        if (end < start)
        {
            return;
        }

        using var shadowBrush = new SolidBrush(Theme.Shadow);
        using var cardBrush = new SolidBrush(Theme.Card);
        using var hoverCardBrush = new SolidBrush(Theme.CardHi);
        using var selectedBrush = new SolidBrush(Theme.Sel);
        using var fieldBrush = new SolidBrush(Theme.Field);
        using var linePen = new Pen(Theme.Line, 1f);
        using var accentPen = new Pen(Theme.Accent, 1f);
        using var hoverPen = new Pen(Theme.Accent, 1f);
        using var accentBrush = new SolidBrush(Theme.Accent);
        using var textBrush = new SolidBrush(Theme.Text);
        using var subBrush = new SolidBrush(Theme.Sub);
        using var inkBrush = new SolidBrush(Theme.Ink);
        using var updBrush = new SolidBrush(Theme.Upd);
        using var starBrush = new SolidBrush(Theme.Sub);

        for (int index = start; index <= end && index < _rows.Count; index++)
        {
            var row = _rows[index];
            float x = SidePad;
            float y = SidePad + index * pitch - _scroll;
            float right = x + cardWidth;
            float bottom = y + RowHeight;
            bool selected = row.Id == SelectedPid;
            bool rowHover = _hover is { Kind: HitKind.Row } rowHit && rowHit.Pid == row.Id;

            // Тень и подложка строки.
            g.FillRectangle(shadowBrush, x + 2f, y + 2f, cardWidth, RowHeight);
            g.FillRectangle(selected ? selectedBrush : (rowHover ? hoverCardBrush : cardBrush), x, y, cardWidth, RowHeight);
            if (selected)
            {
                g.DrawRectangle(accentPen, x, y, cardWidth, RowHeight);
                g.FillRectangle(accentBrush, x, y, 4f, RowHeight);
            }
            else if (rowHover)
            {
                g.DrawRectangle(hoverPen, x, y, cardWidth, RowHeight);
            }
            else
            {
                g.DrawRectangle(linePen, x, y, cardWidth, RowHeight);
            }
            _hits.Add(new HitRegion(new RectangleF(x, y, cardWidth, RowHeight), HitKind.Row, row.Id));

            // Звезда избранного: отдельная кликабельная область слева.
            var starRect = new RectangleF(x + 8f, y + 18f, 34f, RowHeight - 32f);
            bool starHover = _hover is { Kind: HitKind.Star } h && h.Pid == row.Id;
            g.FillRectangle(starHover ? cardBrush : fieldBrush, starRect);
            g.DrawRectangle(linePen, starRect.X, starRect.Y, starRect.Width, starRect.Height);
            using (var brush = new SolidBrush(row.Favorite ? Theme.Upd : Theme.Sub))
            {
                DrawText(g, row.Favorite ? "★" : "☆", FontStar, brush,
                    starRect.X, starRect.Y - 1f, starRect.Width, starRect.Height, StringAlignment.Center);
            }
            _hits.Add(new HitRegion(starRect, HitKind.Star, row.Id));

            // Миниатюра текущего медиа карты: обложка, кадр или радар.
            var thumbRect = new RectangleF(x + 48f, y + 10f, 88f, RowHeight - 20f);
            // Провайдер берёт текущий кадр слайдшоу; row.Preview остаётся запасным
            // вариантом, если список используется без живого провайдера.
            Image? preview = ThumbnailProvider?.Invoke(row.Id, 88, (int)thumbRect.Height) ?? row.Preview;
            if (preview is not null)
            {
                var oldMode = g.InterpolationMode;
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.DrawImage(preview, thumbRect);
                g.InterpolationMode = oldMode;
                g.DrawRectangle(linePen, thumbRect.X, thumbRect.Y, thumbRect.Width, thumbRect.Height);
            }
            else
            {
                DrawThumbnailPlaceholder(g, thumbRect);
            }

            // Метка состояния справа сверху.
            var stateColor = Theme.StatusColor(row.StatusKey);
            float statusW = MeasureWidth(g, row.StatusText, FontChip) + 16f;
            float statusX = right - 12f - statusW;
            using (var stateBrush = new SolidBrush(stateColor))
            {
                g.FillRectangle(stateBrush, statusX, y + 10f, statusW, 20f);
            }
            DrawText(g, row.StatusText, FontChip, inkBrush, statusX, y + 10f, statusW, 20f, StringAlignment.Center);

            // Название и метка режима.
            float contentX = x + 148f;
            float contentRight = statusX - 8f;
            string modeText = string.IsNullOrEmpty(row.ModeText) ? row.ModeKey : row.ModeText;
            float chipW = MeasureWidth(g, modeText, FontChip) + 14f;
            using (var modeBrush = new SolidBrush(Theme.ModeColor(row.ModeKey)))
            {
                g.FillRectangle(modeBrush, contentX, y + 11f, chipW, 19f);
            }
            DrawText(g, modeText, FontChip, inkBrush, contentX, y + 11f, chipW, 19f, StringAlignment.Center);
            float titleX = contentX + chipW + 8f;
            float titleW = Math.Max(40f, contentRight - titleX);
            DrawText(g, !string.IsNullOrEmpty(row.Title) ? row.Title : (row.ShowId ? $"ID {row.Id}" : row.MapNameText),
                FontTitle, textBrush, titleX, y + 9f, titleW, 23f, StringAlignment.Near, trim: true);

            // Вторая строка под режимом: игра цветом, затем внутреннее имя карты и размер.
            float mapStart = contentX;
            if (!string.IsNullOrEmpty(row.GameText))
            {
                float gameWidth = MeasureWidth(g, row.GameText, FontChip);
                using var gameBrush = new SolidBrush(Theme.GameColor(row.GameKey));
                DrawText(g, row.GameText, FontChip, gameBrush, contentX, y + 42f, gameWidth + 2f, 20f, StringAlignment.Near);
                mapStart = contentX + gameWidth + 9f;
            }
            float sizeW = string.IsNullOrEmpty(row.SizeText) ? 0f : MeasureWidth(g, row.SizeText, FontSmall);
            float weightRight = right - 12f;
            float mapWidth = Math.Max(40f, weightRight - sizeW - 10f - mapStart);
            using (var mapBrush = new SolidBrush(row.HasMapName ? Theme.Accent : Theme.Sub))
            {
                DrawText(g, row.MapNameText, FontMono, mapBrush, mapStart, y + 42f, mapWidth, 20f,
                    StringAlignment.Near, trim: true);
            }
            if (!string.IsNullOrEmpty(row.SizeText))
            {
                DrawText(g, row.SizeText, FontSmall, subBrush, weightRight - sizeW, y + 42f, sizeW, 20f,
                    StringAlignment.Far);
            }
        }
    }

    private void DrawGrid(Graphics g, (bool Grid, int Cols, float TileW, float ImageH, float TileH, float Pitch) m)
    {
        float pitch = m.Pitch;
        int startRow = Math.Max(0, (int)((_scroll - SidePad) / pitch));
        int endRow = Math.Min((_rows.Count + m.Cols - 1) / m.Cols - 1, (int)((_scroll + LogicalHeight) / pitch));
        if (endRow < startRow)
        {
            return;
        }

        using var shadowBrush = new SolidBrush(Theme.Shadow);
        using var cardBrush = new SolidBrush(Theme.Card);
        using var textBrush = new SolidBrush(Theme.Text);
        using var subBrush = new SolidBrush(Theme.Sub);
        using var inkBrush = new SolidBrush(Theme.Ink);
        using var accentBrush = new SolidBrush(Theme.Accent);
        using var linePen = new Pen(Theme.Line, 1f);
        using var accentPen = new Pen(Theme.Accent, 1f);
        using var selectedTilePen = new Pen(Theme.Accent, 2f);
        using var hoverTilePen = new Pen(Theme.AccentHi, 2f);

        for (int rowIndex = startRow; rowIndex <= endRow; rowIndex++)
        {
            for (int column = 0; column < m.Cols; column++)
            {
                int index = rowIndex * m.Cols + column;
                if (index >= _rows.Count)
                {
                    break;
                }
                var row = _rows[index];
                float x = SidePad + column * (m.TileW + GridGap);
                float y = SidePad + rowIndex * pitch - _scroll;
                float right = x + m.TileW;
                float bottom = y + m.TileH;
                float imageBottom = y + m.ImageH;
                bool selected = row.Id == SelectedPid;
                bool tileHover = _hover is { Kind: HitKind.Tile } tileHit && tileHit.Pid == row.Id;

                // Тень, обложка или заглушка, нижняя плашка и цветная линия состояния.
                g.FillRectangle(shadowBrush, x + 2f, y + 3f, m.TileW, m.TileH);
                Image? thumb = ThumbnailProvider?.Invoke(row.Id, (int)Math.Round(m.TileW), (int)Math.Round(m.ImageH));
                if (thumb is not null)
                {
                    g.DrawImage(thumb, x, y, m.TileW, m.ImageH);
                }
                else
                {
                    DrawPlaceholder(g, x, y, m.TileW, m.ImageH);
                }
                g.FillRectangle(cardBrush, x, imageBottom, m.TileW, bottom - imageBottom);
                var stateColor = Theme.StatusColor(row.StatusKey);
                using (var stateBrush = new SolidBrush(stateColor))
                {
                    g.FillRectangle(stateBrush, x, imageBottom, m.TileW, 2f);
                }
                g.DrawRectangle(linePen, x, y, m.TileW, m.TileH);

                // Метки состояния и режима поверх обложки.
                float statusW = MeasureWidth(g, row.StatusText, FontChip) + 14f;
                using (var stateBrush = new SolidBrush(stateColor))
                {
                    g.FillRectangle(stateBrush, x + 9f, y + 9f, statusW, 20f);
                }
                DrawText(g, row.StatusText, FontChip, inkBrush, x + 9f, y + 9f, statusW, 20f, StringAlignment.Center);
                string modeText = string.IsNullOrEmpty(row.ModeText) ? row.ModeKey : row.ModeText;
                float chipW = MeasureWidth(g, modeText, FontChip) + 14f;
                using (var modeBrush = new SolidBrush(Theme.ModeColor(row.ModeKey)))
                {
                    g.FillRectangle(modeBrush, right - 9f - chipW, y + 9f, chipW, 20f);
                }
                DrawText(g, modeText, FontChip, inkBrush, right - 9f - chipW, y + 9f, chipW, 20f, StringAlignment.Center);

                // Игра в плитке: цветная метка в правом нижнем углу обложки.
                if (!string.IsNullOrEmpty(row.GameText))
                {
                    float gameW = MeasureWidth(g, row.GameText, FontChip) + 14f;
                    float gameX = right - 9f - gameW;
                    float gameY = imageBottom - 9f - 20f;
                    using var gameBrush = new SolidBrush(Theme.GameColor(row.GameKey));
                    g.FillRectangle(gameBrush, gameX, gameY, gameW, 20f);
                    DrawText(g, row.GameText, FontChip, inkBrush, gameX, gameY, gameW, 20f, StringAlignment.Center);
                }

                // Кнопка "Подробнее" в правом нижнем углу плитки.
                const float actionW = 84f;
                const float actionH = 28f;
                float actionX = right - 9f - actionW;
                float actionY = imageBottom + 15f;
                var actionRect = new RectangleF(actionX, actionY, actionW, actionH);
                bool detailsHover = _hover is { Kind: HitKind.Details } dh && dh.Pid == row.Id;
                using (var buttonBrush = new SolidBrush(detailsHover ? Theme.AccentHi : Theme.Btn))
                {
                    g.FillRectangle(buttonBrush, actionRect);
                }
                DrawText(g, DetailsText, FontButton, detailsHover ? inkBrush : textBrush,
                    actionX, actionY + 1f, actionW, actionH - 1f, StringAlignment.Center);

                // Заголовок и внутреннее имя карты в нижней плашке.
                float textRight = actionX - 8f;
                using (var titleBrush = new SolidBrush(Theme.Text))
                {
                    DrawText(g, !string.IsNullOrEmpty(row.Title) ? row.Title : (row.ShowId ? $"ID {row.Id}" : row.MapNameText),
                        FontTileTitle, titleBrush, x + 11f, imageBottom + 9f, Math.Max(20f, textRight - (x + 11f)), 22f,
                        StringAlignment.Near, trim: true);
                }
                using (var mapBrush = new SolidBrush(row.HasMapName ? Theme.Accent : Theme.Sub))
                {
                    DrawText(g, row.MapNameText, FontTileSub, mapBrush, x + 11f, imageBottom + 34f,
                        Math.Max(20f, textRight - (x + 11f)), 20f, StringAlignment.Near, trim: true);
                }

                // Подсветка плитки: выбранная - акцентная рамка, под указателем - ярче.
                if (selected)
                {
                    g.DrawRectangle(selectedTilePen, x + 1f, y + 1f, m.TileW - 2f, m.TileH - 2f);
                }
                else if (tileHover)
                {
                    g.DrawRectangle(hoverTilePen, x + 1f, y + 1f, m.TileW - 2f, m.TileH - 2f);
                }

                // Сначала плитка, затем кнопка: при проверке с конца списка
                // кнопка "Подробнее" получает приоритет над всей плиткой.
                _hits.Add(new HitRegion(new RectangleF(x, y, m.TileW, m.TileH), HitKind.Tile, row.Id));
                _hits.Add(new HitRegion(actionRect, HitKind.Details, row.Id));
            }
        }
    }

    /// <summary>Рисует заглушку обложки, если превью ещё не загружено.</summary>
    private void DrawThumbnailPlaceholder(Graphics g, RectangleF rect)
    {
        using var background = new SolidBrush(Theme.Field);
        g.FillRectangle(background, rect);
        using var line = new Pen(Theme.Line, 1f);
        g.DrawRectangle(line, rect.X, rect.Y, rect.Width - 1f, rect.Height - 1f);
        // Небольшой нейтральный знак изображения, пока обложка или кадр ещё не загружены.
        using var icon = new Pen(Theme.Miss, 1.4f);
        float cx = rect.X + rect.Width / 2f;
        float cy = rect.Y + rect.Height / 2f;
        g.DrawRectangle(icon, cx - 12f, cy - 9f, 24f, 18f);
        g.DrawLines(icon, new[]
        {
            new PointF(cx - 9f, cy + 5f), new PointF(cx - 2f, cy - 2f),
            new PointF(cx + 3f, cy + 3f), new PointF(cx + 7f, cy - 1f), new PointF(cx + 10f, cy + 5f),
        });
    }

    /// <summary>Рисует заглушку обложки, если превью ещё не загружено.</summary>
    private void DrawPlaceholder(Graphics g, float x, float y, float width, float height)
    {
        using var background = new SolidBrush(Theme.Field);
        g.FillRectangle(background, x, y, width, height);
        // Полосы с плавным изменением оттенка создают узнаваемый фон-заглушку.
        for (int band = 0; band < height; band += Math.Max(4, (int)(height / 12)))
        {
            int shade = 22 + (int)(20 * band / Math.Max(1f, height));
            using var pen = new Pen(Color.FromArgb(shade, shade + 20, shade + 34), 1f);
            g.DrawLine(pen, x + 1f, y + band, x + width - 2f, y + band);
        }
        using var border = new Pen(Theme.Line, 1f);
        g.DrawRectangle(border, x, y, width - 1f, height - 1f);
        using var brandBrush = new SolidBrush(Theme.Accent);
        using var subBrush = new SolidBrush(Theme.Sub);
        float brandSize = Math.Max(11f, Math.Min(16f, width / 18f));
        using var brandFont = new Font("Segoe UI", brandSize, FontStyle.Bold, GraphicsUnit.Pixel);
        DrawText(g, BrandText, brandFont, brandBrush, x, y + height / 2f - 24f, width, 22f, StringAlignment.Center);
        DrawText(g, NoPreviewText, FontSmall, subBrush, x, y + height / 2f + 2f, width, 18f, StringAlignment.Center);
    }

    private void DrawScrollbar(Graphics g)
    {
        float width = ContentWidth;
        float viewHeight = LogicalHeight;
        if (_contentHeight <= viewHeight + 0.5f)
        {
            return;
        }

        float trackX = width + 3f;
        float trackWidth = 7f;
        float thumbHeight = Math.Max(30f, viewHeight * viewHeight / _contentHeight);
        float maxScroll = _contentHeight - viewHeight;
        float thumbY = maxScroll > 0 ? (viewHeight - thumbHeight) * (_scroll / maxScroll) : 0f;
        // Полоса прокрутки: тёмный желоб и более светлый бегунок.
        using (var track = new SolidBrush(Theme.Bg))
        {
            g.FillRectangle(track, trackX, 0f, trackWidth, viewHeight);
        }
        using (var thumb = new SolidBrush(_dragging ? Theme.Accent : (_scrollbarHover ? Theme.BtnHi : Theme.Btn)))
        {
            g.FillRectangle(thumb, trackX, thumbY, trackWidth, thumbHeight);
        }
    }

    /// <summary>Точка попадания под указателем с учётом обратного порядка отрисовки.</summary>
    private HitRegion? HitAt(Point client)
    {
        float x = client.X / DpiScale;
        float y = client.Y / DpiScale;
        for (int index = _hits.Count - 1; index >= 0; index--)
        {
            if (_hits[index].Rect.Contains(x, y))
            {
                return _hits[index];
            }
        }
        return null;
    }

    private bool InScrollbar(Point client)
    {
        float x = client.X / DpiScale;
        return x >= ContentWidth && _contentHeight > LogicalHeight + 0.5f;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        _mouse = e.Location;
        if (_dragging)
        {
            float viewHeight = LogicalHeight;
            float thumbHeight = Math.Max(30f, viewHeight * viewHeight / _contentHeight);
            float maxScroll = Math.Max(1f, _contentHeight - viewHeight);
            float trackRange = Math.Max(1f, viewHeight - thumbHeight);
            float targetY = e.Y / DpiScale - _dragOffset;
            _scroll = Math.Clamp(targetY / trackRange * maxScroll, 0f, maxScroll);
            Invalidate();
            return;
        }

        bool sbHover = InScrollbar(e.Location);
        HitRegion? hit = sbHover ? null : HitAt(e.Location);
        if (!Equals(_hover, hit) || sbHover != _scrollbarHover)
        {
            _hover = hit;
            _scrollbarHover = sbHover;
            Invalidate();
        }
        var cursor = sbHover || hit is not null
            ? Cursors.Hand
            : Cursors.Default;
        if (Cursor != cursor)
        {
            Cursor = cursor;
        }
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (_hover is not null || _scrollbarHover)
        {
            _hover = null;
            _scrollbarHover = false;
            Invalidate();
        }
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        Focus();
        if (e.Button != MouseButtons.Left)
        {
            return;
        }

        // Нажатие на полосу прокрутки начинает перетаскивание бегунка.
        if (InScrollbar(e.Location))
        {
            float viewHeight = LogicalHeight;
            float thumbHeight = Math.Max(30f, viewHeight * viewHeight / _contentHeight);
            float maxScroll = Math.Max(1f, _contentHeight - viewHeight);
            float thumbY = (viewHeight - thumbHeight) * (_scroll / maxScroll);
            float y = e.Y / DpiScale;
            if (y >= thumbY && y <= thumbY + thumbHeight)
            {
                _dragOffset = y - thumbY;
            }
            else
            {
                // Клик по желобу перемещает бегунок к указателю.
                _dragOffset = thumbHeight / 2f;
                _scroll = Math.Clamp((y - _dragOffset) / Math.Max(1f, viewHeight - thumbHeight) * maxScroll, 0f, maxScroll);
            }
            _dragging = true;
            Invalidate();
            return;
        }

        var hit = HitAt(e.Location);
        if (hit is null)
        {
            return;
        }
        switch (hit.Value.Kind)
        {
            case HitKind.Star:
                FavoriteToggled?.Invoke(hit.Value.Pid);
                break;
            case HitKind.Row:
                SelectionChanged?.Invoke(hit.Value.Pid);
                break;
            case HitKind.Details:
                DetailsRequested?.Invoke(hit.Value.Pid);
                break;
            case HitKind.Tile:
                DetailsRequested?.Invoke(hit.Value.Pid);
                break;
        }
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (_dragging)
        {
            _dragging = false;
            Invalidate();
        }
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        int steps = e.Delta / 120;
        if (steps == 0)
        {
            steps = e.Delta > 0 ? 1 : -1;
        }
        _scroll -= steps * 72f;
        ClampScroll();
        Invalidate();
    }

    protected override void OnMouseDoubleClick(MouseEventArgs e)
    {
        base.OnMouseDoubleClick(e);
        if (e.Button != MouseButtons.Left)
        {
            return;
        }
        var hit = HitAt(e.Location);
        if (hit is { Kind: HitKind.Row })
        {
            DetailsRequested?.Invoke(hit.Value.Pid);
        }
    }

    protected override bool IsInputKey(Keys keyData)
    {
        // Стрелки, PageUp/PageDown и Home/End должны прокручивать список,
        // даже если фокус находится на самом элементе списка.
        return keyData is Keys.Up or Keys.Down or Keys.PageUp or Keys.PageDown or Keys.Home or Keys.End
            || base.IsInputKey(keyData);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        float page = Math.Max(RowHeight, LogicalHeight - RowHeight);
        switch (e.KeyCode)
        {
            case Keys.Up:
                _scroll -= 72f;
                break;
            case Keys.Down:
                _scroll += 72f;
                break;
            case Keys.PageUp:
                _scroll -= page;
                break;
            case Keys.PageDown:
                _scroll += page;
                break;
            case Keys.Home:
                _scroll = 0f;
                break;
            case Keys.End:
                _scroll = float.MaxValue;
                break;
            default:
                return;
        }
        ClampScroll();
        Invalidate();
        e.Handled = true;
    }

    /// <summary>Переводит логический прямоугольник в пиксели устройства для GDI-текста.</summary>
    private Rectangle ToDevice(float x, float y, float width, float height)
    {
        float s = DpiScale;
        return new Rectangle(
            (int)Math.Round(x * s), (int)Math.Round(y * s),
            Math.Max(1, (int)Math.Round(width * s)), Math.Max(1, (int)Math.Round(height * s)));
    }

    /// <summary>Возвращает шрифт нужного размера для текущего DPI (с кэшем на время отрисовки).</summary>
    private Font DeviceFont(Font font)
    {
        int percent = (int)Math.Round(DpiScale * 100);
        if (percent != _fontScalePercent)
        {
            foreach (var pair in _deviceFonts)
            {
                if (!ReferenceEquals(pair.Key, pair.Value))
                {
                    pair.Value.Dispose();
                }
            }
            _deviceFonts.Clear();
            _fontScalePercent = percent;
        }
        if (_fontScalePercent == 100)
        {
            return font;
        }
        if (_deviceFonts.TryGetValue(font, out var cached))
        {
            return cached;
        }
        var scaled = new Font(font.FontFamily, font.Size * DpiScale, font.Style, GraphicsUnit.Pixel);
        _deviceFonts[font] = scaled;
        return scaled;
    }

    /// <summary>Ширина строки в пикселях логической системы координат.</summary>
    private float MeasureWidth(Graphics g, string text, Font font)
    {
        if (string.IsNullOrEmpty(text))
        {
            return 0f;
        }
        var measured = TextRenderer.MeasureText(g, text, DeviceFont(font), new Size(4000, 200),
            TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
        return measured.Width / DpiScale;
    }

    /// <summary>
    /// Рисует строку через GDI (TextRenderer) с чётким ClearType. Для длинных
    /// названий включается обрезка с многоточием, чтобы текст не выходил за границы.
    /// </summary>
    private void DrawText(Graphics g, string text, Font font, Brush brush,
        float x, float y, float width, float height, StringAlignment align, bool trim = false)
    {
        var color = brush is SolidBrush solid ? solid.Color : Theme.Text;
        var flags = TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix |
                    TextFormatFlags.NoPadding | TextFormatFlags.SingleLine;
        flags |= align switch
        {
            StringAlignment.Center => TextFormatFlags.HorizontalCenter,
            StringAlignment.Far => TextFormatFlags.Right,
            _ => TextFormatFlags.Left,
        };
        if (trim)
        {
            flags |= TextFormatFlags.EndEllipsis;
        }
        TextRenderer.DrawText(g, text ?? "", DeviceFont(font), ToDevice(x, y, width, height), color, flags);
    }

    /// <summary>Рисует многострочный текст с переносом слов в logical-координатах.</summary>
    private void DrawTextBlock(Graphics g, string text, Font font, Color color,
        float x, float y, float width, float height, TextFormatFlags flags)
    {
        TextRenderer.DrawText(g, text ?? "", DeviceFont(font), ToDevice(x, y, width, height), color,
            flags | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.TextBoxControl);
    }
}
