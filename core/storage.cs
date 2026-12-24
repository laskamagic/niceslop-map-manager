using System.Drawing;
using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace NiceSlop.Core;

/// <summary>
/// Пути данных приложения. Все изменяемые данные лежат в %LOCALAPPDATA%\NiceSlop
/// (ничего рядом с exe не пишется); переменная окружения NICESLOP_HOME или явный
/// аргумент Discover переопределяют каталог для тестов/изолированных запусков.
/// </summary>
public sealed class RuntimePaths
{
    // Корень данных (Base).
    public string Base { get; }

    // Файл настроек settings.json.
    public string Config { get; }

    // Папка кэша cache.
    public string Cache { get; }

    // Папка превью cache/images.
    public string CacheImages { get; }

    // Кэш метаданных карт cache/maps.json.
    public string CacheMaps { get; }

    // Кэш авторов cache/authors.json.
    public string CacheAuthors { get; }

    // Кэш облачного каталога cache/cloud.json.
    public string CacheCloud { get; }

    // Кэш локального сканирования cache/local_scan.json.
    public string CacheLocal { get; }

    // Временные загрузки temp_downloads.
    public string TempDownloads { get; }

    // Инструменты (SteamCMD) tools.
    public string Tools { get; }

    // Журналы logs.
    public string Logs { get; }

    // Значки icons.
    public string Icons { get; }

    // Старый файл config.json в каталоге данных — только резервное чтение настроек.
    public string LegacyConfig { get; }

    // Пользовательские языки languages.
    public string Languages { get; }

    // true, если каталог данных задан аргументом или переменной окружения.
    public bool Custom { get; }

    private RuntimePaths(string baseDir, bool custom)
    {
        Base = baseDir;
        Config = Path.Combine(baseDir, "settings.json");
        Cache = Path.Combine(baseDir, "cache");
        CacheImages = Path.Combine(Cache, "images");
        CacheMaps = Path.Combine(Cache, "maps.json");
        CacheAuthors = Path.Combine(Cache, "authors.json");
        CacheCloud = Path.Combine(Cache, "cloud.json");
        CacheLocal = Path.Combine(Cache, "local_scan.json");
        TempDownloads = Path.Combine(baseDir, "temp_downloads");
        Tools = Path.Combine(baseDir, "tools");
        Logs = Path.Combine(baseDir, "logs");
        Icons = Path.Combine(baseDir, "icons");
        LegacyConfig = Path.Combine(baseDir, "config.json");
        Languages = Path.Combine(baseDir, "languages");
        Custom = custom;
    }

    /// <summary>
    /// Выбирает и создаёт каталоги данных. Приоритет: непустой baseOverride -> переменная
    /// NICESLOP_HOME -> %LOCALAPPDATA%\NiceSlop (на Windows). Создаются cache,
    /// cache/images, temp_downloads, tools, logs, icons и languages.
    /// </summary>
    public static RuntimePaths Discover(string? baseOverride = null)
    {
        // Пустая строка/отсутствие аргумента означают «взять переменную окружения или AppData».
        var overrideValue = !string.IsNullOrEmpty(baseOverride)
            ? baseOverride
            : Environment.GetEnvironmentVariable(AppInfo.HomeEnvVar);
        var custom = !string.IsNullOrEmpty(overrideValue);
        string chosen;
        if (custom)
        {
            chosen = Path.GetFullPath(overrideValue!);
        }
        else
        {
            string root;
            if (OperatingSystem.IsWindows())
            {
                // На Windows данные всегда в LOCALAPPDATA; если переменной нет — типовой профиль.
                var localAppData = Environment.GetEnvironmentVariable("LOCALAPPDATA");
                root = !string.IsNullOrEmpty(localAppData)
                    ? localAppData
                    : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "AppData", "Local");
            }
            else
            {
                // Не-Windows ветка оставлена для полноты (тесты/кроссплатформенная сборка).
                var xdg = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
                root = !string.IsNullOrEmpty(xdg)
                    ? xdg
                    : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share");
            }
            chosen = Path.Combine(root, AppInfo.DataFolderName);
        }
        var paths = new RuntimePaths(chosen, custom);
        // Создаём все рабочие каталоги заранее, чтобы UI/воркеры не проверяли их существование.
        Directory.CreateDirectory(paths.Cache);
        Directory.CreateDirectory(paths.CacheImages);
        Directory.CreateDirectory(paths.TempDownloads);
        Directory.CreateDirectory(paths.Tools);
        Directory.CreateDirectory(paths.Logs);
        Directory.CreateDirectory(paths.Icons);
        Directory.CreateDirectory(paths.Languages);
        return paths;
    }
}

/// <summary>Отчёт Storage.SyncDocuments: что обновлено, что совпало, чего нет в сборке и что не записалось.</summary>
public sealed class DocumentSyncReport
{
    public bool Ok { get; set; } = true;
    public string Target { get; set; } = "";
    public List<string> SourceRoots { get; set; } = new();
    public List<string> Updated { get; set; } = new();
    public List<string> Unchanged { get; set; } = new();
    public List<string> Missing { get; set; } = new();
    public List<string> Failed { get; set; } = new();
    public List<string> Errors { get; set; } = new();
}

/// <summary>
/// Хранилище данных: пути, синхронизация документов, атомарная запись JSON, загрузка/сохранение
/// состояния, нормализация путей, геометрия окон и безопасная очистка старых загрузок.
/// Не содержит импорта данных из прежней программы: приложение начинает с чистого каталога.
/// </summary>
public static class Storage
{
    // Имена документов, которые копируются из встроенных ресурсов рядом с settings.json.
    public static readonly string[] DocumentNames = { "readme.md", "credits.md", "license" };

    // Кодировка UTF-8 без BOM для всех файлов приложения.
    private static readonly UTF8Encoding Utf8NoBom = new(false);

    // Параметры записи JSON: отступ 2, неэкранированная кириллица (ensure_ascii=False, indent=2).
    private static readonly JsonSerializerOptions WriteOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    // Параметры типизированного чтения (ReadJson<T>): имена свойств без учёта регистра.
    private static readonly JsonSerializerOptions TypedReadOptions = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    // ------------------------------------------------------------------ изображения

    /// <summary>Новое (и единственное для записи) место превью: cache/images/&lt;pid&gt;.img.</summary>
    public static string ImagePath(RuntimePaths paths, string pid)
    {
        return Path.Combine(paths.CacheImages, pid + ".img");
    }

    /// <summary>Находит существующее превью: сначала cache/images, затем (совместимость) корень cache; иначе null.</summary>
    public static string? ExistingImagePath(RuntimePaths paths, string pid)
    {
        foreach (var candidate in new[] { ImagePath(paths, pid), Path.Combine(paths.Cache, pid + ".img") })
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
                // Некорректный путь/нет доступа — пробуем следующий вариант.
            }
        }
        return null;
    }

    // ------------------------------------------------------------------ синхронизация документов

    // Читает встроенный ресурс документа (NiceSlop.README.md и т.п.) целиком; null, если ресурса нет.
    private static byte[]? ReadEmbeddedDocument(string name)
    {
        try
        {
            using var stream = typeof(Storage).Assembly.GetManifestResourceStream("NiceSlop." + name);
            if (stream is null)
            {
                return null;
            }
            using var memory = new MemoryStream();
            stream.CopyTo(memory);
            return memory.ToArray();
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// Обновляет README.md, CREDITS.md и LICENSE рядом с settings.json из встроенных ресурсов.
    /// Файл перезаписывается, только если его байты отличаются; запись атомарная (временный файл
    /// + замена). Отсутствующий ресурс не удаляет существующий документ. sourceRoot != null
    /// заставляет брать файлы из указанной папки (тесты/отладка). Возвращает отчёт.
    /// </summary>
    public static DocumentSyncReport SyncDocuments(RuntimePaths paths, Action<string>? log = null, string? sourceRoot = null)
    {
        var report = new DocumentSyncReport
        {
            Ok = true,
            Target = paths.Base,
            SourceRoots = sourceRoot is not null
                ? new List<string> { Path.GetFullPath(sourceRoot) }
                : DocumentNames.Select(name => "NiceSlop." + name).ToList(),
        };
        foreach (var name in DocumentNames)
        {
            // 1. Источник: внешняя папка (если задана) либо встроенный ресурс.
            byte[]? data = null;
            if (sourceRoot is not null)
            {
                try
                {
                    var candidate = Path.Combine(sourceRoot, name);
                    if (File.Exists(candidate))
                    {
                        data = File.ReadAllBytes(candidate);
                    }
                }
                catch (Exception)
                {
                    data = null;
                }
            }
            else
            {
                data = ReadEmbeddedDocument(name);
            }
            if (data is null)
            {
                // В сборке нет документа — существующую копию не трогаем.
                report.Missing.Add(name);
                continue;
            }
            var destination = Path.Combine(paths.Base, name);
            var temporary = destination + "." + Environment.ProcessId + ".tmp";
            try
            {
                // 2. Совпадающие байты — ничего не пишем.
                if (File.Exists(destination) && File.ReadAllBytes(destination).AsSpan().SequenceEqual(data))
                {
                    report.Unchanged.Add(name);
                    continue;
                }
                // 3. Атомарная замена: сначала временный файл, затем Move с перезаписью.
                Directory.CreateDirectory(paths.Base);
                File.WriteAllBytes(temporary, data);
                File.Move(temporary, destination, overwrite: true);
                report.Updated.Add(name);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
            {
                // Неудачная запись не должна оставлять временный файл; старый документ остаётся цел.
                try
                {
                    if (File.Exists(temporary))
                    {
                        File.Delete(temporary);
                    }
                }
                catch (Exception)
                {
                    // Временный файл мог не создаваться — не критично.
                }
                report.Ok = false;
                report.Failed.Add(name);
                report.Errors.Add($"{name}: {error.Message}");
            }
        }
        // Сообщения в журнал (русские, как в старом коде).
        if (report.Updated.Count > 0)
        {
            Say(log, "Документы обновлены в AppData: " + string.Join(", ", report.Updated));
        }
        if (report.Missing.Count > 0)
        {
            Say(log, "Документы: в сборке не найдены - " + string.Join(", ", report.Missing));
        }
        foreach (var error in report.Errors)
        {
            Say(log, $"Документы: {error}");
        }
        return report;
    }

    // Безопасный вызов логгера: ошибка журналирования не должна ломать операцию.
    private static void Say(Action<string>? log, string text)
    {
        if (log is null)
        {
            return;
        }
        try
        {
            log(text);
        }
        catch (Exception)
        {
            // Игнорируем сбой логгера.
        }
    }

    // ------------------------------------------------------------------ JSON

    /// <summary>
    /// Атомарно пишет многострочный JSON: UTF-8 без BOM, отступ 2, неэкранированная кириллица,
    /// перевод строки "\n", финальный "\n"; пустые "{}"/"[]" превращаются в "{\n}"/"[\n]".
    /// Временный файл &lt;name&gt;.&lt;pid&gt;.tmp заменяет целевой только после успешной записи.
    /// Ошибка -> false (временный файл удаляется). Параметр pretty оставлен для совместимости
    /// и игнорируется: все файлы пишутся многострочно.
    /// </summary>
    public static bool WriteJson(string path, object? data, bool pretty = true)
    {
        if (string.IsNullOrEmpty(path))
        {
            return false;
        }
        var target = path;
        var temporary = target + "." + Environment.ProcessId + ".tmp";
        try
        {
            // Родительская папка должна существовать (для маркеров/кэша она обычно уже есть).
            var directory = Path.GetDirectoryName(Path.GetFullPath(target));
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }
            string text;
            if (data is null)
            {
                text = "null";
            }
            else if (data is JsonNode node)
            {
                // JsonNode (в т.ч. JsonObject с null-значениями) пишем напрямую с нужными опциями.
                text = node.ToJsonString(WriteOptions);
            }
            else
            {
                // Обычные объекты/словари/POCO: тип берём во время выполнения, чтобы не потерять свойства.
                text = JsonSerializer.Serialize(data, data.GetType(), WriteOptions);
            }
            // Пустой верхнеуровневый объект/массив должен остаться многострочным документом.
            if (text == "{}")
            {
                text = "{\n}";
            }
            else if (text == "[]")
            {
                text = "[\n]";
            }
            File.WriteAllText(temporary, text + "\n", Utf8NoBom);
            File.Move(temporary, target, overwrite: true);
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or NotSupportedException
                                          or JsonException or ArgumentException or InvalidOperationException)
        {
            // Не оставляем недописанный временный файл.
            try
            {
                if (File.Exists(temporary))
                {
                    File.Delete(temporary);
                }
            }
            catch (Exception)
            {
                // Удаление временного файла — по возможности.
            }
            return false;
        }
    }

    /// <summary>Читает JSON-документ как JsonNode; при любой ошибке (нет файла, битый JSON, I/O) возвращает fallback.</summary>
    public static JsonNode? ReadJson(string path, JsonNode? fallback = null)
    {
        try
        {
            var text = File.ReadAllText(path, Encoding.UTF8);
            var node = JsonNode.Parse(text);
            return node ?? fallback;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException
                                          or NotSupportedException or ArgumentException or DecoderFallbackException)
        {
            return fallback;
        }
    }

    /// <summary>Типизированное чтение JSON (public-свойства, имена без учёта регистра); при ошибке — fallback.</summary>
    public static T? ReadJson<T>(string path, T? fallback = default)
    {
        try
        {
            var text = File.ReadAllText(path, Encoding.UTF8);
            if (string.IsNullOrWhiteSpace(text))
            {
                return fallback;
            }
            var value = JsonSerializer.Deserialize<T>(text, TypedReadOptions);
            return value is null ? fallback : value;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException
                                          or NotSupportedException or ArgumentException or DecoderFallbackException)
        {
            return fallback;
        }
    }

    // ------------------------------------------------------------------ разбор сохранённого состояния

    // Строковое значение JSON-узла: строка как есть; число/bool -> текст; прочее -> fallback.
    private static string TextOf(JsonNode? node, string fallback = "")
    {
        if (node is not JsonValue value)
        {
            return fallback;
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
        return fallback;
    }

    // Необязательная строка: отсутствие/null/объект -> null; скаляр -> текст.
    private static string? OptionalText(JsonNode? node)
    {
        if (node is not JsonValue value)
        {
            return null;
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
        return null;
    }

    // Терпимый разбор long из JSON-узла: число (дробное усекается) либо числовая строка; bool/мусор -> false.
    private static bool TryLongValue(JsonNode? node, out long value)
    {
        value = 0;
        if (node is not JsonValue scalar)
        {
            return false;
        }
        if (scalar.TryGetValue<long>(out var integer))
        {
            value = integer;
            return true;
        }
        if (scalar.TryGetValue<int>(out var intValue))
        {
            value = intValue;
            return true;
        }
        if (scalar.TryGetValue<double>(out var number) && !double.IsNaN(number) && !double.IsInfinity(number)
            && number >= long.MinValue && number <= long.MaxValue)
        {
            value = (long)number;
            return true;
        }
        if (scalar.TryGetValue<string>(out var text))
        {
            var clean = text.Trim();
            if (long.TryParse(clean, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
            {
                value = parsed;
                return true;
            }
            // Строки вида "123.0" тоже принимаем как целое (int(float(text)) в старом коде).
            if (double.TryParse(clean, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsedDouble)
                && !double.IsNaN(parsedDouble) && !double.IsInfinity(parsedDouble)
                && parsedDouble >= long.MinValue && parsedDouble <= long.MaxValue)
            {
                value = (long)parsedDouble;
                return true;
            }
        }
        return false;
    }

    // Необязательное целое: отсутствие/null/мусор -> null.
    private static long? NullableLongValue(JsonNode? node)
    {
        if (node is null)
        {
            return null;
        }
        return TryLongValue(node, out var value) ? value : null;
    }

    // Список строк из JSON-массива: строки как есть, числа/bool -> текст, null/объекты пропускаются.
    private static List<string> StringListValue(JsonNode? node)
    {
        var result = new List<string>();
        if (node is not JsonArray array)
        {
            return result;
        }
        foreach (var item in array)
        {
            if (item is null)
            {
                continue;
            }
            if (item is JsonValue)
            {
                result.Add(TextOf(item, ""));
            }
        }
        return result;
    }

    // «Истинность» значения по правилам Python (bool(value)): null, 0, "", false, пустые коллекции — ложь.
    private static bool TruthyValue(JsonNode? node)
    {
        if (node is null)
        {
            return false;
        }
        if (node is JsonArray array)
        {
            return array.Count > 0;
        }
        if (node is JsonObject obj)
        {
            return obj.Count > 0;
        }
        if (node is JsonValue value)
        {
            if (value.TryGetValue<bool>(out var flag))
            {
                return flag;
            }
            if (value.TryGetValue<string>(out var text))
            {
                return text.Length > 0;
            }
            if (value.TryGetValue<long>(out var integer))
            {
                return integer != 0;
            }
            if (value.TryGetValue<double>(out var number))
            {
                return number != 0;
            }
        }
        return false;
    }

    // Разбирает запись облачного каталога из cloud.json; отсутствующие поля остаются null/пустыми.
    private static CloudEntry ParseCloudEntry(JsonObject raw)
    {
        return new CloudEntry
        {
            Source = TextOf(raw["source"]),
            Path = TextOf(raw["path"]),
            Url = TextOf(raw["url"]),
            Name = TextOf(raw["name"]),
            Size = TryLongValue(raw["size"], out var size) ? size : 0,
            Modified = NullableLongValue(raw["modified"]),
            Title = OptionalText(raw["title"]),
            MapName = OptionalText(raw["map_name"]),
            Author = OptionalText(raw["author"]),
            Tags = OptionalText(raw["tags"]),
            PreviewUrl = OptionalText(raw["preview_url"]),
            Mode = OptionalText(raw["mode"]),
            Coauthors = raw["coauthors"] is JsonArray ? StringListValue(raw["coauthors"]) : null,
            WsSize = NullableLongValue(raw["ws_size"]),
            WsUpdated = NullableLongValue(raw["ws_updated"]),
            WsCreated = NullableLongValue(raw["ws_created"]),
            Creator = OptionalText(raw["creator"]),
            FetchedAt = NullableLongValue(raw["fetched_at"]),
        };
    }

    // Разбирает запись локального кэша local_scan.json (только поля LOCAL_KEYS; pid берётся из ключа).
    private static LocalRecord ParseLocalRecord(JsonObject raw, string pid)
    {
        return new LocalRecord
        {
            Pid = pid,
            Sig = TextOf(raw["sig"]),
            Size = TryLongValue(raw["size"], out var size) ? size : 0,
            VpkSize = TryLongValue(raw["vpk_size"], out var vpkSize) ? vpkSize : 0,
            MapName = TextOf(raw["map_name"]),
            MapSrc = TextOf(raw["map_src"]),
            MapNames = StringListValue(raw["map_names"]),
            Skyboxes = StringListValue(raw["skyboxes"]),
            Prefabs = StringListValue(raw["prefabs"]),
            VpkName = TextOf(raw["vpk_name"]),
            HasVpk = TruthyValue(raw["has_vpk"]),
            LocalTs = NullableLongValue(raw["local_ts"]),
            LocalSrc = TextOf(raw["local_src"]),
            DlWsTs = NullableLongValue(raw["dl_ws_ts"]),
            DownloadSource = TextOf(raw["download_source"]),
            ScanVersion = TryLongValue(raw["scan_version"], out var scanVersion) ? (int)Math.Clamp(scanVersion, int.MinValue, int.MaxValue) : 0,
            VpkSkipped = StringListValue(raw["vpk_skipped"]),
            Reused = false,
        };
    }

    /// <summary>
    /// Загружает состояние: settings.json (при отсутствии/порче — config.json как резерв),
    /// карты, авторов, облако и локальный кэш. Карты и облако при отсутствии файлов кэша могут
    /// браться из старых плоских полей документа настроек. Локальный кэш применяется, только
    /// если его root совпадает с workshop_path; облачные записи прикрепляются к картам (Cloud).
    /// Ошибки чтения не бросаются: неподходящие данные заменяются пустыми/дефолтными.
    /// </summary>
    public static AppState LoadState(RuntimePaths paths)
    {
        // 1. Документ настроек: settings.json, иначе config.json (только чтение, без перезаписи).
        JsonObject? raw = null;
        foreach (var candidate in new[] { paths.Config, paths.LegacyConfig })
        {
            var loaded = ReadJson(candidate, null);
            if (loaded is JsonObject obj)
            {
                raw = obj;
                break;
            }
        }
        raw ??= new JsonObject();
        var cfg = ConfigDocument.Normalize(raw);

        // 2. Сырые карты: cache/maps.json; если файла нет/он битый — старое поле maps в настройках.
        JsonNode? mapsNode = ReadJson(paths.CacheMaps, null);
        if (mapsNode is null)
        {
            mapsNode = raw["maps"];
        }
        var mapsRaw = mapsNode as JsonObject ?? new JsonObject();

        // 3. Авторы: cache/authors.json; иначе people/profiles из документа настроек.
        JsonNode? authorsNode = ReadJson(paths.CacheAuthors, null);
        if (authorsNode is null)
        {
            var peopleFallback = raw["people"] as JsonObject ?? new JsonObject();
            var profilesFallback = raw["profiles"] as JsonObject ?? new JsonObject();
            authorsNode = new JsonObject
            {
                ["people"] = peopleFallback.DeepClone(),
                ["profiles"] = profilesFallback.DeepClone(),
            };
        }
        var authorsRaw = authorsNode as JsonObject ?? new JsonObject();

        // 4. Облако: cache/cloud.json; иначе старое поле cloud в настройках.
        JsonNode? cloudNode = ReadJson(paths.CacheCloud, null);
        if (cloudNode is null)
        {
            cloudNode = raw["cloud"];
        }
        var cloudRaw = cloudNode as JsonObject ?? new JsonObject();

        // 5. Карты: поля META_KEYS, терпимо к старым именам (type -> mode) и типам значений.
        var maps = new Dictionary<string, MapInfo>(StringComparer.Ordinal);
        foreach (var pair in mapsRaw)
        {
            if (pair.Value is not JsonObject rawMeta)
            {
                continue;
            }
            var pid = pair.Key;
            var m = Core.NewMap(pid);
            // В старых файлах режим мог называться type; он имеет приоритет только если mode отсутствует.
            var modeFromType = !rawMeta.ContainsKey("mode") && rawMeta.ContainsKey("type");
            var modeNode = modeFromType ? rawMeta["type"] : rawMeta["mode"];
            foreach (var key in Core.MetaKeys)
            {
                var node = key == "mode" ? modeNode : rawMeta[key];
                // null/отсутствующее значение не перезаписывает дефолт (как `md[key] is not None`).
                if (node is null)
                {
                    continue;
                }
                switch (key)
                {
                    case "title": m.Title = TextOf(node, m.Title); break;
                    case "preview_url": m.PreviewUrl = TextOf(node, ""); break;
                    case "ws_updated": m.WsUpdated = NullableLongValue(node); break;
                    case "ws_created": m.WsCreated = NullableLongValue(node); break;
                    case "ws_size": m.WsSize = TryLongValue(node, out var wsSize) ? wsSize : 0; break;
                    case "creator": m.Creator = TextOf(node, ""); break;
                    case "author": m.Author = TextOf(node, ""); break;
                    case "coauthors": m.Coauthors = StringListValue(node); break;
                    case "mode":
                        // type приводится к верхнему регистру (как str(type).upper()); mode — как есть.
                        m.Mode = modeFromType ? TextOf(node, "OTHER").ToUpperInvariant() : TextOf(node, "OTHER");
                        break;
                    case "tags": m.Tags = TextOf(node, ""); break;
                    case "map_name": m.MapName = TextOf(node, ""); break;
                    case "map_src": m.MapSrc = TextOf(node, ""); break;
                    case "vpk_name": m.VpkName = TextOf(node, ""); break;
                    case "map_names": m.MapNames = StringListValue(node); break;
                    case "skyboxes": m.Skyboxes = StringListValue(node); break;
                    case "prefabs": m.Prefabs = StringListValue(node); break;
                    case "fetched_at": m.FetchedAt = TryLongValue(node, out var fetchedAt) ? fetchedAt : 0; break;
                    case "problem": m.Problem = TextOf(node, ""); break;
                    case "favorite": m.Favorite = TruthyValue(node); break;
                }
            }
            // Режим карты допустим только из фиксированного набора; всё остальное — OTHER.
            if (m.Mode is not ("ZE" or "ZM" or "MG" or "OTHER"))
            {
                m.Mode = "OTHER";
            }
            // bool(favorite): отсутствие/ложь -> false (уже учтено выше, но фиксируем явно).
            m.Favorite = TruthyValue(rawMeta["favorite"]);
            m.Id = pid;
            maps[pid] = m;
        }

        // 6. Облачный каталог; для карт, которых ещё нет в maps, создаём заготовку и прикрепляем запись.
        var cloud = new Dictionary<string, CloudEntry>(StringComparer.Ordinal);
        foreach (var pair in cloudRaw)
        {
            if (pair.Value is not JsonObject rawEntry)
            {
                continue;
            }
            var pid = pair.Key;
            var entry = ParseCloudEntry(rawEntry);
            cloud[pid] = entry;
            if (!maps.TryGetValue(pid, out var map))
            {
                map = Core.NewMap(pid);
                maps[pid] = map;
            }
            map.Cloud = entry;
        }

        // 6b. Каталоги по источникам: отдельные файлы cache/catalog_<источник>.json.
        // Старый кэш без таких файлов мигрируем из текущего cloud.json по полю source.
        var sourceCatalogs = new Dictionary<string, Dictionary<string, CloudEntry>>(StringComparer.Ordinal);
        foreach (var code in new[] { "yandex", "web", "steam" })
        {
            var catalog = new Dictionary<string, CloudEntry>(StringComparer.Ordinal);
            if (ReadJson(Path.Combine(paths.Cache, $"catalog_{code}.json"), null) is JsonObject catalogRaw)
            {
                foreach (var pair in catalogRaw)
                {
                    if (pair.Value is JsonObject rawEntry)
                    {
                        catalog[pair.Key] = ParseCloudEntry(rawEntry);
                    }
                }
            }
            sourceCatalogs[code] = catalog;
        }
        foreach (var (pid, entry) in cloud)
        {
            string code = (entry.Source ?? "").Trim().ToLowerInvariant() switch
            {
                "yandex" => "yandex",
                "web" => "web",
                "steam" or "collection" => "steam",
                _ => "",
            };
            if (code.Length > 0 && !sourceCatalogs[code].ContainsKey(pid))
            {
                sourceCatalogs[code][pid] = entry;
            }
        }

        // 7. Авторы и профили.
        var people = new Dictionary<string, PersonEntry>(StringComparer.Ordinal);
        if (authorsRaw["people"] is JsonObject peopleRaw)
        {
            foreach (var pair in peopleRaw)
            {
                if (pair.Value is not JsonObject personRaw)
                {
                    continue;
                }
                people[pair.Key] = new PersonEntry
                {
                    Author = TextOf(personRaw["author"]),
                    Co = StringListValue(personRaw["co"]),
                    Ts = TryLongValue(personRaw["ts"], out var ts) ? ts : 0,
                    Manual = TruthyValue(personRaw["manual"]),
                };
            }
        }
        var profiles = new Dictionary<string, string>(StringComparer.Ordinal);
        if (authorsRaw["profiles"] is JsonObject profilesRaw)
        {
            foreach (var pair in profilesRaw)
            {
                var text = OptionalText(pair.Value);
                if (text is not null)
                {
                    profiles[pair.Key] = text;
                }
            }
        }

        // 8. Локальный кэш сканирования: {"root": "...", "items": {...}} либо плоский {pid: record}.
        var localStore = ReadJson(paths.CacheLocal, null) as JsonObject;
        var localRoot = "";
        JsonObject localItems;
        if (localStore is not null && localStore["items"] is JsonObject itemsObject)
        {
            localRoot = TextOf(localStore["root"]);
            localItems = itemsObject;
        }
        else if (localStore is not null)
        {
            // Совместимость: старый формат без обёртки items.
            localItems = localStore;
        }
        else
        {
            localItems = new JsonObject();
        }
        var wsNorm = NormalizeRoot(cfg.WorkshopPath);
        if (localItems.Count > 0 && (localRoot.Length == 0 || NormalizeRoot(localRoot) != wsNorm))
        {
            // Кэш относится к другой папке 730 — не применяем его к текущим картам.
            localItems = new JsonObject();
            localRoot = wsNorm;
        }
        else if (wsNorm.Length > 0 && localRoot.Length == 0)
        {
            localRoot = wsNorm;
        }
        var localCache = new Dictionary<string, LocalRecord>(StringComparer.Ordinal);
        foreach (var pair in localItems)
        {
            if (pair.Value is not JsonObject rawRecord)
            {
                continue;
            }
            var pid = pair.Key;
            var record = ParseLocalRecord(rawRecord, pid);
            localCache[pid] = record;
            if (!maps.TryGetValue(pid, out var map))
            {
                map = Core.NewMap(pid);
                maps[pid] = map;
            }
            Core.ApplyLocalRecord(map, record);
        }

        return new AppState
        {
            Config = cfg,
            Maps = maps,
            People = people,
            Profiles = profiles,
            Cloud = cloud,
            SourceCatalogs = sourceCatalogs,
            LocalCache = localCache,
            LocalRoot = localRoot,
        };
    }

    // Строит JSON-объект карты только из META_KEYS в их каноническом порядке (null-значения сохраняются).
    private static JsonObject MapMetaNode(MapInfo m)
    {
        var node = new JsonObject();
        foreach (var key in Core.MetaKeys)
        {
            switch (key)
            {
                case "title": node[key] = JsonValue.Create(m.Title ?? ""); break;
                case "preview_url": node[key] = JsonValue.Create(m.PreviewUrl ?? ""); break;
                case "ws_updated": node[key] = m.WsUpdated.HasValue ? JsonValue.Create(m.WsUpdated.Value) : null; break;
                case "ws_created": node[key] = m.WsCreated.HasValue ? JsonValue.Create(m.WsCreated.Value) : null; break;
                case "ws_size": node[key] = JsonValue.Create(m.WsSize); break;
                case "creator": node[key] = JsonValue.Create(m.Creator ?? ""); break;
                case "author": node[key] = JsonValue.Create(m.Author ?? ""); break;
                case "coauthors": node[key] = StringArray(m.Coauthors); break;
                case "mode": node[key] = JsonValue.Create(m.Mode ?? "OTHER"); break;
                case "tags": node[key] = JsonValue.Create(m.Tags ?? ""); break;
                case "map_name": node[key] = JsonValue.Create(m.MapName ?? ""); break;
                case "map_src": node[key] = JsonValue.Create(m.MapSrc ?? ""); break;
                case "vpk_name": node[key] = JsonValue.Create(m.VpkName ?? ""); break;
                case "map_names": node[key] = StringArray(m.MapNames); break;
                case "skyboxes": node[key] = StringArray(m.Skyboxes); break;
                case "prefabs": node[key] = StringArray(m.Prefabs); break;
                case "fetched_at": node[key] = JsonValue.Create(m.FetchedAt); break;
                case "problem": node[key] = JsonValue.Create(m.Problem ?? ""); break;
                case "favorite": node[key] = JsonValue.Create(m.Favorite); break;
            }
        }
        return node;
    }

    // Строковый JSON-массив из списка (null-список -> пустой массив).
    private static JsonArray StringArray(IEnumerable<string>? items)
    {
        var array = new JsonArray();
        if (items is not null)
        {
            foreach (var item in items)
            {
                array.Add(JsonValue.Create(item ?? ""));
            }
        }
        return array;
    }

    /// <summary>
    /// Сохраняет снимок состояния пофайлово и атомарно. Порядок: settings.json (если Config не
    /// null и writeConfig), authors.json, cloud.json, local_scan.json, maps.json (последним).
    /// В maps.json попадают только META_KEYS; облако и локальные поля — в свои файлы.
    /// Возвращает true, только если все записи удались.
    /// </summary>
    public static bool SaveSnapshot(RuntimePaths paths, StateSnapshot snapshot, bool writeConfig = true)
    {
        if (snapshot is null)
        {
            return false;
        }
        var ok = true;
        // 1. Настройки — только если они есть в снимке и запись разрешена.
        if (snapshot.Config is not null && writeConfig)
        {
            var cfg = ConfigDocument.Normalize(snapshot.Config);
            var document = ConfigDocument.Build(cfg, cfg.Language);
            ok = WriteJson(paths.Config, document) && ok;
        }
        // 2. Авторы и профили.
        var authors = new JsonObject
        {
            ["people"] = JsonSerializer.SerializeToNode(snapshot.People ?? new Dictionary<string, PersonEntry>(), WriteOptions) ?? new JsonObject(),
            ["profiles"] = JsonSerializer.SerializeToNode(snapshot.Profiles ?? new Dictionary<string, string>(), WriteOptions) ?? new JsonObject(),
        };
        ok = WriteJson(paths.CacheAuthors, authors) && ok;
        // 3. Облачный каталог (необязательные null-поля опускаются атрибутами CloudEntry).
        var cloudNode = JsonSerializer.SerializeToNode(snapshot.Cloud ?? new Dictionary<string, CloudEntry>(), WriteOptions) ?? new JsonObject();
        ok = WriteJson(paths.CacheCloud, cloudNode) && ok;
        // 3b. Каталоги по источникам (отдельный файл на каждый источник).
        if (snapshot.SourceCatalogs is not null)
        {
            foreach (var (code, catalog) in snapshot.SourceCatalogs)
            {
                if (code is not ("yandex" or "web" or "steam"))
                {
                    continue;
                }
                var catalogNode = JsonSerializer.SerializeToNode(catalog ?? new Dictionary<string, CloudEntry>(), WriteOptions) ?? new JsonObject();
                ok = WriteJson(Path.Combine(paths.Cache, $"catalog_{code}.json"), catalogNode) && ok;
            }
        }
        // 4. Локальный кэш: обёртка root/items; Reused не сериализуется.
        var localItemsNode = JsonSerializer.SerializeToNode(snapshot.LocalCache ?? new Dictionary<string, LocalRecord>(), WriteOptions) ?? new JsonObject();
        var local = new JsonObject
        {
            ["root"] = snapshot.LocalRoot ?? "",
            ["items"] = localItemsNode,
        };
        ok = WriteJson(paths.CacheLocal, local) && ok;
        // 5. Карты — последними (самый большой файл), только метаданные.
        var mapsDoc = new JsonObject();
        if (snapshot.Maps is not null)
        {
            foreach (var pair in snapshot.Maps)
            {
                if (pair.Value is not null)
                {
                    mapsDoc[pair.Key] = MapMetaNode(pair.Value);
                }
            }
        }
        ok = WriteJson(paths.CacheMaps, mapsDoc) && ok;
        return ok;
    }

    /// <summary>
    /// Нормализованный корень (полный путь, на Windows — нижний регистр), как normcase/normpath/
    /// abspath в старом коде. Пустая/пробельная строка -> "". При ошибке пути возвращается trim-текст.
    /// </summary>
    public static string NormalizeRoot(string? path)
    {
        var text = (path ?? "").Trim();
        if (text.Length == 0)
        {
            return "";
        }
        try
        {
            // normpath снимает завершающий разделитель (кроме корня диска), затем normcase на Windows
            // приводит путь к нижнему регистру — повторяем это для стабильного сравнения корней.
            var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(text));
            return OperatingSystem.IsWindows() ? full.ToLowerInvariant() : full;
        }
        catch (Exception)
        {
            return text;
        }
    }

    // ------------------------------------------------------------------ геометрия окон

    // Win32 GetSystemMetrics: индексы 76–79 — виртуальный экран (все мониторы): left, top, width, height.
    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int nIndex);

    /// <summary>
    /// Прямоугольник виртуального рабочего стола (все подключённые мониторы) через GetSystemMetrics;
    /// при недоступности API/не-Windows — запасной вариант 0,0,1920,1080.
    /// </summary>
    public static Rectangle DesktopBounds()
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                var left = GetSystemMetrics(76);
                var top = GetSystemMetrics(77);
                var width = GetSystemMetrics(78);
                var height = GetSystemMetrics(79);
                if (width > 0 && height > 0)
                {
                    // GetSystemMetrics возвращает ширину/высоту; Rectangle.FromLTRB даёт правый/нижний края.
                    return Rectangle.FromLTRB(left, top, left + width, top + height);
                }
            }
        }
        catch (Exception)
        {
            // Не удалось узнать размеры экрана — используем запасные.
        }
        return new Rectangle(0, 0, 1920, 1080);
    }

    /// <summary>
    /// Зажимает прямоугольник окна внутрь bounds: размер не больше доступной области (минимум 1),
    /// позиция — так, чтобы окно целиком помещалось. Возвращает (x, y, width, height).
    /// </summary>
    public static Rectangle ClampWindowRect(int x, int y, int width, int height, Rectangle bounds)
    {
        var left = bounds.Left;
        var top = bounds.Top;
        var right = bounds.Right;
        var bottom = bounds.Bottom;
        var areaW = Math.Max(1, right - left);
        var areaH = Math.Max(1, bottom - top);
        width = Math.Max(1, Math.Min(width, areaW));
        height = Math.Max(1, Math.Min(height, areaH));
        x = Math.Max(left, Math.Min(x, right - width));
        y = Math.Max(top, Math.Min(y, bottom - height));
        return new Rectangle(x, y, width, height);
    }

    // ------------------------------------------------------------------ очистка старых загрузок

    /// <summary>Отчёт Storage.CleanupOldDownloads: ok/removed/checked и причина, если очистка не выполнена.</summary>
    public sealed class OldDownloadsCleanupReport
    {
        public bool Ok { get; set; } = true;
        public bool Removed { get; set; }
        public int Checked { get; set; }
        public string Reason { get; set; } = "";
    }

    /// <summary>
    /// Удаляет временные копии карт, оставшиеся в &lt;Base&gt;/downloads/steam/.../content/730.
    /// Перед удалением каждая карта проверяется: она должна уже быть установлена в выбранной
    /// папке 730 и читаться как карта (InspectFolder с force). При любой неудачной проверке не
    /// удаляется ничего — только возвращается причина. Удаляются лишь пустые служебные папки;
    /// посторонние файлы остаются. Это логика старой очистки, но только в новом каталоге данных.
    /// </summary>
    public static OldDownloadsCleanupReport CleanupOldDownloads(RuntimePaths paths, string? workshopPath, Action<string>? log = null)
    {
        var report = new OldDownloadsCleanupReport();
        var old = Path.Combine(paths.Base, "downloads");
        try
        {
            if (!Directory.Exists(old))
            {
                // Папки нет (или это файл) — если файла тоже нет, очищать нечего.
                if (File.Exists(old))
                {
                    report.Ok = false;
                    report.Reason = "downloads exists but is not a folder";
                    Say(log, "Старая папка downloads: это не папка, ничего не удалено.");
                }
                return report;
            }
            var contentRoot = Path.Combine(old, "steam", "steamapps", "workshop", "content", "730");
            var pidDirs = new List<string>();
            if (Directory.Exists(contentRoot))
            {
                foreach (var directory in Directory.EnumerateDirectories(contentRoot, "*", SearchOption.TopDirectoryOnly))
                {
                    var name = Path.GetFileName(directory);
                    if (name.Length > 0 && name.All(char.IsDigit))
                    {
                        pidDirs.Add(directory);
                    }
                }
                // Сортировка по имени (как sorted по item.name).
                pidDirs.Sort((a, b) => StringComparer.Ordinal.Compare(Path.GetFileName(a), Path.GetFileName(b)));
            }
            if (pidDirs.Count > 0)
            {
                // Без выбранной папки 730 нельзя проверить, что карты уже установлены.
                if (string.IsNullOrWhiteSpace(workshopPath))
                {
                    report.Ok = false;
                    report.Reason = "730 folder is not selected";
                    Say(log, "Старая папка downloads: папка 730 не выбрана - временные копии не удалены.");
                    return report;
                }
                var destination = workshopPath.Trim();
                if (!Directory.Exists(destination))
                {
                    report.Ok = false;
                    report.Reason = "730 folder is missing";
                    Say(log, "Старая папка downloads: папка 730 не найдена - временные копии не удалены.");
                    return report;
                }
                // 1. Проверяем каждую карту: она должна существовать в 730 и читаться как карта с VPK.
                foreach (var pidDir in pidDirs)
                {
                    var name = Path.GetFileName(pidDir);
                    var installed = Path.Combine(destination, name);
                    if (!Directory.Exists(installed))
                    {
                        report.Ok = false;
                        report.Reason = $"{name}: map is missing in 730";
                        Say(log, $"Старая папка downloads: карта {name} не найдена в 730 - временные копии не удалены.");
                        return report;
                    }
                    LocalRecord? record;
                    string reason;
                    try
                    {
                        record = Core.InspectFolder(installed, name, force: true);
                        reason = $"{name}: map files are unreadable";
                    }
                    catch (Exception error)
                    {
                        record = null;
                        reason = $"{name}: {error.Message}";
                    }
                    if (record is null || !record.HasVpk || string.IsNullOrEmpty(record.MapName))
                    {
                        report.Ok = false;
                        report.Reason = reason;
                        Say(log, $"Старая папка downloads: {reason} - временные копии не удалены.");
                        return report;
                    }
                    report.Checked++;
                }
                // 2. Все проверки прошли — удаляем только проверенные временные копии карт.
                foreach (var pidDir in pidDirs)
                {
                    Directory.Delete(pidDir, recursive: true);
                }
            }
            // 3. Убираем пустые служебные папки (сначала самые глубокие), посторонние файлы не трогаем.
            var directories = new List<string>();
            try
            {
                foreach (var directory in Directory.EnumerateDirectories(old, "*", SearchOption.AllDirectories))
                {
                    directories.Add(directory);
                }
            }
            catch (Exception)
            {
                // Ошибку обхода обработает внешний catch/проверка ниже.
            }
            // Сортировка по числу сегментов пути по убыванию (сначала вложенные), затем сам old.
            directories.Sort((a, b) => SegmentCount(b).CompareTo(SegmentCount(a)));
            directories.Add(old);
            foreach (var directory in directories)
            {
                try
                {
                    // Только пустая папка: Delete без рекурсии не тронет оставшиеся файлы.
                    if (Directory.Exists(directory))
                    {
                        Directory.Delete(directory, recursive: false);
                    }
                }
                catch (Exception)
                {
                    // Папка не пуста/занята — оставляем.
                }
            }
            report.Removed = !Directory.Exists(old);
            if (!report.Removed)
            {
                report.Ok = false;
                report.Reason = "old downloads folder still contains other files";
                Say(log, "Старая папка downloads: остались другие файлы - они не удалены.");
            }
            else if (report.Checked > 0)
            {
                Say(log, $"Старая папка downloads: проверено карт - {report.Checked}, временные копии удалены.");
            }
            return report;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            report.Ok = false;
            report.Reason = error.Message;
            Say(log, $"Старая папка downloads: ошибка удаления - {error.Message}");
            return report;
        }
    }

    // Число сегментов пути (для сортировки папок от самых глубоких).
    private static int SegmentCount(string path)
    {
        return path.Split(new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar }, StringSplitOptions.RemoveEmptyEntries).Length;
    }
}
