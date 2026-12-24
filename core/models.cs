using System.Text.Json.Serialization;

namespace NiceSlop.Core;

/// <summary>
/// Одна карта в библиотеке: метаданные Steam/каталога, favourites-флаг и локальное состояние установки.
/// JSON-имена свойств совпадают с полями старого maps.json (snake_case), чтобы формат кэша остался прежним.
/// Объект изменяемый: UI и воркеры правят его поля, а сохраняет состояние Storage.SaveSnapshot.
/// </summary>
public sealed class MapInfo
{
    // Идентификатор карты Workshop (строка из цифр). Он же ключ в словаре Maps.
    [JsonPropertyName("id")] public string Id { get; set; } = "";

    // Название карты; по умолчанию "ID <pid>" до получения метаданных.
    [JsonPropertyName("title")] public string Title { get; set; } = "";

    // Ссылка на превью (http/https) либо пустая строка.
    [JsonPropertyName("preview_url")] public string PreviewUrl { get; set; } = "";

    // Время последнего обновления карты в Steam Workshop (unix-секунды).
    [JsonPropertyName("ws_updated")] public long? WsUpdated { get; set; }

    // Время создания карты в Steam Workshop (unix-секунды).
    [JsonPropertyName("ws_created")] public long? WsCreated { get; set; }

    // Размер файлов карты в Workshop по данным Steam API (байты).
    [JsonPropertyName("ws_size")] public long WsSize { get; set; }

    // SteamID автора (creator) — используется для чтения ника со страницы профиля.
    [JsonPropertyName("creator")] public string Creator { get; set; } = "";

    // Отображаемый ник автора карты.
    [JsonPropertyName("author")] public string Author { get; set; } = "";

    // Ники соавторов (без автора), в порядке со страницы карты.
    [JsonPropertyName("coauthors")] public List<string> Coauthors { get; set; } = new();

    // Режим карты: ZE, ZM, MG или OTHER. Значение ALL допустимо только в фильтре, не у карты.
    [JsonPropertyName("mode")] public string Mode { get; set; } = "OTHER";

    // Теги карты одной строкой через пробел (как их отдаёт Steam API).
    [JsonPropertyName("tags")] public string Tags { get; set; } = "";

    // Внутреннее имя основной играбельной карты (из VPK либо из имени файла).
    [JsonPropertyName("map_name")] public string MapName { get; set; } = "";

    // Источник map_name: "" (нет), "vpk" (найдено в VPK) или "filename" (аварийный вариант по имени файла).
    [JsonPropertyName("map_src")] public string MapSrc { get; set; } = "";

    // Имя VPK-файла, в котором найдена основная карта.
    [JsonPropertyName("vpk_name")] public string VpkName { get; set; } = "";

    // Все играбельные карты внутри VPK.
    [JsonPropertyName("map_names")] public List<string> MapNames { get; set; } = new();

    // Имена skybox-карт: они настоящие карты, но не основные игровые.
    [JsonPropertyName("skyboxes")] public List<string> Skyboxes { get; set; } = new();

    // Имена prefab-паков (vmap_c под maps/prefabs); они не считаются основными картами.
    [JsonPropertyName("prefabs")] public List<string> Prefabs { get; set; } = new();

    // Когда метаданные запрашивались у Steam (unix-секунды); 0 — ещё не запрашивались.
    [JsonPropertyName("fetched_at")] public long FetchedAt { get; set; }

    // Текст проблемы с картой (например, Steam API не вернул данные), обычно пустой.
    [JsonPropertyName("problem")] public string Problem { get; set; } = "";

    // Отметка «избранное».
    [JsonPropertyName("favorite")] public bool Favorite { get; set; }

    // ---- Локальное состояние: в maps.json не пишется, живёт в local_scan.json ----

    // Есть ли папка карты в выбранной папке 730.
    [JsonPropertyName("installed")] public bool Installed { get; set; }

    // Есть ли в папке хотя бы один VPK-файл верхнего уровня.
    [JsonPropertyName("has_vpk")] public bool HasVpk { get; set; }

    // Локальная версия карты (unix-секунды) из publish_data.txt, маркера, ACF или mtime.
    [JsonPropertyName("local_ts")] public long? LocalTs { get; set; }

    // Откуда взята локальная версия (publish_data.txt, download marker, Steam ACF, .vpk mtime).
    [JsonPropertyName("local_src")] public string LocalSrc { get; set; } = "";

    // Полный размер папки карты (байты).
    [JsonPropertyName("local_size")] public long LocalSize { get; set; }

    // Суммарный размер VPK-файлов верхнего уровня (байты).
    [JsonPropertyName("vpk_size")] public long VpkSize { get; set; }

    // Версия Workshop, которая была скачана и записана в маркер (steam_time_updated_at_download).
    [JsonPropertyName("dl_ws_ts")] public long? DlWsTs { get; set; }

    // Источник установки: yandex, web, steam, manual, external или "".
    [JsonPropertyName("download_source")] public string DownloadSource { get; set; } = "";

    // Пояснения сканера VPK о пропущенных/нечитаемых вложениях.
    [JsonPropertyName("vpk_skipped")] public List<string> VpkSkipped { get; set; } = new();

    // Запись текущего облачного каталога для этой карты; в maps.json не сериализуется,
    // а восстанавливается из cloud.json при загрузке состояния.
    [JsonIgnore] public CloudEntry? Cloud { get; set; }
}

/// <summary>
/// Запись облачного каталога (Яндекс.Диск, веб-каталог или коллекция Steam).
/// Хранится в cache/cloud.json по тому же ID карты; во время работы прикрепляется к MapInfo.Cloud.
/// Необязательные поля метаданных равны null, если источник их не сообщил.
/// </summary>
public sealed class CloudEntry
{
    // Источник: "yandex", "web" или "steam".
    [JsonPropertyName("source")] public string Source { get; set; } = "";

    // Путь на Яндекс.Диске (для скачивания через API); у web/steam пустой.
    [JsonPropertyName("path")] public string Path { get; set; } = "";

    // URL: ссылка на zip (yandex/web), ссылка на коллекцию (steam) или ссылка на папку Яндекса.
    [JsonPropertyName("url")] public string Url { get; set; } = "";

    // Имя файла/архива; для коллекции Steam — название карты.
    [JsonPropertyName("name")] public string Name { get; set; } = "";

    // Размер файла в байтах (0, если неизвестен).
    [JsonPropertyName("size")] public long Size { get; set; }

    // Время изменения файла/карты (unix-секунды), если известно.
    [JsonPropertyName("modified"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public long? Modified { get; set; }

    // Метаданные, которые может нести веб-каталог или коллекция Steam.
    [JsonPropertyName("title"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Title { get; set; }
    [JsonPropertyName("map_name"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? MapName { get; set; }
    [JsonPropertyName("author"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Author { get; set; }
    [JsonPropertyName("tags"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Tags { get; set; }
    [JsonPropertyName("preview_url"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? PreviewUrl { get; set; }
    [JsonPropertyName("mode"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Mode { get; set; }
    [JsonPropertyName("coauthors"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public List<string>? Coauthors { get; set; }
    [JsonPropertyName("ws_size"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public long? WsSize { get; set; }
    [JsonPropertyName("ws_updated"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public long? WsUpdated { get; set; }
    [JsonPropertyName("ws_created"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public long? WsCreated { get; set; }
    [JsonPropertyName("creator"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? Creator { get; set; }
    [JsonPropertyName("fetched_at"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public long? FetchedAt { get; set; }
}

/// <summary>
/// Результат сканирования одной папки карты (кэш local_scan.json и возврат Core.InspectFolder).
/// Содержит отпечаток папки для повторного использования, данные VPK и сведения о локальной версии.
/// Поле Reused — только для UI, в JSON не пишется.
/// </summary>
public sealed class LocalRecord
{
    // ID карты (имя папки).
    [JsonPropertyName("pid")] public string Pid { get; set; } = "";

    // SHA-1 отпечаток содержимого папки (имена/размеры/mtime VPK, publish_data.txt, маркера, ACF).
    [JsonPropertyName("sig")] public string Sig { get; set; } = "";

    // Полный размер папки в байтах.
    [JsonPropertyName("size")] public long Size { get; set; }

    // Суммарный размер VPK верхнего уровня в байтах.
    [JsonPropertyName("vpk_size")] public long VpkSize { get; set; }

    // Основная играбельная карта (как в MapInfo.MapName).
    [JsonPropertyName("map_name")] public string MapName { get; set; } = "";

    // Источник имени: "vpk" или "filename".
    [JsonPropertyName("map_src")] public string MapSrc { get; set; } = "";

    // Все играбельные карты из VPK.
    [JsonPropertyName("map_names")] public List<string> MapNames { get; set; } = new();

    // Skybox-имена.
    [JsonPropertyName("skyboxes")] public List<string> Skyboxes { get; set; } = new();

    // Prefab-имена.
    [JsonPropertyName("prefabs")] public List<string> Prefabs { get; set; } = new();

    // Имя VPK-файла основной карты.
    [JsonPropertyName("vpk_name")] public string VpkName { get; set; } = "";

    // Есть ли в папке VPK верхнего уровня.
    [JsonPropertyName("has_vpk")] public bool HasVpk { get; set; }

    // Локальная версия (unix-секунды) или null.
    [JsonPropertyName("local_ts")] public long? LocalTs { get; set; }

    // Источник локальной версии.
    [JsonPropertyName("local_src")] public string LocalSrc { get; set; } = "";

    // Скачанная версия Workshop из маркера или null.
    [JsonPropertyName("dl_ws_ts")] public long? DlWsTs { get; set; }

    // Источник установки из маркера.
    [JsonPropertyName("download_source")] public string DownloadSource { get; set; } = "";

    // Версия формата кэша сканирования (сейчас 5).
    [JsonPropertyName("scan_version")] public int ScanVersion { get; set; }

    // Пояснения сканера VPK.
    [JsonPropertyName("vpk_skipped")] public List<string> VpkSkipped { get; set; } = new();

    // Признак «результат взят из кэша без пересканирования»; не сохраняется.
    [JsonIgnore] public bool Reused { get; set; }
}

/// <summary>
/// Запись кэша авторов people[pid] в authors.json: найденные ник автора и соавторы,
/// время последнего чтения и отметка ручного ввода (manual), которую нельзя затирать.
/// </summary>
public sealed class PersonEntry
{
    // Ник автора карты.
    [JsonPropertyName("author")] public string Author { get; set; } = "";

    // Ники соавторов.
    [JsonPropertyName("co")] public List<string> Co { get; set; } = new();

    // Когда запись обновлялась (unix-секунды).
    [JsonPropertyName("ts")] public long Ts { get; set; }

    // Ручная запись автора: автоматическое обновление её не перезаписывает.
    [JsonPropertyName("manual"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public bool Manual { get; set; }
}

/// <summary>
/// Полное состояние приложения, загруженное Storage.LoadState: настройки, карты, авторы,
/// профили, облачный каталог, локальный кэш сканирования и корень локального кэша.
/// Словари никогда не бывают null; для сохранения используйте ToSnapshot().
/// </summary>
public sealed class AppState
{
    // Настройки приложения.
    public AppConfig Config { get; set; } = AppConfig.CreateDefault();

    // Карты по ID Workshop.
    public Dictionary<string, MapInfo> Maps { get; set; } = new();

    // Кэш авторов по ID карты.
    public Dictionary<string, PersonEntry> People { get; set; } = new();

    // Кэш ников профилей SteamID -> ник.
    public Dictionary<string, string> Profiles { get; set; } = new();

    // Текущий облачный каталог по ID карты (тот же объект, что Maps[*].Cloud).
    public Dictionary<string, CloudEntry> Cloud { get; set; } = new();

    // Каталоги по источникам: yandex / web / steam -> (ID карты -> запись).
    // Хранятся отдельно, чтобы выбор источника в левой панели показывал все
    // карты каждого подключённого источника, а не только последнего загруженного.
    public Dictionary<string, Dictionary<string, CloudEntry>> SourceCatalogs { get; set; } =
        new(StringComparer.Ordinal);

    // Кэш сканирования локальных папок.
    public Dictionary<string, LocalRecord> LocalCache { get; set; } = new();

    // Нормализованный корень, для которого собран LocalCache (обычно workshop_path).
    public string LocalRoot { get; set; } = "";

    /// <summary>
    /// Снимок состояния для Storage.SaveSnapshot. Ссылки на словари остаются живыми,
    /// а сам SaveSnapshot сериализует карты только по полям META_KEYS.
    /// </summary>
    public StateSnapshot ToSnapshot()
    {
        return new StateSnapshot
        {
            Config = Config,
            Maps = Maps,
            People = People,
            Profiles = Profiles,
            Cloud = Cloud,
            SourceCatalogs = SourceCatalogs,
            LocalCache = LocalCache,
            LocalRoot = LocalRoot,
        };
    }
}

/// <summary>
/// Снимок для фонового сохранения. В отличие от AppState поля-словари могут быть null
/// (тогда они сохраняются как пустые); Config == null означает «не перезаписывать settings.json».
/// </summary>
public sealed class StateSnapshot
{
    // Настройки; null — не писать settings.json.
    public AppConfig? Config { get; set; }

    // Карты; null — пустой объект.
    public Dictionary<string, MapInfo>? Maps { get; set; }

    // Авторы; null — пустой объект.
    public Dictionary<string, PersonEntry>? People { get; set; }

    // Профили; null — пустой объект.
    public Dictionary<string, string>? Profiles { get; set; }

    // Облачный каталог; null — пустой объект.
    public Dictionary<string, CloudEntry>? Cloud { get; set; }

    // Каталоги по источникам; null — пустой объект.
    public Dictionary<string, Dictionary<string, CloudEntry>>? SourceCatalogs { get; set; }

    // Локальный кэш; null — пустой объект.
    public Dictionary<string, LocalRecord>? LocalCache { get; set; }

    // Корень локального кэша.
    public string LocalRoot { get; set; } = "";
}
