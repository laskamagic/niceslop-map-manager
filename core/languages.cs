using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace NiceSlop.Core;

/// <summary>
/// Язык интерфейса в реестре: код, отображаемое название, таблица строк и признак встроенного языка.
/// Встроенные ru/en загружаются из внедрённого ресурса NiceSlop.locales.json;
/// внешние языки — из пользовательских файлов languages/*.json.
/// </summary>
public sealed class LanguageInfo
{
    // Код языка в нижнем регистре: ru, en, de, pt-br, ...
    public string Code { get; set; } = "";

    // Название языка для списка выбора (1–40 символов).
    public string Name { get; set; } = "";

    // Таблица строк: плоские ключи и вложенные объекты "views"/"modes".
    public JsonObject Strings { get; set; } = new();

    // true для встроенных ru/en (даже если их дополнил внешний файл).
    public bool Builtin { get; set; }

    // Источник: "builtin" либо имя файла, из которого загружен язык.
    public string Source { get; set; } = "builtin";
}

/// <summary>
/// Загрузчик и активный реестр языков интерфейса (порт старого languages.py).
/// Встроенные строки никогда не изменяются: реестр работает с глубокими копиями, а слияние
/// внешних переводов идёт поверх копии. Поиск строк: выбранный язык -> en -> ru -> ключ.
/// </summary>
public static class Languages
{
    // Имя внедрённого ресурса со встроенными таблицами (LogicalName в csproj).
    public const string BuiltinResourceName = "NiceSlop.locales.json";

    // Имена служебных файлов в папке languages.
    public const string ReadmeName = "readme.txt";
    public const string TemplateName = "_template.json";
    public const string LanguageFileExt = ".json";

    // Ограничение длины названия языка (символов Unicode).
    public const int MaxNameLength = 40;

    // Код языка: 2–16 символов, начинается с латинской буквы; буквы, цифры, '-' и '_'.
    private static readonly Regex CodeRegex = new(@"\A[A-Za-z][A-Za-z0-9_-]{1,15}\z",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    // Вложенные объекты, которые разрешено переводить как словари строк.
    private static readonly string[] NestedKeys = { "views", "modes" };

    // Отображаемые названия встроенных языков (как BUILTIN_NAMES в старом коде).
    private static readonly Dictionary<string, string> BuiltinNameMap = new(StringComparer.Ordinal)
    {
        ["ru"] = "Russian",
        ["en"] = "English",
    };

    // Порядок встроенных языков в реестре.
    private static readonly string[] BuiltinOrder = { "ru", "en" };

    // Тексты ошибок валидации внешнего файла (дословно из старого languages.py).
    private const string CodeError = "поле code должно быть строкой вида de или pt-br (2-16 латинских букв, цифр, '-' или '_')";
    private const string NameError = "поле name должно быть строкой от 1 до 40 символов";
    private const string MissingStringsError = "нет обязательного поля strings";
    private const string StringsNotObjectError = "поле strings должно быть объектом";
    private const string EmptyKeyError = "ключи strings должны быть непустыми строками";
    private const string NestedNotObjectError = "должен быть объектом со строками";
    private const string NestedKeyError = "ключи должны быть строками";
    private const string NestedValueError = "значение должно быть строкой";
    private const string ValueNotStringError = "значение должно быть строкой";

    // Замок для ленивой загрузки встроенных таблиц и замены активного реестра.
    private static readonly object Gate = new();

    // Кэш встроенных таблиц: код -> JsonObject (только чтение, не изменяется).
    private static Dictionary<string, JsonObject>? _builtinTables;

    // Активный реестр, установленный UI через SetActiveRegistry (null — только встроенные).
    private static Dictionary<string, LanguageInfo>? _active;

    // Кодировка UTF-8 без BOM и с исключением на битых байтах (как errors="strict" при чтении файла).
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    // Параметры записи JSON: отступ 2, неэкранированная кириллица (как ensure_ascii=False).
    private static readonly JsonSerializerOptions TemplateJsonOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>Отображаемые названия встроенных языков: ru -> Russian, en -> English.</summary>
    public static IReadOnlyDictionary<string, string> BuiltinNames => BuiltinNameMap;

    /// <summary>Число символов Unicode в строке (как len() в Python).</summary>
    private static int RuneCount(string text)
    {
        return text.EnumerateRunes().Count();
    }

    /// <summary>
    /// Загружает встроенные таблицы из внедрённого ресурса. Результат кэшируется; при отсутствии
    /// или порче ресурса возвращаются пустые таблицы (приложение продолжит работать с ключами).
    /// </summary>
    private static Dictionary<string, JsonObject> BuiltinTables()
    {
        lock (Gate)
        {
            if (_builtinTables is not null)
            {
                return _builtinTables;
            }
            var tables = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
            try
            {
                var assembly = typeof(Languages).Assembly;
                using var stream = assembly.GetManifestResourceStream(BuiltinResourceName);
                if (stream is not null)
                {
                    using var reader = new StreamReader(stream, new UTF8Encoding(false), detectEncodingFromByteOrderMarks: true);
                    var text = reader.ReadToEnd();
                    if (JsonNode.Parse(text) is JsonObject root)
                    {
                        foreach (var code in BuiltinOrder)
                        {
                            // Каждый встроенный язык — объект строк; всё остальное игнорируем.
                            if (root[code] is JsonObject table)
                            {
                                tables[code] = (JsonObject)table.DeepClone();
                            }
                        }
                    }
                }
            }
            catch (Exception)
            {
                // Битый/отсутствующий ресурс не должен ронять запуск: останутся пустые таблицы.
            }
            foreach (var code in BuiltinOrder)
            {
                tables.TryAdd(code, new JsonObject());
            }
            _builtinTables = tables;
            return tables;
        }
    }

    /// <summary>
    /// Возвращает новый реестр со встроенными языками ru и en (в этом порядке). Каждый элемент
    /// владеет глубокой копией строк, поэтому внешние переводы и UI не могут испортить встроенные.
    /// </summary>
    public static Dictionary<string, LanguageInfo> BuiltinRegistry()
    {
        var tables = BuiltinTables();
        var registry = new Dictionary<string, LanguageInfo>(StringComparer.Ordinal);
        foreach (var code in BuiltinOrder)
        {
            registry[code] = new LanguageInfo
            {
                Code = code,
                Name = BuiltinNameMap[code],
                // Глубокая копия: строки реестра можно безопасно сливать с внешними файлами.
                Strings = (JsonObject)tables[code].DeepClone(),
                Builtin = true,
                Source = "builtin",
            };
        }
        return registry;
    }

    /// <summary>
    /// Сливает проверенные входящие строки поверх глубокой копии base. Плоские строки заменяют
    /// старое значение; вложенные views/modes сливаются по ключам, чтобы частичный перевод
    /// сохранял непереведённые строки. Исходные объекты не изменяются.
    /// </summary>
    private static JsonObject MergeStrings(JsonObject? baseStrings, JsonObject incoming)
    {
        var merged = baseStrings is null ? new JsonObject() : (JsonObject)baseStrings.DeepClone();
        foreach (var pair in incoming)
        {
            if (pair.Value is JsonObject nestedIncoming)
            {
                // Вложенный словарь: берём копию текущего (или новый) и заменяем только строковые значения.
                var nested = merged[pair.Key] is JsonObject current
                    ? (JsonObject)current.DeepClone()
                    : new JsonObject();
                foreach (var sub in nestedIncoming)
                {
                    if (sub.Value is JsonValue subValue && subValue.TryGetValue<string>(out _))
                    {
                        nested[sub.Key] = sub.Value.DeepClone();
                    }
                }
                merged[pair.Key] = nested;
            }
            else if (pair.Value is JsonValue value && value.TryGetValue<string>(out _))
            {
                // Плоская строка просто заменяет старое значение.
                merged[pair.Key] = pair.Value.DeepClone();
            }
        }
        return merged;
    }

    /// <summary>
    /// Проверяет объект strings внешнего файла. Возвращает (true, "") либо (false, текст ошибки)
    /// с дословными русскими формулировками старого валидатора.
    /// </summary>
    private static (bool Ok, string Detail) ValidateStrings(JsonNode? node)
    {
        if (node is not JsonObject strings)
        {
            return (false, StringsNotObjectError);
        }
        foreach (var pair in strings)
        {
            // Ключ не может быть пустым (JSON-ключ всегда строка).
            if (pair.Key.Length == 0)
            {
                return (false, EmptyKeyError);
            }
            if (Array.IndexOf(NestedKeys, pair.Key) >= 0)
            {
                // views/modes обязаны быть объектами, значения внутри — только строками.
                if (pair.Value is not JsonObject nested)
                {
                    return (false, $"strings.{pair.Key} {NestedNotObjectError}");
                }
                foreach (var sub in nested)
                {
                    if (sub.Key.Length == 0)
                    {
                        return (false, $"strings.{pair.Key}: {NestedKeyError}");
                    }
                    if (sub.Value is not JsonValue subValue || !subValue.TryGetValue<string>(out _))
                    {
                        return (false, $"strings.{pair.Key}.{sub.Key}: {NestedValueError}");
                    }
                }
            }
            else if (pair.Value is not JsonValue value || !value.TryGetValue<string>(out _))
            {
                return (false, $"strings.{pair.Key}: {ValueNotStringError}");
            }
        }
        return (true, "");
    }

    /// <summary>
    /// Читает и валидирует один файл языка. Возвращает (info, error): при ошибке info == null,
    /// error — сообщение с именем файла (для журнала/списка сообщений UI).
    /// </summary>
    private static (LanguageInfo? Info, string Error) ParseLanguageFile(string path)
    {
        var fileName = Path.GetFileName(path);
        string text;
        try
        {
            // Строгое чтение UTF-8 с поддержкой BOM: битые байты считаются ошибкой чтения.
            text = File.ReadAllText(path, StrictUtf8);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or DecoderFallbackException or NotSupportedException)
        {
            return (null, $"{fileName}: не удалось прочитать файл ({error.Message})");
        }
        JsonNode? parsed;
        try
        {
            parsed = JsonNode.Parse(text);
        }
        catch (JsonException error)
        {
            return (null, $"{fileName}: некорректный JSON ({error.Message})");
        }
        if (parsed is not JsonObject data)
        {
            return (null, $"{fileName}: ожидается JSON-объект");
        }
        // Поле code: строка, прошедшая шаблон; хранимый код — в нижнем регистре.
        if (data["code"] is not JsonValue codeNode || !codeNode.TryGetValue<string>(out var rawCode))
        {
            return (null, $"{fileName}: {CodeError}");
        }
        var codeText = rawCode.Trim();
        if (!CodeRegex.IsMatch(codeText))
        {
            return (null, $"{fileName}: {CodeError}");
        }
        var code = codeText.ToLowerInvariant();
        // Поле name: строка от 1 до 40 символов Unicode после обрезки краёв.
        if (data["name"] is not JsonValue nameNode || !nameNode.TryGetValue<string>(out var rawName))
        {
            return (null, $"{fileName}: {NameError}");
        }
        var langName = rawName.Trim();
        if (langName.Length == 0 || RuneCount(langName) > MaxNameLength)
        {
            return (null, $"{fileName}: {NameError}");
        }
        // Обязательный объект strings.
        if (!data.ContainsKey("strings"))
        {
            return (null, $"{fileName}: {MissingStringsError}");
        }
        var (ok, detail) = ValidateStrings(data["strings"]);
        if (!ok)
        {
            return (null, $"{fileName}: {detail}");
        }
        // Возвращаем глубокую копию строк, чтобы реестр не зависел от разобранного документа.
        var info = new LanguageInfo
        {
            Code = code,
            Name = langName,
            Strings = (JsonObject)data["strings"]!.DeepClone(),
            Builtin = false,
            Source = fileName,
        };
        return (info, "");
    }

    /// <summary>
    /// Файлы языков в папке: только *.json, не начинающиеся с "_" или "."; сортировка по имени
    /// без учёта регистра, затем по точному имени. Отсутствующая/недоступная папка — пустой список.
    /// </summary>
    private static List<string> LanguageFiles(string languagesDir)
    {
        var files = new List<string>();
        try
        {
            if (string.IsNullOrWhiteSpace(languagesDir) || !Directory.Exists(languagesDir))
            {
                return files;
            }
            foreach (var path in Directory.EnumerateFiles(languagesDir, "*", SearchOption.TopDirectoryOnly))
            {
                var name = Path.GetFileName(path);
                // Шаблоны и служебные файлы (начинаются с "_" или ".") языками не являются.
                if (name.StartsWith('_') || name.StartsWith('.'))
                {
                    continue;
                }
                if (!string.Equals(Path.GetExtension(name), LanguageFileExt, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                files.Add(path);
            }
            files.Sort((a, b) =>
            {
                var left = Path.GetFileName(a);
                var right = Path.GetFileName(b);
                var byLower = StringComparer.Ordinal.Compare(left.ToLowerInvariant(), right.ToLowerInvariant());
                return byLower != 0 ? byLower : StringComparer.Ordinal.Compare(left, right);
            });
        }
        catch (Exception)
        {
            // Недоступная папка равносильна отсутствию внешних языков.
        }
        return files;
    }

    /// <summary>
    /// Загружает встроенные языки и все внешние *.json из папки. Возвращает (registry, messages).
    /// Сначала идут встроенные ru, en, затем новые внешние языки в порядке имён файлов. Валидный
    /// файл с уже существующим кодом заменяет название и сливает строки поверх существующих,
    /// не меняя позицию в реестре. Невалидные файлы пропускаются с сообщением.
    /// </summary>
    public static (Dictionary<string, LanguageInfo> Registry, List<string> Messages) LoadLanguages(string languagesDir)
    {
        var registry = BuiltinRegistry();
        var messages = new List<string>();
        foreach (var path in LanguageFiles(languagesDir))
        {
            var (info, error) = ParseLanguageFile(path);
            if (info is null)
            {
                // Ошибки собираем для журнала; остальные языки продолжают работать.
                messages.Add(error);
                continue;
            }
            if (registry.TryGetValue(info.Code, out var existing))
            {
                // Переопределение встроенного или ранее загруженного языка: позиция сохраняется,
                // Builtin не меняется (ru/en остаются встроенными), source — имя файла.
                existing.Name = info.Name;
                existing.Strings = MergeStrings(existing.Strings, info.Strings);
                existing.Source = info.Source;
            }
            else
            {
                registry[info.Code] = info;
            }
        }
        return (registry, messages);
    }

    // Текст readme.txt в папке languages (новый бренд; файл создаётся, только если его нет).
    private const string ReadmeText =
        "Языки интерфейса NiceSlop: map manager\n" +
        "=================================\n" +
        "\n" +
        "В этой папке лежат пользовательские языки интерфейса.\n" +
        "Один язык - один файл JSON. Файл readme.txt языком не является.\n" +
        "\n" +
        "Как добавить язык:\n" +
        "1. Скопируйте файл _template.json и назовите копию кодом языка,\n" +
        "   например de.json или pt-br.json.\n" +
        "2. В копии укажите \"code\" (тот же код, что в имени файла) и \"name\" -\n" +
        "   название языка, которое вы увидите в настройках (от 1 до 40 символов).\n" +
        "3. Переведите строки в объекте \"strings\". Вложенные объекты \"views\" и\n" +
        "   \"modes\" переводятся так же, как обычные строки.\n" +
        "4. Сохраните файл в кодировке UTF-8, откройте настройки NiceSlop: map manager заново\n" +
        "   (или перезапустите программу) - новый язык появится в списке.\n" +
        "\n" +
        "Правила:\n" +
        "- Один файл - один язык. Файлы, имена которых начинаются с \"_\" или \".\",\n" +
        "  программа игнорирует: это шаблоны и служебные файлы.\n" +
        "- Код языка: от 2 до 16 символов, начинается с латинской буквы; допустимы\n" +
        "  латинские буквы, цифры, \"-\" и \"_\" (например: de, pt-br, zh_cn).\n" +
        "- Название языка: строка от 1 до 40 символов.\n" +
        "- Сохраняйте фигурные подстановки вроде {name}, {n}, {path} - программа\n" +
        "  заменит их сама. Не удаляйте и не переименовывайте их.\n" +
        "- Можно перевести только часть строк: недостающие строки берутся из\n" +
        "  английского, затем из русского, а если строки нет нигде - показывается\n" +
        "  её ключ.\n" +
        "- Если в файле ошибка JSON или неверная структура, файл пропускается,\n" +
        "  а причина пишется в журнал. Остальные языки продолжают работать.\n" +
        "- Файл с кодом ru или en дополняет или заменяет встроенный язык: имя и\n" +
        "  переведённые строки берутся из файла, недостающие остаются встроенными.\n" +
        "  Встроенные языки удалить нельзя.\n" +
        "- Чтобы увидеть новый язык, откройте настройки заново или перезапустите\n" +
        "  программу: файлы читаются при запуске и при открытии настроек.\n";

    /// <summary>
    /// Создаёт папку языков, readme.txt и _template.json, если их ещё нет (существующие файлы
    /// никогда не перезаписываются). Шаблон строится из встроенной английской таблицы.
    /// Возвращает имена созданных файлов (пусто, если всё уже было).
    /// </summary>
    public static List<string> EnsureLanguageFiles(string languagesDir)
    {
        var created = new List<string>();
        Directory.CreateDirectory(languagesDir);
        // readme.txt — только если отсутствует.
        var readme = Path.Combine(languagesDir, ReadmeName);
        if (!File.Exists(readme))
        {
            File.WriteAllText(readme, ReadmeText, new UTF8Encoding(false));
            created.Add(ReadmeName);
        }
        // Шаблон перевода: код-заглушка xx, название "Your language" и копия английских строк.
        var template = Path.Combine(languagesDir, TemplateName);
        if (!File.Exists(template))
        {
            var english = BuiltinRegistry()["en"].Strings;
            var document = new JsonObject
            {
                ["code"] = "xx",
                ["name"] = "Your language",
                ["strings"] = english.DeepClone(),
            };
            var text = document.ToJsonString(TemplateJsonOptions) + "\n";
            File.WriteAllText(template, text, new UTF8Encoding(false));
            created.Add(TemplateName);
        }
        return created;
    }

    /// <summary>Устанавливает активный реестр для Lookup/Tr/ModeLabel; null — использовать только встроенные таблицы.</summary>
    public static void SetActiveRegistry(Dictionary<string, LanguageInfo>? registry)
    {
        lock (Gate)
        {
            _active = registry;
        }
    }

    /// <summary>Возвращает активный реестр, установленный UI (или null, если он не задан).</summary>
    public static Dictionary<string, LanguageInfo>? GetActiveRegistry()
    {
        lock (Gate)
        {
            return _active;
        }
    }

    /// <summary>
    /// Таблица строк для кода: сначала активный реестр, затем встроенная таблица. Для внешних
    /// кодов при наличии активного реестра встроенной таблицы нет (источник истины — реестр).
    /// Если запись реестра для ru/en отсутствует или пуста, используется встроенная таблица.
    /// </summary>
    private static JsonObject? TableFor(string? code, Dictionary<string, LanguageInfo>? registry)
    {
        if (string.IsNullOrEmpty(code))
        {
            return null;
        }
        if (registry is not null)
        {
            if (registry.TryGetValue(code, out var entry) && entry?.Strings is not null)
            {
                return entry.Strings;
            }
            // Для внешних кодов при активном реестре fallback на встроенные таблицы не делаем.
            if (code != "en" && code != "ru")
            {
                return null;
            }
        }
        var tables = BuiltinTables();
        return tables.TryGetValue(code, out var table) ? table : null;
    }

    /// <summary>Строковое значение ключа из таблицы; вложенные объекты и не-строки игнорируются.</summary>
    private static string? LookupIn(JsonObject? table, string key)
    {
        if (table is not null && table.TryGetPropertyValue(key, out var node)
            && node is JsonValue value && value.TryGetValue<string>(out var text))
        {
            return text;
        }
        return null;
    }

    /// <summary>
    /// Строка для языка и ключа; если её нет нигде — сам ключ. Цепочка: выбранный язык ->
    /// встроенный английский -> встроенный русский -> ключ. Вложенные views/modes здесь не
    /// возвращаются (для режимов есть ModeLabel).
    /// </summary>
    public static string Lookup(string? lang, string key)
    {
        key ??= "";
        Dictionary<string, LanguageInfo>? registry;
        lock (Gate)
        {
            registry = _active;
        }
        // Три попытки в фиксированном порядке; пустой код языка просто пропускается.
        foreach (var code in new[] { lang, "en", "ru" })
        {
            if (string.IsNullOrEmpty(code))
            {
                continue;
            }
            var table = TableFor(code, registry);
            var value = LookupIn(table, key);
            if (value is not null)
            {
                return value;
            }
        }
        return key;
    }

    /// <summary>Перевод ключа без аргументов (плейсхолдеры, если они есть в строке, остаются как есть).</summary>
    public static string Tr(string? lang, string key)
    {
        return Lookup(lang, key);
    }

    /// <summary>
    /// Перевод ключа с подстановкой аргументов: Tr(lang, "log_x", ("name", title), ("n", 3)).
    /// Лишние аргументы игнорируются, отсутствующие плейсхолдеры остаются в тексте.
    /// </summary>
    public static string Tr(string? lang, string key, params (string Key, object? Value)[] args)
    {
        var template = Lookup(lang, key);
        if (args is null || args.Length == 0)
        {
            return template;
        }
        var values = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var (name, value) in args)
        {
            if (name is not null)
            {
                // При повторе имени побеждает последнее значение (как в словаре).
                values[name] = value;
            }
        }
        return Format(template, values);
    }

    /// <summary>Перевод ключа с подстановкой из готового словаря (null — без подстановки).</summary>
    public static string Tr(string? lang, string key, IReadOnlyDictionary<string, object?>? args)
    {
        var template = Lookup(lang, key);
        return args is null ? template : Format(template, args);
    }

    // Шаблон плейсхолдера: {name}, где name — латинский идентификатор. Фигурные скобки JSON
    // (с кавычками, двоеточиями, переводами строк) под этот шаблон не подходят и не трогаются.
    private static readonly Regex PlaceholderRegex = new(@"\{([A-Za-z_][A-Za-z0-9_]*)\}",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    /// <summary>Строковое представление значения аргумента для подстановки (инвариантная культура).</summary>
    private static string FormatValue(object? value)
    {
        return value switch
        {
            null => "",
            string text => text,
            bool flag => flag ? "True" : "False",
            IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture) ?? "",
            _ => value.ToString() ?? "",
        };
    }

    /// <summary>
    /// Заменяет в шаблоне токены {name} значениями из словаря. Отсутствующие в словаре токены
    /// остаются как есть (в отличие от Python .format, который бросил бы исключение); лишние
    /// значения игнорируются. null-словарь возвращает шаблон без изменений.
    /// </summary>
    public static string Format(string template, IReadOnlyDictionary<string, object?>? values)
    {
        if (string.IsNullOrEmpty(template) || values is null || values.Count == 0)
        {
            return template ?? "";
        }
        return PlaceholderRegex.Replace(template, match =>
        {
            var name = match.Groups[1].Value;
            // Если значение не передано — оставляем исходный текст токена.
            return values.TryGetValue(name, out var value) ? FormatValue(value) : match.Value;
        });
    }

    /// <summary>
    /// Отображаемое название режима (ALL/ZE/ZM/MG/OTHER) из вложенного объекта modes;
    /// цепочка языков та же (выбранный -> en -> ru), при отсутствии — сам ключ.
    /// </summary>
    public static string ModeLabel(string? lang, string key)
    {
        key ??= "";
        Dictionary<string, LanguageInfo>? registry;
        lock (Gate)
        {
            registry = _active;
        }
        foreach (var code in new[] { lang, "en", "ru" })
        {
            if (string.IsNullOrEmpty(code))
            {
                continue;
            }
            var table = TableFor(code, registry);
            if (table is not null && table["modes"] is JsonObject modes
                && modes.TryGetPropertyValue(key, out var node)
                && node is JsonValue value && value.TryGetValue<string>(out var text))
            {
                return text;
            }
        }
        return key;
    }
}
