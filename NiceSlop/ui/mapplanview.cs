using System.Drawing.Drawing2D;
using NiceSlop.Core;

namespace NiceSlop.UI;

/// <summary>Точка сущности на 2D-плане карты.</summary>
public sealed class MapPlanPoint
{
    public string Key { get; init; } = "";
    public string ClassName { get; init; } = "";
    public string TargetName { get; init; } = "";
    public float X { get; init; }
    public float Y { get; init; }
    public float Z { get; init; }
}

/// <summary>
/// Простой 2D-план карты: радар из VPK как фон и точки сущностей по мировым координатам.
/// Рисуется средствами WinForms, без 3D-рендера.
/// </summary>
public sealed class MapPlanView : Control
{
    private readonly List<MapPlanPoint> _points = new();
    private readonly List<PointF> _screenPoints = new();
    private Image? _background;
    private MapOverview? _overview;
    private RectangleF _mapRect;
    private bool _useOverview;
    private float _minX, _maxX, _minY, _maxY;
    private string _selectedKey = "";
    private string _hoverKey = "";
    private int _hoverIndex = -1;
    private string _emptyText = "Нет сущностей с координатами";

    public event Action<string>? EntityClicked;
    public event Action<string>? EntityHovered;

    public int PointCount => _points.Count;
    public bool HasBackground => _background is not null;
    public string SelectedKey => _selectedKey;
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public string EmptyText
    {
        get => _emptyText;
        set
        {
            if (string.Equals(_emptyText, value, StringComparison.Ordinal))
            {
                return;
            }
            _emptyText = value;
            Invalidate();
        }
    }

    public MapPlanView()
    {
        DoubleBuffered = true;
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        BackColor = Theme.Field;
        ForeColor = Theme.Text;
        TabStop = true;
    }

    public void SetData(IEnumerable<MapPlanPoint> points, Image? background, MapOverview? overview)
    {
        _points.Clear();
        _points.AddRange(points);
        _background = background;
        _overview = overview;
        _hoverIndex = -1;
        _hoverKey = "";
        if (_points.Count > 0)
        {
            _minX = _points.Min(point => point.X);
            _maxX = _points.Max(point => point.X);
            _minY = _points.Min(point => point.Y);
            _maxY = _points.Max(point => point.Y);
        }
        else
        {
            _minX = _maxX = _minY = _maxY = 0;
        }
        Recalculate();
        Invalidate();
    }

    public void SetSelected(string key)
    {
        if (string.Equals(_selectedKey, key, StringComparison.Ordinal))
        {
            return;
        }
        _selectedKey = key ?? "";
        Invalidate();
    }

    public void SetBackground(Image? background, MapOverview? overview)
    {
        _background = background;
        _overview = overview;
        Recalculate();
        Invalidate();
    }

    public IEnumerable<MapPlanPoint> Points => _points;

    public bool TryGetScreenPoint(string key, out PointF point)
    {
        for (var index = 0; index < _points.Count; index++)
        {
            if (string.Equals(_points[index].Key, key, StringComparison.Ordinal))
            {
                point = index < _screenPoints.Count ? _screenPoints[index] : PointF.Empty;
                return index < _screenPoints.Count;
            }
        }
        point = PointF.Empty;
        return false;
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        Recalculate();
    }

    private void Recalculate()
    {
        _screenPoints.Clear();
        if (Width <= 2 || Height <= 2)
        {
            return;
        }
        var padding = 18f;
        _mapRect = new RectangleF(padding, padding, Math.Max(1, Width - padding * 2), Math.Max(1, Height - padding * 2));
        if (_background is not null)
        {
            var scale = Math.Min((Width - padding * 2) / _background.Width, (Height - padding * 2) / _background.Height);
            if (scale > 0)
            {
                var w = _background.Width * scale;
                var h = _background.Height * scale;
                _mapRect = new RectangleF((Width - w) / 2f, (Height - h) / 2f, w, h);
            }
        }
        _useOverview = _background is not null && _overview is not null;
        if (_useOverview)
        {
            foreach (var point in _points)
            {
                var imagePoint = _overview!.WorldToImage(new System.Numerics.Vector3(point.X, point.Y, point.Z),
                    _background!.Width, _background.Height);
                if (imagePoint is null)
                {
                    _screenPoints.Add(PointF.Empty);
                    continue;
                }
                _screenPoints.Add(new PointF(
                    _mapRect.X + imagePoint.Value.X / _background.Width * _mapRect.Width,
                    _mapRect.Y + imagePoint.Value.Y / _background.Height * _mapRect.Height));
            }
            return;
        }
        var worldWidth = Math.Max(1f, _maxX - _minX);
        var worldHeight = Math.Max(1f, _maxY - _minY);
        var fit = Math.Min(_mapRect.Width / worldWidth, _mapRect.Height / worldHeight);
        var offsetX = _mapRect.X + (_mapRect.Width - worldWidth * fit) / 2f;
        var offsetY = _mapRect.Y + (_mapRect.Height - worldHeight * fit) / 2f;
        foreach (var point in _points)
        {
            _screenPoints.Add(new PointF(
                offsetX + (point.X - _minX) * fit,
                offsetY + (_maxY - point.Y) * fit));
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var graphics = e.Graphics;
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        graphics.Clear(Theme.Field);
        if (_background is not null)
        {
            graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
            graphics.DrawImage(_background, _mapRect);
        }
        else
        {
            using var gridPen = new Pen(Theme.Line, 1f) { DashStyle = DashStyle.Dot };
            for (var x = 48f; x < Width; x += 48f)
            {
                graphics.DrawLine(gridPen, x, 0, x, Height);
            }
            for (var y = 48f; y < Height; y += 48f)
            {
                graphics.DrawLine(gridPen, 0, y, Width, y);
            }
        }
        if (_points.Count == 0 && _background is null)
        {
            using var emptyBrush = new SolidBrush(Theme.Sub);
            var emptyText = string.IsNullOrEmpty(EmptyText) ? " " : EmptyText;
            var size = TextRenderer.MeasureText(emptyText, Theme.Small);
            TextRenderer.DrawText(graphics, emptyText, Theme.Small,
                new Point((Width - size.Width) / 2, (Height - size.Height) / 2), Theme.Sub,
                TextFormatFlags.NoPadding);
        }
        for (var index = 0; index < _points.Count && index < _screenPoints.Count; index++)
        {
            var point = _points[index];
            var screen = _screenPoints[index];
            if (screen.IsEmpty || float.IsNaN(screen.X) || float.IsNaN(screen.Y) ||
                screen.X < _mapRect.Left - 4 || screen.X > _mapRect.Right + 4 ||
                screen.Y < _mapRect.Top - 4 || screen.Y > _mapRect.Bottom + 4)
            {
                continue;
            }
            var selected = string.Equals(point.Key, _selectedKey, StringComparison.Ordinal);
            var hovered = string.Equals(point.Key, _hoverKey, StringComparison.Ordinal);
            var color = ColorForClass(point.ClassName);
            var radius = selected ? 5.5f : (hovered ? 4.5f : 2.8f);
            using var fill = new SolidBrush(selected ? Theme.AccentHi : color);
            graphics.FillEllipse(fill, screen.X - radius, screen.Y - radius, radius * 2, radius * 2);
            if (selected || hovered)
            {
                using var pen = new Pen(selected ? Color.White : Theme.Text, selected ? 1.8f : 1f);
                graphics.DrawEllipse(pen, screen.X - radius - 1.5f, screen.Y - radius - 1.5f,
                    (radius + 1.5f) * 2, (radius + 1.5f) * 2);
            }
            if (selected || hovered)
            {
                var label = string.IsNullOrWhiteSpace(point.TargetName)
                    ? point.ClassName
                    : point.ClassName + " | " + point.TargetName;
                var textSize = TextRenderer.MeasureText(label, Theme.Small);
                var labelX = Math.Min(Width - textSize.Width - 8, Math.Max(4, screen.X + 8));
                var labelY = Math.Max(4, screen.Y - textSize.Height - 4);
                using var labelBack = new SolidBrush(Color.FromArgb(220, Theme.Head));
                graphics.FillRectangle(labelBack, labelX - 3, labelY - 1, textSize.Width + 8, textSize.Height + 4);
                TextRenderer.DrawText(graphics, label, Theme.Small, new Point((int)labelX, (int)labelY), Theme.Text,
                    TextFormatFlags.NoPadding);
            }
        }
        using var border = new Pen(Theme.Panel, 1f);
        graphics.DrawRectangle(border, 0, 0, Width - 1, Height - 1);
    }

    private static Color ColorForClass(string className)
    {
        var name = (className ?? "").ToLowerInvariant();
        if (name.StartsWith("trigger_", StringComparison.Ordinal))
        {
            return Theme.Orange;
        }
        if (name.StartsWith("logic_", StringComparison.Ordinal) || name.StartsWith("math_", StringComparison.Ordinal))
        {
            return Theme.Accent;
        }
        if (name.StartsWith("info_player", StringComparison.Ordinal) || name.StartsWith("func_buyzone", StringComparison.Ordinal))
        {
            return Theme.Ok;
        }
        if (name.StartsWith("weapon_", StringComparison.Ordinal))
        {
            return Theme.Zm;
        }
        if (name.StartsWith("func_", StringComparison.Ordinal) || name.StartsWith("prop_", StringComparison.Ordinal))
        {
            return HexSoft("#d6b36a");
        }
        if (name.StartsWith("env_", StringComparison.Ordinal) || name.StartsWith("light", StringComparison.Ordinal))
        {
            return HexSoft("#c792ea");
        }
        return Theme.Text;
    }

    private static Color HexSoft(string value) => ColorTranslator.FromHtml(value);

    private int HitTest(Point location)
    {
        var best = -1;
        var bestDistance = 10f * 10f;
        for (var index = 0; index < _points.Count && index < _screenPoints.Count; index++)
        {
            var screen = _screenPoints[index];
            if (screen.IsEmpty)
            {
                continue;
            }
            var dx = screen.X - location.X;
            var dy = screen.Y - location.Y;
            var distance = dx * dx + dy * dy;
            if (distance <= bestDistance)
            {
                bestDistance = distance;
                best = index;
            }
        }
        return best;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var index = HitTest(e.Location);
        var key = index >= 0 ? _points[index].Key : "";
        if (!string.Equals(key, _hoverKey, StringComparison.Ordinal))
        {
            _hoverIndex = index;
            _hoverKey = key;
            Cursor = index >= 0 ? Cursors.Hand : Cursors.Default;
            Invalidate();
            EntityHovered?.Invoke(key);
        }
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (_hoverKey.Length > 0)
        {
            _hoverIndex = -1;
            _hoverKey = "";
            Cursor = Cursors.Default;
            Invalidate();
            EntityHovered?.Invoke("");
        }
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left)
        {
            return;
        }
        var index = HitTest(e.Location);
        if (index >= 0)
        {
            Focus();
            _selectedKey = _points[index].Key;
            Invalidate();
            EntityClicked?.Invoke(_selectedKey);
        }
    }
}
