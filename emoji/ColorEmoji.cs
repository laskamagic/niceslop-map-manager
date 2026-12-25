using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Reflection;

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
}
