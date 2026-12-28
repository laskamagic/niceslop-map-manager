# NiceSlop: map manager - контракт backend (`NiceSlop.Core`)

Весь backend лежит в `Core/*.cs`, namespace `NiceSlop.Core`, использует только BCL
(`System.Text.Json`, `System.Net.Http`, `System.IO.Compression`, `Microsoft.Win32.Registry`,
`System.Drawing.Rectangle`). Зависимостей от WinForms нет. Все I/O-методы можно звать из
`Task.Run`; методы `*Async` - настоящие асинхронные. Комментарии в коде - только на русском.

Подключение в UI: `using NiceSlop.Core;`.
Статический класс ядра называется `Core` (как старый модуль `core.py`): `Core.NewMap(...)`,
`Core.StatusOf(...)`.

**Важно про имя `Core`.** В файлах пространства имён `NiceSlop.UI` (и `NiceSlop`)
простое имя `Core` означает пространство имён `NiceSlop.Core`, а не статический класс.
Поэтому в каждом файле, где пишется `Core.X`, нужен псевдоним:

```csharp
using Core = NiceSlop.Core.Core;
```

Он уже стоит в `Program.cs` и всех UI-файлах, использующих `Core.*`; новые файлы с `Core.*`
должны его повторять. Альтернатива без псевдонима - полное имя `NiceSlop.Core.Core.X`.
`AppInfo` доступен и как верхнеуровневый `NiceSlop.Core.AppInfo`, и как вложенный
`Core.AppInfo` (одни и те же константы), поэтому запись `Core.AppInfo.AppName` работает
как с псевдонимом, так и без него.

Типы-исключения названы как в старом коде: `CatalogError`, `CollectionError`, `RateLimitError`,
`SteamCMDError`, `GroupError`; все наследуют `Exception`. У `GroupError` есть `Code` (и `Message`
равен коду), у `RateLimitError` - `Seconds`, у `CollectionError`/`CatalogError`/`SteamCMDError`
`Message` - код/текст ошибки.

---

## 1. `Version.cs` - `AppInfo`

```csharp
public static class AppInfo
{
    public const string AppName = "NiceSlop: map manager";
    public const string Version = "v1.0";
    public const string UserAgent = "NiceSlop: map manager/v1.0";
    public const string DisplayTitle = "NiceSlop: map manager v1.0";
    public const string DataFolderName = "NiceSlop";
    public const string HomeEnvVar = "NICESLOP_HOME";
}
```

Те же шесть констант продублированы во вложенном `Core.AppInfo` (для записи `Core.AppInfo.*`
через псевдоним). Других отличий у вложенного класса нет.

## 2. `Models.cs`

Все JSON-имена - snake_case через `[JsonPropertyName]` и совпадают со старым `maps.json`.
Коллекции и строки никогда не бывают `null` после загрузки.

### `MapInfo` (все поля `new_map` + META_KEYS + локальные поля)

```csharp
public sealed class MapInfo
{
    public string Id { get; set; }                 // "id"
    public string Title { get; set; }              // "title" (по умолчанию "ID <pid>")
    public string PreviewUrl { get; set; }         // "preview_url"
    public long? WsUpdated { get; set; }           // "ws_updated"
    public long? WsCreated { get; set; }           // "ws_created"
    public long WsSize { get; set; }               // "ws_size"
    public string Creator { get; set; }            // "creator" (SteamID автора)
    public string Author { get; set; }             // "author"
    public List<string> Coauthors { get; set; }    // "coauthors"
    public string Mode { get; set; }               // "mode": ALL/ZE/ZM/MG/OTHER (у карты не ALL)
    public string Tags { get; set; }               // "tags" (строка через пробел)
    public string MapName { get; set; }            // "map_name" - основная играбельная карта
    public string MapSrc { get; set; }             // "map_src": "" | "vpk" | "filename"
    public string VpkName { get; set; }            // "vpk_name"
    public List<string> MapNames { get; set; }     // "map_names"
    public List<string> Skyboxes { get; set; }     // "skyboxes"
    public List<string> Prefabs { get; set; }      // "prefabs"
    public long FetchedAt { get; set; }            // "fetched_at" (unix-секунды, 0 = не запрашивалось)
    public string Problem { get; set; }            // "problem"
    public bool Favorite { get; set; }             // "favorite"
    // локальное состояние (в maps.json НЕ пишется; живёт в local_scan.json)
    public bool Installed { get; set; }            // "installed"
    public bool HasVpk { get; set; }               // "has_vpk"
    public long? LocalTs { get; set; }             // "local_ts"
    public string LocalSrc { get; set; }           // "local_src"
    public long LocalSize { get; set; }            // "local_size"
    public long VpkSize { get; set; }              // "vpk_size"
    public long? DlWsTs { get; set; }              // "dl_ws_ts"
    public string DownloadSource { get; set; }     // "download_source"
    public List<string> VpkSkipped { get; set; }   // "vpk_skipped"
    [JsonIgnore] public CloudEntry? Cloud { get; set; } // в maps.json не пишется; берётся из cloud.json
}
```

### `CloudEntry`

```csharp
public sealed class CloudEntry
{
    public string Source { get; set; }       // "source": "yandex" | "web" | "steam"
    public string Path { get; set; }         // "path" (путь на Яндекс.Диске; у web/steam "")
    public string Url { get; set; }          // "url": ссылка на zip / ссылка на коллекцию
    public string Name { get; set; }         // "name": имя архива / название карты
    public long Size { get; set; }           // "size"
    public long? Modified { get; set; }      // "modified"
    public string? Title { get; set; }       // "title"
    public string? MapName { get; set; }     // "map_name"
    public string? Author { get; set; }      // "author"
    public string? Tags { get; set; }        // "tags"
    public string? PreviewUrl { get; set; }  // "preview_url"
    public string? Mode { get; set; }        // "mode": ZE/ZM/MG/OTHER
    public List<string>? Coauthors { get; set; } // "coauthors"
    public long? WsSize { get; set; }        // "ws_size"
    public long? WsUpdated { get; set; }     // "ws_updated"
    public long? WsCreated { get; set; }     // "ws_created"
    public string? Creator { get; set; }     // "creator"
    public long? FetchedAt { get; set; }     // "fetched_at"
}
```
Необязательные (`?`) поля при записи в `cloud.json` опускаются, если `null`.

### `LocalRecord` (результат `InspectFolder`)

```csharp
public sealed class LocalRecord
{
    public string Pid { get; set; }
    public string Sig { get; set; }
    public long Size { get; set; }
    public long VpkSize { get; set; }
    public string MapName { get; set; }
    public string MapSrc { get; set; }
    public List<string> MapNames { get; set; }
    public List<string> Skyboxes { get; set; }
    public List<string> Prefabs { get; set; }
    public string VpkName { get; set; }
    public bool HasVpk { get; set; }
    public long? LocalTs { get; set; }
    public string LocalSrc { get; set; }
    public long? DlWsTs { get; set; }
    public string DownloadSource { get; set; }
    public int ScanVersion { get; set; }
    public List<string> VpkSkipped { get; set; }
    [JsonIgnore] public bool Reused { get; set; } // только для UI; в local_scan.json не пишется
}
```
JSON-имена: `pid, sig, size, vpk_size, map_name, map_src, map_names, skyboxes, prefabs,
vpk_name, has_vpk, local_ts, local_src, dl_ws_ts, download_source, scan_version, vpk_skipped`.

### `PersonEntry` (значение `people[pid]` в `authors.json`)

```csharp
public sealed class PersonEntry
{
    public string Author { get; set; }       // "author"
    public List<string> Co { get; set; }     // "co"
    public long Ts { get; set; }             // "ts" (unix-секунды)
    public bool Manual { get; set; }         // "manual" (true пишется, false опускается)
}
```
`profiles` - `Dictionary<string, string>` (SteamID автора → ник).

### `AppState`, `StateSnapshot`

```csharp
public sealed class AppState
{
    public AppConfig Config { get; set; }                        // не null
    public Dictionary<string, MapInfo> Maps { get; set; }        // не null
    public Dictionary<string, PersonEntry> People { get; set; }  // не null
    public Dictionary<string, string> Profiles { get; set; }     // не null
    public Dictionary<string, CloudEntry> Cloud { get; set; }    // не null; у maps[*].Cloud тот же объект
    public Dictionary<string, LocalRecord> LocalCache { get; set; } // не null
    public string LocalRoot { get; set; }                        // "" или нормализованный workshop_path
    public StateSnapshot ToSnapshot();
}

public sealed class StateSnapshot
{
    public AppConfig? Config { get; set; }
    public Dictionary<string, MapInfo>? Maps { get; set; }
    public Dictionary<string, PersonEntry>? People { get; set; }
    public Dictionary<string, string>? Profiles { get; set; }
    public Dictionary<string, CloudEntry>? Cloud { get; set; }
    public Dictionary<string, LocalRecord>? LocalCache { get; set; }
    public string LocalRoot { get; set; } = "";
}
```
`null`-словари в snapshot при сохранении трактуются как пустые (`Config == null` - settings.json
не перезаписывается). `SaveSnapshot` пишет только META_KEYS карт; `Cloud` и локальные поля - в
отдельные файлы.

---

## 3. `Config.cs` - `AppConfig`, `ConfigDocument`

```csharp
public sealed class AppConfig
{
    public const int ConfigVersion = 2;
    public string WorkshopPath { get; set; } = "";        // "workshop_path"
    public string YandexUrl { get; set; } = "";           // "yandex_url"
    public string CollectionUrl { get; set; } = "";       // "collection_url"
public string SourceMode { get; set; } = "yandex";    // устаревшее поле для совместимости: в v1.1.6 источник больше не выбирают, все поля работают независимо
    public string WebCatalogUrl { get; set; } = "";       // "web_catalog_url"
    public string Language { get; set; } = "ru";          // "language"
    public string ModeFilter { get; set; } = "ALL";       // "mode_filter": ALL|ZE|ZM|MG|OTHER
    public string ViewMode { get; set; } = "list";        // "view_mode": list|grid
    public bool AllowSteamApi { get; set; } = true;       // "allow_steam_api"
    public bool FetchAuthorsFromPages { get; set; } = false; // "fetch_authors_from_pages"
    public double SteamPageGapSeconds { get; set; } = 4.0;   // "steam_page_gap_seconds"
    public double SteamApiGapSeconds { get; set; } = 0.7;    // "steam_api_gap_seconds"
    public double PreviewGapSeconds { get; set; } = 0.5;     // "preview_gap_seconds"
    public double SizeMatchPercent { get; set; } = 0.5;      // "size_match_percent"
    public long SizeMatchMinBytes { get; set; } = 1048576;   // "size_match_min_bytes"
    public List<GroupModel> CustomGroups { get; set; } = new(); // "custom_groups"
    public Dictionary<string, int[]> WindowPositions { get; set; } = new(); // "window_positions": settings/log/help/map -> [x,y]

    public static AppConfig CreateDefault();
    public AppConfig Clone();

    // Принимает и плоский старый документ, и секционный (general/paths/sources/steam/groups/windows);
    // алиасы lang, allow_foreign, load_authors; windows.positions. Битые значения заменяются дефолтами.
    public static AppConfig FromJson(JsonNode? raw);
    public static AppConfig FromJson(JsonElement raw);
    public static AppConfig Normalize(AppConfig config);          // приводит копию к допустимым значениям
    public JsonObject ToDocument(string? language = null);        // читаемый секционный документ settings.json
}

public static class ConfigDocument
{
    // Секции в порядке: general, paths, sources, steam, groups, windows (+ config_version, about, _help).
    public static JsonObject Build(AppConfig cfg, string? language = null);
    public static AppConfig Normalize(JsonNode? raw);
    public static AppConfig Normalize(JsonElement raw);
    public static IReadOnlyList<string> WindowKinds { get; } // settings, log, help, map
}
```
Правила нормализации как в старом `config.py`: язык - `[a-z]{2,3}([-_][a-z0-9]{2,8})?` (иначе `ru`,
нижний регистр); `mode_filter`/`source_mode`/`view_mode` - только из допустимых наборов; числа
`>= 0`; `window_positions` - только известные виды и `|x|,|y| < 100000`; `custom_groups` через
`Groups.Normalize`. `_help`/`about` - на языке документа (ru/en), для внешнего языка - русский.
`ToDocument(language)` игнорирует `language`, если он не ru/en, и берёт `cfg.Language`, если он
ru/en (как старый `config_document`).

Структура `_help` - как в старом `config_document`: `_help.general` - **объект**
`{ "title": "...", "language": "...", "view_mode": "...", "mode_filter": "..." }` (а не строка);
у остальных секций - `{ "title": "...", <поля секции> }`; у `_help.windows` -
`{ "title": "...", "positions": "..." }` (ключ `positions`, не `window_positions`).
`about` - строка с пояснением и путём `%LOCALAPPDATA%\NiceSlop`.

---

## 4. `Groups.cs` - `GroupModel`, `GroupError`, `Groups`

```csharp
public sealed class GroupModel
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public List<string> Maps { get; set; } = new();
    // JSON: "id", "name", "maps"
}

public sealed class GroupError : Exception
{
    public string Code { get; } // "empty" | "too_long" | "duplicate" | "missing"
}

public static class Groups
{
    public const int MaxNameLength = 40;
    public const string ErrorEmpty = "empty";
    public const string ErrorTooLong = "too_long";
    public const string ErrorDuplicate = "duplicate";
    public const string ErrorMissing = "missing";

    public static List<GroupModel> Normalize(JsonNode? raw);          // мусор отбрасывается, id/имена/карты чистятся
    public static GroupModel? Find(List<GroupModel> groups, string? groupId);
    public static string GroupName(List<GroupModel> groups, string? groupId); // "" если нет
    public static GroupModel Create(List<GroupModel> groups, string? name, string? groupId = null); // бросает GroupError
    public static GroupModel Rename(List<GroupModel> groups, string? groupId, string? name);        // бросает GroupError
    public static GroupModel? Delete(List<GroupModel> groups, string? groupId);                    // вернуть удалённую или null
    public static List<string> GroupsForMap(List<GroupModel> groups, string? pid);
    public static HashSet<string> GroupMapIds(List<GroupModel> groups, string? groupId);
    // Точное членство карты в выбранных группах; возвращает имена групп, где карта теперь есть, в порядке групп.
    public static List<string> SetMapGroups(List<GroupModel> groups, string? pid, IEnumerable<string>? selectedIds);
    public static List<string> SetMapGroups(List<GroupModel> groups, string? pid, string? selectedId);
}
```
Дубликат имени - без учёта регистра (`ToLowerInvariant`), своё имя при `Rename` не считается
дубликатом. `Create` с явным `groupId` - `empty`/`duplicate`. Пустой `maps` не бывает `null`.

---

## 5. `Catalog.cs` - `CatalogError`, `Catalog`

```csharp
public sealed class CatalogError : Exception { public CatalogError(string message); }

public static class Catalog
{
    public const long MaxCatalogBytes = 8 * 1024 * 1024;
    // JSON: список, {maps:[...]}, {items:[...]}, {maps:{...}}, компактный {id:url};
    // TXT: "<id> <url>" (разделитель пробел/|/,/;/таб) или URL-only, Markdown-пунктуация;
    // HTML: href="...<id>....zip" (относительные ссылки разрешаются от baseUrl).
    // Бросает CatalogError с текстами: "catalog is empty", "catalog is too large",
    // "invalid JSON catalog: ...", "no maps found in catalog".
    public static Dictionary<string, CloudEntry> ParseWebCatalog(string? text, string baseUrl = "");
}
```
`source = "web"`, `path = "/" + имя файла из URL`, `url` - абсолютный http(s), `size` из
`size`/`bytes`, `modified` из `modified`/`updated`/`time_updated`/`timestamp` (число, мс → сек,
ISO-строка), метаданные `title,map_name,author,tags,preview_url,mode,coauthors`; `mode` только
ZE/ZM/MG/OTHER; `preview_url` - только http(s). При дубле ID побеждает запись с большим `modified`.
ID - `^\d{6,}$`.

---

## 6. `Network.cs`

```csharp
public static class Networking
{
    public static HttpClient CreateHttpClient(); // UA "NiceSlop: map manager/v1.0", Accept-Language, Timeout 180 c
    public static HttpClient Shared { get; }     // общий клиент; НЕ dispose-ить
}

public sealed class RateLimitError : Exception { public int Seconds { get; } }   // Message = "RATELIMIT:<sec>"
public sealed class CollectionError : Exception { public CollectionError(string code); } // Message = код

public static class SteamRef
{
    // Числовой ID или публичная ссылка steamcommunity.com/.../filedetails?id=...; иначе CollectionError("invalid_link").
    public static string ParseCollectionRef(string? value);
}

public sealed class SteamGate
{
    public SteamGate(double pageGap = 4.0, double apiGap = 0.7, double imageGap = 0.5);
    public double PageGap { get; set; }
    public double ApiGap { get; set; }
    public double ImageGap { get; set; }
    public int PauseLeft();          // секунд до конца паузы
    public int Trip();               // экспоненциальная пауза 300/600/1200 c (шаг max 3), вернуть секунды
    public void Ok();                // сброс шага паузы
    public void Wait(string kind = "community"); // блокирующий: выждать паузу + gap + джиттер 50-300 мс
    public Task WaitAsync(string kind = "community", CancellationToken cancellationToken = default);
}
```
`kind`: `"community"` (страницы), `"api"` (Steam API), `"img"` (превью); неизвестный = page gap.
`Wait` можно звать из фонового потока; `WaitAsync` - из async-кода.

```csharp
public sealed class SteamPerson { public string SteamId { get; set; } public string Name { get; set; } } // ctor(string,string)

public sealed class SteamAPI
{
    // detailsUrl/collectionUrl - необязательные адреса методов для тестов; по умолчанию официальные
    // api.steampowered.com. UI вызывает конструктор с двумя аргументами.
    public SteamAPI(HttpClient session, SteamGate gate, string? detailsUrl = null, string? collectionUrl = null);

    // POST GetPublishedFileDetails порциями по 50; пауза gate "api". Возвращает {publishedfileid: item},
    // где item - клон JSON-объекта опубликованного файла. Поля: title, preview_url, time_updated,
    // time_created, file_size, creator, tags ([{tag}]), consumer_app_id, result, publishedfileid.
    // result/time_* бывают и числом, и строкой. RateLimitError при 429/403/тексте лимита;
    // Seconds после Trip() обычно 299/599/1199 из-за приведения к int (как в старом коде), Message = "RATELIMIT:<Seconds>".
    // HttpRequestException при сетевой/HTTP-ошибке; JsonException при битом JSON.
    public Task<Dictionary<string, JsonElement>> DetailsAsync(IEnumerable<string> ids, CancellationToken cancellationToken = default);

    // GetCollectionDetails (collectioncount=1, publishedfileids[0]=id); вернуть ID дочерних элементов.
    // Пустая коллекция -> пустой список. CollectionError("invalid_link"|"api"|"unavailable");
    // RateLimitError; HttpRequestException.
    public Task<List<string>> CollectionAsync(string collectionId, CancellationToken cancellationToken = default);

    // Ник из steamcommunity.com/profiles/<id>?xml=1. Сетевая ошибка/таймаут -> "". RateLimitError пробрасывается.
    public Task<string> ProfileNameAsync(string steamId, CancellationToken cancellationToken = default);

    // Авторы со страницы карты (data-miniprofile, friendBlockContent, ...). Сетевая ошибка -> пустой список;
    // RateLimitError пробрасывается. Порядок - как на странице, дубликаты по steam_id (или lower(name)) убраны.
    public Task<List<SteamPerson>> PeopleAsync(string pid, CancellationToken cancellationToken = default);
}

public sealed class YandexItem
{
    public string Name { get; set; }     // "name"
    public string Path { get; set; }     // "path"
    public string Type { get; set; }     // "type": "dir" | "file"
    public long Size { get; set; }       // "size"
    public string? Modified { get; set; }// "modified" (ISO-строка; для cloud entry: Core.IsoTs)
    public JsonElement Raw { get; set; } // исходный JSON-элемент (любые доп. поля)
}

public sealed class Yandex
{
    // url - публичная ссылка на папку; apiUrl - необязательный адрес API для тестов (по умолчанию официальный).
    public Yandex(HttpClient session, string url, string? apiUrl = null);
    // Рекурсии нет: UI сам обходит dir (в старой версии глубина < 2). Пауза 0.15 c между страницами.
    // Ретраи 4 попытки (сеть: 1,2,3 c; HTTP 429/500/502/503/504: 1.5,3,4.5 c).
    // 403/404 -> InvalidOperationException с русско-английским текстом; исчерпание -> InvalidOperationException
    // "Yandex.Disk unavailable (...)"; прочие HTTP -> HttpRequestException.
    public Task<List<YandexItem>> ListDirAsync(string path = "/", CancellationToken cancellationToken = default);
    // Ссылка на скачивание файла (href); нет href -> InvalidOperationException("no download href").
    public Task<string> HrefAsync(string path, CancellationToken cancellationToken = default);
}

public sealed class SteamSkipped { public string Pid { get; set; } public string Code { get; set; } public string Detail { get; set; } }
public sealed class SteamCollectionResult
{
    public string CollectionId { get; set; }
    public Dictionary<string, CloudEntry> Entries { get; set; }
    public List<SteamSkipped> Skipped { get; set; }
}

public static class Network
{
    // Коллекция -> только доступные CS2-карты (consumer_app_id == 730). Skipped.Code: missing/unavailable/not_cs2.
    // Записи: source="steam", name=title=title, size=modified/ws_*, url=ссылка на коллекцию, preview_url,
    // creator, tags, fetched_at. Ошибки: CollectionError("invalid_link"|"empty"|"network"|"api"|"unavailable"),
    // RateLimitError.
    // detailsUrl/collectionUrl - необязательные адреса Steam API для тестов; UI вызывает с тремя аргументами.
    public static Task<SteamCollectionResult> FetchSteamCollectionAsync(HttpClient session, SteamGate gate, string? value, CancellationToken cancellationToken = default,
        string? detailsUrl = null, string? collectionUrl = null);

    // Скачать каталог (3 попытки; 429/5xx; 401/403/404 -> CatalogError("catalog is not public (HTTP N)"));
    // лимит 8 МБ; base_url = итоговый URL ответа. Ошибки: CatalogError.
    public static Task<Dictionary<string, CloudEntry>> FetchWebCatalogAsync(HttpClient session, string? url, CancellationToken cancellationToken = default);
}
```

### Разбор `details` в UI

`SteamDetail` - удобный разбор одного `JsonElement` из `DetailsAsync` (терпим к строкам/числам):

```csharp
public sealed class SteamDetail
{
    public string Pid { get; set; }
    public int Result { get; set; }
    public string Title { get; set; }
    public string PreviewUrl { get; set; }
    public long? TimeUpdated { get; set; }
    public long? TimeCreated { get; set; }
    public long FileSize { get; set; }
    public string Creator { get; set; }
    public string Tags { get; set; }          // "tag1 tag2"
    public int? ConsumerAppId { get; set; }
    public static SteamDetail Parse(JsonElement item);
    public static string Text(JsonElement item, string name); // значение как строка ("" если нет)
    public static long Long(JsonElement item, string name, long fallback = 0); // число или числовая строка
}
```
Пример: `var d = SteamDetail.Parse(details[pid]); m.Title = d.Title;`.

---

## 7. `Languages.cs`

```csharp
public sealed class LanguageInfo
{
    public string Code { get; set; }
    public string Name { get; set; }
    public JsonObject Strings { get; set; } // плоские строки + вложенные "views"/"modes": { "list": "…", ... }
    public bool Builtin { get; set; }
    public string Source { get; set; }      // "builtin" | имя файла
}

public static class Languages
{
    public static IReadOnlyDictionary<string, string> BuiltinNames { get; } // ru→Russian, en→English
    public static Dictionary<string, LanguageInfo> BuiltinRegistry();      // ru, en (в этом порядке), строки из встроенного ресурса NiceSlop.locales.json
    // Загрузить встроенные + внешние *.json из папки. Возвращает (registry, messages); невалидные файлы пропущены с сообщением.
    // Внешний файл с code ru/en дополняет встроенный (имя, строки, source=имя файла, Builtin остаётся true).
    public static (Dictionary<string, LanguageInfo> Registry, List<string> Messages) LoadLanguages(string languagesDir);
    // Создать папку, readme.txt и _template.json, если их нет. Возвращает имена созданных файлов.
    public static List<string> EnsureLanguageFiles(string languagesDir);

    public static void SetActiveRegistry(Dictionary<string, LanguageInfo>? registry); // null = только встроенные
    public static Dictionary<string, LanguageInfo>? GetActiveRegistry();

    // Цепочка: выбранный язык -> en -> ru -> key. Строки вложенных объектов здесь не возвращаются.
    public static string Lookup(string? lang, string key);
    // Перевод + подстановка {name}. Аргументы: params (string Key, object? Value)[] либо словарь.
    // Отсутствующие плейсхолдеры остаются как есть; лишние аргументы игнорируются; инвариантная культура.
    public static string Tr(string? lang, string key);
    public static string Tr(string? lang, string key, params (string Key, object? Value)[] args);
    public static string Tr(string? lang, string key, IReadOnlyDictionary<string, object?>? args);
    // Замена {token} в произвольном шаблоне; отсутствующие токены не трогаются.
    public static string Format(string template, IReadOnlyDictionary<string, object?>? values);
    public static string ModeLabel(string? lang, string key); // views/modes["modes"][key], fallback key
}
```
Пример: `Languages.Tr(lang, "log_download_done", ("name", title), ("n", 3))`.
Тексты ошибок валидации файлов - дословно из старого `languages.py` (русские). readme.txt и
`_template.json` - с новым брендом; шаблон строится из английской таблицы:
`{"code":"xx","name":"Your language","strings":{...}}`.

---

## 8. `LogBook.cs`

```csharp
public static class LogBook
{
    public static string LogPath(RuntimePaths paths, DateTime? when = null); // <logs>/niceslop_YYYY-MM-DD.log (локальная дата)
    // Дописать строку; если файл уже > limitBytes (2 МБ), старый переименовать в niceslop_<date>.old_HHmmss[_N].log
    // и начать новый. UTF-8 без BOM, "\n". Любые ошибки I/O проглатываются.
    public static void AppendLine(string path, string line, long limitBytes = 2 * 1024 * 1024);
    // Старые логи + датированные, от старых к новым. Учитываются <base>/niceslop_legacy.log,
    // <logs>/niceslop_legacy.log и <logs>/niceslop_*.log (по mtime, затем имя).
    public static List<string> HistoryFiles(RuntimePaths paths);
    // Хвост истории: читает с конца, не более maxBytes (262144) суммарно и последние maxLines (3500) строк.
    public static List<string> LoadHistory(RuntimePaths paths, int maxBytes = 262144, int maxLines = 3500);
}
```
`LoadHistory` повторяет старую склейку файлов через `"\n"`: так как файлы журнала заканчиваются
переводом строки, между содержимым соседних файлов в результате может быть пустая строка-разделитель.
`maxLines <= 0` даёт пустой список; отсутствие журналов - пустой список.

---

## 9. `DownloadQueue.cs`

```csharp
public static class DownloadStatus
{
    public const string Waiting = "waiting";
    public const string Downloading = "downloading";
    public const string Done = "done";
    public const string Error = "error";
    public const string Cancelled = "cancelled";
    public static IReadOnlySet<string> Terminal { get; } // done, error, cancelled
    public static IReadOnlySet<string> Pending { get; }  // waiting, downloading
}

public sealed class DownloadEntry
{
    public int Qid { get; set; }
    public string Pid { get; set; }
    public string Title { get; set; }
    public string Source { get; set; }
    public string Kind { get; set; }        // "download" | "steam_update" | ...
    public string Status { get; set; }
    public string Message { get; set; }
    public double Done { get; set; }
    public double Total { get; set; }
    public double Speed { get; set; }
    public bool CancelRequested { get; set; }
    public double CreatedAt { get; set; }   // unix-секунды (double), как time.time()
    public double? StartedAt { get; set; }
    public double? FinishedAt { get; set; }
    public CancellationTokenSource CancelSource { get; set; } // worker: CancelSource.Token; не dispose-ить
}

public sealed class DownloadCounts
{
    public int Waiting { get; set; }
    public int Downloading { get; set; }
    public int Done { get; set; }
    public int Error { get; set; }
    public int Cancelled { get; set; }
    public int Total { get; set; }
    public int this[string status] { get; } // неизвестный статус -> 0
}

public sealed class DownloadQueue
{
    public DownloadEntry? Add(string? pid, string title = "", string source = "", string kind = "download"); // null при пустом pid/уже pending
    public List<DownloadEntry> Entries();        // снимок списка живых объектов, старые первыми
    public DownloadEntry? Get(int qid);          // живой объект или null
    public bool HasPending(string? pid);
    public List<string> PendingIds();
    public List<DownloadEntry> Waiting();
    public List<DownloadEntry> Active();         // status == downloading
    public DownloadCounts Counts();
    public DownloadEntry? MarkDownloading(int qid);   // только waiting -> downloading + started_at
    public DownloadEntry? UpdateProgress(int qid, double done = 0, double total = 0, double speed = 0); // терминальные не трогает
    public DownloadEntry? MarkDone(int qid, string message = "");      // не перезаписывает терминальные
    public DownloadEntry? MarkError(int qid, string message);          // не перезаписывает терминальные
    public DownloadEntry? MarkCancelled(int qid, string message = ""); // done/error не перезаписывает; waiting/downloading -> cancelled
    // "" (нет), "removed" (терминальная удалена), "cancelled" (waiting -> cancelled сразу), "requested" (downloading: CancelRequested + CancelSource.Cancel)
    public string Cancel(int qid);
    public List<string> CancelAll();  // только waiting/downloading; "cancelled" / "requested" в порядке очереди
    public bool Remove(int qid);
    public int ClearFinished();
    public int Count { get; }
    public void Clear();              // удалить всё (в старом коде прямого аналога нет; удобно при закрытии)
}
```
Все члены потокобезопасны (`lock`); возвращаемые объекты - живые, UI читает их поля после событий
воркера. `Add` при уже pending том же pid возвращает `null`; после завершения старых записей
можно добавить новую.

---

## 10. `Core.cs`

```csharp
public static class Core
{
    public static readonly string[] Modes;        // ALL, ZE, ZM, MG, OTHER
    public static readonly IReadOnlyDictionary<string, int> ModeOrder;
    public static readonly string[] MetaKeys;     // title, preview_url, ws_updated, ws_created, ws_size, creator, author,
                                                  // coauthors, mode, tags, map_name, map_src, vpk_name, map_names,
                                                  // skyboxes, prefabs, fetched_at, problem, favorite
    public static readonly string[] LocalKeys;    // pid, sig, size, vpk_size, map_name, map_src, map_names, skyboxes,
                                                  // prefabs, vpk_name, has_vpk, local_ts, local_src, dl_ws_ts,
                                                  // download_source, scan_version, vpk_skipped
    public const uint VpkSig = 0x55AA1234;        // + VpkEmbedFirst=0x7FFF, VpkEmbedLast=0xFFFFFFFF, VpkCap=6*1024*1024
    public const int ScanVersion = 5;
    public const string MapInfoName = "niceslop_info.json"; // новый маркер (старые маркеры не читаются)

    public static MapInfo NewMap(string pid);
    // Копия локальной записи только с полями LOCAL_KEYS (без Reused; списки копируются).
    public static LocalRecord LocalRecordOnly(LocalRecord record);

    // ---- форматирование и статусы ----
    public static string Human(object? value);                 // 0 -> "0 B", 1024 -> "1.0 KB", null/мусор -> "?"
    public static string Fdate(object? ts, string missing = "-"); // unix-секунды -> "dd.MM.yyyy" (локально); 0/пусто -> missing
    public static long? IsoTs(object? value);                  // ISO-строка -> unix-секунды; иначе null
    public static string ModeOf(params string?[] names);       // префикс ze_/zm_/mg_ или слова в тексте; иначе OTHER
    public static void RecomputeMode(MapInfo m);               // map_name -> title+tags -> vpk_name
    public static bool IsUnverified(MapInfo m);                // installed && has_vpk && !fetched_at && !ws_updated
    public static string StatusOf(MapInfo m, double tolPct = 0.5, long tolMin = 1048576); // missing|update|ok|unverified
    public static string SearchHaystack(MapInfo m);
    // Токены поиска - через пробел, AND; numeric ID по возрастанию, нечисловые после (стабильно).
    public static List<MapInfo> FilterAndSort(IEnumerable<MapInfo> maps, string modeFilter, string? query,
                                              bool favoritesOnly = false, IEnumerable<string>? onlyIds = null);
    public static List<MapInfo> FilterAndSort(IDictionary<string, MapInfo> maps, string modeFilter, string? query,
                                              bool favoritesOnly = false, IEnumerable<string>? onlyIds = null);
    // Номера страниц; null = многоточие (как старый page_numbers).
    public static List<int?> PageNumbers(int current, int total);

    // ---- метаданные папки/ACF ----
    public static Dictionary<string, object?> ParseKv(string text); // Valve KeyValues -> вложенные словари
    public static long? KvTime(object? obj);                        // ищет time_* в 1e9..2.5e9; приоритет time_updated...
    public static JsonObject ReadMarker(string folder);             // только чтение старого маркера из папки; {} если нет/битый
    public static (long? Timestamp, string Source) ReadLocalVersion(string folder, IReadOnlyDictionary<string, long> acf, string pid,
                                                                      long? savedVersionTs = null, bool allowLegacyMarker = true);
    // publish_data.txt (JSON/KV/regex) -> маркер (version_ts) -> mtime publish_data.txt -> ACF -> max mtime .vpk.
    public static Dictionary<string, long> LoadAcf(string workshopFolder); // <ws>/../../appworkshop_730.acf -> {pid: timeupdated}
    // WriteArchiveMarker удалён: в папки игр и Workshop метаданные больше не пишутся.
    // Данные бывшего маркера сохраняет Storage.WriteDownloadMarker только в maps\niceslop_info_<id> профиля:
    public static MapInfo WriteDownloadMarker(RuntimePaths paths, string folder, string pid, long versionTs,
        long? wsUpdated, string? mapName, string? sourceUrl, string? downloadSource, string? archiveName,
        long? downloadedAt = null, string? method = null); // ошибка записи - IOException с причиной

    // ---- VPK ----
    // map_name/map_src/vpk_name/map_names/skyboxes/prefabs/vpk_skipped. Полный порт: v1/v2, preload,
    // embedded (0x7FFF/0xFFFFFFFF), внешние части foo_000.vpk, вложенные VPK, vmap_c, bsp-fallback,
    // prefab-контекст (maps/prefabs), skybox-имена, filename-fallback.
    public static VpkScanInfo ScanVpk(string folder);
    public static (List<string> Normal, List<string> Skyboxes, List<string> Fallbacks) VpkBspNames(string vpkPath);
    public static (string Primary, List<string> Names) VpkMapName(string vpkPath);
    // Признак skybox-имени: содержит "skybox" либо оканчивается на _sky, _3dsky, 3dsky (без учёта регистра).
    public static bool IsSkyboxName(string? name);
    public static long FolderSize(string folder);
    public static string FolderSignature(string folder, long? acfTs = null); // sha1 от [acf_ts, [[name,size,mtime_ns],...]]
    // null если папки нет. Переиспользует prior при совпадении sig, scan_version==5 и !force (Reused=true).
    public static LocalRecord? InspectFolder(string folder, string pid, long? acfTs = null, LocalRecord? prior = null, bool force = false,
                                             string? metaBase = null); // metaBase: читать маркер из профиля, старый в папке не трогать
    public static void ApplyLocalRecord(MapInfo m, LocalRecord record);
    public static void ClearLocalState(MapInfo m);

    // ---- Steam / запуск ----
    public static List<string> DedupePaths(IEnumerable<string?> paths); // C:\Steam и C:\Steam\ - один путь; первое написание сохраняется
    public static List<string> DetectDirs();      // реестр + libraryfolders.vdf + сканирование дисков; пути .../workshop/content/730
    public static bool Cs2Running();              // tasklist /FI "IMAGENAME eq cs2.exe" /NH, без запуска игры
    public static bool IsValidMapName(string? name);
    public static string FindSteamExe();          // реестр + переменные окружения; "" если нет
    // ["steam.exe","-applaunch","730","-insecure","+map_workshop",<id>,<name>]
    // ArgumentException("steam.exe was not found" | "invalid workshop id" | "invalid internal map name").
    public static List<string> BuildLaunchCommand(string? steamExe, string? workshopId, string? mapName);

    // ---- ZIP / время ----
    // Безопасная распаковка: отбрасывает "..", абсолютные пути, диски; общий одиночный корень снимается;
    // timestamps сохраняются (DOS-время трактуется как UTC, как в старом коде). Отмена -> OperationCanceledException.
    // Пустой архив / небезопасный путь -> ArgumentException/InvalidDataException (см. примечание ниже).
    public static void SafeExtract(ZipArchive archive, string destination, CancellationToken cancellationToken = default);
    public static void SafeExtract(string archivePath, string destination, CancellationToken cancellationToken = default);
    public static long NowMs();                   // монотонные миллисекунды (Environment.TickCount64)
}

public sealed class VpkScanInfo
{
    public string MapName { get; set; } = "";
    public string MapSrc { get; set; } = "";
    public string VpkName { get; set; } = "";
    public List<string> MapNames { get; set; } = new();
    public List<string> Skyboxes { get; set; } = new();
    public List<string> Prefabs { get; set; } = new();
    public List<string> VpkSkipped { get; set; } = new();
}
```
Примечание по `SafeExtract`: пустой архив и опасный путь бросают `ArgumentException` (в старом
Python - `ValueError`); битый zip при вызове по пути - `InvalidDataException`. UI должен ловить
`Exception`, как и раньше.

---

## 11. `SteamCmd.cs`

```csharp
public sealed class SteamCMDError : Exception { public SteamCMDError(string message); }

public static class SteamCmd
{
    public static readonly string[] Urls; // media.steampowered.com/client/installer/steamcmd.zip,
                                          // steamcdn-a.akamaihd.net/client/installer/steamcmd.zip

    // Скачать/распаковать официальный steamcmd.zip в <toolsDir>/steamcmd (2 попытки по обоим URL),
    // вернуть путь к steamcmd.exe. log получает "SteamCMD: downloading from Valve…", "SteamCMD: download N%",
    // "SteamCMD: ready". Отмена -> OperationCanceledException, временные файлы удаляются.
    // Ошибка -> SteamCMDError("SteamCMD download failed: ...").
    public static Task<string> EnsureSteamCmdAsync(string toolsDir, Action<string>? log = null, CancellationToken cancel = default,
                                                   string? url = null, HttpClient? session = null);
    public static string EnsureSteamCmd(string toolsDir, Action<string>? log = null, CancellationToken cancel = default,
                                        string? url = null, HttpClient? session = null); // блокирующая обёртка

    // Анонимный SteamCMD: +force_install_dir <installDir> +login anonymous +workshop_download_item 730 <id>... +quit.
    // Без окна; stdout+stderr читаются построчно; cancel убивает дерево процессов. log: "SteamCMD: N%",
    // "SteamCMD: downloaded workshop item <id>", "SteamCMD: ERROR! ...". Возвращает найденные ID (в папке
    // <installDir>/steamapps/workshop/content/730/<pid> есть *.vpk) и строки ошибок. Отмена -> OperationCanceledException.
    public static Task<(HashSet<string> FoundIds, List<string> Errors)> DownloadWorkshopItemsAsync(
        string steamCmdPath, string installDir, IEnumerable<string> ids, Action<string>? log = null, CancellationToken cancel = default);
    public static (HashSet<string> FoundIds, List<string> Errors) DownloadWorkshopItems(
        string steamCmdPath, string installDir, IEnumerable<string> ids, Action<string>? log = null, CancellationToken cancel = default);

    // Атомарно заменить <destinationDir>/<pid> скачанным из <installDir>/steamapps/workshop/content/730/<pid>:
    // копия в .tmp_<pid> без служебных файлов, затем <pid> -> <pid>.old -> замена -> installed(final) ->
    // удаление backup; при сбое или исключении installed новая папка удаляется, backup возвращается.
    // Метаданные в профиль сохраняет callback installed через Storage.WriteDownloadMarker.
    // SteamCMDError("Steam did not return map files for <pid>").
    public static string InstallWorkshopItem(string installDir, string pid, string destinationDir, Action<string>? installed = null);
    public static bool InstalledMapReady(string destinationDir, string pid); // есть непустой *.vpk в <destinationDir>/<pid>
    // pid == null: удалить весь <installRoot>; иначе только .../content/730/<pid> и пустые служебные папки.
    // Ошибки не бросает, пишет в log и возвращает false.
    public static bool CleanupWorkshopTemp(string installRoot, string? pid = null, Action<string>? log = null);
}
```

---

## 12. `Storage.cs`

```csharp
public sealed class RuntimePaths
{
    public string Base { get; }            // %LOCALAPPDATA%\NiceSlop (или override)
    public string Config { get; }          // Base/settings.json
    public string Cache { get; }           // Base/cache
    public string CacheImages { get; }     // Base/cache/images
    public string CacheMaps { get; }       // Base/cache/maps.json
    public string CacheAuthors { get; }    // Base/cache/authors.json
    public string CacheCloud { get; }      // Base/cache/cloud.json
    public string CacheLocal { get; }      // Base/cache/local_scan.json
    public string TempDownloads { get; }   // Base/temp_downloads
    public string Tools { get; }           // Base/tools
    public string Logs { get; }            // Base/logs
    public string LegacyConfig { get; }    // Base/config.json (read-only fallback)
    public string Languages { get; }       // Base/languages
    public bool Custom { get; }            // true, если путь задан аргументом/переменной окружения

    // baseOverride (непустой) -> NICESLOP_HOME -> %LOCALAPPDATA%\NiceSlop.
    // Создаёт cache, cache/images, temp_downloads, tools, logs, languages.
    // Устаревшую пустую папку Base/icons удаляет: программа её не использует.
    public static RuntimePaths Discover(string? baseOverride = null);
}

public sealed class DocumentSyncReport
{
    public bool Ok { get; set; }
    public string Target { get; set; }
    public List<string> SourceRoots { get; set; }
    public List<string> Updated { get; set; }
    public List<string> Unchanged { get; set; }
    public List<string> Missing { get; set; }
    public List<string> Failed { get; set; }
    public List<string> Errors { get; set; }
    public List<string> Preserved { get; set; } // пользовательские readme.md/credits.md не перезаписаны
}

public static class Storage
{
    public static readonly string[] DocumentNames; // readme.md, credits.md, license
    public static string ImagePath(RuntimePaths paths, string pid);        // cache/images/<pid>.img
    public static string? ExistingImagePath(RuntimePaths paths, string pid); // images, затем cache/<pid>.img; null если нет

    // Встроенные ресурсы NiceSlop.readme.md / .credits.md / .license -> <Base>/readme.md и т.д.
    // Отсутствующий файл создаётся, сгенерированный прошлой версией - обновляется атомарно.
    // Файл с пользовательским содержимым не затирается: имя попадает в Preserved.
    // sourceRoot != null - брать файлы из этой папки (для тестов/отладки) вместо ресурсов.
    public static DocumentSyncReport SyncDocuments(RuntimePaths paths, Action<string>? log = null, string? sourceRoot = null);

    // JSON helpers: UTF-8 без BOM, отступ 2, неэкранированная кириллица, перевод строки "\n", финальный "\n",
    // "{}" -> "{\n}", "[]" -> "[\n]"; атомарно через <name>.<pid>.tmp + replace. Ошибка -> false.
    // pretty оставлен для совместимости и игнорируется (всегда многострочно).
    public static bool WriteJson(string path, object? data, bool pretty = true);
    public static JsonNode? ReadJson(string path, JsonNode? fallback = null); // при любой ошибке - fallback
    public static T? ReadJson<T>(string path, T? fallback = default);          // типизированное чтение (без спец. конвертеров)

    // Загрузка состояния: settings.json, иначе config.json; maps/cloud/authors из cache, иначе из старого
    // плоского settings-документа; local_scan.json применяется только если root совпадает с workshop_path.
    public static AppState LoadState(RuntimePaths paths);
    // Атомарно (пофайлово) сохранить: settings (если Config != null && writeConfig), authors, cloud, local_scan, maps (последним).
    public static bool SaveSnapshot(RuntimePaths paths, StateSnapshot snapshot, bool writeConfig = true);
    public static string NormalizeRoot(string? path); // trim + полный путь + нижний регистр (Windows); "" для пустого

    // Прямоугольник рабочего стола (виртуальный экран, P/Invoke GetSystemMetrics; fallback 0,0,1920,1080).
    public static Rectangle DesktopBounds();
    public static Rectangle ClampWindowRect(int x, int y, int width, int height, Rectangle bounds);

    public sealed class OldDownloadsCleanupReport { public bool Ok { get; set; } public bool Removed { get; set; } public int Checked { get; set; } public string Reason { get; set; } }
    // Безопасная очистка устаревшей <Base>/downloads/steam/.../content/730: удаляет только после проверки,
    // что каждая карта уже установлена в workshop-папке и читается как карта (InspectFolder force).
    public static OldDownloadsCleanupReport CleanupOldDownloads(RuntimePaths paths, string? workshopPath, Action<string>? log = null);
}
```
`ReadJson<T>` использует `System.Text.Json` по умолчанию (public properties, case-insensitive).
Для чтения состояния `LoadState` не полагается на `ReadJson<T>`: поля разбираются терпимо
(числа-строки, `type`→`mode`, отсутствующие поля).

### Форматы файлов

* `settings.json` - секционный документ `config_version: 2`, `about`, секции
  `general`, `paths`, `sources`, `steam`, `groups`, `windows` (`positions`), `_help`.
* `cache/maps.json` - `{ "<pid>": { ...только META_KEYS... } }`.
* `cache/authors.json` - `{ "people": { "<pid>": {"author","co","ts"[,"manual"]} }, "profiles": { "<steamid>": "ник" } }`.
* `cache/cloud.json` - `{ "<pid>": { ...CloudEntry... } }`.
* `cache/local_scan.json` - `{ "root": "<workshop_path>", "items": { "<pid>": { ...LocalRecord без reused... } } }`.
* `<730>/<pid>/niceslop_info.json` - маркер; пишется `Core.WriteArchiveMarker` или `SteamCmd.InstallWorkshopItem`.
  Старые `*.cs2mm.json`/`*_info.json` с прежним брендом не читаются.

---

## 13. Типовой сценарий UI

```csharp
var paths = RuntimePaths.Discover();
Storage.SyncDocuments(paths, LogBook.AppendLine? ... ); // лог: s => LogBook.AppendLine(LogPath(paths), s)
var (registry, langMessages) = Languages.LoadLanguages(paths.Languages);
Languages.SetActiveRegistry(registry);
Languages.EnsureLanguageFiles(paths.Languages);
var state = Storage.LoadState(paths);
var gate = new SteamGate(state.Config.SteamPageGapSeconds, state.Config.SteamApiGapSeconds, state.Config.PreviewGapSeconds);
var http = Networking.CreateHttpClient(); // или Networking.Shared

// Скан папок (в Task.Run):
var acf = Core.LoadAcf(workshop);
foreach (var dir in Directory.EnumerateDirectories(workshop)) {
    if (!Path.GetFileName(dir).All(char.IsDigit)) continue;
    var rec = Core.InspectFolder(dir, Path.GetFileName(dir), acf.GetValueOrDefault(pid), state.LocalCache.GetValueOrDefault(pid),
                                 force: false, metaBase: paths.Base);
    if (rec != null) { state.LocalCache[pid] = rec; Core.ApplyLocalRecord(state.Maps[pid], rec); }
}

// Метаданные Steam (в Task.Run/async):
var api = new SteamAPI(http, gate);
var details = await api.DetailsAsync(ids);
foreach (var (pid, item) in details) { var d = SteamDetail.Parse(item); /* ... */ }

// Каталоги:
var web = await Network.FetchWebCatalogAsync(http, url);
var col = await Network.FetchSteamCollectionAsync(http, gate, url);
var yandexItems = await new Yandex(http, url).ListDirAsync("/");
var href = await new Yandex(http, url).HrefAsync(item.Path);
// Для cloud-записей Яндекса: new CloudEntry { Source="yandex", Path=item.Path, Name=item.Name, Size=item.Size,
//     Modified=Core.IsoTs(item.Modified), Url=url }; затем привязать m.Cloud = entry и state.Cloud[pid] = entry.

// Сохранение (в Task.Run):
Storage.SaveSnapshot(paths, state.ToSnapshot());

// Скачивание Steam-карты (в Task.Run):
var root = Path.Combine(paths.TempDownloads, "steam");
var exe = await SteamCmd.EnsureSteamCmdAsync(paths.Tools, log: msg => ..., cancel: token);
    var (found, errors) = await SteamCmd.DownloadWorkshopItemsAsync(exe, root, new[] { pid }, log: ..., cancel: token);
    if (!found.Contains(pid)) throw new InvalidOperationException(errors.LastOrDefault() ?? "no map files from Steam");
    SteamCmd.InstallWorkshopItem(root, pid, workshop, final => Storage.WriteDownloadMarker(paths, final, pid,
        entry.Modified ?? wsUpdated ?? DateTimeOffset.UtcNow.ToUnixTimeSeconds(), entry.Modified ?? wsUpdated,
        mapName: "", sourceUrl: "steam", downloadSource: "steam", archiveName: null, method: "steamcmd-anonymous"));
    SteamCmd.CleanupWorkshopTemp(root, null, log: ...);

// Запуск:
var cmd = Core.BuildLaunchCommand(Core.FindSteamExe(), pid, mapName); // ProcessStartInfo.ArgumentList
```

### Отличия от старого Python (осознанные)

* Нет импорта данных из старой программы и старого бренда: данные только в
  `%LOCALAPPDATA%\NiceSlop`; `config.json` читается лишь как fallback внутри нового каталога.
* Старый лог `*_legacy.log` поддерживается только в новом каталоге данных.
* `MigrateOldDownloads` перенесён как `Storage.CleanupOldDownloads` и трогает только
  `<новый Base>/downloads`.
* Форматирование `Tr`/`Format` мягче Python `.format`: отсутствующие плейсхолдеры не бросают
  исключение, а остаются в тексте; фигурные скобки JSON в строках не считаются плейсхолдерами.
* `DownloadEntry.CancelSource` - `CancellationTokenSource` (вместо `threading.Event`);
  `DownloadQueue.Add`/`Mark*`/`Get` используют `int qid`.
* VPK-сканер и `SafeExtract` - полный порт; сигнатура `FolderSignature` совместима только сама с собой.
