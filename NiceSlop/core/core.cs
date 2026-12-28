using System.Buffers.Binary;
using System.Collections;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace NiceSlop.Core;

/// <summary>
/// Результат сканирования VPK-файлов папки карты (Core.ScanVpk): основная карта, источник её имени,
/// VPK-файл, все играбельные карты, skybox-имена, prefab-имена и пояснения о пропусках.
/// Поля соответствуют старому словарю scan_vpk (map_name, map_src, vpk_name, map_names,
/// skyboxes, prefabs, vpk_skipped).
/// </summary>
public sealed class VpkScanInfo
{
    // Основная играбельная карта; пусто, если найден только prefab или карт нет.
    public string MapName { get; set; } = "";

    // Источник имени: "vpk" или "filename".
    public string MapSrc { get; set; } = "";

    // Имя VPK-файла, в котором лежит основная карта.
    public string VpkName { get; set; } = "";

    // Все играбельные карты (без skybox и prefab).
    public List<string> MapNames { get; set; } = new();

    // Имена skybox-карт.
    public List<string> Skyboxes { get; set; } = new();

    // Имена prefab-паков (не основные карты).
    public List<string> Prefabs { get; set; } = new();

    // Пояснения о пропущенных/нечитаемых вложениях.
    public List<string> VpkSkipped { get; set; } = new();

    // Ошибки чтения папки или VPK (занятый, повреждённый, нет доступа).
    public List<string> Errors { get; set; } = new();
}

/// <summary>
/// Ядро приложения: константы, чистые алгоритмы для карт, метаданных, VPK, локальных папок,
/// поиска Steam, запуска CS2, безопасной распаковки ZIP и времени (полный порт core.py).
/// Не зависит от WinForms; медленные методы рассчитаны на вызов из фонового потока.
/// </summary>
public static class Core
{
    /// <summary>
    /// Вложенный псевдоним сведений о приложении: позволяет писать Core.AppInfo.* там, где
    /// имя Core в файле - это статический класс ядра (например, через псевдоним using Core = ...).
    /// Значения те же, что у верхнеуровневого AppInfo (Version.cs).
    /// </summary>
    public static class AppInfo
    {
        // Название приложения.
        public const string AppName = global::NiceSlop.Core.AppInfo.AppName;

        // Версия приложения.
        public const string Version = global::NiceSlop.Core.AppInfo.Version;

        // Строка User-Agent.
        public const string UserAgent = global::NiceSlop.Core.AppInfo.UserAgent;

        // Полный заголовок окна.
        public const string DisplayTitle = global::NiceSlop.Core.AppInfo.DisplayTitle;

        // Имя папки данных.
        public const string DataFolderName = global::NiceSlop.Core.AppInfo.DataFolderName;

        // Имя переменной окружения для переопределения каталога данных.
        public const string HomeEnvVar = global::NiceSlop.Core.AppInfo.HomeEnvVar;
    }

    // Допустимые режимы: ALL только фильтр; остальные могут быть у карты.
    // KZ и BHOP объединены в KZ_BHOP, MG и COOP - в MG_COOP.
    public static readonly string[] Modes = { "ALL", "ZE", "ZM", "MG_COOP", "SURF", "KZ_BHOP", "OTHER" };

    // Порядок режимов для сортировки/отображения.
    public static readonly IReadOnlyDictionary<string, int> ModeOrder = new Dictionary<string, int>(StringComparer.Ordinal)
    {
        ["ALL"] = 0,
        ["ZE"] = 1,
        ["ZM"] = 2,
        ["MG_COOP"] = 3,
        ["SURF"] = 4,
        ["KZ_BHOP"] = 5,
        ["OTHER"] = 6,
    };

    public static bool IsMode(string? mode) => mode is not null && Array.IndexOf(Modes, mode) > 0;

    // Старые ключи объединённых режимов: только для чтения и миграции.
    private static readonly Dictionary<string, string> LegacyModes = new(StringComparer.OrdinalIgnoreCase)
    {
        ["MG"] = "MG_COOP",
        ["COOP"] = "MG_COOP",
        ["KZ"] = "KZ_BHOP",
        ["BHOP"] = "KZ_BHOP",
    };

    /// <summary>
    /// Приводит ключ режима к рабочему виду: старые KZ/BHOP/MG/COOP читаются как
    /// KZ_BHOP/MG_COOP. Возвращает пустую строку для неизвестного режима или ALL.
    /// </summary>
    public static string NormalizeMode(string? raw)
    {
        var text = (raw ?? "").Trim().ToUpperInvariant();
        if (text.Length == 0 || text == "ALL")
        {
            return "";
        }
        if (LegacyModes.TryGetValue(text, out var migrated))
        {
            return migrated;
        }
        return Array.IndexOf(Modes, text) > 0 ? text : "";
    }

    /// <summary>Ключ фильтра режима: старые значения мигрируют, неизвестные дают ALL.</summary>
    public static string NormalizeModeFilter(string? raw)
    {
        var text = (raw ?? "").Trim().ToUpperInvariant();
        if (text.Length == 0 || text == "ALL")
        {
            return "ALL";
        }
        var mode = NormalizeMode(text);
        return mode.Length > 0 ? mode : "ALL";
    }

    // Поля метаданных, которые хранятся в maps.json (порядок важен для читаемости файла).
    public static readonly string[] MetaKeys =
    {
        "title", "preview_url", "ws_updated", "ws_created", "ws_size", "creator", "author",
        "coauthors", "mode", "tags", "map_name", "map_src", "vpk_name", "map_names",
        "skyboxes", "prefabs", "fetched_at", "problem", "favorite",
    };

    // Поля локального кэша сканирования (local_scan.json и возврат InspectFolder).
    public static readonly string[] LocalKeys =
    {
        "pid", "sig", "size", "vpk_size", "map_name", "map_src", "map_names",
        "skyboxes", "prefabs", "vpk_name", "has_vpk", "local_ts", "local_src",
        "dl_ws_ts", "download_source", "scan_version", "vpk_skipped",
    };

    // Сигнатура VPK ("VPK\x34\x12" в little-endian).
    public const uint VpkSig = 0x55AA1234;

    // Индекс встроенных данных в VPK: 0x7FFF - данные после дерева в этом же файле.
    public const ushort VpkEmbedFirst = 0x7FFF;

    // Второе значение, которое старый код считал признаком встроенных данных (в 16-битном поле - 0xFFFF).
    public const uint VpkEmbedLast = 0xFFFFFFFF;

    // Ограничение на объём читаемых данных вложений (6 МБ), как VPK_CAP.
    public const int VpkCap = 6 * 1024 * 1024;

    // Версия формата кэша сканирования: v6 - добавлены настоящие ошибки чтения ScanErrors.
    public const int ScanVersion = 6;

    // Старый общий маркер v1.0/v1.1: только читается для миграции в niceslop_info_<id>.
    public const string LegacyMapInfoName = "niceslop_info.json";

    // Максимально допустимая глубина вложенности VPK при сканировании.
    private const int MaxVpkDepth = 10;

    // Максимальный допустимый размер дерева VPK (128 МБ) - защита от мусорных заголовков.
    private const int MaxVpkTreeLength = 128 * 1024 * 1024;

    // ------------------------------------------------------------------ базовые данные карты

    /// <summary>Создаёт новую карту с параметрами по умолчанию (как new_map в старом коде).</summary>
    public static MapInfo NewMap(string pid)
    {
        var id = pid ?? "";
        return new MapInfo
        {
            Id = id,
            Title = $"ID {id}",
            PreviewUrl = "",
            WsUpdated = null,
            WsCreated = null,
            WsSize = 0,
            Creator = "",
            Author = "",
            Coauthors = new List<string>(),
            Mode = "OTHER",
            Tags = "",
            MapName = "",
            MapSrc = "",
            VpkName = "",
            MapNames = new List<string>(),
            Skyboxes = new List<string>(),
            Prefabs = new List<string>(),
            FetchedAt = 0,
            Problem = "",
            Favorite = false,
            Installed = false,
            HasVpk = false,
            LocalTs = null,
            LocalSrc = "",
            LocalSize = 0,
            VpkSize = 0,
            DlWsTs = null,
            DownloadSource = "",
            VpkSkipped = new List<string>(),
            ScanErrors = new List<string>(),
            Cloud = null,
            Game = "",
            LocalKind = "",
            LocalPath = "",
            RawId = "",
            Builtin = false,
            InfoVersion = 0,
            InfoBacked = false,
        };
    }

    /// <summary>
    /// Копия локальной записи только с известными полями LOCAL_KEYS (без транзитного Reused).
    /// Списки копируются, чтобы кэш не делил изменяемые массивы с вызывающим кодом.
    /// </summary>
    public static LocalRecord LocalRecordOnly(LocalRecord record)
    {
        return new LocalRecord
        {
            Pid = record.Pid ?? "",
            Sig = record.Sig ?? "",
            Size = record.Size,
            VpkSize = record.VpkSize,
            MapName = record.MapName ?? "",
            MapSrc = record.MapSrc ?? "",
            MapNames = (record.MapNames ?? new List<string>()).ToList(),
            Skyboxes = (record.Skyboxes ?? new List<string>()).ToList(),
            Prefabs = (record.Prefabs ?? new List<string>()).ToList(),
            VpkName = record.VpkName ?? "",
            HasVpk = record.HasVpk,
            LocalTs = record.LocalTs,
            VersionTs = record.VersionTs,
            LocalSrc = record.LocalSrc ?? "",
            DlWsTs = record.DlWsTs,
            DownloadSource = record.DownloadSource ?? "",
            ScanVersion = record.ScanVersion,
            VpkSkipped = (record.VpkSkipped ?? new List<string>()).ToList(),
            ScanErrors = (record.ScanErrors ?? new List<string>()).ToList(),
            Reused = false,
        };
    }

    // ------------------------------------------------------------------ форматирование

    /// <summary>
    /// Человекочитаемый размер: "0 B", "1.0 KB", "1.0 MB", ... (как human в старом коде).
    /// null/нечисловое значение дают "?"; дробная часть отделяется точкой (инвариантная культура).
    /// </summary>
    public static string Human(object? value)
    {
        double number;
        try
        {
            number = value switch
            {
                null => double.NaN,
                bool flag => flag ? 1.0 : 0.0,
                string text => double.Parse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture),
                IConvertible convertible => convertible.ToDouble(CultureInfo.InvariantCulture),
                _ => double.NaN,
            };
        }
        catch (Exception)
        {
            return "?";
        }
        if (double.IsNaN(number) || double.IsInfinity(number))
        {
            return "?";
        }
        // Единицы идут по 1024; на последней (TB) останавливаемся в любом случае.
        var units = new[] { "B", "KB", "MB", "GB", "TB" };
        foreach (var unit in units)
        {
            if (number < 1024 || unit == "TB")
            {
                // Байты показываем целыми, остальное - с одним знаком после точки.
                return unit == "B"
                    ? number.ToString("F0", CultureInfo.InvariantCulture) + " B"
                    : number.ToString("F1", CultureInfo.InvariantCulture) + " " + unit;
            }
            number /= 1024;
        }
        return "?";
    }

    /// <summary>
    /// Дата из unix-секунд в локальном времени: "dd.MM.yyyy". Ноль, null, пустое значение и
    /// мусор дают missing (по умолчанию "-"), как fdate в старом коде.
    /// </summary>
    public static string Fdate(object? ts, string missing = "-")
    {
        long? seconds = null;
        try
        {
            if (ts is null || ts is bool)
            {
                return missing;
            }
            switch (ts)
            {
                case long l:
                    seconds = l;
                    break;
                case int i:
                    seconds = i;
                    break;
                case double d when !double.IsNaN(d) && !double.IsInfinity(d):
                    seconds = (long)d;
                    break;
                case string text when text.Trim().Length > 0:
                    if (long.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedLong))
                    {
                        seconds = parsedLong;
                    }
                    else if (double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsedDouble)
                             && !double.IsNaN(parsedDouble) && !double.IsInfinity(parsedDouble))
                    {
                        seconds = (long)parsedDouble;
                    }
                    break;
                default:
                    return missing;
            }
        }
        catch (Exception)
        {
            return missing;
        }
        if (seconds is null || seconds.Value == 0)
        {
            return missing;
        }
        try
        {
            // fromtimestamp в Python использует локальную зону; здесь так же.
            var moment = DateTimeOffset.FromUnixTimeSeconds(seconds.Value).ToLocalTime();
            return moment.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture);
        }
        catch (Exception)
        {
            return missing;
        }
    }

    /// <summary>
    /// ISO-дата/время -> unix-секунды. "Z" заменяется на "+00:00"; дата без зоны считается
    /// локальной. Пустое значение и мусор дают null (как iso_ts в старом коде).
    /// </summary>
    public static long? IsoTs(object? value)
    {
        if (value is null || value is bool)
        {
            return null;
        }
        string text;
        if (value is string s)
        {
            text = s;
        }
        else
        {
            try
            {
                text = Convert.ToString(value, CultureInfo.InvariantCulture) ?? "";
            }
            catch (Exception)
            {
                return null;
            }
        }
        if (text.Trim().Length == 0)
        {
            return null;
        }
        // Python заменяет Z на +00:00; дополнительно поддерживаем строчную z.
        var iso = text.Trim().Replace("Z", "+00:00", StringComparison.OrdinalIgnoreCase);
        if (!DateTimeOffset.TryParse(iso, CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeLocal | DateTimeStyles.AllowWhiteSpaces, out var moment))
        {
            return null;
        }
        try
        {
            return moment.ToUnixTimeSeconds();
        }
        catch (ArgumentOutOfRangeException)
        {
            return null;
        }
    }

    /// <summary>
    /// Режим карты по именам: сначала приоритетный префикс ze_/zm_/mg_/coop_/kz_/surf_/bhop_,
    /// затем ключевые слова в общей строке; иначе OTHER. ZE и ZM имеют приоритет над
    /// остальными режимами; KZ/BHOP дают KZ_BHOP, MG/COOP - MG_COOP.
    /// </summary>
    public static string ModeOf(params string?[] names)
    {
        names ??= Array.Empty<string?>();
        var lower = names.Where(name => !string.IsNullOrEmpty(name)).Select(name => name!.ToLowerInvariant()).ToList();
        // 1. ZE и ZM важнее остальных режимов: их явный префикс ищем во всех именах,
        // даже если раньше встретился surf_/mg_/kz_/bhop_. Например, ze_surf_froyo - это ZE.
        foreach (var name in lower)
        {
            var match = Regex.Match(name, @"^(ze|zm)[_\-]");
            if (match.Success)
            {
                return match.Groups[1].Value == "ze" ? "ZE" : "ZM";
            }
        }
        var joined = string.Join(" ", lower);
        // Подчёркивания и дефисы в именах файлов считаем разделителями слов:
        // surf_zombie_escape содержит слова zombie escape и должен быть ZE.
        var words = Regex.Replace(joined, @"[_\-]+", " ");
        if (words.Contains("zombie escape", StringComparison.Ordinal) || words.Contains("zombies escape", StringComparison.Ordinal))
        {
            return "ZE";
        }
        if (words.Contains("zombie mod", StringComparison.Ordinal) || words.Contains("zombie survival", StringComparison.Ordinal))
        {
            return "ZM";
        }
        // 2. Остальные явные префиксы имени: первый встретившийся задаёт режим.
        foreach (var name in lower)
        {
            var match = Regex.Match(name, @"^(mg|coop|kz|surf|bhop|bunnyhop)[_\-]");
            if (match.Success)
            {
                return match.Groups[1].Value switch
                {
                    "mg" or "coop" => "MG_COOP",
                    "kz" or "bhop" or "bunnyhop" => "KZ_BHOP",
                    var value => value.ToUpperInvariant(),
                };
            }
        }
        // 3. Ключевые слова в склеенной строке. ZE/ZM уже проверены выше и сюда не попадут.
        // MG и COOP объединены: minigame, mini game, co-op, cooperative, coop mode.
        if (joined.Contains("minigame", StringComparison.Ordinal) || joined.Contains("mini game", StringComparison.Ordinal) ||
            joined.Contains("mini-game", StringComparison.Ordinal) || joined.Contains("co-op", StringComparison.Ordinal) ||
            joined.Contains("cooperative", StringComparison.Ordinal) || joined.Contains("coop mode", StringComparison.Ordinal))
        {
            return "MG_COOP";
        }
        // KZ и BHOP объединены: kreedz, bhop, bunnyhop, bunny hop.
        if (Regex.IsMatch(joined, @"(?<![a-z])kz(?![a-z])") || joined.Contains("kreedz", StringComparison.Ordinal) ||
            Regex.IsMatch(joined, @"(?<![a-z])(?:bhop|bunnyhop|bunny[\s-]?hop)(?![a-z])"))
        {
            return "KZ_BHOP";
        }
        if (Regex.IsMatch(joined, @"(?<![a-z])surf(?![a-z])"))
        {
            return "SURF";
        }
        return "OTHER";
    }

    /// <summary>
    /// Пересчитывает режим карты: map_name -> title+tags -> vpk_name. Ручной режим не хранится -
    /// он всегда выводится из имён (как recompute_mode в старом коде).
    /// </summary>
    public static void RecomputeMode(MapInfo m)
    {
        // Все поля режима проверяются совместно, чтобы ZE/ZM из названия или тега
        // не терялись, если внутреннее имя начинается, например, с surf_.
        m.Mode = ModeOf(m.MapName, m.Title, m.Tags, m.VpkName);
    }

    /// <summary>
    /// Карта установлена, но не с чем сравнить версию: нет ни ответа Steam API (fetched_at),
    /// ни даты Workshop (ws_updated). Источник скачивания роли не играет.
    /// </summary>
    public static bool IsUnverified(MapInfo m)
    {
        if (!m.Installed || !m.HasVpk)
        {
            return false;
        }
        return m.FetchedAt == 0 && (m.WsUpdated ?? 0) == 0;
    }

    /// <summary>
    /// Статус карты: missing (не установлена), update (нет VPK или версия устарела),
    /// unverified (установлена, но нет метаданных Steam), ok (актуальна).
    /// Допуск сравнения размера: max(tolMin, ws_size * tolPct / 100).
    /// </summary>
    public static string StatusOf(MapInfo m, double tolPct = 0.5, long tolMin = 1048576)
    {
        if (!m.Installed)
        {
            return "missing";
        }
        if (!m.HasVpk)
        {
            return "update";
        }
        if (m.InfoBacked && m.Cloud is null)
        {
            return "local";
        }
        if (m.InfoBacked && m.Cloud is { } remote)
        {
            // Для локально установленной карты из веб-каталога сравниваем дату файла и размер архива.
            if (remote.Modified is > 0 && m.LocalTs is { } localTime && localTime >= remote.Modified.Value - 60)
            {
                return "ok";
            }
            if (remote.Size > 0 && m.LocalSize > 0)
            {
                long tolerance = Math.Max(tolMin, (long)(remote.Size * tolPct / 100.0));
                if (Math.Abs(m.LocalSize - remote.Size) <= tolerance)
                {
                    return "ok";
                }
            }
            if (remote.Modified is > 0)
            {
                return "update";
            }
        }
        if (IsUnverified(m))
        {
            return "unverified";
        }
        var ws = m.WsUpdated;
        var loc = m.LocalTs;
        string sourceKind = (m.DownloadSource ?? "").Trim().ToLowerInvariant();
        // Для архива из Яндекс.Диска или веб-каталога отметка dl_ws_ts ненадёжна:
        // раньше туда попадала дата последнего обновления Workshop, а не дата
        // скачанного архива. Так старый архив ошибочно считался актуальным.
        bool archiveDownload = sourceKind is "yandex" or "web";
        var downloaded = archiveDownload ? null : m.DlWsTs;
        // Если дата Workshop неизвестна, считаем установленную карту актуальной.
        if (ws is null || ws.Value == 0)
        {
            return "ok";
        }
        // Скачанная версия или локальная дата не старше ws_updated (с запасом 60 c) - актуальна.
        if (downloaded.HasValue && downloaded.Value >= ws.Value - 60)
        {
            return "ok";
        }
        if (loc.HasValue && loc.Value >= ws.Value - 60)
        {
            return "ok";
        }
        if (archiveDownload)
        {
            // У скачанного архива есть собственная дата версии. Сравниваем её с
            // датой Workshop до проверки размеров: старая и новая сборки могут
            // отличаться всего на сотню килобайт и попадать в допуск 0,5 %.
            long archiveStamp = Math.Max(m.VersionTs ?? 0, m.LocalTs ?? 0);
            if (archiveStamp > 0)
            {
                return archiveStamp >= ws.Value - 60 ? "ok" : "update";
            }
        }
        // Иначе сравниваем размеры VPK и Workshop в пределах допуска.
        var wsSize = m.WsSize;
        var vpkSize = m.VpkSize;
        if (wsSize > 0 && vpkSize > 0)
        {
            var tolerance = Math.Max(tolMin, (long)(wsSize * tolPct / 100.0));
            if (Math.Abs(vpkSize - wsSize) <= tolerance)
            {
                return "ok";
            }
        }
        return "update";
    }

    /// <summary>Строка для поиска: все текстовые поля карты, имена карт, skybox, prefab, авторы, теги (нижний регистр).</summary>
    public static string SearchHaystack(MapInfo m)
    {
        return string.Join(" ", new[]
        {
            m.Title ?? "",
            m.Id ?? "",
            m.MapName ?? "",
            string.Join(" ", m.MapNames ?? new List<string>()),
            string.Join(" ", m.Skyboxes ?? new List<string>()),
            string.Join(" ", m.Prefabs ?? new List<string>()),
            m.VpkName ?? "",
            m.Author ?? "",
            string.Join(" ", m.Coauthors ?? new List<string>()),
            m.Tags ?? "",
        }).ToLowerInvariant();
    }

    // Сравнение карт для выдачи: числовые ID по возрастанию, затем нечисловые как строки.
    private static int CompareBySteamId(MapInfo a, MapInfo b)
    {
        var aRaw = a.Id ?? "";
        var bRaw = b.Id ?? "";
        var aNumeric = long.TryParse(aRaw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var aNumber);
        var bNumeric = long.TryParse(bRaw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var bNumber);
        if (aNumeric && bNumeric)
        {
            return aNumber.CompareTo(bNumber);
        }
        // Числовые ID всегда идут раньше нечисловых.
        if (aNumeric)
        {
            return -1;
        }
        if (bNumeric)
        {
            return 1;
        }
        return string.CompareOrdinal(aRaw, bRaw);
    }

    /// <summary>
    /// Фильтрует и сортирует карты для списка/группы. Все списки (и "Все карты", и "Избранное")
    /// сортируются строго по числовому Steam ID по возрастанию; нечисловые ID идут после,
    /// отсортированные как строки; равные ключи сохраняют исходный порядок (сортировка стабильна).
    /// onlyIds ограничивает набор (группа); null - без ограничения, пустая коллекция - пустой результат.
    /// </summary>
    public static List<MapInfo> FilterAndSort(IEnumerable<MapInfo>? maps, string modeFilter, string? query,
        bool favoritesOnly = false, IEnumerable<string>? onlyIds = null)
    {
        var result = new List<MapInfo>();
        if (maps is null)
        {
            return result;
        }
        // Ограничение по ID: null - без ограничения; иначе множество допустимых ID.
        HashSet<string>? allowed = null;
        if (onlyIds is not null)
        {
            allowed = new HashSet<string>(StringComparer.Ordinal);
            foreach (var value in onlyIds)
            {
                if (value is not null)
                {
                    allowed.Add(value);
                }
            }
        }
        // Токены поиска: через пробел, AND; пустой запрос не фильтрует.
        var tokens = (query ?? "").Trim().ToLowerInvariant()
            .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        foreach (var m in maps)
        {
            if (m is null)
            {
                continue;
            }
            if (allowed is not null && !allowed.Contains(m.Id ?? ""))
            {
                continue;
            }
            if (modeFilter != "ALL" && m.Mode != modeFilter)
            {
                continue;
            }
            if (favoritesOnly && !m.Favorite)
            {
                continue;
            }
            if (tokens.Length > 0)
            {
                var haystack = SearchHaystack(m);
                var allFound = true;
                foreach (var token in tokens)
                {
                    if (!haystack.Contains(token, StringComparison.Ordinal))
                    {
                        allFound = false;
                        break;
                    }
                }
                if (!allFound)
                {
                    continue;
                }
            }
            result.Add(m);
        }
        // OrderBy в LINQ стабилен: карты с одинаковым ключом остаются в порядке добавления.
        return result.OrderBy(m => m, Comparer<MapInfo>.Create(CompareBySteamId)).ToList();
    }

    /// <summary>Перегрузка для словаря карт (state.Maps): сортирует его значения по тем же правилам.</summary>
    public static List<MapInfo> FilterAndSort(IDictionary<string, MapInfo>? maps, string modeFilter, string? query,
        bool favoritesOnly = false, IEnumerable<string>? onlyIds = null)
    {
        return FilterAndSort(maps?.Values, modeFilter, query, favoritesOnly, onlyIds);
    }

    /// <summary>
    /// Номера страниц для пагинации: для небольших списков - все страницы, иначе окно вокруг
    /// текущей с многоточиями (null). Текущая страница зажимается в [1, total]; total >= 1.
    /// </summary>
    public static List<int?> PageNumbers(int current, int total)
    {
        total = Math.Max(1, total);
        current = Math.Max(1, Math.Min(current, total));
        // До 7 страниц показываем все без пропусков.
        if (total <= 7)
        {
            var all = new List<int?>();
            for (var page = 1; page <= total; page++)
            {
                all.Add(page);
            }
            return all;
        }
        var pages = new SortedSet<int> { 1, total };
        // У начала списка показываем первые четыре страницы.
        if (current <= 3)
        {
            for (var page = 1; page <= 4; page++)
            {
                pages.Add(page);
            }
        }
        // У конца - последние четыре.
        if (current >= total - 2)
        {
            for (var page = total - 3; page <= total; page++)
            {
                pages.Add(page);
            }
        }
        // Всегда добавляем соседей текущей страницы.
        for (var page = Math.Max(2, current - 1); page <= Math.Min(total - 1, current + 1); page++)
        {
            pages.Add(page);
        }
        // Собираем результат; разрыв больше единицы заменяем многоточием.
        var result = new List<int?>();
        var previous = 0;
        foreach (var page in pages)
        {
            if (page - previous > 1)
            {
                result.Add(null);
            }
            result.Add(page);
            previous = page;
        }
        return result;
    }

    // ------------------------------------------------------------------ локальные метаданные

    // Токены Valve KeyValues: строка в кавычках, фигурные скобки или слово без пробелов/кавычек/скобок.
    private static readonly Regex KvTokenRegex = new("\"(?:\\\\.|[^\"\\\\])*\"|[{}]|[^\\s{}\"]+",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    // Экранированные символы внутри строки KV: \X -> X.
    private static readonly Regex KvUnescapeRegex = new(@"\\(.)", RegexOptions.Singleline | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    /// <summary>
    /// Разбирает текст Valve KeyValues (ACF/VDF/publish_data.txt) в дерево словарей. Повторяющиеся
    /// ключи перезаписываются; вложенный блок без ключа получает имя "_anon". Ошибки синтаксиса
    /// не бросаются: незакрытые блоки просто игнорируются (как в старом parse_kv).
    /// </summary>
    public static Dictionary<string, object?> ParseKv(string text)
    {
        var root = new Dictionary<string, object?>(StringComparer.Ordinal);
        if (string.IsNullOrEmpty(text))
        {
            return root;
        }
        // Стек вложенных словарей; верхний - текущий блок.
        var stack = new Stack<Dictionary<string, object?>>();
        stack.Push(root);
        string? key = null;
        foreach (Match match in KvTokenRegex.Matches(text))
        {
            var token = match.Value;
            if (token == "{")
            {
                // Открываем вложенный блок под текущим ключом (или "_anon", если ключа нет).
                var child = new Dictionary<string, object?>(StringComparer.Ordinal);
                stack.Peek()[key ?? "_anon"] = child;
                key = null;
                stack.Push(child);
            }
            else if (token == "}")
            {
                // Закрываем блок; лишние закрывающие скобки игнорируются.
                if (stack.Count > 1)
                {
                    stack.Pop();
                }
            }
            else
            {
                var value = UnquoteKv(token);
                if (key is null)
                {
                    key = value;
                }
                else
                {
                    stack.Peek()[key] = value;
                    key = null;
                }
            }
        }
        return root;
    }

    // Снимает кавычки и раскрывает \-экранирование у строкового токена KV.
    private static string UnquoteKv(string token)
    {
        if (token.Length >= 2 && token[0] == '"')
        {
            var inner = token[1..^1];
            return KvUnescapeRegex.Replace(inner, "$1");
        }
        return token;
    }

    // Превращает значение (строку/число/узел JSON) в текст для проверки "цифр"; null для неподходящих типов.
    private static string? KvDigitText(object? value)
    {
        switch (value)
        {
            case null:
            case bool:
                return null;
            case string text:
                return text;
            case long number:
                return number >= 0 ? number.ToString(CultureInfo.InvariantCulture) : null;
            case int number:
                return number >= 0 ? number.ToString(CultureInfo.InvariantCulture) : null;
            case JsonValue node:
                if (node.TryGetValue<string>(out var s))
                {
                    return s;
                }
                if (node.TryGetValue<long>(out var l))
                {
                    return l >= 0 ? l.ToString(CultureInfo.InvariantCulture) : null;
                }
                // Дробные числа не считаются "цифрами" (isdigit у float в Python не проходит).
                return null;
            case JsonElement element:
                // KvTime принимает и JsonElement (например, из JsonDocument): строки и целые числа.
                if (element.ValueKind == JsonValueKind.String)
                {
                    return element.GetString() ?? "";
                }
                if (element.ValueKind == JsonValueKind.Number && element.TryGetInt64(out var jsonInteger))
                {
                    return jsonInteger >= 0 ? jsonInteger.ToString(CultureInfo.InvariantCulture) : null;
                }
                return null;
            default:
                return null;
        }
    }

    // Рекурсивный обход дерева KV для поиска ключей со словом "time" и числовым значением.
    private static void WalkKvTimes(object? node, Dictionary<string, long> found)
    {
        if (node is null)
        {
            return;
        }
        if (node is JsonObject jsonObject)
        {
            foreach (var pair in jsonObject)
            {
                ConsiderKvTime(pair.Key, pair.Value, found);
                WalkKvTimes(pair.Value, found);
            }
            return;
        }
        if (node is JsonArray jsonArray)
        {
            foreach (var item in jsonArray)
            {
                WalkKvTimes(item, found);
            }
            return;
        }
        if (node is JsonElement element)
        {
            if (element.ValueKind == JsonValueKind.Object)
            {
                foreach (var property in element.EnumerateObject())
                {
                    ConsiderKvTime(property.Name, property.Value, found);
                    WalkKvTimes(property.Value, found);
                }
            }
            else if (element.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in element.EnumerateArray())
                {
                    WalkKvTimes(item, found);
                }
            }
            return;
        }
        if (node is IDictionary dictionary)
        {
            // Dictionary<string, object?> из ParseKv и любые другие словари.
            foreach (DictionaryEntry pair in dictionary)
            {
                var key = pair.Key?.ToString() ?? "";
                ConsiderKvTime(key, pair.Value, found);
                WalkKvTimes(pair.Value, found);
            }
            return;
        }
        if (node is IEnumerable enumerable && node is not string)
        {
            foreach (var item in enumerable)
            {
                WalkKvTimes(item, found);
            }
        }
    }

    // Проверяет одну пару ключ/значение: ключ содержит "time", значение - целое из 10 цифр в диапазоне
    // 1_000_000_000 < n < 2_500_000_000; сохраняет первое вхождение для каждого ключа.
    private static void ConsiderKvTime(string key, object? value, Dictionary<string, long> found)
    {
        var lower = (key ?? "").ToLowerInvariant();
        if (!lower.Contains("time", StringComparison.Ordinal))
        {
            return;
        }
        var text = KvDigitText(value);
        if (text is null || text.Length == 0 || text.Length > 18)
        {
            return;
        }
        // str.isdigit(): только цифры; знак/пробелы не допускаются.
        foreach (var ch in text)
        {
            if (ch < '0' || ch > '9')
            {
                return;
            }
        }
        if (!long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var number))
        {
            return;
        }
        if (number > 1_000_000_000L && number < 2_500_000_000L)
        {
            found.TryAdd(lower, number);
        }
    }

    /// <summary>
    /// Ищет в дереве (словари из ParseKv, JsonObject/JsonArray, JsonElement, любые IDictionary)
    /// временную метку: ключ со словом "time" и числом в диапазоне 1e9..2.5e9. Приоритет:
    /// time_updated, timeupdated, time_published, timepublished, time_created, timecreated;
    /// иначе - первая найденная. Нет меток - null.
    /// </summary>
    public static long? KvTime(object? obj)
    {
        var found = new Dictionary<string, long>(StringComparer.Ordinal);
        WalkKvTimes(obj, found);
        // Сначала проверяем предпочтительные имена в фиксированном порядке.
        foreach (var key in new[] { "time_updated", "timeupdated", "time_published", "timepublished", "time_created", "timecreated" })
        {
            if (found.TryGetValue(key, out var value))
            {
                return value;
            }
        }
        // Затем - любую найденную метку (порядок вставки сохраняется в Dictionary).
        foreach (var value in found.Values)
        {
            return value;
        }
        return null;
    }

    /// <summary>
    /// Читает маркер из папки карты. Новый файл называется niceslop_info_&lt;id&gt;;
    /// для старых установок допускается чтение niceslop_info.json.
    /// </summary>
    public static JsonObject ReadMarker(string folder, string? rawId = null)
    {
        try
        {
            rawId ??= Path.GetFileName(folder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            if (rawId.StartsWith(".tmp_", StringComparison.OrdinalIgnoreCase))
            {
                rawId = rawId[5..];
            }
            var modern = Path.Combine(folder, GameMapLibrary.InfoFileName(rawId));
            if (File.Exists(modern))
            {
                return Storage.ReadJson(modern, null) as JsonObject ?? new JsonObject();
            }
            // Storage.ReadJson сам глотает ошибки чтения/JSON и возвращает fallback.
            return Storage.ReadJson(Path.Combine(folder, LegacyMapInfoName), null) as JsonObject ?? new JsonObject();
        }
        catch (Exception)
        {
            return new JsonObject();
        }
    }

    // Источник установки из полей маркера: явный download_source, иначе method/source.
    // Нужен и для старых маркеров, и для канонического документа профиля.
    private static string MarkerSource(string? explicitSource, string? method = null, string? sourceUrl = null)
    {
        var value = (explicitSource ?? "").Trim().ToLowerInvariant();
        if (value is "yandex" or "web" or "steam" or "manual" or "external")
        {
            return value;
        }
        var markerMethod = (method ?? "").ToLowerInvariant();
        var markerUrl = (sourceUrl ?? "").Trim().ToLowerInvariant();
        if (markerMethod.Contains("steamcmd", StringComparison.Ordinal) || markerUrl == "steam")
        {
            return "steam";
        }
        if (markerUrl.StartsWith("http://", StringComparison.Ordinal) || markerUrl.StartsWith("https://", StringComparison.Ordinal))
        {
            return "external";
        }
        return "";
    }

    // Текст JSON-значения (строка/число/bool) для полей маркера; объекты/массивы -> "".
    private static string NodeText(JsonNode? node)
    {
        if (node is not JsonValue value)
        {
            return "";
        }
        if (value.TryGetValue<string>(out var text))
        {
            return text;
        }
        if (value.TryGetValue<bool>(out var flag))
        {
            return flag ? "true" : "false";
        }
        if (value.TryGetValue<long>(out var integer))
        {
            return integer.ToString(CultureInfo.InvariantCulture);
        }
        if (value.TryGetValue<double>(out var number))
        {
            return number.ToString(CultureInfo.InvariantCulture);
        }
        return "";
    }

    // Терпимый разбор целого из JSON-узла (число/числовая строка); bool и мусор -> false.
    private static bool TryNodeLong(JsonNode? node, out long number)
    {
        number = 0;
        if (node is not JsonValue value)
        {
            return false;
        }
        if (value.TryGetValue<long>(out var integer))
        {
            number = integer;
            return true;
        }
        if (value.TryGetValue<double>(out var d) && !double.IsNaN(d) && !double.IsInfinity(d)
            && d >= long.MinValue && d <= long.MaxValue)
        {
            number = (long)d;
            return true;
        }
        if (value.TryGetValue<string>(out var text))
        {
            var clean = text.Trim();
            if (long.TryParse(clean, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
            {
                number = parsed;
                return true;
            }
            if (double.TryParse(clean, NumberStyles.Float, CultureInfo.InvariantCulture, out var d2)
                && !double.IsNaN(d2) && !double.IsInfinity(d2) && d2 >= long.MinValue && d2 <= long.MaxValue)
            {
                number = (long)d2;
                return true;
            }
        }
        return false;
    }

    // Regex для аварийного извлечения времени обновления из publish_data.txt.
    private static readonly Regex PublishTimeRegex = new(@"time[_ ]?updated\D{0,5}(\d{9,11})",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    // Текстовая кодировка UTF-8 с заменой битых последовательностей на пустоту (как errors="ignore").
    private static readonly Encoding Utf8IgnoreErrors = Encoding.GetEncoding(65001,
        new EncoderReplacementFallback(""), new DecoderReplacementFallback(""));

    // Читает текстовый файл как UTF-8 с BOM/без и игнорированием битых байт.
    private static string ReadTextIgnoringErrors(string path)
    {
        var bytes = File.ReadAllBytes(path);
        var offset = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF ? 3 : 0;
        return Utf8IgnoreErrors.GetString(bytes, offset, bytes.Length - offset);
    }

    /// <summary>
    /// Определяет локальную версию карты и источник. Порядок: publish_data.txt (JSON или
    /// KeyValues, затем regex) -> маркер (version_ts) -> mtime publish_data.txt -> ACF ->
    /// максимальный mtime VPK верхнего уровня. Ничего не найдено - (null, "").
    /// </summary>
    public static (long? Timestamp, string Source) ReadLocalVersion(string folder, IReadOnlyDictionary<string, long> acf, string pid,
        long? savedVersionTs = null, bool allowLegacyMarker = true)
    {
        var publish = Path.Combine(folder, "publish_data.txt");
        // 1. publish_data.txt: сначала как JSON, затем как KeyValues, затем регулярным выражением.
        if (File.Exists(publish))
        {
            try
            {
                var text = ReadTextIgnoringErrors(publish);
                long? stamp;
                try
                {
                    // JsonNode.Parse может вернуть null для "null" - это не ошибка, метки просто нет.
                    stamp = KvTime(JsonNode.Parse(text));
                }
                catch (JsonException)
                {
                    // Не JSON - пробуем формат Valve KeyValues.
                    stamp = KvTime(ParseKv(text));
                }
                if (stamp is null)
                {
                    // Последний шанс: ищем "time_updated ... <10-11 цифр>" в сыром тексте.
                    var match = PublishTimeRegex.Match(text);
                    if (match.Success && long.TryParse(match.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed))
                    {
                        stamp = parsed;
                    }
                }
                if (stamp.HasValue && stamp.Value != 0)
                {
                    return (stamp, "publish_data.txt");
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
            {
                // Нечитаемый publish_data.txt - переходим к следующему источнику.
            }
        }
        // 2. Маркер скачивания: version_ts из профиля (или старого файла рядом с картой).
        if (savedVersionTs is > 1_000_000_000L)
        {
            return (savedVersionTs, "download marker");
        }
        if (allowLegacyMarker)
        {
            var marker = ReadMarker(folder);
            if (marker.Count > 0 && TryNodeLong(marker["version_ts"], out var markerStamp) && markerStamp > 1_000_000_000L)
            {
                return (markerStamp, "download marker");
            }
        }
        // 3. Время изменения publish_data.txt.
        if (File.Exists(publish))
        {
            try
            {
                var mtime = new DateTimeOffset(File.GetLastWriteTimeUtc(publish), TimeSpan.Zero).ToUnixTimeSeconds();
                return (mtime, "publish_data.txt mtime");
            }
            catch (Exception)
            {
                // Не удалось получить mtime - идём дальше.
            }
        }
        // 4. Steam ACF: время обновления из appworkshop_730.acf.
        if (acf is not null && acf.TryGetValue(pid, out var acfStamp))
        {
            return (acfStamp, "Steam ACF");
        }
        // 5. Максимальное время изменения VPK-файлов верхнего уровня.
        try
        {
            long maxStamp = 0;
            foreach (var path in Directory.EnumerateFiles(folder, "*", SearchOption.TopDirectoryOnly))
            {
                if (!string.Equals(Path.GetExtension(path), ".vpk", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                try
                {
                    var stamp = new DateTimeOffset(File.GetLastWriteTimeUtc(path), TimeSpan.Zero).ToUnixTimeSeconds();
                    if (stamp > maxStamp)
                    {
                        maxStamp = stamp;
                    }
                }
                catch (Exception)
                {
                    // Отдельный файл может исчезнуть во время сканирования - пропускаем.
                }
            }
            if (maxStamp > 0)
            {
                return (maxStamp, ".vpk mtime");
            }
        }
        catch (Exception)
        {
            // Папка недоступна - локальной версии нет.
        }
        return (null, "");
    }

    // Regex для строк libraryfolders.vdf: "(path|цифры)" "значение".
    private static readonly Regex LibraryFoldersRegex = new("\"(?:path|\\d+)\"\\s*\"((?:\\\\.|[^\"\\\\])*)\"",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    /// <summary>
    /// Читает steamapps/workshop/appworkshop_730.acf (на два уровня выше папки 730) и возвращает
    /// словарь {ID карты: timeupdated} для установленных элементов Workshop. Любая ошибка - пустой словарь.
    /// </summary>
    public static Dictionary<string, long> LoadAcf(string workshopFolder)
    {
        var result = new Dictionary<string, long>(StringComparer.Ordinal);
        try
        {
            var full = Path.GetFullPath(workshopFolder ?? "").TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            // .../steamapps/workshop/content/730 -> .../steamapps/workshop/appworkshop_730.acf.
            var parent1 = Path.GetDirectoryName(full);
            var parent2 = parent1 is null ? null : Path.GetDirectoryName(parent1);
            if (string.IsNullOrEmpty(parent2))
            {
                return result;
            }
            var path = Path.Combine(parent2, "appworkshop_730.acf");
            if (!File.Exists(path))
            {
                return result;
            }
            var text = ReadTextIgnoringErrors(path);
            var kv = ParseKv(text);
            // Структура: AppWorkshop -> WorkshopItemsInstalled -> <pid> -> {timeupdated: "..."}.
            if (kv.TryGetValue("AppWorkshop", out var appWorkshop) && appWorkshop is Dictionary<string, object?> appDict
                && appDict.TryGetValue("WorkshopItemsInstalled", out var installed) && installed is Dictionary<string, object?> items)
            {
                foreach (var pair in items)
                {
                    if (pair.Value is not Dictionary<string, object?> value)
                    {
                        continue;
                    }
                    if (value.TryGetValue("timeupdated", out var timeValue))
                    {
                        var digits = KvDigitText(timeValue);
                        // timeupdated должен быть строкой из цифр (как str(...).isdigit()).
                        if (!string.IsNullOrEmpty(digits) && digits.All(char.IsDigit)
                            && long.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var stamp))
                        {
                            result[pair.Key] = stamp;
                        }
                    }
                }
            }
        }
        catch (Exception)
        {
            // Битый/недоступный ACF равносилен его отсутствию.
        }
        return result;
    }

    // ------------------------------------------------------------------ VPK: низкоуровневый разбор

    // Одна запись дерева VPK: путь, расширение, preload, номер архива, смещение и длина данных.
    private sealed class VpkEntry
    {
        public string Dir = "";
        public string Name = "";
        public string Ext = "";
        public int Preload;
        public int Arch;
        public long Off;
        public long Length;
        // Позиция preload-байтов внутри дерева (абсолютная, от начала дерева).
        public int PreOff;
    }

    // Читает строку с нулевым терминатором из дерева VPK; при отсутствии терминатора - ошибка.
    private static string ReadTreeString(byte[] tree, ref int pos)
    {
        var end = Array.IndexOf(tree, (byte)0, pos);
        if (end < 0)
        {
            throw new InvalidDataException("bad vpk tree");
        }
        var value = Encoding.UTF8.GetString(tree, pos, end - pos);
        pos = end + 1;
        return value;
    }

    /// <summary>
    /// Разбирает дерево VPK: ext\0 (dir\0 (name\0 запись18 байт preload...)\0)\0. Каждая запись -
    /// crc(I), preload(H), archive(H), offset(I), length(I), term(H). При обрыве/ошибке возвращает
    /// уже разобранную часть (как старый vpk_tree_entries).
    /// </summary>
    private static List<VpkEntry> ParseVpkTree(byte[] tree)
    {
        var entries = new List<VpkEntry>();
        var pos = 0;
        try
        {
            while (true)
            {
                var ext = ReadTreeString(tree, ref pos);
                if (ext.Length == 0)
                {
                    break;
                }
                while (true)
                {
                    var directory = ReadTreeString(tree, ref pos);
                    if (directory.Length == 0)
                    {
                        break;
                    }
                    while (true)
                    {
                        var name = ReadTreeString(tree, ref pos);
                        if (name.Length == 0)
                        {
                            break;
                        }
                        // Запись фиксированного размера 18 байт; если не помещается - дерево обрезано.
                        if (pos + 18 > tree.Length)
                        {
                            throw new InvalidDataException("truncated vpk tree");
                        }
                        var span = tree.AsSpan(pos, 18);
                        // crc не нужен для наших задач, но читаем структуру целиком.
                        _ = BinaryPrimitives.ReadUInt32LittleEndian(span);
                        var preload = BinaryPrimitives.ReadUInt16LittleEndian(span[4..]);
                        var archive = BinaryPrimitives.ReadUInt16LittleEndian(span[6..]);
                        var offset = BinaryPrimitives.ReadUInt32LittleEndian(span[8..]);
                        var length = BinaryPrimitives.ReadUInt32LittleEndian(span[12..]);
                        _ = BinaryPrimitives.ReadUInt16LittleEndian(span[16..]);
                        var preOff = pos + 18;
                        pos += 18;
                        entries.Add(new VpkEntry
                        {
                            Dir = directory.Replace('\\', '/').Trim('/'),
                            Name = name,
                            Ext = ext.ToLowerInvariant(),
                            Preload = preload,
                            Arch = archive,
                            Off = offset,
                            Length = length,
                            PreOff = preOff,
                        });
                        // За preload-байтами в дереве сразу идут данные следующей записи.
                        pos += preload;
                        if (pos > tree.Length)
                        {
                            throw new InvalidDataException("truncated vpk tree");
                        }
                    }
                }
            }
        }
        catch (Exception error) when (error is InvalidDataException or ArgumentOutOfRangeException)
        {
            // Обрезанное/битое дерево: возвращаем то, что успели разобрать.
        }
        return entries;
    }

    /// <summary>
    /// Диапазон байт, составленный из сегментов файлов: (путь, начало, длина). VPK бывает
    /// разделён на _dir.vpk и части _000.vpk, а также вложен в другой VPK; работа с диапазонами
    /// позволяет читать все раскладки без копирования больших файлов.
    /// </summary>
    private sealed class Blob
    {
        public readonly List<(string Path, long Start, long Length)> Segments = new();

        public Blob(IEnumerable<(string Path, long Start, long Length)> segments)
        {
            // Сегменты нулевой/отрицательной длины не имеют смысла - отбрасываем.
            foreach (var segment in segments)
            {
                if (segment.Length > 0)
                {
                    Segments.Add(segment);
                }
            }
        }

        // Суммарная длина диапазона.
        public long Length
        {
            get
            {
                long total = 0;
                foreach (var segment in Segments)
                {
                    total += segment.Length;
                }
                return total;
            }
        }

        /// <summary>Создаёт диапазон из файла целиком.</summary>
        public static Blob FromFile(string path)
        {
            var length = new FileInfo(path).Length;
            return new Blob(new[] { (path, 0L, length) });
        }

        /// <summary>Вырезает поддиапазон [offset, offset+length), обрезая сегменты по границам.</summary>
        public Blob Slice(long offset, long length)
        {
            var end = offset + length;
            var parts = new List<(string Path, long Start, long Length)>();
            long cursor = 0;
            foreach (var segment in Segments)
            {
                var segEnd = cursor + segment.Length;
                if (segEnd <= offset)
                {
                    cursor = segEnd;
                    continue;
                }
                if (cursor >= end)
                {
                    break;
                }
                var lo = Math.Max(offset, cursor) - cursor;
                var hi = Math.Min(end, segEnd) - cursor;
                if (hi > lo)
                {
                    parts.Add((segment.Path, segment.Start + lo, hi - lo));
                }
                cursor = segEnd;
            }
            return new Blob(parts);
        }

        /// <summary>
        /// Читает не более size байт с offset. Ошибка ввода-вывода обрывает чтение и возвращает
        /// уже прочитанное (как старый _Blob.read); это позволяет сканеру пережить пропавшую часть.
        /// </summary>
        public byte[] Read(long offset, int size)
        {
            if (size <= 0 || offset < 0 || offset >= Length)
            {
                return Array.Empty<byte>();
            }
            var end = Math.Min(Length, offset + size);
            using var output = new MemoryStream();
            long cursor = 0;
            foreach (var segment in Segments)
            {
                var segEnd = cursor + segment.Length;
                if (segEnd <= offset)
                {
                    cursor = segEnd;
                    continue;
                }
                if (cursor >= end)
                {
                    break;
                }
                var lo = Math.Max(offset, cursor) - cursor;
                var hi = Math.Min(end, segEnd) - cursor;
                var want = (int)(hi - lo);
                try
                {
                    using var handle = new FileStream(segment.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    handle.Seek(segment.Start + lo, SeekOrigin.Begin);
                    var buffer = new byte[want];
                    var got = 0;
                    while (got < want)
                    {
                        var read = handle.Read(buffer, got, want - got);
                        if (read <= 0)
                        {
                            break;
                        }
                        got += read;
                    }
                    output.Write(buffer, 0, got);
                    // Недочитанная часть означает обрыв файла - дальше читать нечего.
                    if (got < want)
                    {
                        break;
                    }
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException)
                {
                    break;
                }
                cursor = segEnd;
            }
            return output.ToArray();
        }
    }

    // Разборщик внешней части архива (foo_000.vpk) для верхнего VPK-файла.
    private delegate Blob? PartResolver(VpkArchive archive, VpkEntry entry);

    /// <summary>
    /// Разобранный VPK: заголовок (v1 - 12 байт, v2 - 28 байт), дерево и ленивое чтение записей.
    /// Данные с archive=0x7FFF (или 0xFFFF) лежат сразу после дерева; внешние - в частях _000.vpk.
    /// </summary>
    private sealed class VpkArchive
    {
        public readonly Blob Source;
        public readonly PartResolver? Resolver;
        public readonly int Version;
        public readonly int HeaderLength;
        public readonly int TreeLength;
        public readonly long DataBase;
        public readonly List<VpkEntry> Entries;

        /// <summary>Читает и проверяет заголовок и дерево; при неверной сигнатуре/обрыве - InvalidDataException.</summary>
        public VpkArchive(Blob blob, PartResolver? resolver = null)
        {
            Source = blob;
            Resolver = resolver;
            // Читаем максимум 28 байт: для v1 значимы первые 12.
            var head = blob.Read(0, 28);
            if (head.Length < 12)
            {
                throw new InvalidDataException("bad vpk header");
            }
            var signature = BinaryPrimitives.ReadUInt32LittleEndian(head.AsSpan(0, 4));
            var version = BinaryPrimitives.ReadUInt32LittleEndian(head.AsSpan(4, 4));
            if (signature != VpkSig || (version != 1 && version != 2))
            {
                throw new InvalidDataException("bad vpk signature");
            }
            Version = (int)version;
            HeaderLength = version == 1 ? 12 : 28;
            // Если первый read вернул меньше заголовка (например, VPK вложен и сегмент короче), дочитываем.
            if (head.Length < HeaderLength)
            {
                var more = blob.Read(head.Length, HeaderLength - head.Length);
                var combined = new byte[head.Length + more.Length];
                Buffer.BlockCopy(head, 0, combined, 0, head.Length);
                Buffer.BlockCopy(more, 0, combined, head.Length, more.Length);
                head = combined;
            }
            if (head.Length < HeaderLength)
            {
                throw new InvalidDataException("truncated vpk header");
            }
            var rawTreeLength = BinaryPrimitives.ReadUInt32LittleEndian(head.AsSpan(8, 4));
            // Дерево должно быть ненулевым и не больше 128 МБ.
            if (rawTreeLength == 0 || rawTreeLength > (uint)MaxVpkTreeLength)
            {
                throw new InvalidDataException("bad vpk tree length");
            }
            TreeLength = (int)rawTreeLength;
            // В v2 контрольная сумма и подпись идут ПОСЛЕ данных, поэтому данные всегда сразу за деревом.
            DataBase = HeaderLength + TreeLength;
            var tree = blob.Read(HeaderLength, TreeLength);
            if (tree.Length < TreeLength)
            {
                throw new InvalidDataException("truncated vpk tree");
            }
            Entries = ParseVpkTree(tree);
        }

        // Признак встроенных данных: 0x7FFF; 0xFFFF - то же значение в 16-битном поле архива.
        private static bool IsEmbedded(int archive)
        {
            return archive == VpkEmbedFirst || archive == 0xFFFF;
        }

        /// <summary>
        /// Возвращает Blob содержимого записи: preload из дерева + данные (встроенные или из
        /// внешней части). null - если внешняя часть не найдена.
        /// </summary>
        public Blob? EntryBlob(VpkEntry entry)
        {
            var parts = new List<(string Path, long Start, long Length)>();
            // 1. Preload-байты лежат в дереве сразу после 18-байтной записи.
            if (entry.Preload > 0)
            {
                var preload = Source.Slice(HeaderLength + entry.PreOff, entry.Preload);
                parts.AddRange(preload.Segments);
            }
            // 2. Основные данные: встроенные - от начала данных; внешние - из части архива.
            if (entry.Length > 0)
            {
                if (IsEmbedded(entry.Arch))
                {
                    var embedded = Source.Slice(DataBase + entry.Off, entry.Length);
                    parts.AddRange(embedded.Segments);
                }
                else if (Resolver is not null)
                {
                    var part = Resolver(this, entry);
                    if (part is null)
                    {
                        return null;
                    }
                    var sliced = part.Slice(entry.Off, entry.Length);
                    parts.AddRange(sliced.Segments);
                }
                else
                {
                    return null;
                }
            }
            return new Blob(parts);
        }
    }

    // Имя внешней части: "foo_dir.vpk" + archive=3 -> "foo_003.vpk".
    private static string TopPartName(string stem, int arch)
    {
        if (stem.EndsWith("_dir", StringComparison.OrdinalIgnoreCase))
        {
            stem = stem[..^4];
        }
        return $"{stem}_{arch:000}.vpk";
    }

    /// <summary>Открывает VPK верхнего уровня с разборщиком внешних частей в той же папке.</summary>
    private static VpkArchive OpenTopVpk(string path)
    {
        var directory = Path.GetDirectoryName(path) ?? "";
        var stem = Path.GetFileNameWithoutExtension(path);
        Blob? Resolve(VpkArchive _archive, VpkEntry entry)
        {
            try
            {
                var candidate = Path.Combine(directory, TopPartName(stem, entry.Arch));
                if (File.Exists(candidate))
                {
                    return Blob.FromFile(candidate);
                }
            }
            catch (Exception)
            {
                // Недоступная часть архива равносильна её отсутствию.
            }
            return null;
        }
        return new VpkArchive(Blob.FromFile(path), Resolve);
    }

    /// <summary>
    /// Разборщик частей для VPK, вложенного в родительский VPK: ищет соседний элемент
    /// &lt;имя&gt;_&lt;NNN&gt;.vpk (с учётом варианта _dir) в папке вложения, затем в maps и в корне.
    /// </summary>
    private static PartResolver NestedPartResolver(VpkArchive parentArchive, VpkEntry parentEntry)
    {
        return (archive, entry) =>
        {
            var stem = parentEntry.Name ?? "";
            var candidates = new List<string> { stem };
            if (stem.EndsWith("_dir", StringComparison.OrdinalIgnoreCase))
            {
                candidates.Add(stem[..^4]);
            }
            var directories = new[] { parentEntry.Dir ?? "", "maps", "" };
            foreach (var candidateStem in candidates)
            {
                var candidate = $"{candidateStem}_{entry.Arch:000}";
                foreach (var directory in directories)
                {
                    foreach (var sibling in parentArchive.Entries)
                    {
                        // Ищем VPK-файл с тем же именем и в той же папке (без учёта регистра).
                        if (sibling.Ext == "vpk"
                            && string.Equals(sibling.Name, candidate, StringComparison.OrdinalIgnoreCase)
                            && string.Equals(sibling.Dir ?? "", directory, StringComparison.OrdinalIgnoreCase))
                        {
                            return parentArchive.EntryBlob(sibling);
                        }
                    }
                }
            }
            return null;
        };
    }

    // Служебные проверки путей внутри VPK: каталог maps/** либо любая папка prefab/prefabs.
    private static bool UnderMaps(VpkEntry entry)
    {
        var directory = (entry.Dir ?? "").ToLowerInvariant().Trim('/');
        return directory == "maps" || directory.StartsWith("maps/", StringComparison.Ordinal);
    }

    private static bool InPrefab(string? directory)
    {
        foreach (var part in (directory ?? "").ToLowerInvariant().Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (part == "prefab" || part == "prefabs")
            {
                return true;
            }
        }
        return false;
    }

    private static string VpkEntryPath(VpkEntry entry)
    {
        var parts = new List<string>();
        if (!string.IsNullOrEmpty(entry.Dir))
        {
            parts.Add(entry.Dir);
        }
        if (!string.IsNullOrEmpty(entry.Name))
        {
            parts.Add(entry.Name);
        }
        return string.Join("/", parts);
    }

    /// <summary>
    /// Skybox-карта: настоящая VPK-карта, но не основная игровая. Признаки: "skybox" в имени
    /// или окончания _sky, _3dsky, 3dsky (без учёта регистра).
    /// </summary>
    public static bool IsSkyboxName(string? name)
    {
        var low = (name ?? "").ToLowerInvariant();
        return low.Length > 0 && (low.Contains("skybox", StringComparison.Ordinal)
                                  || low.EndsWith("_sky", StringComparison.Ordinal)
                                  || low.EndsWith("_3dsky", StringComparison.Ordinal)
                                  || low.EndsWith("3dsky", StringComparison.Ordinal));
    }

    // Первая обычная карта; skybox берётся, только если обычных карт нет вовсе.
    private static string PrimaryBsp(IReadOnlyList<string> names)
    {
        foreach (var name in names)
        {
            if (!IsSkyboxName(name))
            {
                return name;
            }
        }
        return names.Count > 0 ? names[0] : "";
    }

    // Состояние сканирования одной папки: множества имён и словари "имя -> верхний VPK".
    private sealed class ScanState
    {
        public readonly HashSet<string> Normal = new(StringComparer.Ordinal);
        public readonly HashSet<string> Sky = new(StringComparer.Ordinal);
        public readonly HashSet<string> Prefab = new(StringComparer.Ordinal);
        public readonly HashSet<string> Fallbacks = new(StringComparer.Ordinal);
        public readonly Dictionary<string, string> ByName = new(StringComparer.Ordinal);
        public readonly Dictionary<string, string> PrefabByName = new(StringComparer.Ordinal);
        public readonly List<string> Skipped = new();
        // Настоящие ошибки чтения (занятый или повреждённый VPK), без информационных пропусков.
        public readonly List<string> Errors = new();
    }

    /// <summary>
    /// Запоминает найденное имя и верхний VPK, в котором оно лежит. Prefab-имена хранятся
    /// отдельно, чтобы prefab, найденный первым, не "украл" vpk_name у обычной карты или skybox
    /// с тем же именем; обычные карты и skybox имеют приоритет над prefab.
    /// </summary>
    private static void RecordName(ScanState state, string? rawName, string topName, bool forceMap = false, bool prefab = false)
    {
        var name = (rawName ?? "").Trim();
        if (name.Length == 0)
        {
            return;
        }
        if (prefab)
        {
            state.PrefabByName.TryAdd(name, topName);
            state.Prefab.Add(name);
            return;
        }
        state.ByName.TryAdd(name, topName);
        if (!forceMap && IsSkyboxName(name))
        {
            state.Sky.Add(name);
        }
        else
        {
            state.Normal.Add(name);
        }
    }

    // Добавляет пояснение о пропуске, не допуская дублей (как _add_note).
    private static void AddNote(ScanState state, string text)
    {
        if (!state.Skipped.Contains(text))
        {
            state.Skipped.Add(text);
        }
    }

    // Добавляет настоящую ошибку чтения VPK в отдельный список (для карточки и статуса).
    private static void AddError(ScanState state, string text)
    {
        AddNote(state, text);
        if (!state.Errors.Contains(text))
        {
            state.Errors.Add(text);
        }
    }

    // Regex имени части вложенного архива: "<имя>_NNN".
    private static readonly Regex ArchivePartNameRegex = new(@"\A(.+)_\d{3}\z",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    /// <summary>
    /// true, если entry - часть данных (maps/foo_000.vpk) другого вложенного VPK (maps/foo.vpk
    /// или maps/foo_dir.vpk) в той же папке; такие части не считаются отдельными картами.
    /// </summary>
    private static bool IsNestedArchivePart(List<VpkEntry> entries, VpkEntry entry)
    {
        var match = ArchivePartNameRegex.Match(entry.Name ?? "");
        if (!match.Success)
        {
            return false;
        }
        var directory = (entry.Dir ?? "").ToLowerInvariant();
        var baseName = match.Groups[1].Value.ToLowerInvariant();
        foreach (var other in entries)
        {
            if (ReferenceEquals(other, entry) || other.Ext != "vpk")
            {
                continue;
            }
            if (!string.Equals((other.Dir ?? "").ToLowerInvariant(), directory, StringComparison.Ordinal))
            {
                continue;
            }
            var otherName = (other.Name ?? "").ToLowerInvariant();
            if (otherName == baseName || otherName == baseName + "_dir")
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// Собирает играбельные карты, skybox и prefab из одного VPK (рекурсивно по вложенным VPK).
    /// Карта Source 2 - это VPK, в дереве которого есть скомпилированный vmap_c; старые карты
    /// с BSP тоже принимаются. VPK с vmap_c под prefab/prefabs - ассет-пак, а не основная карта.
    /// VPK без карт и без вложенных карт в maps/** становится запасным именем (fallback) либо,
    /// если он лежит в prefab-контексте, только пояснением.
    /// </summary>
    private static void ScanArchive(VpkArchive archive, string topName, ScanState state, int depth = 0,
        string mapName = "", string directory = "", bool prefabContext = false)
    {
        // Защита от патологической/циклической вложенности.
        if (depth > MaxVpkDepth)
        {
            AddNote(state, $"{topName}: слишком глубокая вложенность VPK");
            return;
        }
        // Prefab-контекст наследуется: всё внутри prefab-контейнера тоже считается prefab.
        var prefabHere = prefabContext || InPrefab(directory);

        // 1. Собственный vmap_c текущего архива: если архиву передано имя карты - это карта
        //    (или prefab, если vmap_c лежит в prefab-папке). Проверяем до спуска в обёртки.
        var ownExts = new HashSet<string>(archive.Entries.Select(item => item.Ext), StringComparer.Ordinal);
        if (ownExts.Contains("vmap_c") && mapName.Length > 0)
        {
            var ownPrefab = prefabHere || archive.Entries.Any(item => item.Ext == "vmap_c" && InPrefab(item.Dir ?? ""));
            RecordName(state, mapName, topName, prefab: ownPrefab);
        }

        // Сначала находим и открываем все непосредственно вложенные VPK (в maps/** или prefab-папках).
        var children = new List<(VpkEntry Entry, VpkArchive Nested, string EntryPath, bool IsMap, bool PrefabChild)>();
        foreach (var entry in archive.Entries)
        {
            if (entry.Ext != "vpk" || string.IsNullOrEmpty(entry.Name)
                || !(UnderMaps(entry) || InPrefab(entry.Dir ?? "")))
            {
                continue;
            }
            // Части данных вложенного архива не являются самостоятельными VPK.
            if (IsNestedArchivePart(archive.Entries, entry))
            {
                continue;
            }
            var entryPath = VpkEntryPath(entry);
            var prefabChild = prefabHere || InPrefab(entry.Dir ?? "");
            var blob = archive.EntryBlob(entry);
            if (blob is null)
            {
                AddNote(state, $"{entryPath}: часть архива не найдена");
                continue;
            }
            VpkArchive nested;
            try
            {
                nested = new VpkArchive(blob, NestedPartResolver(archive, entry));
            }
            catch (Exception error) when (error is InvalidDataException or ArgumentException)
            {
                AddError(state, $"{entryPath}: VPK не читается: {error.Message}");
                continue;
            }
            var innerExts = new HashSet<string>(nested.Entries.Select(item => item.Ext), StringComparer.Ordinal);
            var isMap = innerExts.Contains("vmap_c");
            if (isMap)
            {
                // Вложенный VPK с vmap_c - играбельная карта, если только он не под maps/prefabs.
                RecordName(state, entry.Name, topName, prefab: prefabChild);
            }
            children.Add((entry, nested, entryPath, isMap, prefabChild));
        }

        // 2. Старые карты: играбельный BSP внутри maps/** или prefab-папки.
        foreach (var entry in archive.Entries)
        {
            if (entry.Ext == "bsp" && !string.IsNullOrEmpty(entry.Name)
                && (UnderMaps(entry) || InPrefab(entry.Dir ?? "")))
            {
                RecordName(state, entry.Name, topName, prefab: prefabHere || InPrefab(entry.Dir ?? ""));
            }
        }

        // 3. Обходим все вложенные VPK (включая те, что сами являются картами и обёртками).
        //    Только после этого обхода ребёнок без найденных карт может стать fallback-именем.
        foreach (var (entry, nested, entryPath, isMap, prefabChild) in children)
        {
            var before = (state.Normal.Count, state.Sky.Count, state.Prefab.Count);
            ScanArchive(nested, topName, state, depth + 1, mapName: entry.Name,
                directory: entry.Dir ?? "", prefabContext: prefabChild);
            var after = (state.Normal.Count, state.Sky.Count, state.Prefab.Count);
            if (!isMap && after == before)
            {
                if (prefabChild)
                {
                    if (!IsSkyboxName(entry.Name))
                    {
                        // Ассет-пак под maps/prefabs без vmap_c и без вложенных карт - не карта.
                        AddNote(state, $"{entryPath}: VPK без vmap_c - не карта");
                    }
                }
                else
                {
                    // Обёртка без карт: имя файла может быть запасным именем карты.
                    state.Fallbacks.Add(entry.Name);
                    state.ByName.TryAdd(entry.Name, topName);
                }
            }
        }
    }

    // Сканирует один VPK верхнего уровня: при ошибке открытия пишет пояснение и не бросает.
    private static void ScanOneVpk(string path, ScanState state)
    {
        VpkArchive archive;
        try
        {
            archive = OpenTopVpk(path);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException or NotSupportedException)
        {
            // Причина сохраняется дословно: занятый файл, нет прав, повреждённый заголовок.
            AddError(state, $"{Path.GetFileName(path)}: VPK не читается: {error.Message}");
            return;
        }
        var stem = Path.GetFileNameWithoutExtension(path);
        if (stem.EndsWith("_dir", StringComparison.OrdinalIgnoreCase))
        {
            stem = stem[..^4];
        }
        ScanArchive(archive, Path.GetFileName(path), state, mapName: stem);
    }

    // VPK верхнего уровня в папке: только файлы *.vpk (без рекурсии), сортировка по имени без регистра.
    private static List<string> TopLevelVpks(string folder, List<string>? errors = null)
    {
        var result = new List<string>();
        try
        {
            foreach (var path in Directory.EnumerateFiles(folder, "*", SearchOption.TopDirectoryOnly))
            {
                if (string.Equals(Path.GetExtension(path), ".vpk", StringComparison.OrdinalIgnoreCase))
                {
                    result.Add(path);
                }
            }
            // Сортировка как в старом коде: key = имя файла в нижнем регистре.
            result.Sort((a, b) => StringComparer.Ordinal.Compare(
                Path.GetFileName(a).ToLowerInvariant(), Path.GetFileName(b).ToLowerInvariant()));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            // Недоступную папку не скрываем: причина попадёт в ошибки сканирования.
            errors?.Add($"папка недоступна: {error.Message}");
        }
        return result;
    }

    // true для файла-части foo_000.vpk, у которого рядом есть foo_dir.vpk.
    private static bool IsArchivePart(string path)
    {
        var stem = Path.GetFileNameWithoutExtension(path);
        if (!Regex.IsMatch(stem, @"_\d{3}\z", RegexOptions.CultureInvariant))
        {
            return false;
        }
        try
        {
            var directory = Path.GetDirectoryName(path) ?? "";
            var dirName = stem[..^4] + "_dir.vpk";
            return File.Exists(Path.Combine(directory, dirName));
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>
    /// Главная функция сканирования VPK в папке карты. Возвращает VpkScanInfo: основную карту,
    /// все карты/skybox/prefab-имена, имя VPK и пояснения. _dir.vpk обрабатываются первыми;
    /// файлы-части _000.vpk пропускаются, если есть их _dir.vpk (иначе - как самостоятельные).
    /// Если карт нет, но есть запасные имена - берётся первое по алфавиту (map_src="vpk").
    /// Если и их нет - аварийный вариант по имени файла вида ze_/zm_/mg_ (map_src="filename").
    /// </summary>
    public static VpkScanInfo ScanVpk(string folder)
    {
        var info = new VpkScanInfo();
        var vpks = TopLevelVpks(folder, info.Errors);
        if (info.Errors.Count > 0)
        {
            info.VpkSkipped.AddRange(info.Errors);
        }
        if (vpks.Count == 0)
        {
            return info;
        }
        // Корневые VPK: все, кроме частей _000.vpk (если есть _dir.vpk); если корней нет - все.
        var roots = vpks.Where(path => !IsArchivePart(path)).ToList();
        if (roots.Count == 0)
        {
            roots = new List<string>(vpks);
        }
        // Сначала _dir.vpk, затем остальные (порядок внутри групп сохраняется).
        var order = roots.Where(path => Path.GetFileNameWithoutExtension(path).EndsWith("_dir", StringComparison.Ordinal))
            .Concat(roots.Where(path => !Path.GetFileNameWithoutExtension(path).EndsWith("_dir", StringComparison.Ordinal)))
            .ToList();
        var state = new ScanState();
        foreach (var path in order)
        {
            ScanOneVpk(path, state);
        }
        // Сортировка имён по алфавиту (для стабильного вывода и выбора основной карты).
        var normalList = state.Normal.OrderBy(name => name, StringComparer.Ordinal).ToList();
        var skyList = state.Sky.OrderBy(name => name, StringComparer.Ordinal).ToList();
        // Обычные карты и skybox имеют приоритет над prefab с тем же именем.
        var prefabList = state.Prefab.Where(name => !state.Normal.Contains(name) && !state.Sky.Contains(name))
            .OrderBy(name => name, StringComparer.Ordinal).ToList();
        if (normalList.Count > 0 || skyList.Count > 0 || prefabList.Count > 0)
        {
            // Основная карта - первая обычная; если обычных нет, первая skybox.
            var primary = PrimaryBsp(normalList.Concat(skyList).ToList());
            string vpkName;
            if (primary.Length > 0)
            {
                vpkName = state.ByName.GetValueOrDefault(primary, "");
            }
            else
            {
                // Только prefab-паки: map_name остаётся пустым, но vpk_name указывает на prefab-VPK.
                vpkName = state.PrefabByName.GetValueOrDefault(prefabList[0], "");
            }
            info.MapName = primary;
            info.MapSrc = "vpk";
            info.VpkName = vpkName;
            info.MapNames = normalList;
            info.Skyboxes = skyList;
            info.Prefabs = prefabList;
            info.VpkSkipped = state.Skipped.ToList();
            info.Errors.AddRange(state.Errors);
            return info;
        }
        if (state.Fallbacks.Count > 0)
        {
            // Карт нет, но есть VPK-обёртки: имя первой по алфавиту считается именем карты.
            var primary = state.Fallbacks.OrderBy(name => name, StringComparer.Ordinal).First();
            info.MapName = primary;
            info.MapSrc = "vpk";
            info.MapNames = new List<string> { primary };
            info.VpkName = state.ByName.GetValueOrDefault(primary, "");
            info.VpkSkipped = state.Skipped.ToList();
            info.Errors.AddRange(state.Errors);
            return info;
        }
        // Аварийный вариант: имя файла вида ze_xxx / zm_xxx / mg_xxx (кроме skybox-имён).
        foreach (var path in order)
        {
            var stem = Path.GetFileNameWithoutExtension(path);
            if (stem.EndsWith("_dir", StringComparison.OrdinalIgnoreCase))
            {
                stem = stem[..^4];
            }
            if (IsSkyboxName(stem))
            {
                continue;
            }
            if (Regex.IsMatch(stem, @"^[a-z]{2,6}[_\-]\w", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
            {
                info.MapName = stem;
                info.MapSrc = "filename";
                info.VpkName = Path.GetFileName(path);
                return info;
            }
        }
        info.VpkSkipped = state.Skipped.ToList();
        info.VpkSkipped.Add("игровые карты не найдены (в VPK нет vmap_c или bsp)");
        info.Errors.AddRange(state.Errors);
        return info;
    }

    /// <summary>
    /// Проверка одного VPK для личной папки: основная карта, все имена и причина ошибки.
    /// Пустая ошибка при пустом результате означает, что файл прочитан, но картой не является.
    /// </summary>
    public static (string Primary, List<string> Names, string Error) ProbeVpkMap(string vpkPath)
    {
        var state = new ScanState();
        ScanOneVpk(vpkPath, state);
        if (state.Errors.Count > 0)
        {
            return ("", new List<string>(), state.Errors[0]);
        }
        var normal = state.Normal.OrderBy(name => name, StringComparer.Ordinal).ToList();
        var skyboxes = state.Sky.OrderBy(name => name, StringComparer.Ordinal).ToList();
        var prefabs = state.Prefab.Where(name => !state.Normal.Contains(name) && !state.Sky.Contains(name))
            .OrderBy(name => name, StringComparer.Ordinal).ToList();
        var names = normal.Concat(skyboxes).Concat(prefabs).Distinct(StringComparer.Ordinal)
            .OrderBy(name => name, StringComparer.Ordinal).ToList();
        if (names.Count == 0)
        {
            names = state.Fallbacks.OrderBy(name => name, StringComparer.Ordinal).ToList();
        }
        return (PrimaryBsp(normal.Concat(skyboxes).ToList()), names, "");
    }

    /// <summary>
    /// Упрощённый разбор одного VPK: (обычные карты, skybox, fallback-имена), все по алфавиту.
    /// Prefab-имена сюда не входят - для них используйте ScanVpk.
    /// </summary>
    public static (List<string> Normal, List<string> Skyboxes, List<string> Fallbacks) VpkBspNames(string vpkPath)
    {
        var state = new ScanState();
        ScanOneVpk(vpkPath, state);
        return (
            state.Normal.OrderBy(name => name, StringComparer.Ordinal).ToList(),
            state.Sky.OrderBy(name => name, StringComparer.Ordinal).ToList(),
            state.Fallbacks.OrderBy(name => name, StringComparer.Ordinal).ToList());
    }

    /// <summary>
    /// Упрощённый разбор: (основная играбельная карта, все имена). Prefab-имена попадают во
    /// второй список, но никогда не выбираются основной картой.
    /// </summary>
    public static (string Primary, List<string> Names) VpkMapName(string vpkPath)
    {
        var state = new ScanState();
        ScanOneVpk(vpkPath, state);
        var normal = state.Normal.OrderBy(name => name, StringComparer.Ordinal).ToList();
        var skyboxes = state.Sky.OrderBy(name => name, StringComparer.Ordinal).ToList();
        var prefabs = state.Prefab.Where(name => !state.Normal.Contains(name) && !state.Sky.Contains(name))
            .OrderBy(name => name, StringComparer.Ordinal).ToList();
        var names = normal.Concat(skyboxes).Concat(prefabs).Distinct(StringComparer.Ordinal)
            .OrderBy(name => name, StringComparer.Ordinal).ToList();
        if (names.Count == 0)
        {
            names = state.Fallbacks.OrderBy(name => name, StringComparer.Ordinal).ToList();
        }
        return (PrimaryBsp(normal.Concat(skyboxes).ToList()), names);
    }

    // ------------------------------------------------------------------ папка карты

    /// <summary>Рекурсивный размер папки в байтах; недоступные файлы/папки пропускаются.</summary>
    public static long FolderSize(string path)
    {
        long total = 0;
        try
        {
            // Перебираем все файлы рекурсивно; ошибки доступа к отдельным элементам не фатальны.
            var options = new EnumerationOptions
            {
                RecurseSubdirectories = true,
                IgnoreInaccessible = true,
                ReturnSpecialDirectories = false,
                AttributesToSkip = 0,
            };
            foreach (var file in Directory.EnumerateFiles(path, "*", options))
            {
                try
                {
                    var name = Path.GetFileName(file);
                    if (name == LegacyMapInfoName || name.StartsWith("niceslop_info_", StringComparison.OrdinalIgnoreCase))
                    {
                        // Собственные метаданные NiceSlop не входят в вес карты.
                        continue;
                    }
                    total += new FileInfo(file).Length;
                }
                catch (Exception)
                {
                    // Файл исчез/недоступен - просто не учитываем его размер.
                }
            }
        }
        catch (Exception)
        {
            // Недоступная папка - 0 байт.
        }
        return total;
    }

    // Параметры компактной сериализации отпечатка (без отступов, кириллица не экранируется).
    private static readonly JsonSerializerOptions SignatureJsonOptions = new()
    {
        WriteIndented = false,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>
    /// Дешёвый отпечаток папки: SHA-1 от [acf_ts, [[имя, размер, mtime_ns], ...]] для файлов,
    /// влияющих на данные: *.vpk, publish_data.txt, маркер. Рекурсивный размер и дерево VPK -
    /// дорогая часть, поэтому неизменный отпечаток позволяет переиспользовать прошлый результат.
    /// Ошибка чтения папки -> "".
    /// </summary>
    public static string FolderSignature(string folder, long? acfTs = null)
    {
        var rows = new List<(string Name, long Size, long MtimeNs)>();
        try
        {
            foreach (var file in Directory.EnumerateFiles(folder, "*", SearchOption.TopDirectoryOnly))
            {
                var name = Path.GetFileName(file);
                var low = name.ToLowerInvariant();
                if (!(low.EndsWith(".vpk", StringComparison.Ordinal)
                      || low == "publish_data.txt"
                      || low == LegacyMapInfoName
                      || low.StartsWith("niceslop_info_", StringComparison.Ordinal)))
                {
                    continue;
                }
                try
                {
                    var info = new FileInfo(file);
                    if (!info.Exists)
                    {
                        continue;
                    }
                    // mtime_ns: 100-нс тики .NET переводятся в наносекунды (как st_mtime_ns).
                    var mtimeNs = (info.LastWriteTimeUtc.Ticks - DateTime.UnixEpoch.Ticks) * 100L;
                    rows.Add((name, info.Length, mtimeNs));
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    // Файл исчез во время чтения - пропускаем.
                }
            }
        }
        catch (Exception)
        {
            return "";
        }
        // Сортировка по имени (как rows.sort() в старом коде: сначала имя, затем размер, затем mtime).
        rows.Sort((a, b) =>
        {
            var byName = StringComparer.Ordinal.Compare(a.Name, b.Name);
            if (byName != 0)
            {
                return byName;
            }
            var bySize = a.Size.CompareTo(b.Size);
            return bySize != 0 ? bySize : a.MtimeNs.CompareTo(b.MtimeNs);
        });
        try
        {
            // Собираем ровно ту же структуру, что и старый код: [acf_ts, [[name,size,mtime_ns],...]].
            var payload = new object?[]
            {
                acfTs ?? 0L,
                rows.Select(row => new object?[] { row.Name, row.Size, row.MtimeNs }).ToArray(),
            };
            var json = JsonSerializer.Serialize(payload, SignatureJsonOptions);
            var hash = SHA1.HashData(Encoding.UTF8.GetBytes(json));
            return Convert.ToHexString(hash).ToLowerInvariant();
        }
        catch (Exception)
        {
            return "";
        }
    }

    /// <summary>
    /// Сканирует одну папку карты, переиспользуя prior при совпадении отпечатка, версии кэша (5)
    /// и отсутствии force. Возвращает null, если папки нет. Поле Reused показывает, была ли
    /// пропущена дорогая часть; в кэш оно не пишется.
    /// </summary>
    public static LocalRecord? InspectFolder(string folder, string pid, long? acfTs = null, LocalRecord? prior = null, bool force = false,
        string? metaBase = null)
    {
        if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder))
        {
            return null;
        }
        var signature = FolderSignature(folder, acfTs);
        // Дёшево проверяем доступность VPK (занятый файл не открывается на чтение), не разбирая дерево.
        var vpkErrors = new List<string>();
        var reachableVpks = TopLevelVpks(folder, vpkErrors);
        foreach (var vpk in reachableVpks)
        {
            try
            {
                using var probe = new FileStream(vpk, FileMode.Open, FileAccess.Read, FileShare.Read);
                _ = probe.ReadByte();
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                vpkErrors.Add($"{Path.GetFileName(vpk)}: файл занят или недоступен: {error.Message}");
            }
        }
        // Канонический документ профиля заменяет старый маркер в папке карты. Если он уже есть,
        // старый файл рядом с картой больше не читаем: он нужен только для первичной миграции.
        MapInfo? savedInfo = null;
        if (!string.IsNullOrWhiteSpace(metaBase))
        {
            savedInfo = GameMapLibrary.ReadInfo(GameMapLibrary.InfoStoragePath(pid, metaBase));
        }
        long? savedVersionTs = savedInfo?.VersionTs;
        if (savedVersionTs is null && savedInfo is not null && savedInfo.LocalSrc == "download marker")
        {
            savedVersionTs = savedInfo.LocalTs;
        }
        // ACF передаём в ReadLocalVersion только для этого pid (как {pid: acf_ts} в старом коде).
        var acf = new Dictionary<string, long>(StringComparer.Ordinal);
        if (acfTs.HasValue)
        {
            acf[pid] = acfTs.Value;
        }
        var (localTs, localSrc) = ReadLocalVersion(folder, acf, pid, savedVersionTs, allowLegacyMarker: savedInfo is null);
        long? dlWsTs = null;
        string markerSource;
        long? markerVersionTs = savedVersionTs;
        if (savedInfo is not null)
        {
            // Все данные бывшего маркера уже в профиле: читаем их из niceslop_info_<id>.
            dlWsTs = savedInfo.DlWsTs;
            markerSource = MarkerSource(savedInfo.DownloadSource, savedInfo.Method, savedInfo.SourceUrl);
        }
        else
        {
            // Первичная миграция старого маркера из папки карты (только чтение).
            var marker = ReadMarker(folder);
            if (TryNodeLong(marker["steam_time_updated_at_download"], out var markerVersion) && markerVersion != 0)
            {
                dlWsTs = markerVersion;
            }
            if (markerVersionTs is null && TryNodeLong(marker["version_ts"], out var legacyVersion) && legacyVersion > 1_000_000_000L)
            {
                markerVersionTs = legacyVersion;
            }
            markerSource = MarkerSource(NodeText(marker["download_source"]), NodeText(marker["method"]), NodeText(marker["source"]));
        }
        // Кэш годится, только если отпечаток непустой и совпал, а запись сделана текущей версией сканера.
        if (!force && prior is not null && signature.Length > 0 && prior.Sig == signature && prior.ScanVersion == ScanVersion &&
            vpkErrors.Count == 0)
        {
            var cached = LocalRecordOnly(prior);
            cached.LocalTs = localTs;
            cached.LocalSrc = localSrc;
            cached.DlWsTs = dlWsTs;
            cached.DownloadSource = markerSource;
            cached.VersionTs = markerVersionTs;
            cached.Reused = true;
            return cached;
        }
        // Размер VPK верхнего уровня (без рекурсии), как в старом коде.
        var vpks = reachableVpks.Count > 0 ? reachableVpks : TopLevelVpks(folder);
        long vpkSize = 0;
        foreach (var path in vpks)
        {
            try
            {
                vpkSize += new FileInfo(path).Length;
            }
            catch (Exception)
            {
                // Пропавший VPK не учитываем.
            }
        }
        var info = ScanVpk(folder);
        var size = FolderSize(folder);
        // Ошибки доступности и ошибки разбора VPK объединяются без повторов.
        var scanErrors = new List<string>(vpkErrors);
        foreach (var error in info.Errors)
        {
            if (!scanErrors.Contains(error))
            {
                scanErrors.Add(error);
            }
        }
        var skipped = info.VpkSkipped.ToList();
        foreach (var error in vpkErrors)
        {
            if (!skipped.Contains(error))
            {
                skipped.Add(error);
            }
        }
        return new LocalRecord
        {
            Pid = pid ?? "",
            Sig = signature,
            Size = size,
            VpkSize = vpkSize,
            MapName = info.MapName,
            MapSrc = info.MapSrc,
            MapNames = info.MapNames,
            Skyboxes = info.Skyboxes,
            Prefabs = info.Prefabs,
            VpkName = info.VpkName,
            HasVpk = vpks.Count > 0,
            LocalTs = localTs,
            VersionTs = markerVersionTs,
            LocalSrc = localSrc,
            DlWsTs = dlWsTs,
            DownloadSource = markerSource,
            ScanVersion = ScanVersion,
            VpkSkipped = skipped,
            ScanErrors = scanErrors,
            Reused = false,
        };
    }

    /// <summary>
    /// Сбрасывает локальное состояние карты (карта удалена/папка не найдена). Имена из VPK
    /// (map_name, vpk_name и т.п.) не очищаются - как в старом clear_local_state.
    /// </summary>
    public static void ClearLocalState(MapInfo m)
    {
        m.Installed = false;
        m.HasVpk = false;
        m.LocalTs = null;
        m.VersionTs = null;
        m.LocalSrc = "";
        m.DlWsTs = null;
        m.DownloadSource = "";
        m.LocalSize = 0;
        m.VpkSize = 0;
        m.ScanErrors = new List<string>();
    }

    /// <summary>
    /// Применяет результат сканирования к карте: флаги установки, размеры, версии, имена карт/
    /// skybox/prefab и режим. Особый случай prefab-only: map_name пустой, но map_src="vpk"
    /// сохраняется, чтобы UI мог показать prefab-имена; старые имена сбрасываются, если новых нет.
    /// </summary>
    public static void ApplyLocalRecord(MapInfo m, LocalRecord record)
    {
        m.Installed = true;
        m.HasVpk = record.HasVpk;
        m.LocalTs = record.LocalTs;
        // Старый index.json мог не содержать version_ts: нулевой кэш не должен
        // затирать значение, уже прочитанное из канонического документа профиля.
        if (record.VersionTs is not null)
        {
            m.VersionTs = record.VersionTs;
        }
        m.LocalSrc = record.LocalSrc ?? "";
        m.DownloadSource = record.DownloadSource ?? "";
        string sourceKind = m.DownloadSource.Trim().ToLowerInvariant();
        // Дата Workshop относится к SteamCMD-загрузке. Для архивов Yandex/web
        // сохранённое старое значение dl_ws_ts могло быть выставлено ошибочно.
        m.DlWsTs = sourceKind is "yandex" or "web" ? null : record.DlWsTs;
        m.LocalSize = record.Size;
        m.VpkSize = record.VpkSize;
        if (!string.IsNullOrEmpty(record.MapName))
        {
            // Обычный случай: есть основная карта.
            m.MapName = record.MapName;
            m.MapSrc = record.MapSrc ?? "";
        }
        else if (record.MapSrc is "vpk" or "filename")
        {
            // Только prefab-пак: основного имени нет, но источник "vpk" сохраняем для UI.
            m.MapName = "";
            m.MapSrc = record.MapSrc;
        }
        else if (m.MapSrc is "vpk" or "filename")
        {
            // Раньше имя было из VPK/файла, теперь его нет - очищаем, чтобы не показывать устаревшее.
            m.MapName = "";
            m.MapSrc = "";
        }
        m.MapNames = (record.MapNames ?? new List<string>()).ToList();
        m.Skyboxes = (record.Skyboxes ?? new List<string>()).ToList();
        m.Prefabs = (record.Prefabs ?? new List<string>()).ToList();
        m.VpkSkipped = (record.VpkSkipped ?? new List<string>()).ToList();
        m.ScanErrors = (record.ScanErrors ?? new List<string>()).ToList();
        // vpk_name обновляем, только если сканер его нашёл (иначе сохраняем прежнее значение).
        if (!string.IsNullOrEmpty(record.VpkName))
        {
            m.VpkName = record.VpkName;
        }
        RecomputeMode(m);
    }

    // ------------------------------------------------------------------ Steam: поиск и запуск

    // Нормализованный ключ пути для сравнения (нижний регистр на Windows, полный путь).
    private static string PathKey(string text)
    {
        try
        {
            // normpath снимает завершающий разделитель (кроме корня диска); затем normcase на Windows
            // приводит путь к нижнему регистру - поэтому C:\Steam и C:\Steam\ дают один ключ.
            return PathStandard.Key(text);
        }
        catch (Exception)
        {
            return text.ToLowerInvariant();
        }
    }

    /// <summary>
    /// Убирает дубли путей и возвращает каноническое написание Windows: заглавная
    /// буква диска, обратные слэши, без завершающего разделителя.
    /// </summary>
    public static List<string> DedupePaths(IEnumerable<string?> paths)
    {
        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        if (paths is null)
        {
            return result;
        }
        foreach (var raw in paths)
        {
            var text = (raw ?? "").Trim();
            if (text.Length == 0)
            {
                continue;
            }
            var key = PathKey(text);
            if (!seen.Add(key))
            {
                continue;
            }
            result.Add(PathStandard.NormalizeExisting(text));
        }
        return result;
    }

    /// <summary>
    /// true, если путь совпадает с исключённой папкой или лежит внутри неё.
    /// Сравнение регистронезависимое, по каноническому виду пути Windows.
    /// </summary>
    public static bool IsPathExcluded(string? path, IEnumerable<string?>? excluded)
    {
        string target = PathStandard.Key(path);
        if (target.Length == 0 || excluded is null)
        {
            return false;
        }
        foreach (var raw in excluded)
        {
            string root = PathStandard.Key(raw);
            if (root.Length == 0)
            {
                continue;
            }
            if (string.Equals(target, root, StringComparison.Ordinal))
            {
                return true;
            }
            string prefix = root.EndsWith('\\') ? root : root + "\\";
            if (target.StartsWith(prefix, StringComparison.Ordinal))
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// Активные корни поиска: добавленные пользователем и автонайденные, кроме исключённых
    /// кнопкой "Удалить". Исключение родительской папки не скрывает дочерний корень,
    /// если тот сам присутствует в списке (например, ручной корень библиотеки и её steamapps).
    /// </summary>
    public static List<string> ActiveSearchPaths(IEnumerable<string?>? manual, IEnumerable<string?>? detected,
        IEnumerable<string?>? excluded)
    {
        // Для элементов списка исключение сравнивается по точному пути: убранный ручной
        // родитель не должен скрывать отдельно перечисленный дочерний steamapps.
        var excludedKeys = new HashSet<string>(
            (excluded ?? Enumerable.Empty<string?>()).Select(PathStandard.Key).Where(key => key.Length > 0),
            StringComparer.Ordinal);
        return DedupePaths((manual ?? Enumerable.Empty<string?>()).Concat(detected ?? Enumerable.Empty<string?>())
            .Where(path => !excludedKeys.Contains(PathStandard.Key(path))));
    }

    /// <summary>
    /// Убирает устаревшие исключения-предки: если в исключения попала родительская папка
    /// (например, корень библиотеки), а автонайденный steamapps внутри неё не исключён,
    /// такое исключение не должно скрывать и удалять дочернюю библиотеку.
    /// </summary>
    public static List<string> PruneShadowingExclusions(IEnumerable<string?>? detected,
        IEnumerable<string?>? excluded)
    {
        var result = new List<string>();
        if (excluded is null)
        {
            return result;
        }
        var found = DedupePaths(detected ?? Enumerable.Empty<string?>());
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var raw in excluded)
        {
            string text = (raw ?? "").Trim();
            if (text.Length == 0)
            {
                continue;
            }
            string key = PathKey(text);
            if (!seen.Add(key))
            {
                continue;
            }
            bool hidesDetected = found.Any(path => IsPathExcluded(path, new[] { text }));
            bool isDetected = found.Any(path => string.Equals(PathKey(path), key, StringComparison.Ordinal));
            if (hidesDetected && !isDetected)
            {
                continue;
            }
            result.Add(PathStandard.NormalizeExisting(text));
        }
        return result;
    }

    /// <summary>
    /// Находит корни steamapps по выбранным пользователем папкам: сам steamapps,
    /// его родитель (Steam или SteamLibrary) либо папка внутри steamapps (common, workshop, игра).
    /// </summary>
    public static List<string> FindSteamAppsRoots(IEnumerable<string?>? paths)
    {
        var result = new List<string>();
        if (paths is null)
        {
            return result;
        }
        foreach (var raw in paths)
        {
            string path;
            try
            {
                path = PathStandard.NormalizeExisting(raw);
            }
            catch (Exception)
            {
                continue;
            }
            if (path.Length == 0 || !Directory.Exists(path))
            {
                continue;
            }
            var candidates = new List<string>();
            try
            {
                if (string.Equals(Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)),
                        "steamapps", StringComparison.OrdinalIgnoreCase))
                {
                    candidates.Add(path);
                }
                string child = Path.Combine(path, "steamapps");
                if (Directory.Exists(child))
                {
                    candidates.Add(child);
                }
            }
            catch (Exception)
            {
                // Некорректный или недоступный путь - проверяем предков ниже.
            }
            try
            {
                var current = path;
                while (!string.IsNullOrEmpty(current))
                {
                    string name = Path.GetFileName(current.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                    if (string.Equals(name, "steamapps", StringComparison.OrdinalIgnoreCase))
                    {
                        candidates.Add(current);
                        break;
                    }
                    string? parent = Path.GetDirectoryName(current);
                    if (string.IsNullOrEmpty(parent) || string.Equals(parent, current, StringComparison.OrdinalIgnoreCase))
                    {
                        break;
                    }
                    current = parent;
                }
            }
            catch (Exception)
            {
                // Ошибка разбора пути не должна мешать остальным корням.
            }
            foreach (var candidate in candidates)
            {
                try
                {
                    if (Directory.Exists(candidate))
                    {
                        result.Add(PathStandard.NormalizeExisting(candidate));
                    }
                }
                catch (Exception)
                {
                    // Недоступный кандидат пропускаем.
                }
            }
        }
        return DedupePaths(result);
    }

    /// <summary>
    /// Находит папку steamapps/workshop/content/730 среди steamapps, к которым относятся
    /// переданные корни. Возвращает "" если папки 730 нет.
    /// </summary>
    public static string FindWorkshop730(IEnumerable<string?>? roots)
    {
        foreach (var steamapps in FindSteamAppsRoots(roots))
        {
            try
            {
                string candidate = PathStandard.NormalizeExisting(
                    Path.Combine(steamapps, "workshop", "content", "730"));
                if (Directory.Exists(candidate))
                {
                    return candidate;
                }
            }
            catch (Exception)
            {
                // Некорректный путь - проверяем следующий корень.
            }
        }
        return "";
    }

    /// <summary>
    /// Ищет корневые папки steamapps: реестр Steam (HKCU и HKLM), libraryfolders.vdf
    /// всех библиотек и типовые имена папок на дисках A-Z. Возвращает канонические
    /// пути Windows; существующие - первыми.
    /// </summary>
    public static List<string> DetectDirs()
    {
        var libraryPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // Добавляет кандидата, если у него есть steamapps; попутно читает libraryfolders.vdf.
        void AddCandidate(string? candidate)
        {
            if (string.IsNullOrWhiteSpace(candidate))
            {
                return;
            }
            string steamapps;
            try
            {
                steamapps = PathStandard.NormalizeExisting(Path.Combine(PathStandard.NormalizeExisting(candidate), "steamapps"));
            }
            catch (Exception)
            {
                return;
            }
            if (!Directory.Exists(steamapps))
            {
                return;
            }
            libraryPaths.Add(steamapps);
            var vdf = Path.Combine(steamapps, "libraryfolders.vdf");
            if (!File.Exists(vdf))
            {
                return;
            }
            string text;
            try
            {
                text = File.ReadAllText(vdf);
            }
            catch (Exception)
            {
                return;
            }
            // В libraryfolders.vdf пути лежат в строках "path" "..." (новый формат) или "1" "..." (старый).
            foreach (Match match in LibraryFoldersRegex.Matches(text))
            {
                var value = KvUnescapeRegex.Replace(match.Groups[1].Value, "$1");
                // Берём только абсолютные пути с буквой диска (как в старом коде).
                if (!Regex.IsMatch(value, @"^[A-Za-z]:[\\/]", RegexOptions.CultureInvariant))
                {
                    continue;
                }
                try
                {
                    var library = PathStandard.NormalizeExisting(Path.Combine(PathStandard.NormalizeExisting(value), "steamapps"));
                    if (Directory.Exists(library))
                    {
                        libraryPaths.Add(library);
                    }
                }
                catch (Exception)
                {
                    // Некорректный путь в VDF - пропускаем.
                }
            }
        }

        // 1. Реестр Windows: SteamPath (HKCU) и InstallPath (HKLM, включая 32-битное представление).
        if (OperatingSystem.IsWindows())
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam"))
                {
                    if (key?.GetValue("SteamPath") is string value)
                    {
                        AddCandidate(value);
                    }
                }
            }
            catch (Exception)
            {
                // Нет ключа/доступа - идём дальше.
            }
            try
            {
                using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\Valve\Steam");
                if (key?.GetValue("InstallPath") is string value)
                {
                    AddCandidate(value);
                }
            }
            catch (Exception)
            {
                // Нет ключа/доступа.
            }
            try
            {
                using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Valve\Steam");
                if (key?.GetValue("InstallPath") is string value)
                {
                    AddCandidate(value);
                }
            }
            catch (Exception)
            {
                // Нет ключа/доступа.
            }
        }

        // 2. Типовые имена папок Steam на каждом существующем диске.
        for (var letter = 'A'; letter <= 'Z'; letter++)
        {
            var drive = $"{letter}:\\";
            try
            {
                if (!Directory.Exists(drive))
                {
                    continue;
                }
            }
            catch (Exception)
            {
                continue;
            }
            // Шаблоны с "/" означают вложенную папку (Games/Steam*, Program Files/Steam).
            var patterns = new[] { "Steam*", "Games/Steam*", "Program Files (x86)/Steam", "Program Files/Steam", "SteamLibrary*" };
            foreach (var pattern in patterns)
            {
                try
                {
                    var parts = pattern.Split('/');
                    var baseDir = drive;
                    for (var i = 0; i < parts.Length - 1; i++)
                    {
                        baseDir = Path.Combine(baseDir, parts[i]);
                    }
                    if (!Directory.Exists(baseDir))
                    {
                        continue;
                    }
                    foreach (var found in Directory.EnumerateDirectories(baseDir, parts[^1], SearchOption.TopDirectoryOnly))
                    {
                        if (Directory.Exists(found))
                        {
                            AddCandidate(found);
                        }
                    }
                }
                catch (Exception)
                {
                    // Отдельный диск/папка может быть недоступен (CD-ROM, права) - пропускаем.
                }
            }
        }

        // Автопоиск сознательно возвращает steamapps, а не только workshop/content/730:
        // из него получаются и папки игр, и Workshop, и произвольные каталоги карт.
        return DedupePaths(libraryPaths
            .OrderBy(path => Directory.Exists(path) ? 0 : 1)
            .ThenBy(path => path.ToLowerInvariant(), StringComparer.Ordinal));
    }

    /// <summary>
    /// Проверяет, запущен ли CS2: .NET-список процессов и независимый tasklist.
    /// Игра не запускается и не изменяется. Для строгой защиты запуска используйте LaunchGuard.ProbeGame.
    /// </summary>
    public static bool Cs2Running() => LaunchGuard.ProbeGame(MapGames.Cs2).Running;

    // Regex допустимого внутреннего имени карты: буквы, цифры, _, точка, дефис; не начинается с точки/дефиса.
    private static readonly Regex MapNameRegex = new(@"\A[A-Za-z0-9_][A-Za-z0-9_.\-]*\z",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    /// <summary>
    /// Внутреннее имя карты - простой идентификатор, а не флаг командной строки: только латиница,
    /// цифры, "_", ".", "-", первый символ - буква/цифра/"_". Пустое/неверное имя запрещено.
    /// </summary>
    public static bool IsValidMapName(string? name)
    {
        return !string.IsNullOrEmpty(name) && MapNameRegex.IsMatch(name);
    }

    /// <summary>
    /// Ищет steam.exe без запуска Steam и без изменения реестра: значения SteamExe/InstallPath
    /// в реестре, затем типовые папки в Program Files (x86), Program Files и LOCALAPPDATA.
    /// Возвращает полный путь или "" если не найден.
    /// </summary>
    public static string FindSteamExe()
    {
        var candidates = new List<string>();
        if (OperatingSystem.IsWindows())
        {
            // Реестровые ключи: HKCU\Software\Valve\Steam и HKLM (обычный и WOW6432Node).
            var keys = new (RegistryKey Hive, string SubKey)[]
            {
                (Registry.CurrentUser, @"Software\Valve\Steam"),
                (Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Valve\Steam"),
                (Registry.LocalMachine, @"SOFTWARE\Valve\Steam"),
            };
            foreach (var (hive, subKey) in keys)
            {
                try
                {
                    using var key = hive.OpenSubKey(subKey);
                    if (key is null)
                    {
                        continue;
                    }
                    foreach (var valueName in new[] { "SteamExe", "InstallPath" })
                    {
                        try
                        {
                            if (key.GetValue(valueName) is not string value || value.Length == 0)
                            {
                                continue;
                            }
                            // SteamExe уже указывает на exe; InstallPath - на папку, к которой добавляем steam.exe.
                            candidates.Add(value.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                                ? value
                                : Path.Combine(value, "steam.exe"));
                        }
                        catch (Exception)
                        {
                            // Нет значения/не строка - пробуем следующее.
                        }
                    }
                }
                catch (Exception)
                {
                    // Нет ключа или доступа - идём дальше.
                }
            }
        }
        // Типовые расположения из переменных окружения.
        var envCandidates = new (string Variable, string Tail)[]
        {
            ("ProgramFiles(x86)", @"Steam\steam.exe"),
            ("ProgramFiles", @"Steam\steam.exe"),
            ("LOCALAPPDATA", @"Steam\steam.exe"),
        };
        foreach (var (variable, tail) in envCandidates)
        {
            var baseDir = Environment.GetEnvironmentVariable(variable);
            if (!string.IsNullOrEmpty(baseDir))
            {
                candidates.Add(Path.Combine(baseDir, tail));
            }
        }
        foreach (var candidate in candidates)
        {
            try
            {
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }
            catch (Exception)
            {
                // Некорректный путь - пропускаем.
            }
        }
        return "";
    }

    /// <summary>
    /// Команда запуска CS2 сразу на карте Workshop с отключённым VAC:
    /// steam.exe -applaunch 730 -insecure +map_workshop &lt;id&gt; &lt;internal_name&gt;.
    /// Проверяет наличие steam.exe, цифровой ID и допустимое внутреннее имя; иначе ArgumentException
    /// с текстом "steam.exe was not found" / "invalid workshop id" / "invalid internal map name".
    /// </summary>
    public static List<string> BuildLaunchCommand(string? steamExe, string? workshopId, string? mapName)
    {
        var exe = (steamExe ?? "").Trim();
        var id = (workshopId ?? "").Trim();
        var name = (mapName ?? "").Trim();
        if (exe.Length == 0)
        {
            throw new ArgumentException("steam.exe was not found");
        }
        if (id.Length == 0 || !id.All(char.IsDigit))
        {
            throw new ArgumentException("invalid workshop id");
        }
        if (!IsValidMapName(name))
        {
            throw new ArgumentException("invalid internal map name");
        }
        // CS2 не открывает карту Workshop через +map; нужна консольная команда map_workshop с ID и именем.
        var command = new List<string>
        {
            exe, "-applaunch", "730", "-insecure", "+map_workshop", id, name,
        };
        LaunchGuard.ValidateInsecureCommand(MapGames.Cs2, command);
        return command;
    }

    // ------------------------------------------------------------------ безопасная распаковка ZIP

    // Проверяет, что target лежит внутри root (или совпадает с ним), без учёта регистра на Windows.
    private static bool IsInsideDirectory(string root, string target)
    {
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (string.Equals(root, target, comparison))
        {
            return true;
        }
        // Корень диска уже заканчивается разделителем; обычную папку дополняем им.
        var prefix = root.EndsWith(Path.DirectorySeparatorChar) || root.EndsWith(Path.AltDirectorySeparatorChar)
            ? root
            : root + Path.DirectorySeparatorChar;
        return target.StartsWith(prefix, comparison);
    }

    /// <summary>
    /// Распаковывает ZIP в destination, защищаясь от path traversal/zip-slip: записи с "..",
    /// абсолютными путями, дисками (C:) и выходящие за пределы destination отклоняются
    /// (ArgumentException). Если все файлы лежат внутри одной общей корневой папки, она снимается.
    /// Время изменения файлов сохраняется (DOS-время трактуется как UTC, как в старом коде).
    /// Пустой архив - ArgumentException("empty archive"); отмена - OperationCanceledException.
    /// </summary>
    public static void SafeExtract(ZipArchive archive, string destination, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(archive);
        if (string.IsNullOrWhiteSpace(destination))
        {
            throw new ArgumentException("destination is empty", nameof(destination));
        }
        // 1. Только файлы: каталоги определяем по исходному имени, оканчивающемуся на "/" (как ZipInfo.is_dir).
        var files = new List<ZipArchiveEntry>();
        foreach (var entry in archive.Entries)
        {
            if (entry.FullName.EndsWith('/'))
            {
                continue;
            }
            files.Add(entry);
        }
        if (files.Count == 0)
        {
            throw new ArgumentException("empty archive");
        }
        // 2. Имена с прямыми слэшами; общий одиночный корень снимается, только если ВСЕ файлы вложены в него.
        var names = files.Select(entry => entry.FullName.Replace('\\', '/')).ToList();
        var roots = new HashSet<string>(names.Select(name => name.Split('/')[0]), StringComparer.Ordinal);
        var strip = roots.Count == 1 && names.All(name => name.Contains('/')) ? roots.First() + "/" : "";
        var resolvedDestination = Path.TrimEndingDirectorySeparator(Path.GetFullPath(destination));

        for (var index = 0; index < files.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var rawName = names[index];
            // 3. Первичная проверка сырого имени: "..", ведущий "/" или двоеточие (диск) в первом сегменте.
            var rawParts = rawName.Split('/');
            if (Array.IndexOf(rawParts, "..") >= 0 || rawName.StartsWith('/') || (rawParts.Length > 0 && rawParts[0].Contains(':')))
            {
                throw new ArgumentException($"unsafe path in archive: {rawName}");
            }
            // 4. Снимаем общий корень (если он есть).
            var relative = strip.Length > 0 && rawName.StartsWith(strip, StringComparison.Ordinal)
                ? rawName[strip.Length..]
                : rawName;
            if (relative.Length == 0)
            {
                continue;
            }
            // 5. Нормализуем относительный путь как PurePosixPath: убираем пустые сегменты и "."; ".." запрещаем.
            var relParts = new List<string>();
            var invalid = false;
            foreach (var part in relative.Split('/'))
            {
                if (part.Length == 0 || part == ".")
                {
                    continue;
                }
                if (part == "..")
                {
                    invalid = true;
                    break;
                }
                relParts.Add(part);
            }
            if (invalid || relParts.Count == 0)
            {
                if (invalid)
                {
                    throw new ArgumentException($"unsafe path in archive: {relative}");
                }
                continue;
            }
            if (relative.StartsWith('/') || relParts[0].Contains(':'))
            {
                throw new ArgumentException($"unsafe path in archive: {relative}");
            }
            // 6. Собираем абсолютный путь и проверяем, что он остаётся внутри destination.
            var target = resolvedDestination;
            foreach (var part in relParts)
            {
                target = Path.Combine(target, part);
            }
            var resolvedTarget = Path.GetFullPath(target);
            if (!IsInsideDirectory(resolvedDestination, resolvedTarget))
            {
                throw new ArgumentException($"unsafe path in archive: {relative}");
            }
            var parentDirectory = Path.GetDirectoryName(resolvedTarget);
            if (!string.IsNullOrEmpty(parentDirectory))
            {
                Directory.CreateDirectory(parentDirectory);
            }
            // 7. Копируем содержимое (буфер 256 КБ, как copyfileobj в старом коде).
            using (var source = files[index].Open())
            using (var output = new FileStream(resolvedTarget, FileMode.Create, FileAccess.Write, FileShare.None, 262144))
            {
                source.CopyTo(output, 262144);
            }
            // 8. Время изменения: DOS-время считаем UTC (так делал старый код через calendar.timegm).
            try
            {
                var utc = DateTime.SpecifyKind(files[index].LastWriteTime.DateTime, DateTimeKind.Utc);
                File.SetLastWriteTimeUtc(resolvedTarget, utc);
            }
            catch (Exception)
            {
                // Не удалось выставить время - файл всё равно корректно распакован.
            }
        }
    }

    /// <summary>
    /// Распаковывает ZIP-файл по пути в destination (открывает архив только на чтение и
    /// освобождает его). Битый архив -> InvalidDataException; остальные правила - как у
    /// перегрузки с ZipArchive.
    /// </summary>
    public static void SafeExtract(string archivePath, string destination, CancellationToken cancellationToken = default)
    {
        using var stream = new FileStream(archivePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var archive = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: false);
        SafeExtract(archive, destination, cancellationToken);
    }

    // ------------------------------------------------------------------ время

    /// <summary>Монотонные миллисекунды (аналог now_ms на time.perf_counter): только для измерения интервалов.</summary>
    public static long NowMs()
    {
        return Environment.TickCount64;
    }
}
