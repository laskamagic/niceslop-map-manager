using System.Text;

namespace NiceSlop.Core;

/// <summary>Уровень события журнала: обычное, предупреждение или ошибка.</summary>
public enum LogLevel
{
    Info,
    Warn,
    Error,
}

/// <summary>Строка журнала вместе с уровнем для цветной подсветки в окне журнала.</summary>
public readonly record struct LogEntry(string Text, LogLevel Level);

/// <summary>
/// Определяет уровень уже записанной строки журнала по тексту. Нужен для
/// истории из файла, где уровень не хранится отдельным полем.
/// </summary>
public static class LogClassifier
{
    private static readonly string[] ErrorMarkers =
    {
        "ошибка", "error", "failed", "не удалось", "исключен", "exception", "traceback",
        "no data", "no map files", "not found", "не найден", "не запустил", "не ответил",
        "could not", "refused", "denied", "invalid",
    };

    private static readonly string[] WarnMarkers =
    {
        "warning", "предупреж", "пауза", "pause", "лимит", "rate", "пропущ", "пропущен",
        "no vpk", "no_path", "недоступ", "проблем", "повтор", "ожидан", "отмен",
    };

    /// <summary>Возвращает уровень строки: сначала проверяются признаки ошибки, затем предупреждения.</summary>
    public static LogLevel Classify(string line)
    {
        string lower = (line ?? "").ToLowerInvariant();
        foreach (var marker in ErrorMarkers)
        {
            if (lower.Contains(marker, StringComparison.Ordinal))
            {
                return LogLevel.Error;
            }
        }
        foreach (var marker in WarnMarkers)
        {
            if (lower.Contains(marker, StringComparison.Ordinal))
            {
                return LogLevel.Warn;
            }
        }
        return LogLevel.Info;
    }
}

/// <summary>
/// Дневные файлы журнала и загрузка истории (порт старого logbook.py). Один файл на календарный
/// день: <logs>/niceslop_YYYY-MM-DD.log. При превышении 2 МБ текущий файл архивируется
/// с уникальным суффиксом, чтобы старые записи никогда не перезаписывались.
/// </summary>
public static class LogBook
{
    // Кодировка UTF-8 без BOM - так файлы читаются и старым, и новым кодом.
    private static readonly UTF8Encoding Utf8NoBom = new(false);

    /// <summary>Путь к сегодняшнему (или указанному дню) журналу в папке logs.</summary>
    public static string LogPath(RuntimePaths paths, DateTime? when = null)
    {
        var day = (when ?? DateTime.Now).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        return Path.Combine(paths.Logs, $"niceslop_{day}.log");
    }

    /// <summary>
    /// Дописывает одну строку в журнал. Если файл уже больше limitBytes, он переименовывается
    /// в niceslop_&lt;дата&gt;.old_HHmmss.log (при совпадении - с суффиксом _2, _3, ...),
    /// после чего создаётся новый файл. Любая ошибка ввода-вывода проглатывается: журнал не
    /// должен ломать действие пользователя.
    /// </summary>
    public static void AppendLine(string path, string line, long limitBytes = 2 * 1024 * 1024)
    {
        try
        {
            var target = Path.GetFullPath(path);
            var directory = Path.GetDirectoryName(target);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }
            // Ротация: только если файл уже существует и превысил порог.
            if (File.Exists(target) && new FileInfo(target).Length > limitBytes)
            {
                var stamp = DateTime.Now.ToString("HHmmss", System.Globalization.CultureInfo.InvariantCulture);
                var stem = Path.GetFileNameWithoutExtension(target);
                var extension = Path.GetExtension(target);
                var archive = Path.Combine(directory ?? "", $"{stem}.old_{stamp}{extension}");
                var number = 2;
                // Подбираем свободное имя: повторная ротация в ту же секунду не затрёт архив.
                while (File.Exists(archive))
                {
                    archive = Path.Combine(directory ?? "", $"{stem}.old_{stamp}_{number}{extension}");
                    number++;
                }
                File.Move(target, archive);
            }
            // Дописываем строку и перевод строки "\n" (не CRLF), как в старом коде.
            using var stream = new FileStream(target, FileMode.Append, FileAccess.Write,
                FileShare.ReadWrite | FileShare.Delete, 4096, FileOptions.None);
            var bytes = Utf8NoBom.GetBytes(line + "\n");
            stream.Write(bytes, 0, bytes.Length);
        }
        catch (Exception)
        {
            // Журналирование никогда не должно приводить к ошибке действия.
        }
    }

    /// <summary>
    /// Старые логи и датированные файлы, от старых к новым. Сначала учитываются
    /// niceslop_legacy.log в каталоге данных и в logs, затем niceslop_*.log из logs
    /// (сортировка по времени изменения, затем по имени). Недоступные файлы пропускаются.
    /// </summary>
    public static List<string> HistoryFiles(RuntimePaths paths)
    {
        var files = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        // Устаревшее имя в корне данных (перенесённый старый журнал).
        var legacyInBase = Path.Combine(paths.Base, "niceslop_legacy.log");
        try
        {
            if (File.Exists(legacyInBase) && seen.Add(Path.GetFullPath(legacyInBase)))
            {
                files.Add(legacyInBase);
            }
        }
        catch (Exception)
        {
            // Нечитаемый путь просто пропускаем.
        }
        // Устаревшее имя в папке logs (например, после ручного переноса).
        var legacyInLogs = Path.Combine(paths.Logs, "niceslop_legacy.log");
        try
        {
            if (File.Exists(legacyInLogs) && seen.Add(Path.GetFullPath(legacyInLogs)))
            {
                files.Add(legacyInLogs);
            }
        }
        catch (Exception)
        {
            // Нечитаемый путь просто пропускаем.
        }
        try
        {
            var dated = new List<(long Stamp, string Path)>();
            foreach (var path in Directory.EnumerateFiles(paths.Logs, "niceslop_*.log", SearchOption.TopDirectoryOnly))
            {
                // Шаблон на Windows регистронезависим; дополнительно проверяем префикс и расширение.
                var name = Path.GetFileName(path);
                if (!name.StartsWith("niceslop_", StringComparison.OrdinalIgnoreCase)
                    || !name.EndsWith(".log", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                try
                {
                    var info = new FileInfo(path);
                    if (!info.Exists)
                    {
                        continue;
                    }
                    // Время в наносекундах (100-нс тики * 100) - как st_mtime_ns в старом коде.
                    var stamp = info.LastWriteTimeUtc.Ticks * 100L;
                    dated.Add((stamp, path));
                }
                catch (Exception)
                {
                    // Отдельный недоступный файл не должен ломать всю историю.
                }
            }
            // Сортировка как в старом коде: (mtime_ns, name), имя сравнивается посимвольно.
            dated.Sort((a, b) =>
            {
                var byStamp = a.Stamp.CompareTo(b.Stamp);
                return byStamp != 0 ? byStamp : StringComparer.Ordinal.Compare(Path.GetFileName(a.Path), Path.GetFileName(b.Path));
            });
            foreach (var item in dated)
            {
                if (seen.Add(Path.GetFullPath(item.Path)))
                {
                    files.Add(item.Path);
                }
            }
        }
        catch (Exception)
        {
            // Папка logs недоступна - возвращаем то, что уже нашли.
        }
        return files;
    }

    /// <summary>
    /// Читает хвост истории журналов: с конца, суммарно не более maxBytes байт и не более
    /// maxLines последних строк. Более старые файлы читаются, только если в новые не уместился лимит.
    /// Битые байты UTF-8 заменяются символом замены (как errors="replace").
    /// </summary>
    public static List<string> LoadHistory(RuntimePaths paths, int maxBytes = 262144, int maxLines = 3500)
    {
        var files = HistoryFiles(paths);
        if (files.Count == 0)
        {
            return new List<string>();
        }
        var remaining = Math.Max(0L, (long)maxBytes);
        var chunks = new List<string>();
        // Идём от самых новых файлов к старым, набирая не больше remaining байт.
        for (var index = files.Count - 1; index >= 0; index--)
        {
            if (remaining <= 0)
            {
                break;
            }
            try
            {
                using var stream = new FileStream(files[index], FileMode.Open, FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete);
                var size = stream.Length;
                var take = Math.Min(size, remaining);
                if (take > 0)
                {
                    stream.Seek(size - take, SeekOrigin.Begin);
                    var buffer = new byte[take];
                    // Дочитываем весь запрошенный хвост: один Read может вернуть меньше байт.
                    var offset = 0;
                    while (offset < buffer.Length)
                    {
                        var read = stream.Read(buffer, offset, buffer.Length - offset);
                        if (read <= 0)
                        {
                            break;
                        }
                        offset += read;
                    }
                    var text = Utf8NoBom.GetString(buffer, 0, offset);
                    chunks.Add(text);
                    remaining -= take;
                }
            }
            catch (Exception)
            {
                // Нечитаемый файл пропускаем - остальная история остаётся доступной.
            }
        }
        // chunks собраны от новых к старым; разворачиваем в хронологический порядок и склеиваем.
        chunks.Reverse();
        var joined = string.Join("\n", chunks);
        var lines = Catalog.SplitLines(joined);
        if (maxLines <= 0)
        {
            return new List<string>();
        }
        if (lines.Count > maxLines)
        {
            lines = lines.GetRange(lines.Count - maxLines, maxLines);
        }
        return lines;
    }
}
