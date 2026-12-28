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
            int width = Math.Max(72, TextRenderer.MeasureText(_queueButton.Text, _queueButton.Font).Width + 24);
            if (_queueButton.Width != width)
            {
                _queueButton.Width = width;
            }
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
        if (!_state.Maps.TryGetValue(pid, out var map) || IsBusy(pid))
        {
            return;
        }
        var sources = AvailableDownloadSources(pid);
        if (sources.Count == 0)
        {
            return;
        }
        // Для обновления первым и акцентным идёт SteamCMD. Для новой установки
        // первым показываем основной источник, из которого карта пришла в список.
        if (map.Installed && sources.Remove("steam"))
        {
            sources.Insert(0, "steam");
        }
        else if (!map.Installed)
        {
            string primary = NormalizeSource(map.Cloud?.Source);
            if (primary.Length > 0 && sources.Remove(primary))
            {
                sources.Insert(0, primary);
            }
        }
        string chosen = sources[0];
        if (sources.Count > 1)
        {
            var labels = new List<DialogChoice>();
            foreach (string source in sources)
            {
                string key = source switch
                {
                    "steam" => map.Installed ? "dl_choose_steam_update" : "dl_choose_steam",
                    "yandex" => "dl_choose_yandex",
                    _ => "dl_choose_web",
                };
                labels.Add(new DialogChoice(Tr(key), source));
            }
            string title = Tr(map.Installed ? "dl_choose_update_title" : "dl_choose_title");
            string hint = Tr(map.Installed ? "dl_choose_update_hint" : "dl_choose_missing_hint");
            string? answer = DarkDialog.ShowChoice(this, $"{MapTitleOf(map)}\n\n{hint}", title, labels, Tr("cancel"));
            if (answer is null)
            {
                return;
            }
            chosen = answer;
        }
        var entry = BuildDownloadEntry(map, chosen);
        if (entry is null || !CanDownloadFrom(pid, chosen))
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
        var queued = Enqueue(pid, entry, kind: "download", source: chosen);
        if (queued is not null)
        {
            ShowDownloadQueue();
        }
    }

    /// <summary>
    /// Скачивание карты CS2 по числовому Workshop ID через анонимный SteamCMD.
    /// Карта не обязана быть в загруженном каталоге: после ввода ID для неё
    /// создаётся запись, задание ставится в окно "Загрузки", а SteamCMD кладёт
    /// файлы в выбранную папку 730. После установки карта появится в списке.
    /// </summary>
    internal void DownloadByIdViaSteamCmd()
    {
        string? raw = InputDialog.Prompt(this, Tr("id_dl_title"), Tr("id_dl_prompt"), "",
            Tr("id_dl_ok"), Tr("cancel"), 512, "", compact: true);
        if (raw is null)
        {
            return;
        }
        if (!TryParseWorkshopInput(raw, out string pid))
        {
            DarkDialog.Show(this, Tr("id_dl_invalid"), Tr("id_dl_title"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        if (string.IsNullOrWhiteSpace(_state.Config.WorkshopPath))
        {
            DarkDialog.Show(this, Tr("no_path"), Tr("id_dl_title"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        if (_pending.Contains(pid) || _activePid == pid)
        {
            DarkDialog.Show(this, Tr("id_dl_already", ("id", pid)), Tr("id_dl_title"),
                MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        if (!_state.Maps.TryGetValue(pid, out var map))
        {
            map = CoreLib.NewMap(pid);
            map.Game = MapGames.Cs2;
            map.RawId = pid;
            _state.Maps[pid] = map;
        }
        map.Game = MapGames.Cs2;
        var entry = BuildDownloadEntry(map, "steam");
        if (entry is null)
        {
            return;
        }
        if (!GuardCs2())
        {
            return;
        }
        // Запоминаем Steam-запись в каталоге, чтобы после перезапуска карта
        // оставалась связанной с источником Steam / SteamCMD.
        if (!_state.SourceCatalogs.TryGetValue("steam", out var steamCatalog) || steamCatalog is null)
        {
            steamCatalog = new Dictionary<string, CloudEntry>(StringComparer.Ordinal);
            _state.SourceCatalogs["steam"] = steamCatalog;
        }
        steamCatalog[pid] = entry;
        if (map.Cloud is null)
        {
            map.Cloud = entry;
        }
        TouchCache();
        if (_activePid is null && _pending.Count == 0)
        {
            _batchCurrent = 0;
            _batchTotal = 1;
        }
        var queued = Enqueue(pid, entry, kind: "download", source: "steam");
        if (queued is null)
        {
            return;
        }
        Log(Tr("id_dl_queued", ("id", pid)));
        RefreshGroupsPanel();
        RequestFrame();
        ShowDownloadQueue();
    }

    /// <summary>Проверяет, что введён именно числовой ID Workshop разумной длины.</summary>
    internal static bool IsValidWorkshopId(string? value)
    {
        string text = (value ?? "").Trim();
        return text.Length is >= 6 and <= 20 && text.All(char.IsDigit) &&
               ulong.TryParse(text, System.Globalization.NumberStyles.None,
                   System.Globalization.CultureInfo.InvariantCulture, out ulong parsed) && parsed > 0;
    }

    /// <summary>
    /// Принимает числовой Workshop ID или ссылку Steam на карту мастерской:
    /// steamcommunity.com/sharedfiles/filedetails/?id=..., /workshop/filedetails/?id=...,
    /// steam://url/CommunityFilePage/... . Возвращает только числовой ID для SteamCMD.
    /// </summary>
    internal static bool TryParseWorkshopInput(string? value, out string id)
    {
        id = "";
        string text = (value ?? "").Trim().Trim('"', '\'');
        if (IsValidWorkshopId(text))
        {
            id = text;
            return true;
        }
        if (text.Length < 10 || text.Any(char.IsWhiteSpace))
        {
            return false;
        }
        if (!text.Contains("://", StringComparison.Ordinal) &&
            (text.StartsWith("steamcommunity.com/", StringComparison.OrdinalIgnoreCase) ||
             text.StartsWith("www.steamcommunity.com/", StringComparison.OrdinalIgnoreCase)))
        {
            text = "https://" + text;
        }
        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri))
        {
            return false;
        }
        if (uri.Scheme is "http" or "https")
        {
            string host = uri.Host;
            if (!host.Equals("steamcommunity.com", StringComparison.OrdinalIgnoreCase) &&
                !host.EndsWith(".steamcommunity.com", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
            string path = uri.AbsolutePath.TrimEnd('/').ToLowerInvariant();
            if (!path.EndsWith("/sharedfiles/filedetails", StringComparison.Ordinal) &&
                !path.EndsWith("/workshop/filedetails", StringComparison.Ordinal))
            {
                return false;
            }
            foreach (string pair in uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                int equals = pair.IndexOf('=');
                if (equals <= 0)
                {
                    continue;
                }
                string key = Uri.UnescapeDataString(pair[..equals]);
                if (!key.Equals("id", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                string candidate = Uri.UnescapeDataString(pair[(equals + 1)..]);
                if (IsValidWorkshopId(candidate))
                {
                    id = candidate;
                    return true;
                }
            }
            return false;
        }
        if (uri.Scheme.Equals("steam", StringComparison.OrdinalIgnoreCase))
        {
            string last = uri.AbsolutePath.Trim('/').Split('/').LastOrDefault() ?? "";
            if (uri.AbsolutePath.Contains("CommunityFilePage", StringComparison.OrdinalIgnoreCase) &&
                IsValidWorkshopId(last))
            {
                id = last;
                return true;
            }
        }
        return false;
    }

    /// <summary>Ставит в загрузки все отсутствующие и устаревшие карты из доступных источников; обновления приоритетно идут через SteamCMD.</summary>
    internal void UpdateAll()
    {
        bool source1Target = _state.Maps.Values.Any(map => map.Cloud is not null && map.Game is MapGames.Css or MapGames.Csgo);
        if (string.IsNullOrWhiteSpace(_state.Config.WorkshopPath) && !source1Target)
        {
            DarkDialog.Show(this, Tr("no_path"), AppInfo.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        var targets = _state.Maps.Values
            .Where(map => !_pending.Contains(map.Id) && AvailableDownloadSources(map.Id).Count > 0 &&
                          CoreLib.StatusOf(map, _state.Config.SizeMatchPercent, _state.Config.SizeMatchMinBytes)
                              is "missing" or "update")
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
            var map = _state.Maps[pid];
            // Обновление приоритетнее через SteamCMD; если Steam недоступен,
            // берём основной источник карты или первый доступный.
            string? source = map.Installed && CanDownloadFrom(pid, "steam")
                ? "steam"
                : (AvailableDownloadSources(pid).FirstOrDefault() ?? "");
            var entry = source.Length > 0 ? BuildDownloadEntry(map, source) : null;
            if (entry is not null && Enqueue(pid, entry, kind: "download", source: source) is not null)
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
                var workerMap = _state.Maps.GetValueOrDefault(pid);
                string game = entry.Game ?? workerMap?.Game ?? MapGames.Cs2;
                string destination = _state.Config.WorkshopPath;
                if (game is MapGames.Css or MapGames.Csgo)
                {
                    destination = GameMapLibrary.FindGameFolder(game, _gameFolders)?.MapsDir ?? "";
                    if (destination.Length == 0)
                    {
                        throw new InvalidOperationException(Tr("launch_reason_game_missing", ("game", MapGames.Label(game))));
                    }
                }
                long? wsUpdated = _state.Maps.GetValueOrDefault(pid)?.WsUpdated;
                var marker = await DownloadCoreAsync(pid, entry, destination, wsUpdated, cancel, qid, game).ConfigureAwait(false);
                PostToUi(() => FinishDownloadUi(qid, pid, true, "", false, kind, marker));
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

    private void FinishDownloadUi(int qid, string pid, bool ok, string error, bool cancelled, string kind, MapInfo? marker = null)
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
            var doneMap = _state.Maps.GetValueOrDefault(pid);
            InvalidateEmbeddedMedia(pid);
            if (doneMap is not null && marker is not null && string.Equals(marker.Id, pid, StringComparison.Ordinal))
            {
                // Сразу переносим данные бывшего маркера в живое состояние: фоновая запись
                // снимка не должна успеть затереть их до завершения локального сканирования.
                ApplyDownloadMarker(doneMap, marker);
            }
            if (doneMap is not null && (doneMap.Game is MapGames.Css or MapGames.Csgo || !pid.All(char.IsDigit)))
            {
                ScanGameMaps();
            }
            else
            {
                _ = ScanLocalAsync(force: true, pid: pid);
            }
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

    // Переносит в живое состояние карты только что сохранённые в профиль данные загрузки.
    // Название, автор, избранное и остальные поля карты не подменяются значениями документа.
    private static void ApplyDownloadMarker(MapInfo target, MapInfo marker)
    {
        target.RawId = marker.RawId;
        target.Game = MapGames.Cs2;
        target.LocalKind = "workshop";
        target.LocalPath = marker.LocalPath;
        target.LocalTs = marker.LocalTs;
        target.LocalSrc = marker.LocalSrc;
        target.VersionTs = marker.VersionTs;
        target.DownloadedAt = marker.DownloadedAt;
        target.Archive = marker.Archive;
        target.SourceUrl = marker.SourceUrl;
        target.Method = marker.Method;
        target.DlWsTs = marker.DlWsTs;
        target.DownloadSource = marker.DownloadSource;
        if (!string.IsNullOrWhiteSpace(marker.MapName))
        {
            target.MapName = marker.MapName;
            target.MapSrc = marker.MapSrc;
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
    private async Task<MapInfo?> DownloadCoreAsync(string pid, CloudEntry entry, string destination,
        long? wsUpdated, CancellationToken cancel, int qid, string game)
    {
        if (entry.Source == "steam")
        {
            return await DownloadFromSteamAsync(pid, entry, destination, wsUpdated, cancel).ConfigureAwait(false);
        }

        string href;
        if (entry.Source == "web")
        {
            href = (entry.Url ?? "").Trim();
            if (!System.Text.RegularExpressions.Regex.IsMatch(href, @"^https?://", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
            {
            throw new InvalidOperationException(Tr("err_web_no_link"));
            }
        }
        else
        {
            var yandex = new Yandex(_http, entry.Url ?? "");
            href = await yandex.HrefAsync(entry.Path ?? "/").ConfigureAwait(false);
        }

        string safePid = GameMapLibrary.SafeFileKey(pid);
        string part = Path.Combine(_paths.TempDownloads, $"{safePid}.zip.part");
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

        string archivePath = Path.Combine(_paths.TempDownloads, $"{safePid}.zip");
        File.Move(part, archivePath, overwrite: true);
        if (game is MapGames.Css or MapGames.Csgo)
        {
            try
            {
                await InstallSource1ArchiveAsync(pid, entry, archivePath, game, destination, cancel).ConfigureAwait(false);
            }
            finally
            {
                try
                {
                    File.Delete(archivePath);
                }
                catch
                {
                    // Временный архив уберёт следующая очистка.
                }
            }
            return null;
        }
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
        bool placedNew = false;
        bool markerSaved = false;
        MapInfo? marker = null;
        byte[]? oldDocument = null;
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
            if (cancel.IsCancellationRequested)
            {
                throw new OperationCanceledException(cancel);
            }
            oldDocument = Storage.ReadMapDocument(_paths, pid);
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
            placedNew = true;
            // Маркер загрузки теперь живёт только в профиле NiceSlop. В папке Workshop
            // не создаётся ни одного служебного файла, а старая версия карты ещё цела в backup.
            marker = Storage.WriteDownloadMarker(_paths, final, pid, version, wsUpdated, info.MapName,
                entry.Url ?? "", entry.Source ?? "yandex", entry.Name, DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            markerSaved = true;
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
            if (placedNew && Directory.Exists(final))
            {
                TryDeleteDirectory(final);
            }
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
            if (markerSaved)
            {
                Storage.RestoreMapDocument(_paths, pid, oldDocument);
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
                PostLog(Tr("log_temp_archive_delete_failed", ("pid", pid)), LogLevel.Warn);
            }
        }
        return marker;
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

    /// <summary>
    /// Устанавливает zip с картой Source 1 в cstrike/maps или csgo/maps через общую транзакцию:
    /// только BSP и одноимённые sidecar-файлы, резервная копия существующих, откат при ошибке.
    /// Метаданные niceslop_info_&lt;id&gt; сохраняет Source1WebInstaller.
    /// </summary>
    private async Task InstallSource1ArchiveAsync(string pid, CloudEntry entry, string archivePath,
        string game, string mapsDir, CancellationToken cancel)
    {
        _ = pid;
        var target = _gameFolders.FirstOrDefault(folder => folder.Game == game &&
            string.Equals(PathStandard.Key(folder.MapsDir), PathStandard.Key(mapsDir), StringComparison.Ordinal));
        if (target is null)
        {
            throw new InvalidOperationException(Tr("launch_reason_game_missing", ("game", MapGames.Label(game))));
        }
        var outcome = await Task.Run(() => Source1WebInstaller.InstallArchive(archivePath, game, target, _paths, entry,
            text => PostLog(text), cancel), cancel).ConfigureAwait(false);
        if (!outcome.Ok)
        {
            throw new InvalidOperationException(outcome.ExtendedError());
        }
    }

    /// <summary>Загружает карту через анонимный SteamCMD и атомарно устанавливает её.</summary>
    private async Task<MapInfo?> DownloadFromSteamAsync(string pid, CloudEntry entry, string destination,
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
                throw new InvalidOperationException(errors.Count > 0 ? errors[^1] : Tr("err_steam_no_map_files"));
            }
            string installing = Tr("log_steamcmd_installing");
            PostToUi(() => SetStatus(installing));
            LogBackground(installing);
            if (cancel.IsCancellationRequested)
            {
                throw new OperationCanceledException(cancel);
            }
            // SteamCMD кладёт в папку 730 только файлы самой карты. Версия, источник и дата
            // загрузки сохраняются в niceslop_info_<id> профиля NiceSlop.
            long? downloadedWorkshopTs = entry.Modified ?? wsUpdated;
            long version = downloadedWorkshopTs ?? DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            MapInfo? marker = null;
            SteamCmd.InstallWorkshopItem(installRoot, pid, destination, installedFolder =>
            {
                if (!SteamCmd.InstalledMapReady(destination, pid))
                {
                    throw new InvalidOperationException(Tr("err_map_files_missing_after_install"));
                }
                marker = Storage.WriteDownloadMarker(_paths, installedFolder, pid, version, downloadedWorkshopTs,
                    mapName: "", sourceUrl: "steam", downloadSource: "steam", archiveName: null,
                    downloadedAt: DateTimeOffset.UtcNow.ToUnixTimeSeconds(), method: "steamcmd-anonymous");
            });
            return marker;
        }
        finally
        {
            SteamCmd.CleanupWorkshopTemp(installRoot, null, log: LogBackground);
        }
    }

    // ============================== удаление =================================

    private bool GuardCs2()
    {
        while (true)
        {
            var probe = LaunchGuard.ProbeGame(MapGames.Cs2);
            if (!probe.Known)
            {
                // Не смогли надёжно проверить процесс - не рискуем отправлять Steam команду.
                string message = Tr("launch_reason_probe_failed", ("err", probe.Error));
                LogError(message);
                SetStatus(message);
                DarkDialog.Show(this, message, Tr("launch_error_title"), MessageBoxButtons.OK, MessageBoxIcon.Error);
                return false;
            }
            if (!probe.Running)
            {
                return true;
            }
            var answer = DarkDialog.Show(this, Tr("cs2"), Tr("cs2_t"),
                MessageBoxButtons.RetryCancel, MessageBoxIcon.Warning);
            if (answer != DialogResult.Retry)
            {
                return false;
            }
        }
    }

    internal void DeleteOne(string pid)
    {
        if (!_state.Maps.TryGetValue(pid, out var map))
        {
            return;
        }
        if (map.InfoBacked)
        {
            if (map.Builtin)
            {
                DarkDialog.Show(this, Tr("delete_builtin_note"), AppInfo.AppName, MessageBoxButtons.OK,
                    MessageBoxIcon.Information);
                return;
            }
            string file = map.LocalPath;
            if (string.IsNullOrWhiteSpace(file) || (!File.Exists(file) && !Directory.Exists(file)))
            {
                return;
            }
            if (map.Game == MapGames.Cs2 && !GuardCs2())
            {
                return;
            }
            if (DarkDialog.Show(this, $"{map.Title}\n{file}", Tr("delete"), MessageBoxButtons.YesNo,
                    MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) == DialogResult.Yes)
            {
                Log(Tr("log_delete_start", ("name", map.Title)));
                _ = DeleteWorkerAsync(new List<string> { pid });
            }
            return;
        }
        if (string.IsNullOrWhiteSpace(_state.Config.WorkshopPath))
        {
            return;
        }
        string root = Path.GetFullPath(_state.Config.WorkshopPath);
        string target = Path.GetFullPath(Path.Combine(root, pid));
        string prefix = root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!pid.All(char.IsDigit) || !target.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            DarkDialog.Show(this, Tr("unsafe_path"), AppInfo.AppName, MessageBoxButtons.OK, MessageBoxIcon.Error);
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
        var pids = _state.Maps.Values.Where(map => map.Installed && !map.Builtin).Select(map => map.Id).ToList();
        if (pids.Count == 0)
        {
            return;
        }
        long size = _state.Maps.Values.Where(map => map.Installed && !map.Builtin).Sum(map => map.LocalSize);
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
        foreach (var pid in pids)
        {
            try
            {
                if (!_state.Maps.TryGetValue(pid, out var map) || map.Builtin)
                {
                    continue;
                }
                if (map.InfoBacked)
                {
                    string localTarget = map.LocalPath;
                    if (File.Exists(localTarget))
                    {
                        // Удаляем только личную карту: sidecar-файлы с тем же именем и части VPK,
                        // причём основной файл последним, чтобы ошибка на побочном файле не оставила карту без основного.
                        var related = GameMapLibrary.RelatedFiles(localTarget);
                        var ordered = related.Where(file => !string.Equals(file, localTarget, StringComparison.OrdinalIgnoreCase))
                            .Concat(related.Where(file => string.Equals(file, localTarget, StringComparison.OrdinalIgnoreCase))).ToList();
                        await Task.Run(() =>
                        {
                            foreach (var file in ordered)
                            {
                                if (File.Exists(file))
                                {
                                    File.Delete(file);
                                }
                            }
                        });
                    }
                    else if (Directory.Exists(localTarget))
                    {
                        await Task.Run(() => Directory.Delete(localTarget, true));
                    }
                    string marker = GameMapLibrary.InfoPath(map);
                    if (marker.Length > 0 && File.Exists(marker))
                    {
                        try
                        {
                            await Task.Run(() => File.Delete(marker));
                        }
                        catch
                        {
                            // Основной файл уже удалён; оставшийся marker не считается ошибкой удаления карты.
                        }
                    }
                    PostToUi(() => HandleDeleted(pid, true, ""));
                    continue;
                }
                string root = _state.Config.WorkshopPath;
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
                if (map.InfoBacked)
                {
                    _state.Maps.Remove(pid);
                    _infoBackedIds.Remove(pid);
                    BumpRevision(pid);
                    Log(Tr("deleted", ("name", map.Title)));
                    TouchCache();
                    RequestFrame();
                    CloseMapDetails(pid);
                    return;
                }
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
            if (_state.Maps.TryGetValue(pid, out var failed))
            {
                failed.InfoError = Tr("delete_fail", ("err", error));
                BumpRevision(pid);
                RequestFrame();
            }
        }
    }

    // ============================== запуск игры ==============================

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
        _state.Maps.TryGetValue(pid, out var launchMap);
        if (launchMap is null)
        {
            return;
        }
        bool localLaunch = launchMap.InfoBacked;
        string name = localLaunch ? launchMap.MapName : SelectedMapName(pid);
        if (!localLaunch && IsSkyboxName(name))
        {
            if (DarkDialog.Show(this, Tr("skybox_launch_text", ("name", name)), Tr("skybox_launch_title"),
                    MessageBoxButtons.OKCancel, MessageBoxIcon.Warning) != DialogResult.OK)
            {
                Log(Tr("log_launch_cancelled"));
                return;
            }
        }
        else if (!localLaunch && PrefabNames(launchMap).Contains(name))
        {
            if (DarkDialog.Show(this, Tr("prefab_launch_text", ("name", name)), Tr("prefab_launch_title"),
                    MessageBoxButtons.OKCancel, MessageBoxIcon.Warning) != DialogResult.OK)
            {
                Log(Tr("log_prefab_launch_cancelled"));
                return;
            }
        }
        string game = localLaunch ? launchMap.Game : MapGames.Cs2;
        string steam = CoreLib.FindSteamExe();
        string workingDirectory = Path.GetDirectoryName(steam) ?? "";
        List<string> command;
        try
        {
            if (string.IsNullOrEmpty(steam))
            {
                string steamMissing = Tr("launch_reason_steam_missing");
                Log(steamMissing);
                SetStatus(steamMissing);
                return;
            }
            if (localLaunch)
            {
                var install = GameMapLibrary.FindInstall(launchMap, _gameFolders);
                if (install is null)
                {
                    string missing = Tr("launch_reason_game_missing", ("game", MapGames.Label(game)));
                    Log(missing);
                    SetStatus(missing);
                    return;
                }
                command = GameMapLibrary.BuildLaunchCommand(install, game, steam, name);
            }
            else
            {
                command = CoreLib.BuildLaunchCommand(steam, pid, name);
            }
            // Обязательное правило: только steam.exe, свой App ID и -insecure строго до +map.
            LaunchGuard.ValidateInsecureCommand(game, command);
        }
        catch (Exception error)
        {
            bool insecure = error.Message.Contains("insecure", StringComparison.OrdinalIgnoreCase);
            string message = insecure ? Tr("launch_reason_insecure") : Tr("log_launch_error", ("err", error.Message));
            LogError(message);
            SetStatus(message);
            return;
        }
        Log(Tr("log_launch_start", ("map", name)));
        // Процесс проверяется до любой команды Steam. При запущенной игре показывается только
        // диалог "уже запущена"; Process.Start в этом случае не вызывается.
        var outcome = LaunchGuard.Start(
            game,
            command,
            workingDirectory,
            probe: g => LaunchGuard.ProbeGame(g),
            onRunning: _ =>
            {
                string title = Tr("launch_running_title", ("game", MapGames.Label(game)));
                string text = Tr("launch_running_text", ("game", MapGames.Label(game)));
                var answer = DarkDialog.Show(this, text, title, MessageBoxButtons.RetryCancel, MessageBoxIcon.Warning);
                if (answer != DialogResult.Retry)
                {
                    Log(title);
                    return false;
                }
                return true;
            },
            start: info => Process.Start(info));
        switch (outcome.Status)
        {
            case LaunchOutcomeStatus.Started:
            {
                string done = Tr("log_launch_done", ("map", name));
                Log(done);
                SetStatus(done);
                break;
            }
            case LaunchOutcomeStatus.AlreadyRunningCancelled:
                break;
            case LaunchOutcomeStatus.ProbeFailed:
            {
                string message = Tr("launch_reason_probe_failed", ("err", outcome.Error));
                LogError(message);
                SetStatus(message);
                DarkDialog.Show(this, message, Tr("launch_error_title"), MessageBoxButtons.OK, MessageBoxIcon.Error);
                break;
            }
            case LaunchOutcomeStatus.Invalid:
            {
                bool insecure = outcome.Error.Contains("insecure", StringComparison.OrdinalIgnoreCase);
                string message = insecure ? Tr("launch_reason_insecure") : Tr("log_launch_error", ("err", outcome.Error));
                LogError(message);
                SetStatus(message);
                break;
            }
            default:
            {
                string message = Tr("log_launch_error", ("err", outcome.Error));
                LogError(message);
                SetStatus(message);
                DarkDialog.Show(this, outcome.Error, Tr("launch_error_title"), MessageBoxButtons.OK, MessageBoxIcon.Error);
                break;
            }
        }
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

    internal void OpenSearchFolder(string path)
    {
        path = PathStandard.NormalizeExisting(path);
        if (path.Length == 0 || !Directory.Exists(path))
        {
            DarkDialog.Show(this, Tr("folder_missing") + $"\n{path}", AppInfo.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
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

    internal void OpenLanguagesFolder() => OpenDirectory(_paths.Languages, "log_languages_folder_open");

    internal void OpenFolder(string? pid = null)
    {
        if (pid is not null && _state.Maps.TryGetValue(pid, out var localMap) && localMap.InfoBacked &&
            !string.IsNullOrWhiteSpace(localMap.LocalPath))
        {
            string localDir = Directory.Exists(localMap.LocalPath)
                ? localMap.LocalPath
                : Path.GetDirectoryName(localMap.LocalPath) ?? "";
            if (Directory.Exists(localDir))
            {
                try
                {
                    Process.Start(new ProcessStartInfo { FileName = localDir, UseShellExecute = true });
                    Log($"explorer: {localDir}");
                }
                catch (Exception error)
                {
                    DarkDialog.Show(this, error.Message, AppInfo.AppName, MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            }
            return;
        }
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
        string text;
        try
        {
            text = File.ReadAllText(doc, System.Text.Encoding.UTF8);
        }
        catch (Exception error)
        {
            DarkDialog.Show(this, Tr("open_failed", ("err", error.Message)), AppInfo.AppName,
                MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }
        // Документы из папки хранения открываются в собственной читалке:
        // внешний просмотрщик Markdown может быть не назначен в системе.
        Log(Tr("log_help_doc_open", ("name", name)));
        using var viewer = new DocViewerForm(this, name, doc, text);
        viewer.ShowDialog(this);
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
        if (_logForm is not null && !_logForm.IsDisposed)
        {
            if (_logForm.Visible)
            {
                FocusWindow(_logForm);
                return;
            }
            // Окно уже прогрето и содержит все строки, включая добавленные после прогрева.
            _logForm.Show(this);
            _logForm.Activate();
            return;
        }
        _logForm = null;
        // Открытие журнала не журналируем: окно должно открываться мгновенно.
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
        PrepareOwned(form, "map", 660, 860, rememberPosition: true);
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
        if (!_initialized)
        {
            // Окно закрыли, пока профиль ещё читался в фоне: сохранять нечего,
            // иначе незаполненное состояние затёрло бы настоящие настройки.
            _closing = true;
            _prewarmTimer?.Stop();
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
        _mediaTimer.Stop();
        _prewarmTimer?.Stop();
        _scanCts?.Cancel();
        _gameScanCts?.Cancel();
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
