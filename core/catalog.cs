using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace NiceSlop.Core;

/// <summary>
/// Ошибка каталога: ссылка доступна, но её содержимое не годится (пусто, слишком большой файл,
/// битый JSON, не найдено ни одной карты). Текст сообщения - код/пояснение, как в старом CatalogError.
/// </summary>
public sealed class CatalogError : Exception
{
    public CatalogError(string message) : base(message)
    {
    }
}

/// <summary>
/// Разбор публичных веб-каталогов карт (порт старого catalog.py). Каталог - обычный текстовый
/// файл на статическом хостинге; поддерживаются JSON, простой текст и HTML со ссылками на zip.
/// Никакого входа в Steam и специфичных для сайта клиентов не требуется.
/// </summary>
public static class Catalog
{
    // Максимальный допустимый размер каталога - 8 МБ (в байтах UTF-8).
    public const long MaxCatalogBytes = 8L * 1024 * 1024;

    // ID карты Workshop: не менее шести цифр.
    private static readonly Regex IdRegex = new(@"\A\d{6,}\z", RegexOptions.CultureInvariant | RegexOptions.Compiled);

    // ID карты Source 1 в личном веб-каталоге: имя BSP без расширения.
    private static readonly Regex GameIdRegex = new(@"\A[A-Za-z0-9_.-]{3,80}\z", RegexOptions.CultureInvariant | RegexOptions.Compiled);

    // Имя zip-файла, начинающееся с ID карты: "3070290043_ze_map.zip" -> ID 3070290043.
    private static readonly Regex ZipRegex = new(@"\A(\d{6,}).*\.zip\z",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    // URL http(s) внутри строки (для TXT с Markdown/списками).
    private static readonly Regex UrlRegex = new(@"https?://[^\s<>""']+",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    // Явная строка TXT: "<id> <url>" с разделителем из пробела, |, запятой, ; или табуляции.
    private static readonly Regex ExplicitLineRegex = new(@"\A(\d{6,})\s*[|,;\t ]+\s*(https?://\S+)\s*\z",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    // Поиск href в HTML: двойные кавычки, одинарные кавычки или значение без кавычек.
    private static readonly Regex HrefRegex = new(@"href\s*=\s*(?:""([^""]+)""|'([^']+)'|([^\s>]+))",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    // Признак HTML-страницы со ссылками: тег <a ... href=.
    private static readonly Regex AnchorRegex = new(@"<a\b[^>]*\bhref\s*=",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    // Необязательные поля метаданных, которые каталог может нести вместе со ссылкой.
    private static readonly string[] MetaFields = { "title", "map_name", "author", "tags", "preview_url", "mode" };

    /// <summary>Очищает значение как URL: строка, HTML-декодирование, обрезка кавычек и угловых скобок.</summary>
    private static string CleanUrl(object? value)
    {
        var text = PyStr(value).Trim();
        text = WebUtility.HtmlDecode(text);
        // strip("<>\"' ") в старом коде снимает только эти символы с обоих краёв.
        return text.Trim(' ', '<', '>', '"', '\'');
    }

    /// <summary>Превращает URL в абсолютный http(s); относительные ссылки разрешаются от baseUrl. Иначе "".</summary>
    private static string PublicUrl(object? url, string baseUrl = "")
    {
        var cleaned = CleanUrl(url);
        if (cleaned.Length == 0)
        {
            return "";
        }
        Uri? absolute = null;
        // 1. Полный абсолютный http(s) URL разбирается сам по себе.
        if (Uri.TryCreate(cleaned, UriKind.Absolute, out var direct)
            && (direct.Scheme == Uri.UriSchemeHttp || direct.Scheme == Uri.UriSchemeHttps))
        {
            absolute = direct;
        }
        else if (!string.IsNullOrEmpty(baseUrl)
                 && Uri.TryCreate(baseUrl, UriKind.Absolute, out var baseUri)
                 && Uri.TryCreate(baseUri, cleaned, out var combined))
        {
            // 2. Относительная ссылка (включая //host/path) разрешается от адреса каталога.
            absolute = combined;
        }
        if (absolute is null || string.IsNullOrEmpty(absolute.Host)
            || (absolute.Scheme != Uri.UriSchemeHttp && absolute.Scheme != Uri.UriSchemeHttps))
        {
            return "";
        }
        return absolute.AbsoluteUri;
    }

    /// <summary>Строковое представление значения примерно как str() в Python (для URL и метаданных).</summary>
    private static string PyStr(object? value)
    {
        return value switch
        {
            null => "",
            string text => text,
            bool flag => flag ? "True" : "False",
            long number => number.ToString(CultureInfo.InvariantCulture),
            int number => number.ToString(CultureInfo.InvariantCulture),
            double number => number.ToString(CultureInfo.InvariantCulture),
            JsonValue node => NodeToScalar(node) switch
            {
                string text => text,
                bool flag => flag ? "True" : "False",
                long number => number.ToString(CultureInfo.InvariantCulture),
                double number => number.ToString(CultureInfo.InvariantCulture),
                _ => "",
            },
            _ => value.ToString() ?? "",
        };
    }

    /// <summary>Превращает JSON-узел в простое значение: строку, long, double, bool или null.</summary>
    private static object? NodeToScalar(JsonNode? node)
    {
        if (node is not JsonValue value)
        {
            return null;
        }
        if (value.TryGetValue<bool>(out var flag))
        {
            return flag;
        }
        if (value.TryGetValue<string>(out var text))
        {
            return text;
        }
        if (value.TryGetValue<long>(out var integer))
        {
            return integer;
        }
        if (value.TryGetValue<double>(out var number))
        {
            return number;
        }
        return null;
    }

    /// <summary>Проверка "истинности" значения по правилам Python: null/0/""/false/пустые коллекции - ложь.</summary>
    private static bool Truthy(JsonNode? node)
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
        var scalar = NodeToScalar(node);
        return scalar switch
        {
            null => false,
            bool flag => flag,
            string text => text.Length > 0,
            long number => number != 0,
            int number => number != 0,
            double number => number != 0,
            _ => true,
        };
    }

    /// <summary>Берёт первое "истинное" значение из перечисленных полей JSON-объекта (аналог a or b or c).</summary>
    private static JsonNode? FirstTruthy(JsonObject obj, params string[] names)
    {
        foreach (var name in names)
        {
            if (obj.TryGetPropertyValue(name, out var value) && Truthy(value))
            {
                return value;
            }
        }
        return null;
    }

    /// <summary>
    /// Время в unix-секундах из числа/строки/ISO-даты. Миллисекунды (&gt; 10^10) делятся на 1000;
    /// ноль, пустое значение, bool и мусор дают null. ISO-строки без зоны считаются локальным временем.
    /// </summary>
    private static long? Timestamp(object? value)
    {
        if (value is null || value is bool)
        {
            return null;
        }
        if (value is string s && s.Trim().Length == 0)
        {
            return null;
        }
        if (value is long or int or double or float or decimal)
        {
            double numeric;
            try
            {
                numeric = Convert.ToDouble(value, CultureInfo.InvariantCulture);
            }
            catch (Exception)
            {
                return null;
            }
            if (double.IsNaN(numeric) || double.IsInfinity(numeric))
            {
                return null;
            }
            var number = (long)numeric;
            // Миллисекунды переводим в секунды (целочисленное деление, как в старом коде).
            if (number > 10_000_000_000L)
            {
                number /= 1000;
            }
            return number > 0 ? number : null;
        }
        var text = PyStr(value).Trim();
        if (text.Length == 0)
        {
            return null;
        }
        // Сначала пробуем как число (в том числе "1760000000" или "1760000000000").
        if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsedNumber))
        {
            return Timestamp(parsedNumber);
        }
        // Затем как ISO-дату; Z заменяется на +00:00, как в старом коде.
        var iso = text.Replace("Z", "+00:00", StringComparison.OrdinalIgnoreCase);
        if (DateTimeOffset.TryParse(iso, CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeLocal | DateTimeStyles.AllowWhiteSpaces, out var moment))
        {
            try
            {
                return moment.ToUnixTimeSeconds();
            }
            catch (ArgumentOutOfRangeException)
            {
                return null;
            }
        }
        return null;
    }

    /// <summary>Размер в байтах: int(float(str(value))) с удалением пробелов и запятых; ошибки -> 0.</summary>
    private static long Integer(object? value)
    {
        if (value is null || value is bool)
        {
            // str(True) = "True" не парсится как число, поэтому bool даёт ноль.
            return 0;
        }
        try
        {
            if (value is long or int or double or float or decimal)
            {
                var d = Convert.ToDouble(value, CultureInfo.InvariantCulture);
                if (double.IsNaN(d) || double.IsInfinity(d) || d < 0)
                {
                    return 0;
                }
                return (long)d;
            }
            var text = PyStr(value).Replace(" ", "").Replace(",", "");
            if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number)
                || double.IsNaN(number) || double.IsInfinity(number))
            {
                return 0;
            }
            return number <= 0 ? 0 : (long)Math.Min(number, long.MaxValue);
        }
        catch (Exception)
        {
            return 0;
        }
    }

    /// <summary>Имя файла из URL (последний сегмент пути, декодированный); иначе "download.zip".</summary>
    private static string PrettyName(string url)
    {
        try
        {
            if (Uri.TryCreate(url, UriKind.Absolute, out var uri))
            {
                var path = uri.AbsolutePath;
                var slash = path.LastIndexOf('/');
                var segment = slash >= 0 ? path[(slash + 1)..] : path;
                var name = Uri.UnescapeDataString(segment);
                return name.Length > 0 ? name : "download.zip";
            }
        }
        catch (Exception)
        {
            // Некорректный URL/percent-encoding - используем запасное имя.
        }
        return "download.zip";
    }

    /// <summary>Добавляет запись в результат: ID из 6+ цифр; при дубле побеждает более свежий modified.</summary>
    private static void Add(Dictionary<string, CloudEntry> output, string pid, CloudEntry entry)
    {
        var game = (entry.Game ?? "").Trim().ToLowerInvariant();
        string key;
        if (game is MapGames.Css or MapGames.Csgo)
        {
            if (!GameIdRegex.IsMatch(pid))
            {
                return;
            }
            entry.Game = game;
            key = game + ":" + pid.ToLowerInvariant();
        }
        else if (IdRegex.IsMatch(pid))
        {
            key = pid;
        }
        else
        {
            return;
        }
        if (!output.TryGetValue(key, out var old) || (entry.Modified ?? 0) > (old.Modified ?? 0))
        {
            output[key] = entry;
        }
    }

    /// <summary>
    /// Создаёт запись каталога из строки-источника и необязательных метаданных. Возвращает null,
    /// если URL не является http(s). Поля соответствуют CloudEntry (source="web").
    /// </summary>
    private static CloudEntry? MakeEntry(string pid, object? url, string baseUrl, JsonObject? raw = null, string name = "")
    {
        var absolute = PublicUrl(url, baseUrl);
        if (absolute.Length == 0)
        {
            return null;
        }
        raw ??= new JsonObject();
        var game = PyStr(NodeToScalar(FirstTruthy(raw, "game"))).Trim().ToLowerInvariant();
        if (game is not (MapGames.Css or MapGames.Csgo))
        {
            game = "";
        }
        // Имя: name -> file -> имя из аргумента -> имя файла из URL; края обрезаются.
        var nameNode = FirstTruthy(raw, "name", "file");
        var fileName = PyStr(nameNode is null ? null : NodeToScalar(nameNode)).Trim();
        if (fileName.Length == 0)
        {
            fileName = name.Trim();
        }
        if (fileName.Length == 0)
        {
            fileName = PrettyName(absolute);
        }
        var entry = new CloudEntry
        {
            Source = "web",
            Game = game.Length > 0 ? game : null,
            Path = "/" + PrettyName(absolute),
            Url = absolute,
            Name = fileName,
            Size = Integer(NodeToScalar(FirstTruthy(raw, "size", "bytes"))),
            Modified = Timestamp(NodeToScalar(FirstTruthy(raw, "modified", "updated", "time_updated", "timestamp"))),
        };
        // Метаданные переносим, только если они непустые; mode и preview_url дополнительно проверяются.
        foreach (var field in MetaFields)
        {
            if (!raw.TryGetPropertyValue(field, out var fieldNode) || fieldNode is null)
            {
                continue;
            }
            var text = PyStr(NodeToScalar(fieldNode)).Trim();
            if (text.Length == 0)
            {
                continue;
            }
            if (field == "mode")
            {
                // Каталог может прислать старые ключи KZ/BHOP/MG/COOP: приводим их к новым.
                var mode = Core.NormalizeMode(text);
                if (mode.Length == 0)
                {
                    continue;
                }
                entry.Mode = mode;
            }
            else if (field == "preview_url")
            {
                var preview = PublicUrl(text, baseUrl);
                if (preview.Length == 0)
                {
                    continue;
                }
                entry.PreviewUrl = preview;
            }
            else
            {
                AssignMeta(entry, field, text);
            }
        }
        // Соавторы переносятся только из массива; каждый элемент приводится к строке и обрезается.
        if (raw["coauthors"] is JsonArray coauthors)
        {
            var list = new List<string>();
            foreach (var item in coauthors)
            {
                var text = PyStr(NodeToScalar(item)).Trim();
                if (text.Length > 0)
                {
                    list.Add(text);
                }
            }
            entry.Coauthors = list;
        }
        return entry;
    }

    /// <summary>Присваивает строковое метаданное поле записи каталога по имени поля.</summary>
    private static void AssignMeta(CloudEntry entry, string field, string text)
    {
        switch (field)
        {
            case "title": entry.Title = text; break;
            case "map_name": entry.MapName = text; break;
            case "author": entry.Author = text; break;
            case "tags": entry.Tags = text; break;
        }
    }

    /// <summary>Разбор JSON-каталога: список, {maps:[...]}, {items:[...]}, {maps:{...}} или компактный {id:url}.</summary>
    private static Dictionary<string, CloudEntry> JsonEntries(JsonNode? payload, string baseUrl)
    {
        var output = new Dictionary<string, CloudEntry>(StringComparer.Ordinal);
        JsonArray items;
        if (payload is JsonArray list)
        {
            // Формат 1: просто массив карт.
            items = list;
        }
        else if (payload is JsonObject root && root["maps"] is JsonArray mapsList)
        {
            // Формат 2: {"maps": [...]}.
            items = mapsList;
        }
        else if (payload is JsonObject rootItems && rootItems["items"] is JsonArray itemsList)
        {
            // Формат 3: {"items": [...]}.
            items = itemsList;
        }
        else if (payload is JsonObject rootMaps && rootMaps["maps"] is JsonObject mapsObject)
        {
            // Формат 4: {"maps": {"id": {...} | "url", ...}}.
            items = new JsonArray();
            foreach (var pair in mapsObject)
            {
                items.Add(MergeIdInto(pair.Key, pair.Value));
            }
        }
        else if (payload is JsonObject compact)
        {
            // Формат 5: компактный {"3070290043": "https://.../3070290043.zip", ...}.
            items = new JsonArray();
            foreach (var pair in compact)
            {
                if (pair.Key.Length > 0 && pair.Key.All(char.IsDigit))
                {
                    items.Add(MergeIdInto(pair.Key, pair.Value));
                }
            }
        }
        else
        {
            throw new CatalogError("JSON catalog must contain a list of maps");
        }

        foreach (var item in items)
        {
            JsonObject raw;
            if (item is JsonValue itemValue && itemValue.TryGetValue<string>(out var urlOnly))
            {
                // Строка в массиве - просто ссылка без ID; ID попробуем взять из имени zip.
                raw = new JsonObject { ["url"] = urlOnly };
            }
            else if (item is JsonObject itemObject)
            {
                raw = itemObject;
            }
            else
            {
                continue;
            }
            // ID ищем в id / workshop_id / publishedfileid.
            var pid = "";
            foreach (var idField in new[] { "id", "workshop_id", "publishedfileid" })
            {
                if (raw.TryGetPropertyValue(idField, out var idNode) && idNode is not null)
                {
                    var candidate = PyStr(NodeToScalar(idNode)).Trim();
                    if (candidate.Length > 0)
                    {
                        pid = candidate;
                        break;
                    }
                }
            }
            var rawGame = PyStr(NodeToScalar(FirstTruthy(raw, "game"))).Trim().ToLowerInvariant();
            if (rawGame is MapGames.Css or MapGames.Csgo && pid.StartsWith(rawGame + ":", StringComparison.OrdinalIgnoreCase))
            {
                pid = pid[(rawGame.Length + 1)..];
            }
            // URL ищем в url / download_url / href / link (первое непустое).
            var url = FirstTruthy(raw, "url", "download_url", "href", "link");
            object? urlValue = url is null ? "" : NodeToScalar(url) ?? "";
            if (pid.Length == 0)
            {
                // ID не указан - пробуем имя (name) или имя файла из URL; шаблон "<id>...zip".
                var nameNode = FirstTruthy(raw, "name");
                var name = nameNode is null ? "" : PyStr(NodeToScalar(nameNode)).Trim();
                if (name.Length == 0)
                {
                    name = PrettyName(PyStr(urlValue));
                }
                var match = ZipRegex.Match(name);
                pid = match.Success ? match.Groups[1].Value : "";
            }
            var entry = MakeEntry(pid, urlValue, baseUrl, raw);
            if (entry is not null)
            {
                Add(output, pid, entry);
            }
        }
        return output;
    }

    /// <summary>
    /// Собирает элемент {"id": key, ...value} для словарных форматов: если value - объект,
    /// его поля перекрывают id (как { "id": key, **value } в Python); иначе value становится url.
    /// </summary>
    private static JsonNode MergeIdInto(string key, JsonNode? value)
    {
        var merged = new JsonObject { ["id"] = key };
        if (value is JsonObject valueObject)
        {
            foreach (var pair in valueObject)
            {
                merged[pair.Key] = pair.Value?.DeepClone();
            }
        }
        else
        {
            merged["url"] = value?.DeepClone();
        }
        return merged;
    }

    /// <summary>HTML-каталог: ссылки href на zip-файлы, имя которых начинается с ID карты.</summary>
    private static Dictionary<string, CloudEntry> HrefEntries(string text, string baseUrl)
    {
        var output = new Dictionary<string, CloudEntry>(StringComparer.Ordinal);
        foreach (Match match in HrefRegex.Matches(text))
        {
            // Берём первую непустую группу: двойные кавычки, одинарные или без кавычек.
            var href = "";
            for (var group = 1; group <= 3; group++)
            {
                if (match.Groups[group].Success)
                {
                    href = match.Groups[group].Value;
                    break;
                }
            }
            var absolute = PublicUrl(href, baseUrl);
            if (absolute.Length == 0)
            {
                continue;
            }
            var name = PrettyName(absolute);
            var found = ZipRegex.Match(name);
            if (!found.Success)
            {
                continue;
            }
            var entry = MakeEntry(found.Groups[1].Value, absolute, baseUrl, name: name);
            if (entry is not null)
            {
                Add(output, found.Groups[1].Value, entry);
            }
        }
        return output;
    }

    /// <summary>Текстовый каталог: строки "&lt;id&gt; &lt;url&gt;" либо URL-only (в т.ч. в Markdown-обёртке).</summary>
    private static Dictionary<string, CloudEntry> TextEntries(string text, string baseUrl)
    {
        var output = new Dictionary<string, CloudEntry>(StringComparer.Ordinal);
        foreach (var rawLine in SplitLines(text))
        {
            // Обрезаем пробелы и BOM в начале строки; пустые строки и комментарии (#, //) пропускаем.
            var line = rawLine.Trim().TrimStart('\uFEFF');
            if (line.Length == 0 || line.StartsWith('#') || line.StartsWith("//", StringComparison.Ordinal))
            {
                continue;
            }
            var explicitMatch = ExplicitLineRegex.Match(line);
            if (explicitMatch.Success)
            {
                // Явный формат: слева ID, справа ссылка.
                var entry = MakeEntry(explicitMatch.Groups[1].Value, explicitMatch.Groups[2].Value, baseUrl);
                if (entry is not null)
                {
                    Add(output, explicitMatch.Groups[1].Value, entry);
                }
                continue;
            }
            // Иначе ищем в строке все URL и снимаем безвредную пунктуацию Markdown/списков.
            foreach (Match match in UrlRegex.Matches(line))
            {
                var url = match.Value.TrimEnd('.', ',', ';', ')', ']', '}');
                var absolute = PublicUrl(url, baseUrl);
                if (absolute.Length == 0)
                {
                    continue;
                }
                var name = PrettyName(absolute);
                var found = ZipRegex.Match(name);
                if (!found.Success)
                {
                    continue;
                }
                var entry = MakeEntry(found.Groups[1].Value, absolute, baseUrl, name: name);
                if (entry is not null)
                {
                    Add(output, found.Groups[1].Value, entry);
                }
            }
        }
        return output;
    }

    /// <summary>Разбивает текст на строки по \r\n, \r и \n (аналог str.splitlines для наших форматов).</summary>
    internal static List<string> SplitLines(string text)
    {
        var lines = new List<string>();
        var start = 0;
        for (var i = 0; i < text.Length; i++)
        {
            var ch = text[i];
            if (ch != '\r' && ch != '\n')
            {
                continue;
            }
            lines.Add(text[start..i]);
            // Для \r\n пропускаем \n, чтобы не получить лишнюю пустую строку.
            if (ch == '\r' && i + 1 < text.Length && text[i + 1] == '\n')
            {
                i++;
            }
            start = i + 1;
        }
        if (start < text.Length)
        {
            lines.Add(text[start..]);
        }
        return lines;
    }

    /// <summary>
    /// Разбирает текст каталога (JSON, TXT или HTML) и возвращает словарь {ID карты: CloudEntry}.
    /// Бросает CatalogError("catalog is empty" | "catalog is too large" | "invalid JSON catalog: ..." |
    /// "JSON catalog must contain a list of maps" | "no maps found in catalog").
    /// </summary>
    public static Dictionary<string, CloudEntry> ParseWebCatalog(string? text, string baseUrl = "")
    {
        // BOM снимаем до Trim, как в старом коде: lstrip("\ufeff").strip().
        var content = (text ?? "").TrimStart('\uFEFF').Trim();
        if (content.Length == 0)
        {
            throw new CatalogError("catalog is empty");
        }
        // Ограничение считаем в байтах UTF-8, как и старый код.
        if (Encoding.UTF8.GetByteCount(content) > MaxCatalogBytes)
        {
            throw new CatalogError("catalog is too large");
        }

        Dictionary<string, CloudEntry> entries;
        if (content[0] == '[' || content[0] == '{')
        {
            JsonNode? payload;
            try
            {
                payload = JsonNode.Parse(content);
            }
            catch (JsonException error)
            {
                throw new CatalogError($"invalid JSON catalog: {error.Message}");
            }
            entries = JsonEntries(payload, baseUrl);
        }
        else if (AnchorRegex.IsMatch(content))
        {
            // Есть тег <a ... href=...> - разбираем как HTML-страницу.
            entries = HrefEntries(content, baseUrl);
        }
        else
        {
            // Всё остальное - построчный текстовый каталог.
            entries = TextEntries(content, baseUrl);
        }
        if (entries.Count == 0)
        {
            throw new CatalogError("no maps found in catalog");
        }
        return entries;
    }
}
