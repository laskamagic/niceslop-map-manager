using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Xml.Linq;

namespace NiceSlop.EmojiRender;

/// <summary>Растровое изображение, полученное из SVG.</summary>
public sealed class SvgRaster
{
    public int Width { get; init; }
    public int Height { get; init; }
    public byte[] Pixels { get; init; } = Array.Empty<byte>();
}

/// <summary>
/// Небольшой растеризатор SVG для иконок карт CS2: поддержаны path, rect, circle,
/// ellipse, polygon, polyline, line, группа g, базовые transform, заливка и обводка.
/// Иконки рисуются через WPF Geometry, без дополнительных библиотек.
/// </summary>
public static class SvgRenderer
{
    private static readonly Regex TransformRegex = new(
        "([a-zA-Z]+)\\s*\\(([^)]*)\\)", RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private sealed class SvgStyle
    {
        public string Fill { get; init; } = "#000000";
        public double FillOpacity { get; init; } = 1.0;
        public string Stroke { get; init; } = "none";
        public double StrokeOpacity { get; init; } = 1.0;
        public double StrokeWidth { get; init; } = 1.0;
        public double Opacity { get; init; } = 1.0;
    }

    public static SvgRaster? Render(byte[] svgData, int width, int height)
    {
        if (svgData is null || svgData.Length == 0 || width <= 0 || height <= 0)
        {
            return null;
        }
        try
        {
            var root = XDocument.Parse(Encoding.UTF8.GetString(svgData)).Root;
            if (root is null)
            {
                return null;
            }
            double viewBoxX = 0, viewBoxY = 0, viewBoxWidth = 0, viewBoxHeight = 0;
            var viewBox = root.Attribute("viewBox")?.Value;
            if (!string.IsNullOrWhiteSpace(viewBox))
            {
                var parts = viewBox.Split(new[] { ' ', ',', '\t', '\r', '\n' },
                    StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length >= 4 &&
                    double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var vx) &&
                    double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var vy) &&
                    double.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var vw) &&
                    double.TryParse(parts[3], NumberStyles.Float, CultureInfo.InvariantCulture, out var vh))
                {
                    viewBoxX = vx;
                    viewBoxY = vy;
                    viewBoxWidth = vw;
                    viewBoxHeight = vh;
                }
            }
            if (viewBoxWidth <= 0)
            {
                viewBoxWidth = ParseLength(root.Attribute("width")?.Value);
            }
            if (viewBoxHeight <= 0)
            {
                viewBoxHeight = ParseLength(root.Attribute("height")?.Value);
            }
            if (viewBoxWidth <= 0 || viewBoxHeight <= 0)
            {
                viewBoxWidth = 100;
                viewBoxHeight = 100;
            }
            var visual = new DrawingVisual();
            using (var context = visual.RenderOpen())
            {
                double scale = Math.Min(width / viewBoxWidth, height / viewBoxHeight);
                double offsetX = (width - viewBoxWidth * scale) / 2.0 - viewBoxX * scale;
                double offsetY = (height - viewBoxHeight * scale) / 2.0 - viewBoxY * scale;
                context.PushTransform(new TranslateTransform(offsetX, offsetY));
                context.PushTransform(new ScaleTransform(scale, scale));
                DrawElement(context, root, new SvgStyle(), isRoot: true);
                context.Pop();
                context.Pop();
            }
            var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(visual);
            var stride = width * 4;
            var pixels = new byte[stride * height];
            bitmap.CopyPixels(pixels, stride, 0);
            return new SvgRaster { Width = width, Height = height, Pixels = pixels };
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static void DrawElement(DrawingContext context, XElement element, SvgStyle inherited, bool isRoot = false)
    {
        var name = element.Name.LocalName;
        if (name is "defs" or "title" or "desc" or "style" or "metadata" or "clipPath" or "mask")
        {
            return;
        }
        var style = BuildStyle(element, inherited);
        Matrix? transform = ParseTransform(element.Attribute("transform")?.Value);
        if (transform is not null)
        {
            context.PushTransform(new MatrixTransform(transform.Value));
        }
        if (name is "svg" or "g")
        {
            foreach (var child in element.Elements())
            {
                DrawElement(context, child, style);
            }
        }
        else if (name == "use")
        {
            // Ссылки на defs в иконках карт не встречаются; такие элементы пропускаются.
        }
        else
        {
            var geometry = BuildGeometry(element, name);
            if (geometry is not null)
            {
                var fillBrush = CreateBrush(style.Fill, style.FillOpacity * style.Opacity);
                Pen? pen = null;
                var strokeBrush = CreateBrush(style.Stroke, style.StrokeOpacity * style.Opacity);
                if (strokeBrush is not null && style.StrokeWidth > 0)
                {
                    pen = new Pen(strokeBrush, style.StrokeWidth);
                }
                if (fillBrush is not null || pen is not null)
                {
                    context.DrawGeometry(fillBrush, pen, geometry);
                }
            }
        }
        if (transform is not null)
        {
            context.Pop();
        }
        _ = isRoot;
    }

    private static Geometry? BuildGeometry(XElement element, string name)
    {
        try
        {
            switch (name)
            {
                case "path":
                {
                    var d = Attr(element, "d");
                    if (string.IsNullOrWhiteSpace(d))
                    {
                        return null;
                    }
                    var fillRule = Attr(element, "fill-rule");
                    var prefix = string.Equals(fillRule, "evenodd", StringComparison.OrdinalIgnoreCase) ? "F0 " : "F1 ";
                    return Geometry.Parse(prefix + d);
                }
                case "rect":
                {
                    var x = Number(Attr(element, "x"));
                    var y = Number(Attr(element, "y"));
                    var w = Number(Attr(element, "width"));
                    var h = Number(Attr(element, "height"));
                    if (w <= 0 || h <= 0)
                    {
                        return null;
                    }
                    var rx = Number(Attr(element, "rx"));
                    var ry = Number(Attr(element, "ry"));
                    if (rx <= 0 && ry > 0) rx = ry;
                    if (ry <= 0 && rx > 0) ry = rx;
                    if (rx > 0 || ry > 0)
                    {
                        return new RectangleGeometry(new Rect(x, y, w, h), rx, ry);
                    }
                    return new RectangleGeometry(new Rect(x, y, w, h));
                }
                case "circle":
                {
                    var cx = Number(Attr(element, "cx"));
                    var cy = Number(Attr(element, "cy"));
                    var r = Number(Attr(element, "r"));
                    return r > 0 ? new EllipseGeometry(new Point(cx, cy), r, r) : null;
                }
                case "ellipse":
                {
                    var cx = Number(Attr(element, "cx"));
                    var cy = Number(Attr(element, "cy"));
                    var rx = Number(Attr(element, "rx"));
                    var ry = Number(Attr(element, "ry"));
                    return rx > 0 && ry > 0 ? new EllipseGeometry(new Point(cx, cy), rx, ry) : null;
                }
                case "polygon":
                case "polyline":
                {
                    var points = ParsePoints(Attr(element, "points"));
                    if (points.Count < 2)
                    {
                        return null;
                    }
                    var geometry = new StreamGeometry();
                    using (var ctx = geometry.Open())
                    {
                        ctx.BeginFigure(points[0], isFilled: name == "polygon", isClosed: name == "polygon");
                        for (var index = 1; index < points.Count; index++)
                        {
                            ctx.LineTo(points[index], isStroked: true, isSmoothJoin: false);
                        }
                    }
                    geometry.Freeze();
                    return geometry;
                }
                case "line":
                {
                    var x1 = Number(Attr(element, "x1"));
                    var y1 = Number(Attr(element, "y1"));
                    var x2 = Number(Attr(element, "x2"));
                    var y2 = Number(Attr(element, "y2"));
                    var geometry = new StreamGeometry();
                    using (var ctx = geometry.Open())
                    {
                        ctx.BeginFigure(new Point(x1, y1), isFilled: false, isClosed: false);
                        ctx.LineTo(new Point(x2, y2), isStroked: true, isSmoothJoin: false);
                    }
                    geometry.Freeze();
                    return geometry;
                }
            }
        }
        catch (Exception)
        {
            return null;
        }
        return null;
    }

    private static SvgStyle BuildStyle(XElement element, SvgStyle inherited)
    {
        string fill = Attr(element, "fill") ?? inherited.Fill;
        string stroke = Attr(element, "stroke") ?? inherited.Stroke;
        double fillOpacity = Number(Attr(element, "fill-opacity"), inherited.FillOpacity);
        double strokeOpacity = Number(Attr(element, "stroke-opacity"), inherited.StrokeOpacity);
        double opacity = inherited.Opacity * Number(Attr(element, "opacity"), 1.0);
        double strokeWidth = Number(Attr(element, "stroke-width"), inherited.StrokeWidth);
        return new SvgStyle
        {
            Fill = NormalizePaint(fill, inherited.Fill),
            Stroke = NormalizePaint(stroke, inherited.Stroke),
            FillOpacity = Math.Clamp(fillOpacity, 0.0, 1.0),
            StrokeOpacity = Math.Clamp(strokeOpacity, 0.0, 1.0),
            Opacity = Math.Clamp(opacity, 0.0, 1.0),
            StrokeWidth = Math.Max(0.0, strokeWidth),
        };
    }

    private static string NormalizePaint(string value, string fallback)
    {
        return value ?? fallback;
    }

    private static string? Attr(XElement element, string name)
    {
        var direct = element.Attribute(name)?.Value;
        if (!string.IsNullOrEmpty(direct))
        {
            return direct.Trim();
        }
        var style = element.Attribute("style")?.Value;
        if (string.IsNullOrWhiteSpace(style))
        {
            return null;
        }
        foreach (var part in style.Split(';'))
        {
            var colon = part.IndexOf(':');
            if (colon <= 0)
            {
                continue;
            }
            if (string.Equals(part[..colon].Trim(), name, StringComparison.OrdinalIgnoreCase))
            {
                return part[(colon + 1)..].Trim();
            }
        }
        return null;
    }

    private static Brush? CreateBrush(string paint, double opacity)
    {
        if (opacity <= 0 || string.IsNullOrWhiteSpace(paint) ||
            paint.Equals("none", StringComparison.OrdinalIgnoreCase) ||
            paint.Equals("transparent", StringComparison.OrdinalIgnoreCase) ||
            paint.StartsWith("url(", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }
        try
        {
            Color color;
            var text = paint.Trim();
            if (text.StartsWith("#", StringComparison.Ordinal))
            {
                var hex = text[1..];
                if (hex.Length == 3)
                {
                    hex = new string(new[] { hex[0], hex[0], hex[1], hex[1], hex[2], hex[2] });
                }
                if (hex.Length == 8)
                {
                    // В SVG последние две цифры - альфа; в WPF альфа идёт первой.
                    hex = hex[6..8] + hex[..6];
                }
                if (hex.Length != 6)
                {
                    return null;
                }
                color = Color.FromRgb(
                    byte.Parse(hex[..2], NumberStyles.HexNumber, CultureInfo.InvariantCulture),
                    byte.Parse(hex.Substring(2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture),
                    byte.Parse(hex.Substring(4, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture));
            }
            else
            {
                var converted = ColorConverter.ConvertFromString(text);
                if (converted is not Color parsed)
                {
                    return null;
                }
                color = parsed;
            }
            byte alpha = (byte)Math.Round(Math.Clamp(opacity, 0.0, 1.0) * color.A);
            var brush = new SolidColorBrush(Color.FromArgb(alpha, color.R, color.G, color.B));
            brush.Freeze();
            return brush;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static Matrix? ParseTransform(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }
        var matrix = Matrix.Identity;
        var changed = false;
        foreach (Match match in TransformRegex.Matches(value))
        {
            var name = match.Groups[1].Value;
            var numbers = match.Groups[2].Value.Split(new[] { ' ', ',', '\t', '\r', '\n' },
                StringSplitOptions.RemoveEmptyEntries)
                .Select(part => double.TryParse(part, NumberStyles.Float, CultureInfo.InvariantCulture, out var number)
                    ? number
                    : double.NaN)
                .ToArray();
            if (numbers.Length == 0 || numbers.Any(double.IsNaN))
            {
                continue;
            }
            Matrix transform;
            switch (name)
            {
                case "matrix" when numbers.Length >= 6:
                    transform = new Matrix(numbers[0], numbers[1], numbers[2], numbers[3], numbers[4], numbers[5]);
                    break;
                case "translate" when numbers.Length >= 1:
                    transform = new Matrix(1, 0, 0, 1, numbers[0], numbers.Length > 1 ? numbers[1] : 0);
                    break;
                case "scale" when numbers.Length >= 1:
                    transform = new Matrix(numbers[0], 0, 0, numbers.Length > 1 ? numbers[1] : numbers[0], 0, 0);
                    break;
                case "rotate" when numbers.Length >= 1:
                {
                    double radians = numbers[0] * Math.PI / 180.0;
                    double cos = Math.Cos(radians);
                    double sin = Math.Sin(radians);
                    transform = new Matrix(cos, sin, -sin, cos, 0, 0);
                    if (numbers.Length >= 3)
                    {
                        var cx = numbers[1];
                        var cy = numbers[2];
                        var toCenter = new Matrix(1, 0, 0, 1, cx, cy);
                        var back = new Matrix(1, 0, 0, 1, -cx, -cy);
                        transform = toCenter * transform * back;
                    }
                    break;
                }
                case "skewX" when numbers.Length >= 1:
                    transform = new Matrix(1, 0, Math.Tan(numbers[0] * Math.PI / 180.0), 1, 0, 0);
                    break;
                case "skewY" when numbers.Length >= 1:
                    transform = new Matrix(1, Math.Tan(numbers[0] * Math.PI / 180.0), 0, 1, 0, 0);
                    break;
                default:
                    continue;
            }
            matrix = matrix * transform;
            changed = true;
        }
        return changed ? matrix : null;
    }

    private static double ParseLength(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return 0;
        }
        var text = value.Trim().TrimEnd('p', 'x', 'P', 'X');
        return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) ? number : 0;
    }

    private static double Number(string? value, double fallback = 0)
    {
        return double.TryParse(value?.Trim().TrimEnd('%'), NumberStyles.Float, CultureInfo.InvariantCulture,
            out var number) ? number : fallback;
    }

    private static List<Point> ParsePoints(string? value)
    {
        var result = new List<Point>();
        if (string.IsNullOrWhiteSpace(value))
        {
            return result;
        }
        var numbers = new List<double>();
        foreach (var part in value.Split(new[] { ' ', ',', '\t', '\r', '\n' },
                     StringSplitOptions.RemoveEmptyEntries))
        {
            if (double.TryParse(part, NumberStyles.Float, CultureInfo.InvariantCulture, out var number))
            {
                numbers.Add(number);
            }
        }
        for (var index = 0; index + 1 < numbers.Count; index += 2)
        {
            result.Add(new Point(numbers[index], numbers[index + 1]));
        }
        return result;
    }
}
