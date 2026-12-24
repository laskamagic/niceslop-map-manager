namespace NiceSlop.Core;

/// <summary>Строковые статусы записи очереди загрузок (как в старом dlqueue.py).</summary>
public static class DownloadStatus
{
    // Ожидает своей очереди.
    public const string Waiting = "waiting";

    // Активно скачивается.
    public const string Downloading = "downloading";

    // Успешно завершено.
    public const string Done = "done";

    // Завершено с ошибкой.
    public const string Error = "error";

    // Отменено пользователем (или ожидание отменено до старта).
    public const string Cancelled = "cancelled";

    // Терминальные статусы: запись уже не изменится (кроме удаления).
    public static IReadOnlySet<string> Terminal { get; } = new HashSet<string>(StringComparer.Ordinal) { Done, Error, Cancelled };

    // Статусы ожидания/активной работы: только для них имеет смысл отмена.
    public static IReadOnlySet<string> Pending { get; } = new HashSet<string>(StringComparer.Ordinal) { Waiting, Downloading };
}

/// <summary>
/// Запись очереди загрузок. Создаётся через DownloadQueue.Add; воркер меняет статус и прогресс
/// методами очереди, а для отмены использует CancelSource.Token (аналог cancel_event в старом коде).
/// Время — unix-секунды с долями (double), как time.time() в Python.
/// </summary>
public sealed class DownloadEntry
{
    // Порядковый номер в очереди (уникален в рамках сессии, начиная с 1).
    public int Qid { get; set; }

    // ID карты Workshop, к которой относится загрузка.
    public string Pid { get; set; } = "";

    // Отображаемое название карты (по умолчанию "ID <pid>").
    public string Title { get; set; } = "";

    // Источник: yandex / web / steam / ... (для логов и подписей).
    public string Source { get; set; } = "";

    // Вид операции: "download" (обычная загрузка) или "steam_update" (обновление через SteamCMD).
    public string Kind { get; set; } = "download";

    // Текущий статус из DownloadStatus.
    public string Status { get; set; } = DownloadStatus.Waiting;

    // Сообщение о результате/ошибке (заполняется при завершении).
    public string Message { get; set; } = "";

    // Сколько байт уже скачано (0 для операций без прогресса).
    public double Done { get; set; }

    // Ожидаемый полный размер в байтах (0, если неизвестен).
    public double Total { get; set; }

    // Текущая скорость в байтах в секунду.
    public double Speed { get; set; }

    // Установлен ли запрос на отмену (для активной загрузки).
    public bool CancelRequested { get; set; }

    // Когда запись добавлена в очередь (unix-секунды).
    public double CreatedAt { get; set; }

    // Когда началась загрузка; null до старта.
    public double? StartedAt { get; set; }

    // Когда загрузка завершилась (любым терминальным статусом); null до завершения.
    public double? FinishedAt { get; set; }

    // Источник отмены для воркера: worker передаёт CancelSource.Token в HTTP/степперы.
    // Очередь никогда не dispose-ит этот объект, чтобы воркер мог безопасно читать токен.
    public CancellationTokenSource CancelSource { get; set; } = new();
}

/// <summary>Сводка по статусам очереди: количества записей и общее число (для кнопок/подписей UI).</summary>
public sealed class DownloadCounts
{
    public int Waiting { get; set; }
    public int Downloading { get; set; }
    public int Done { get; set; }
    public int Error { get; set; }
    public int Cancelled { get; set; }
    public int Total { get; set; }

    // Доступ по строковому имени статуса (неизвестный статус -> 0).
    public int this[string status] => status switch
    {
        DownloadStatus.Waiting => Waiting,
        DownloadStatus.Downloading => Downloading,
        DownloadStatus.Done => Done,
        DownloadStatus.Error => Error,
        DownloadStatus.Cancelled => Cancelled,
        _ => 0,
    };
}

/// <summary>
/// Потокобезопасная очередь загрузок в памяти (без сохранения на диск). Жизненный цикл:
/// waiting -> downloading -> done | error | cancelled; waiting -> cancelled.
/// Отмена устроена по-разному для состояний: ожидающую запись отменяем сразу, активной
/// выставляем CancelRequested и сигналим CancelSource (воркер сам вызовет MarkCancelled),
/// а терминальную — просто удаляем из списка.
/// </summary>
public sealed class DownloadQueue
{
    // Единый замок для всех операций со списком и полями записей.
    private readonly object _lock = new();

    // Живые записи в порядке добавления (старые первыми).
    private readonly List<DownloadEntry> _entries = new();

    // Следующий свободный qid; никогда не переиспользуется в рамках сессии.
    private int _nextQid = 1;

    /// <summary>Текущее время в unix-секундах с долями (аналог time.time()).</summary>
    private static double NowSeconds()
    {
        return DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0;
    }

    /// <summary>Неотрицательное число для полей прогресса; отрицательные и нечисловые значения -> 0.</summary>
    private static double NonNegative(double value)
    {
        if (double.IsNaN(value) || double.IsInfinity(value))
        {
            return 0;
        }
        return Math.Max(0, value);
    }

    /// <summary>Находит запись по qid; вызывается только под замком.</summary>
    private DownloadEntry? FindLocked(int qid)
    {
        foreach (var entry in _entries)
        {
            if (entry.Qid == qid)
            {
                return entry;
            }
        }
        return null;
    }

    /// <summary>Есть ли уже ожидающая/активная запись для этого pid; вызывается под замком.</summary>
    private bool HasPendingLocked(string pid)
    {
        foreach (var entry in _entries)
        {
            if (entry.Pid == pid && DownloadStatus.Pending.Contains(entry.Status))
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>Снимок списка живых записей, старые первыми. Объекты записей — те же, что в очереди.</summary>
    public List<DownloadEntry> Entries()
    {
        lock (_lock)
        {
            return new List<DownloadEntry>(_entries);
        }
    }

    /// <summary>Возвращает живую запись по qid или null.</summary>
    public DownloadEntry? Get(int qid)
    {
        lock (_lock)
        {
            return FindLocked(qid);
        }
    }

    /// <summary>true, если для этого ID карты уже есть ожидающая или активная загрузка.</summary>
    public bool HasPending(string? pid)
    {
        var target = pid?.Trim() ?? "";
        if (target.Length == 0)
        {
            return false;
        }
        lock (_lock)
        {
            return HasPendingLocked(target);
        }
    }

    /// <summary>ID карт ожидающих/активных записей в порядке очереди.</summary>
    public List<string> PendingIds()
    {
        lock (_lock)
        {
            return _entries.Where(entry => DownloadStatus.Pending.Contains(entry.Status))
                .Select(entry => entry.Pid).ToList();
        }
    }

    /// <summary>Записи в статусе waiting (в порядке очереди).</summary>
    public List<DownloadEntry> Waiting()
    {
        lock (_lock)
        {
            return _entries.Where(entry => entry.Status == DownloadStatus.Waiting).ToList();
        }
    }

    /// <summary>Записи в статусе downloading (в порядке очереди).</summary>
    public List<DownloadEntry> Active()
    {
        lock (_lock)
        {
            return _entries.Where(entry => entry.Status == DownloadStatus.Downloading).ToList();
        }
    }

    /// <summary>Количества записей по статусам и общее число.</summary>
    public DownloadCounts Counts()
    {
        lock (_lock)
        {
            var result = new DownloadCounts();
            foreach (var entry in _entries)
            {
                switch (entry.Status)
                {
                    case DownloadStatus.Waiting: result.Waiting++; break;
                    case DownloadStatus.Downloading: result.Downloading++; break;
                    case DownloadStatus.Done: result.Done++; break;
                    case DownloadStatus.Error: result.Error++; break;
                    case DownloadStatus.Cancelled: result.Cancelled++; break;
                }
            }
            result.Total = _entries.Count;
            return result;
        }
    }

    /// <summary>
    /// Добавляет ожидающую запись и возвращает её. Возвращает null при пустом pid или если для
    /// этого pid уже есть ожидающая/активная запись. Новая запись после завершения старых разрешена.
    /// </summary>
    public DownloadEntry? Add(string? pid, string title = "", string source = "", string kind = "download")
    {
        var target = pid?.Trim() ?? "";
        if (target.Length == 0)
        {
            return null;
        }
        lock (_lock)
        {
            // Дедупликация по карте: две одновременные загрузки одной карты не ставим.
            if (HasPendingLocked(target))
            {
                return null;
            }
            var qid = _nextQid;
            _nextQid++;
            var cleanTitle = title?.Trim() ?? "";
            if (cleanTitle.Length == 0)
            {
                cleanTitle = $"ID {target}";
            }
            var cleanSource = source?.Trim() ?? "";
            var cleanKind = kind?.Trim() ?? "";
            if (cleanKind.Length == 0)
            {
                cleanKind = "download";
            }
            var entry = new DownloadEntry
            {
                Qid = qid,
                Pid = target,
                Title = cleanTitle,
                Source = cleanSource,
                Kind = cleanKind,
                Status = DownloadStatus.Waiting,
                Message = "",
                Done = 0,
                Total = 0,
                Speed = 0,
                CancelRequested = false,
                CreatedAt = NowSeconds(),
                StartedAt = null,
                FinishedAt = null,
                CancelSource = new CancellationTokenSource(),
            };
            _entries.Add(entry);
            return entry;
        }
    }

    /// <summary>Переводит ожидающую запись в downloading и запоминает время старта; прочие статусы не трогает.</summary>
    public DownloadEntry? MarkDownloading(int qid)
    {
        lock (_lock)
        {
            var entry = FindLocked(qid);
            if (entry is null)
            {
                return null;
            }
            if (entry.Status == DownloadStatus.Waiting)
            {
                entry.Status = DownloadStatus.Downloading;
                entry.StartedAt = NowSeconds();
            }
            return entry;
        }
    }

    /// <summary>Обновляет прогресс только у нетерминальной записи; завершённые не изменяются.</summary>
    public DownloadEntry? UpdateProgress(int qid, double done = 0, double total = 0, double speed = 0)
    {
        lock (_lock)
        {
            var entry = FindLocked(qid);
            if (entry is null)
            {
                return null;
            }
            if (!DownloadStatus.Terminal.Contains(entry.Status))
            {
                entry.Done = NonNegative(done);
                entry.Total = NonNegative(total);
                entry.Speed = NonNegative(speed);
            }
            return entry;
        }
    }

    /// <summary>Успешно завершает запись; уже завершённые (done/error/cancelled) не перезаписываются.</summary>
    public DownloadEntry? MarkDone(int qid, string message = "")
    {
        lock (_lock)
        {
            var entry = FindLocked(qid);
            if (entry is null)
            {
                return null;
            }
            if (!DownloadStatus.Terminal.Contains(entry.Status))
            {
                entry.Status = DownloadStatus.Done;
                entry.Message = message ?? "";
                entry.Speed = 0;
                entry.FinishedAt = NowSeconds();
            }
            return entry;
        }
    }

    /// <summary>Завершает запись ошибкой; уже завершённые не перезаписываются.</summary>
    public DownloadEntry? MarkError(int qid, string message)
    {
        lock (_lock)
        {
            var entry = FindLocked(qid);
            if (entry is null)
            {
                return null;
            }
            if (!DownloadStatus.Terminal.Contains(entry.Status))
            {
                entry.Status = DownloadStatus.Error;
                entry.Message = message ?? "";
                entry.Speed = 0;
                entry.FinishedAt = NowSeconds();
            }
            return entry;
        }
    }

    /// <summary>Завершает запись отменой; успех/ошибка (done/error) сохраняются, waiting/downloading -> cancelled.</summary>
    public DownloadEntry? MarkCancelled(int qid, string message = "")
    {
        lock (_lock)
        {
            var entry = FindLocked(qid);
            if (entry is null)
            {
                return null;
            }
            if (entry.Status != DownloadStatus.Done && entry.Status != DownloadStatus.Error)
            {
                entry.Status = DownloadStatus.Cancelled;
                entry.Message = message ?? "";
                entry.Speed = 0;
                entry.FinishedAt = NowSeconds();
            }
            return entry;
        }
    }

    /// <summary>
    /// Отменяет или удаляет одну запись. Возвращает: "" — записи нет; "removed" — терминальная
    /// запись удалена; "cancelled" — ожидающая сразу стала cancelled; "requested" — активной
    /// выставлен запрос отмены (статус изменит воркер через MarkCancelled/MarkDone/MarkError).
    /// </summary>
    public string Cancel(int qid)
    {
        var source = CancelUnderLock(qid, out var action);
        // Сигнал отмены подаём уже без замка: обработчики токена (остановка SteamCMD,
        // отмена HTTP-запроса) могут быть тяжёлыми и не должны блокировать очередь.
        if (source is not null)
        {
            SignalCancel(source);
        }
        return action;
    }

    /// <summary>
    /// То же, что Cancel, но сигнал CancellationTokenSource подаётся в фоновом потоке.
    /// Интерфейс вызывает этот вариант, чтобы остановка SteamCMD и отмена сетевых
    /// запросов не подвешивали окно очереди и не приводили к взаимной блокировке.
    /// </summary>
    public string CancelDeferred(int qid)
    {
        var source = CancelUnderLock(qid, out var action);
        if (source is not null)
        {
            // Планируем отмену в пуле потоков: сам метод возвращается сразу.
            ThreadPool.QueueUserWorkItem(_ => SignalCancel(source));
        }
        return action;
    }

    /// <summary>Меняет состояние записи под замком и возвращает токен, который нужно отменить.</summary>
    private CancellationTokenSource? CancelUnderLock(int qid, out string action)
    {
        lock (_lock)
        {
            var entry = FindLocked(qid);
            if (entry is null)
            {
                action = "";
                return null;
            }
            if (DownloadStatus.Terminal.Contains(entry.Status))
            {
                _entries.Remove(entry);
                action = "removed";
                return null;
            }
            if (entry.Status == DownloadStatus.Waiting)
            {
                entry.Status = DownloadStatus.Cancelled;
                entry.Speed = 0;
                entry.FinishedAt = NowSeconds();
                action = "cancelled";
                return null;
            }
            // Активная загрузка: просим воркер остановиться; статус пока остаётся downloading.
            entry.CancelRequested = true;
            action = "requested";
            return entry.CancelSource;
        }
    }

    /// <summary>Безопасно подаёт сигнал отмены: ошибки обработчиков не должны ломать интерфейс.</summary>
    private static void SignalCancel(CancellationTokenSource source)
    {
        try
        {
            source.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // Источник уже освобождён — запрос всё равно зафиксирован флагом CancelRequested.
        }
        catch (AggregateException)
        {
            // Один из обработчиков бросил исключение: остальные уже получили сигнал.
        }
    }

    /// <summary>
    /// Просит отменить все ожидающие и активные записи (завершённые не трогает).
    /// Возвращает действия по записям в порядке очереди: "cancelled" для ожидающих,
    /// "requested" для активных.
    /// </summary>
    public List<string> CancelAll()
    {
        var sources = CancelAllUnderLock(out var actions);
        foreach (var source in sources)
        {
            SignalCancel(source);
        }
        return actions;
    }

    /// <summary>Отмена всех загрузок без блокировки вызывающего потока (для UI и закрытия окна).</summary>
    public List<string> CancelAllDeferred()
    {
        var sources = CancelAllUnderLock(out var actions);
        foreach (var source in sources)
        {
            ThreadPool.QueueUserWorkItem(_ => SignalCancel(source));
        }
        return actions;
    }

    /// <summary>Помечает все ожидающие и активные записи отменёнными и собирает токены для сигнала.</summary>
    private List<CancellationTokenSource> CancelAllUnderLock(out List<string> actions)
    {
        var sources = new List<CancellationTokenSource>();
        actions = new List<string>();
        lock (_lock)
        {
            foreach (var entry in _entries)
            {
                if (entry.Status == DownloadStatus.Waiting)
                {
                    entry.Status = DownloadStatus.Cancelled;
                    entry.Speed = 0;
                    entry.FinishedAt = NowSeconds();
                    actions.Add("cancelled");
                }
                else if (entry.Status == DownloadStatus.Downloading)
                {
                    entry.CancelRequested = true;
                    sources.Add(entry.CancelSource);
                    actions.Add("requested");
                }
            }
        }
        return sources;
    }

    /// <summary>Удаляет запись любого статуса; true, если она существовала.</summary>
    public bool Remove(int qid)
    {
        lock (_lock)
        {
            var entry = FindLocked(qid);
            if (entry is null)
            {
                return false;
            }
            _entries.Remove(entry);
            return true;
        }
    }

    /// <summary>Удаляет все завершённые (done/error/cancelled) записи; возвращает, сколько удалено.</summary>
    public int ClearFinished()
    {
        lock (_lock)
        {
            var before = _entries.Count;
            _entries.RemoveAll(entry => DownloadStatus.Terminal.Contains(entry.Status));
            return before - _entries.Count;
        }
    }

    /// <summary>Число записей в очереди (включая завершённые, ещё не убранные).</summary>
    public int Count
    {
        get
        {
            lock (_lock)
            {
                return _entries.Count;
            }
        }
    }

    /// <summary>Полностью очищает очередь (например, при закрытии окна).</summary>
    public void Clear()
    {
        lock (_lock)
        {
            _entries.Clear();
        }
    }
}
