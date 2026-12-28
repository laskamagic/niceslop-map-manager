using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using NiceSlop.Core;
using CoreLib = NiceSlop.Core.Core;

namespace NiceSlop.UI;

/// <summary>
/// Фоновая часть главного окна: запуск, сканирование папок, запросы Steam API,
/// загрузка превью, чтение каталогов и сохранение кэшей.
/// </summary>
public sealed partial class MainForm
{
    // ============================== запуск ===================================

    /// <summary>Выполняет начальные действия после показа окна.</summary>
    private void Startup()
    {
        if (_started)
        {
            return;
        }
        _started = true;
        var docs = _docsReport;
        if (docs is not null)
        {
            if (docs.Updated.Count > 0)
            {
                Log(Tr("log_docs_updated", ("names", string.Join(", ", docs.Updated))));
            }
            foreach (var error in docs.Errors)
            {
                Log(Tr("log_data_import_error", ("err", error)));
            }
        }
        foreach (var message in _languageMessages)
        {
            Log(Tr("log_language_file_error", ("message", message)));
        }
        // Ошибки чтения профиля и миграции не скрываются: каждая строка попадает в журнал.
        foreach (var issue in _state.LoadIssues)
        {
            LogWarn(Tr("storage_issue", ("text", issue)));
        }
        if (_state.LoadIssues.Count > 0)
        {
            // Ошибка профиля видна сразу в статусе, а не только в журнале.
            SetStatus(Tr("storage_issue", ("text", _state.LoadIssues[0])));
        }
        Log(Tr("log_languages_loaded", ("names", string.Join(", ", LanguageNames()))));
        Log($"{AppInfo.AppName} {AppInfo.Version} | {_paths.Base}");
        Log(Tr("cfg_saved"));
        Log(Tr(_state.Config.FetchAuthorsFromPages ? "authors_on" : "authors_off"));
        RefreshOutdatedAuthors();

        FindPaths(quiet: true);
        // Локальные карты CSS / CS:GO / CS2 и личной папки не зависят от выбранной 730.
        ScanGameMaps();
        if (!string.IsNullOrWhiteSpace(_state.Config.WorkshopPath) &&
            Directory.Exists(_state.Config.WorkshopPath))
        {
            _ = ScanLocalAsync(false);
            MaybeCleanupOldDownloads();
        }
        else if (string.IsNullOrWhiteSpace(_state.Config.WorkshopPath))
        {
            SetStatus(Tr("searching"));
        }

        // Выбора одного способа скачивания больше нет: при запуске обновляем
        // все источники, для которых заполнены ссылки. Каждый работает независимо.
        foreach (var code in new[] { "yandex", "web", "steam" })
        {
            string configured = SourceUrlFor(code);
            if (configured.Length > 0 &&
                _state.SourceCatalogs.TryGetValue(code, out var cached) && cached.Count > 0)
            {
                _catalogLoadedUrls[code] = configured;
            }
        }
        if (!string.IsNullOrWhiteSpace(_state.Config.YandexUrl))
        {
            LoadCloud(quiet: true);
        }
        if (!string.IsNullOrWhiteSpace(_state.Config.WebCatalogUrl))
        {
            LoadWebCatalog(quiet: true);
        }
        if (!string.IsNullOrWhiteSpace(_state.Config.CollectionUrl))
        {
            LoadCollection(quiet: true);
        }
    }

    // ============================== поиск папок Steam ========================

    /// <summary>Запускает фоновый поиск папок 730 в установленных библиотеках Steam.</summary>
    internal void FindPaths(bool quiet = false)
    {
        _pathsGen++;
        int generation = _pathsGen;
        // Явное нажатие "Автопоиск" всегда заново находит steamapps и добавляет их,
        // даже если пользователь ранее убрал все папки. Тихий поиск при запуске
        // уважает исключения и не возвращает удалённые папки.
        bool explicitSearch = !quiet;
        if (!quiet)
        {
            SetStatus(Tr("searching"));
            Log(Tr("log_find_paths"));
        }
        _ = Task.Run(() =>
        {
            try
            {
                var found = CoreLib.DetectDirs();
                PostToUi(() => HandlePaths(generation, found, explicitSearch));
            }
            catch (Exception error)
            {
                PostToUi(() =>
                {
                    if (generation == _pathsGen)
                    {
                        LogError($"Steam paths: {error.Message}");
                    }
                });
            }
        });
    }

    private void HandlePaths(int generation, List<string> values, bool explicitSearch = false)
    {
        if (generation != _pathsGen || _closing)
        {
            return;
        }
        var found = CoreLib.DedupePaths(values ?? new List<string>());
        if (explicitSearch)
        {
            // Пользователь сам нажал "Автопоиск": найденные библиотеки возвращаются
            // в список и снова сканируются, даже если раньше были исключены.
            foreach (var path in found)
            {
                _state.Config.ExcludedSearchPaths.RemoveAll(excluded =>
                    CoreLib.IsPathExcluded(excluded, new[] { path }) ||
                    CoreLib.IsPathExcluded(path, new[] { excluded }));
            }
            if (found.Count > 0)
            {
                MarkConfigDirty();
            }
        }
        else
        {
            // Устаревшее исключение-предок (например, корень библиотеки) не должно скрывать
            // отдельно автонайденный steamapps внутри него.
            var pruned = CoreLib.PruneShadowingExclusions(found, _state.Config.ExcludedSearchPaths);
            if (!pruned.SequenceEqual(_state.Config.ExcludedSearchPaths, StringComparer.Ordinal))
            {
                _state.Config.ExcludedSearchPaths = pruned;
                MarkConfigDirty();
            }
        }
        // Автопоиск возвращает steamapps; добавленные пользователем папки лежат в SearchPaths.
        // Тихий поиск при запуске не возвращает папки, убранные кнопкой "Удалить".
        var paths = found
            .Where(path => explicitSearch || !CoreLib.IsPathExcluded(path, _state.Config.ExcludedSearchPaths))
            .ToList();
        _detectedPaths = paths;
        _settingsForm?.RefreshPaths();
        if (_state.Config.WorkshopPath.Length == 0)
        {
            string target = CoreLib.FindWorkshop730(ActiveSearchRoots());
            if (target.Length > 0)
            {
                _state.Config.WorkshopPath = target;
                PathChanged(_state.Config.WorkshopPath);
            }
        }
        else if (paths.Count == 0 && _state.Config.WorkshopPath.Length == 0)
        {
            SetStatus(Tr("no_path"));
        }
        ScanGameMaps();
    }

    /// <summary>Добавляет выбранную пользователем папку в рекурсивный поиск карт.</summary>
    internal void ChoosePath()
    {
        using var dialog = new FolderBrowserDialog
        {
            Description = Tr("search_folder_dialog"),
            UseDescriptionForTitle = true,
            ShowNewFolderButton = false,
            SelectedPath = _state.Config.SearchPaths.FirstOrDefault(Directory.Exists) ?? "",
        };
        if (dialog.ShowDialog(this) != DialogResult.OK)
        {
            return;
        }
        string chosen = dialog.SelectedPath.Trim();
        if (chosen.Length == 0)
        {
            return;
        }
        chosen = PathStandard.NormalizeExisting(chosen);
        // Ручное добавление папки снимает прежнее исключение (в том числе для вложенной папки).
        _state.Config.ExcludedSearchPaths.RemoveAll(excluded =>
            CoreLib.IsPathExcluded(chosen, new[] { excluded }) ||
            CoreLib.IsPathExcluded(excluded, new[] { chosen }));
        if (!_state.Config.SearchPaths.Contains(chosen, StringComparer.OrdinalIgnoreCase))
        {
            _state.Config.SearchPaths.Add(chosen);
        }
        // Если пользователь возвращает корень библиотеки Steam, снова подключаем и папку 730.
        if (_state.Config.WorkshopPath.Length == 0)
        {
            string candidate = CoreLib.FindWorkshop730(new[] { chosen });
            if (candidate.Length > 0)
            {
                _state.Config.WorkshopPath = candidate;
                ResetLocalRoot(Storage.NormalizeRoot(candidate));
            }
        }
        MarkConfigDirty();
        TouchCache();
        Log(Tr("log_search_path_add", ("path", chosen)));
        _settingsForm?.RefreshPaths();
        ScanGameMaps();
        if (!string.IsNullOrWhiteSpace(_state.Config.WorkshopPath))
        {
            _ = ScanLocalAsync(false);
        }
    }

    /// <summary>Выбирает личную папку с BSP/VPK-картами для дополнительного локального поиска.</summary>
    internal void ChooseCustomMapFolder()
    {
        using var dialog = new FolderBrowserDialog
        {
            Description = Tr("custom_folder_dialog"),
            UseDescriptionForTitle = true,
            ShowNewFolderButton = false,
            SelectedPath = Directory.Exists(_state.Config.CustomMapFolder) ? _state.Config.CustomMapFolder : "",
        };
        if (dialog.ShowDialog(this) != DialogResult.OK)
        {
            return;
        }
        string chosen = dialog.SelectedPath.Trim();
        if (chosen.Length == 0)
        {
            return;
        }
        chosen = PathStandard.NormalizeExisting(chosen);
        _state.Config.ExcludedSearchPaths.RemoveAll(excluded =>
            CoreLib.IsPathExcluded(chosen, new[] { excluded }) ||
            CoreLib.IsPathExcluded(excluded, new[] { chosen }));
        _state.Config.CustomMapFolder = chosen;
        if (!_state.Config.SearchPaths.Contains(chosen, StringComparer.OrdinalIgnoreCase)) _state.Config.SearchPaths.Add(chosen);
        MarkConfigDirty();
        TouchCache();
        Log(Tr("log_custom_folder", ("path", chosen)));
        _settingsForm?.RefreshPaths();
        ScanGameMaps();
    }

    /// <summary>Отключает личную папку карт; уже установленные игры продолжают сканироваться.</summary>
    internal void ClearCustomMapFolder()
    {
        if (_state.Config.CustomMapFolder.Length == 0)
        {
            return;
        }
        string old = PathStandard.NormalizeExisting(_state.Config.CustomMapFolder);
        _state.Config.SearchPaths.RemoveAll(path => string.Equals(PathStandard.Key(path), PathStandard.Key(old), StringComparison.Ordinal));
        _state.Config.CustomMapFolder = "";
        MarkConfigDirty();
        TouchCache();
        Log(Tr("log_custom_folder", ("path", "-")));
        _settingsForm?.RefreshPaths();
        ScanGameMaps();
    }

    /// <summary>
    /// Убирает папку из личных и автоматически найденных корней поиска.
    /// </summary>
    internal void RemoveKnownPath(string path)
    {
        path = PathStandard.NormalizeExisting(path);
        if (path.Length == 0)
        {
            return;
        }
        bool wasAutoDetected = _detectedPaths.Any(item =>
                                   string.Equals(PathStandard.Key(item), PathStandard.Key(path), StringComparison.Ordinal)) ||
                               string.Equals(Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)),
                                   "steamapps", StringComparison.OrdinalIgnoreCase);
        _state.Config.SearchPaths.RemoveAll(item => string.Equals(PathStandard.Key(item), PathStandard.Key(path), StringComparison.Ordinal));
        _detectedPaths.RemoveAll(item => string.Equals(PathStandard.Key(item), PathStandard.Key(path), StringComparison.Ordinal));
        // Запоминаем исключение только для автонайденных корней (steamapps), чтобы автопоиск
        // и следующий запуск не вернули их. Ручной корень библиотеки (Steam/SteamLibrary)
        // исключением не становится: иначе он по префиксу скрыл бы дочерний steamapps.
        if (wasAutoDetected && !_state.Config.ExcludedSearchPaths.Any(item =>
                string.Equals(PathStandard.Key(item), PathStandard.Key(path), StringComparison.Ordinal)))
        {
            _state.Config.ExcludedSearchPaths.Add(path);
        }
        var activeRoots = ActiveSearchRoots();
        // Личная папка и папка 730 внутри убранного корня тоже отключаются:
        // иначе карты из убранной папки продолжали бы показываться. Но если папка
        // остаётся внутри другого активного корня (например, автонайденного steamapps),
        // её не отключаем.
        if (_state.Config.CustomMapFolder.Length > 0 &&
            CoreLib.IsPathExcluded(_state.Config.CustomMapFolder, new[] { path }) &&
            !CoreLib.IsPathExcluded(_state.Config.CustomMapFolder, activeRoots))
        {
            _state.Config.CustomMapFolder = "";
        }
        bool clearedWorkshop = false;
        if (_state.Config.WorkshopPath.Length > 0 &&
            CoreLib.IsPathExcluded(_state.Config.WorkshopPath, new[] { path }) &&
            !CoreLib.IsPathExcluded(_state.Config.WorkshopPath, activeRoots))
        {
            _state.Config.WorkshopPath = "";
            clearedWorkshop = true;
        }
        MarkConfigDirty();
        TouchCache();
        Log(Tr("log_search_path_remove", ("path", path)));
        // Убираем из библиотеки карты, которые были найдены только внутри убранной папки.
        PurgeRemovedRoot(path, clearedWorkshop, activeRoots);
        _settingsForm?.RefreshPaths();
        ScanGameMaps();
        if (!clearedWorkshop && !string.IsNullOrWhiteSpace(_state.Config.WorkshopPath))
        {
            _ = ScanLocalAsync(false);
        }
        RequestFrame(true);
    }

    private List<string> ActiveSearchRoots() => CoreLib.ActiveSearchPaths(
        _state.Config.SearchPaths, _detectedPaths, _state.Config.ExcludedSearchPaths);

    /// <summary>
    /// Убирает из текущего списка карты, чей локальный путь находится внутри убранной
    /// или исключённой папки. Карточки облачных каталогов остаются без статуса "установлена".
    /// Карты, которые остаются внутри другого активного корня, не трогаем.
    /// </summary>
    private void PurgeRemovedRoot(string removedPath, bool workshopCleared, List<string> activeRoots)
    {
        bool changed = false;
        var excluded = _state.Config.ExcludedSearchPaths;
        foreach (var pid in _state.Maps.Keys.ToList())
        {
            if (!_state.Maps.TryGetValue(pid, out var map))
            {
                continue;
            }
            bool excludedLocal = false;
            if (!string.IsNullOrWhiteSpace(map.LocalPath))
            {
                bool insideRemoved = CoreLib.IsPathExcluded(map.LocalPath, new[] { removedPath });
                bool insideExcluded = CoreLib.IsPathExcluded(map.LocalPath, excluded);
                // Путь остаётся в поиске, если его покрывает другой активный корень
                // (например, дочерний автонайденный steamapps после удаления ручного родителя).
                excludedLocal = (insideRemoved || insideExcluded) &&
                                !CoreLib.IsPathExcluded(map.LocalPath, activeRoots);
            }
            bool workshopLocal = workshopCleared && map.Id.All(char.IsDigit) &&
                                 string.Equals(map.LocalKind, "workshop", StringComparison.Ordinal);
            if (!excludedLocal && !workshopLocal)
            {
                continue;
            }
            if (map.Cloud is null)
            {
                // Локальная карта без облачного источника: убранной папки больше нет в библиотеке.
                _state.Maps.Remove(pid);
                _infoBackedIds.Remove(pid);
                _state.LocalCache.Remove(pid);
                BumpRevision(pid);
                changed = true;
                continue;
            }
            // Карта есть в облачном каталоге: оставляем её как карточку каталога,
            // сбрасывая только локальное состояние.
            CoreLib.ClearLocalState(map);
            CoreLib.RecomputeMode(map);
            _state.LocalCache.Remove(pid);
            BumpRevision(pid);
            changed = true;
        }
        if (workshopCleared)
        {
            ResetLocalRoot("");
        }
        if (changed)
        {
            TouchCache();
        }
    }

    /// <summary>Применяет новый путь к папке карт: сбрасывает локальный кэш и сканирует.</summary>
    internal void PathChanged(string chosen)
    {
        chosen = (chosen ?? "").Trim();
        string previous = _state.Config.WorkshopPath;
        _state.Config.WorkshopPath = chosen;
        string normalized = Storage.NormalizeRoot(chosen);
        if (normalized != _localRoot)
        {
            ResetLocalRoot(normalized);
        }
        MarkConfigDirty();
        TouchCache();
        if (previous != chosen)
        {
            Log(Tr("log_path", ("path", chosen.Length > 0 ? chosen : "-")));
        }
        _settingsForm?.RefreshPaths();
        _ = ScanLocalAsync(false);
        MaybeCleanupOldDownloads();
    }

    private void ResetLocalRoot(string normalized)
    {
        _localRoot = normalized;
        _state.LocalRoot = normalized;
        _state.LocalCache.Clear();
        foreach (var map in _state.Maps.Values)
        {
            if (map.InfoBacked)
            {
                continue;
            }
            CoreLib.ClearLocalState(map);
            CoreLib.RecomputeMode(map);
            BumpRevision(map.Id);
        }
        TouchCache();
        RequestFrame(true);
    }

    private void MaybeCleanupOldDownloads()
    {
        if (_migrationStarted)
        {
            return;
        }
        string old = Path.Combine(_paths.Base, "downloads");
        if (!Directory.Exists(old) && !File.Exists(old))
        {
            _migrationStarted = true;
            return;
        }
        string workshop = _state.Config.WorkshopPath;
        if (string.IsNullOrWhiteSpace(workshop) || !Directory.Exists(workshop))
        {
            return;
        }
        _migrationStarted = true;
        _ = Task.Run(() =>
        {
            try
            {
                var report = Storage.CleanupOldDownloads(_paths, workshop, text => PostLog(text));
                if (report.Checked > 0)
                {
                    PostLog(Tr("log_downloads_migrated", ("n", report.Checked)));
                }
            }
            catch (Exception error)
            {
                    PostLog($"downloads: {error.Message}", LogLevel.Error);
            }
        });
    }

    // ============================== локальное сканирование ===================

    /// <summary>Запускает фоновый поиск карт в установленных CSS, CS:GO, CS2 и личной папке.</summary>
    internal void ScanGameMaps()
    {
        int generation = ++_gameScanGen;
        // Личные корни - только выбранные пользователем; автонайденные steamapps теперь
        // обрабатываются строго по известным установкам и не тянут в список чужие игры.
        // Исключённые пользователем папки не сканируются.
        var excluded = (_state.Config.ExcludedSearchPaths ?? new List<string>()).ToList();
        var roots = CoreLib.DedupePaths(_state.Config.SearchPaths ?? new List<string>())
            .Where(path => !CoreLib.IsPathExcluded(path, excluded))
            .ToList();
        // steamapps из ручных корней (Steam, SteamLibrary, steamapps, папка внутри него)
        // тоже дают установленные игры; иначе рекурсивный сканер отбрасывает их как чужие.
        var activeRoots = ActiveSearchRoots();
        string baseDir = _paths.Base;
        _gameScanCts?.Cancel();
        var cts = new CancellationTokenSource();
        _gameScanCts = cts;
        // Кэш VPK передаётся снимком: фоновый поток не меняет словарь состояния напрямую.
        var priorProbes = new Dictionary<string, VpkProbeCache>(_state.VpkProbes, StringComparer.OrdinalIgnoreCase);
        _ = Task.Run(() =>
        {
            try
            {
                var steamappsRoots = CoreLib.DedupePaths(CoreLib.DetectDirs()
                    .Concat(CoreLib.FindSteamAppsRoots(activeRoots)));
                var folders = GameMapLibrary.DiscoverInstalls(steamappsRoots)
                    .Where(folder =>
                    {
                        // Ручной активный корень включает все подпапки, даже если дочерний
                        // steamapps был отдельно убран из автосписка.
                        bool coveredByManualRoot = CoreLib.IsPathExcluded(folder.GameDir, roots) ||
                                                   CoreLib.IsPathExcluded(folder.MapsDir, roots);
                        return coveredByManualRoot ||
                               (!CoreLib.IsPathExcluded(folder.GameDir, excluded) &&
                                !CoreLib.IsPathExcluded(folder.MapsDir, excluded));
                    })
                    .ToList();
                var options = new GameScanOptions
                {
                    KnownInstalls = folders,
                    MetaBase = baseDir,
                    ExtraRoots = roots,
                    Cancellation = cts.Token,
                    VpkCache = priorProbes,
                    Log = text => PostLog(text, LogLevel.Info),
                    Progress = progress => PostToUi(() =>
                    {
                        if (generation != _gameScanGen || _closing)
                        {
                            return;
                        }
                        string leaf = progress.Root.TrimEnd(Path.DirectorySeparatorChar);
                        leaf = Path.GetFileName(leaf);
                        if (leaf.Length == 0)
                        {
                            leaf = progress.Root;
                        }
                        SetStatus(Tr("game_scan_progress", ("files", progress.FilesChecked), ("maps", progress.MapsFound),
                            ("root", leaf)));
                    }),
                };
                var result = GameMapLibrary.ScanDetailed(options);
                PostToUi(() => ApplyGameScanResult(generation, result, folders));
            }
            catch (Exception error)
            {
                PostLog($"game maps scan: {error.Message}", LogLevel.Warn);
                PostToUi(() =>
                {
                    if (generation == _gameScanGen)
                    {
                    }
                });
            }
        });
    }

    // Применяет результат подробного сканирования: отмена сохраняет прежний список и кэш VPK.
    private void ApplyGameScanResult(int generation, GameScanResult result, List<GameMapFolder> folders)
    {
        if (_closing || IsDisposed || generation != _gameScanGen)
        {
            return;
        }
        // Даже отменённый проход успел обновить кэш уже проверенных VPK.
        _state.VpkProbes = result.VpkProbes;
        if (result.Cancelled)
        {
            string cancelled = Tr("game_scan_cancelled");
            Log(cancelled);
            SetStatus(cancelled);
            TouchCache();
            return;
        }
        ApplyGameMaps(generation, result.Maps, folders, result);
    }

    /// <summary>Объединяет найденные BSP/VPK с библиотекой, сохраняя избранное из niceslop_info_&lt;id&gt;.</summary>
    private void ApplyGameMaps(int generation, List<MapInfo> found, List<GameMapFolder> folders, GameScanResult? result = null)
    {
        if (_closing || IsDisposed || generation != _gameScanGen)
        {
            return;
        }
        _gameFolders = folders ?? new List<GameMapFolder>();
        var next = new HashSet<string>(StringComparer.Ordinal);
        foreach (var scanned in found)
        {
            scanned.InfoBacked = true;
            if (_state.Maps.TryGetValue(scanned.Id, out var old) && (old.InfoBacked || !scanned.Id.All(char.IsDigit)))
            {
                // Сохраняем ещё не записанное на диск избранное, выставленное в этом сеансе.
                scanned.Favorite = old.Favorite || scanned.Favorite;
                if (string.IsNullOrWhiteSpace(scanned.Author) && !string.IsNullOrWhiteSpace(old.Author))
                {
                    scanned.Author = old.Author;
                }
                if (!string.IsNullOrWhiteSpace(old.Title) && !old.Title.StartsWith("ID ", StringComparison.Ordinal))
                {
                    scanned.Title = old.Title;
                }
                if (old.Coauthors.Count > 0 && scanned.Coauthors.Count == 0)
                {
                    scanned.Coauthors = old.Coauthors.ToList();
                }
                if (!string.IsNullOrWhiteSpace(old.Tags)) scanned.Tags = old.Tags;
                if (!string.IsNullOrWhiteSpace(old.PreviewUrl)) scanned.PreviewUrl = old.PreviewUrl;
                if (old.Cloud is not null) scanned.Cloud = old.Cloud;
                if (old.WsUpdated is not null) scanned.WsUpdated = old.WsUpdated;
                if (old.WsCreated is not null) scanned.WsCreated = old.WsCreated;
                if (old.WsSize > 0) scanned.WsSize = old.WsSize;
                if (!string.IsNullOrWhiteSpace(old.Creator)) scanned.Creator = old.Creator;
                if (old.FetchedAt > 0) scanned.FetchedAt = old.FetchedAt;
                if (!string.IsNullOrWhiteSpace(old.DownloadSource)) scanned.DownloadSource = old.DownloadSource;
                if (!string.IsNullOrWhiteSpace(old.Author) && string.IsNullOrWhiteSpace(scanned.Author)) scanned.Author = old.Author;
                CoreLib.RecomputeMode(scanned);
            }
            _state.Maps[scanned.Id] = scanned;
            next.Add(scanned.Id);
            BumpRevision(scanned.Id);
        }
        foreach (var id in _infoBackedIds.ToList())
        {
            if (!next.Contains(id))
            {
                _state.Maps.Remove(id);
                BumpRevision(id);
            }
        }
        _infoBackedIds.Clear();
        foreach (var id in next)
        {
            _infoBackedIds.Add(id);
        }
        int issueCount = result?.Issues.Count ?? 0;
        if (result is not null)
        {
            foreach (var issue in result.Issues)
            {
                LogWarn(issue.Message);
            }
        }
        string message = issueCount > 0
            ? Tr("game_scan_issues", ("n", next.Count), ("errors", issueCount)) + " · " + result!.Issues[0].Message
            : Tr("log_game_maps_found", ("n", next.Count));
        if (issueCount == 0 && _state.LoadIssues.Count > 0)
        {
            message = Tr("storage_issue", ("text", _state.LoadIssues[0])) + " · " + message;
        }
        Log(message);
        SetStatus(message);
        TouchCache();
        RequestFrame();
    }

    /// <summary>Запускает сканирование всех папок карт или одной папки после установки.</summary>
    internal Task ScanLocalAsync(bool force = false, string? pid = null)
    {
        string root = _state.Config.WorkshopPath;
        if (string.IsNullOrWhiteSpace(root))
        {
            return Task.CompletedTask;
        }
        if (!Directory.Exists(root))
        {
            SetStatus(Tr("no_path"));
            return Task.CompletedTask;
        }
        string normalized = Storage.NormalizeRoot(root);
        if (normalized != _localRoot)
        {
            ResetLocalRoot(normalized);
        }
        if (pid is not null)
        {
            // Одиночное сканирование после установки: полный проход не нужен.
            var prior = _state.LocalCache.GetValueOrDefault(pid);
            _ = Task.Run(() =>
            {
                try
                {
                    var acf = CoreLib.LoadAcf(normalized);
                    long? acfTs = acf.TryGetValue(pid, out var stamp) ? stamp : null;
                    var record = CoreLib.InspectFolder(Path.Combine(root, pid), pid, acfTs, prior, force, _paths.Base);
                    if (record is not null)
                    {
                        PostToUi(() => ApplyScanBatch(null, normalized, new List<LocalRecord> { record }, 0));
                    }
                }
                catch (Exception error)
                {
                    PostLog($"local scan {pid}: {error.Message}", LogLevel.Error);
                }
            });
            return Task.CompletedTask;
        }

        _scanGen++;
        int generation = _scanGen;
        _scanCts?.Cancel();
        var cts = new CancellationTokenSource();
        _scanCts = cts;
        _scanTotal = 0;
        _scanDone = 0;
        var priorAll = new Dictionary<string, LocalRecord>(_state.LocalCache, StringComparer.Ordinal);
        string localRoot = _localRoot;
        _ = Task.Run(() => ScanAllWorker(generation, normalized, localRoot, priorAll, cts.Token, force));
        return Task.CompletedTask;
    }

    /// <summary>Фоновый обход всех числовых папок 730 с пакетной отправкой результатов.</summary>
    private void ScanAllWorker(int generation, string root, string localRoot,
        Dictionary<string, LocalRecord> prior, CancellationToken cancel, bool force)
    {
        var watch = Stopwatch.StartNew();
        try
        {
            var acf = CoreLib.LoadAcf(root);
            var directories = new List<(long Number, string Pid, string Path)>();
            foreach (var folder in Directory.EnumerateDirectories(root))
            {
                string name = Path.GetFileName(folder);
                if (name.Length > 0 && name.All(char.IsDigit) && long.TryParse(name, out long number))
                {
                    directories.Add((number, name, folder));
                }
            }
            directories.Sort((left, right) => left.Number.CompareTo(right.Number));
            PostToUi(() =>
            {
                if (generation != _scanGen || _closing)
                {
                    return;
                }
                _scanTotal = directories.Count;
                _scanDone = 0;
                SetStatus(Tr("scan_progress", ("done", 0), ("total", directories.Count)));
            });

            var batch = new List<LocalRecord>();
            var found = new List<string>();
            int reused = 0;
            int scanned = 0;
            long lastEmit = 0;
            foreach (var (_, pid, folder) in directories)
            {
                if (cancel.IsCancellationRequested)
                {
                    PostToUi(() => FinishScanCancelled(generation));
                    return;
                }
                long? acfTs = acf.TryGetValue(pid, out var stamp) ? stamp : null;
                LocalRecord? record;
                try
                {
                    record = CoreLib.InspectFolder(folder, pid, acfTs,
                        prior.GetValueOrDefault(pid), force, _paths.Base);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or
                                                  System.Security.SecurityException or InvalidDataException or ArgumentException)
                {
                    // Ошибка одной папки не обрывает весь проход и не скрывается от пользователя.
                    string reason = error.Message;
                    PostLog($"local scan {pid}: {reason}", LogLevel.Error);
                    PostToUi(() => MarkLocalScanFailure(generation, root, pid, reason));
                    continue;
                }
                if (record is null)
                {
                    PostToUi(() => MarkLocalScanFailure(generation, root, pid, Tr("note_map_folder_unavailable")));
                    continue;
                }
                found.Add(pid);
                batch.Add(record);
                if (record.Reused)
                {
                    reused++;
                }
                else
                {
                    scanned++;
                }
                long now = watch.ElapsedMilliseconds;
                if (batch.Count >= 6 || now - lastEmit >= 80)
                {
                    var chunk = batch.ToList();
                    batch.Clear();
                    int reusedNow = reused;
                    PostToUi(() => ApplyScanBatch(generation, root, chunk, reusedNow));
                    lastEmit = now;
                }
            }
            if (batch.Count > 0)
            {
                var chunk = batch.ToList();
                int reusedNow = reused;
                PostToUi(() => ApplyScanBatch(generation, root, chunk, reusedNow));
            }
            int elapsed = (int)watch.ElapsedMilliseconds;
            var foundCopy = found.ToList();
            PostToUi(() => FinishScan(generation, root, foundCopy, scanned, reused, elapsed));
        }
        catch (Exception error)
        {
            PostToUi(() =>
            {
                if (generation == _scanGen && !_closing)
                {
                    LogError($"local scan: {error.Message}");
                    SetStatus($"{Tr("empty")}: {error.Message}");
                }
            });
        }
    }

    // Отмена полного прохода Workshop: уже найденные карты остаются, статус сообщает об отмене.
    private void FinishScanCancelled(int generation)
    {
        if (_closing || IsDisposed || generation != _scanGen)
        {
            return;
        }
        string message = Tr("scan_cancelled");
        Log(message);
        SetStatus(message);
    }

    // Ошибка чтения одной папки Workshop: причина остаётся в карточке карты и в журнале.
    private void MarkLocalScanFailure(int generation, string root, string pid, string reason)
    {
        if (_closing || IsDisposed || generation != _scanGen || Storage.NormalizeRoot(root) != _localRoot)
        {
            return;
        }
        if (!_state.Maps.TryGetValue(pid, out var map))
        {
            map = CoreLib.NewMap(pid);
            _state.Maps[pid] = map;
            map.RawId = pid;
            map.Game = MapGames.Cs2;
            map.LocalKind = "workshop";
            string displayRoot = PathStandard.NormalizeExisting(_state.Config.WorkshopPath);
            map.LocalPath = PathStandard.Normalize(Path.Combine(displayRoot, pid));
        }
        map.Problem = Tr("note_map_read_error_prefix") + reason;
        BumpRevision(pid);
        RequestFrame();
    }

    /// <summary>Применяет пакет результатов сканирования к модели и интерфейсу.</summary>
    private void ApplyScanBatch(int? generation, string root, List<LocalRecord> batch, int reused)
    {
        if (_closing || IsDisposed)
        {
            return;
        }
        if (generation is not null && generation != _scanGen)
        {
            return;
        }
        string key = Storage.NormalizeRoot(root);
        if (key != _localRoot || Storage.NormalizeRoot(_state.Config.WorkshopPath) != _localRoot)
        {
            return;
        }
        foreach (var record in batch)
        {
            string pid = record.Pid;
            _state.LocalCache[pid] = record;
            if (!_state.Maps.TryGetValue(pid, out var map))
            {
                map = CoreLib.NewMap(pid);
                _state.Maps[pid] = map;
            }
            map.RawId = pid;
            map.Game = MapGames.Cs2;
            map.LocalKind = "workshop";
            string displayRoot = PathStandard.NormalizeExisting(_state.Config.WorkshopPath);
            map.LocalPath = PathStandard.Normalize(Path.Combine(displayRoot.Length > 0 ? displayRoot : PathStandard.NormalizeExisting(root), pid));
            CoreLib.ApplyLocalRecord(map, record);
            if (record.ScanErrors.Count == 0 &&
                map.Problem.StartsWith(Tr("note_map_read_error_prefix"), StringComparison.Ordinal))
            {
                map.Problem = "";
            }
            BumpRevision(pid);
            if (!record.Reused)
            {
                string title = string.IsNullOrEmpty(map.Title) ? pid : map.Title;
                foreach (var note in record.VpkSkipped)
                {
                    Log(Tr("log_map_skipped", ("name", title), ("reason", note)));
                }
                foreach (var scanError in record.ScanErrors.Distinct(StringComparer.Ordinal))
                {
                    LogWarn(Tr("log_map_skipped", ("name", title), ("reason", scanError)));
                }
                var names = NormalMapNames(map);
                if (names.Count > 1 || (names.Count > 0 && record.VpkSkipped.Count > 0))
                {
                    Log(Tr("log_maps_found", ("name", title), ("n", names.Count), ("maps", string.Join(", ", names))));
                }
                var prefabs = PrefabNames(map);
                if (prefabs.Count > 0)
                {
                    Log(Tr("log_prefabs_found", ("name", title), ("maps", string.Join(", ", prefabs))));
                }
            }
        }
        if (generation is not null)
        {
            _scanDone += batch.Count;
            SetStatus(Tr("scan_progress", ("done", _scanDone), ("total", _scanTotal)));
        }
        TouchCache();
        RequestFrame();
    }

    /// <summary>Завершает полное сканирование: убирает пропавшие карты и пишет итог.</summary>
    private void FinishScan(int generation, string root, List<string> found, int scanned, int reused, int elapsed)
    {
        if (_closing || generation != _scanGen || Storage.NormalizeRoot(root) != _localRoot)
        {
            return;
        }
        var foundSet = found.ToHashSet(StringComparer.Ordinal);
        foreach (var pid in _state.LocalCache.Keys.ToList())
        {
            if (foundSet.Contains(pid))
            {
                continue;
            }
            _state.LocalCache.Remove(pid);
            if (_state.Maps.TryGetValue(pid, out var map))
            {
                CoreLib.ClearLocalState(map);
                CoreLib.RecomputeMode(map);
                BumpRevision(pid);
            }
        }
        _scanTotal = 0;
        _scanDone = 0;
        string message = Tr("scan_done", ("n", found.Count), ("reused", reused), ("ms", elapsed));
        SetStatus(message);
        Log(message);
        TouchCache();
        RequestFrame();
    }

    // ============================== метаданные Steam =========================

    private void WarnSteamApiDisabled()
    {
        string message = Tr("steam_api_required");
        Log(message);
        SetStatus(message);
        DarkDialog.Show(this, message, AppInfo.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
    }

    /// <summary>Обновляет сведения Steam у всех карт без скачивания файлов.</summary>
    internal void RefreshMeta()
    {
        if (_state.Maps.Count == 0)
        {
            SetStatus(Tr("nothing_meta"));
            Log(Tr("nothing_meta"));
            return;
        }
        if (!_state.Config.AllowSteamApi)
        {
            WarnSteamApiDisabled();
            return;
        }
        Log(Tr("log_meta_start", ("n", _state.Maps.Count)));
        _ = ScanLocalAsync(false);
        int count = RequestMeta(_state.Maps.Keys, true);
        if (count > 0)
        {
            SetStatus(Tr("meta_loading"));
        }
    }

    /// <summary>Обновляет сведения Steam у одной карты.</summary>
    internal void RefreshMapMeta(string pid)
    {
        if (!_state.Maps.ContainsKey(pid))
        {
            return;
        }
        if (!_state.Config.AllowSteamApi)
        {
            WarnSteamApiDisabled();
            return;
        }
        Log(Tr("log_meta_one_start", ("name", MapDisplayTitle(pid))));
        int count = RequestMeta(new[] { pid }, true);
        if (count > 0)
        {
            SetStatus(Tr("meta_loading"));
        }
    }

    /// <summary>Ставит карты в очередь запросов Steam API; возвращает число принятых.</summary>
    private int RequestMeta(IEnumerable<string> ids, bool force = false, bool warn = true)
    {
        var clean = ids.Select(id => id.ToString()).Distinct().Where(id => !_busyMeta.Contains(id)).ToList();
        if (clean.Count == 0)
        {
            return 0;
        }
        if (!_state.Config.AllowSteamApi)
        {
            // Автоматическая подгрузка каталога при выключенном API просто
            // обходится без запроса сведений; явные действия предупреждают сами.
            if (warn)
            {
                WarnSteamApiDisabled();
            }
            return 0;
        }
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        if (!force)
        {
            clean = clean.Where(pid => now - (_state.Maps.GetValueOrDefault(pid)?.FetchedAt ?? 0) > 12 * 3600).ToList();
        }
        if (clean.Count == 0)
        {
            return 0;
        }
        int pause = _gate.PauseLeft();
        if (pause > 0)
        {
            LogWarn(Tr("rate_hit", ("s", pause)));
            return 0;
        }
        for (int start = 0; start < clean.Count; start += 50)
        {
            var chunk = clean.Skip(start).Take(50).ToList();
            _busyMeta.UnionWith(chunk);
            _ = MetaWorkerAsync(chunk);
        }
        return clean.Count;
    }

    /// <summary>Запрашивает сведения Steam для порции карт и применяет ответ.</summary>
    private async Task MetaWorkerAsync(List<string> ids)
    {
        try
        {
            var details = await new SteamAPI(_http, _gate).DetailsAsync(ids);
            var good = new List<(string Pid, SteamDetail Detail, string Problem)>();
            var bad = new List<(string Pid, long Code)>();
            foreach (var pid in ids)
            {
                if (!details.TryGetValue(pid, out var item) || item.ValueKind != JsonValueKind.Object)
                {
                    bad.Add((pid, 0));
                    continue;
                }
                SteamDetail detail;
                try
                {
                    detail = SteamDetail.Parse(item);
                }
                catch
                {
                    bad.Add((pid, 0));
                    continue;
                }
                if (detail.Result != 1)
                {
                    bad.Add((pid, detail.Result));
                    continue;
                }
                string problem = detail.ConsumerAppId is int app && app != 730 ? Tr("note_notcs2") : "";
                good.Add((pid, detail, problem));
            }
            HandleMetaBatch(good, bad, DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            MetaDone(ids);
        }
        catch (RateLimitError error)
        {
            LogWarn(Tr("rate_hit", ("s", error.Seconds)));
            SetStatus(Tr("rate_hit", ("s", error.Seconds)));
            MetaFailed(ids, "");
        }
        catch (Exception error)
        {
            MetaFailed(ids, error.Message);
        }
    }

    private void HandleMetaBatch(List<(string Pid, SteamDetail Detail, string Problem)> good,
        List<(string Pid, long Code)> bad, long fetched)
    {
        foreach (var (pid, detail, problem) in good)
        {
            if (!_state.Maps.TryGetValue(pid, out var map))
            {
                map = CoreLib.NewMap(pid);
                _state.Maps[pid] = map;
            }
            string oldUrl = map.PreviewUrl ?? "";
            map.Title = string.IsNullOrEmpty(detail.Title) ? $"ID {pid}" : detail.Title;
            map.PreviewUrl = detail.PreviewUrl ?? "";
            map.WsUpdated = detail.TimeUpdated;
            map.WsCreated = detail.TimeCreated;
            map.WsSize = detail.FileSize;
            map.Creator = detail.Creator ?? "";
            map.Tags = detail.Tags ?? "";
            map.FetchedAt = fetched;
            map.Problem = problem;
            CoreLib.RecomputeMode(map);
            BumpRevision(pid);
            string imageUrl = map.PreviewUrl;
            if (_state.Config.AllowSteamApi && imageUrl.Length > 0 &&
                (imageUrl != oldUrl || Storage.ExistingImagePath(_paths, pid) is null))
            {
                ScheduleImage(pid, imageUrl);
            }
            MaybePeople(pid, map.Creator);
        }
        foreach (var (pid, code) in bad)
        {
            if (!_state.Maps.TryGetValue(pid, out var map))
            {
                map = CoreLib.NewMap(pid);
                _state.Maps[pid] = map;
            }
            map.Problem = Tr("note_workshop_no_data", ("code", code));
            map.FetchedAt = fetched;
            BumpRevision(pid);
        }
        TouchCache();
        RequestFrame();
    }

    private void MetaDone(List<string> ids)
    {
        _busyMeta.ExceptWith(ids);
        string message = Tr("meta_done", ("n", ids.Count));
        if (_activePid is null && _catalogLoading.Count == 0)
        {
            SetStatus(message);
        }
        Log(message);
        MaybeStartSteamUpdate();
    }

    private void MetaFailed(List<string> ids, string error)
    {
        _busyMeta.ExceptWith(ids);
        if (error.Length > 0)
        {
            LogError($"Steam metadata: {error}");
            SetStatus($"{Tr("meta_loading")}: {error}");
        }
        MaybeStartSteamUpdate();
    }

    // ============================== превью ===================================

    private void ScheduleImage(string pid, string url)
    {
        if (_imgInflight.TryGetValue(pid, out var current) && current == url)
        {
            return;
        }
        _imgInflight[pid] = url;
        _ = ImageWorkerAsync(pid, url);
    }

    /// <summary>Скачивает превью, проверяет, что это изображение, и сохраняет в кэш.</summary>
    private async Task ImageWorkerAsync(string pid, string url)
    {
        string error = "";
        try
        {
            await _gate.WaitAsync("img");
            using var response = await _http.GetAsync(url);
            int status = (int)response.StatusCode;
            if (status is 429 or 403)
            {
                int seconds = _gate.Trip();
                LogWarn(Tr("rate_hit", ("s", seconds)));
                SetStatus(Tr("rate_hit", ("s", seconds)));
                HandleImageDone(pid, url, false, "");
                return;
            }
            response.EnsureSuccessStatusCode();
            byte[] data = await response.Content.ReadAsByteArrayAsync();
            string contentType = response.Content.Headers.ContentType?.MediaType?.ToLowerInvariant() ?? "";
            if (data.Length == 0 || (contentType.Length > 0 && !contentType.StartsWith("image", StringComparison.Ordinal)))
            {
                throw new InvalidOperationException("server did not return an image");
            }
            // Проверяем, что байты действительно декодируются как изображение.
            using (var probe = new MemoryStream(data))
            using (var image = Image.FromStream(probe, useEmbeddedColorManagement: true, validateImageData: true))
            {
                _ = image.Width;
            }
            string destination = Storage.ImagePath(_paths, pid);
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            string temporary = Path.Combine(Path.GetDirectoryName(destination)!, $"{pid}.{Environment.CurrentManagedThreadId}.tmp");
            await File.WriteAllBytesAsync(temporary, data);
            File.Move(temporary, destination, overwrite: true);
        }
        catch (Exception exception)
        {
            error = exception.Message;
        }
        HandleImageDone(pid, url, error.Length == 0, error);
    }

    private void HandleImageDone(string pid, string url, bool ok, string error)
    {
        if (_closing || IsDisposed)
        {
            return;
        }
        if (_imgInflight.TryGetValue(pid, out var current) && current == url)
        {
            _imgInflight.Remove(pid);
        }
        if (ok)
        {
            InvalidateThumbnails(pid);
            BumpRevision(pid);
            TouchCache();
            Log(Tr("log_preview_loaded", ("pid", pid)));
            RequestFrame();
            if (_detailWindows.TryGetValue(pid, out var window) && !window.IsDisposed)
            {
                window.RefreshFromMain();
            }
        }
        else if (error.Length > 0)
        {
            LogError($"preview {pid}: {error}");
        }
    }

    // ============================== авторы ===================================

    private void MaybePeople(string pid, string creator)
    {
        if (!_state.Config.AllowSteamApi || !_state.Config.FetchAuthorsFromPages || creator.Length == 0)
        {
            return;
        }
        var cached = _state.People.GetValueOrDefault(pid);
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        if (_peopleInflight.Contains(pid))
        {
            return;
        }
        if (cached is not null)
        {
            if (cached.Manual)
            {
                return;
            }
            // Кэш старого разбора (schema < 2) мог записать в автора первого человека
            // из блока "Created by", а не настоящего creator из Steam API. Его перечитываем
            // сразу, не дожидаясь недельного срока.
            if (cached.Schema >= PersonEntry.CurrentSchema && now - cached.Ts <= 7 * 24 * 3600)
            {
                return;
            }
        }
        _peopleInflight.Add(pid);
        _ = PeopleWorkerAsync(pid, creator, _state.Profiles.GetValueOrDefault(creator, ""));
    }

    /// <summary>Фоново перечитывает устаревшие или отсутствующие данные авторов при запуске.</summary>
    private void RefreshOutdatedAuthors()
    {
        if (!_state.Config.AllowSteamApi || !_state.Config.FetchAuthorsFromPages)
        {
            return;
        }
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        foreach (var map in _state.Maps.Values)
        {
            if (map.Creator.Length == 0 || map.Id.Length == 0 || !map.Id.All(char.IsDigit))
            {
                continue;
            }
            var cached = _state.People.GetValueOrDefault(map.Id);
            if (cached is not null &&
                (cached.Manual || (cached.Schema >= PersonEntry.CurrentSchema && now - cached.Ts <= 7 * 24 * 3600)))
            {
                continue;
            }
            MaybePeople(map.Id, map.Creator);
        }
    }

    /// <summary>Читает ники авторов со страницы карты и сохраняет их в кэш.</summary>
    private async Task PeopleWorkerAsync(string pid, string creator, string knownProfile)
    {
        try
        {
            var api = new SteamAPI(_http, _gate);
            var pairs = await api.PeopleAsync(pid);
            var assigned = SteamAPI.AssignAuthors(pairs, creator);
            string author = assigned.Author;
            var coauthors = assigned.Coauthors;
            string profileName = "";
            if (author.Length == 0 && creator.Length > 0)
            {
                author = knownProfile.Length > 0 ? knownProfile : await api.ProfileNameAsync(creator);
                if (author.Length > 0 && knownProfile.Length == 0)
                {
                    profileName = author;
                }
            }
            // Если официальный блок создателей не разобрался, сохраняем только ник
            // владельца профиля и оставляем старую схему, чтобы повторить чтение позже.
            int schema = pairs.Count > 0 ? PersonEntry.CurrentSchema : 1;
            HandlePeople(pid, author, coauthors, creator, profileName, schema);
        }
        catch (RateLimitError error)
        {
            LogWarn(Tr("rate_hit", ("s", error.Seconds)));
            SetStatus(Tr("rate_hit", ("s", error.Seconds)));
        }
        catch (Exception error)
        {
            LogError($"authors {pid}: {error.Message}");
        }
        finally
        {
            _peopleInflight.Remove(pid);
        }
    }

    private void HandlePeople(string pid, string author, List<string> coauthors, string creator, string profileName,
        int schema = PersonEntry.CurrentSchema)
    {
        var old = _state.People.GetValueOrDefault(pid);
        if (old?.Manual == true)
        {
            return;
        }
        _state.People[pid] = new PersonEntry
        {
            Author = author,
            Co = coauthors,
            Ts = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
            Schema = schema,
        };
        if (profileName.Length > 0 && creator.Length > 0)
        {
            _state.Profiles[creator] = profileName;
        }
        if (!_state.Maps.TryGetValue(pid, out var map))
        {
            map = CoreLib.NewMap(pid);
            _state.Maps[pid] = map;
        }
        if (author.Length > 0)
        {
            map.Author = author;
        }
        // Список из официального блока создателей - полный: если соавторов не осталось,
        // старые ошибочные подписи нужно очистить.
        map.Coauthors = coauthors.ToList();
        BumpRevision(pid);
        TouchCache();
        RequestFrame();
        if (_detailWindows.TryGetValue(pid, out var window) && !window.IsDisposed)
        {
            window.RefreshFromMain();
        }
    }

    // ============================== публичные каталоги =======================

    internal void LoadCloud(bool quiet = false)
    {
        string url = _state.Config.YandexUrl.Trim();
        if (url.Length == 0)
        {
            if (!quiet)
            {
                DarkDialog.Show(this, Tr("empty_yandex"), AppInfo.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            return;
        }
        if (url.Contains("/client/", StringComparison.Ordinal))
        {
            if (!quiet)
            {
                DarkDialog.Show(this, Tr("cloud_err_private_link"), AppInfo.AppName,
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            return;
        }
        _state.Config.YandexUrl = url;
        StartCatalogLoad("yandex", url, quiet);
    }

    internal void LoadWebCatalog(bool quiet = false)
    {
        string url = _state.Config.WebCatalogUrl.Trim();
        if (url.Length == 0)
        {
            if (!quiet)
            {
                DarkDialog.Show(this, Tr("empty_web"), AppInfo.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            return;
        }
        _state.Config.WebCatalogUrl = url;
        StartCatalogLoad("web", url, quiet);
    }

    internal void LoadCollection(bool quiet = false)
    {
        string raw = _state.Config.CollectionUrl.Trim();
        if (raw.Length == 0)
        {
            if (!quiet)
            {
                DarkDialog.Show(this, Tr("empty_collection"), AppInfo.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            return;
        }
        try
        {
            SteamRef.ParseCollectionRef(raw);
        }
        catch (CollectionError)
        {
            if (!quiet)
            {
                DarkDialog.Show(this, Tr("collection_err_invalid_link"), AppInfo.AppName,
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            if (!quiet)
            {
                Log(Tr("collection_err_invalid_link"));
            }
            return;
        }
        _state.Config.CollectionUrl = raw;
        StartCatalogLoad("steam", raw, quiet);
    }

    private void StartCatalogLoad(string source, string url, bool quiet)
    {
        string code = NormalizeSource(source);
        int generation = ++_cloudGen;
        _catalogGeneration[code] = generation;
        _catalogLoading.Add(code);
        _catalogErrors.Remove(code);
        MarkConfigDirty();
        string readingKey = source switch
        {
            "yandex" => "reading_cloud",
            "web" => "reading_catalog",
            "steam" => "reading_collection",
            _ => "reading_catalog",
        };
        SetStatus(Tr(readingKey));
        Log(Tr("log_catalog_request", ("source", Tr("log_source_short_" + source)), ("url", url)));
        _ = CatalogWorkerAsync(generation, source, url);
        _settingsForm?.RefreshSourceStatuses();
        _ = quiet;
    }

    /// <summary>Читает выбранный публичный источник и передаёт записи в интерфейс.</summary>
    private async Task CatalogWorkerAsync(int generation, string source, string url)
    {
        try
        {
            if (source == "steam")
            {
                var result = await Network.FetchSteamCollectionAsync(_http, _gate, url);
                foreach (var skipped in result.Skipped)
                {
                    string reason = Tr("collection_skip_" + skipped.Code, ("detail", skipped.Detail));
                    LogWarn(Tr("log_collection_skip", ("id", skipped.Pid), ("reason", reason)));
                }
                if (result.Entries.Count == 0)
                {
                    throw new CollectionError("no_cs2");
                }
                HandleCloud(generation, result.Entries, "steam");
                return;
            }
            if (source == "web")
            {
                var found = await Network.FetchWebCatalogAsync(_http, url);
                foreach (var entry in found.Values)
                {
                    entry.Source = "web";
                }
                HandleCloud(generation, found, "web");
                return;
            }

            var yandex = new Yandex(_http, url);
            var entries = new Dictionary<string, CloudEntry>(StringComparer.Ordinal);
            var regex = new Regex(@"^(\d{6,})", RegexOptions.CultureInvariant);

            // Берём только zip-файлы, имя которых начинается с ID Workshop;
            // при дублях остаётся запись с более поздней датой изменения.
            void Take(YandexItem item)
            {
                if (item.Type != "file" || !item.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }
                var match = regex.Match(item.Name);
                if (!match.Success)
                {
                    return;
                }
                string pid = match.Groups[1].Value;
                var entry = new CloudEntry
                {
                    Path = item.Path,
                    Name = item.Name,
                    Size = item.Size,
                    Modified = CoreLib.IsoTs(item.Modified),
                    Url = url,
                    Source = "yandex",
                };
                if (!entries.TryGetValue(pid, out var old) || (entry.Modified ?? 0) > (old.Modified ?? 0))
                {
                    entries[pid] = entry;
                }
            }

            // Рекурсивно обходим вложенные папки, но не глубже двух уровней.
            async Task Walk(string path, int depth)
            {
                foreach (var item in await yandex.ListDirAsync(path))
                {
                    if (item.Type == "dir" && depth < 2)
                    {
                        await Walk(item.Path, depth + 1);
                    }
                    else
                    {
                        Take(item);
                    }
                }
            }

            await Walk("/", 0);
            HandleCloud(generation, entries, "yandex");
        }
        catch (RateLimitError error)
        {
            LogWarn(Tr("rate_hit", ("s", error.Seconds)));
            HandleCloudError(generation, "rate", source);
        }
        catch (CollectionError error)
        {
            HandleCloudError(generation, error.Message, source);
        }
        catch (Exception error)
        {
            HandleCloudError(generation, error.Message, source);
        }
    }

    /// <summary>
    /// Прикрепляет к картам записи каталогов всех источников, сохранённых в кэше.
    /// Вызывается при запуске: так каталоги, загруженные ранее из разных источников,
    /// остаются доступными для выбора и после перезапуска программы.
    /// </summary>
    private void AttachStoredSourceCatalogs()
    {
        if (_state.SourceCatalogs.Count == 0)
        {
            return;
        }
        string preferred = NormalizeSource(_state.Config.SourceMode);
        // Сначала подключаем остальные источники, затем выбранный в настройках,
        // затем текущий cloud.json - при совпадении ID приоритет у текущего.
        foreach (var (code, catalog) in _state.SourceCatalogs.OrderBy(pair => pair.Key == preferred ? 1 : 0))
        {
            foreach (var (pid, entry) in catalog)
            {
                AttachCatalogEntry(pid, entry, code, preferAttachment: false);
            }
        }
        foreach (var (pid, entry) in _state.Cloud)
        {
            if (_state.Maps.TryGetValue(pid, out var map))
            {
                map.Cloud = entry;
            }
        }
    }

    /// <summary>
    /// Создаёт/дополняет карту записью каталога источника. Метаданные локально
    /// установленной карты (имя из VPK, режим) не затираются пустыми значениями.
    /// </summary>
    private MapInfo AttachCatalogEntry(string pid, CloudEntry entry, string sourceCode, bool preferAttachment)
    {
        if (!_state.Maps.TryGetValue(pid, out var map))
        {
            map = CoreLib.NewMap(pid);
            _state.Maps[pid] = map;
        }
        if (preferAttachment || map.Cloud is null)
        {
            map.Cloud = entry;
        }
        if (!string.IsNullOrWhiteSpace(entry.Game))
        {
            map.Game = entry.Game!;
        }
        else if (string.IsNullOrWhiteSpace(map.Game) && pid.All(char.IsDigit))
        {
            map.Game = MapGames.Cs2;
        }
        bool placeholderTitle = string.IsNullOrWhiteSpace(map.Title) || map.Title == $"ID {pid}";
        if (placeholderTitle && !string.IsNullOrWhiteSpace(entry.Title))
        {
            map.Title = entry.Title!;
        }
        if (string.IsNullOrWhiteSpace(map.MapName) && !string.IsNullOrWhiteSpace(entry.MapName))
        {
            map.MapName = entry.MapName!;
            if (map.MapSrc.Length == 0)
            {
                map.MapSrc = "filename";
            }
        }
        if (string.IsNullOrWhiteSpace(map.Author) && !string.IsNullOrWhiteSpace(entry.Author))
        {
            map.Author = entry.Author!;
        }
        if (!string.IsNullOrWhiteSpace(entry.Coauthors?.FirstOrDefault()) && map.Coauthors.Count == 0)
        {
            map.Coauthors = entry.Coauthors.Where(name => !string.IsNullOrWhiteSpace(name)).ToList();
        }
        if (string.IsNullOrWhiteSpace(map.Tags) && !string.IsNullOrWhiteSpace(entry.Tags))
        {
            map.Tags = entry.Tags!;
        }
        if (string.IsNullOrWhiteSpace(map.PreviewUrl) && !string.IsNullOrWhiteSpace(entry.PreviewUrl))
        {
            map.PreviewUrl = entry.PreviewUrl!;
        }
        if (string.IsNullOrWhiteSpace(map.Creator) && !string.IsNullOrEmpty(entry.Creator))
        {
            map.Creator = entry.Creator!;
        }
        if (map.WsUpdated is null or 0 && entry.WsUpdated is not null)
        {
            map.WsUpdated = entry.WsUpdated;
        }
        if (map.WsCreated is null or 0 && entry.WsCreated is not null)
        {
            map.WsCreated = entry.WsCreated;
        }
        if (map.WsSize == 0 && entry.WsSize is > 0)
        {
            map.WsSize = entry.WsSize.Value;
        }
        if (map.FetchedAt == 0 && entry.FetchedAt is not null)
        {
            map.FetchedAt = entry.FetchedAt.Value;
        }
        if (map.Coauthors.Count == 0 && entry.Coauthors is not null)
        {
            map.Coauthors = entry.Coauthors.Select(name => name.ToString()).Where(name => name.Length > 0).ToList();
        }
        if (map.Mode == "OTHER" && CoreLib.IsMode(entry.Mode) && entry.Mode != "OTHER")
        {
            map.Mode = entry.Mode!;
        }
        _ = sourceCode;
        return map;
    }

    /// <summary>Применяет найденные записи каталога: обновляет метаданные и превью.</summary>
    private void HandleCloud(int generation, Dictionary<string, CloudEntry> found, string source)
    {
        string currentSource = NormalizeSource(source);
        if (!_catalogGeneration.TryGetValue(currentSource, out int expected) || generation != expected || _closing)
        {
            return;
        }
        _catalogLoading.Remove(currentSource);
        _catalogErrors.Remove(currentSource);
        _catalogLoadedUrls[currentSource] = SourceUrlFor(currentSource);
        _cloudSource = currentSource;
        // Запоминаем каталог этого источника отдельно, чтобы карты других
        // подключённых источников не пропадали из левой панели и из списка.
        _state.SourceCatalogs[currentSource] = new Dictionary<string, CloudEntry>(found, StringComparer.Ordinal);
        _state.Cloud.Clear();
        foreach (var map in _state.Maps.Values)
        {
            map.Cloud = null;
        }
        foreach (var (code, catalog) in _state.SourceCatalogs)
        {
            if (code == currentSource)
            {
                continue;
            }
            foreach (var (pid, entry) in catalog)
            {
                AttachCatalogEntry(pid, entry, code, preferAttachment: false);
                BumpRevision(pid);
            }
        }
        var newIds = new List<string>();
        var previews = new List<(string Pid, string Url)>();
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        foreach (var (pid, entry) in found)
        {
            var map = AttachCatalogEntry(pid, entry, currentSource, preferAttachment: true);
            string oldPreview = map.PreviewUrl ?? "";
            map.Cloud = entry;
            _state.Cloud[pid] = entry;
            if (!string.IsNullOrWhiteSpace(entry.Title)) map.Title = entry.Title!;
            if (!string.IsNullOrWhiteSpace(entry.MapName)) map.MapName = entry.MapName!;
            if (!string.IsNullOrWhiteSpace(entry.Author)) map.Author = entry.Author!;
            if (!string.IsNullOrWhiteSpace(entry.Tags)) map.Tags = entry.Tags!;
            if (!string.IsNullOrWhiteSpace(entry.PreviewUrl)) map.PreviewUrl = entry.PreviewUrl!;
            if (currentSource == "steam")
            {
                if (entry.WsUpdated is not null) map.WsUpdated = entry.WsUpdated;
                if (entry.WsCreated is not null) map.WsCreated = entry.WsCreated;
                if (entry.WsSize is not null) map.WsSize = entry.WsSize.Value;
                if (!string.IsNullOrEmpty(entry.Creator)) map.Creator = entry.Creator!;
                if (entry.FetchedAt is not null) map.FetchedAt = entry.FetchedAt.Value;
                if (map.FetchedAt == 0)
                {
                    map.FetchedAt = now;
                }
            }
            if (entry.Coauthors is not null)
            {
                map.Coauthors = entry.Coauthors.Select(name => name.ToString()).ToList();
            }
            if (CoreLib.IsMode(entry.Mode))
            {
                map.Mode = entry.Mode!;
            }
            else
            {
                CoreLib.RecomputeMode(map);
            }
            string previewUrl = entry.PreviewUrl ?? "";
            if (previewUrl.Length > 0 && _state.Config.AllowSteamApi &&
                (previewUrl != oldPreview || Storage.ExistingImagePath(_paths, pid) is null))
            {
                previews.Add((pid, previewUrl));
            }
            if (map.FetchedAt == 0)
            {
                newIds.Add(pid);
            }
            BumpRevision(pid);
        }
        string message = Tr("cloud_ok", ("source", SourceLabel(currentSource)), ("n", found.Count));
        SetStatus(message);
        Log(message);
        TouchCache();
        RequestFrame(true);
        foreach (var (pid, previewUrl) in previews)
        {
            ScheduleImage(pid, previewUrl);
        }
        if (newIds.Count > 0)
        {
            RequestMeta(newIds, false, warn: false);
        }
        _settingsForm?.RefreshSourceStatuses();
    }

    private void HandleCloudError(int generation, string message, string source)
    {
        string currentSource = NormalizeSource(source);
        if (!_catalogGeneration.TryGetValue(currentSource, out int expected) || generation != expected || _closing)
        {
            return;
        }
        _catalogLoading.Remove(currentSource);
        if (message == "LINK_NOT_PUBLIC")
        {
            message = Tr("yandex_link_not_public_detail");
        }
        string error;
        if (currentSource == "steam")
        {
            string? key = message switch
            {
                "invalid_link" => "collection_err_invalid_link",
                "empty" => "collection_err_empty",
                "unavailable" => "collection_err_unavailable",
                "no_cs2" => "collection_err_no_cs2",
                "network" => "collection_err_network",
                "api" => "collection_err_api",
                "rate" => "collection_err_rate",
                _ => null,
            };
            error = key is not null ? Tr(key) : Tr("collection_err_generic", ("err", message));
        }
        else
        {
            error = Tr(currentSource == "web" ? "cloud_err_catalog" : "cloud_err");
        }
        _catalogErrors[currentSource] = error;
        LogError($"{error}: {message}");
        SetStatus(error + ": " + message);
        _settingsForm?.RefreshSourceStatuses();
    }

    /// <summary>Общий текст состояния каталогов (для сводки и старых проверок).</summary>
    internal string CloudStatusText()
    {
        if (_catalogLoading.Count > 0 && _state.Cloud.Count == 0)
        {
            return "…";
        }
        if (_state.Cloud.Count > 0)
        {
            return Tr("cloud_ok", ("source", SourceLabel(_cloudSource)), ("n", _state.Cloud.Count));
        }
        return Tr("cloud_status_none");
    }

    /// <summary>Настроенный адрес источника: yandex/web/steam (collection).</summary>
    internal string SourceUrlFor(string source)
    {
        return NormalizeSource(source) switch
        {
            "yandex" => (_state.Config.YandexUrl ?? "").Trim(),
            "web" => (_state.Config.WebCatalogUrl ?? "").Trim(),
            "steam" => (_state.Config.CollectionUrl ?? "").Trim(),
            _ => "",
        };
    }

    /// <summary>Пользователь изменил ссылку источника: старое состояние и результат его загрузки больше не относятся к новому адресу.</summary>
    internal void SourceUrlEdited(string source)
    {
        string code = NormalizeSource(source);
        if (code.Length == 0)
        {
            return;
        }
        _catalogGeneration[code] = ++_cloudGen;
        _catalogLoading.Remove(code);
        _catalogErrors.Remove(code);
        _catalogLoadedUrls.Remove(code);
    }

    /// <summary>Текст состояния конкретного источника под его полем ввода в настройках.</summary>
    internal string SourceStatusText(string source)
    {
        string code = NormalizeSource(source);
        if (code.Length == 0)
        {
            return Tr("cloud_status_none");
        }
        if (_catalogLoading.Contains(code))
        {
            return Tr(code switch
            {
                "yandex" => "reading_cloud",
                "steam" => "reading_collection",
                _ => "reading_catalog",
            });
        }
        if (_catalogErrors.TryGetValue(code, out string? error) && !string.IsNullOrEmpty(error))
        {
            return Tr("source_state_error", ("err", error));
        }
        string url = SourceUrlFor(code);
        if (url.Length == 0)
        {
            return Tr("source_state_nolink");
        }
        if (_catalogLoadedUrls.TryGetValue(code, out string? loaded) &&
            string.Equals(loaded, url, StringComparison.Ordinal))
        {
            int count = _state.SourceCatalogs.TryGetValue(code, out var catalog) ? catalog.Count : 0;
            return Tr("source_state_ok", ("n", count));
        }
        return Tr("cloud_status_none");
    }

    /// <summary>Цвет подписи состояния источника: ошибка красная, успех зелёный, загрузка голубая.</summary>
    internal Color SourceStatusColor(string source)
    {
        string code = NormalizeSource(source);
        if (_catalogLoading.Contains(code))
        {
            return Theme.Accent;
        }
        if (_catalogErrors.TryGetValue(code, out string? error) && !string.IsNullOrEmpty(error))
        {
            return Theme.Zm;
        }
        string url = SourceUrlFor(code);
        if (url.Length > 0 && _catalogLoadedUrls.TryGetValue(code, out string? loaded) &&
            string.Equals(loaded, url, StringComparison.Ordinal))
        {
            return Theme.Ok;
        }
        return Theme.Sub;
    }

    // ============================== сохранение ===============================

    /// <summary>Сохраняет настройки и кэши в фоне; повторные изменения не теряются.</summary>
    private async Task SaveSnapshotAsync()
    {
        if (_saving || _closing)
        {
            return;
        }
        _saving = true;
        _cfgDirty = false;
        _cacheDirty = false;
        var snapshot = _state.ToSnapshot();
        var saveErrors = new List<string>();
        try
        {
            await Task.Run(async () =>
            {
                await _saveGate.WaitAsync();
                try
                {
                    Storage.SaveSnapshot(_paths, snapshot, true, saveErrors);
                }
                finally
                {
                    _saveGate.Release();
                }
            });
        }
        catch (Exception error)
        {
            LogError($"cache save failed: {error.Message}");
        }
        finally
        {
            _saving = false;
            if (saveErrors.Count > 0 && !_closing && !IsDisposed)
            {
                // Ошибки записи профиля (нет прав, путь занят, повреждённый файл) не молчат.
                foreach (var error in saveErrors.Distinct(StringComparer.Ordinal))
                {
                    LogError(Tr("storage_issue", ("text", error)));
                }
                SetStatus(Tr("storage_issue", ("text", saveErrors[0])));
                RequestFrame();
            }
            if ((_cfgDirty || _cacheDirty) && !_closing)
            {
                ScheduleSave(60);
            }
        }
    }

    /// <summary>Передаёт действие в поток интерфейса, если сейчас работает фон.</summary>
    private void PostToUi(Action action)
    {
        if (_closing || IsDisposed)
        {
            return;
        }
        try
        {
            if (InvokeRequired)
            {
                BeginInvoke(action);
            }
            else
            {
                action();
            }
        }
        catch
        {
            // Окно уже закрыто: отложенное действие выполнять некуда.
        }
    }
}
