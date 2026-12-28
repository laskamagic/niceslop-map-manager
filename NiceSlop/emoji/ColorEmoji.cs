using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Reflection;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace NiceSlop.EmojiRender;

/// <summary>Готовый цветной эмодзи в формате BGRA с предумноженной альфой (Pbgra32).</summary>
public sealed class EmojiRaster
{
    public int Width { get; init; }
    public int Height { get; init; }
    public byte[] Pixels { get; init; } = Array.Empty<byte>();
}

/// <summary>
/// Цветной рендер эмодзи для GDI-кнопок WinForms. GDI/GDI+ рисуют Segoe UI Emoji только
/// монохромным контуром (флаг превращается в буквы RU), поэтому берём цветные векторные
/// слои шрифта через Emoji.Wpf и WPF и отдаём готовый растровый значок для DrawImage.
/// </summary>
public static class ColorEmoji
{
    // Мастер-размер предрасчитанных флагов в пикселях (высота растра 54 px).
    private const double MasterFlagFont = 40.0;

    // Флаг - две региональные буквы-индикатора (🇦..🇿). Для них есть готовый
    // цветной растр; остальные эмодзи по-прежнему рисуются векторно WPF.
    private static readonly Lazy<Dictionary<string, FlagEntry>> FlagCache =
        new(LoadFlags, LazyThreadSafetyMode.ExecutionAndPublication);

    private sealed class FlagEntry
    {
        public int Width;
        public int Height;
        public byte[] Pixels = Array.Empty<byte>();
    }

    // Emoji.Wpf отдаёт готовую цветную векторную группу и её нормированные размеры.
    // Метод internal, поэтому при фиксированной версии пакета вызываем его через reflection.
    private static readonly MethodInfo? RenderEmoji = typeof(Emoji.Wpf.Image).GetMethod("RenderEmoji",
        BindingFlags.Static | BindingFlags.NonPublic);

    public static EmojiRaster? Render(string element, double fontSize)
    {
        if (string.IsNullOrEmpty(element) || fontSize <= 0)
        {
            return null;
        }
        if (IsFlag(element) && FlagCache.Value.TryGetValue(element, out var flag))
        {
            return ScaleFlag(flag, fontSize);
        }
        try
        {
            if (RenderEmoji is null)
            {
                return null;
            }
            object?[] arguments = { element, null, null };
            var drawing = RenderEmoji.Invoke(null, arguments) as Drawing;
            double normalizedWidth = arguments[1] is double w ? w : 0;
            double normalizedHeight = arguments[2] is double h ? h : 0;
            if (drawing is null || normalizedWidth <= 0 || normalizedHeight <= 0)
            {
                return null;
            }
            Rect bounds = drawing.Bounds;
            if (bounds.IsEmpty || bounds.Width <= 0 || bounds.Height <= 0)
            {
                return null;
            }
            // Нормированный вектор умножаем на размер в WPF-пикселях (1/96 дюйма).
            // Векторные флаги из Emoji.Wpf хранят координаты в собственной крупной сетке,
            // поэтому вписываем их реальные границы в те же нормированные ширина/высота.
            int width = Math.Max(1, (int)Math.Ceiling(normalizedWidth * fontSize));
            int height = Math.Max(1, (int)Math.Ceiling(normalizedHeight * fontSize));
            double scaleX = width / bounds.Width;
            double scaleY = height / bounds.Height;
            var visual = new DrawingVisual();
            using (var context = visual.RenderOpen())
            {
                context.PushTransform(new ScaleTransform(scaleX, scaleY));
                context.PushTransform(new TranslateTransform(-bounds.X, -bounds.Y));
                context.DrawDrawing(drawing);
                context.Pop();
                context.Pop();
            }
            var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(visual);
            int stride = width * 4;
            var pixels = new byte[stride * height];
            bitmap.CopyPixels(pixels, stride, 0);
            return new EmojiRaster { Width = width, Height = height, Pixels = pixels };
        }
        catch (Exception)
        {
            // Недоступный шрифт или неизвестная последовательность: вызывающий код
            // оставляет обычный GDI-fallback, интерфейс не падает.
            return null;
        }
    }

    // Две подряд идущие региональные буквы-индикатора от A до Z.
    private static bool IsFlag(string text)
    {
        var runes = text.EnumerateRunes();
        int count = 0;
        while (runes.MoveNext())
        {
            int value = runes.Current.Value;
            if (value is < 0x1F1E6 or > 0x1F1FF)
            {
                return false;
            }
            count++;
        }
        return count == 2;
    }

    // Читает встроенный gzip-атлас флагов один раз при первом обращении.
    private static Dictionary<string, FlagEntry> LoadFlags()
    {
        var result = new Dictionary<string, FlagEntry>(StringComparer.Ordinal);
        try
        {
            using var resource = typeof(ColorEmoji).Assembly
                .GetManifestResourceStream("NiceSlop.EmojiRender.flags.dat.gz");
            if (resource is null)
            {
                return result;
            }
            using var gzip = new GZipStream(resource, CompressionMode.Decompress);
            using var memory = new MemoryStream();
            gzip.CopyTo(memory);
            memory.Position = 0;
            using var reader = new BinaryReader(memory, Encoding.UTF8, leaveOpen: true);
            if (reader.ReadInt32() != 0x464C4147)
            {
                return result;
            }
            double master = reader.ReadDouble();
            if (Math.Abs(master - MasterFlagFont) > 0.001)
            {
                return result;
            }
            int count = reader.ReadInt32();
            for (int index = 0; index < count; index++)
            {
                int keyLength = reader.ReadByte();
                string key = Encoding.UTF8.GetString(reader.ReadBytes(keyLength));
                int width = reader.ReadInt32();
                int height = reader.ReadInt32();
                int length = reader.ReadInt32();
                if (width <= 0 || height <= 0 || length != width * height * 4)
                {
                    return new Dictionary<string, FlagEntry>(StringComparer.Ordinal);
                }
                byte[] pixels = reader.ReadBytes(length);
                if (pixels.Length != length)
                {
                    return new Dictionary<string, FlagEntry>(StringComparer.Ordinal);
                }
                result[key] = new FlagEntry { Width = width, Height = height, Pixels = pixels };
            }
        }
        catch (Exception)
        {
            // Повреждённый ресурс не должен ронять отрисовку: сработает обычный путь.
            result.Clear();
        }
        return result;
    }

    // Масштабирует мастер-растр флага (Pbgra32) под фактический размер шрифта.
    private static EmojiRaster? ScaleFlag(FlagEntry flag, double fontSize)
    {
        if (fontSize <= 0 || flag.Width <= 0 || flag.Height <= 0)
        {
            return null;
        }
        int width = Math.Max(1, (int)Math.Round(flag.Width * fontSize / MasterFlagFont));
        int height = Math.Max(1, (int)Math.Round(flag.Height * fontSize / MasterFlagFont));
        if (width == flag.Width && height == flag.Height)
        {
            return new EmojiRaster { Width = width, Height = height, Pixels = flag.Pixels };
        }
        var destination = new byte[width * height * 4];
        int sourceWidth = flag.Width;
        int sourceHeight = flag.Height;
        byte[] source = flag.Pixels;
        for (int y = 0; y < height; y++)
        {
            double sourceY = (y + 0.5) * sourceHeight / height - 0.5;
            int y0 = (int)Math.Floor(sourceY);
            double wy = sourceY - y0;
            int y1 = y0 + 1;
            if (y0 < 0)
            {
                y0 = 0;
                y1 = 0;
                wy = 0;
            }
            else if (y1 >= sourceHeight)
            {
                y1 = sourceHeight - 1;
                y0 = Math.Min(y0, y1);
                wy = 0;
            }
            for (int x = 0; x < width; x++)
            {
                double sourceX = (x + 0.5) * sourceWidth / width - 0.5;
                int x0 = (int)Math.Floor(sourceX);
                double wx = sourceX - x0;
                int x1 = x0 + 1;
                if (x0 < 0)
                {
                    x0 = 0;
                    x1 = 0;
                    wx = 0;
                }
                else if (x1 >= sourceWidth)
                {
                    x1 = sourceWidth - 1;
                    x0 = Math.Min(x0, x1);
                    wx = 0;
                }
                int topLeft = (y0 * sourceWidth + x0) * 4;
                int topRight = (y0 * sourceWidth + x1) * 4;
                int bottomLeft = (y1 * sourceWidth + x0) * 4;
                int bottomRight = (y1 * sourceWidth + x1) * 4;
                int target = (y * width + x) * 4;
                for (int channel = 0; channel < 4; channel++)
                {
                    double top = source[topLeft + channel] * (1 - wx) + source[topRight + channel] * wx;
                    double bottom = source[bottomLeft + channel] * (1 - wx) + source[bottomRight + channel] * wx;
                    double value = top * (1 - wy) + bottom * wy;
                    destination[target + channel] = (byte)Math.Clamp((int)Math.Round(value), 0, 255);
                }
            }
        }
        return new EmojiRaster { Width = width, Height = height, Pixels = destination };
    }
}
