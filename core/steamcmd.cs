using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace NiceSlop.Core;

/// <summary>
/// Ошибка SteamCMD: не удалось подготовить инструмент или скачать элемент Workshop.
/// Текст сообщения показывается пользователю/пишется в журнал.
/// </summary>
public sealed class SteamCMDError : Exception
{
    public SteamCMDError(string message) : base(message)
    {
    }
}

/// <summary>
/// Обновление карт Workshop без входа в Steam через официальный SteamCMD (порт steamcmd.py).
/// Публичный Steam Web API даёт только метаданные; сами архивы скачивает SteamCMD после
/// анонимного входа (+login anonymous). Пароль/аккаунт Steam в приложении не вводятся.
/// </summary>
public static class SteamCmd
{
    // Официальные адреса архива SteamCMD: основной CDN и запасной (на случай обрыва/недоступности).
    public static readonly string[] Urls =
    {
        "https://media.steampowered.com/client/installer/steamcmd.zip",
        "https://steamcdn-a.akamaihd.net/client/installer/steamcmd.zip",
    };

    // Строка успешного скачивания элемента: "Success. Downloaded item 3000000011 ...".
    private static readonly Regex SuccessRegex = new(@"Success\.\s+Downloaded item\s+(\d+)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    // Процент прогресса SteamCMD: "[ 50%] ...".
    private static readonly Regex PercentRegex = new(@"\[\s*(\d+)%\]", RegexOptions.CultureInvariant | RegexOptions.Compiled);

    /// <summary>Удаляет папку рекурсивно, проглатывая ошибки (временные файлы, которые могли исчезнуть).</summary>
    private static void DeleteTreeQuietly(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch (Exception)
        {
            // Очистка временных файлов не должна маскировать исходную ошибку/отмену.
        }
    }

    /// <summary>Удаляет файл, проглатывая ошибки (архив мог быть уже удалён или занят).</summary>
    private static void DeleteFileQuietly(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception)
        {
            // Не критично для дальнейшей работы.
        }
    }

    /// <summary>
    /// Останавливает SteamCMD и его дочерние процессы без консольного окна: сначала Kill дерева
    /// процессов и ожидание до 4 c, затем (если процесс жив) taskkill /PID ... /T /F и ещё до 4 c.
    /// </summary>
    private static void StopProcess(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                if (!process.WaitForExit(4000))
                {
                    // Запасной вариант, как в старом коде: taskkill завершает всё дерево по PID.
                    try
                    {
                        var info = new ProcessStartInfo
                        {
                            FileName = "taskkill",
                            UseShellExecute = false,
                            CreateNoWindow = true,
                            RedirectStandardOutput = true,
                            RedirectStandardError = true,
                        };
                        info.ArgumentList.Add("/PID");
                        info.ArgumentList.Add(process.Id.ToString(System.Globalization.CultureInfo.InvariantCulture));
                        info.ArgumentList.Add("/T");
                        info.ArgumentList.Add("/F");
                        using var killer = Process.Start(info);
                        killer?.WaitForExit(10000);
                    }
                    catch (Exception)
                    {
                        // Не удалось запустить taskkill — процесс мог уже завершиться.
                    }
                    process.WaitForExit(4000);
                }
            }
        }
        catch (Exception)
        {
            // Процесс уже завершён/недоступен — ничего не делаем.
        }
    }

    /// <summary>
    /// Возвращает steamcmd.exe, при необходимости скачивая официальный архив Valve в
    /// &lt;toolsDir&gt;/steamcmd. Оба адреса пробуются с двумя попытками; log получает сообщения
    /// о скачивании/готовности. Отмена -> OperationCanceledException с удалением временных файлов.
    /// Ошибка -> SteamCMDError("SteamCMD download failed: ...").
    /// </summary>
    public static async Task<string> EnsureSteamCmdAsync(string toolsDir, Action<string>? log = null, CancellationToken cancel = default,
        string? url = null, HttpClient? session = null)
    {
        var root = Path.Combine(toolsDir, "steamcmd");
        var existing = Path.Combine(root, "steamcmd.exe");
        // Уже подготовленный инструмент не трогаем и не скачиваем заново.
        if (File.Exists(existing))
        {
            return existing;
        }
        cancel.ThrowIfCancellationRequested();
        // Незавершённая/битая установка: начинаем с чистой папки.
        DeleteTreeQuietly(root);
        Directory.CreateDirectory(root);
        var archivePath = Path.Combine(root, "steamcmd.zip.part");
        // Свой клиент создаём только если вызывающий не передал готовый (тогда и освобождаем его сами).
        var client = session ?? Networking.CreateHttpClient();
        var ownClient = session is null;
        var sources = url is not null ? new[] { url } : Urls;
        Exception? lastError = null;
        try
        {
            // Две попытки пройти все источники; между попытками — пауза.
            for (var attempt = 0; attempt < 2; attempt++)
            {
                foreach (var source in sources)
                {
                    cancel.ThrowIfCancellationRequested();
                    log?.Invoke("SteamCMD: downloading from Valve…");
                    string? candidate = null;
                    try
                    {
                        // Скачивание потоково; общий таймаут на попытку 60 c (отмена пользователя — отдельно).
                        using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel))
                        {
                            timeout.CancelAfter(TimeSpan.FromSeconds(60));
                            using var request = new HttpRequestMessage(HttpMethod.Get, source);
                            request.Headers.TryAddWithoutValidation("Accept", "application/zip, */*");
                            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
                            response.EnsureSuccessStatusCode();
                            var contentType = (response.Content.Headers.ContentType?.MediaType ?? "").ToLowerInvariant();
                            // HTML-страница вместо архива означает ошибку/CDN-заглушку — архивом это не является.
                            if (contentType.Contains("html", StringComparison.Ordinal))
                            {
                                throw new SteamCMDError("Valve returned an HTML page instead of the archive");
                            }
                            var total = response.Content.Headers.ContentLength ?? 0;
                            long received = 0;
                            var nextReport = 25;
                            using var input = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
                            using (var output = new FileStream(archivePath, FileMode.Create, FileAccess.Write, FileShare.None, 262144))
                            {
                                var buffer = new byte[262144];
                                while (true)
                                {
                                    cancel.ThrowIfCancellationRequested();
                                    var read = await input.ReadAsync(buffer.AsMemory(0, buffer.Length), timeout.Token).ConfigureAwait(false);
                                    if (read <= 0)
                                    {
                                        break;
                                    }
                                    await output.WriteAsync(buffer.AsMemory(0, read), timeout.Token).ConfigureAwait(false);
                                    received += read;
                                    // Процент сообщаем шагами по 25% (25, 50, 75, 100) и только при известном размере.
                                    if (total > 0 && log is not null)
                                    {
                                        var percent = (int)(received * 100 / total);
                                        if (percent >= nextReport)
                                        {
                                            log($"SteamCMD: download {Math.Min(percent, 100)}%");
                                            nextReport = Math.Min(100, percent / 25 * 25 + 25);
                                        }
                                    }
                                }
                            }
                        }
                        // Распаковка архива в папку steamcmd с защитой от path traversal и отменой.
                        using (var zipStream = new FileStream(archivePath, FileMode.Open, FileAccess.Read, FileShare.Read))
                        using (var archive = new ZipArchive(zipStream, ZipArchiveMode.Read))
                        {
                            Core.SafeExtract(archive, root, cancel);
                        }
                        // Ищем steamcmd.exe в корне, а если архив вложил его в подпапку — рекурсивно.
                        candidate = Path.Combine(root, "steamcmd.exe");
                        if (!File.Exists(candidate))
                        {
                            try
                            {
                                candidate = Directory.EnumerateFiles(root, "steamcmd.exe", SearchOption.AllDirectories).FirstOrDefault();
                            }
                            catch (Exception)
                            {
                                candidate = null;
                            }
                        }
                    }
                    catch (OperationCanceledException) when (cancel.IsCancellationRequested)
                    {
                        // Отмена пользователя: чистим недокачанный архив и папку, пробрасываем.
                        DeleteFileQuietly(archivePath);
                        DeleteTreeQuietly(root);
                        throw;
                    }
                    catch (Exception error) when (error is HttpRequestException or OperationCanceledException or IOException
                                                     or UnauthorizedAccessException or InvalidDataException or SteamCMDError
                                                     or NotSupportedException or ArgumentException)
                    {
                        // Сеть/архив/распаковка: запоминаем причину, чистим папку и пробуем следующий источник.
                        lastError = error;
                        DeleteFileQuietly(archivePath);
                        DeleteTreeQuietly(root);
                        Directory.CreateDirectory(root);
                        continue;
                    }
                    // Архив обработан: временный файл больше не нужен.
                    DeleteFileQuietly(archivePath);
                    if (candidate is not null && File.Exists(candidate))
                    {
                        log?.Invoke("SteamCMD: ready");
                        return candidate;
                    }
                    // Архив корректен, но exe в нём не оказалось — считаем попытку неудачной.
                    lastError = new SteamCMDError("steamcmd.exe was not found in Valve's archive");
                    DeleteTreeQuietly(root);
                    Directory.CreateDirectory(root);
                }
                // Пауза после прохода по всем источникам (1.5 c после первой попытки, 3 c после второй).
                cancel.ThrowIfCancellationRequested();
                await Task.Delay(TimeSpan.FromSeconds(1.5 * (attempt + 1)), cancel).ConfigureAwait(false);
            }
        }
        finally
        {
            // Свой клиент освобождаем; переданный вызывающим — нет.
            if (ownClient)
            {
                client.Dispose();
            }
        }
        // Все попытки исчерпаны: папку убираем, чтобы не оставлять полусобранный инструмент.
        DeleteTreeQuietly(root);
        throw new SteamCMDError($"SteamCMD download failed: {lastError?.Message}");
    }

    /// <summary>Блокирующая обёртка EnsureSteamCmdAsync (для вызова из фонового потока/Task.Run).</summary>
    public static string EnsureSteamCmd(string toolsDir, Action<string>? log = null, CancellationToken cancel = default,
        string? url = null, HttpClient? session = null)
    {
        return EnsureSteamCmdAsync(toolsDir, log, cancel, url, session).GetAwaiter().GetResult();
    }

    /// <summary>true, если в папке (рекурсивно) есть хотя бы один файл *.vpk.</summary>
    private static bool AnyVpk(string folder)
    {
        try
        {
            if (!Directory.Exists(folder))
            {
                return false;
            }
            foreach (var path in Directory.EnumerateFiles(folder, "*.vpk", SearchOption.AllDirectories))
            {
                return true;
            }
        }
        catch (Exception)
        {
            // Недоступная папка равносильна отсутствию VPK.
        }
        return false;
    }

    /// <summary>
    /// Скачивает публичные карты CS2 анонимным SteamCMD. Команда:
    /// steamcmd +force_install_dir &lt;installDir&gt; +login anonymous +workshop_download_item 730 &lt;id&gt;... +quit.
    /// Вывод (stdout и stderr) читается построчно: проценты, ошибки "ERROR!", успешные элементы.
    /// Возвращает (найденные ID, строки ошибок): ID попадает в найденные, только если в
    /// &lt;installDir&gt;/steamapps/workshop/content/730/&lt;pid&gt; появился *.vpk. Отмена убивает дерево
    /// процессов и даёт OperationCanceledException. Окно консоли не создаётся.
    /// </summary>
    public static async Task<(HashSet<string> FoundIds, List<string> Errors)> DownloadWorkshopItemsAsync(
        string steamCmdPath, string installDir, IEnumerable<string> ids, Action<string>? log = null, CancellationToken cancel = default)
    {
        // Чистим ID: только непустые цифровые строки, без повторов, порядок сохраняется.
        var cleanIds = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        if (ids is not null)
        {
            foreach (var raw in ids)
            {
                var text = raw ?? "";
                if (text.Length > 0 && text.All(char.IsDigit) && seen.Add(text))
                {
                    cleanIds.Add(text);
                }
            }
        }
        var errors = new List<string>();
        if (cleanIds.Count == 0)
        {
            errors.Add("no workshop IDs");
            return (new HashSet<string>(StringComparer.Ordinal), errors);
        }
        var found = new HashSet<string>(StringComparer.Ordinal);
        Directory.CreateDirectory(installDir);
        cancel.ThrowIfCancellationRequested();

        // Собираем командную строку через ArgumentList: пробелы/спецсимволы в путях экранируются автоматически.
        var info = new ProcessStartInfo
        {
            FileName = steamCmdPath,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = new UTF8Encoding(false),
            StandardErrorEncoding = new UTF8Encoding(false),
            WorkingDirectory = Path.GetDirectoryName(Path.GetFullPath(steamCmdPath)) ?? "",
        };
        info.ArgumentList.Add("+force_install_dir");
        info.ArgumentList.Add(Path.GetFullPath(installDir));
        info.ArgumentList.Add("+login");
        info.ArgumentList.Add("anonymous");
        foreach (var pid in cleanIds)
        {
            info.ArgumentList.Add("+workshop_download_item");
            info.ArgumentList.Add("730");
            info.ArgumentList.Add(pid);
        }
        info.ArgumentList.Add("+quit");
        log?.Invoke($"SteamCMD: anonymous download, maps: {string.Join(", ", cleanIds)}");

        // Единый замок для строк вывода: stdout и stderr обрабатываются в разных потоках.
        var reportLock = new object();
        var lastReport = -25;
        void HandleLine(string? rawLine)
        {
            if (rawLine is null)
            {
                return;
            }
            var line = rawLine.Trim();
            if (line.Length == 0)
            {
                return;
            }
            lock (reportLock)
            {
                // 1. Ошибки SteamCMD: строки с "ERROR!", кроме безобидных сообщений локализации ILocalize.
                if (line.Contains("ERROR!", StringComparison.Ordinal) && !line.Contains("ILocalize", StringComparison.Ordinal))
                {
                    errors.Add(line);
                    log?.Invoke($"SteamCMD: {line}");
                }
                // 2. Прогресс: сообщаем о каждой пройденной четверти (25%, 50%, 75%, 100%).
                var percentMatch = PercentRegex.Match(line);
                if (percentMatch.Success
                    && int.TryParse(percentMatch.Groups[1].Value, System.Globalization.NumberStyles.Integer,
                        System.Globalization.CultureInfo.InvariantCulture, out var percent))
                {
                    if (percent >= lastReport + 25 && log is not null)
                    {
                        log($"SteamCMD: {Math.Min(percent, 100)}%");
                        lastReport = percent / 25 * 25;
                    }
                }
                // 3. Успешное скачивание элемента — пишем ID в журнал.
                var success = SuccessRegex.Match(line);
                if (success.Success && log is not null)
                {
                    log($"SteamCMD: downloaded workshop item {success.Groups[1].Value}");
                }
            }
        }

        using var process = new Process { StartInfo = info };
        process.OutputDataReceived += (_, args) => HandleLine(args.Data);
        process.ErrorDataReceived += (_, args) => HandleLine(args.Data);
        try
        {
            if (!process.Start())
            {
                throw new SteamCMDError("SteamCMD could not be started");
            }
        }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            // Не удалось запустить процесс (нет файла/прав) — сообщаем как ошибку SteamCMD.
            throw new SteamCMDError($"SteamCMD could not be started: {error.Message}");
        }
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        // При отмене сразу завершаем дерево процессов, чтобы не ждать следующей строки вывода.
        using var registration = cancel.Register(() =>
        {
            try
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                }
            }
            catch (Exception)
            {
                // Процесс уже завершился — отмена всё равно будет обработана ниже.
            }
        });
        try
        {
            // Ждём завершения; после этого WaitForExit() без таймаута дожидается обработки буфера вывода.
            await process.WaitForExitAsync().ConfigureAwait(false);
            process.WaitForExit();
        }
        finally
        {
            // Если процесс всё ещё жив (например, исключение/отмена), аккуратно останавливаем его.
            if (!process.HasExited)
            {
                if (cancel.IsCancellationRequested)
                {
                    StopProcess(process);
                }
                else
                {
                    try
                    {
                        process.WaitForExit(10000);
                    }
                    catch (Exception)
                    {
                        // Игнорируем — ниже проверим HasExited.
                    }
                    if (!process.HasExited)
                    {
                        StopProcess(process);
                    }
                }
            }
        }
        // Отмена после запуска: результат не используем, временные файлы уберёт вызывающий код.
        cancel.ThrowIfCancellationRequested();

        // Ищем результаты: папка карты должна существовать и содержать хотя бы один VPK.
        var workshopRoot = Path.Combine(installDir, "steamapps", "workshop", "content", "730");
        foreach (var pid in cleanIds)
        {
            var folder = Path.Combine(workshopRoot, pid);
            if (AnyVpk(folder))
            {
                found.Add(pid);
            }
        }
        // SteamCMD не сообщил ошибок, но и карт нет — добавляем общую ошибку для UI.
        if (found.Count == 0 && errors.Count == 0)
        {
            errors.Add("SteamCMD finished without map files");
        }
        return (found, errors);
    }

    /// <summary>Блокирующая обёртка DownloadWorkshopItemsAsync (для фонового потока).</summary>
    public static (HashSet<string> FoundIds, List<string> Errors) DownloadWorkshopItems(
        string steamCmdPath, string installDir, IEnumerable<string> ids, Action<string>? log = null, CancellationToken cancel = default)
    {
        return DownloadWorkshopItemsAsync(steamCmdPath, installDir, ids, log, cancel).GetAwaiter().GetResult();
    }

    // Копирует папку рекурсивно в существующую целевую папку (аналог shutil.copytree(dirs_exist_ok=True)):
    // файлы перезаписываются, вложенные каталоги создаются.
    private static void CopyDirectory(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        foreach (var directory in Directory.EnumerateDirectories(source, "*", SearchOption.TopDirectoryOnly))
        {
            var name = Path.GetFileName(directory);
            CopyDirectory(directory, Path.Combine(destination, name));
        }
        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.TopDirectoryOnly))
        {
            var name = Path.GetFileName(file);
            File.Copy(file, Path.Combine(destination, name), overwrite: true);
        }
    }

    /// <summary>
    /// Атомарно заменяет &lt;destinationDir&gt;/&lt;pid&gt; свежескачанной картой из
    /// &lt;installDir&gt;/steamapps/workshop/content/730/&lt;pid&gt;. Копия собирается во временной
    /// .tmp_&lt;pid&gt;, рядом пишется маркер niceslop_info.json (version_ts,
    /// steam_time_updated_at_download, downloaded_at, source="steam", download_source="steam",
    /// method="steamcmd-anonymous", archive=null). Старая папка уходит в &lt;pid&gt;.old; при сбое
    /// она возвращается на место, временная папка удаляется. Возвращает путь установленной папки.
    /// Если Steam не вернул карту с VPK — SteamCMDError("Steam did not return map files for &lt;pid&gt;").
    /// </summary>
    public static string InstallWorkshopItem(string installDir, string pid, string destinationDir, long? versionTs = null)
    {
        var id = pid ?? "";
        var source = Path.Combine(installDir, "steamapps", "workshop", "content", "730", id);
        // Проверяем, что источник существует и содержит VPK, прежде чем что-либо трогать в 730.
        if (!Directory.Exists(source) || !AnyVpk(source))
        {
            throw new SteamCMDError($"Steam did not return map files for {id}");
        }
        var destination = destinationDir ?? "";
        Directory.CreateDirectory(destination);
        var final = Path.Combine(destination, id);
        var temporary = Path.Combine(destination, ".tmp_" + id);
        var backup = Path.Combine(destination, id + ".old");
        // Остатки прошлой неудачной установки не должны смешиваться с новой копией.
        if (Directory.Exists(temporary))
        {
            DeleteTreeQuietly(temporary);
        }
        Directory.CreateDirectory(temporary);
        var madeBackup = false;
        try
        {
            // 1. Копируем скачанные файлы во временную папку.
            CopyDirectory(source, temporary);
            // 2. Маркер: version_ts — версия из Steam API либо текущее время; дата скачивания — сейчас.
            var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            var stamp = versionTs.HasValue && versionTs.Value != 0 ? versionTs.Value : now;
            var marker = new JsonObject
            {
                ["version_ts"] = stamp,
                ["steam_time_updated_at_download"] = versionTs.HasValue ? JsonValue.Create(versionTs.Value) : null,
                ["downloaded_at"] = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
                ["source"] = "steam",
                ["download_source"] = "steam",
                ["method"] = "steamcmd-anonymous",
                ["archive"] = null,
            };
            var markerPath = Path.Combine(temporary, Core.MapInfoName);
            if (!Storage.WriteJson(markerPath, marker))
            {
                throw new IOException($"Не удалось записать маркер карты: {markerPath}");
            }
            // 3. Старую установленную папку уводим в .old (если она есть), затем ставим новую.
            if (Directory.Exists(final))
            {
                if (Directory.Exists(backup))
                {
                    DeleteTreeQuietly(backup);
                }
                Directory.Move(final, backup);
                madeBackup = true;
            }
            Directory.Move(temporary, final);
            // 4. Успех: резервная копия больше не нужна.
            if (madeBackup)
            {
                DeleteTreeQuietly(backup);
            }
        }
        catch (Exception)
        {
            // Сбой: временную папку удаляем, старую установку возвращаем на место, если её уже успели убрать.
            DeleteTreeQuietly(temporary);
            if (madeBackup && Directory.Exists(backup) && !Directory.Exists(final))
            {
                try
                {
                    Directory.Move(backup, final);
                }
                catch (Exception)
                {
                    // Не смогли вернуть backup — исходная ошибка важнее, пробрасываем её.
                }
            }
            throw;
        }
        return final;
    }

    /// <summary>Проверяет, что установленная папка &lt;destinationDir&gt;/&lt;pid&gt; существует и содержит непустой *.vpk.</summary>
    public static bool InstalledMapReady(string destinationDir, string pid)
    {
        var folder = Path.Combine(destinationDir ?? "", pid ?? "");
        try
        {
            if (!Directory.Exists(folder))
            {
                return false;
            }
            foreach (var path in Directory.EnumerateFiles(folder, "*.vpk", SearchOption.AllDirectories))
            {
                try
                {
                    if (new FileInfo(path).Length > 0)
                    {
                        return true;
                    }
                }
                catch (Exception)
                {
                    // Слишком занятый/исчезнувший файл пропускаем.
                }
            }
            return false;
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>
    /// Удаляет временные скачивания SteamCMD, не трогая установленные карты. pid == null —
    /// удалить всё дерево &lt;installRoot&gt;; иначе только .../content/730/&lt;pid&gt; и пустые
    /// служебные папки (730, content, workshop, steamapps, root). Ошибки не бросаются:
    /// пишутся в log, метод возвращает false.
    /// </summary>
    public static bool CleanupWorkshopTemp(string installRoot, string? pid = null, Action<string>? log = null)
    {
        try
        {
            var root = installRoot ?? "";
            // 1. Полная очистка временного дерева SteamCMD.
            if (pid is null)
            {
                if (Directory.Exists(root))
                {
                    Directory.Delete(root, recursive: true);
                }
                return true;
            }
            // Нецифровой pid не может быть именем папки карты — ничего не удаляем.
            if (pid.Length == 0 || !pid.All(char.IsDigit))
            {
                return true;
            }
            var workshopRoot = Path.Combine(root, "steamapps", "workshop", "content", "730");
            var target = Path.Combine(workshopRoot, pid);
            if (Directory.Exists(target))
            {
                Directory.Delete(target, recursive: true);
            }
            // Убираем только пустые служебные папки: 730, content, workshop, steamapps, root.
            var parents = new List<string> { workshopRoot };
            var cursor = workshopRoot;
            for (var level = 0; level < 4; level++)
            {
                var parent = Path.GetDirectoryName(cursor);
                if (string.IsNullOrEmpty(parent))
                {
                    break;
                }
                parents.Add(parent);
                cursor = parent;
            }
            foreach (var directory in parents)
            {
                try
                {
                    // Непустые папки (чужие/незавершённые загрузки) не трогаем: Delete без рекурсии.
                    if (Directory.Exists(directory))
                    {
                        Directory.Delete(directory, recursive: false);
                    }
                }
                catch (Exception)
                {
                    // Папка не пуста или занята — оставляем как есть.
                }
            }
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            // Установленная карта важнее временных файлов: сообщаем в журнал и возвращаем false.
            try
            {
                log?.Invoke($"Не удалось удалить временные файлы SteamCMD: {error.Message}");
            }
            catch (Exception)
            {
                // Ошибка самого логгера не должна выходить наружу.
            }
            return false;
        }
    }
}
