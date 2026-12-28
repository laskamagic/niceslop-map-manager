using System.Drawing.Text;
using System.Globalization;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text;
using NiceSlop.EmojiRender;

namespace NiceSlop.UI;

/// <summary>Кусок текста кнопки: обычные символы рисуются шрифтом Segoe UI, эмодзи - Segoe UI Emoji.</summary>
public sealed class EmojiSegment
{
    public string Text { get; init; } = "";
    public bool Emoji { get; init; }
}

/// <summary>
/// Отрисовка текста с эмодзи для GDI-кнопок: семейные ZWJ-последовательности, флаги и
/// тона кожи остаются одной графемой и рисуются шрифтом Segoe UI Emoji, а обычный текст -
/// прежним шрифтом кнопки. Это убирает квадратики вместо эмодзи в кнопках групп.
/// </summary>
public static class EmojiText
{
    private const TextFormatFlags MeasureFlags =
        TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix;
    private static readonly object Gate = new();
    private static readonly Dictionary<(float Size, FontStyle Style), Font> FontCache = new();
    private static readonly Dictionary<(string Element, float PixelSize), Bitmap?> ColorCache = new();
    private static readonly Lazy<bool> EmojiFamilyInstalled = new(() =>
    {
        try
        {
            using var installed = new InstalledFontCollection();
            return installed.Families.Any(family => string.Equals(family.Name, "Segoe UI Emoji", StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception)
        {
            return false;
        }
    });

    public static bool EmojiFontAvailable => EmojiFamilyInstalled.Value;

    // Эмодзи-диапазоны Unicode, которые Segoe UI рисует квадратиками.
    private static bool IsEmojiCodePoint(int value)
    {
        return value is >= 0x1F000 and <= 0x1FAFF
            or >= 0x2600 and <= 0x27BF
            or >= 0x2300 and <= 0x23FF
            or >= 0x2B00 and <= 0x2BFF
            or 0x203C or 0x2049 or 0x2122 or 0x2139
            or >= 0x2194 and <= 0x21AA
            or >= 0x25AA and <= 0x25AB
            or 0x25B6 or 0x25C0 or 0x25FB or 0x25FC
            or 0x2934 or 0x2935 or 0x3030 or 0x303D or 0x3297 or 0x3299;
    }

    /// <summary>true, если графема - эмодзи (включая составные с VS16, ZWJ, флагами и тонами кожи).</summary>
    public static bool IsEmojiElement(string? element)
    {
        if (string.IsNullOrEmpty(element))
        {
            return false;
        }
        bool hasVariation = false;
        bool hasKeycap = false;
        bool hasEmojiBase = false;
        foreach (var rune in element.EnumerateRunes())
        {
            int value = rune.Value;
            if (value == 0xFE0F)
            {
                hasVariation = true;
            }
            else if (value == 0x20E3)
            {
                hasKeycap = true;
            }
            else if (IsEmojiCodePoint(value))
            {
                hasEmojiBase = true;
            }
        }
        if (hasKeycap)
        {
            return true;
        }
        // Селектор FE0F (в том числе у ©, ®, цифр и #) включает эмодзи-представление;
        // текстовый селектор FE0E, наоборот, оставляет обычный шрифт.
        if (hasVariation)
        {
            return true;
        }
        if (element.Contains('\uFE0E'))
        {
            return false;
        }
        return hasEmojiBase;
    }

    public static bool ContainsEmoji(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return false;
        }
        var enumerator = StringInfo.GetTextElementEnumerator(text);
        while (enumerator.MoveNext())
        {
            if (IsEmojiElement(enumerator.GetTextElement()))
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>Делит строку на графемы и склеивает соседние обычные или эмодзи-куски.</summary>
    public static List<EmojiSegment> Segments(string? text)
    {
        var result = new List<EmojiSegment>();
        if (string.IsNullOrEmpty(text))
        {
            return result;
        }
        var enumerator = StringInfo.GetTextElementEnumerator(text);
        var current = new StringBuilder();
        bool? currentEmoji = null;
        while (enumerator.MoveNext())
        {
            string element = enumerator.GetTextElement();
            bool emoji = IsEmojiElement(element);
            if (currentEmoji is not null && currentEmoji != emoji)
            {
                result.Add(new EmojiSegment { Text = current.ToString(), Emoji = currentEmoji.Value });
                current.Clear();
            }
            currentEmoji = emoji;
            current.Append(element);
        }
        if (current.Length > 0)
        {
            result.Add(new EmojiSegment { Text = current.ToString(), Emoji = currentEmoji == true });
        }
        return result;
    }

    /// <summary>Шрифт Segoe UI Emoji того же размера и начертания; при отсутствии шрифта - исходный.</summary>
    public static Font EmojiFont(Font baseFont)
    {
        if (!EmojiFontAvailable)
        {
            return baseFont;
        }
        var key = (baseFont.SizeInPoints, baseFont.Style);
        lock (Gate)
        {
            if (!FontCache.TryGetValue(key, out var font))
            {
                float size = baseFont.SizeInPoints > 0 ? baseFont.SizeInPoints : 10f;
                font = new Font("Segoe UI Emoji", size, baseFont.Style, GraphicsUnit.Point);
                FontCache[key] = font;
            }
            return font;
        }
    }

    /// <summary>
    /// Рисует строку с вертикальным центрированием: обычные куски шрифтом кнопки, эмодзи -
    /// Segoe UI Emoji. При нехватке ширины ставит многоточие, как прежняя кнопка.
    /// </summary>
    public static void Draw(Graphics graphics, string? text, Font baseFont, Rectangle rect, Color color, bool ellipsis,
        bool center = false)
    {
        if (string.IsNullOrEmpty(text) || rect.Width <= 0 || rect.Height <= 0)
        {
            return;
        }
        var emojiFont = EmojiFont(baseFont);
        int x = rect.X;
        if (center)
        {
            // Для одиночных значков (кнопка эмодзи, варианты выбора) центрируем
            // цветные растры по ширине кнопки; длинные подписи групп идут слева.
            int total = MeasureContentWidth(graphics, text, baseFont, emojiFont);
            if (total <= rect.Width)
            {
                x += (rect.Width - total) / 2;
            }
        }
        bool clipped = false;
        foreach (var segment in Segments(text))
        {
            if (segment.Emoji)
            {
                // Цветные эмодзи рисуем по одной графеме: флаг, семья ZWJ и тон кожи
                // должны стать отдельными цветными значками, а не общим контуром.
                var elements = StringInfo.GetTextElementEnumerator(segment.Text);
                while (elements.MoveNext())
                {
                    string element = elements.GetTextElement();
                    Bitmap? colored = ColoredBitmap(element, baseFont, graphics.DpiY);
                    if (colored is not null)
                    {
                        int bitmapWidth = colored.Width;
                        if (x + bitmapWidth > rect.Right)
                        {
                            clipped = true;
                            break;
                        }
                        int bitmapY = rect.Y + Math.Max(0, (rect.Height - colored.Height) / 2);
                        graphics.DrawImage(colored, new Rectangle(x, bitmapY, colored.Width, colored.Height));
                        x += bitmapWidth;
                        continue;
                    }
                    // Если векторный цветной слой недоступен, остаётся прежний GDI-контур.
                    var fallback = TextRenderer.MeasureText(graphics, element, emojiFont,
                        new Size(int.MaxValue, int.MaxValue), MeasureFlags);
                    int fallbackWidth = fallback.Width;
                    if (x + fallbackWidth > rect.Right)
                    {
                        clipped = true;
                        break;
                    }
                    var fallbackFlags = TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter |
                                        TextFormatFlags.NoPrefix | TextFormatFlags.Left;
                    TextRenderer.DrawText(graphics, element, emojiFont,
                        new Rectangle(x, rect.Y, fallbackWidth + 2, rect.Height), color, fallbackFlags);
                    x += fallbackWidth;
                }
                if (clipped)
                {
                    break;
                }
                continue;
            }
            var measured = TextRenderer.MeasureText(graphics, segment.Text, baseFont,
                new Size(int.MaxValue, int.MaxValue), MeasureFlags);
            int width = measured.Width;
            if (x + width > rect.Right)
            {
                clipped = true;
                break;
            }
            var flags = TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter |
                        TextFormatFlags.NoPrefix | TextFormatFlags.Left;
            TextRenderer.DrawText(graphics, segment.Text, baseFont,
                new Rectangle(x, rect.Y, width + 2, rect.Height), color, flags);
            x += width;
        }
        if (clipped && ellipsis && x < rect.Right)
        {
            TextRenderer.DrawText(graphics, "…", baseFont, new Rectangle(x, rect.Y, rect.Right - x, rect.Height), color,
                TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter |
                TextFormatFlags.NoPrefix | TextFormatFlags.Left);
        }
    }

    // Суммарная ширина строки для центрирования: цветные растры + обычные куски.
    private static int MeasureContentWidth(Graphics graphics, string text, Font baseFont, Font emojiFont)
    {
        int total = 0;
        foreach (var segment in Segments(text))
        {
            if (segment.Emoji)
            {
                var elements = StringInfo.GetTextElementEnumerator(segment.Text);
                while (elements.MoveNext())
                {
                    string element = elements.GetTextElement();
                    Bitmap? colored = ColoredBitmap(element, baseFont, graphics.DpiY);
                    if (colored is not null)
                    {
                        total += colored.Width;
                    }
                    else
                    {
                        total += TextRenderer.MeasureText(graphics, element, emojiFont,
                            new Size(int.MaxValue, int.MaxValue), MeasureFlags).Width;
                    }
                }
            }
            else
            {
                total += TextRenderer.MeasureText(graphics, segment.Text, baseFont,
                    new Size(int.MaxValue, int.MaxValue), MeasureFlags).Width;
            }
        }
        return total;
    }

    // Цветной растровый значок одной графемы из векторных слоёв Segoe UI Emoji.
    // Результат кэшируется по графеме и физическому размеру шрифта в пикселях.
    internal static Bitmap? GetColoredBitmap(Graphics graphics, string element, Font baseFont)
    {
        return ColoredBitmap(element, baseFont, graphics.DpiY);
    }

    private static Bitmap? ColoredBitmap(string element, Font baseFont, float dpi)
    {
        float pixelSize = (float)Math.Round(baseFont.SizeInPoints * dpi / 72.0, 2);
        var key = (element, pixelSize);
        lock (Gate)
        {
            if (ColorCache.TryGetValue(key, out var cached))
            {
                return cached;
            }
        }
        Bitmap? bitmap = null;
        try
        {
            EmojiRaster? raster = ColorEmoji.Render(element, pixelSize);
            if (raster is not null && raster.Width > 0 && raster.Height > 0 && raster.Pixels.Length >= raster.Width * raster.Height * 4)
            {
                bitmap = new Bitmap(raster.Width, raster.Height, PixelFormat.Format32bppPArgb);
                var locked = bitmap.LockBits(new Rectangle(0, 0, raster.Width, raster.Height), ImageLockMode.WriteOnly,
                    PixelFormat.Format32bppPArgb);
                try
                {
                    for (int y = 0; y < raster.Height; y++)
                    {
                        Marshal.Copy(raster.Pixels, y * raster.Width * 4, IntPtr.Add(locked.Scan0, y * locked.Stride), raster.Width * 4);
                    }
                }
                finally
                {
                    bitmap.UnlockBits(locked);
                }
            }
        }
        catch (Exception)
        {
            bitmap?.Dispose();
            bitmap = null;
        }
        lock (Gate)
        {
            ColorCache[key] = bitmap;
        }
        return bitmap;
    }
}
