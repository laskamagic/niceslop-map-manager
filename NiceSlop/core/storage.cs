using System.Drawing;
using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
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

    // Старый файл config.json в каталоге данных - только резервное чтение настроек.
    public string LegacyConfig { get; }

    // Пользовательские языки languages.
    public string Languages { get; }

    // Канонические документы карт профиля: maps/niceslop_info_<id>.
    public string MapsDir { get; }

    // Единый индекс приложения index.json (авторы, каталоги, локальный кэш, кэш VPK).
    public string Index { get; }

    // Резервные копии файлов, заменённых при установке карт в игру.
    public string Backups { get; }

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
        LegacyConfig = Path.Combine(baseDir, "config.json");
        Languages = Path.Combine(baseDir, "languages");
        MapsDir = Path.Combine(baseDir, "maps");
        Index = Path.Combine(baseDir, "index.json");
        Backups = Path.Combine(baseDir, "backups");
        Custom = custom;
    }

    /// <summary>
    /// Выбирает и создаёт каталоги данных. Приоритет: непустой baseOverride -> переменная
    /// NICESLOP_HOME -> %LOCALAPPDATA%\NiceSlop (на Windows). Создаются cache,
    /// cache/images, temp_downloads, tools, logs и languages. Устаревшая пустая
    /// папка icons от прежних версий удаляется: программа её не использует.
    /// </summary>
    public static RuntimePaths Discover(string? baseOverride = null)
    {
        // Пустая строка/отсутствие аргумента означают "взять переменную окружения или AppData".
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
                // На Windows данные всегда в LOCALAPPDATA; если переменной нет - типовой профиль.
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
        Directory.CreateDirectory(paths.Languages);
        RemoveUnusedIcons(paths);
        return paths;
    }

    // Папка icons ничего не хранила и не использовалась. Удаляем её, только если
    // она пуста: чужие файлы, случайно положенные туда пользователем, не трогаем.
    private static void RemoveUnusedIcons(RuntimePaths paths)
    {
        try
        {
            string legacy = Path.Combine(paths.Base, "icons");
            if (Directory.Exists(legacy) && !Directory.EnumerateFileSystemEntries(legacy).Any())
            {
                Directory.Delete(legacy);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            // Недоступную папку прошлой версии не удалось убрать - работе она не мешает.
        }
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
    public List<string> Preserved { get; set; } = new();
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

    // SHA-256 документов, которые прошлые версии сами записали в папку хранения.
    // Такой файл можно безопасно обновить; файл с другим содержимым считается
    // пользовательским и не перезаписывается.
    private static readonly HashSet<string> GeneratedDocumentHashes = new(StringComparer.OrdinalIgnoreCase)
    {
        "878E9FC1E51D2B8337E505AEDB924043982E34040A793DF26C04A47FE8E4AE48", // readme.md v1.1.4
        "FF5BEA0DE2BC82C416D4BF144EB36EE7D0CB1FDD4EAE04AA8D3B9B65E8DB15D9", // credits.md v1.1.4
        "B59D4E87589F0E51E99A94D2433DB37985652277AE913ADECB96D89D3CBE11CA", // readme.md v1.1.5
        "AFD6FB249B4AEEF6D3A6FEAD9454AEE697DAC577B1DD0CABFED61C41DB01F4B2", // credits.md v1.1.5
        "4E31E80686A837071F32FAD955E993F36E877EAE1F0ECAD82A52158328DDEDCD", // license v1.1.5
        "6595AD4E4F5B0923D0CF4EA90CA00A5770F252BFF6540601AD49FFA610C19207", // readme.md v1.1.6
        "45672CBD14320A04056BB518E9833323206D2C4054CEAE2110AE77E0663D0EB3", // credits.md v1.1.6
        "312ECBFD8497C7F36A7A2E807A025FD7546EB4089C676613A7FB4B60DF13AE4C", // readme.md v1.1.7
        "92230155C3C22047EC56971EEA22FC3C1D148D994F8137BE8B5AFD64C7E6A9CE", // credits.md v1.1.7
        "0E82F347156B539EE0875D195021E85453D8A2C25F432F1A2F71D6C1BC8E9828", // readme.md v1.1.8
        "04B9406BFB8B299A01B4F6F204938A0AB94F85FDC79C0813BF65C08757FD4393", // credits.md v1.1.8
        "B79F6A7635076834BC8498FEC0BD30BBF3449DF5279E1801C03CCFA94BCFDF13", // readme.md v1.1.9
        "7D5E83C3516CF1F10253B91137CA381AF5EC2C3FDBDE24654289C0CAEE744C33", // credits.md v1.1.9
    };

    private static readonly object GeneratedHashGate = new();

    private static string DocumentHash(byte[] data) => Convert.ToHexString(SHA256.HashData(data));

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
                // Некорректный путь/нет доступа - пробуем следующий вариант.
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
                // В сборке нет документа - существующую копию не трогаем.
                report.Missing.Add(name);
                continue;
            }
            var destination = Path.Combine(paths.Base, name);
            var temporary = destination + "." + Environment.ProcessId + ".tmp";
            try
            {
                // 2. Совпадающие байты - ничего не пишем. Существующий документ,
                // отличающийся от встроенного и не являющийся копией прошлой
                // версии, мог отредактировать пользователь: его не затираем.
                byte[]? existing = File.Exists(destination) ? File.ReadAllBytes(destination) : null;
                if (existing is not null && existing.AsSpan().SequenceEqual(data))
                {
                    report.Unchanged.Add(name);
                    continue;
                }
                if (existing is not null)
                {
                    string existingHash = DocumentHash(existing);
                    bool generated;
                    lock (GeneratedHashGate)
                    {
                        generated = GeneratedDocumentHashes.Contains(existingHash);
                    }
                    if (!generated)
                    {
                        report.Preserved.Add(name);
                        continue;
                    }
                }
                // 3. Атомарная замена: сначала временный файл, затем Move с перезаписью.
                Directory.CreateDirectory(paths.Base);
                File.WriteAllBytes(temporary, data);
                File.Move(temporary, destination, overwrite: true);
                lock (GeneratedHashGate)
                {
                    GeneratedDocumentHashes.Add(DocumentHash(data));
                }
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
                    // Временный файл мог не создаваться - не критично.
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
        return TryWriteJson(path, data, out _);
    }

    /// <summary>
    /// Та же атомарная запись JSON, но с причиной сбоя в error (для журнала, статуса и карточки).
    /// </summary>
    public static bool TryWriteJson(string path, object? data, out string error, bool pretty = true)
    {
        error = "";
        if (string.IsNullOrEmpty(path))
        {
            error = "пустой путь файла";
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
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or NotSupportedException
                                          or JsonException or ArgumentException or InvalidOperationException)
        {
            error = exception.Message;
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
                // Удаление временного файла - по возможности.
            }
            return false;
        }
    }

    // Поля старого маркера, которые не входят в MapInfo и должны пережить расширение файла.
    private static readonly string[] LegacyMarkerKeys =
    {
        "version_ts", "steam_time_updated_at_download", "source", "archive", "downloaded_at",
    };

    /// <summary>
    /// Атомарно сохраняет полный niceslop_info_&lt;id&gt; в профиле NiceSlop.
    /// Папки игр, Workshop и выбранные пользователем каталоги при этом не изменяются.
    /// </summary>
    public static bool SaveMapInfo(MapInfo map, RuntimePaths? paths = null)
    {
        if (map is null)
        {
            return false;
        }
        var path = GameMapLibrary.InfoPath(map, paths?.Base);
        if (path.Length == 0)
        {
            map.InfoError = "не удалось определить путь niceslop_info";
            return false;
        }
        JsonObject? node;
        try
        {
            node = JsonSerializer.SerializeToNode(map, WriteOptions) as JsonObject;
        }
        catch (Exception exception)
        {
            map.InfoError = $"не удалось подготовить {Path.GetFileName(path)}: {exception.Message}";
            return false;
        }
        if (node is null)
        {
            map.InfoError = "не удалось подготовить " + Path.GetFileName(path);
            return false;
        }
        JsonObject? previous = ReadJson(path, null) as JsonObject;
        if (previous is null)
        {
            var oldNamed = GameMapLibrary.LegacyInfoPath(map);
            previous = (oldNamed.Length > 0 ? ReadJson(oldNamed, null) : null) as JsonObject;
            if (previous is null && !string.IsNullOrWhiteSpace(map.LocalPath))
            {
                var folder = Directory.Exists(map.LocalPath) ? map.LocalPath : Path.GetDirectoryName(map.LocalPath) ?? "";
                if (folder.Length > 0) previous = ReadJson(Path.Combine(folder, Core.LegacyMapInfoName), null) as JsonObject;
            }
        }
        if (previous is not null)
        {
            foreach (var key in LegacyMarkerKeys)
            {
                if (!node.ContainsKey(key) && previous.TryGetPropertyValue(key, out var old) && old is not null)
                {
                    node[key] = old.DeepClone();
                }
            }
        }
        map.InfoVersion = 1;
        node["info_version"] = 1;
        bool ok = TryWriteJson(path, node, out string error);
        if (!ok)
        {
            // Причина доступна в карточке карты (NoteFor) и в журнале сохранения.
            map.InfoError = $"не удалось записать {Path.GetFileName(path)}: {error}";
            return false;
        }
        map.InfoError = "";
        return true;
    }

    /// <summary>
    /// Сохраняет данные бывшего маркера скачанной карты только в niceslop_info_&lt;id&gt; профиля.
    /// Папка игры или Workshop не изменяется. Существующий документ дополняется, поэтому
    /// избранное, автор и название не теряются. Возвращает обновлённый документ;
    /// при ошибке записи бросает IOException с причиной.
    /// </summary>
    public static MapInfo WriteDownloadMarker(RuntimePaths paths, string folder, string pid, long versionTs,
        long? wsUpdated, string? mapName, string? sourceUrl, string? downloadSource, string? archiveName,
        long? downloadedAt = null, string? method = null)
    {
        string path = GameMapLibrary.InfoStoragePath(pid, paths.Base);
        var marker = GameMapLibrary.ReadInfo(path) ?? Core.NewMap(pid);
        marker.Id = pid;
        marker.RawId = pid;
        marker.Game = MapGames.Cs2;
        marker.LocalKind = "workshop";
        marker.LocalPath = PathStandard.NormalizeExisting(folder);
        if (marker.LocalPath.Length == 0)
        {
            marker.LocalPath = PathStandard.Normalize(folder);
        }
        marker.VersionTs = versionTs;
        marker.LocalTs = versionTs;
        marker.LocalSrc = "download marker";
        string sourceKind = (downloadSource ?? "").Trim().ToLowerInvariant();
        // Только SteamCMD знает настоящую версию Workshop скачанной сборки.
        // Для zip-архивов Yandex/web параметр wsUpdated раньше был датой
        // текущего Workshop и делал старый архив "актуальным".
        marker.DlWsTs = sourceKind == "steam" ? wsUpdated : null;
        marker.DownloadedAt = downloadedAt ?? DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        marker.Archive = archiveName;
        marker.SourceUrl = sourceUrl ?? "";
        marker.Method = method;
        marker.DownloadSource = (downloadSource ?? "").Trim().ToLowerInvariant();
        if (!string.IsNullOrWhiteSpace(mapName))
        {
            marker.MapName = mapName!;
            marker.MapSrc = "vpk";
        }
        if (!SaveMapInfo(marker, paths))
        {
            string reason = marker.InfoError.Length > 0 ? marker.InfoError : "не удалось записать документ карты";
            throw new IOException("Метаданные загрузки не сохранены в профиль: " + reason);
        }
        return marker;
    }

    /// <summary>Снимок канонического документа карты для отката неудачной установки (null, если файла нет).</summary>
    public static byte[]? ReadMapDocument(RuntimePaths paths, string id)
    {
        try
        {
            string path = GameMapLibrary.InfoStoragePath(id, paths.Base);
            return File.Exists(path) ? File.ReadAllBytes(path) : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>Возвращает канонический документ к снимку ReadMapDocument после отката файлов карты.</summary>
    public static bool RestoreMapDocument(RuntimePaths paths, string id, byte[]? oldDocument)
    {
        string path = GameMapLibrary.InfoStoragePath(id, paths.Base);
        try
        {
            if (oldDocument is null)
            {
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
                return true;
            }
            string temporary = path + "." + Environment.ProcessId + ".restore.tmp";
            File.WriteAllBytes(temporary, oldDocument);
            File.Move(temporary, path, overwrite: true);
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException or NotSupportedException)
        {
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

    /// <summary>Типизированное чтение JSON (public-свойства, имена без учёта регистра); при ошибке - fallback.</summary>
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

    // "Истинность" значения по правилам Python (bool(value)): null, 0, "", false, пустые коллекции - ложь.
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
            Game = OptionalText(raw["game"]),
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
            Mode = ModeValue(raw["mode"]),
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
            ScanErrors = StringListValue(raw["scan_errors"]),
            Reused = false,
        };
    }

    // Режим каталога: старые KZ/BHOP/MG/COOP мигрируют в объединённые ключи, мусор даёт null.
    private static string? ModeValue(JsonNode? node)
    {
        var text = OptionalText(node);
        if (text is null)
        {
            return null;
        }
        var normalized = Core.NormalizeMode(text);
        return normalized.Length > 0 ? normalized : null;
    }

    /// <summary>
    /// Быстро читает только настройки (settings.json, иначе config.json). Нужен до
    /// показа главного окна, чтобы сразу восстановить его положение и размер, не
    /// читая при этом документы карт и индекс в UI-потоке.
    /// </summary>
    public static AppConfig LoadConfigOnly(RuntimePaths paths)
    {
        foreach (var candidate in new[] { paths.Config, paths.LegacyConfig })
        {
            var loaded = ReadJson(candidate, null);
            if (loaded is JsonObject obj)
            {
                return ConfigDocument.Normalize(obj);
            }
        }
        return AppConfig.CreateDefault();
    }

    /// <summary>
    /// Загружает состояние: settings.json (при отсутствии/порче - config.json как резерв),
    /// канонические документы maps/niceslop_info_&lt;id&gt;, единый индекс index.json.
    /// При первом запуске новой версии старые cache/*.json только читаются для миграции:
    /// после успешной записи канонических документов и индекса они удаляются.
    /// Ошибки чтения не бросаются: причины собираются в AppState.LoadIssues для журнала и статуса.
    /// </summary>
    public static AppState LoadState(RuntimePaths paths)
    {
        var state = new AppState();
        var issues = state.LoadIssues;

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
        state.Config = cfg;

        // 2. Канонические документы карт из профиля. Имя файла включает полный ID с игрой.
        var mapsDir = paths.MapsDir;
        if (File.Exists(mapsDir) && !Directory.Exists(mapsDir))
        {
            issues.Add($"Папка профиля карт недоступна ({mapsDir}): путь занят файлом");
        }
        else if (Directory.Exists(mapsDir))
        {
            List<string> files;
            try
            {
                files = Directory.EnumerateFiles(mapsDir, "niceslop_info_*", SearchOption.TopDirectoryOnly)
                    .OrderBy(path => path, StringComparer.OrdinalIgnoreCase).ToList();
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                files = new List<string>();
                issues.Add($"Папка профиля карт недоступна ({mapsDir}): {error.Message}");
            }
            foreach (var file in files)
            {
                var readErrors = new List<string>();
                var info = GameMapLibrary.ReadInfo(file, readErrors);
                if (info is null)
                {
                    if (readErrors.Count > 0)
                    {
                        issues.Add($"Документ карты в профиле повреждён или недоступен: {readErrors[0]}");
                    }
                    continue;
                }
                if (string.IsNullOrWhiteSpace(info.Id))
                {
                    issues.Add($"{Path.GetFileName(file)}: документ без id карты пропущен");
                    continue;
                }
                GameMapLibrary.NullSafe(info);
                // Карта из папки, которую пользователь убрал из поиска, не возвращается
                // в библиотеку при следующем запуске.
                if (!string.IsNullOrWhiteSpace(info.LocalPath) &&
                    Core.IsPathExcluded(info.LocalPath, cfg.ExcludedSearchPaths))
                {
                    continue;
                }
                // InfoBacked в интерфейсе и статусах означает карту, установленную в папку игры
                // или выбранную личную папку. Документ Workshop-карты из профиля не делает её
                // локальной: иначе после перезапуска ломались запуск +map_workshop, обложки,
                // автор, фильтр источников и удаление по ID Workshop.
                info.InfoBacked = IsGameLocalDocument(info);
                info.InfoError = "";
                if ((info.DownloadSource ?? "").Trim().ToLowerInvariant() is "yandex" or "web")
                {
                    // Чистим старый ошибочный штамп версии Workshop у архивных загрузок.
                    info.DlWsTs = null;
                }
                state.Maps[info.Id] = info;
            }
        }

        // 3. Единый индекс index.json; если его нет - читаем старые cache-файлы только для миграции.
        AppIndex? index = null;
        bool legacyRead = false;
        if (File.Exists(paths.Index))
        {
            try
            {
                index = JsonSerializer.Deserialize<AppIndex>(File.ReadAllText(paths.Index, Encoding.UTF8), TypedReadOptions);
                if (index is null)
                {
                    issues.Add($"Индекс приложения повреждён ({paths.Index}): пустой документ");
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or NotSupportedException or System.Security.SecurityException)
            {
                issues.Add($"Индекс приложения не прочитан ({paths.Index}): {error.Message}");
            }
        }
        if (index is null)
        {
            index = new AppIndex();
            legacyRead = ReadLegacyCaches(paths, raw, state, index, issues);
        }
        index.People ??= new Dictionary<string, PersonEntry>(StringComparer.Ordinal);
        index.Profiles ??= new Dictionary<string, string>(StringComparer.Ordinal);
        index.Cloud ??= new Dictionary<string, CloudEntry>(StringComparer.Ordinal);
        index.SourceCatalogs ??= new Dictionary<string, Dictionary<string, CloudEntry>>(StringComparer.Ordinal);
        index.LocalScan ??= new IndexLocalScan();
        index.LocalScan.Items ??= new Dictionary<string, LocalRecord>(StringComparer.Ordinal);
        index.VpkProbes ??= new Dictionary<string, VpkProbeCache>(StringComparer.OrdinalIgnoreCase);
        foreach (var code in new[] { "yandex", "web", "steam" })
        {
            if (!index.SourceCatalogs.TryGetValue(code, out var catalog) || catalog is null)
            {
                index.SourceCatalogs[code] = new Dictionary<string, CloudEntry>(StringComparer.Ordinal);
            }
        }
        state.People = index.People;
        state.Profiles = index.Profiles;
        state.Cloud = index.Cloud;
        state.SourceCatalogs = index.SourceCatalogs;
        state.VpkProbes = index.VpkProbes;

        // 4. Прикрепляем текущий облачный каталог к картам; для записей без карты создаём заготовку.
        foreach (var pair in state.Cloud)
        {
            if (pair.Value is null)
            {
                continue;
            }
            if (!state.Maps.TryGetValue(pair.Key, out var map))
            {
                map = Core.NewMap(pair.Key);
                state.Maps[pair.Key] = map;
            }
            if (map.Game.Length == 0 && !string.IsNullOrEmpty(pair.Value.Game))
            {
                map.Game = pair.Value.Game;
            }
            map.Cloud = pair.Value;
        }

        // 5. Локальный кэш Workshop применяется, только если его root совпадает с workshop_path.
        var wsNorm = NormalizeRoot(cfg.WorkshopPath);
        if (wsNorm.Length > 0 && Core.IsPathExcluded(cfg.WorkshopPath, cfg.ExcludedSearchPaths))
        {
            wsNorm = "";
            cfg.WorkshopPath = "";
        }
        string localRoot = index.LocalScan.Root ?? "";
        Dictionary<string, LocalRecord> localItems = index.LocalScan.Items;
        if (localItems.Count > 0 && (localRoot.Length == 0 || NormalizeRoot(localRoot) != wsNorm))
        {
            // Кэш относится к другой папке 730 - не применяем его к текущим картам.
            localItems = new Dictionary<string, LocalRecord>(StringComparer.Ordinal);
            localRoot = wsNorm;
        }
        else if (wsNorm.Length > 0 && localRoot.Length == 0)
        {
            localRoot = wsNorm;
        }
        var localCache = new Dictionary<string, LocalRecord>(StringComparer.Ordinal);
        foreach (var pair in localItems)
        {
            var record = pair.Value;
            if (record is null)
            {
                continue;
            }
            record.Pid = pair.Key;
            record.VpkSkipped ??= new List<string>();
            record.ScanErrors ??= new List<string>();
            localCache[pair.Key] = record;
            if (!state.Maps.TryGetValue(pair.Key, out var map))
            {
                map = Core.NewMap(pair.Key);
                state.Maps[pair.Key] = map;
            }
            if (string.IsNullOrWhiteSpace(map.LocalPath) && wsNorm.Length > 0 && pair.Key.All(char.IsDigit))
            {
                var canonicalRoot = PathStandard.NormalizeExisting(cfg.WorkshopPath);
                map.LocalPath = PathStandard.Normalize(Path.Combine(canonicalRoot.Length > 0 ? canonicalRoot : wsNorm, pair.Key));
                map.RawId = pair.Key;
                map.Game = MapGames.Cs2;
                map.LocalKind = "workshop";
            }
            Core.ApplyLocalRecord(map, record);
        }
        state.LocalCache = localCache;
        state.LocalRoot = localRoot;

        // 6. Миграция старых cache-файлов: пишем канонические документы и индекс, затем удаляем старые файлы.
        if (legacyRead)
        {
            MigrateLegacyCaches(paths, state, issues);
        }
        return state;
    }

    // Документ профиля принадлежит карте из игрового/личного каталога, а не Workshop-папке.
    private static bool IsGameLocalDocument(MapInfo info)
    {
        if (string.IsNullOrWhiteSpace(info.Id) || info.Id.All(char.IsDigit))
        {
            return false;
        }
        return MapGames.IsKnown(info.Game) &&
               info.LocalKind is "core-bsp" or "core-vpk" or "bsp-file" or "vpk-file";
    }

    // Имена старых cache-файлов, которые после успешной миграции больше не читаются и не пишутся.
    private static IEnumerable<string> LegacyCacheFiles(RuntimePaths paths)
    {
        yield return paths.CacheMaps;
        yield return paths.CacheAuthors;
        yield return paths.CacheCloud;
        yield return paths.CacheLocal;
        foreach (var code in new[] { "yandex", "web", "steam" })
        {
            yield return Path.Combine(paths.Cache, $"catalog_{code}.json");
        }
    }

    /// <summary>
    /// Читает старые метаданные (maps.json, authors.json, cloud.json, catalog_*.json, local_scan.json
    /// и старые поля настроек) в новый AppState. Возвращает true, если хоть один старый источник найден.
    /// </summary>
    private static bool ReadLegacyCaches(RuntimePaths paths, JsonObject settings, AppState state, AppIndex index, List<string> issues)
    {
        bool any = false;
        // 1. Старые метаданные карт: cache/maps.json, иначе поле maps в настройках.
        JsonNode? mapsNode = ReadJson(paths.CacheMaps, null);
        if (mapsNode is null)
        {
            mapsNode = settings["maps"];
        }
        if (mapsNode is JsonObject mapsRaw)
        {
            any = true;
            foreach (var pair in mapsRaw)
            {
                if (pair.Value is not JsonObject rawMeta)
                {
                    continue;
                }
                string pid = pair.Key;
                if (!state.Maps.TryGetValue(pid, out var m))
                {
                    m = Core.NewMap(pid);
                    state.Maps[pid] = m;
                }
                bool modeFromType = !rawMeta.ContainsKey("mode") && rawMeta.ContainsKey("type");
                var modeNode = modeFromType ? rawMeta["type"] : rawMeta["mode"];
                foreach (var key in Core.MetaKeys)
                {
                    var node = key == "mode" ? modeNode : rawMeta[key];
                    if (node is null)
                    {
                        continue;
                    }
                    switch (key)
                    {
                        case "title":
                        {
                            string value = TextOf(node, m.Title);
                            if (m.Title.Length == 0 || m.Title.StartsWith("ID ", StringComparison.Ordinal)) m.Title = value;
                            break;
                        }
                        case "preview_url": if (m.PreviewUrl.Length == 0) m.PreviewUrl = TextOf(node, ""); break;
                        case "ws_updated": if (m.WsUpdated is null or 0) m.WsUpdated = NullableLongValue(node); break;
                        case "ws_created": if (m.WsCreated is null or 0) m.WsCreated = NullableLongValue(node); break;
                        case "ws_size": if (m.WsSize == 0 && TryLongValue(node, out var wsSize)) m.WsSize = wsSize; break;
                        case "creator": if (m.Creator.Length == 0) m.Creator = TextOf(node, ""); break;
                        case "author": if (m.Author.Length == 0) m.Author = TextOf(node, ""); break;
                        case "coauthors": if (m.Coauthors.Count == 0) m.Coauthors = StringListValue(node); break;
                        case "mode":
                        {
                            string value = modeFromType ? TextOf(node, "OTHER").ToUpperInvariant() : TextOf(node, "OTHER");
                            string normalized = Core.NormalizeMode(value);
                            if (m.Mode is "" or "OTHER")
                            {
                                m.Mode = normalized.Length > 0 ? normalized : "OTHER";
                            }
                            break;
                        }
                        case "tags": if (m.Tags.Length == 0) m.Tags = TextOf(node, ""); break;
                        case "map_name": if (m.MapName.Length == 0) m.MapName = TextOf(node, ""); break;
                        case "map_src": if (m.MapSrc.Length == 0) m.MapSrc = TextOf(node, ""); break;
                        case "vpk_name": if (m.VpkName.Length == 0) m.VpkName = TextOf(node, ""); break;
                        case "map_names": if (m.MapNames.Count == 0) m.MapNames = StringListValue(node); break;
                        case "skyboxes": if (m.Skyboxes.Count == 0) m.Skyboxes = StringListValue(node); break;
                        case "prefabs": if (m.Prefabs.Count == 0) m.Prefabs = StringListValue(node); break;
                        case "fetched_at": if (m.FetchedAt == 0 && TryLongValue(node, out var fetchedAt)) m.FetchedAt = fetchedAt; break;
                        case "problem": if (m.Problem.Length == 0) m.Problem = TextOf(node, ""); break;
                        case "favorite": if (TruthyValue(node)) m.Favorite = true; break;
                    }
                }
            }
        }

        // 2. Авторы и профили: cache/authors.json, иначе старые поля people/profiles в настройках.
        JsonNode? authorsNode = ReadJson(paths.CacheAuthors, null);
        if (authorsNode is null)
        {
            var peopleFallback = settings["people"] as JsonObject;
            var profilesFallback = settings["profiles"] as JsonObject;
            if (peopleFallback is not null || profilesFallback is not null)
            {
                authorsNode = new JsonObject
                {
                    ["people"] = peopleFallback?.DeepClone() ?? new JsonObject(),
                    ["profiles"] = profilesFallback?.DeepClone() ?? new JsonObject(),
                };
            }
        }
        if (authorsNode is JsonObject authorsRaw)
        {
            any = true;
            if (authorsRaw["people"] is JsonObject peopleRaw)
            {
                foreach (var pair in peopleRaw)
                {
                    if (pair.Value is not JsonObject personRaw)
                    {
                        continue;
                    }
                    index.People[pair.Key] = new PersonEntry
                    {
                        Author = TextOf(personRaw["author"]),
                        Co = StringListValue(personRaw["co"]),
                        Ts = TryLongValue(personRaw["ts"], out var ts) ? ts : 0,
                        Manual = TruthyValue(personRaw["manual"]),
                    };
                }
            }
            if (authorsRaw["profiles"] is JsonObject profilesRaw)
            {
                foreach (var pair in profilesRaw)
                {
                    var text = OptionalText(pair.Value);
                    if (text is not null)
                    {
                        index.Profiles[pair.Key] = text;
                    }
                }
            }
        }

        // 3. Облачный каталог: cache/cloud.json, иначе старое поле cloud в настройках.
        JsonNode? cloudNode = ReadJson(paths.CacheCloud, null);
        if (cloudNode is null)
        {
            cloudNode = settings["cloud"];
        }
        if (cloudNode is JsonObject cloudRaw)
        {
            any = true;
            foreach (var pair in cloudRaw)
            {
                if (pair.Value is JsonObject rawEntry)
                {
                    index.Cloud[pair.Key] = ParseCloudEntry(rawEntry);
                }
            }
        }

        // 4. Каталоги по источникам: cache/catalog_<источник>.json; при отсутствии - из cloud.json.
        bool anyCatalogFile = false;
        foreach (var code in new[] { "yandex", "web", "steam" })
        {
            var catalog = new Dictionary<string, CloudEntry>(StringComparer.Ordinal);
            if (ReadJson(Path.Combine(paths.Cache, $"catalog_{code}.json"), null) is JsonObject catalogRaw)
            {
                any = true;
                anyCatalogFile = true;
                foreach (var pair in catalogRaw)
                {
                    if (pair.Value is JsonObject rawEntry)
                    {
                        catalog[pair.Key] = ParseCloudEntry(rawEntry);
                    }
                }
            }
            index.SourceCatalogs[code] = catalog;
        }
        _ = anyCatalogFile;
        foreach (var (pid, entry) in index.Cloud)
        {
            string code = (entry.Source ?? "").Trim().ToLowerInvariant() switch
            {
                "yandex" => "yandex",
                "web" => "web",
                "steam" or "collection" => "steam",
                _ => "",
            };
            if (code.Length > 0 && !index.SourceCatalogs[code].ContainsKey(pid))
            {
                index.SourceCatalogs[code][pid] = entry;
            }
        }

        // 5. Локальный кэш Workshop: cache/local_scan.json.
        JsonNode? localStoreNode = ReadJson(paths.CacheLocal, null);
        if (localStoreNode is JsonObject localStore)
        {
            any = true;
            string localRoot = "";
            JsonObject localItems;
            if (localStore["items"] is JsonObject itemsObject)
            {
                localRoot = TextOf(localStore["root"]);
                localItems = itemsObject;
            }
            else
            {
                // Совместимость: старый формат без обёртки items.
                localItems = localStore;
            }
            index.LocalScan = new IndexLocalScan { Root = localRoot };
            foreach (var pair in localItems)
            {
                if (pair.Value is JsonObject rawRecord)
                {
                    index.LocalScan.Items[pair.Key] = ParseLocalRecord(rawRecord, pair.Key);
                }
            }
        }
        return any;
    }

    /// <summary>
    /// Переносит прочитанные старые данные в канонические файлы. Старые cache-файлы и документы
    /// с прежним именем удаляются только после успешной записи всех новых документов и индекса.
    /// </summary>
    private static void MigrateLegacyCaches(RuntimePaths paths, AppState state, List<string> issues)
    {
        bool allMapsOk = true;
        foreach (var map in state.Maps.Values)
        {
            if (map is null)
            {
                continue;
            }
            if (!SaveMapInfo(map, paths))
            {
                allMapsOk = false;
                issues.Add($"Не удалось перенести метаданные карты {map.Id}: {map.InfoError}");
            }
        }
        if (!allMapsOk)
        {
            issues.Add("Миграция метаданных не завершена: старые файлы кэша сохранены до следующей попытки.");
            return;
        }
        if (!WriteIndex(paths, state, out string indexError))
        {
            issues.Add($"Не удалось записать index.json: {indexError}. Старые файлы кэша сохранены.");
            return;
        }
        // Все новые данные на диске: удаляем старые cache-файлы метаданных (бинарные превью остаются).
        foreach (var legacyFile in LegacyCacheFiles(paths).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                if (File.Exists(legacyFile))
                {
                    File.Delete(legacyFile);
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                issues.Add($"Не удалось удалить старый файл кэша {legacyFile}: {error.Message}");
            }
        }
        // Документы профиля с прежним именем без игры: удаляем только если новый документ на месте.
        var canonicalNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var map in state.Maps.Values)
        {
            if (map is not null && !string.IsNullOrWhiteSpace(map.Id))
            {
                canonicalNames.Add(Path.GetFileName(GameMapLibrary.InfoPath(map, paths.Base)));
            }
        }
        try
        {
            if (Directory.Exists(paths.MapsDir))
            {
                foreach (var file in Directory.EnumerateFiles(paths.MapsDir, "niceslop_info_*", SearchOption.TopDirectoryOnly))
                {
                    string name = Path.GetFileName(file);
                    if (canonicalNames.Contains(name))
                    {
                        continue;
                    }
                    var info = GameMapLibrary.ReadInfo(file);
                    if (info is null || string.IsNullOrWhiteSpace(info.Id))
                    {
                        continue;
                    }
                    string expected = GameMapLibrary.InfoFileName(info.Id);
                    if (canonicalNames.Contains(expected) && File.Exists(Path.Combine(paths.MapsDir, expected)))
                    {
                        File.Delete(file);
                    }
                }
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            issues.Add($"Не удалось удалить старые документы карт в профиле: {error.Message}");
        }
    }

    // Записывает единый индекс index.json; ошибка возвращается в error.
    private static bool WriteIndex(RuntimePaths paths, AppState state, out string error)
    {
        var index = new AppIndex
        {
            Version = 1,
            People = state.People ?? new Dictionary<string, PersonEntry>(),
            Profiles = state.Profiles ?? new Dictionary<string, string>(),
            Cloud = state.Cloud ?? new Dictionary<string, CloudEntry>(),
            SourceCatalogs = state.SourceCatalogs ?? new Dictionary<string, Dictionary<string, CloudEntry>>(),
            LocalScan = new IndexLocalScan
            {
                Root = state.LocalRoot ?? "",
                Items = state.LocalCache ?? new Dictionary<string, LocalRecord>(),
            },
            VpkProbes = state.VpkProbes ?? new Dictionary<string, VpkProbeCache>(),
        };
        foreach (var code in new[] { "yandex", "web", "steam" })
        {
            if (!index.SourceCatalogs.ContainsKey(code))
            {
                index.SourceCatalogs[code] = new Dictionary<string, CloudEntry>();
            }
        }
        return TryWriteJson(paths.Index, index, out error);
    }

    // Записывает индекс из снимка состояния (фоновое сохранение).
    private static bool WriteIndex(RuntimePaths paths, StateSnapshot snapshot, out string error)
    {
        var index = new AppIndex
        {
            Version = 1,
            People = snapshot.People ?? new Dictionary<string, PersonEntry>(),
            Profiles = snapshot.Profiles ?? new Dictionary<string, string>(),
            Cloud = snapshot.Cloud ?? new Dictionary<string, CloudEntry>(),
            SourceCatalogs = snapshot.SourceCatalogs ?? new Dictionary<string, Dictionary<string, CloudEntry>>(),
            LocalScan = new IndexLocalScan
            {
                Root = snapshot.LocalRoot ?? "",
                Items = snapshot.LocalCache ?? new Dictionary<string, LocalRecord>(),
            },
            VpkProbes = snapshot.VpkProbes ?? new Dictionary<string, VpkProbeCache>(),
        };
        foreach (var code in new[] { "yandex", "web", "steam" })
        {
            if (!index.SourceCatalogs.ContainsKey(code))
            {
                index.SourceCatalogs[code] = new Dictionary<string, CloudEntry>();
            }
        }
        return TryWriteJson(paths.Index, index, out error);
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
    /// Сохраняет снимок состояния пофайлово и атомарно: settings.json (если Config не null и
    /// writeConfig разрешена), index.json и maps/niceslop_info_&lt;id&gt; для каждой карты.
    /// Старые cache/*.json больше не пишутся и удаляются после успешной записи канонических данных.
    /// Возвращает true, только если все записи удались; причины сбоев добавляются в errors.
    /// </summary>
    public static bool SaveSnapshot(RuntimePaths paths, StateSnapshot snapshot, bool writeConfig = true, List<string>? errors = null)
    {
        if (snapshot is null)
        {
            return false;
        }
        errors ??= new List<string>();
        var ok = true;
        // 1. Настройки - только если они есть в снимке и запись разрешена.
        if (snapshot.Config is not null && writeConfig)
        {
            try
            {
                var cfg = ConfigDocument.Normalize(snapshot.Config);
                var document = ConfigDocument.Build(cfg, cfg.Language);
                if (!TryWriteJson(paths.Config, document, out string configError))
                {
                    ok = false;
                    errors.Add("settings.json: " + configError);
                }
            }
            catch (Exception error)
            {
                ok = false;
                errors.Add("settings.json: " + error.Message);
            }
        }
        // 2. Единый индекс: авторы, профили, каталоги источников, локальный кэш и кэш VPK.
        bool indexOk = WriteIndex(paths, snapshot, out string indexError);
        if (!indexOk)
        {
            ok = false;
            errors.Add("index.json: " + indexError);
        }
        // 3. Канонические документы всех карт (и установленных, и каталожных) в профиле приложения.
        bool mapsOk = true;
        if (snapshot.Maps is not null)
        {
            foreach (var map in snapshot.Maps.Values)
            {
                if (map is null || string.IsNullOrWhiteSpace(map.Id))
                {
                    continue;
                }
                if (!SaveMapInfo(map, paths))
                {
                    mapsOk = false;
                    ok = false;
                    errors.Add(map.InfoError.Length > 0 ? map.InfoError : $"niceslop_info {map.Id}: ошибка записи");
                }
            }
        }
        // 4. Старые разрозненные файлы метаданных удаляются только после успешной записи новых.
        if (indexOk && mapsOk)
        {
            foreach (var legacyFile in LegacyCacheFiles(paths).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                try
                {
                    if (File.Exists(legacyFile))
                    {
                        File.Delete(legacyFile);
                    }
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException)
                {
                    ok = false;
                    errors.Add($"старый файл кэша {Path.GetFileName(legacyFile)}: {error.Message}");
                }
            }
        }
        return ok;
    }

    /// <summary>
    /// Нормализованный корень (полный путь, на Windows - нижний регистр), как normcase/normpath/
    /// abspath в старом коде. Пустая/пробельная строка -> "". При ошибке пути возвращается trim-текст.
    /// </summary>
    public static string NormalizeRoot(string? path)
    {
        var text = (path ?? "").Trim();
        if (text.Length == 0)
        {
            return "";
        }
        // Наружу это только ключ сравнения; для показа используется PathStandard.Normalize.
        return PathStandard.Key(text);
    }

    // ------------------------------------------------------------------ геометрия окон

    // Win32 GetSystemMetrics: индексы 76-79 - виртуальный экран (все мониторы): left, top, width, height.
    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int nIndex);

    /// <summary>
    /// Прямоугольник виртуального рабочего стола (все подключённые мониторы) через GetSystemMetrics;
    /// при недоступности API/не-Windows - запасной вариант 0,0,1920,1080.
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
            // Не удалось узнать размеры экрана - используем запасные.
        }
        return new Rectangle(0, 0, 1920, 1080);
    }

    /// <summary>
    /// Зажимает прямоугольник окна внутрь bounds: размер не больше доступной области (минимум 1),
    /// позиция - так, чтобы окно целиком помещалось. Возвращает (x, y, width, height).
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
    /// удаляется ничего - только возвращается причина. Удаляются лишь пустые служебные папки;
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
                // Папки нет (или это файл) - если файла тоже нет, очищать нечего.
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
                        record = Core.InspectFolder(installed, name, force: true, metaBase: paths.Base);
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
                // 2. Все проверки прошли - удаляем только проверенные временные копии карт.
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
                    // Папка не пуста/занята - оставляем.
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
