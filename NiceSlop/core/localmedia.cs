using System.Globalization;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using SkiaSharp;
using SteamDatabase.ValvePak;
using ValveResourceFormat;
using ValveResourceFormat.ResourceTypes;

namespace NiceSlop.Core;

/// <summary>Вид встроенного в VPK изображения карты.</summary>
public enum LocalMediaKind
{
    Screenshot,
    Radar,
}

/// <summary>
/// Одно изображение, декодированное из ресурса VPK. Байты хранятся в JPEG
/// (кадры) или PNG (радар), чтобы не держать в памяти огромные растровые буферы.
/// </summary>
public sealed class LocalMapImage
{
    public LocalMediaKind Kind { get; init; }
    public int Width { get; init; }
    public int Height { get; init; }
    public byte[] Data { get; init; } = [];
    public string EntryPath { get; init; } = "";
    public string ContentType { get; init; } = "";
    // Радар с прозрачным фоном читается лучше на светлой подложке, а кадр
    // с уже нарисованным тёмным фоном - на чёрной.
    public bool UseLightBackdrop { get; init; }
}

/// <summary>
/// Изображения, которые автор карты упаковал в её VPK: официальные кадры
/// для панорамы и изображение радара. Это не обложка Steam и не скриншоты,
/// снятые NiceSlop: файлы читаются из самого архива карты.
/// </summary>
public sealed class LocalMapMedia
{
    public List<LocalMapImage> Screenshots { get; } = new();
    public List<LocalMapImage> Radars { get; } = new();

    // Имена архивов верхнего уровня, из которых удалось прочитать хотя бы один ресурс.
    public List<string> Archives { get; } = new();

    // true, если хотя бы один архив не открылся или оказался повреждён.
    public bool HadErrors { get; internal set; }

    public int Count => Screenshots.Count + Radars.Count;

    /// <summary>
    /// Читает встроенные кадры и радар из VPK верхнего уровня в папке карты.
    /// Текстурные ресурсы декодируются через ValveResourceFormat. Ошибки
    /// отдельных файлов не прерывают загрузку остальных.
    /// </summary>
    public static LocalMapMedia Load(string folder, string? preferredMap = null, CancellationToken token = default)
    {
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
        {
            return new LocalMapMedia();
        }
        return LoadArchives(TopLevelArchives(folder), preferredMap, token);
    }

    /// <summary>Читает кадры и радар из одного конкретного VPK, не сканируя соседние карты.</summary>
    public static LocalMapMedia LoadFile(string file, string? preferredMap = null, CancellationToken token = default)
    {
        if (string.IsNullOrWhiteSpace(file) || !File.Exists(file))
        {
            return new LocalMapMedia();
        }
        return LoadArchives(new[] { file }, preferredMap, token);
    }

    // Общая загрузка по уже выбранным архивам: папка карты Workshop или один установленный VPK.
    private static LocalMapMedia LoadArchives(IEnumerable<string> archives, string? preferredMap, CancellationToken token)
    {
        var result = new LocalMapMedia();
        // Хеши уже добавленных изображений убирают дубли, которые Valve пишет
        // в VPK под разными именами (например, с восьмизначным суффиксом).
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var path in archives)
        {
            token.ThrowIfCancellationRequested();
            var archiveName = Path.GetFileName(path);
            bool used = false;
            try
            {
                using var package = new Package();
                package.Read(path);
                var entries = package.Entries?.Values.SelectMany(list => list).ToList() ?? [];

                // Кадры существуют в нескольких разрешениях (360p, 720p, 1080p).
                // Берём только самый крупный ряд, чтобы галерея не повторяла одно и то же.
                var shots = entries.Where(IsScreenshot).ToList();
                int bestTier = shots.Count == 0 ? 0 : shots.Max(ResolutionTier);
                var candidates = shots
                    .Where(entry => !IsPlaceholder(entry) && (bestTier == 0 || ResolutionTier(entry) == bestTier))
                    .OrderBy(entry => ScreenshotWeight(entry, preferredMap))
                    .ThenBy(entry => entry.FileName.Length)
                    .ThenBy(entry => entry.FileName, StringComparer.OrdinalIgnoreCase)
                    .ToList();
                // У одного кадра Valve иногда хранит несколько копий с суффиксами
                // _png_png или _png_jpg_хеш. Оставляем самую короткую каноническую.
                var uniqueShots = new List<PackageEntry>();
                var shotKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var entry in candidates)
                {
                    var (group, number) = SplitScreenshotName(entry.FileName);
                    if (shotKeys.Add(group + "|" + number))
                    {
                        uniqueShots.Add(entry);
                    }
                }

                // Радар может быть один или несколько (основной и отдельные зоны).
                var radarEntries = entries.Where(entry => IsRadar(entry) && !IsPlaceholder(entry)).ToList();
                var radarNames = new HashSet<string>(
                    radarEntries.Where(entry => !IsHashedVariant(entry)).Select(entry => StripHash(entry.FileName)),
                    StringComparer.OrdinalIgnoreCase);
                var radars = radarEntries
                    .Where(entry => !IsHashedVariant(entry) || !radarNames.Contains(StripHash(entry.FileName)))
                    .OrderBy(RadarNumber)
                    .ThenBy(entry => entry.FileName, StringComparer.OrdinalIgnoreCase)
                    .ToList();

                foreach (var (entry, kind, list) in uniqueShots.Select(entry => (entry, LocalMediaKind.Screenshot, result.Screenshots))
                             .Concat(radars.Select(entry => (entry, LocalMediaKind.Radar, result.Radars))))
                {
                    token.ThrowIfCancellationRequested();
                    try
                    {
                        var image = Decode(package, entry, kind, token);
                        if (image is null)
                        {
                            continue;
                        }
                        var hash = Convert.ToHexString(SHA256.HashData(image.Data));
                        if (seen.Add(hash))
                        {
                            list.Add(image);
                            used = true;
                        }
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch
                    {
                        // Одна неподдерживаемая или повреждённая текстура не должна
                        // лишать пользователя остальных кадров этой карты.
                        result.HadErrors = true;
                    }
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
                result.HadErrors = true;
            }
            if (used)
            {
                result.Archives.Add(archiveName);
            }
        }
        return result;
    }

    // Верхнеуровневые VPK: пропускаем только части _000, у которых есть _dir.vpk.
    private static List<string> TopLevelArchives(string folder)
    {
        var paths = new List<string>();
        try
        {
            foreach (var path in Directory.EnumerateFiles(folder, "*.vpk", SearchOption.TopDirectoryOnly))
            {
                var name = Path.GetFileName(path);
                var part = Regex.Match(name, @"^(?<stem>.+)_(?<part>\d{3})\.vpk$", RegexOptions.IgnoreCase);
                if (part.Success)
                {
                    var dir = Path.Combine(folder, part.Groups["stem"].Value + "_dir.vpk");
                    if (File.Exists(dir))
                    {
                        continue;
                    }
                }
                paths.Add(path);
            }
        }
        catch
        {
            return [];
        }
        // Сначала обычные одиночные архивы и _dir.vpk, затем прочие имена по алфавиту.
        return paths
            .OrderBy(path => Path.GetFileName(path).EndsWith("_dir.vpk", StringComparison.OrdinalIgnoreCase) ? 1 : 0)
            .ThenBy(path => Path.GetFileName(path), StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static bool IsScreenshot(PackageEntry entry)
    {
        if (!IsTexture(entry))
        {
            return false;
        }
        var directory = entry.DirectoryName ?? "";
        return (directory.Contains("map_icons", StringComparison.OrdinalIgnoreCase) &&
                directory.Contains("screenshots", StringComparison.OrdinalIgnoreCase)) ||
               entry.FileName.Contains("screenshot", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsRadar(PackageEntry entry)
    {
        if (!IsTexture(entry))
        {
            return false;
        }
        var directory = entry.DirectoryName ?? "";
        return directory.Contains("overheadmaps", StringComparison.OrdinalIgnoreCase) ||
               entry.FileName.Contains("radar", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsTexture(PackageEntry entry)
        => string.Equals(entry.TypeName, "vtex_c", StringComparison.OrdinalIgnoreCase);

    // Служебные ресурсы mcp_idle и безымянный radar_radar - не изображения этой карты.
    private static bool IsPlaceholder(PackageEntry entry)
    {
        var name = StripHash(entry.FileName);
        return name.StartsWith("mcp_idle", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(name, "radar_radar_tga", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(name, "radar_radar", StringComparison.OrdinalIgnoreCase);
    }

    private static string StripHash(string fileName)
    {
        var name = Path.GetFileNameWithoutExtension(fileName);
        return Regex.Replace(name, @"_[0-9a-f]{7,8}$", "", RegexOptions.IgnoreCase);
    }

    private static bool IsHashedVariant(PackageEntry entry)
        => !string.Equals(StripHash(entry.FileName), Path.GetFileNameWithoutExtension(entry.FileName),
            StringComparison.OrdinalIgnoreCase);

    // Папка кадров может быть 1080p, 720p или 360p. Большее число - лучший ряд.
    private static int ResolutionTier(PackageEntry entry)
    {
        var directory = entry.DirectoryName ?? "";
        var match = Regex.Match(directory, @"(?:^|/)screenshots/(\d+)p(?:/|$)", RegexOptions.IgnoreCase);
        return match.Success && int.TryParse(match.Groups[1].Value, NumberStyles.None,
            CultureInfo.InvariantCulture, out var tier) ? tier : 0;
    }

    // Группа и номер в имени кадра: сначала кадры выбранной карты, затем остальные.
    private static (int Preferred, string Group, int Number) ScreenshotWeight(PackageEntry entry, string? preferred)
    {
        var (group, number) = SplitScreenshotName(entry.FileName);
        var preferredGroup = !string.IsNullOrWhiteSpace(preferred)
            ? SplitScreenshotName(preferred).Group
            : "";
        int rank = preferredGroup.Length > 0 && string.Equals(group, preferredGroup, StringComparison.OrdinalIgnoreCase) ? 0 : 1;
        return (rank, group, number);
    }

    // Имена вида map_2_png, map_png или map_2_png_jpg_1a2b3c4d сводятся к map и номеру 2.
    private static (string Group, int Number) SplitScreenshotName(string fileName)
    {
        var name = StripHash(fileName);
        while (true)
        {
            var format = Regex.Match(name, @"_(?:png|jpg|jpeg|tga|bmp|dds)$", RegexOptions.IgnoreCase);
            if (!format.Success || format.Index == 0)
            {
                break;
            }
            name = name[..format.Index];
        }
        int number = 0;
        var index = Regex.Match(name, @"_(\d+)$");
        if (index.Success && index.Index > 0 &&
            int.TryParse(index.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed))
        {
            number = parsed;
            name = name[..index.Index];
        }
        return (name.ToLowerInvariant(), number);
    }

    private static int RadarNumber(PackageEntry entry)
    {
        var name = Path.GetFileNameWithoutExtension(entry.FileName);
        var hash = Regex.Match(name, @"_[0-9a-f]{7,8}$", RegexOptions.IgnoreCase);
        if (hash.Success)
        {
            name = name[..hash.Index];
        }
        var match = Regex.Match(name, @"_(\d+)_radar", RegexOptions.IgnoreCase);
        return match.Success && int.TryParse(match.Groups[1].Value, NumberStyles.None,
            CultureInfo.InvariantCulture, out var number) ? number : 0;
    }

    // Декодирует vtex_c и перекодирует в компактный формат для показа в WinForms.
    private static LocalMapImage? Decode(Package package, PackageEntry entry, LocalMediaKind kind,
        CancellationToken token)
    {
        package.ReadEntry(entry, out var bytes, false);
        if (bytes is null || bytes.Length == 0)
        {
            return null;
        }
        token.ThrowIfCancellationRequested();
        using var stream = new MemoryStream(bytes, writable: false);
        using var resource = new ValveResourceFormat.Resource();
        resource.Read(stream);
        if (resource.DataBlock is not Texture texture)
        {
            return null;
        }
        // Ограничиваем размер, чтобы повреждённый заголовок не вызвал гигантский буфер.
        if (texture.Width is <= 0 or > 8192 || texture.Height is <= 0 or > 8192 ||
            (long)texture.Width * texture.Height > 60_000_000)
        {
            return null;
        }
        using var bitmap = texture.GenerateBitmap();
        token.ThrowIfCancellationRequested();
        // Полностью одноцветная текстура не изображает карту: это пустая
        // заготовка или резервный радар, который в игре не показывает план.
        if (IsSingleColor(bitmap))
        {
            return null;
        }
        using var image = SKImage.FromBitmap(bitmap);
        using var encoded = kind == LocalMediaKind.Radar
            ? image.Encode(SKEncodedImageFormat.Png, 100)
            : image.Encode(SKEncodedImageFormat.Jpeg, 92);
        if (encoded is null || encoded.Size == 0)
        {
            return null;
        }
        var data = encoded.ToArray();
        bool lightBackdrop = false;
        if (kind == LocalMediaKind.Radar)
        {
            // Прозрачность проверяем уже на сохранённом PNG: некоторые кодеки
            // отдают в исходном растре альфу иначе, чем итоговое изображение.
            using var check = SKBitmap.Decode(data);
            lightBackdrop = check is not null && HasTransparentBackground(check);
        }
        var path = string.IsNullOrEmpty(entry.DirectoryName)
            ? entry.FileName
            : entry.DirectoryName + "/" + entry.FileName;
        return new LocalMapImage
        {
            Kind = kind,
            Width = texture.Width,
            Height = texture.Height,
            Data = data,
            EntryPath = path,
            ContentType = kind == LocalMediaKind.Radar ? "image/png" : "image/jpeg",
            UseLightBackdrop = lightBackdrop,
        };
    }

    // Проверяет угловую и центральную сетку пикселей: одноцветный кадр бесполезен.
    private static bool IsSingleColor(SKBitmap bitmap)
    {
        int step = Math.Max(1, Math.Min(bitmap.Width, bitmap.Height) / 64);
        var first = bitmap.GetPixel(0, 0);
        for (int y = 0; y < bitmap.Height; y += step)
        {
            for (int x = 0; x < bitmap.Width; x += step)
            {
                if (bitmap.GetPixel(x, y) != first)
                {
                    return false;
                }
            }
        }
        return true;
    }

    // Прозрачные области радара показываем на светлой подложке, как в игре.
    private static bool HasTransparentBackground(SKBitmap bitmap)
    {
        int step = Math.Max(1, Math.Min(bitmap.Width, bitmap.Height) / 64);
        int transparent = 0;
        int total = 0;
        for (int y = 0; y < bitmap.Height; y += step)
        {
            for (int x = 0; x < bitmap.Width; x += step)
            {
                total++;
                if (bitmap.GetPixel(x, y).Alpha < 16)
                {
                    transparent++;
                }
            }
        }
        return total > 0 && transparent * 20 > total;
    }
}
