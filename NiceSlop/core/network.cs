using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace NiceSlop.Core;

/// <summary>
/// Фабрика HTTP-клиентов приложения. Все запросы идут с User-Agent "NiceSlop: map manager/v1.1.3"
/// и заголовком Accept-Language; общий клиент можно использовать из любых потоков,
/// но нельзя освобождать (dispose) - он живёт до конца процесса.
/// </summary>
public static class Networking
{
    // Общий клиент создаётся лениво и потокобезопасно при первом обращении.
    private static readonly Lazy<HttpClient> SharedLazy =
        new(CreateHttpClient, LazyThreadSafetyMode.ExecutionAndPublication);

    /// <summary>Общий HttpClient приложения; не освобождать. Таймаут 180 секунд (как у загрузок).</summary>
    public static HttpClient Shared => SharedLazy.Value;

    /// <summary>Создаёт новый HttpClient с фирменными заголовками и таймаутом 180 секунд.</summary>
    public static HttpClient CreateHttpClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(180) };
        Configure(client);
        return client;
    }

    /// <summary>Проставляет общие заголовки; используется и общим, и новыми клиентами.</summary>
    private static void Configure(HttpClient client)
    {
        client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", AppInfo.UserAgent);
        client.DefaultRequestHeaders.TryAddWithoutValidation("Accept-Language", "en-US,en;q=0.9");
    }
}

/// <summary>
/// Превышение лимита запросов Steam. Seconds - сколько секунд длится пауза, назначенная
/// SteamGate.Trip(); Message имеет вид "RATELIMIT:&lt;seconds&gt;" (как в старом коде).
/// </summary>
public sealed class RateLimitError : Exception
{
    // Длительность паузы в секундах (300, 600 или 1200).
    public int Seconds { get; }

    public RateLimitError(int seconds) : base($"RATELIMIT:{seconds}")
    {
        Seconds = seconds;
    }
}

/// <summary>
/// Ошибка чтения публичной коллекции Steam. Message - короткий код: invalid_link, empty,
/// network, api, unavailable (или no_cs2 при пустом результате разбора в UI).
/// </summary>
public sealed class CollectionError : Exception
{
    public CollectionError(string code) : base(code)
    {
    }
}

/// <summary>Разбор ссылки на коллекцию Steam: числовой ID либо публичная ссылка вида
/// https://steamcommunity.com/sharedfiles/filedetails/?id=... или /workshop/filedetails/?id=...</summary>
public static class SteamRef
{
    // Числовой ID коллекции: только цифры.
    private static readonly Regex DigitsRegex = new(@"\A\d+\z", RegexOptions.CultureInvariant | RegexOptions.Compiled);

    /// <summary>
    /// Возвращает числовой ID коллекции. Принимает просто цифры или ссылку на steamcommunity.com
    /// (в т.ч. без схемы). Всё остальное - CollectionError("invalid_link").
    /// </summary>
    public static string ParseCollectionRef(string? value)
    {
        var text = value?.Trim() ?? "";
        // 1. Просто число - это уже ID.
        if (DigitsRegex.IsMatch(text))
        {
            return text;
        }
        // 2. Ссылка без схемы дополняется https:// (как в старом коде).
        var candidate = text.Contains("://", StringComparison.Ordinal) ? text : "https://" + text;
        if (!Uri.TryCreate(candidate, UriKind.Absolute, out var uri))
        {
            throw new CollectionError("invalid_link");
        }
        var host = uri.Host.ToLowerInvariant();
        var path = uri.AbsolutePath.ToLowerInvariant().TrimEnd('/');
        // Допустимы только http(s) и домен steamcommunity.com (или его поддомены) с нужным путём.
        if ((uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
            || !(host == "steamcommunity.com" || host.EndsWith(".steamcommunity.com", StringComparison.Ordinal))
            || !(path.EndsWith("/sharedfiles/filedetails", StringComparison.Ordinal)
                 || path.EndsWith("/workshop/filedetails", StringComparison.Ordinal)))
        {
            throw new CollectionError("invalid_link");
        }
        // 3. В строке запроса ищем первый непустой параметр id; он должен состоять из цифр.
        string? found = null;
        var query = uri.Query.TrimStart('?');
        foreach (var part in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var equals = part.IndexOf('=');
            if (equals <= 0)
            {
                continue;
            }
            var key = Uri.UnescapeDataString(part[..equals].Replace('+', ' '));
            if (key != "id")
            {
                continue;
            }
            var rawValue = part[(equals + 1)..];
            var decoded = Uri.UnescapeDataString(rawValue.Replace('+', ' ')).Trim();
            // Пустые значения parse_qs в старом коде отбрасывал; берём первый непустой id.
            if (decoded.Length > 0)
            {
                found = decoded;
                break;
            }
        }
        if (found is null || !DigitsRegex.IsMatch(found))
        {
            throw new CollectionError("invalid_link");
        }
        return found;
    }
}

/// <summary>
/// Общий "шлюз вежливости" для запросов к Steam: отдельные интервалы для страниц сообщества,
/// официального API и картинок, плюс экспоненциальная пауза при лимите (300, 600, 1200 секунд).
/// Запросы одного вида выполняются по очереди; пауза после лимита останавливает все виды.
/// </summary>
public sealed class SteamGate
{
    // Замок для чтения/изменения момента последнего запроса, паузы и её шага.
    private readonly object _lock = new();

    // Семафор-очередь: одновременно ждёт/спит только один запрос, остальные ждут своей очереди.
    private readonly SemaphoreSlim _turn = new(1, 1);

    // Момент последнего запроса каждого вида (монотонное время, секунды).
    private readonly Dictionary<string, double> _last = new(StringComparer.Ordinal)
    {
        ["community"] = 0.0,
        ["api"] = 0.0,
        ["img"] = 0.0,
    };

    // До какого момента (монотонное время) действует пауза после лимита.
    private double _pauseUntil;

    // Номер шага паузы: 1 -> 300 c, 2 -> 600 c, 3 -> 1200 c; Ok() сбрасывает в 0.
    private int _pauseStep;

    public SteamGate(double pageGap = 4.0, double apiGap = 0.7, double imageGap = 0.5)
    {
        PageGap = Math.Max(0, pageGap);
        ApiGap = Math.Max(0, apiGap);
        ImageGap = Math.Max(0, imageGap);
    }

    // Интервал между запросами к страницам сообщества (секунды).
    public double PageGap { get; set; }

    // Интервал между запросами к официальному API Steam (секунды).
    public double ApiGap { get; set; }

    // Интервал между загрузками изображений/превью (секунды).
    public double ImageGap { get; set; }

    // Монотонное время в секундах: нужно только для разностей интервалов.
    private static double Now => System.Diagnostics.Stopwatch.GetTimestamp() / (double)System.Diagnostics.Stopwatch.Frequency;

    /// <summary>Сколько секунд ещё действует пауза после лимита (0, если паузы нет).</summary>
    public int PauseLeft()
    {
        lock (_lock)
        {
            return Math.Max(0, (int)(_pauseUntil - Now));
        }
    }

    /// <summary>
    /// Включает/усиливает паузу после лимита: шаг увеличивается до 3, длительность
    /// 300 * 2^(шаг-1) секунд. Возвращает остаток паузы в секундах.
    /// </summary>
    public int Trip()
    {
        lock (_lock)
        {
            _pauseStep = Math.Min(_pauseStep + 1, 3);
            _pauseUntil = Now + 300 * Math.Pow(2, _pauseStep - 1);
            return Math.Max(0, (int)(_pauseUntil - Now));
        }
    }

    /// <summary>Сбрасывает шаг экспоненциальной паузы (успешный запрос).</summary>
    public void Ok()
    {
        lock (_lock)
        {
            _pauseStep = 0;
        }
    }

    /// <summary>Интервал для вида запроса; неизвестный вид получает интервал страниц.</summary>
    private double GapFor(string kind)
    {
        return kind switch
        {
            "api" => ApiGap,
            "img" => ImageGap,
            _ => PageGap,
        };
    }

    /// <summary>Ждёт, пока не истечёт пауза после лимита (проверяя её каждые 2 секунды).</summary>
    private void WaitPauseSync()
    {
        while (true)
        {
            var left = PauseLeft();
            if (left <= 0)
            {
                break;
            }
            Thread.Sleep((int)Math.Min(left, 2.0) * 1000);
        }
    }

    /// <summary>Блокирующая версия ожидания: выдерживает паузу, интервал вида и небольшой джиттер.</summary>
    public void Wait(string kind = "community")
    {
        kind ??= "community";
        _turn.Wait();
        try
        {
            WaitPauseSync();
            lock (_lock)
            {
                // Ждём, пока с последнего запроса этого вида пройдёт gap; первый запрос не ждёт.
                var wait = GapFor(kind) - (Now - (_last.TryGetValue(kind, out var last) ? last : 0.0));
                if (wait > 0)
                {
                    Thread.Sleep((int)Math.Ceiling(wait * 1000));
                }
                _last[kind] = Now;
            }
        }
        finally
        {
            _turn.Release();
        }
        // Небольшой разброс 50-300 мс, чтобы запросы не выстраивались в одну и ту же миллисекунду.
        Thread.Sleep(Random.Shared.Next(50, 301));
    }

    /// <summary>Асинхронная версия ожидания с поддержкой отмены; тот же алгоритм, что у Wait.</summary>
    public async Task WaitAsync(string kind = "community", CancellationToken cancellationToken = default)
    {
        kind ??= "community";
        await _turn.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // 1. Ждём окончания общей паузы после лимита, просыпаясь не реже чем раз в 2 секунды.
            while (true)
            {
                var left = PauseLeft();
                if (left <= 0)
                {
                    break;
                }
                await Task.Delay(TimeSpan.FromSeconds(Math.Min(left, 2.0)), cancellationToken).ConfigureAwait(false);
            }
            // 2. Выдерживаем интервал для вида запроса и запоминаем момент отправки.
            double wait;
            lock (_lock)
            {
                wait = GapFor(kind) - (Now - (_last.TryGetValue(kind, out var last) ? last : 0.0));
                _last[kind] = Now + Math.Max(0, wait);
            }
            if (wait > 0)
            {
                await Task.Delay(TimeSpan.FromSeconds(wait), cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            _turn.Release();
        }
        // Джиттер после освобождения очереди (как в старом коде - вне замка).
        await Task.Delay(TimeSpan.FromMilliseconds(Random.Shared.Next(50, 301)), cancellationToken).ConfigureAwait(false);
    }
}

/// <summary>Пара "SteamID - ник", найденная на странице карты (результат SteamAPI.PeopleAsync).</summary>
public sealed class SteamPerson
{
    // SteamID64 (7656119...) либо пустая строка, если его не удалось определить.
    public string SteamId { get; set; } = "";

    // Ник в том виде, как он показан на странице (HTML-сущности раскрыты).
    public string Name { get; set; } = "";

    public SteamPerson()
    {
    }

    public SteamPerson(string steamId, string name)
    {
        SteamId = steamId;
        Name = name;
    }
}

/// <summary>
/// Типизированный разбор одного элемента publishedfiledetails из Steam API. Все числовые поля
/// терпимы к строкам и числам (Steam отдаёт result/time_*/file_size по-разному).
/// </summary>
public sealed class SteamDetail
{
    public string Pid { get; set; } = "";
    public int Result { get; set; }
    public string Title { get; set; } = "";
    public string PreviewUrl { get; set; } = "";
    public long? TimeUpdated { get; set; }
    public long? TimeCreated { get; set; }
    public long FileSize { get; set; }
    public string Creator { get; set; } = "";

    // Теги одной строкой через пробел, как их ждёт MapInfo.Tags.
    public string Tags { get; set; } = "";

    // ID приложения-потребителя (730 = CS2); null, если поле отсутствует или не число.
    public int? ConsumerAppId { get; set; }

    /// <summary>Разбирает JSON-объект publishedfiledetails в SteamDetail; не-объект даёт пустые значения.</summary>
    public static SteamDetail Parse(JsonElement item)
    {
        var detail = new SteamDetail();
        if (item.ValueKind != JsonValueKind.Object)
        {
            return detail;
        }
        detail.Pid = Text(item, "publishedfileid");
        detail.Result = (int)Long(item, "result", 0);
        detail.Title = Text(item, "title");
        detail.PreviewUrl = Text(item, "preview_url");
        detail.TimeUpdated = NullableLong(item, "time_updated");
        detail.TimeCreated = NullableLong(item, "time_created");
        detail.FileSize = Long(item, "file_size", 0);
        detail.Creator = Text(item, "creator");
        detail.Tags = ReadTags(item);
        // consumer_app_id: 0 тоже допустимое значение, поэтому отдельно различаем отсутствие и число.
        if (item.TryGetProperty("consumer_app_id", out var appNode) && appNode.ValueKind != JsonValueKind.Null
            && TryLong(appNode, out var app))
        {
            detail.ConsumerAppId = (int)Math.Clamp(app, int.MinValue, int.MaxValue);
        }
        return detail;
    }

    /// <summary>Строковое значение свойства JSON-объекта; числа переводятся в текст, отсутствие - "".</summary>
    public static string Text(JsonElement item, string name)
    {
        if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty(name, out var node))
        {
            return "";
        }
        return node.ValueKind switch
        {
            JsonValueKind.String => node.GetString() ?? "",
            JsonValueKind.Number => node.GetRawText(),
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            _ => "",
        };
    }

    /// <summary>Числовое значение свойства: число или числовая строка; иначе fallback.</summary>
    public static long Long(JsonElement item, string name, long fallback = 0)
    {
        if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty(name, out var node))
        {
            return fallback;
        }
        return TryLong(node, out var number) ? number : fallback;
    }

    /// <summary>Числовое значение свойства или null (для необязательных дат).</summary>
    private static long? NullableLong(JsonElement item, string name)
    {
        if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty(name, out var node)
            || node.ValueKind == JsonValueKind.Null)
        {
            return null;
        }
        return TryLong(node, out var number) ? number : null;
    }

    /// <summary>Терпимый разбор целого: JSON-число (дробное усекается) либо строка с числом (в т.ч. дробным).</summary>
    private static bool TryLong(JsonElement node, out long number)
    {
        number = 0;
        switch (node.ValueKind)
        {
            case JsonValueKind.Number:
                if (node.TryGetInt64(out var integer))
                {
                    number = integer;
                    return true;
                }
                if (node.TryGetDouble(out var d) && !double.IsNaN(d) && !double.IsInfinity(d)
                    && d >= long.MinValue && d <= long.MaxValue)
                {
                    number = (long)d;
                    return true;
                }
                return false;
            case JsonValueKind.String:
                var text = (node.GetString() ?? "").Trim();
                if (text.Length == 0)
                {
                    return false;
                }
                if (long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
                {
                    number = parsed;
                    return true;
                }
                // Строки вида "123.0" тоже встречаются; int(float(text)) в старом коде их принимал.
                if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var d2)
                    && !double.IsNaN(d2) && !double.IsInfinity(d2) && d2 >= long.MinValue && d2 <= long.MaxValue)
                {
                    number = (long)d2;
                    return true;
                }
                return false;
            default:
                return false;
        }
    }

    /// <summary>Склеивает теги (массив объектов {"tag": "..."}) в строку через пробел, как старый код.</summary>
    private static string ReadTags(JsonElement item)
    {
        if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty("tags", out var tags)
            || tags.ValueKind != JsonValueKind.Array)
        {
            return "";
        }
        var parts = new List<string>();
        foreach (var tag in tags.EnumerateArray())
        {
            if (tag.ValueKind == JsonValueKind.Object)
            {
                // Отсутствующий tag даёт пустую строку - join сохраняет пробел, как в старом коде.
                parts.Add(Text(tag, "tag"));
            }
        }
        return string.Join(" ", parts);
    }
}

/// <summary>
/// Клиент официального (бесключевого) Steam Web API: сведения о картах, состав коллекции,
/// ники профилей и авторы со страниц карт. Все запросы проходят через SteamGate.
/// </summary>
public sealed class SteamAPI
{
    // Адреса методов Steam Web API.
    private const string DetailsUrl = "https://api.steampowered.com/ISteamRemoteStorage/GetPublishedFileDetails/v1/";
    private const string CollectionUrl = "https://api.steampowered.com/ISteamRemoteStorage/GetCollectionDetails/v1/";

    // HTTP-клиент (сессия) и общий шлюз пауз.
    private readonly HttpClient _session;
    private readonly SteamGate _gate;

    // Адреса методов; по умолчанию официальные. Необязательные параметры конструктора позволяют
    // подменить их в тестах локальным сервером, не меняя поведение приложения.
    private readonly string _detailsUrl;
    private readonly string _collectionUrl;

    public SteamAPI(HttpClient session, SteamGate gate, string? detailsUrl = null, string? collectionUrl = null)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
        _gate = gate ?? throw new ArgumentNullException(nameof(gate));
        _detailsUrl = string.IsNullOrEmpty(detailsUrl) ? DetailsUrl : detailsUrl;
        _collectionUrl = string.IsNullOrEmpty(collectionUrl) ? CollectionUrl : collectionUrl;
    }

    /// <summary>
    /// Создаёт связанный токен с ограничением времени на один HTTP-запрос (как timeout= в requests).
    /// Отмена вызывающего кода приходит через тот же токен, поэтому её легко отличить от таймаута.
    /// </summary>
    private static CancellationTokenSource WithTimeout(CancellationToken caller, double seconds)
    {
        var linked = CancellationTokenSource.CreateLinkedTokenSource(caller);
        linked.CancelAfter(TimeSpan.FromSeconds(seconds));
        return linked;
    }

    /// <summary>
    /// Признак лимита запросов: HTTP 429/403 либо характерные слова в первых 4000 символах ответа.
    /// </summary>
    private static bool IsRateLimited(HttpResponseMessage response, string body)
    {
        if ((int)response.StatusCode is 429 or 403)
        {
            return true;
        }
        var head = body.Length > 4000 ? body[..4000] : body;
        head = head.ToLowerInvariant();
        return head.Contains("too many requests", StringComparison.Ordinal)
               || head.Contains("слишком много запросов", StringComparison.Ordinal)
               || head.Contains("повторите попытку позже", StringComparison.Ordinal);
    }

    /// <summary>
    /// Запрашивает сведения о картах порциями по 50 через GetPublishedFileDetails. Возвращает
    /// словарь {publishedfileid: клон JSON-объекта элемента}. При лимите бросает RateLimitError
    /// (после Gate.Trip()), при HTTP-ошибке - HttpRequestException, при битом JSON - JsonException.
    /// </summary>
    public async Task<Dictionary<string, JsonElement>> DetailsAsync(IEnumerable<string> ids, CancellationToken cancellationToken = default)
    {
        var result = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        // Чистим вход: null/пустые пропускаем; порядок сохраняем.
        var list = new List<string>();
        if (ids is not null)
        {
            foreach (var raw in ids)
            {
                var text = raw?.Trim() ?? "";
                if (text.Length > 0)
                {
                    list.Add(text);
                }
            }
        }
        // Steam принимает не больше 50 ID за один POST.
        for (var index = 0; index < list.Count; index += 50)
        {
            await _gate.WaitAsync("api", cancellationToken).ConfigureAwait(false);
            var chunk = list.GetRange(index, Math.Min(50, list.Count - index));
            var form = new List<KeyValuePair<string, string>>
            {
                new("itemcount", chunk.Count.ToString(CultureInfo.InvariantCulture)),
            };
            for (var number = 0; number < chunk.Count; number++)
            {
                form.Add(new KeyValuePair<string, string>($"publishedfileids[{number}]", chunk[number]));
            }
            using var timeout = WithTimeout(cancellationToken, 30);
            using var content = new FormUrlEncodedContent(form);
            using var response = await _session.PostAsync(_detailsUrl, content, timeout.Token).ConfigureAwait(false);
            var body = await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
            if (IsRateLimited(response, body))
            {
                throw new RateLimitError(_gate.Trip());
            }
            response.EnsureSuccessStatusCode();
            // Разбираем ответ; publishedfileid может быть и числом, и строкой - приводим к строке.
            using var document = JsonDocument.Parse(body);
            if (document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty("response", out var payload)
                && payload.ValueKind == JsonValueKind.Object
                && payload.TryGetProperty("publishedfiledetails", out var details)
                && details.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in details.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Object)
                    {
                        continue;
                    }
                    var pid = SteamDetail.Text(item, "publishedfileid");
                    // Clone() отвязывает элемент от JsonDocument, который будет освобождён.
                    result[pid] = item.Clone();
                }
            }
        }
        // Все порции прошли без лимита - сбрасываем шаг паузы.
        _gate.Ok();
        return result;
    }

    /// <summary>
    /// Читает публичную коллекцию без ключа API через GetCollectionDetails и возвращает ID
    /// дочерних карт (только цифровые, в порядке Steam). Ошибки: CollectionError("invalid_link" |
    /// "api" | "unavailable"), RateLimitError, HttpRequestException.
    /// </summary>
    public async Task<List<string>> CollectionAsync(string collectionId, CancellationToken cancellationToken = default)
    {
        var cid = SteamRef.ParseCollectionRef(collectionId);
        await _gate.WaitAsync("api", cancellationToken).ConfigureAwait(false);
        var form = new List<KeyValuePair<string, string>>
        {
            new("collectioncount", "1"),
            new("publishedfileids[0]", cid),
        };
        using var timeout = WithTimeout(cancellationToken, 30);
        using var content = new FormUrlEncodedContent(form);
        using var response = await _session.PostAsync(_collectionUrl, content, timeout.Token).ConfigureAwait(false);
        var body = await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
        if (IsRateLimited(response, body))
        {
            throw new RateLimitError(_gate.Trip());
        }
        response.EnsureSuccessStatusCode();
        // Ответ получен - сбрасываем шаг паузы (как в старом коде до разбора JSON).
        _gate.Ok();
        try
        {
            using var document = JsonDocument.Parse(body);
            if (document.RootElement.ValueKind != JsonValueKind.Object
                || !document.RootElement.TryGetProperty("response", out var payload)
                || payload.ValueKind != JsonValueKind.Object
                || !payload.TryGetProperty("collectiondetails", out var details)
                || details.ValueKind != JsonValueKind.Array
                || details.GetArrayLength() == 0
                || details[0].ValueKind != JsonValueKind.Object)
            {
                throw new CollectionError("api");
            }
            var detail = details[0];
            // result == 1 - коллекция доступна; иное значение означает "недоступна/удалена".
            var result = SteamDetail.Long(detail, "result", 0);
            if (result != 1)
            {
                throw new CollectionError("unavailable");
            }
            var children = new List<string>();
            if (detail.TryGetProperty("children", out var childArray) && childArray.ValueKind == JsonValueKind.Array)
            {
                foreach (var child in childArray.EnumerateArray())
                {
                    if (child.ValueKind != JsonValueKind.Object)
                    {
                        continue;
                    }
                    var pid = SteamDetail.Text(child, "publishedfileid");
                    if (pid.Length > 0 && pid.All(char.IsDigit))
                    {
                        children.Add(pid);
                    }
                }
            }
            return children;
        }
        catch (JsonException)
        {
            // Битый JSON ответа трактуем как ошибку API (в старом коде её ловил fetch_steam_collection).
            throw new CollectionError("api");
        }
    }

    /// <summary>
    /// Читает ник владельца профиля из XML-страницы Steam. При сетевой ошибке/таймауте
    /// возвращает пустую строку; RateLimitError и отмена пробрасываются.
    /// </summary>
    public async Task<string> ProfileNameAsync(string steamId, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync("community", cancellationToken).ConfigureAwait(false);
        try
        {
            using var timeout = WithTimeout(cancellationToken, 20);
            var url = $"https://steamcommunity.com/profiles/{steamId}?xml=1";
            using var response = await _session.GetAsync(url, timeout.Token).ConfigureAwait(false);
            var text = await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
            if (IsRateLimited(response, text))
            {
                throw new RateLimitError(_gate.Trip());
            }
            _gate.Ok();
            // Ник лежит в <steamID> (обычно в CDATA); берём содержимое и раскрываем HTML-сущности.
            var match = Regex.Match(text, @"<steamID>\s*(?:<!\[CDATA\[)?(.*?)(?:\]\]>)?\s*</steamID>",
                RegexOptions.Singleline | RegexOptions.CultureInvariant);
            return match.Success ? WebUtility.HtmlDecode(match.Groups[1].Value.Trim()) : "";
        }
        catch (RateLimitError)
        {
            throw;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Отмена вызывающего кода - не сетевая ошибка, пробрасываем.
            throw;
        }
        catch (Exception error) when (error is HttpRequestException or OperationCanceledException or IOException)
        {
            // Таймаут/обрыв/HTTP-ошибка: ника не будет, но приложение продолжит работу.
            return "";
        }
    }

    // Маркеры начала комментариев: всё, что после них, для поиска авторов не нужно.
    private static readonly string[] CommentMarkers = { "id=\"comments\"", "commentthread_area", "class=\"commentthread" };

    /// <summary>
    /// Извлекает пары (SteamID, ник) со страницы карты: блоки data-miniprofile, ссылки на
    /// профили и friendBlockContent. Комментарии отрезаются. Сетевая ошибка/таймаут -> пустой
    /// список; RateLimitError и отмена пробрасываются. Дубликаты по SteamID (или нижнему
    /// регистру ника) отбрасываются, порядок - как на странице.
    /// </summary>
    /// <summary>
    /// Читает список людей из блока "Created by" страницы Workshop. Раньше брались все
    /// data-miniprofile страницы, включая комментаторов и чужие блоки, а автором считался
    /// первый попавшийся. Теперь учитываются только официальные карточки creatorsBlock.
    /// </summary>
    public async Task<List<SteamPerson>> PeopleAsync(string pid, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync("community", cancellationToken).ConfigureAwait(false);
        try
        {
            using var timeout = WithTimeout(cancellationToken, 20);
            var url = $"https://steamcommunity.com/sharedfiles/filedetails/?id={pid}&l=english";
            using var response = await _session.GetAsync(url, timeout.Token).ConfigureAwait(false);
            var text = await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
            if (IsRateLimited(response, text))
            {
                throw new RateLimitError(_gate.Trip());
            }
            _gate.Ok();
            return ParsePeopleHtml(text);
        }
        catch (RateLimitError)
        {
            throw;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception error) when (error is HttpRequestException or OperationCanceledException or IOException)
        {
            // Страница недоступна - авторов не получили, но это не фатально.
            return new List<SteamPerson>();
        }
    }

    /// <summary>Выделяет содержимое div class="creatorsBlock" с учётом вложенных div.</summary>
    internal static string? ExtractCreatorsBlock(string? html)
    {
        if (string.IsNullOrEmpty(html))
        {
            return null;
        }
        int marker = html.IndexOf("class=\"creatorsBlock\"", StringComparison.Ordinal);
        if (marker < 0)
        {
            return null;
        }
        int start = html.LastIndexOf('<', marker);
        if (start < 0)
        {
            return null;
        }
        int depth = 0;
        foreach (Match tag in Regex.Matches(html[start..], @"<div\b[^>]*>|</div\s*>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
        {
            if (tag.Value.StartsWith("</", StringComparison.Ordinal))
            {
                depth--;
                if (depth == 0)
                {
                    return html.Substring(start, tag.Index + tag.Length);
                }
            }
            else
            {
                depth++;
            }
        }
        return null;
    }

    /// <summary>
    /// Разбирает только официальный блок создателей. Для каждого человека сохраняются
    /// SteamID64 (по ссылке профиля либо по data-miniprofile) и ник из friendBlockContent.
    /// </summary>
    public static List<SteamPerson> ParsePeopleHtml(string? html)
    {
        var found = new List<SteamPerson>();
        string? block = ExtractCreatorsBlock(html);
        if (string.IsNullOrEmpty(block))
        {
            return found;
        }
        var openings = new List<(int Index, int Length, string Tag)>();
        foreach (Match tag in Regex.Matches(block, @"<div\b[^>]*>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
        {
            string value = tag.Value;
            if (value.Contains("friendBlock", StringComparison.Ordinal) &&
                Regex.IsMatch(value, @"data-miniprofile=""\d+""", RegexOptions.CultureInvariant))
            {
                openings.Add((tag.Index, tag.Length, value));
            }
        }
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (int index = 0; index < openings.Count; index++)
        {
            var current = openings[index];
            int end = index + 1 < openings.Count ? openings[index + 1].Index : block.Length;
            string chunk = block.Substring(current.Index, end - current.Index);
            var accountMatch = Regex.Match(current.Tag, @"data-miniprofile=""(\d+)""", RegexOptions.CultureInvariant);
            string steamId = "";
            if (accountMatch.Success &&
                long.TryParse(accountMatch.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var account) &&
                account > 0 && account < 4294967296L)
            {
                steamId = (76561197960265728L + account).ToString(CultureInfo.InvariantCulture);
            }
            var profile = Regex.Match(chunk, @"steamcommunity\.com/profiles/(\d+)", RegexOptions.CultureInvariant);
            if (profile.Success)
            {
                steamId = profile.Groups[1].Value;
            }
            string name = "";
            var nameMatch = Regex.Match(chunk, @"friendBlockContent""[^>]*>\s*([^<]{1,100}?)\s*(?:<br|<span|</div)", RegexOptions.Singleline | RegexOptions.CultureInvariant);
            if (nameMatch.Success)
            {
                name = nameMatch.Groups[1].Value;
            }
            name = Regex.Replace(WebUtility.HtmlDecode(name), @"\s+", " ", RegexOptions.CultureInvariant).Trim();
            if (name.Length == 0 || name.EnumerateRunes().Count() > 80)
            {
                continue;
            }
            string key = steamId.Length > 0 ? steamId : name.ToLowerInvariant();
            if (seen.Add(key))
            {
                found.Add(new SteamPerson(steamId, name));
            }
        }
        return found;
    }

    /// <summary>
    /// Главный автор - тот, кто записан в поле creator карточки Workshop (Steam API).
    /// Остальные из блока "Created by" становятся соавторами; подписи-дубликаты убираются.
    /// </summary>
    public static (string Author, List<string> Coauthors) AssignAuthors(IReadOnlyList<SteamPerson>? people, string? creator)
    {
        var coauthors = new List<string>();
        if (people is null || people.Count == 0)
        {
            return ("", coauthors);
        }
        int authorIndex = -1;
        if (!string.IsNullOrEmpty(creator))
        {
            for (int index = 0; index < people.Count; index++)
            {
                if (people[index].SteamId.Length > 0 && people[index].SteamId == creator)
                {
                    authorIndex = index;
                    break;
                }
            }
        }
        if (authorIndex < 0)
        {
            authorIndex = 0;
        }
        string author = people[authorIndex].Name;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { author };
        for (int index = 0; index < people.Count; index++)
        {
            if (index == authorIndex)
            {
                continue;
            }
            string name = people[index].Name;
            if (name.Length > 0 && seen.Add(name))
            {
                coauthors.Add(name);
            }
        }
        return (author, coauthors);
    }

    private async Task<List<SteamPerson>> LegacyPeopleAsync(string pid, CancellationToken cancellationToken = default)
    {
        var found = new List<SteamPerson>();
        await _gate.WaitAsync("community", cancellationToken).ConfigureAwait(false);
        try
        {
            using var timeout = WithTimeout(cancellationToken, 20);
            var url = $"https://steamcommunity.com/sharedfiles/filedetails/?id={pid}&l=english";
            using var response = await _session.GetAsync(url, timeout.Token).ConfigureAwait(false);
            var text = await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
            if (IsRateLimited(response, text))
            {
                throw new RateLimitError(_gate.Trip());
            }
            _gate.Ok();
            var page = text;
            // 1. Отрезаем блок комментариев, если он встречается достаточно далеко от начала
            //    (первые вхождения могут быть в разметке самой карточки).
            foreach (var marker in CommentMarkers)
            {
                var indexNow = page.IndexOf(marker, StringComparison.Ordinal);
                if (indexNow > 2000)
                {
                    page = page[..indexNow];
                    break;
                }
            }
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (Match match in Regex.Matches(page, "data-miniprofile=\"(\\d+)\"", RegexOptions.CultureInvariant))
            {
                // 2. Вокруг найденного блока берём окно ±: 400 символов до и 1800 после.
                var start = match.Index;
                var chunkStart = Math.Max(0, start - 400);
                var chunkLength = Math.Min(page.Length - chunkStart, 1800 + (start - chunkStart));
                var chunk = page.Substring(chunkStart, Math.Max(0, chunkLength));
                var steamId = "";
                // 3. SteamID64 = 76561197960265728 + номер аккаунта из data-miniprofile.
                if (long.TryParse(match.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var account)
                    && account > 0 && account < 4294967296L)
                {
                    steamId = (76561197960265728L + account).ToString(CultureInfo.InvariantCulture);
                }
                // 4. Если в блоке есть прямая ссылка на профиль, её SteamID точнее.
                var handle = Regex.Match(chunk, @"steamcommunity\.com/(?:profiles/(\d+)|id/[^""'?/]+)", RegexOptions.CultureInvariant);
                if (handle.Success && handle.Groups[1].Success)
                {
                    steamId = handle.Groups[1].Value;
                }
                // 5. Ник: сначала friendBlockContent, затем текст внутри элемента data-miniprofile.
                var name = "";
                var nameMatch = Regex.Match(chunk, @"friendBlockContent[^>]*>\s*([^<]{1,100}?)\s*(?:<br|<span|</div)", RegexOptions.Singleline | RegexOptions.CultureInvariant);
                if (nameMatch.Success)
                {
                    name = nameMatch.Groups[1].Value;
                }
                if (name.Trim().Length == 0)
                {
                    nameMatch = Regex.Match(chunk, @"data-miniprofile=""\d+""[^>]*>\s*([^<>{]{1,100}?)\s*<", RegexOptions.Singleline | RegexOptions.CultureInvariant);
                    if (nameMatch.Success)
                    {
                        name = nameMatch.Groups[1].Value;
                    }
                }
                // 6. Раскрываем сущности, схлопываем пробелы; пустые и слишком длинные ники пропускаем.
                name = Regex.Replace(WebUtility.HtmlDecode(name), @"\s+", " ", RegexOptions.CultureInvariant).Trim();
                if (name.Length == 0 || name.EnumerateRunes().Count() > 80)
                {
                    continue;
                }
                var key = steamId.Length > 0 ? steamId : name.ToLowerInvariant();
                if (!seen.Add(key))
                {
                    continue;
                }
                found.Add(new SteamPerson(steamId, name));
            }
            return found;
        }
        catch (RateLimitError)
        {
            throw;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception error) when (error is HttpRequestException or OperationCanceledException or IOException)
        {
            // Страница недоступна - авторов не получили, но это не фатально.
            return found;
        }
    }
}

/// <summary>Один элемент списка публичной папки Яндекс.Диска (файл или каталог).</summary>
public sealed class YandexItem
{
    public string Name { get; set; } = "";
    public string Path { get; set; } = "";
    public string Type { get; set; } = "";

    // Размер файла в байтах (у каталогов обычно 0).
    public long Size { get; set; }

    // Время изменения в виде ISO-строки (как отдаёт API); для CloudEntry используйте Core.IsoTs.
    public string? Modified { get; set; }

    // Исходный JSON-элемент целиком: доступ к md5, mime_type, preview и любым другим полям.
    public JsonElement Raw { get; set; }
}

/// <summary>
/// Клиент публичного API Яндекс.Диска: чтение содержимого папки и получение ссылки на скачивание.
/// Рекурсии здесь нет - её выполняет UI (в старой версии глубина обхода была меньше двух).
/// </summary>
public sealed class Yandex
{
    // Базовый адрес API публичных ресурсов.
    private const string ApiUrl = "https://cloud-api.yandex.net/v1/disk/public/resources";

    // Клиент и публичная ссылка на папку (public_key).
    private readonly HttpClient _session;
    private readonly string _url;

    // Базовый адрес API; по умолчанию официальный. Необязательный параметр нужен только для
    // тестов (локальный сервер), приложение всегда использует адрес Яндекса.
    private readonly string _apiUrl;

    public Yandex(HttpClient session, string url, string? apiUrl = null)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
        _url = url ?? "";
        _apiUrl = string.IsNullOrEmpty(apiUrl) ? ApiUrl : apiUrl;
    }

    /// <summary>
    /// GET с ретраями: 4 попытки. Сетевые ошибки/таймауты ждут 1, 2, 3 c; HTTP 429/500/502/503/504 -
    /// 1.5, 3, 4.5 c. 403/404 - сразу понятная ошибка о приватности; прочие HTTP - HttpRequestException.
    /// Исчерпание попыток - InvalidOperationException("Yandex.Disk unavailable (...)").
    /// </summary>
    private async Task<JsonNode?> GetAsync(string endpoint, IReadOnlyList<(string Key, string Value)> parameters, CancellationToken cancellationToken)
    {
        var query = string.Join("&", parameters.Select(pair =>
            Uri.EscapeDataString(pair.Key) + "=" + Uri.EscapeDataString(pair.Value)));
        var address = query.Length > 0 ? endpoint + "?" + query : endpoint;
        var last = "";
        for (var attempt = 0; attempt < 4; attempt++)
        {
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(TimeSpan.FromSeconds(30));
                using var response = await _session.GetAsync(address, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
                var status = (int)response.StatusCode;
                // Временные ошибки сервера и лимит - повторяем с нарастающей паузой.
                if (status is 429 or 500 or 502 or 503 or 504)
                {
                    last = $"HTTP {status}";
                    await Task.Delay(TimeSpan.FromSeconds(1.5 * (attempt + 1)), cancellationToken).ConfigureAwait(false);
                    continue;
                }
                // 403/404 означают, что ссылка не публична или это не папка - повторять бессмысленно.
                if (status is 403 or 404)
                {
                    // Код вместо текста: UI переведёт его на язык интерфейса.
                    throw new InvalidOperationException("LINK_NOT_PUBLIC");
                }
                response.EnsureSuccessStatusCode();
                var body = await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
                return JsonNode.Parse(body);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                // Отмена вызывающего кода - не ретраим.
                throw;
            }
            catch (Exception error) when (error is HttpRequestException or OperationCanceledException or IOException)
            {
                // Сеть/таймаут: запоминаем причину и ждём перед следующей попыткой.
                last = error.Message;
                await Task.Delay(TimeSpan.FromSeconds(1 + attempt), cancellationToken).ConfigureAwait(false);
            }
        }
        throw new InvalidOperationException($"Yandex.Disk unavailable ({last})");
    }

    // Преобразует числовое/строковое значение JSON в long с запасным значением.
    private static long ToLong(JsonNode? node, long fallback = 0)
    {
        if (node is JsonValue value)
        {
            if (value.TryGetValue<long>(out var integer))
            {
                return integer;
            }
            if (value.TryGetValue<double>(out var number) && !double.IsNaN(number) && !double.IsInfinity(number))
            {
                return (long)number;
            }
            if (value.TryGetValue<string>(out var text)
                && long.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
            {
                return parsed;
            }
        }
        return fallback;
    }

    // Строковое значение JSON-свойства; отсутствие/не-строка -> "".
    private static string Text(JsonNode? node)
    {
        return node is JsonValue value && value.TryGetValue<string>(out var text) ? text : "";
    }

    /// <summary>
    /// Возвращает элементы одной папки (по 200 за страницу, со смещением offset). Между
    /// страницами пауза 0.15 c. Пустой каталог/отсутствие _embedded дают пустой список.
    /// </summary>
    public async Task<List<YandexItem>> ListDirAsync(string path = "/", CancellationToken cancellationToken = default)
    {
        var items = new List<YandexItem>();
        var offset = 0;
        while (true)
        {
            var payload = await GetAsync(_apiUrl, new[]
            {
                ("public_key", _url),
                ("path", path ?? "/"),
                ("limit", "200"),
                ("offset", offset.ToString(CultureInfo.InvariantCulture)),
            }, cancellationToken).ConfigureAwait(false);
            var embedded = payload is JsonObject root ? root["_embedded"] as JsonObject : null;
            var batch = embedded?["items"] as JsonArray;
            var count = batch?.Count ?? 0;
            if (batch is not null)
            {
                foreach (var node in batch)
                {
                    if (node is not JsonObject item)
                    {
                        continue;
                    }
                    // Копируем исходный JSON-объект, чтобы он не зависел от документа-родителя.
                    var raw = JsonSerializer.SerializeToElement(item);
                    items.Add(new YandexItem
                    {
                        Name = Text(item["name"]),
                        Path = Text(item["path"]),
                        Type = Text(item["type"]),
                        Size = ToLong(item["size"]),
                        Modified = item.ContainsKey("modified") ? Text(item["modified"]) : null,
                        Raw = raw,
                    });
                }
            }
            offset += count;
            // Условие остановки: пустая страница либо offset >= total (при отсутствии total - число уже собранных).
            if (count == 0)
            {
                break;
            }
            var total = embedded is not null && embedded.ContainsKey("total") ? ToLong(embedded["total"], items.Count) : items.Count;
            if (offset >= total)
            {
                break;
            }
            await Task.Delay(150, cancellationToken).ConfigureAwait(false);
        }
        return items;
    }

    /// <summary>Получает временную ссылку на скачивание файла (href) по его пути в публичной папке.</summary>
    public async Task<string> HrefAsync(string path, CancellationToken cancellationToken = default)
    {
        var payload = await GetAsync(_apiUrl + "/download", new[]
        {
            ("public_key", _url),
            ("path", path ?? ""),
        }, cancellationToken).ConfigureAwait(false);
        var href = payload is JsonObject root ? Text(root["href"]) : "";
        if (href.Length == 0)
        {
            throw new InvalidOperationException("no download href");
        }
        return href;
    }
}

/// <summary>Пропущенная при разборе коллекции карта: причина (missing/unavailable/not_cs2) и подробность.</summary>
public sealed class SteamSkipped
{
    public string Pid { get; set; } = "";
    public string Code { get; set; } = "";
    public string Detail { get; set; } = "";
}

/// <summary>Результат чтения коллекции Steam: ID коллекции, доступные CS2-карты и пропущенные элементы.</summary>
public sealed class SteamCollectionResult
{
    public string CollectionId { get; set; } = "";
    public Dictionary<string, CloudEntry> Entries { get; set; } = new(StringComparer.Ordinal);
    public List<SteamSkipped> Skipped { get; set; } = new();
}

/// <summary>
/// Высокоуровневые сетевые операции: чтение коллекции Steam и загрузка веб-каталога.
/// Повторяют fetch_steam_collection и fetch_web_catalog из старого network.py.
/// </summary>
public static class Network
{
    /// <summary>Момент времени в unix-секундах (double), как time.time() в старом коде.</summary>
    private static double NowSeconds()
    {
        return DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0;
    }

    /// <summary>
    /// Читает публичную коллекцию Steam и оставляет только доступные карты CS2 (consumer_app_id == 730).
    /// Пропущенные элементы попадают в Skipped с кодом missing (нет сведений), unavailable (result != 1)
    /// или not_cs2 (другое приложение). Записи пригодны для карточек и скачивания через SteamCMD.
    /// Ошибки: CollectionError("invalid_link"|"empty"|"network"|"api"|"unavailable"), RateLimitError.
    /// detailsUrl/collectionUrl - необязательные адреса Steam API для тестов (по умолчанию официальные).
    /// </summary>
    public static async Task<SteamCollectionResult> FetchSteamCollectionAsync(HttpClient session, SteamGate gate, string? value, CancellationToken cancellationToken = default,
        string? detailsUrl = null, string? collectionUrl = null)
    {
        // Сначала проверяем ссылку/ID: invalid_link должен вылететь до любых сетевых запросов.
        var cid = SteamRef.ParseCollectionRef(value);
        var api = new SteamAPI(session, gate, detailsUrl, collectionUrl);
        List<string> ids;
        Dictionary<string, JsonElement> details;
        try
        {
            // Состав коллекции; дубликаты ID убираем, сохраняя порядок (dict.fromkeys).
            var rawIds = await api.CollectionAsync(cid, cancellationToken).ConfigureAwait(false);
            ids = new List<string>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var pid in rawIds)
            {
                if (seen.Add(pid))
                {
                    ids.Add(pid);
                }
            }
            if (ids.Count == 0)
            {
                throw new CollectionError("empty");
            }
            details = await api.DetailsAsync(ids, cancellationToken).ConfigureAwait(false);
        }
        catch (CollectionError)
        {
            throw;
        }
        catch (RateLimitError)
        {
            throw;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Отмену пользователя не подменяем сетевой ошибкой.
            throw;
        }
        catch (Exception error) when (error is HttpRequestException or OperationCanceledException or IOException or TimeoutException or System.Net.Sockets.SocketException)
        {
            throw new CollectionError("network");
        }
        catch (Exception error) when (error is JsonException or FormatException or InvalidOperationException or OverflowException or KeyNotFoundException)
        {
            // Неожиданная структура ответа API - код "api" (как в старом коде).
            throw new CollectionError("api");
        }

        var entries = new Dictionary<string, CloudEntry>(StringComparer.Ordinal);
        var skipped = new List<SteamSkipped>();
        var now = NowSeconds();
        foreach (var pid in ids)
        {
            // 1. Нет сведений по карте - missing.
            if (!details.TryGetValue(pid, out var detail) || detail.ValueKind != JsonValueKind.Object)
            {
                skipped.Add(new SteamSkipped { Pid = pid, Code = "missing", Detail = "no details" });
                continue;
            }
            // 2. result != 1 - карта удалена/недоступна.
            var result = SteamDetail.Long(detail, "result", 0);
            if (result != 1)
            {
                skipped.Add(new SteamSkipped { Pid = pid, Code = "unavailable", Detail = result.ToString(CultureInfo.InvariantCulture) });
                continue;
            }
            // 3. consumer_app_id должен быть 730 (CS2); отсутствие/нечисло трактуем как "не CS2".
            int? app = null;
            string appRawText = "-";
            if (detail.TryGetProperty("consumer_app_id", out var appNode) && appNode.ValueKind != JsonValueKind.Null)
            {
                appRawText = SteamDetail.Text(detail, "consumer_app_id");
                if (long.TryParse(appRawText.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var appNumber))
                {
                    app = (int)Math.Clamp(appNumber, int.MinValue, int.MaxValue);
                }
            }
            if (app != 730)
            {
                skipped.Add(new SteamSkipped { Pid = pid, Code = "not_cs2", Detail = appRawText });
                continue;
            }
            // 4. Собираем запись каталога из полей publishedfiledetails.
            var title = SteamDetail.Text(detail, "title");
            if (title.Length == 0)
            {
                title = $"ID {pid}";
            }
            var size = SteamDetail.Long(detail, "file_size", 0);
            var modifiedRaw = SteamDetail.Long(detail, "time_updated", 0);
            long? modified = modifiedRaw != 0 ? modifiedRaw : null;
            var createdRaw = SteamDetail.Long(detail, "time_created", 0);
            long? created = createdRaw != 0 ? createdRaw : null;
            // Теги: массив объектов {"tag": "..."} -> строка через пробел (пустые теги сохраняют пробелы).
            var tagParts = new List<string>();
            if (detail.TryGetProperty("tags", out var tags) && tags.ValueKind == JsonValueKind.Array)
            {
                foreach (var tag in tags.EnumerateArray())
                {
                    if (tag.ValueKind == JsonValueKind.Object)
                    {
                        tagParts.Add(SteamDetail.Text(tag, "tag"));
                    }
                }
            }
            entries[pid] = new CloudEntry
            {
                Source = "steam",
                Name = title,
                Title = title,
                Size = size,
                Modified = modified,
                Url = $"https://steamcommunity.com/sharedfiles/filedetails/?id={cid}",
                PreviewUrl = SteamDetail.Text(detail, "preview_url"),
                WsSize = size,
                WsUpdated = modified,
                WsCreated = created,
                Creator = SteamDetail.Text(detail, "creator"),
                Tags = string.Join(" ", tagParts),
                FetchedAt = (long)now,
            };
        }
        return new SteamCollectionResult { CollectionId = cid, Entries = entries, Skipped = skipped };
    }

    /// <summary>Декодирует тело каталога: UTF-8 (с BOM или без), при неудаче - charset из Content-Type, затем UTF-8 с заменой.</summary>
    private static string DecodeCatalog(byte[] bytes, string? charset)
    {
        // BOM UTF-8 (EF BB BF) отбрасываем перед строгим декодированием.
        var offset = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF ? 3 : 0;
        try
        {
            return new UTF8Encoding(false, true).GetString(bytes, offset, bytes.Length - offset);
        }
        catch (DecoderFallbackException)
        {
            // Не UTF-8: пробуем кодировку из заголовка Content-Type.
            if (!string.IsNullOrWhiteSpace(charset))
            {
                try
                {
                    var encoding = Encoding.GetEncoding(charset.Trim().Trim('"'));
                    return encoding.GetString(bytes);
                }
                catch (Exception)
                {
                    // Неизвестная/неподдерживаемая кодировка - используем UTF-8 с заменой.
                }
            }
            return Encoding.UTF8.GetString(bytes);
        }
    }

    /// <summary>
    /// Скачивает публичный каталог по URL и разбирает его. Проверяет схему http(s), делает до
    /// 3 попыток при сетевых ошибках и HTTP 429/500/502/503/504, ограничивает размер 8 МБ.
    /// Ошибки: CatalogError("invalid catalog link" | "catalog link must start with https:// or http://" |
    /// "catalog is not public (HTTP N)" | "catalog is too large" | "catalog server is unavailable (...)" и др.).
    /// </summary>
    public static async Task<Dictionary<string, CloudEntry>> FetchWebCatalogAsync(HttpClient session, string? url, CancellationToken cancellationToken = default)
    {
        var link = url?.Trim() ?? "";
        if (link.Length == 0)
        {
            throw new CatalogError("catalog link must start with https:// or http://");
        }
        if (!Uri.TryCreate(link, UriKind.Absolute, out var linkUri))
        {
            // Похоже на попытку указать кривую ссылку: различаем "не URL" и "не http(s)".
            throw new CatalogError(link.Contains("://", StringComparison.Ordinal)
                ? "invalid catalog link"
                : "catalog link must start with https:// or http://");
        }
        if ((linkUri.Scheme != Uri.UriSchemeHttp && linkUri.Scheme != Uri.UriSchemeHttps)
            || string.IsNullOrEmpty(linkUri.Host))
        {
            throw new CatalogError("catalog link must start with https:// or http://");
        }

        var last = "";
        for (var attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(TimeSpan.FromSeconds(30));
                using var request = new HttpRequestMessage(HttpMethod.Get, linkUri);
                request.Headers.TryAddWithoutValidation("Accept", "application/json, text/plain, text/html, */*");
                using var response = await session.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
                var status = (int)response.StatusCode;
                // Временные ошибки сервера и лимит - повторяем с паузой.
                if (status is 429 or 500 or 502 or 503 or 504)
                {
                    last = $"HTTP {status}";
                    await Task.Delay(TimeSpan.FromSeconds(1.5 * (attempt + 1)), cancellationToken).ConfigureAwait(false);
                    continue;
                }
                // Каталог закрыт/не найден - повторять нечего, сообщаем понятную причину.
                if (status is 401 or 403 or 404)
                {
                    throw new CatalogError($"catalog is not public (HTTP {status})");
                }
                response.EnsureSuccessStatusCode();
                // Читаем тело потоково и обрываемся, как только превысили лимит 8 МБ.
                using var stream = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
                using var memory = new MemoryStream();
                var buffer = new byte[65536];
                while (true)
                {
                    var read = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length), timeout.Token).ConfigureAwait(false);
                    if (read <= 0)
                    {
                        break;
                    }
                    if (memory.Length + read > Catalog.MaxCatalogBytes)
                    {
                        throw new CatalogError("catalog is too large");
                    }
                    memory.Write(buffer, 0, read);
                }
                var charset = response.Content.Headers.ContentType?.CharSet;
                var text = DecodeCatalog(memory.ToArray(), charset);
                // base_url - итоговый URL после редиректов (как response.url в requests).
                var baseUrl = response.RequestMessage?.RequestUri?.ToString() ?? linkUri.AbsoluteUri;
                return Catalog.ParseWebCatalog(text, baseUrl);
            }
            catch (CatalogError)
            {
                // Ошибки формата/доступа не ретраим - они уже окончательные.
                throw;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception error) when (error is HttpRequestException or OperationCanceledException or IOException)
            {
                // Сеть/таймаут: запоминаем причину и пробуем ещё раз.
                last = error.Message;
                await Task.Delay(TimeSpan.FromSeconds(1 + attempt), cancellationToken).ConfigureAwait(false);
            }
        }
        throw new CatalogError($"catalog server is unavailable ({last})");
    }
}
