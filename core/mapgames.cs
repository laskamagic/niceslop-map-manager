using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using NiceSlop.Core;

namespace NiceSlop.Core;

/// <summary>Игры, карты которых умеет показывать менеджер, и их короткие обозначения.</summary>
public static class MapGames
{
    public const string Css = "css";
    public const string Csgo = "csgo";
    public const string Cs2 = "cs2";

    // Порядок: сначала Source 2, затем классические Source 1.
    public static readonly string[] All = { Cs2, Csgo, Css };

    public static bool IsKnown(string? game) => game is Css or Csgo or Cs2;

    public static string Label(string? game) => game switch
    {
        Css => "CS:S",
        Csgo => "CS:GO",
        Cs2 => "CS2",
        _ => "",
    };

    // Steam App ID: CSS - 240, отдельная CS:GO legacy - 4465480, CS2 - 730.
    public static string AppId(string? game) => game switch
    {
        Css => "240",
        Csgo => "4465480",
        Cs2 => "730",
        _ => "",
    };

    // Основная версия BSP для Source 1 игры: 20 - CSS, 21 - CS:GO. Реальные штатные карты
    // установленной CSS на этой машине имеют версию 19, поэтому для CSS принимаются 19 и 20.
    public static int ExpectedBspVersion(string? game) => game switch
    {
        Css => 20,
        Csgo => 21,
        _ => 0,
    };

    public static bool AcceptsBspVersion(string? game, int version) => game switch
    {
        Css => version is 19 or 20,
        Csgo => version == 21,
        _ => false,
    };

    public static string ExpectedBspText(string? game) => game switch
    {
        Css => "19 или 20",
        Csgo => "21",
        _ => "?",
    };

    // Имена процессов, по которым узнаётся уже запущенная игра. CS2 - cs2.exe, CS:GO - csgo.exe,
    // у CSS исторически hl2.exe, а в 64-битной ветке - cstrike.exe / cstrike_win64.exe.
    public static string[] ProcessNames(string? game) => game switch
    {
        Css => new[] { "hl2.exe", "hl2_win64.exe", "cstrike.exe", "cstrike_win64.exe" },
        Csgo => new[] { "csgo.exe" },
        Cs2 => new[] { "cs2.exe" },
        _ => Array.Empty<string>(),
    };

    /// <summary>
    /// Есть ли у карты собственный addon ID для показа: числовой ID Workshop или VPK,
    /// установленный в папку игры CS2. У BSP CSS/CS:GO и у личных VPK такого ID нет.
    /// </summary>
    public static bool HasAddonId(MapInfo map, IEnumerable<GameMapFolder> installs)
    {
        if (map.Id.Length > 0 && map.Id.All(char.IsDigit))
        {
            return true;
        }
        if (map.Game != Cs2 || !map.Installed || !(map.LocalKind is "core-vpk" or "vpk-file"))
        {
            return false;
        }
        return GameMapLibrary.FindInstall(map, installs) is not null;
    }

    /// <summary>Читает версию BSP из заголовка VBSP; ошибка чтения возвращается отдельно.</summary>
    public static bool TryReadBspVersion(string path, out int version, out string error)
    {
        version = 0;
        error = "";
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            Span<byte> header = stackalloc byte[8];
            int read = 0;
            while (read < header.Length)
            {
                int part = stream.Read(header[read..]);
                if (part <= 0)
                {
                    break;
                }
                read += part;
            }
            if (read < header.Length)
            {
                error = "файл слишком мал для заголовка BSP";
                return false;
            }
            if (header[0] != (byte)'V' || header[1] != (byte)'B' || header[2] != (byte)'S' || header[3] != (byte)'P')
            {
                error = "неверная сигнатура VBSP";
                return false;
            }
            version = BitConverter.ToInt32(header[4..]);
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or
                                              System.Security.SecurityException or NotSupportedException or ArgumentException)
        {
            error = exception.Message;
            return false;
        }
    }

    // Версия BSP в заголовке VBSP: 19/20 - Source 1 / CS:S, 21 - CS:GO; иначе пустая строка.
    public static string GameFromBsp(string path)
    {
        if (!TryReadBspVersion(path, out int version, out _))
        {
            return "";
        }
        if (version is 19 or 20)
        {
            return Css;
        }
        if (version == 21)
        {
            return Csgo;
        }
        return "";
    }
}

/// <summary>Найденная установленная игра: где лежат её карты и какой это Steam App ID.</summary>
public sealed class GameMapFolder
{
    public string Game { get; init; } = "";
    public string MapsDir { get; init; } = "";
    public string GameDir { get; init; } = "";
    public string Executable { get; init; } = "";
    public string AppId { get; init; } = "";
    // У CSS скачанные с серверов карты Steam кладёт в cstrike\download\maps; папка необязательна.
    public string DownloadMapsDir { get; init; } = "";
}

/// <summary>Одна причина, по которой карта или папка не была прочитана.</summary>
public sealed class GameScanIssue
{
    public string Path { get; init; } = "";
    public string Game { get; init; } = "";
    public string Kind { get; init; } = "";
    public string Reason { get; init; } = "";
    public string MapId { get; init; } = "";

    public string Message
    {
        get
        {
            string prefix = string.IsNullOrEmpty(Game) ? "" : MapGames.Label(Game) + ": ";
            string where = string.IsNullOrEmpty(Path) ? "" : Path + ": ";
            return prefix + where + Reason;
        }
    }
}

/// <summary>Текущий прогресс поиска карт в играх и личных папках.</summary>
public sealed class GameScanProgress
{
    public string Root { get; init; } = "";
    public int FilesChecked { get; init; }
    public int MapsFound { get; init; }
    public int CacheHits { get; init; }
    public int Errors { get; init; }
}

/// <summary>Результат подробного сканирования: карты, ошибки, журнал корней, кэш проверки VPK.</summary>
public sealed class GameScanResult
{
    public List<MapInfo> Maps { get; init; } = new();
    public List<GameScanIssue> Issues { get; init; } = new();
    public List<string> RootsChecked { get; init; } = new();
    public List<string> RootLogs { get; init; } = new();
    public Dictionary<string, VpkProbeCache> VpkProbes { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    public bool Cancelled { get; set; }
    public int FilesChecked { get; set; }
    public int CacheHits { get; set; }
    public int RootsCount { get; set; }
}

/// <summary>Параметры подробного сканирования карт.</summary>
public sealed class GameScanOptions
{
    public string? CustomFolder { get; init; }
    public List<GameMapFolder>? KnownInstalls { get; init; }
    public string? MetaBase { get; init; }
    public IEnumerable<string>? ExtraRoots { get; init; }
    public CancellationToken Cancellation { get; init; }
    public Action<GameScanProgress>? Progress { get; init; }
    public Action<string>? Log { get; init; }
    // Снимок прошлого кэша VPK: ключ - путь в нижнем регистре, значение - размер, mtime и результат.
    public IReadOnlyDictionary<string, VpkProbeCache>? VpkCache { get; init; }
}

/// <summary>
/// Поиск игровых папок CSS, CS:GO и CS2 и чтение отдельных BSP/VPK-карт.
/// Игры определяются по манифестам Steam и реальным путям установки; чужие игры Source 1/Source 2
/// в список не попадают. Чтение только файлов и заголовков, игровые каталоги не изменяются.
/// </summary>
public static class GameMapLibrary
{
    private static readonly JsonSerializerOptions ReadOptions = new() { PropertyNameCaseInsensitive = true };

    // Расширения одноимённых sidecar-файлов карты Source 1.
    public static readonly string[] SidecarExtensions = { ".nav", ".txt", ".jpg", ".png", ".kv", ".cache" };

    // Префиксы игровых карт сообществ Source 1: по ним личный BSP узнаётся без подсказки в пути.
    private static readonly Regex CommunityPrefix = new(@"^(ze|zm|mg|coop|kz|bhop|bunnyhop|surf|dr|deathrun|jb|jail|gg|aim|awp|fy|he|ka|deathmatch|zmc|zr|zr2|zombie)_",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    // Папки и имена других игр Source 1/Source 2: их карты нельзя принимать за NiceSlop.
    private static readonly Regex OtherGameSegment = new(@"(^|\\)(team fortress|team fortress 2|tf2|tf|hl2|hl2mp|hl1|half-life|half life|half-life 2|half life 2|half-life alyx|half life alyx|alyx|portal|portal 2|left 4 dead|left 4 dead 2|l4d|l4d2|garrys mod|garry's mod|gmod|sourcemods|dota|dota 2|dota 2 beta|dota2|deadlock|s&box|sandbox|sbox|source filmmaker|cs2)(\\)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    public static string InfoFileName(string rawId)
    {
        var safe = new string((rawId ?? "").Trim().Select(ch => char.IsLetterOrDigit(ch) || ch is '_' or '-' or '.' ? ch : '_').ToArray());
        if (safe.Length == 0)
        {
            safe = "map";
        }
        return "niceslop_info_" + safe;
    }

    /// <summary>
    /// Центральный путь niceslop_info_&lt;id&gt; в профиле NiceSlop. В имя входит полный ID
    /// вместе с игрой (css:..., csgo:..., cs2:...), поэтому одинаковые имена карт разных игр не сталкиваются.
    /// </summary>
    public static string InfoPath(MapInfo map, string? baseDir = null)
    {
        if (map is null)
        {
            return "";
        }
        var raw = !string.IsNullOrWhiteSpace(map.Id) ? map.Id : map.RawId;
        if (string.IsNullOrWhiteSpace(raw))
        {
            raw = Path.GetFileNameWithoutExtension(map.LocalPath ?? "");
        }
        return InfoStoragePath(raw, baseDir);
    }

    public static string InfoStoragePath(string rawId, string? baseDir = null)
    {
        if (string.IsNullOrWhiteSpace(baseDir))
        {
            baseDir = Environment.GetEnvironmentVariable(AppInfo.HomeEnvVar) ?? "";
            if (baseDir.Length == 0)
            {
                baseDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), AppInfo.DataFolderName);
            }
        }
        return PathStandard.Normalize(Path.Combine(baseDir, "maps", InfoFileName(rawId)));
    }

    // Старое имя в папке игры/пользователя: только читается для миграции, никогда не изменяется.
    public static string LegacyInfoPath(MapInfo map)
    {
        if (string.IsNullOrWhiteSpace(map.LocalPath))
        {
            return "";
        }
        string folder = Directory.Exists(map.LocalPath) ? map.LocalPath : Path.GetDirectoryName(map.LocalPath) ?? "";
        if (folder.Length == 0) return "";
        var raw = string.IsNullOrWhiteSpace(map.RawId) ? map.Id : map.RawId;
        return PathStandard.Normalize(Path.Combine(folder, InfoFileName(raw)));
    }

    // Старые документы в профиле, записанные без игры в имени. Возвращает только отличающиеся имена.
    public static List<string> LegacyProfilePaths(MapInfo map, string? baseDir = null)
    {
        var result = new List<string>();
        var raw = string.IsNullOrWhiteSpace(map.RawId) ? map.Id : map.RawId;
        var legacy = InfoStoragePath(raw, baseDir);
        var canonical = InfoPath(map, baseDir);
        if (legacy.Length > 0 && !string.Equals(PathStandard.Key(legacy), PathStandard.Key(canonical), StringComparison.Ordinal))
        {
            result.Add(legacy);
        }
        return result;
    }

    /// <summary>Читает сохранённый документ карты из профиля или старого места (только чтение).</summary>
    public static MapInfo? ReadSavedInfo(MapInfo map, string? baseDir = null, List<string>? errors = null)
    {
        var canonical = InfoPath(map, baseDir);
        var saved = ReadInfo(canonical, errors);
        if (saved is not null && SavedBelongsTo(saved, map))
        {
            return saved;
        }
        // Старое имя без игры в профиле (только если документ действительно про эту карту).
        foreach (var legacyPath in LegacyProfilePaths(map, baseDir))
        {
            saved = ReadInfo(legacyPath, errors);
            if (saved is not null && SavedBelongsTo(saved, map))
            {
                return saved;
            }
        }
        if (!string.IsNullOrWhiteSpace(map.LocalPath))
        {
            var folder = Directory.Exists(map.LocalPath) ? map.LocalPath : Path.GetDirectoryName(map.LocalPath) ?? "";
            if (folder.Length > 0)
            {
                // Старый общий niceslop_info.json и именованный маркер рядом с картой: только чтение.
                foreach (var oldPath in new[] { Path.Combine(folder, InfoFileName(map.RawId)), Path.Combine(folder, Core.LegacyMapInfoName) })
                {
                    saved = ReadInfo(oldPath, errors);
                    if (saved is not null && (string.IsNullOrEmpty(saved.Id) || SavedBelongsTo(saved, map)))
                    {
                        return saved;
                    }
                }
            }
        }
        return null;
    }

    private static bool SavedBelongsTo(MapInfo saved, MapInfo map)
    {
        if (string.IsNullOrEmpty(saved.Id))
        {
            return true;
        }
        if (!string.Equals(saved.Id, map.Id, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }
        if (!string.IsNullOrEmpty(saved.Game) && !string.IsNullOrEmpty(map.Game) &&
            !string.Equals(saved.Game, map.Game, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }
        return true;
    }

    /// <summary>Читает полный документ карты; при ошибке возвращает null и причину в errors.</summary>
    public static MapInfo? ReadInfo(string path, List<string>? errors = null)
    {
        if (string.IsNullOrEmpty(path) || !File.Exists(path))
        {
            return null;
        }
        try
        {
            var info = JsonSerializer.Deserialize<MapInfo>(File.ReadAllText(path), ReadOptions);
            if (info is null && errors is not null)
            {
                errors.Add($"{Path.GetFileName(path)}: пустой документ");
            }
            else if (info is not null)
            {
                NullSafe(info);
            }
            return info;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or NotSupportedException or System.Security.SecurityException)
        {
            errors?.Add($"{Path.GetFileName(path)}: не удалось прочитать: {error.Message}");
            return null;
        }
    }

    // Приводит null-списки десериализованного документа к пустым, чтобы UI не падал.
    public static void NullSafe(MapInfo info)
    {
        info.Coauthors ??= new List<string>();
        info.MapNames ??= new List<string>();
        info.Skyboxes ??= new List<string>();
        info.Prefabs ??= new List<string>();
        info.VpkSkipped ??= new List<string>();
        info.ScanErrors ??= new List<string>();
        info.Mode = Core.NormalizeMode(info.Mode);
        if (info.Mode.Length == 0)
        {
            info.Mode = "OTHER";
        }
        if (string.IsNullOrEmpty(info.Game))
        {
            info.Game = info.Id.All(char.IsDigit) ? MapGames.Cs2 : "";
        }
    }

    // Подхватывает пользовательские поля из niceslop_info_<id>, сохраняя фактические данные с диска.
    private static void ApplySavedInfo(MapInfo map, string? baseDir, List<GameScanIssue>? issues)
    {
        var errors = new List<string>();
        var saved = ReadSavedInfo(map, baseDir, errors);
        foreach (var error in errors.Distinct())
        {
            if (!map.ScanErrors.Contains(error))
            {
                map.ScanErrors.Add(error);
            }
            issues?.Add(new GameScanIssue { Path = map.LocalPath, Game = map.Game, Kind = "info", Reason = error, MapId = map.Id });
        }
        if (saved is null)
        {
            return;
        }
        bool ownDoc = string.Equals(saved.Id, map.Id, StringComparison.OrdinalIgnoreCase);
        if (ownDoc)
        {
            map.Favorite = saved.Favorite;
            // Общий старый маркер без ID не считается владельцем флага штатной карты.
            map.Builtin = saved.Builtin;
            map.InfoVersion = saved.InfoVersion > 0 ? saved.InfoVersion : 1;
        }
        if (!string.IsNullOrWhiteSpace(saved.Author))
        {
            map.Author = saved.Author;
        }
        if (saved.Coauthors is { Count: > 0 })
        {
            map.Coauthors = saved.Coauthors.ToList();
        }
        if (!string.IsNullOrWhiteSpace(saved.Tags))
        {
            map.Tags = saved.Tags;
        }
        if (!string.IsNullOrWhiteSpace(saved.DownloadSource))
        {
            map.DownloadSource = saved.DownloadSource;
        }
    }

    /// <summary>Читает installdir из appmanifest_&lt;appid&gt;.acf; пустая строка при ошибке.</summary>
    public static string ReadManifestInstallDir(string manifestPath)
    {
        try
        {
            if (!File.Exists(manifestPath))
            {
                return "";
            }
            string text = File.ReadAllText(manifestPath);
            var match = Regex.Match(text, "\"installdir\"\\s+\"([^\"]+)\"", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            return match.Success ? match.Groups[1].Value.Trim() : "";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return "";
        }
    }

    /// <summary>
    /// Находит установленные CSS (240), CS:GO (4465480) и CS2 (730) по манифестам Steam
    /// в библиотеках из Core.DetectDirs. Пути только читаются.
    /// </summary>
    public static List<GameMapFolder> DiscoverInstalls()
    {
        return DiscoverInstalls(Core.DetectDirs());
    }

    /// <summary>Поиск игр в явно переданных корнях steamapps (для тестов и изолированных проверок).</summary>
    public static List<GameMapFolder> DiscoverInstalls(IEnumerable<string>? steamappsRoots)
    {
        var result = new List<GameMapFolder>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (steamappsRoots is null)
        {
            return result;
        }
        foreach (var rawRoot in steamappsRoots)
        {
            string steamapps = PathStandard.NormalizeExisting(rawRoot);
            if (steamapps.Length == 0)
            {
                continue;
            }
            string common = Path.Combine(steamapps, "common");
            // 1. Манифесты Steam: точные App ID 240, 4465480, 730.
            foreach (var (appId, game) in new[] { ("240", MapGames.Css), ("4465480", MapGames.Csgo), ("730", MapGames.Cs2) })
            {
                string manifest = Path.Combine(steamapps, "appmanifest_" + appId + ".acf");
                string installDir = ReadManifestInstallDir(manifest);
                if (installDir.Length > 0)
                {
                    TryAddInstall(result, seen, game, Path.Combine(common, installDir), appId);
                }
            }
            // 2. Запасной поиск по реальным именам папок, если манифест отсутствует или повреждён.
            TryAddInstall(result, seen, MapGames.Css, Path.Combine(common, "Counter-Strike Source"), "240");
            TryAddInstall(result, seen, MapGames.Csgo, Path.Combine(common, "csgo legacy"), "4465480");
            TryAddInstall(result, seen, MapGames.Cs2, Path.Combine(common, "Counter-Strike Global Offensive"), "730");
        }
        return result
            .OrderBy(folder => Array.IndexOf(MapGames.All, folder.Game))
            .ThenBy(folder => folder.GameDir, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static void TryAddInstall(List<GameMapFolder> result, HashSet<string> seen, string game, string gameDir, string appId)
    {
        try
        {
            string dir = PathStandard.NormalizeExisting(gameDir);
            if (dir.Length == 0 || !Directory.Exists(dir))
            {
                return;
            }
            string maps;
            string download = "";
            string executable = "";
            switch (game)
            {
                case MapGames.Css:
                    maps = Path.Combine(dir, "cstrike", "maps");
                    string downloads = Path.Combine(dir, "cstrike", "download", "maps");
                    if (Directory.Exists(downloads))
                    {
                        download = PathStandard.NormalizeExisting(downloads);
                    }
                    executable = File.Exists(Path.Combine(dir, "hl2.exe")) ? Path.Combine(dir, "hl2.exe") : "";
                    break;
                case MapGames.Csgo:
                    maps = Path.Combine(dir, "csgo", "maps");
                    executable = File.Exists(Path.Combine(dir, "csgo.exe")) ? Path.Combine(dir, "csgo.exe") : "";
                    break;
                case MapGames.Cs2:
                    maps = Path.Combine(dir, "game", "csgo", "maps");
                    break;
                default:
                    return;
            }
            string fullMaps = PathStandard.NormalizeExisting(maps);
            if (!Directory.Exists(fullMaps))
            {
                return;
            }
            if (!seen.Add(game + "|" + PathStandard.Key(fullMaps)))
            {
                return;
            }
            result.Add(new GameMapFolder
            {
                Game = game,
                MapsDir = fullMaps,
                GameDir = dir,
                Executable = executable.Length > 0 ? PathStandard.NormalizeExisting(executable) : "",
                AppId = appId,
                DownloadMapsDir = download,
            });
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or System.Security.SecurityException)
        {
            // Недоступная папка одной игры не должна мешать остальным.
        }
    }

    /// <summary>
    /// Упрощённое сканирование для совместимости: возвращает только список карт.
    /// Ошибки и журнал доступны через ScanDetailed.
    /// </summary>
    public static List<MapInfo> Scan(string? customFolder, List<GameMapFolder>? knownInstalls = null,
        string? metaBase = null, IEnumerable<string>? extraRoots = null)
    {
        return ScanDetailed(new GameScanOptions
        {
            CustomFolder = customFolder,
            KnownInstalls = knownInstalls,
            MetaBase = metaBase,
            ExtraRoots = extraRoots,
        }).Maps;
    }

    /// <summary>
    /// Полное сканирование: установленные игры (штатные карты, скачанные CSS, addon-карты CS2)
    /// и личные папки с отменой, прогрессом, журналом корней и кэшем проверки VPK.
    /// </summary>
    public static GameScanResult ScanDetailed(GameScanOptions options)
    {
        options ??= new GameScanOptions();
        var token = options.Cancellation;
        var result = new GameScanResult();
        var probes = result.VpkProbes;
        var issues = result.Issues;
        var maps = result.Maps;
        var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var installs = options.KnownInstalls ?? DiscoverInstalls();
        var watch = Stopwatch.StartNew();
        long lastProgress = -1000;
        string currentRoot = "";

        void ReportProgress(bool force = false)
        {
            if (options.Progress is null)
            {
                return;
            }
            long now = watch.ElapsedMilliseconds;
            if (!force && now - lastProgress < 150)
            {
                return;
            }
            lastProgress = now;
            try
            {
                options.Progress(new GameScanProgress
                {
                    Root = currentRoot,
                    FilesChecked = result.FilesChecked,
                    MapsFound = maps.Count,
                    CacheHits = result.CacheHits,
                    Errors = issues.Count,
                });
            }
            catch (Exception)
            {
                // Ошибка обработчика прогресса не должна прерывать сканирование.
            }
        }

        void AddIssue(string path, string game, string kind, string reason, string mapId = "")
        {
            issues.Add(new GameScanIssue { Path = path, Game = game, Kind = kind, Reason = reason, MapId = mapId });
        }

        void Log(string text)
        {
            try
            {
                options.Log?.Invoke(text);
            }
            catch (Exception)
            {
                // Сбой журналирования не должен прерывать поиск.
            }
        }

        try
        {
            token.ThrowIfCancellationRequested();

            // ============ 1. Установленные игры по известным путям ============
            foreach (var install in installs)
            {
                token.ThrowIfCancellationRequested();
                currentRoot = install.MapsDir;
                string label = MapGames.Label(install.Game);
                var beforeMaps = maps.Count;
                var beforeIssues = issues.Count;
                try
                {
                    if (install.Game is MapGames.Css or MapGames.Csgo)
                    {
                        // CSS: скачанные с серверов карты в cstrike\download\maps - личные, не штатные.
                        if (install.Game == MapGames.Css && !string.IsNullOrWhiteSpace(install.DownloadMapsDir))
                        {
                            ScanInstalledBspFolder(install.DownloadMapsDir, install, builtin: false, "Скачанные карты " + label);
                        }
                        ScanInstalledBspFolder(install.MapsDir, install, builtin: true, "Штатные карты " + label);
                    }
                    else
                    {
                        // CS2: штатные VPK в game\csgo\maps, личные addon-карты в game\csgo_addons\*\maps.
                        foreach (var (folder, builtin, title) in EnumerateCs2Folders(install))
                        {
                            token.ThrowIfCancellationRequested();
                            currentRoot = folder;
                            int added = ScanInstalledVpkFolder(folder, install, builtin);
                            string log = $"Поиск карт: {title} ({label}): {folder}: карт {added}";
                            result.RootsChecked.Add(folder);
                            result.RootLogs.Add(log);
                            Log(log);
                        }
                    }
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception error)
                {
                    AddIssue(install.MapsDir, install.Game, "access", "папка игры недоступна: " + error.Message);
                }
                if (install.Game is MapGames.Css or MapGames.Csgo)
                {
                    string log = $"Поиск карт: {label}: {install.GameDir}: карт {maps.Count - beforeMaps}, ошибок {issues.Count - beforeIssues}";
                    result.RootLogs.Add(log);
                    Log(log);
                }
                ReportProgress();
                void ScanInstalledBspFolder(string folder, GameMapFolder owner, bool builtin, string title)
                {
                    if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
                    {
                        if (!string.IsNullOrWhiteSpace(folder))
                        {
                            AddIssue(folder, owner.Game, "missing", "папка карт не найдена или диск недоступен");
                        }
                        return;
                    }
                    currentRoot = folder;
                    List<string> files;
                    try
                    {
                        files = Directory.EnumerateFiles(folder, "*", SearchOption.TopDirectoryOnly)
                            .Where(path => string.Equals(Path.GetExtension(path), ".bsp", StringComparison.OrdinalIgnoreCase))
                            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase).ToList();
                    }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException)
                    {
                        AddIssue(folder, owner.Game, "access", "папка недоступна: " + error.Message);
                        return;
                    }
                    int added = 0;
                    foreach (var file in files)
                    {
                        token.ThrowIfCancellationRequested();
                        result.FilesChecked++;
                        string full = PathStandard.NormalizeExisting(file);
                        if (seenPaths.Contains(full))
                        {
                            continue;
                        }
                        if (!MapGames.TryReadBspVersion(full, out int version, out string error))
                        {
                            AddIssue(full, owner.Game, "corrupt", "BSP не читается: " + error);
                            // Повреждённый или занятый файл в папке игры всё равно показываем карточкой с причиной.
                            var broken = AddFile(result, seenPaths, seenIds, full, owner.Game, builtin, options.MetaBase);
                            if (broken is not null)
                            {
                                broken.Installed = false;
                                broken.HasVpk = false;
                                broken.ScanErrors.Add("BSP не читается: " + error);
                                issues.Add(new GameScanIssue { Path = full, Game = owner.Game, Kind = "corrupt", Reason = "BSP не читается: " + error, MapId = broken.Id });
                                added++;
                            }
                            continue;
                        }
                        if (!MapGames.AcceptsBspVersion(owner.Game, version))
                        {
                            // Файл от другой игры Source 1: не добавляем в список этой игры.
                            AddIssue(full, owner.Game, "version", $"BSP версии {version} не подходит для {MapGames.Label(owner.Game)} (ожидается {MapGames.ExpectedBspText(owner.Game)})");
                            continue;
                        }
                        if (AddFile(result, seenPaths, seenIds, full, owner.Game, builtin, options.MetaBase) is not null)
                        {
                            added++;
                        }
                    }
                    string log = $"Поиск карт: {title}: {folder}: карт {added}";
                    result.RootsChecked.Add(folder);
                    result.RootLogs.Add(log);
                    Log(log);
                    ReportProgress(true);
                }
                int ScanInstalledVpkFolder(string folder, GameMapFolder owner, bool builtin)
                {
                    List<string> files;
                    try
                    {
                        files = Directory.EnumerateFiles(folder, "*.vpk", SearchOption.TopDirectoryOnly)
                            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase).ToList();
                    }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException)
                    {
                        AddIssue(folder, owner.Game, "access", "папка недоступна: " + error.Message);
                        return 0;
                    }
                    int added = 0;
                    foreach (var file in files)
                    {
                        token.ThrowIfCancellationRequested();
                        result.FilesChecked++;
                        string full = PathStandard.NormalizeExisting(file);
                        string name = Path.GetFileName(full);
                        if (IsArchivePartName(name) || IsInternalCs2Package(Path.GetFileNameWithoutExtension(name)) ||
                            IsServiceMapVpk(name, full))
                        {
                            continue;
                        }
                        // Установленные VPK тоже проверяются лёгким чтением дерева и кэшируются
                        // по пути, размеру и mtime: повреждённый или занятый файл не выдаётся
                        // молча за рабочую карту, а неизменившийся многогигабайтный не читается заново.
                        if (ProcessVpk(full, options.MetaBase, out _, installed: true, builtin))
                        {
                            added++;
                        }
                    }
                    return added;
                }
            }

            // ============ 2. Личные папки пользователя ============
            var roots = new List<string>();
            if (!string.IsNullOrWhiteSpace(options.CustomFolder))
            {
                roots.Add(options.CustomFolder);
            }
            if (options.ExtraRoots is not null)
            {
                roots.AddRange(options.ExtraRoots.Where(root => !string.IsNullOrWhiteSpace(root)));
            }
            var rootKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var rawRoot in roots)
            {
                token.ThrowIfCancellationRequested();
                string root = PathStandard.NormalizeExisting(rawRoot);
                if (root.Length == 0 || !rootKeys.Add(PathStandard.Key(root)))
                {
                    continue;
                }
                result.RootsCount++;
                currentRoot = root;
                Log($"Поиск карт: проверяю корень {root}");
                if (!Directory.Exists(root))
                {
                    AddIssue(root, "", "root", "папка не найдена или диск недоступен");
                    string missingLog = $"Поиск карт: корень {root}: недоступен (папка не найдена или диск отключён)";
                    result.RootsChecked.Add(root);
                    result.RootLogs.Add(missingLog);
                    Log(missingLog);
                    continue;
                }
                int rootFiles = 0;
                int rootCacheHits = 0;
                int rootMaps = 0;
                int errorsBefore = issues.Count;
                var pending = new Stack<string>();
                pending.Push(root);
                while (pending.Count > 0)
                {
                    token.ThrowIfCancellationRequested();
                    string directory = pending.Pop();
                    List<string> entries;
                    try
                    {
                        entries = Directory.EnumerateFileSystemEntries(directory).OrderBy(path => path, StringComparer.OrdinalIgnoreCase).ToList();
                    }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException)
                    {
                        AddIssue(directory, "", "access", "папка недоступна: " + error.Message);
                        continue;
                    }
                    // Обходим в стабильном порядке: подпапки складываются в стек в обратном порядке.
                    var subdirs = new List<string>();
                    foreach (var entry in entries)
                    {
                        token.ThrowIfCancellationRequested();
                        string full;
                        FileAttributes attributes;
                        try
                        {
                            full = PathStandard.NormalizeExisting(entry);
                            attributes = File.GetAttributes(full);
                        }
                        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException)
                        {
                            AddIssue(entry, "", "access", "файл или папка недоступны: " + error.Message);
                            continue;
                        }
                        if ((attributes & FileAttributes.Directory) != 0)
                        {
                            // Ссылки-переходы не обходим, чтобы не зациклиться и не читать чужой путь дважды.
                            if ((attributes & FileAttributes.ReparsePoint) == 0)
                            {
                                subdirs.Add(full);
                            }
                            continue;
                        }
                        string ext = Path.GetExtension(full);
                        if (!string.Equals(ext, ".bsp", StringComparison.OrdinalIgnoreCase) &&
                            !string.Equals(ext, ".vpk", StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }
                        if (seenPaths.Contains(full))
                        {
                            continue;
                        }
                        // Файлы внутри известных установок и Workshop 730 уже обработаны выше.
                        if (FindOwner(installs, full) is not null)
                        {
                            continue;
                        }
                        result.FilesChecked++;
                        rootFiles++;
                        ReportProgress();
                        if (string.Equals(ext, ".bsp", StringComparison.OrdinalIgnoreCase))
                        {
                            if (ProcessPersonalBsp(full, options.MetaBase))
                            {
                                rootMaps++;
                            }
                        }
                        else
                        {
                            bool added = ProcessPersonalVpk(full, options.MetaBase, out bool cached);
                            if (added)
                            {
                                rootMaps++;
                            }
                            if (cached)
                            {
                                rootCacheHits++;
                            }
                        }
                        // Отмена, запрошенная из прогресса или другого потока, останавливает обход
                        // сразу после текущего файла и не даёт ложный итог "поиск завершён".
                        token.ThrowIfCancellationRequested();
                    }
                    for (int index = subdirs.Count - 1; index >= 0; index--)
                    {
                        pending.Push(subdirs[index]);
                    }
                }
                string summary = $"Поиск карт: корень {root}: файлов {rootFiles}, из кэша {rootCacheHits}, карт {rootMaps}, ошибок {issues.Count - errorsBefore}";
                result.RootsChecked.Add(root);
                result.RootLogs.Add(summary);
                Log(summary);
                ReportProgress(true);
            }
            ReportProgress(true);
            return result;
        }
        catch (OperationCanceledException)
        {
            result.Cancelled = true;
            string cancelled = "Поиск карт отменён";
            result.RootLogs.Add(cancelled);
            Log(cancelled);
            return result;
        }
        catch (Exception error)
        {
            AddIssue(currentRoot, "", "scan", "ошибка поиска: " + error.Message);
            result.RootLogs.Add("Поиск карт прерван: " + error.Message);
            Log("Поиск карт прерван: " + error.Message);
            return result;
        }

        // Личный BSP: версия 20/21 и уверенное определение игры по пути или префиксу карты.
        bool ProcessPersonalBsp(string full, string? metaBase)
        {
            string raw = Path.GetFileNameWithoutExtension(full);
            if (!MapGames.TryReadBspVersion(full, out int version, out string error))
            {
                AddIssue(full, "", "corrupt", "BSP не читается: " + error);
                return false;
            }
            string game = ClassifyPersonalBsp(full, raw, version, out bool otherGame);
            if (otherGame || game.Length == 0)
            {
                return false;
            }
            return AddFile(result, seenPaths, seenIds, full, game, false, metaBase) is not null;
        }

        // Проверка VPK лёгким чтением дерева. Для личной папки принимается только карта CS2;
        // для известной установки дополнительная проверка игры по пути не нужна. Результат
        // кэшируется по пути, размеру и mtime, поэтому неизменившийся архив не открывается снова.
        bool ProcessVpk(string full, string? metaBase, out bool cacheHit, bool installed, bool builtin = false)
        {
            cacheHit = false;
            string name = Path.GetFileName(full);
            if (IsArchivePartName(name) || IsInternalCs2Package(Path.GetFileNameWithoutExtension(name)) ||
                IsServiceMapVpk(name, full))
            {
                return false;
            }
            if (!installed && IsOtherGamePath(full))
            {
                return false;
            }
            long length;
            long mtime;
            try
            {
                var info = new FileInfo(full);
                if (!info.Exists)
                {
                    return false;
                }
                length = info.Length;
                mtime = info.LastWriteTimeUtc.Ticks;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                AddIssue(full, MapGames.Cs2, "access", "файл недоступен: " + error.Message);
                if (installed)
                {
                    return AddBrokenInstalledVpk(full, builtin, "файл недоступен: " + error.Message);
                }
                return false;
            }
            string key = PathStandard.Key(full);
            VpkProbeCache? prior = null;
            if (options.VpkCache is not null)
            {
                options.VpkCache.TryGetValue(key, out prior);
            }
            VpkProbeCache entry;
            // Ошибку доступа/занятости не считаем попаданием: файл мог освободиться без смены
            // mtime, поэтому такой VPK проверяется заново. Кэшируются только прочитанные архивы.
            if (prior is not null && prior.Error.Length == 0 && prior.Length == length && prior.MtimeTicks == mtime)
            {
                entry = prior;
                result.CacheHits++;
                cacheHit = true;
            }
            else
            {
                var (primary, names, error) = Core.ProbeVpkMap(full);
                entry = new VpkProbeCache
                {
                    Path = full,
                    Length = length,
                    MtimeTicks = mtime,
                    Valid = error.Length == 0 && (primary.Length > 0 || names.Count > 0),
                    Primary = primary,
                    Names = names,
                    Error = error,
                };
            }
            probes[key] = entry;
            if (entry.Error.Length > 0)
            {
                if (installed)
                {
                    return AddBrokenInstalledVpk(full, builtin, entry.Error);
                }
                AddIssue(full, MapGames.Cs2, "read", "VPK не читается: " + entry.Error);
                return false;
            }
            if (!entry.Valid)
            {
                if (installed)
                {
                    AddIssue(full, MapGames.Cs2, "read", "VPK не содержит играбельной карты CS2");
                }
                return false;
            }
            string mapName = entry.Primary.Length > 0 ? entry.Primary : (entry.Names.Count > 0 ? entry.Names[0] : "");
            return AddFile(result, seenPaths, seenIds, full, MapGames.Cs2, installed && builtin, metaBase, mapName, entry.Names.ToList()) is not null;
        }

        // Повреждённый или недоступный VPK известной установки остаётся карточкой с причиной,
        // чтобы ошибку было видно не только в журнале и строке состояния.
        bool AddBrokenInstalledVpk(string full, bool builtin, string reason)
        {
            var broken = AddFile(result, seenPaths, seenIds, full, MapGames.Cs2, builtin, options.MetaBase);
            if (broken is null)
            {
                return false;
            }
            string text = "VPK не читается: " + reason;
            broken.Installed = false;
            broken.HasVpk = false;
            if (!broken.ScanErrors.Contains(text))
            {
                broken.ScanErrors.Add(text);
            }
            AddIssue(full, MapGames.Cs2, "read", text, broken.Id);
            return true;
        }

        // Личный VPK: только карта CS2; результат тяжёлого разбора кэшируется по размеру и mtime.
        bool ProcessPersonalVpk(string full, string? metaBase, out bool cacheHit)
            => ProcessVpk(full, metaBase, out cacheHit, installed: false);
    }

    // Папки CS2: штатные VPK и личные addon-карты (game\csgo_addons\<addon>\maps).
    private static IEnumerable<(string Folder, bool Builtin, string Title)> EnumerateCs2Folders(GameMapFolder install)
    {
        yield return (install.MapsDir, true, "Штатные VPK CS2");
        string addons = Path.Combine(install.GameDir, "game", "csgo_addons");
        var directories = new List<string>();
        try
        {
            if (!Directory.Exists(addons))
            {
                yield break;
            }
            directories = Directory.EnumerateDirectories(addons).OrderBy(path => path, StringComparer.OrdinalIgnoreCase).ToList();
        }
        catch (Exception)
        {
            // Список addon-папок недоступен: остаются только штатные карты.
        }
        foreach (var directory in directories)
        {
            string maps = Path.Combine(directory, "maps");
            if (Directory.Exists(maps))
            {
                yield return (PathStandard.NormalizeExisting(maps), false, "Личные addon-карты CS2");
            }
        }
    }

    // Имя файла-части архива VPK: foo_000.vpk, foo_001.vpk и т.п.
    private static bool IsArchivePartName(string name)
        => Regex.IsMatch(name, "_\\d{3}\\.vpk$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    // Распознаёт игру для BSP вне установленной игры. Возвращает "" для неуверенных и чужих файлов.
    private static string ClassifyPersonalBsp(string full, string raw, int version, out bool otherGame)
    {
        otherGame = false;
        string low = full.Replace('/', '\\').ToLowerInvariant();
        if (IsOtherGamePath(full))
        {
            otherGame = true;
            return "";
        }
        bool community = CommunityPrefix.IsMatch(raw);
        bool cssHint = low.Contains("counter-strike source") || low.Contains("counter strike source") ||
                       low.Contains("\\cstrike\\") || low.Contains("\\css\\") || low.Contains("css_maps") ||
                       low.Contains("css-maps") || low.Contains("source1\\css");
        bool csgoHint = low.Contains("\\csgo\\") || low.Contains("\\csgo legacy\\") || low.Contains("cs-go") ||
                        low.Contains("cs_go") || low.Contains("counter-strike global offensive") ||
                        low.Contains("global offensive");
        if (version is 19 or 20)
        {
            // v19/v20 - CSS: реальные штатные карты CSS бывают v19, уверенно только при подсказке пути или префиксе.
            if (cssHint || community)
            {
                return MapGames.Css;
            }
            return "";
        }
        if (version == 21)
        {
            // v21 - CS:GO: известная установка обрабатывается выше, здесь нужна уверенность.
            if (csgoHint || (community && !cssHint))
            {
                return MapGames.Csgo;
            }
            return "";
        }
        return "";
    }

    /// <summary>
    /// Путь заведомо принадлежит другой игре (Source 1/Source 2), а не нашим CSS/CS:GO/CS2.
    /// Учитывает имена папок игр, workshop-контент чужих App ID и служебные каталоги Steam.
    /// </summary>
    public static bool IsOtherGamePath(string full)
    {
        string low = (full ?? "").Replace('/', '\\').ToLowerInvariant();
        // CS2-установка тоже содержит "Counter-Strike Global Offensive": BSP внутри её game не CS:GO.
        if (low.Contains("\\counter-strike global offensive\\game\\") || low.Contains("\\csgo_addons\\"))
        {
            return true;
        }
        if (OtherGameSegment.IsMatch(low))
        {
            return true;
        }
        // Workshop content с чужим App ID (570 Dota 2, 1422450 Deadlock и т.д.) не наш.
        var workshop = Regex.Match(low, @"\\steamapps\\workshop\\content\\(\d+)\\");
        if (workshop.Success && workshop.Groups[1].Value != "730")
        {
            return true;
        }
        // Любые файлы в steamapps\common и workshop\content сюда попадать не должны:
        // карты известных игр уже обработаны по установкам, а остальное - чужие игры.
        if (low.Contains("\\steamapps\\common\\") || low.Contains("\\steamapps\\workshop\\content\\"))
        {
            return true;
        }
        return false;
    }

    // true, если target лежит внутри root (без учёта регистра). Корень диска уже с разделителем.
    private static bool IsInsideDirectory(string root, string target)
    {
        if (string.IsNullOrEmpty(root) || string.IsNullOrEmpty(target))
        {
            return false;
        }
        string fullRoot = PathStandard.NormalizeExisting(root);
        string fullTarget = PathStandard.NormalizeExisting(target);
        var comparison = StringComparison.OrdinalIgnoreCase;
        if (string.Equals(fullRoot, fullTarget, comparison))
        {
            return true;
        }
        string prefix = fullRoot.EndsWith(Path.DirectorySeparatorChar) ? fullRoot : fullRoot + Path.DirectorySeparatorChar;
        return fullTarget.StartsWith(prefix, comparison);
    }

    // Служебные карты движка и prefab/skybox-пакеты не являются самостоятельными игровыми картами.
    private static bool IsServiceMapVpk(string fileName, string fullPath)
    {
        var stem = Path.GetFileNameWithoutExtension(fileName);
        var low = fullPath.Replace('/', '\\').ToLowerInvariant();
        return string.Equals(stem, "error", StringComparison.OrdinalIgnoreCase) ||
               stem.EndsWith("_skybox", StringComparison.OrdinalIgnoreCase) ||
               low.Contains(@"\maps\prefabs\") ||
               low.Contains(@"\game\core\maps\");
    }

    // Служебные VPK из game/csgo/maps: фон меню, превью Workshop и настройки - не играбельные карты.
    private static bool IsInternalCs2Package(string stem)
    {
        return stem.StartsWith("workshop_preview_", StringComparison.OrdinalIgnoreCase) ||
               stem.EndsWith("_vanity", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(stem, "graphics_settings", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(stem, "lobby_mapveto", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(stem, "warehouse_vanity", StringComparison.OrdinalIgnoreCase);
    }

    // Все известные папки, которыми владеет установка: карты, скачанные CSS и addon-карты CS2.
    private static IEnumerable<string> OwnedPrefixes(GameMapFolder install)
    {
        if (!string.IsNullOrWhiteSpace(install.MapsDir))
        {
            yield return install.MapsDir;
        }
        if (!string.IsNullOrWhiteSpace(install.DownloadMapsDir))
        {
            yield return install.DownloadMapsDir;
        }
        if (install.Game == MapGames.Cs2 && !string.IsNullOrWhiteSpace(install.GameDir))
        {
            yield return Path.Combine(install.GameDir, "game", "csgo_addons");
        }
    }

    private static GameMapFolder? FindOwner(IEnumerable<GameMapFolder> installs, string file)
    {
        foreach (var install in installs)
        {
            foreach (var prefix in OwnedPrefixes(install))
            {
                if (IsInsideDirectory(prefix, file))
                {
                    return install;
                }
            }
        }
        return null;
    }

    private static MapInfo? AddFile(GameScanResult result, HashSet<string> seenPaths, HashSet<string> seenIds,
        string file, string game, bool builtin, string? metaBase = null,
        string? vpkPrimary = null, List<string>? vpkNames = null)
    {
        var issues = result.Issues;
        string full;
        try
        {
            full = PathStandard.NormalizeExisting(file);
        }
        catch
        {
            return null;
        }
        if (!seenPaths.Add(full))
        {
            return null;
        }
        var extension = Path.GetExtension(full).ToLowerInvariant();
        var raw = Path.GetFileNameWithoutExtension(full);
        if (extension == ".vpk" && raw.EndsWith("_dir", StringComparison.OrdinalIgnoreCase))
        {
            raw = raw[..^4];
        }
        if (raw.Length == 0)
        {
            return null;
        }
        string id = game + ":" + raw.ToLowerInvariant();
        if (!seenIds.Add(id))
        {
            return null;
        }
        FileInfo info;
        try
        {
            info = new FileInfo(full);
            if (!info.Exists)
            {
                return null;
            }
        }
        catch
        {
            return null;
        }
        var isBsp = extension == ".bsp";
        var map = Core.NewMap(id);
        map.RawId = raw;
        map.Game = game;
        map.Title = raw;
        map.MapName = !string.IsNullOrEmpty(vpkPrimary) ? vpkPrimary : raw;
        map.MapSrc = !string.IsNullOrEmpty(vpkPrimary) ? "vpk" : "filename";
        map.Mode = Core.ModeOf(map.MapName, raw);
        map.LocalKind = isBsp ? (builtin ? "core-bsp" : "bsp-file") : (builtin ? "core-vpk" : "vpk-file");
        map.LocalPath = full;
        map.Builtin = builtin;
        map.Installed = true;
        map.HasVpk = true;
        map.InfoBacked = true;
        map.InfoVersion = 1;
        map.LocalSize = info.Length;
        map.VpkSize = extension == ".vpk" ? info.Length : 0;
        try
        {
            map.LocalTs = new DateTimeOffset(info.LastWriteTimeUtc, TimeSpan.Zero).ToUnixTimeSeconds();
        }
        catch
        {
            map.LocalTs = null;
        }
        map.LocalSrc = "file mtime";
        map.DownloadSource = builtin ? "game" : "local";
        map.VpkName = extension == ".vpk" ? Path.GetFileName(full) : "";
        if (vpkNames is { Count: > 0 }) map.MapNames.AddRange(vpkNames); else map.MapNames.Add(raw);
        ApplySavedInfo(map, metaBase, issues);
        Core.RecomputeMode(map);
        result.Maps.Add(map);
        return map;
    }

    /// <summary>Находит установленную игру, которой принадлежит локальный файл карты.</summary>
    public static GameMapFolder? FindInstall(MapInfo map, IEnumerable<GameMapFolder> installs)
    {
        if (string.IsNullOrWhiteSpace(map.LocalPath))
        {
            return null;
        }
        try
        {
            var full = PathStandard.NormalizeExisting(map.LocalPath);
            foreach (var install in installs)
            {
                if (install.Game != map.Game)
                {
                    continue;
                }
                foreach (var prefix in OwnedPrefixes(install))
                {
                    if (IsInsideDirectory(prefix, full))
                    {
                        return install;
                    }
                }
            }
        }
        catch
        {
            // Некорректный путь считается отсутствующим.
        }
        return null;
    }

    public static GameMapFolder? FindGameFolder(string game, IEnumerable<GameMapFolder> installs)
        => installs.FirstOrDefault(install => install.Game == game && Directory.Exists(install.MapsDir));

    public static string SafeFileKey(string id)
        => new((id ?? "").Select(ch => char.IsLetterOrDigit(ch) || ch is '_' or '-' or '.' ? ch : '_').ToArray());

    /// <summary>
    /// Связанные файлы личной карты: сам файл, одноимённые sidecar-файлы Source 1 и части VPK.
    /// Используется для установки в игру и удаления только личных карт.
    /// </summary>
    public static List<string> RelatedFiles(string? mainPath)
    {
        var result = new List<string>();
        if (string.IsNullOrWhiteSpace(mainPath) || !File.Exists(mainPath))
        {
            return result;
        }
        string full;
        try
        {
            full = PathStandard.NormalizeExisting(mainPath);
        }
        catch
        {
            return result;
        }
        string directory = Path.GetDirectoryName(full) ?? "";
        string stem = Path.GetFileNameWithoutExtension(full);
        string extension = Path.GetExtension(full).ToLowerInvariant();
        result.Add(full);
        if (directory.Length == 0)
        {
            return result;
        }
        if (extension == ".vpk")
        {
            string partPattern = "^" + Regex.Escape(stem) + @"_\d{3}\.vpk$";
            try
            {
                foreach (var file in Directory.EnumerateFiles(directory, "*.vpk", SearchOption.TopDirectoryOnly)
                             .OrderBy(path => path, StringComparer.OrdinalIgnoreCase))
                {
                    if (Regex.IsMatch(Path.GetFileName(file), partPattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant) &&
                        !string.Equals(Path.GetFileName(file), Path.GetFileName(full), StringComparison.OrdinalIgnoreCase))
                    {
                        result.Add(PathStandard.NormalizeExisting(file));
                    }
                }
            }
            catch (Exception)
            {
                // Список частей недоступен - остаётся основной файл.
            }
        }
        if (extension == ".bsp")
        {
            foreach (var sidecar in SidecarExtensions)
            {
                string candidate = Path.Combine(directory, stem + sidecar);
                try
                {
                    if (File.Exists(candidate))
                    {
                        result.Add(PathStandard.NormalizeExisting(candidate));
                    }
                }
                catch (Exception)
                {
                    // Некорректный путь sidecar пропускается.
                }
            }
        }
        return result;
    }

    /// <summary>
    /// Команда запуска локальной карты: все три игры только через steam.exe -applaunch по своему
    /// App ID с обязательным -insecure до +map. CSS - 240, CS:GO - 4465480, CS2 - 730.
    /// Прямой запуск hl2.exe/csgo.exe запрещён и здесь невозможен.
    /// </summary>
    public static List<string> BuildLaunchCommand(GameMapFolder install, string game, string? steamExe, string? mapName)
    {
        var name = (mapName ?? "").Trim();
        if (!Core.IsValidMapName(name))
        {
            throw new ArgumentException("invalid internal map name");
        }
        var exe = (steamExe ?? "").Trim();
        if (exe.Length == 0)
        {
            throw new ArgumentException("steam.exe was not found");
        }
        List<string> command;
        switch (game)
        {
            case MapGames.Css:
                command = new List<string> { exe, "-applaunch", MapGames.AppId(game), "-insecure", "-console", "+map", name };
                break;
            case MapGames.Csgo:
                command = new List<string> { exe, "-applaunch", MapGames.AppId(game), "-insecure", "-console", "+map", name };
                break;
            case MapGames.Cs2:
                command = new List<string> { exe, "-applaunch", MapGames.AppId(game), "-insecure", "+map", name };
                break;
            default:
                throw new ArgumentException("unsupported game");
        }
        // Без -insecure до +map команда не принимается: приложение отказывает в запуске.
        LaunchGuard.ValidateInsecureCommand(game, command);
        _ = install;
        return command;
    }
}
