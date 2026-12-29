using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace NiceSlop.Core;

/// <summary>
/// Настройки приложения в плоском виде (как ими пользуется UI). На диск пишутся читаемым
/// секционным документом через ToDocument/ConfigDocument.Build; читаются оба формата:
/// старый плоский и секционный (general/paths/sources/steam/groups/windows).
/// </summary>
public sealed class AppConfig
{
    // Версия формата документа settings.json.
    public const int ConfigVersion = 2;

    // Папка steamapps/workshop/content/730, выбранная пользователем.
    public string WorkshopPath { get; set; } = "";

    // Личная папка карт Source 1/2 (BSP/VPK), которую пользователь выбрал для дополнительного поиска.
    public string CustomMapFolder { get; set; } = "";

    // Все добавленные пользователем корни поиска карт (сканируются рекурсивно).
    public List<string> SearchPaths { get; set; } = new();

    // Папки, которые пользователь убрал из поиска карт. Они не возвращаются
    // автопоиском и не сканируются, пока пользователь не добавит их снова.
    public List<string> ExcludedSearchPaths { get; set; } = new();

    // Публичная ссылка на папку Яндекс.Диска с архивами <id>.zip.
    public string YandexUrl { get; set; } = "";

    // Ссылка на публичную коллекцию Steam Workshop или её числовой ID.
    public string CollectionUrl { get; set; } = "";

    // Выбранный способ скачивания: yandex, web или collection.
    public string SourceMode { get; set; } = "yandex";

    // Ссылка на веб-каталог (JSON/TXT/HTML).
    public string WebCatalogUrl { get; set; } = "";

    // Код языка интерфейса: ru, en или код внешнего языка из папки languages.
    public string Language { get; set; } = "ru";

    // Оформление: dark, light или newyear.
    public string Theme { get; set; } = "dark";

    // Фильтр режима при запуске: ALL, ZE, ZM, MG_COOP, SURF, KZ_BHOP, OTHER.
    public string ModeFilter { get; set; } = "ALL";

    // Вид списка при запуске: list (список) или grid (карточки).
    public string ViewMode { get; set; } = "list";

    // Разрешено ли обновлять метаданные через Steam API.
    public bool AllowSteamApi { get; set; } = true;

    // Читать ли ники авторов со страниц карт (дополнительные запросы к Steam).
    public bool FetchAuthorsFromPages { get; set; }

    // Пауза между запросами к страницам сообщества, секунды.
    public double SteamPageGapSeconds { get; set; } = 4.0;

    // Пауза между запросами к официальному API Steam, секунды.
    public double SteamApiGapSeconds { get; set; } = 0.7;

    // Пауза между загрузками превью, секунды.
    public double PreviewGapSeconds { get; set; } = 0.5;

    // Допуск сравнения размера VPK с Workshop, проценты.
    public double SizeMatchPercent { get; set; } = 0.5;

    // Минимальный допуск сравнения размера в байтах (1 МБ); 0 - строгое сравнение.
    public long SizeMatchMinBytes { get; set; } = 1048576;

    // Пользовательские группы карт (обычно меняются в окне групп).
    public List<GroupModel> CustomGroups { get; set; } = new();

    // Запомненные положения окон: settings, log, help, map -> [x, y].
    public Dictionary<string, int[]> WindowPositions { get; set; } = new();

    /// <summary>Создаёт настройки со значениями по умолчанию (как DEFAULTS в старом config.py).</summary>
    public static AppConfig CreateDefault()
    {
        return new AppConfig();
    }

    /// <summary>Глубокая копия настроек: группы, позиции окон и строки не разделяются с оригиналом.</summary>
    public AppConfig Clone()
    {
        return new AppConfig
        {
            WorkshopPath = WorkshopPath,
            CustomMapFolder = CustomMapFolder,
            SearchPaths = (SearchPaths ?? new List<string>()).ToList(),
            ExcludedSearchPaths = (ExcludedSearchPaths ?? new List<string>()).ToList(),
            YandexUrl = YandexUrl,
            CollectionUrl = CollectionUrl,
            SourceMode = SourceMode,
            WebCatalogUrl = WebCatalogUrl,
            Language = Language,
            Theme = Theme,
            ModeFilter = ModeFilter,
            ViewMode = ViewMode,
            AllowSteamApi = AllowSteamApi,
            FetchAuthorsFromPages = FetchAuthorsFromPages,
            SteamPageGapSeconds = SteamPageGapSeconds,
            SteamApiGapSeconds = SteamApiGapSeconds,
            PreviewGapSeconds = PreviewGapSeconds,
            SizeMatchPercent = SizeMatchPercent,
            SizeMatchMinBytes = SizeMatchMinBytes,
            CustomGroups = (CustomGroups ?? new List<GroupModel>())
                .Select(group => new GroupModel
                {
                    Id = group.Id,
                    Name = group.Name,
                    Maps = (group.Maps ?? new List<string>()).ToList(),
                })
                .ToList(),
            WindowPositions = (WindowPositions ?? new Dictionary<string, int[]>())
                .Where(pair => pair.Value is not null)
                .ToDictionary(pair => pair.Key, pair => pair.Value.ToArray()),
        };
    }

    /// <summary>Строит настройки из разобранного JSON (плоский или секционный документ).</summary>
    public static AppConfig FromJson(JsonNode? raw)
    {
        return ConfigDocument.Normalize(raw);
    }

    /// <summary>Строит настройки из JsonElement (например, из Steam API или другого документа).</summary>
    public static AppConfig FromJson(JsonElement raw)
    {
        return ConfigDocument.Normalize(raw);
    }

    /// <summary>Возвращает нормализованную копию настроек (значения вне допустимых диапазонов заменяются).</summary>
    public static AppConfig Normalize(AppConfig config)
    {
        return ConfigDocument.Normalize(config);
    }

    /// <summary>Читаемый секционный документ для settings.json с пояснениями about/_help.</summary>
    public JsonObject ToDocument(string? language = null)
    {
        return ConfigDocument.Build(this, language);
    }
}

/// <summary>
/// Построение и нормализация документа настроек. Повторяет поведение старого config.py:
/// секции и их порядок, алиасы полей, типы значений, ограничения и тексты справки.
/// </summary>
public static class ConfigDocument
{
    // Порядок и состав секций сохранённого документа (он же порядок в settings.json).
    private static readonly (string Section, string[] Fields)[] Sections =
    {
        ("general", new[] { "language", "theme", "view_mode", "mode_filter" }),
        ("paths", new[] { "workshop_path", "custom_map_folder", "search_paths", "excluded_search_paths" }),
        ("sources", new[] { "source_mode", "yandex_url", "web_catalog_url", "collection_url" }),
        ("steam", new[]
        {
            "allow_steam_api", "fetch_authors_from_pages",
            "steam_page_gap_seconds", "steam_api_gap_seconds",
            "preview_gap_seconds", "size_match_percent", "size_match_min_bytes",
        }),
        ("groups", new[] { "custom_groups" }),
        ("windows", new[] { "window_positions" }),
    };

    // Все известные поля в порядке DEFAULTS (важно для нормализации и документа).
    private static readonly string[] Fields =
    {
        "workshop_path", "custom_map_folder", "search_paths", "excluded_search_paths", "yandex_url", "collection_url", "source_mode", "web_catalog_url",
        "language", "theme", "mode_filter", "view_mode", "allow_steam_api", "fetch_authors_from_pages",
        "steam_page_gap_seconds", "steam_api_gap_seconds", "preview_gap_seconds",
        "size_match_percent", "size_match_min_bytes", "custom_groups", "window_positions",
    };

    // Старые имена полей плоского документа: lang -> language, allow_foreign -> allow_steam_api,
    // load_authors -> fetch_authors_from_pages. Действуют, только если нового имени в документе нет.
    private static readonly (string Old, string New)[] Aliases =
    {
        ("lang", "language"),
        ("allow_foreign", "allow_steam_api"),
        ("load_authors", "fetch_authors_from_pages"),
    };

    // Допустимые виды окон для запоминания позиций.
    private static readonly string[] WindowKindsInternal =
    {
        "settings", "log", "help", "map", "main", "queue", "webhelp", "groups",
    };

    // Допустимые значения перечислимых полей; всё прочее заменяется значением по умолчанию.
    private static readonly Dictionary<string, string[]> Choices = new(StringComparer.Ordinal)
    {
        ["mode_filter"] = Core.Modes,
        ["source_mode"] = new[] { "yandex", "web", "collection" },
        ["view_mode"] = new[] { "list", "grid" },
        ["theme"] = new[] { "dark", "light", "newyear" },
    };

    // Допустимый код языка: 2-3 латинские буквы и необязательный суффикс вида -br / _cn.
    private static readonly Regex LanguageRegex =
        new(@"^[a-z]{2,3}(?:[-_][a-z0-9]{2,8})?$", RegexOptions.CultureInvariant | RegexOptions.Compiled);

    // Публичный список видов окон (для UI и тестов).
    public static IReadOnlyList<string> WindowKinds => WindowKindsInternal;

    // ---- Тексты справки для settings.json (новый бренд; внешний язык получает русскую справку) ----

    // Пояснение ко всему документу.
    private static readonly Dictionary<string, string> About = new(StringComparer.Ordinal)
    {
        ["ru"] = "Настройки NiceSlop: map manager. Правь вручную при закрытой программе. Данные хранятся в %LOCALAPPDATA%\\NiceSlop.",
        ["en"] = "NiceSlop: map manager settings. Edit manually while the app is closed. Data lives in %LOCALAPPDATA%\\NiceSlop.",
    };

    // Заголовки секций документа.
    private static readonly Dictionary<string, Dictionary<string, string>> SectionTitles = new(StringComparer.Ordinal)
    {
        ["ru"] = new(StringComparer.Ordinal)
        {
            ["general"] = "Основные настройки",
            ["paths"] = "Папки",
            ["sources"] = "Источники карт",
            ["steam"] = "Steam и обновления",
            ["groups"] = "Группы карт",
            ["windows"] = "Положение окон",
        },
        ["en"] = new(StringComparer.Ordinal)
        {
            ["general"] = "General",
            ["paths"] = "Folders",
            ["sources"] = "Map sources",
            ["steam"] = "Steam and updates",
            ["groups"] = "Map groups",
            ["windows"] = "Window positions",
        },
    };

    // Пояснения к каждому полю (дословно старые тексты, кроме названия программы и папки данных).
    private static readonly Dictionary<string, Dictionary<string, string>> FieldHelp = new(StringComparer.Ordinal)
    {
        ["ru"] = new(StringComparer.Ordinal)
        {
            ["workshop_path"] = "Папка steamapps/workshop/content/730. В программе меняется кнопкой \"Выбрать…\".",
            ["custom_map_folder"] = "Личная папка с картами .bsp/.vpk для дополнительного поиска. Пустая строка - не сканировать.",
            ["search_paths"] = "Список папок пользователя для рекурсивного поиска карт BSP/VPK.",
            ["excluded_search_paths"] = "Папки, исключённые из поиска карт кнопкой \"Удалить\". Автопоиск их не возвращает; добавление папки вручную убирает её из исключений.",
            ["yandex_url"] = "Публичная ссылка на папку Яндекс.Диска с архивами <workshop_id>.zip.",
            ["collection_url"] = "Ссылка на публичную коллекцию карт Steam Workshop или её числовой ID.",
            ["source_mode"] = "Выбранный способ скачивания: yandex, web или collection.",
            ["web_catalog_url"] = "Ссылка на веб-каталог: JSON/TXT со списком карт или HTML-страница с zip-ссылками. Вход в Steam не нужен.",
            ["language"] = "Язык интерфейса: ru, en или код языка из папки languages (например, de или pt-br).",
            ["theme"] = "Тема оформления: dark, light или newyear. В теме newyear включается падающий снег в главном окне.",
            ["mode_filter"] = "Фильтр режима при запуске: ALL, ZE, ZM, MG_COOP, SURF, KZ_BHOP, OTHER.",
            ["view_mode"] = "Вид списка при запуске: list (список) или grid (карточки).",
            ["allow_steam_api"] = "true - обновлять названия, превью и размеры из Steam; false - только локальный кэш.",
            ["fetch_authors_from_pages"] = "true - читать ники авторов со страниц карт. Steam может ограничить частые дополнительные запросы.",
            ["steam_page_gap_seconds"] = "Пауза между дополнительными запросами к страницам Steam; лучше не делать её слишком маленькой.",
            ["steam_api_gap_seconds"] = "Пауза между запросами к официальному API Steam.",
            ["preview_gap_seconds"] = "Пауза между загрузками превью.",
            ["size_match_percent"] = "Допуск сравнения размера vpk с Workshop, в процентах.",
            ["size_match_min_bytes"] = "Минимальный допуск в байтах (1048576 = 1 МБ). 0 - строгое сравнение.",
            ["custom_groups"] = "Пользовательские группы карт: список объектов id, name, maps. Обычно меняются в окне групп.",
            ["window_positions"] = "Запомненные положения окон: settings, log, help, map. [x, y].",
        },
        ["en"] = new(StringComparer.Ordinal)
        {
            ["workshop_path"] = "Path to steamapps/workshop/content/730. Changeable via Browse.",
            ["custom_map_folder"] = "Personal folder with .bsp/.vpk maps for additional scanning. Empty - do not scan.",
            ["search_paths"] = "User folders scanned recursively for BSP/VPK maps.",
            ["excluded_search_paths"] = "Folders removed from map search with Remove. Auto search does not bring them back; adding a folder manually clears its exclusion.",
            ["yandex_url"] = "Public Yandex.Disk folder link with <workshop_id>.zip archives.",
            ["collection_url"] = "Public Steam Workshop map collection link or its numeric ID.",
            ["source_mode"] = "Selected download method: yandex, web or collection.",
            ["web_catalog_url"] = "Web catalog link: JSON/TXT map list or an HTML page with zip links. No Steam login.",
            ["language"] = "Interface language: ru, en or a code from the languages folder (for example de or pt-br).",
            ["theme"] = "Theme: dark, light or newyear. The newyear theme adds falling snow to the main window.",
            ["mode_filter"] = "Mode filter at startup: ALL, ZE, ZM, MG_COOP, SURF, KZ_BHOP, OTHER.",
            ["view_mode"] = "Startup list view: list or grid (cards).",
            ["allow_steam_api"] = "true - refresh titles/previews/sizes from Steam; false - local cache only.",
            ["fetch_authors_from_pages"] = "true - fetch author nicknames from map pages. Steam may limit frequent extra requests.",
            ["steam_page_gap_seconds"] = "Delay between extra Steam page requests; do not make it too small.",
            ["steam_api_gap_seconds"] = "Delay between official Steam API requests.",
            ["preview_gap_seconds"] = "Delay between preview downloads.",
            ["size_match_percent"] = "Tolerance for comparing vpk size with Workshop, in percent.",
            ["size_match_min_bytes"] = "Minimum tolerance in bytes (1048576 = 1 MB). 0 - strict compare.",
            ["custom_groups"] = "Custom map groups: a list of id, name and maps objects. Normally edited in the groups dialog.",
            ["window_positions"] = "Remembered window positions: settings, log, help, map. [x, y].",
        },
    };

    /// <summary>
    /// Разворачивает плоский или секционный документ в словарь известных полей. Секции имеют
    /// приоритет над полями верхнего уровня; алиасы учитываются, только если нового имени нет.
    /// </summary>
    private static Dictionary<string, JsonNode?> FlattenConfig(JsonNode? raw)
    {
        var flat = new Dictionary<string, JsonNode?>(StringComparer.Ordinal);
        if (raw is not JsonObject obj)
        {
            return flat;
        }
        // 1. Старые имена полей, если нового имени в документе нет.
        foreach (var (oldName, newName) in Aliases)
        {
            if (obj.ContainsKey(oldName) && !obj.ContainsKey(newName))
            {
                flat[newName] = obj[oldName];
            }
        }
        // 2. Поля верхнего уровня (перекрывают алиасы).
        foreach (var field in Fields)
        {
            if (obj.ContainsKey(field))
            {
                flat[field] = obj[field];
            }
        }
        // 3. Поля секций (самый высокий приоритет).
        foreach (var (section, fields) in Sections)
        {
            if (obj[section] is JsonObject part)
            {
                foreach (var field in fields)
                {
                    if (part.ContainsKey(field))
                    {
                        flat[field] = part[field];
                    }
                }
            }
        }
        // 4. Дружелюбное написание positions внутри секции windows.
        if (obj["windows"] is JsonObject windows && windows.ContainsKey("positions"))
        {
            flat["window_positions"] = windows["positions"];
        }
        return flat;
    }

    /// <summary>Строковое значение узла или null, если узел не строка.</summary>
    private static string? AsString(JsonNode? node)
    {
        return node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;
    }

    /// <summary>Числовое значение узла (число или строка) без знака и ограничений; bool не принимается.</summary>
    private static bool TryNumber(JsonNode? node, out double number)
    {
        number = 0;
        if (node is not JsonValue value)
        {
            return false;
        }
        // bool в Python не является числом для _coerce, поэтому отсекаем его первым.
        if (value.TryGetValue<bool>(out _))
        {
            return false;
        }
        if (value.TryGetValue<double>(out var d))
        {
            number = d;
            return true;
        }
        if (value.TryGetValue<long>(out var l))
        {
            number = l;
            return true;
        }
        if (value.TryGetValue<int>(out var i))
        {
            number = i;
            return true;
        }
        // Строка: Python float(value) допускает пробелы по краям и инвариантную точку.
        if (value.TryGetValue<string>(out var text)
            && double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed))
        {
            number = parsed;
            return true;
        }
        return false;
    }

    /// <summary>Целое число для _INT_FIELDS: число (float усекается) либо целочисленная строка; bool/мусор -> false.</summary>
    private static bool TryInteger(JsonNode? node, out long number)
    {
        number = 0;
        if (node is not JsonValue value)
        {
            return false;
        }
        if (value.TryGetValue<bool>(out _))
        {
            return false;
        }
        if (value.TryGetValue<long>(out var l))
        {
            number = l;
            return true;
        }
        if (value.TryGetValue<int>(out var i))
        {
            number = i;
            return true;
        }
        if (value.TryGetValue<double>(out var d))
        {
            // int(5.9) в Python = 5; отсекаем бесконечности и выход за диапазон long.
            if (double.IsNaN(d) || double.IsInfinity(d) || d < long.MinValue || d > long.MaxValue)
            {
                return false;
            }
            number = (long)d;
            return true;
        }
        // Строка для int() должна быть целочисленной: "5.0" в старом коде давало ошибку и дефолт.
        if (value.TryGetValue<string>(out var text)
            && long.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
        {
            number = parsed;
            return true;
        }
        return false;
    }

    /// <summary>Строка языка: обрезается, приводится к нижнему регистру; неверный код -> "ru".</summary>
    private static string NormalizeLanguage(JsonNode? node)
    {
        var text = AsString(node);
        if (text is null)
        {
            return "ru";
        }
        var code = text.Trim().ToLowerInvariant();
        return LanguageRegex.IsMatch(code) ? code : "ru";
    }

    /// <summary>Позиции окон: только известные виды, пара минимум из двух целых, |x|,|y| &lt; 100000.</summary>
    private static JsonObject NormalizePositions(JsonNode? node)
    {
        var result = new JsonObject();
        if (node is not JsonObject obj)
        {
            return result;
        }
        foreach (var kind in WindowKindsInternal)
        {
            if (obj[kind] is not JsonArray pair || pair.Count < 2)
            {
                continue;
            }
            if (!TryPositionInt(pair[0], out var x) || !TryPositionInt(pair[1], out var y))
            {
                continue;
            }
            // Ограничение защищает от мусора в settings.json; long-значения вне диапазона отбрасываются.
            if (Math.Abs((long)x) >= 100000 || Math.Abs((long)y) >= 100000)
            {
                continue;
            }
            // Помимо координат храним размеры окна и признак "развёрнуто":
            // старые записи из двух чисел продолжают читаться как позиция без размера.
            var clean = new JsonArray(JsonValue.Create(x), JsonValue.Create(y));
            if (pair.Count >= 4 && TryPositionInt(pair[2], out var width) && TryPositionInt(pair[3], out var height)
                && width >= 200 && height >= 150 && width <= 20000 && height <= 20000)
            {
                clean.Add(JsonValue.Create(width));
                clean.Add(JsonValue.Create(height));
                if (pair.Count >= 5 && TryPositionInt(pair[4], out var maximized) && (maximized == 0 || maximized == 1))
                {
                    clean.Add(JsonValue.Create(maximized));
                }
            }
            result[kind] = clean;
        }
        return result;
    }

    /// <summary>Целое для координаты окна: int(число) либо int(строка); bool и дробные строки не годятся.</summary>
    private static bool TryPositionInt(JsonNode? node, out int number)
    {
        number = 0;
        if (node is not JsonValue value || value.TryGetValue<bool>(out _))
        {
            return false;
        }
        if (value.TryGetValue<int>(out var i))
        {
            number = i;
            return true;
        }
        if (value.TryGetValue<long>(out var l))
        {
            if (l < int.MinValue || l > int.MaxValue)
            {
                return false;
            }
            number = (int)l;
            return true;
        }
        if (value.TryGetValue<double>(out var d))
        {
            if (double.IsNaN(d) || double.IsInfinity(d) || d < int.MinValue || d > int.MaxValue)
            {
                return false;
            }
            number = (int)d;
            return true;
        }
        if (value.TryGetValue<string>(out var text)
            && int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
        {
            number = parsed;
            return true;
        }
        return false;
    }

    /// <summary>Проверяет одно поле и возвращает нормализованный узел для документа настроек.</summary>
    private static JsonNode? Coerce(string field, JsonNode? node, AppConfig defaults)
    {
        // Значение по умолчанию берём из свежего экземпляра AppConfig, чтобы не дублировать константы.
        switch (field)
        {
            case "workshop_path":
            case "custom_map_folder":
                return JsonValue.Create(PathStandard.Normalize(AsString(node) ?? (string?)GetDefault(defaults, field) ?? ""));
            case "yandex_url":
            case "collection_url":
            case "web_catalog_url":
                // Строки: не-строка заменяется пустой строкой (значением по умолчанию).
                return JsonValue.Create(AsString(node) ?? (string?)GetDefault(defaults, field) ?? "");
            case "search_paths":
            case "excluded_search_paths":
            {
                var list = new List<string>();
                if (node is JsonArray array)
                {
                    foreach (var item in array)
                    {
                        var value = PathStandard.Normalize(AsString(item));
                        if (value.Length > 0 && !list.Contains(value, StringComparer.OrdinalIgnoreCase)) list.Add(value);
                    }
                }
                return new JsonArray(list.Select(value => (JsonNode?)JsonValue.Create(value)).ToArray());
            }
            case "mode_filter":
            {
                // Старые KZ/BHOP/MG/COOP мигрируют в объединённые режимы без потери фильтра.
                var text = AsString(node);
                return JsonValue.Create(text is not null ? Core.NormalizeModeFilter(text) : "ALL");
            }
            case "source_mode":
            case "view_mode":
            case "theme":
            {
                // Перечислимые поля: только точное совпадение со списком, иначе дефолт.
                var text = AsString(node);
                var allowed = Choices[field];
                return JsonValue.Create(text is not null && Array.IndexOf(allowed, text) >= 0
                    ? text
                    : (string?)GetDefault(defaults, field) ?? allowed[0]);
            }
            case "language":
                return JsonValue.Create(NormalizeLanguage(node));
            case "allow_steam_api":
            case "fetch_authors_from_pages":
            {
                // Булевы поля: принимаем только настоящий JSON-bool (как isinstance(value, bool)).
                if (node is JsonValue value && value.TryGetValue<bool>(out var flag))
                {
                    return JsonValue.Create(flag);
                }
                return JsonValue.Create((bool)GetDefault(defaults, field)!);
            }
            case "size_match_min_bytes":
            {
                // Целое >= 0; отрицательные обрезаются до нуля, мусор -> дефолт.
                if (TryInteger(node, out var number))
                {
                    return JsonValue.Create(Math.Max(0L, number));
                }
                return JsonValue.Create((long)GetDefault(defaults, field)!);
            }
            case "steam_page_gap_seconds":
            case "steam_api_gap_seconds":
            case "preview_gap_seconds":
            case "size_match_percent":
            {
                // Дробное >= 0; NaN/бесконечность и мусор -> дефолт.
                if (TryNumber(node, out var number) && !double.IsNaN(number) && !double.IsInfinity(number))
                {
                    return JsonValue.Create(Math.Max(0.0, number));
                }
                return JsonValue.Create((double)GetDefault(defaults, field)!);
            }
            case "custom_groups":
                // Группы чистятся и дедуплицируются; результат - всегда JSON-массив.
                return GroupsToNode(Groups.Normalize(node));
            case "window_positions":
                return NormalizePositions(node);
            default:
                return null;
        }
    }

    /// <summary>Значение поля по умолчанию из образца AppConfig (для восстановления после мусора).</summary>
    private static object? GetDefault(AppConfig defaults, string field)
    {
        return field switch
        {
            "workshop_path" => defaults.WorkshopPath,
            "custom_map_folder" => defaults.CustomMapFolder,
            "yandex_url" => defaults.YandexUrl,
            "collection_url" => defaults.CollectionUrl,
            "web_catalog_url" => defaults.WebCatalogUrl,
            "source_mode" => defaults.SourceMode,
            "mode_filter" => defaults.ModeFilter,
            "view_mode" => defaults.ViewMode,
            "language" => defaults.Language,
            "theme" => defaults.Theme,
            "allow_steam_api" => defaults.AllowSteamApi,
            "fetch_authors_from_pages" => defaults.FetchAuthorsFromPages,
            "size_match_min_bytes" => defaults.SizeMatchMinBytes,
            "steam_page_gap_seconds" => defaults.SteamPageGapSeconds,
            "steam_api_gap_seconds" => defaults.SteamApiGapSeconds,
            "preview_gap_seconds" => defaults.PreviewGapSeconds,
            "size_match_percent" => defaults.SizeMatchPercent,
            _ => null,
        };
    }

    /// <summary>Собирает JSON-массив групп в каноническом виде (id, name, maps).</summary>
    private static JsonArray GroupsToNode(IEnumerable<GroupModel> groups)
    {
        var array = new JsonArray();
        foreach (var group in groups)
        {
            var maps = new JsonArray();
            foreach (var pid in group.Maps)
            {
                maps.Add(JsonValue.Create(pid));
            }
            array.Add(new JsonObject
            {
                ["id"] = group.Id,
                ["name"] = group.Name,
                ["maps"] = maps,
            });
        }
        return array;
    }

    /// <summary>Собирает JSON-объект позиций окон: вид -> [x, y] либо [x, y, ширина, высота, развёрнуто].</summary>
    private static JsonObject PositionsToNode(Dictionary<string, int[]> positions)
    {
        var result = new JsonObject();
        foreach (var kind in WindowKindsInternal)
        {
            // Сохраняем только известные виды и только корректные пары; лишние ключи отбрасываются.
            if (positions.TryGetValue(kind, out var pair) && pair is { Length: >= 2 })
            {
                result[kind] = PositionToJArray(pair);
            }
        }
        return result;
    }

    /// <summary>Превращает массив координат и размеров окна в JSON-массив без лишних значений.</summary>
    private static JsonArray PositionToJArray(int[] pair)
    {
        var array = new JsonArray(JsonValue.Create(pair[0]), JsonValue.Create(pair[1]));
        if (pair.Length >= 4)
        {
            array.Add(JsonValue.Create(pair[2]));
            array.Add(JsonValue.Create(pair[3]));
            if (pair.Length >= 5)
            {
                array.Add(JsonValue.Create(pair[4]));
            }
        }
        return array;
    }

    /// <summary>
    /// Нормализует документ (плоский или секционный) в AppConfig. Отсутствующие/битые поля
    /// получают значения по умолчанию; результат не связан с исходным JSON.
    /// </summary>
    public static AppConfig Normalize(JsonNode? raw)
    {
        var fields = FlattenConfig(raw);
        var defaults = new AppConfig();
        var result = new AppConfig();
        foreach (var field in Fields)
        {
            var node = fields.TryGetValue(field, out var value) ? value : null;
            var coerced = Coerce(field, node, defaults);
            // Присваиваем нормализованное значение нужному свойству (типы уже проверены Coerce).
            switch (field)
            {
                case "workshop_path": result.WorkshopPath = coerced!.GetValue<string>(); break;
                case "custom_map_folder": result.CustomMapFolder = coerced!.GetValue<string>(); break;
                case "search_paths":
                    result.SearchPaths = coerced!.AsArray().Select(item => item!.GetValue<string>()).ToList();
                    break;
                case "excluded_search_paths":
                    result.ExcludedSearchPaths = coerced!.AsArray().Select(item => item!.GetValue<string>()).ToList();
                    break;
                case "yandex_url": result.YandexUrl = coerced!.GetValue<string>(); break;
                case "collection_url": result.CollectionUrl = coerced!.GetValue<string>(); break;
                case "source_mode": result.SourceMode = coerced!.GetValue<string>(); break;
                case "web_catalog_url": result.WebCatalogUrl = coerced!.GetValue<string>(); break;
                case "language": result.Language = coerced!.GetValue<string>(); break;
                case "theme": result.Theme = coerced!.GetValue<string>(); break;
                case "mode_filter": result.ModeFilter = coerced!.GetValue<string>(); break;
                case "view_mode": result.ViewMode = coerced!.GetValue<string>(); break;
                case "allow_steam_api": result.AllowSteamApi = coerced!.GetValue<bool>(); break;
                case "fetch_authors_from_pages": result.FetchAuthorsFromPages = coerced!.GetValue<bool>(); break;
                case "steam_page_gap_seconds": result.SteamPageGapSeconds = coerced!.GetValue<double>(); break;
                case "steam_api_gap_seconds": result.SteamApiGapSeconds = coerced!.GetValue<double>(); break;
                case "preview_gap_seconds": result.PreviewGapSeconds = coerced!.GetValue<double>(); break;
                case "size_match_percent": result.SizeMatchPercent = coerced!.GetValue<double>(); break;
                case "size_match_min_bytes": result.SizeMatchMinBytes = coerced!.GetValue<long>(); break;
                case "custom_groups":
                    // Группы уже прошли Groups.Normalize; повторно разбираем их из канонического массива.
                    result.CustomGroups = Groups.Normalize(coerced);
                    break;
                case "window_positions":
                    result.WindowPositions = ReadPositions(coerced);
                    break;
            }
        }
        // Миграция личной папки из v1.1.1 в общий список папок поиска.
        if (result.CustomMapFolder.Length > 0 && !result.SearchPaths.Contains(result.CustomMapFolder, StringComparer.OrdinalIgnoreCase))
        {
            result.SearchPaths.Add(result.CustomMapFolder);
        }
        return result;
    }

    /// <summary>Нормализует JsonElement, преобразуя его в JsonNode (документ настроек всегда объект).</summary>
    public static AppConfig Normalize(JsonElement raw)
    {
        JsonNode? node = null;
        try
        {
            node = JsonNode.Parse(raw.GetRawText());
        }
        catch (JsonException)
        {
            // Битый/непригодный элемент трактуем как пустой документ - все значения по умолчанию.
            node = null;
        }
        return Normalize(node);
    }

    /// <summary>
    /// Нормализует типизированные настройки: собирает плоский JSON из текущих значений
    /// и прогоняет через ту же проверку, что и документ с диска.
    /// </summary>
    public static AppConfig Normalize(AppConfig config)
    {
        var raw = new JsonObject
        {
            ["workshop_path"] = config.WorkshopPath,
            ["custom_map_folder"] = config.CustomMapFolder,
            ["search_paths"] = new JsonArray((config.SearchPaths ?? new List<string>())
                .Select(value => (JsonNode?)JsonValue.Create(PathStandard.Normalize(value))).ToArray()),
            ["excluded_search_paths"] = new JsonArray((config.ExcludedSearchPaths ?? new List<string>())
                .Select(value => (JsonNode?)JsonValue.Create(PathStandard.Normalize(value))).ToArray()),
            ["yandex_url"] = config.YandexUrl,
            ["collection_url"] = config.CollectionUrl,
            ["source_mode"] = config.SourceMode,
            ["web_catalog_url"] = config.WebCatalogUrl,
            ["language"] = config.Language,
            ["theme"] = config.Theme,
            ["mode_filter"] = config.ModeFilter,
            ["view_mode"] = config.ViewMode,
            ["allow_steam_api"] = config.AllowSteamApi,
            ["fetch_authors_from_pages"] = config.FetchAuthorsFromPages,
            ["size_match_min_bytes"] = config.SizeMatchMinBytes,
        };
        // NaN/бесконечность нельзя записать в JsonValue: такое поле пропускаем - Coerce вернёт дефолт.
        if (double.IsFinite(config.SteamPageGapSeconds))
        {
            raw["steam_page_gap_seconds"] = config.SteamPageGapSeconds;
        }
        if (double.IsFinite(config.SteamApiGapSeconds))
        {
            raw["steam_api_gap_seconds"] = config.SteamApiGapSeconds;
        }
        if (double.IsFinite(config.PreviewGapSeconds))
        {
            raw["preview_gap_seconds"] = config.PreviewGapSeconds;
        }
        if (double.IsFinite(config.SizeMatchPercent))
        {
            raw["size_match_percent"] = config.SizeMatchPercent;
        }
        // Группы и позиции окон передаём как есть; Coerce сам проверит типы и отбросит мусор.
        if (config.CustomGroups is not null)
        {
            raw["custom_groups"] = GroupsToNode(config.CustomGroups);
        }
        if (config.WindowPositions is not null)
        {
            var positions = new JsonObject();
            foreach (var pair in config.WindowPositions)
            {
                if (pair.Value is { Length: >= 2 })
                {
                    positions[pair.Key] = PositionToJArray(pair.Value);
                }
            }
            raw["window_positions"] = positions;
        }
        return Normalize(raw);
    }

    /// <summary>Читает нормализованный объект позиций окон обратно в Dictionary&lt;string,int[]&gt;.</summary>
    private static Dictionary<string, int[]> ReadPositions(JsonNode? node)
    {
        var result = new Dictionary<string, int[]>(StringComparer.Ordinal);
        if (node is not JsonObject obj)
        {
            return result;
        }
        foreach (var pair in obj)
        {
            if (pair.Value is JsonArray array && array.Count >= 2
                && array[0] is JsonValue xv && xv.TryGetValue<int>(out var x)
                && array[1] is JsonValue yv && yv.TryGetValue<int>(out var y))
            {
                var values = new List<int> { x, y };
                if (array.Count >= 4 && array[2] is JsonValue wv && wv.TryGetValue<int>(out var width)
                    && array[3] is JsonValue hv && hv.TryGetValue<int>(out var height))
                {
                    values.Add(width);
                    values.Add(height);
                    if (array.Count >= 5 && array[4] is JsonValue mv && mv.TryGetValue<int>(out var maximized))
                    {
                        values.Add(maximized);
                    }
                }
                result[pair.Key] = values.ToArray();
            }
        }
        return result;
    }

    /// <summary>Значение поля AppConfig как JSON-узел для секционного документа.</summary>
    private static JsonNode? FieldValue(AppConfig cfg, string field)
    {
        return field switch
        {
            "workshop_path" => JsonValue.Create(cfg.WorkshopPath),
            "custom_map_folder" => JsonValue.Create(cfg.CustomMapFolder),
            "search_paths" => new JsonArray((cfg.SearchPaths ?? new List<string>())
                .Select(value => (JsonNode?)JsonValue.Create(PathStandard.Normalize(value))).ToArray()),
            "excluded_search_paths" => new JsonArray((cfg.ExcludedSearchPaths ?? new List<string>())
                .Select(value => (JsonNode?)JsonValue.Create(PathStandard.Normalize(value))).ToArray()),
            "yandex_url" => JsonValue.Create(cfg.YandexUrl),
            "collection_url" => JsonValue.Create(cfg.CollectionUrl),
            "source_mode" => JsonValue.Create(cfg.SourceMode),
            "web_catalog_url" => JsonValue.Create(cfg.WebCatalogUrl),
            "language" => JsonValue.Create(cfg.Language),
            "theme" => JsonValue.Create(cfg.Theme),
            "mode_filter" => JsonValue.Create(cfg.ModeFilter),
            "view_mode" => JsonValue.Create(cfg.ViewMode),
            "allow_steam_api" => JsonValue.Create(cfg.AllowSteamApi),
            "fetch_authors_from_pages" => JsonValue.Create(cfg.FetchAuthorsFromPages),
            "steam_page_gap_seconds" => JsonValue.Create(cfg.SteamPageGapSeconds),
            "steam_api_gap_seconds" => JsonValue.Create(cfg.SteamApiGapSeconds),
            "preview_gap_seconds" => JsonValue.Create(cfg.PreviewGapSeconds),
            "size_match_percent" => JsonValue.Create(cfg.SizeMatchPercent),
            "size_match_min_bytes" => JsonValue.Create(cfg.SizeMatchMinBytes),
            "custom_groups" => GroupsToNode(cfg.CustomGroups),
            "window_positions" => PositionsToNode(cfg.WindowPositions),
            _ => null,
        };
    }

    /// <summary>
    /// Строит читаемый секционный документ для settings.json. Язык справки: аргумент language,
    /// если это ru/en; затем язык самой конфигурации, если ru/en; иначе русский.
    /// </summary>
    public static JsonObject Build(AppConfig cfg, string? language = null)
    {
        // Сначала нормализуем копию, чтобы в файл никогда не попали недопустимые значения.
        var norm = Normalize(cfg);
        // Выбор языка пояснений: внешние языки (de, pt-br, ...) получают русскую справку.
        var helpLang = language is "ru" or "en" ? language : "ru";
        if (norm.Language is "ru" or "en")
        {
            helpLang = norm.Language;
        }
        var doc = new JsonObject
        {
            ["config_version"] = JsonValue.Create(AppConfig.ConfigVersion),
            ["about"] = JsonValue.Create(About[helpLang]),
        };
        // Секции идут в фиксированном порядке; значения копируются через JSON-узлы.
        foreach (var (section, fields) in Sections)
        {
            var values = new JsonObject();
            foreach (var field in fields)
            {
                values[field] = FieldValue(norm, field);
            }
            if (section == "windows")
            {
                // Публичное написание: windows.positions вместо windows.window_positions.
                doc[section] = new JsonObject { ["positions"] = values["window_positions"]!.DeepClone() };
            }
            else
            {
                doc[section] = values;
            }
        }
        // Справка _help: general - просто заголовок строкой, остальные секции - объекты с title и полями.
        var help = new JsonObject
        {
            ["general"] = JsonValue.Create(SectionTitles[helpLang]["general"]),
        };
        foreach (var (section, fields) in Sections)
        {
            if (section == "windows")
            {
                help[section] = new JsonObject
                {
                    ["title"] = JsonValue.Create(SectionTitles[helpLang]["windows"]),
                    ["positions"] = JsonValue.Create(FieldHelp[helpLang]["window_positions"]),
                };
                continue;
            }
            var part = new JsonObject { ["title"] = JsonValue.Create(SectionTitles[helpLang][section]) };
            foreach (var field in fields)
            {
                part[field] = JsonValue.Create(FieldHelp[helpLang][field]);
            }
            help[section] = part;
        }
        doc["_help"] = help;
        return doc;
    }
}
