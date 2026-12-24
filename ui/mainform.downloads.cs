using System.Diagnostics;
using System.IO.Compression;
using NiceSlop.Core;
using CoreLib = NiceSlop.Core.Core;

namespace NiceSlop.UI;

/// <summary>
/// Действия главного окна: выбор карты, очередь и загрузки, обновления Steam,
/// удаление, запуск игры, открытие папок и документов, дочерние окна и закрытие.
/// </summary>
public sealed partial class MainForm
{
    // ============================== выбор карты ==============================

    /// <summary>Выбирает карту в списке и обновляет правую панель.</summary>
    internal void SelectPid(string pid)
    {
        if (!_state.Maps.ContainsKey(pid) || pid == _selectedPid)
        {
            return;
        }
        _selectedPid = pid;
        _mapView.SetSelected(pid);
        _detailDirty = true;
        RefreshDetailPanel();
    }

    // ============================== очередь ==================================

    private string QueueButtonText()
    {
        int pending = _queue.PendingIds().Count;
        return pending > 0 ? Tr("queue_btn_count", ("n", pending)) : Tr("queue_btn");
    }

    /// <summary>Есть ли что отменять: ожидающие/активные загрузки или проверка Steam.</summary>
    internal bool HasCancelableWork =>
        _queue.PendingIds().Count > 0 || _steamUpdateWaiting || _steamUpdateRunning;

    private void UpdateQueueButton()
    {
        if (_queueButton is not null && !_queueButton.IsDisposed)
        {
            _queueButton.SetText(QueueButtonText());
        }
    }

    /// <summary>Локализованное название источника задания очереди.</summary>
    internal string QueueSourceLabel(DownloadEntry entry)
    {
        if (entry.Kind == "steam_update")
        {
            return Tr("queue_source_steam_update");
        }
        string key = entry.Source switch
        {
            "steam" => "queue_source_steam",
            "yandex" => "queue_source_yandex",
            "web" => "queue_source_web",
            _ => "",
        };
        return key.Length > 0 ? Tr(key) : Tr("queue_unknown_source");
    }

    /// <summary>Ставит одну карту в очередь на скачивание или обновление.</summary>
    internal void QueueOne(string pid)
    {
        if (!_state.Maps.TryGetValue(pid, out var map) || map.Cloud is null ||
            string.IsNullOrWhiteSpace(_state.Config.WorkshopPath))
        {
            return;
        }
        if (!GuardCs2())
        {
            return;
        }
        if (_activePid is null && _pending.Count == 0)
        {
            _batchCurrent = 0;
            _batchTotal = 1;
        }
        var queued = Enqueue(pid, kind: "download", source: map.Cloud.Source);
        if (queued is not null)
        {
            ShowDownloadQueue();
        }
    }

    /// <summary>Ставит в очередь все отсутствующие и устаревшие карты выбранного источника.</summary>
    internal void UpdateAll()
    {
        if (string.IsNullOrWhiteSpace(_state.Config.WorkshopPath))
        {
            DarkDialog.Show(this, Tr("no_path"), AppInfo.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        var targets = _state.Maps.Values
            .Where(map => map.Cloud is not null &&
                          CoreLib.StatusOf(map, _state.Config.SizeMatchPercent, _state.Config.SizeMatchMinBytes)
                              is "missing" or "update" &&
                          !_pending.Contains(map.Id))
            .Select(map => map.Id)
            .ToList();
        if (targets.Count == 0)
        {
            SetStatus(Tr("ready"));
            Log(Tr("log_nothing_to_update"));
            return;
        }
        if (!GuardCs2())
        {
            return;
        }
        _batchCurrent = 0;
        _batchTotal = targets.Count;
        int added = 0;
        foreach (var pid in targets)
        {
            if (Enqueue(pid, kind: "download") is not null)
            {
                added++;
            }
        }
        Log(Tr("log_update_all_start", ("n", added)));
        if (added > 0)
        {
            ShowDownloadQueue();
        }
    }

    /// <summary>Добавляет запись в модель очереди и запускает последовательную загрузку.</summary>
    private DownloadEntry? Enqueue(string pid, CloudEntry? entry = null, string kind = "download", string? source = null)
    {
        if (_pending.Contains(pid) || !_state.Maps.TryGetValue(pid, out var map))
        {
            return null;
        }
        var raw = entry ?? map.Cloud ?? new CloudEntry();
        string sourceValue = source ?? raw.Source ?? "";
        var qentry = _queue.Add(pid, string.IsNullOrEmpty(map.Title) ? $"ID {pid}" : map.Title, sourceValue, kind);
        if (qentry is null)
        {
            return null;
        }
        _pending.Add(pid);
        BumpRevision(pid);
        EnqueueDownloadTask(qentry.Qid, pid, raw, kind);
        Log(Tr("queue_log_added", ("name", qentry.Title)));
        UpdateQueueButton();
        _queueForm?.RefreshQueue();
        RequestFrame();
        return qentry;
    }

    // Очередь выполняет задания строго по одному: каждое следующее продолжение
    // прикрепляется к хвосту предыдущего. Это сохраняет порядок и не запускает
    // несколько SteamCMD одновременно.
    private readonly object _downloadChainLock = new();
    private Task _downloadTail = Task.CompletedTask;

    private void EnqueueDownloadTask(int qid, string pid, CloudEntry entry, string kind)
    {
        lock (_downloadChainLock)
        {
            _downloadTail = _downloadTail.ContinueWith(
                _ => DownloadWorkerAsync(qid, pid, entry, kind),
                CancellationToken.None,
                TaskContinuationOptions.None,
                TaskScheduler.Default).Unwrap();
        }
    }

    /// <summary>Фоновая задача одного задания очереди: скачивание, установка, отчёт.</summary>
    private async Task DownloadWorkerAsync(int qid, string pid, CloudEntry entry, string kind)
    {
        try
        {
            if (_closing)
            {
                return;
            }
            var qentry = _queue.Get(qid);
            if (qentry is null || qentry.Status == DownloadStatus.Cancelled)
            {
                PostToUi(() =>
                {
                    UpdateQueueButton();
                    _queueForm?.RefreshQueue();
                });
                return;
            }
            var cancel = qentry.CancelSource.Token;
            _queue.MarkDownloading(qid);
            string source = string.IsNullOrEmpty(qentry.Source) ? entry.Source ?? "yandex" : qentry.Source;
            PostToUi(() => BeginDownloadUi(qid, pid, source));
            try
            {
                string destination = _state.Config.WorkshopPath;
                long? wsUpdated = _state.Maps.GetValueOrDefault(pid)?.WsUpdated;
                await DownloadCoreAsync(pid, entry, destination, wsUpdated, cancel, qid).ConfigureAwait(false);
                PostToUi(() => FinishDownloadUi(qid, pid, true, "", false, kind));
            }
            catch (OperationCanceledException)
            {
                PostToUi(() => FinishDownloadUi(qid, pid, false, "", true, kind));
            }
            catch (Exception error)
            {
                PostToUi(() => FinishDownloadUi(qid, pid, false, error.Message, false, kind));
            }
        }
        catch (Exception error)
        {
            PostLog($"download worker: {error.Message}", LogLevel.Error);
        }
    }

    private void BeginDownloadUi(int qid, string pid, string source)
    {
        if (_closing || IsDisposed)
        {
            return;
        }
        _queue.MarkDownloading(qid);
        _activePid = pid;
        BumpRevision(pid);
        string sourceName = source is "yandex" or "web" or "steam" ? Tr("log_source_short_" + source) : source;
        Log(Tr("log_dl_start", ("name", MapDisplayTitle(pid)), ("source", sourceName)));
        if (_batchTotal > 1)
        {
            SetStatus($"[{_batchCurrent + 1}/{_batchTotal}] " +
                      Tr("dl_progress", ("title", MapDisplayTitle(pid)), ("done", "0 B"), ("total", "?"), ("speed", "?")));
        }
        UpdateQueueButton();
        _queueForm?.RefreshQueue();
        RequestFrame();
    }

    private void DownloadProgressUi(int qid, string pid, long done, long total, double speed)
    {
        if (_closing || IsDisposed)
        {
            return;
        }
        _queue.UpdateProgress(qid, done, total, speed);
        string prefix = _batchTotal > 1 ? $"[{_batchCurrent + 1}/{_batchTotal}] " : "";
        SetStatus(prefix + Tr("dl_progress", ("title", MapDisplayTitle(pid)), ("done", CoreLib.Human(done)),
            ("total", CoreLib.Human(total)), ("speed", CoreLib.Human(speed))));
        _queueForm?.RefreshQueue();
    }

    private void FinishDownloadUi(int qid, string pid, bool ok, string error, bool cancelled, string kind)
    {
        if (_closing || IsDisposed)
        {
            return;
        }
        _pending.Remove(pid);
        if (_activePid == pid)
        {
            _activePid = null;
        }
        BumpRevision(pid);
        string name = MapDisplayTitle(pid);
        var entry = _queue.Get(qid);
        string entryKind = entry?.Kind ?? kind;
        if (ok)
        {
            _queue.MarkDone(qid);
        }
        else if (cancelled)
        {
            _queue.MarkCancelled(qid, Tr("dl_cancel"));
        }
        else
        {
            _queue.MarkError(qid, error);
        }
        _batchCurrent++;
        if (ok)
        {
            _ = ScanLocalAsync(force: true, pid: pid);
            string message;
            if (entryKind == "steam_update")
            {
                _steamOk++;
                message = Tr("log_steam_item_ok", ("name", name));
            }
            else
            {
                message = Tr("dl_ok", ("name", name));
            }
            Log(message);
            SetStatus(message);
        }
        else if (cancelled)
        {
            string message = Tr("dl_cancel");
            Log($"{name}: {message}");
            SetStatus($"{name}: {message}");
        }
        else
        {
            string message;
            if (entryKind == "steam_update")
            {
                _steamFailed++;
                message = Tr("log_steam_item_fail", ("name", name), ("err", error));
            }
            else
            {
                message = Tr("dl_fail", ("name", name), ("err", error));
            }
            Log(message);
            SetStatus(message);
        }
        if (entryKind == "steam_update")
        {
            FinishSteamUpdateIfDone();
        }
        if (_pending.Count == 0)
        {
            _batchCurrent = 0;
            _batchTotal = 0;
        }
        UpdateQueueButton();
        _queueForm?.RefreshQueue();
        TouchCache();
        RequestFrame();
        if (_detailWindows.TryGetValue(pid, out var window) && !window.IsDisposed)
        {
            window.RefreshFromMain();
        }
    }

    /// <summary>Отменяет ожидающее/активное задание или убирает завершённую запись.</summary>
    internal string CancelQueueEntry(int qid)
    {
        var entry = _queue.Get(qid);
        if (entry is null)
        {
            return "";
        }
        string pid = entry.Pid ?? "";
        string name = string.IsNullOrEmpty(entry.Title) ? $"ID {pid}" : entry.Title;
        // Отмена активной загрузки сигналит токен в фоновом потоке: остановка
        // SteamCMD или HTTP-запроса не должна подвешивать окно очереди.
        string action = _queue.CancelDeferred(qid);
        if (action == "cancelled")
        {
            _pending.Remove(pid);
            BumpRevision(pid);
            Log(Tr("queue_log_waiting_cancelled", ("name", name)));
            FinishSteamUpdateIfDone();
        }
        else if (action == "requested")
        {
            Log(Tr("queue_log_active_cancel", ("name", name)));
        }
        else if (action == "removed")
        {
            Log(Tr("queue_log_removed", ("name", name)));
        }
        UpdateQueueButton();
        _queueForm?.RefreshQueue();
        RequestFrame();
        return action;
    }

    internal void ClearFinishedQueue()
    {
        int removed = _queue.ClearFinished();
        if (removed > 0)
        {
            Log(Tr("queue_log_cleared", ("n", removed)));
        }
        UpdateQueueButton();
        _queueForm?.RefreshQueue();
    }

    /// <summary>Отменяет все ожидающие и активные загрузки (кнопка в окне очереди).</summary>
    internal void CancelAllDownloads()
    {
        bool hadPending = _queue.PendingIds().Count > 0;
        bool hadWaiting = _steamUpdateWaiting;
        var actions = _queue.CancelAllDeferred();
        _steamUpdateWaiting = false;
        foreach (var entry in _queue.Entries())
        {
            if (entry.Status == DownloadStatus.Cancelled)
            {
                _pending.Remove(entry.Pid ?? "");
            }
        }
        if (actions.Count > 0 || hadPending || hadWaiting)
        {
            Log(Tr("log_cancel_requested"));
        }
        FinishSteamUpdateIfDone();
        UpdateQueueButton();
        _queueForm?.RefreshQueue();
        RequestFrame();
    }

    // ============================== SteamCMD-обновления ======================

    /// <summary>Проверяет версии через Steam API и обновляет устаревшие карты SteamCMD.</summary>
    internal void UpdateMapsFromSteam()
    {
        if (_steamUpdateWaiting || _steamUpdateRunning)
        {
            SetStatus(Tr("log_steam_update_running"));
            Log(Tr("log_steam_update_running"));
            return;
        }
        if (_state.Maps.Count == 0)
        {
            SetStatus(Tr("nothing_meta"));
            Log(Tr("nothing_meta"));
            return;
        }
        if (string.IsNullOrWhiteSpace(_state.Config.WorkshopPath))
        {
            DarkDialog.Show(this, Tr("no_path"), AppInfo.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        if (!_state.Config.AllowSteamApi)
        {
            WarnSteamApiDisabled();
            return;
        }
        _steamUpdateWaiting = true;
        Log(Tr("log_steam_update_check"));
        SetStatus(Tr("log_steam_update_waiting"));
        int count = RequestMeta(_state.Maps.Keys, true);
        if (count == 0 && _busyMeta.Count == 0)
        {
            MaybeStartSteamUpdate();
        }
    }

    private void MaybeStartSteamUpdate()
    {
        if (!_steamUpdateWaiting || _busyMeta.Count > 0 || _closing)
        {
            return;
        }
        _steamUpdateWaiting = false;
        if (!_state.Config.AllowSteamApi)
        {
            WarnSteamApiDisabled();
            return;
        }
        if (string.IsNullOrWhiteSpace(_state.Config.WorkshopPath) ||
            !Directory.Exists(_state.Config.WorkshopPath))
        {
            SetStatus(Tr("no_path"));
            Log(Tr("no_path"));
            return;
        }
        var targets = new List<string>();
        foreach (var map in _state.Maps.Values)
        {
            if (!map.Installed || _pending.Contains(map.Id))
            {
                continue;
            }
            string state = CoreLib.StatusOf(map, _state.Config.SizeMatchPercent, _state.Config.SizeMatchMinBytes);
            long ws = map.WsUpdated ?? 0;
            long local = map.LocalTs ?? 0;
            if (state != "ok" || (ws > 0 && local < ws - 60))
            {
                targets.Add(map.Id);
            }
        }
        if (targets.Count == 0)
        {
            SetStatus(Tr("log_steam_update_none"));
            Log(Tr("log_steam_update_none"));
            return;
        }
        if (!GuardCs2())
        {
            return;
        }
        _steamUpdateRunning = true;
        _steamOk = 0;
        _steamFailed = 0;
        int queued = 0;
        foreach (var pid in targets)
        {
            var map = _state.Maps.GetValueOrDefault(pid);
            var entry = new CloudEntry
            {
                Source = "steam",
                Modified = map?.WsUpdated,
                Name = $"{pid}.zip",
            };
            if (Enqueue(pid, entry, "steam_update", "steam") is not null)
            {
                queued++;
            }
        }
        if (queued == 0)
        {
            _steamUpdateRunning = false;
            return;
        }
        string message = Tr("log_steam_update_targets", ("n", queued));
        Log(message);
        SetStatus(message);
        ShowDownloadQueue();
    }

    private void FinishSteamUpdateIfDone()
    {
        if (!_steamUpdateRunning)
        {
            return;
        }
        bool active = _queue.Entries().Any(entry =>
            entry.Kind == "steam_update" && DownloadStatus.Pending.Contains(entry.Status));
        if (active)
        {
            return;
        }
        _steamUpdateRunning = false;
        string message = Tr("log_steam_update_done", ("ok", _steamOk), ("failed", _steamFailed));
        Log(message);
        SetStatus(message);
    }

    // ============================== скачивание файлов ========================

    /// <summary>Скачивает и устанавливает одну карту выбранным способом.</summary>
    private async Task DownloadCoreAsync(string pid, CloudEntry entry, string destination,
        long? wsUpdated, CancellationToken cancel, int qid)
    {
        if (entry.Source == "steam")
        {
            await DownloadFromSteamAsync(pid, entry, destination, wsUpdated, cancel).ConfigureAwait(false);
            return;
        }

        string href;
        if (entry.Source == "web")
        {
            href = (entry.Url ?? "").Trim();
            if (!System.Text.RegularExpressions.Regex.IsMatch(href, @"^https?://", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
            {
                throw new InvalidOperationException("web catalog entry has no valid download link");
            }
        }
        else
        {
            var yandex = new Yandex(_http, entry.Url ?? "");
            href = await yandex.HrefAsync(entry.Path ?? "/").ConfigureAwait(false);
        }

        string part = Path.Combine(_paths.TempDownloads, $"{pid}.zip.part");
        long total = entry.Size;
        long done = 0;
        var window = new Queue<(long Time, int Size)>();
        long lastReport = 0;
        var clock = Stopwatch.StartNew();
        try
        {
            using var response = await _http.GetAsync(href, HttpCompletionOption.ResponseHeadersRead, cancel).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            if (total == 0)
            {
                total = response.Content.Headers.ContentLength ?? 0;
            }
            await using (var stream = await response.Content.ReadAsStreamAsync(cancel).ConfigureAwait(false))
            await using (var handle = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None, 262144, useAsync: true))
            {
                var buffer = new byte[262144];
                int read;
                while ((read = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length), cancel).ConfigureAwait(false)) > 0)
                {
                    await handle.WriteAsync(buffer.AsMemory(0, read), cancel).ConfigureAwait(false);
                    done += read;
                    long nowMs = clock.ElapsedMilliseconds;
                    window.Enqueue((nowMs, read));
                    while (window.Count > 0 && nowMs - window.Peek().Time > 2000)
                    {
                        window.Dequeue();
                    }
                    // Обновляем прогресс не чаще, чем примерно шесть раз в секунду.
                    if (nowMs - lastReport > 150)
                    {
                        lastReport = nowMs;
                        double span = window.Count > 0 ? Math.Max((nowMs - window.Peek().Time) / 1000.0, 0.001) : 1.0;
                        double speed = window.Sum(item => (double)item.Size) / span;
                        long doneNow = done;
                        long totalNow = total;
                        PostToUi(() => DownloadProgressUi(qid, pid, doneNow, totalNow, speed));
                    }
                }
            }
        }
        catch
        {
            try
            {
                File.Delete(part);
            }
            catch
            {
                // Временный файл мог остаться заблокированным; его удалит очистка позже.
            }
            throw;
        }

        string archivePath = Path.Combine(_paths.TempDownloads, $"{pid}.zip");
        File.Move(part, archivePath, overwrite: true);
        PostToUi(() =>
        {
            string message = Tr("extracting", ("name", MapDisplayTitle(pid)));
            SetStatus(message);
            Log(message);
        });

        string temporary = Path.Combine(destination, $".tmp_{pid}");
        if (Directory.Exists(temporary))
        {
            try
            {
                Directory.Delete(temporary, true);
            }
            catch
            {
                // Если старый временный каталог не удаляется, установка сообщит об ошибке.
            }
        }
        Directory.CreateDirectory(temporary);
        string? backup = null;
        string final = Path.Combine(destination, pid);
        try
        {
            using (var archive = ZipFile.OpenRead(archivePath))
            {
                CoreLib.SafeExtract(archive, temporary, cancel);
            }
            bool hasVpk;
            try
            {
                hasVpk = Directory.EnumerateFiles(temporary, "*.vpk", SearchOption.AllDirectories).Any();
            }
            catch
            {
                hasVpk = false;
            }
            if (!hasVpk)
            {
                PostLog($"{pid}: {Tr("no_vpk")}", LogLevel.Warn);
            }
            var info = CoreLib.ScanVpk(temporary);
            long version = entry.Modified ?? wsUpdated ?? DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            CoreLib.WriteArchiveMarker(temporary, version, wsUpdated, info.MapName, entry.Url ?? "",
                entry.Source ?? "yandex", entry.Name, DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            if (cancel.IsCancellationRequested)
            {
                throw new OperationCanceledException(cancel);
            }
            if (Directory.Exists(final))
            {
                backup = Path.Combine(destination, $"{pid}.old");
                if (Directory.Exists(backup))
                {
                    Directory.Delete(backup, true);
                }
                Directory.Move(final, backup);
            }
            Directory.Move(temporary, final);
            if (backup is not null && Directory.Exists(backup))
            {
                Directory.Delete(backup, true);
            }
        }
        catch (InvalidDataException)
        {
            TryDeleteDirectory(temporary);
            throw new InvalidOperationException(Tr("bad_zip"));
        }
        catch
        {
            TryDeleteDirectory(temporary);
            // При любой ошибке после переноса старой версии возвращаем её на место,
            // чтобы установленная карта не пропала.
            if (backup is not null && !Directory.Exists(final) && Directory.Exists(backup))
            {
                try
                {
                    Directory.Move(backup, final);
                }
                catch
                {
                    // Если вернуть резервную копию не удалось, сообщение об ошибке
                    // загрузки всё равно дойдёт до пользователя.
                }
            }
            throw;
        }
        finally
        {
            try
            {
                File.Delete(archivePath);
            }
            catch
            {
                PostLog($"{pid}: не удалось удалить временный архив", LogLevel.Warn);
            }
        }
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, true);
            }
        }
        catch
        {
            // Очистка временного каталога не должна скрывать исходную ошибку.
        }
    }

    /// <summary>Загружает карту через анонимный SteamCMD и атомарно устанавливает её.</summary>
    private async Task DownloadFromSteamAsync(string pid, CloudEntry entry, string destination,
        long? wsUpdated, CancellationToken cancel)
    {
        void LogBackground(string text) => PostLog(text);
        string preparing = Tr("log_steamcmd_preparing");
        PostToUi(() => SetStatus(preparing));
        LogBackground(preparing);
        string installRoot = Path.Combine(_paths.TempDownloads, "steam");
        try
        {
            string steamcmd = await SteamCmd.EnsureSteamCmdAsync(_paths.Tools, log: LogBackground,
                cancel: cancel).ConfigureAwait(false);
            var (found, errors) = await SteamCmd.DownloadWorkshopItemsAsync(steamcmd, installRoot,
                new[] { pid }, log: LogBackground, cancel: cancel).ConfigureAwait(false);
            if (!found.Contains(pid))
            {
                throw new InvalidOperationException(errors.Count > 0 ? errors[^1] : "no map files from Steam");
            }
            string installing = Tr("log_steamcmd_installing");
            PostToUi(() => SetStatus(installing));
            LogBackground(installing);
            if (cancel.IsCancellationRequested)
            {
                throw new OperationCanceledException(cancel);
            }
            SteamCmd.InstallWorkshopItem(installRoot, pid, destination, entry.Modified ?? wsUpdated);
            if (!SteamCmd.InstalledMapReady(destination, pid))
            {
                throw new InvalidOperationException("map files were not found after install");
            }
        }
        finally
        {
            SteamCmd.CleanupWorkshopTemp(installRoot, null, log: LogBackground);
        }
    }

    // ============================== удаление =================================

    private bool GuardCs2()
    {
        while (CoreLib.Cs2Running())
        {
            var answer = DarkDialog.Show(this, Tr("cs2"), Tr("cs2_t"),
                MessageBoxButtons.RetryCancel, MessageBoxIcon.Warning);
            if (answer != DialogResult.Retry)
            {
                return false;
            }
        }
        return true;
    }

    internal void DeleteOne(string pid)
    {
        if (!_state.Maps.TryGetValue(pid, out var map) || string.IsNullOrWhiteSpace(_state.Config.WorkshopPath))
        {
            return;
        }
        string root = Path.GetFullPath(_state.Config.WorkshopPath);
        string target = Path.GetFullPath(Path.Combine(root, pid));
        string prefix = root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!pid.All(char.IsDigit) || !target.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            DarkDialog.Show(this, "unsafe path", AppInfo.AppName, MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }
        if (!GuardCs2())
        {
            return;
        }
        if (DarkDialog.Show(this, $"{map.Title}\n{target}", Tr("delete"), MessageBoxButtons.YesNo,
                MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) == DialogResult.Yes)
        {
            Log(Tr("log_delete_start", ("name", map.Title)));
            _ = DeleteWorkerAsync(new List<string> { pid });
        }
    }

    internal void DeleteAll()
    {
        var pids = _state.Maps.Values.Where(map => map.Installed).Select(map => map.Id).ToList();
        if (pids.Count == 0)
        {
            return;
        }
        long size = _state.Maps.Values.Where(map => map.Installed).Sum(map => map.LocalSize);
        int count = pids.Count;
        if (!GuardCs2())
        {
            return;
        }
        foreach (var (titleKey, messageKey) in new[]
                 {
                     ("del1_t", "del1"), ("del2_t", "del2"), ("del3_t", "del3"),
                 })
        {
            var answer = DarkDialog.Show(this, Tr(messageKey, ("n", count), ("size", CoreLib.Human(size))),
                Tr(titleKey), MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
            if (answer != DialogResult.Yes)
            {
                return;
            }
        }
        Log(Tr("log_delete_all_start", ("n", count)));
        _ = DeleteWorkerAsync(pids);
    }

    private async Task DeleteWorkerAsync(List<string> pids)
    {
        string root = _state.Config.WorkshopPath;
        foreach (var pid in pids)
        {
            try
            {
                string target = Path.Combine(root, pid);
                if (Directory.Exists(target))
                {
                    await Task.Run(() => Directory.Delete(target, true));
                }
                PostToUi(() => HandleDeleted(pid, true, ""));
            }
            catch (Exception error)
            {
                PostToUi(() => HandleDeleted(pid, false, error.Message));
            }
        }
    }

    private void HandleDeleted(string pid, bool ok, string error)
    {
        if (_closing || IsDisposed)
        {
            return;
        }
        if (ok)
        {
            _state.LocalCache.Remove(pid);
            if (_state.Maps.TryGetValue(pid, out var map))
            {
                CoreLib.ClearLocalState(map);
                CoreLib.RecomputeMode(map);
                BumpRevision(pid);
            }
            Log(Tr("deleted", ("name", MapDisplayTitle(pid))));
            TouchCache();
            RequestFrame();
            CloseMapDetails(pid);
        }
        else
        {
            Log(Tr("delete_fail", ("err", error)));
        }
    }

    // ============================== запуск CS2 ===============================

    internal void LaunchGame(string pid)
    {
        var (ok, reason) = LaunchAvailability(pid);
        if (!ok)
        {
            if (reason.Length > 0)
            {
                Log(reason);
                SetStatus(reason);
            }
            return;
        }
        // Если CS2 уже открыта, параметры запуска к ней не применятся; ждём,
        // пока пользователь закроет игру сам, и не завершаем процесс игры.
        while (CoreLib.Cs2Running())
        {
            var answer = DarkDialog.Show(this, Tr("launch_cs2_text"), Tr("launch_cs2_title"),
                MessageBoxButtons.RetryCancel, MessageBoxIcon.Warning);
            if (answer != DialogResult.Retry)
            {
                Log(Tr("launch_cs2_title"));
                return;
            }
        }
        (ok, reason) = LaunchAvailability(pid);
        if (!ok)
        {
            if (reason.Length > 0)
            {
                Log(reason);
                SetStatus(reason);
            }
            return;
        }
        string name = SelectedMapName(pid);
        if (IsSkyboxName(name))
        {
            if (DarkDialog.Show(this, Tr("skybox_launch_text", ("name", name)), Tr("skybox_launch_title"),
                    MessageBoxButtons.OKCancel, MessageBoxIcon.Warning) != DialogResult.OK)
            {
                Log(Tr("log_launch_cancelled"));
                return;
            }
        }
        else if (_state.Maps.TryGetValue(pid, out var map) && PrefabNames(map).Contains(name))
        {
            if (DarkDialog.Show(this, Tr("prefab_launch_text", ("name", name)), Tr("prefab_launch_title"),
                    MessageBoxButtons.OKCancel, MessageBoxIcon.Warning) != DialogResult.OK)
            {
                Log(Tr("log_prefab_launch_cancelled"));
                return;
            }
        }
        string steam = CoreLib.FindSteamExe();
        List<string> command;
        try
        {
            command = CoreLib.BuildLaunchCommand(steam, pid, name);
        }
        catch (Exception error)
        {
            string message = Tr("log_launch_error", ("err", error.Message));
            Log(message);
            SetStatus(message);
            return;
        }
        Log(Tr("log_launch_start", ("map", name)));
        try
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = command[0],
                UseShellExecute = false,
                WorkingDirectory = Path.GetDirectoryName(steam) ?? "",
            };
            foreach (var argument in command.Skip(1))
            {
                startInfo.ArgumentList.Add(argument);
            }
            Process.Start(startInfo);
        }
        catch (Exception error)
        {
            string message = Tr("log_launch_error", ("err", error.Message));
            Log(message);
            SetStatus(message);
            DarkDialog.Show(this, error.Message, Tr("launch_error_title"), MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }
        string done = Tr("log_launch_done", ("map", name));
        Log(done);
        SetStatus(done);
    }

    // ============================== папки и ссылки ===========================

    private void OpenDirectory(string path, string logKey)
    {
        try
        {
            if (!Directory.Exists(path))
            {
                Directory.CreateDirectory(path);
            }
            Process.Start(new ProcessStartInfo { FileName = path, UseShellExecute = true });
            Log(Tr(logKey, ("path", path)));
        }
        catch (Exception error)
        {
            DarkDialog.Show(this, error.Message, AppInfo.AppName, MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    internal void OpenDataFolder() => OpenDirectory(_paths.Base, "log_data_folder_open");

    internal void OpenLanguagesFolder() => OpenDirectory(_paths.Languages, "log_languages_folder_open");

    internal void OpenFolder(string? pid = null)
    {
        if (string.IsNullOrWhiteSpace(_state.Config.WorkshopPath))
        {
            DarkDialog.Show(this, Tr("no_path"), AppInfo.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        string root = Path.GetFullPath(_state.Config.WorkshopPath);
        string path = root;
        if (pid is not null)
        {
            if (!pid.All(char.IsDigit))
            {
                return;
            }
            path = Path.GetFullPath(Path.Combine(root, pid));
            string prefix = root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if (!path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }
        }
        if (!Directory.Exists(path))
        {
            DarkDialog.Show(this, Tr("folder_missing") + $"\n{path}", AppInfo.AppName,
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        try
        {
            Process.Start(new ProcessStartInfo { FileName = path, UseShellExecute = true });
            Log($"explorer: {path}");
        }
        catch (Exception error)
        {
            DarkDialog.Show(this, error.Message, AppInfo.AppName, MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    internal void OpenRootFolder() => OpenFolder(null);

    internal void OpenWorkshop(string pid)
    {
        if (!pid.All(char.IsDigit))
        {
            return;
        }
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = $"https://steamcommunity.com/sharedfiles/filedetails/?id={pid}",
                UseShellExecute = true,
            });
        }
        catch (Exception error)
        {
            Log($"workshop: {error.Message}");
        }
    }

    /// <summary>Ищет документ в папке данных, рядом с exe и в каталоге проекта.</summary>
    internal string? DocFile(string name)
    {
        var candidates = new List<string>
        {
            _paths.Base,
            Directory.GetParent(_paths.Base)?.FullName ?? _paths.Base,
            AppContext.BaseDirectory,
            Directory.GetParent(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar))?.FullName ?? AppContext.BaseDirectory,
            Environment.CurrentDirectory,
        };
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var baseDir in candidates)
        {
            if (string.IsNullOrEmpty(baseDir) || !seen.Add(Path.GetFullPath(baseDir)))
            {
                continue;
            }
            try
            {
                string candidate = Path.Combine(baseDir, name);
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }
            catch
            {
                // Некорректный путь-кандидат пропускаем.
            }
        }
        return null;
    }

    internal void OpenDocFile(string name)
    {
        string? doc = DocFile(name);
        if (doc is null)
        {
            DarkDialog.Show(this, Tr("open_missing", ("path", name)), AppInfo.AppName,
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        try
        {
            Process.Start(new ProcessStartInfo { FileName = doc, UseShellExecute = true });
            Log(Tr("log_help_doc_open", ("name", name)));
        }
        catch (Exception error)
        {
            DarkDialog.Show(this, Tr("open_failed", ("err", error.Message)), AppInfo.AppName,
                MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    // ============================== дочерние окна ============================

    private bool FocusWindow(Form? form)
    {
        if (form is null || form.IsDisposed)
        {
            return false;
        }
        try
        {
            if (form.WindowState == FormWindowState.Minimized)
            {
                form.WindowState = FormWindowState.Normal;
            }
            form.Activate();
            form.BringToFront();
            try
            {
                System.Media.SystemSounds.Asterisk.Play();
            }
            catch
            {
                // Звук уведомления необязателен.
            }
            return true;
        }
        catch
        {
            return false;
        }
    }

    internal void ShowSettings()
    {
        if (_closing)
        {
            return;
        }
        ReloadLanguages(true);
        if (_settingsForm is not null && !_settingsForm.IsDisposed)
        {
            if (FocusWindow(_settingsForm))
            {
                return;
            }
        }
        // Если выбранный язык удалили из папки, возвращаемся к русскому.
        if (!_languages.ContainsKey(_lang))
        {
            _lang = "ru";
            _state.Config.Language = "ru";
            BuildUi();
            RequestFrame(true);
        }
        Log(Tr("log_settings_open"));
        _settingsOpenUrls = (_state.Config.YandexUrl.Trim(), _state.Config.WebCatalogUrl.Trim(),
            _state.Config.CollectionUrl.Trim());
        var form = new SettingsForm(this);
        _settingsForm = form;
        PrepareOwned(form, "settings", 820, 720, rememberPosition: true);
        form.FormClosed += (_, _) =>
        {
            if (ReferenceEquals(_settingsForm, form))
            {
                _settingsForm = null;
            }
        };
        form.Show(this);
    }

    /// <summary>Вызывается окном настроек перед закрытием: фиксирует изменения и журнал.</summary>
    internal void OnSettingsClosed(SettingsForm form)
    {
        // Событие закрытия окна настроек пишет общий обработчик LogWindowClosed
        // (PrepareOwned), поэтому здесь только фиксируем изменения.
        if (!_closing)
        {
            LogPendingUrlChanges();
            MarkConfigDirty();
        }
        if (ReferenceEquals(_settingsForm, form))
        {
            _settingsForm = null;
        }
    }

    internal void ShowHelp()
    {
        if (FocusWindow(_helpForm))
        {
            return;
        }
        _helpForm = null;
        Log(Tr("log_help_open"));
        var form = new HelpForm(this);
        _helpForm = form;
        PrepareOwned(form, "help", 860, 680, rememberPosition: true);
        form.Show(this);
    }

    internal void ShowLog()
    {
        if (FocusWindow(_logForm))
        {
            return;
        }
        _logForm = null;
        Log(Tr("log_log_open"));
        var form = new LogForm(this);
        _logForm = form;
        PrepareOwned(form, "log", 840, 480, rememberPosition: true);
        form.Show(this);
    }

    internal void ShowWebCatalogHelp()
    {
        if (FocusWindow(_webHelpForm))
        {
            return;
        }
        _webHelpForm = null;
        Log(Tr("log_web_help_open"));
        var form = new WebHelpForm(this);
        _webHelpForm = form;
        PrepareOwned(form, "webhelp", 780, 620, rememberPosition: true);
        form.Show(this);
    }

    internal void ShowDownloadQueue()
    {
        if (_queueForm is not null && !_queueForm.IsDisposed)
        {
            _queueForm.RefreshQueue();
            FocusWindow(_queueForm);
            return;
        }
        _queueForm = null;
        Log(Tr("log_queue_open"));
        var form = new QueueForm(this);
        _queueForm = form;
        PrepareOwned(form, "queue", 660, 510, rememberPosition: true);
        form.Show(this);
    }

    internal void ShowMapDetails(string pid)
    {
        if (_detailWindows.TryGetValue(pid, out var existing) && !existing.IsDisposed)
        {
            existing.RefreshFromMain();
            FocusWindow(existing);
            return;
        }
        if (!_state.Maps.ContainsKey(pid))
        {
            return;
        }
        SelectPid(pid);
        Log(Tr("log_detail_open", ("title", MapDisplayTitle(pid))));
        var form = new MapDetailsForm(this, pid);
        _detailWindows[pid] = form;
        PrepareOwned(form, "map", 660, 520, rememberPosition: true);
        form.Show(this);
    }

    private void CloseMapDetails(string pid)
    {
        if (_detailWindows.TryGetValue(pid, out var form))
        {
            _detailWindows.Remove(pid);
            if (!form.IsDisposed)
            {
                form.Close();
            }
        }
    }

    /// <summary>Обновляет открытые окна подробностей, если данные карты изменились.</summary>
    private void RefreshOpenDetailWindows()
    {
        foreach (var (pid, window) in _detailWindows.ToList())
        {
            if (window.IsDisposed)
            {
                _detailWindows.Remove(pid);
                continue;
            }
            if (!_state.Maps.ContainsKey(pid))
            {
                CloseMapDetails(pid);
                continue;
            }
            if (window.ShownRevision != _rev.GetValueOrDefault(pid) || window.ShownLanguage != _lang)
            {
                window.RefreshFromMain();
            }
        }
    }

    // ============================== закрытие =================================

    private void OnFormClosing(object? sender, FormClosingEventArgs e)
    {
        if (_closing)
        {
            return;
        }
        // Запоминаем геометрию главного окна и всех открытых дочерних окон до
        // того, как они начнут закрываться вместе с приложением.
        CaptureWindowBounds("main", this);
        CaptureOpenWindowBounds();
        Log(Tr("log_closing"));
        _closing = true;
        _searchTimer.Stop();
        _saveTimer.Stop();
        _clockTimer.Stop();
        _scanCts?.Cancel();
        try
        {
            // При самом выходе из программы отмену подаём синхронно, чтобы
            // успеть остановить SteamCMD до завершения процесса.
            _queue.CancelAll();
        }
        catch
        {
            // Очередь могла уже завершиться.
        }
        // Дожидаемся фоновой записи и сохраняем финальный снимок синхронно:
        // так при закрытии окна на диске не остаётся наполовину записанных файлов.
        try
        {
            _saveGate.Wait(15000);
            try
            {
                Storage.SaveSnapshot(_paths, _state.ToSnapshot());
            }
            finally
            {
                _saveGate.Release();
            }
        }
        catch
        {
            // Ошибка сохранения при закрытии не должна мешать завершению программы.
        }
    }

    /// <summary>Сохраняет положение и размер всех открытых вспомогательных окон.</summary>
    private void CaptureOpenWindowBounds()
    {
        if (_settingsForm is not null && !_settingsForm.IsDisposed) CaptureWindowBounds("settings", _settingsForm);
        if (_helpForm is not null && !_helpForm.IsDisposed) CaptureWindowBounds("help", _helpForm);
        if (_logForm is not null && !_logForm.IsDisposed) CaptureWindowBounds("log", _logForm);
        if (_webHelpForm is not null && !_webHelpForm.IsDisposed) CaptureWindowBounds("webhelp", _webHelpForm);
        if (_queueForm is not null && !_queueForm.IsDisposed) CaptureWindowBounds("queue", _queueForm);
        if (_groupForm is not null && !_groupForm.IsDisposed) CaptureWindowBounds("groups", _groupForm);
        foreach (var form in _detailWindows.Values)
        {
            if (!form.IsDisposed)
            {
                CaptureWindowBounds("map", form);
            }
        }
    }
}
