using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using NiceSlop.Core;
using NiceSlop.EmojiRender;

namespace NiceSlop.UI;

/// <summary>
/// Декодирует иконку карты (SVG-ресурс Panorama или текстуру) в Bitmap и рисует её
/// на обложке: вместо пустой обложки по центру или маленьким значком поверх обложки.
/// </summary>
internal static class MapIconRenderer
{
    public static Bitmap? Decode(LocalMapImage? icon, int size)
    {
        if (icon is null || size <= 0 || icon.Data.Length == 0)
        {
            return null;
        }
        try
        {
            if (string.Equals(icon.ContentType, "image/svg+xml", StringComparison.OrdinalIgnoreCase))
            {
                var raster = SvgRenderer.Render(icon.Data, size, size);
                if (raster is null || raster.Pixels.Length == 0)
                {
                    return null;
                }
                var bitmap = new Bitmap(raster.Width, raster.Height, PixelFormat.Format32bppPArgb);
                var locked = bitmap.LockBits(new Rectangle(0, 0, bitmap.Width, bitmap.Height),
                    ImageLockMode.WriteOnly, PixelFormat.Format32bppPArgb);
                try
                {
                    var rowBytes = raster.Width * 4;
                    for (var y = 0; y < raster.Height; y++)
                    {
                        Marshal.Copy(raster.Pixels, y * rowBytes, IntPtr.Add(locked.Scan0, y * locked.Stride), rowBytes);
                    }
                }
                finally
                {
                    bitmap.UnlockBits(locked);
                }
                return bitmap;
            }
            using var stream = new MemoryStream(icon.Data, writable: false);
            using var source = Image.FromStream(stream, useEmbeddedColorManagement: false, validateImageData: true);
            return new Bitmap(source);
        }
        catch (Exception)
        {
            return null;
        }
    }

    public static void DrawOverlay(Graphics graphics, Image icon, int width, int height)
    {
        var min = Math.Min(width, height);
        var padding = Math.Max(3, min / 24);
        var size = Math.Clamp((int)Math.Round(min * 0.26), 18, Math.Max(18, min - padding * 2));
        var destination = new Rectangle(padding, padding, size, size);
        using (var back = new SolidBrush(Color.FromArgb(165, 11, 22, 34)))
        using (var path = RoundedRectangle(new RectangleF(destination.X - 3, destination.Y - 3,
                   destination.Width + 6, destination.Height + 6), Math.Max(3f, size * 0.14f)))
        {
            graphics.FillPath(back, path);
        }
        var oldMode = graphics.InterpolationMode;
        var oldQuality = graphics.CompositingQuality;
        graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
        graphics.CompositingQuality = CompositingQuality.HighQuality;
        graphics.DrawImage(icon, destination);
        graphics.InterpolationMode = oldMode;
        graphics.CompositingQuality = oldQuality;
    }

    public static void DrawCentered(Graphics graphics, Image icon, int width, int height)
    {
        var min = Math.Min(width, height);
        var size = Math.Max(16, (int)Math.Round(min * 0.55));
        var destination = new Rectangle((width - size) / 2, (height - size) / 2, size, size);
        var oldMode = graphics.InterpolationMode;
        var oldQuality = graphics.CompositingQuality;
        graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
        graphics.CompositingQuality = CompositingQuality.HighQuality;
        graphics.DrawImage(icon, destination);
        graphics.InterpolationMode = oldMode;
        graphics.CompositingQuality = oldQuality;
    }

    private static GraphicsPath RoundedRectangle(RectangleF rect, float radius)
    {
        var path = new GraphicsPath();
        if (radius <= 0.5f)
        {
            path.AddRectangle(rect);
            return path;
        }
        var diameter = radius * 2f;
        path.AddArc(rect.X, rect.Y, diameter, diameter, 180f, 90f);
        path.AddArc(rect.Right - diameter, rect.Y, diameter, diameter, 270f, 90f);
        path.AddArc(rect.Right - diameter, rect.Bottom - diameter, diameter, diameter, 0f, 90f);
        path.AddArc(rect.X, rect.Bottom - diameter, diameter, diameter, 90f, 90f);
        path.CloseFigure();
        return path;
    }
}
