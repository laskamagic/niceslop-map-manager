using System.Drawing;
using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.RegularExpressions;
using SteamDatabase.ValvePak;

namespace NiceSlop.Core;

/// <summary>
/// Overview-конфиг карты CS2: преобразование мировых координат в пиксели радара.
/// Формат встречается в resource/overviews/&lt;map&gt;.txt внутри VPK.
/// </summary>
public sealed class MapOverview
{
    private static readonly Regex ValueRegex = new(
        "\"(?<key>pos_x|pos_y|scale|rotate|zoom|material)\"\\s+\"(?<value>[^\"]*)\"",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly Regex NameRegex = new(
        "^\\s*\"(?<name>[^\"]+)\"",
        RegexOptions.Multiline | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    public string MapName { get; init; } = "";
    public string Material { get; init; } = "";
    public double PosX { get; init; }
    public double PosY { get; init; }
    public double Scale { get; init; } = 1;
    public double Rotate { get; init; }
    public double Zoom { get; init; }

    public static MapOverview? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }
        double posX = 0, posY = 0, scale = 0, rotate = 0, zoom = 0;
        var hasX = false;
        var hasY = false;
        var hasScale = false;
        var material = "";
        foreach (Match match in ValueRegex.Matches(text))
        {
            var key = match.Groups["key"].Value.ToLowerInvariant();
            var value = match.Groups["value"].Value.Trim();
            switch (key)
            {
                case "pos_x":
                    hasX = double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out posX);
                    break;
                case "pos_y":
                    hasY = double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out posY);
                    break;
                case "scale":
                    hasScale = double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out scale);
                    break;
                case "rotate":
                    double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out rotate);
                    break;
                case "zoom":
                    double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out zoom);
                    break;
                case "material":
                    material = value;
                    break;
            }
        }
        if (!hasX || !hasY || !hasScale || scale <= 0)
        {
            return null;
        }
        var nameMatch = NameRegex.Match(text);
        return new MapOverview
        {
            MapName = nameMatch.Success ? nameMatch.Groups["name"].Value : "",
            Material = material,
            PosX = posX,
            PosY = posY,
            Scale = scale,
            Rotate = rotate,
            Zoom = zoom,
        };
    }

    /// <summary>Ищет resource/overviews/&lt;map&gt; в переданных VPK и читает overview-конфиг.</summary>
    public static MapOverview? FindInVpks(IEnumerable<string>? vpkPaths, string mapName)
    {
        if (string.IsNullOrWhiteSpace(mapName) || vpkPaths is null)
        {
            return null;
        }
        var name = mapName.Trim();
        var candidates = new[] { name, name.ToLowerInvariant(), name + ".txt" };
        foreach (var path in vpkPaths.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
                {
                    continue;
                }
                using var package = new Package();
                package.Read(path);
                var entries = package.Entries?.Values.SelectMany(list => list) ?? Enumerable.Empty<PackageEntry>();
                var entry = entries.FirstOrDefault(item =>
                {
                    var directory = (item.DirectoryName ?? "").Replace('\\', '/');
                    if (!directory.Contains("overviews", StringComparison.OrdinalIgnoreCase))
                    {
                        return false;
                    }
                    var fileName = item.FileName ?? "";
                    var stem = fileName.EndsWith(".txt", StringComparison.OrdinalIgnoreCase)
                        ? fileName[..^4]
                        : fileName;
                    return candidates.Any(candidate =>
                        string.Equals(stem, candidate, StringComparison.OrdinalIgnoreCase));
                });
                if (entry is null)
                {
                    continue;
                }
                package.ReadEntry(entry, out var bytes);
                var overview = Parse(Encoding.UTF8.GetString(bytes ?? Array.Empty<byte>()));
                if (overview is not null)
                {
                    return overview;
                }
            }
            catch (Exception)
            {
                // Один недоступный или повреждённый VPK не должен скрывать остальные.
            }
        }
        return null;
    }

    /// <summary>
    /// Переводит мировые координаты CS2 в пиксели изображения радара.
    /// Для карт с rotate вне поддерживаемых значений возвращает null.
    /// </summary>
    public PointF? WorldToImage(Vector3 world, int width, int height)
    {
        if (width <= 0 || height <= 0 || Scale <= 0)
        {
            return null;
        }
        var span = Scale * 1024.0;
        var x = (world.X - PosX) / span;
        var y = (PosY - world.Y) / span;
        var rotation = ((int)Math.Round(Rotate) % 360 + 360) % 360;
        if (rotation == 90)
        {
            (x, y) = (y, 1 - x);
        }
        else if (rotation == 180)
        {
            (x, y) = (1 - x, 1 - y);
        }
        else if (rotation == 270)
        {
            (x, y) = (1 - y, x);
        }
        else if (rotation != 0)
        {
            return null;
        }
        return new PointF((float)(x * width), (float)(y * height));
    }
}
