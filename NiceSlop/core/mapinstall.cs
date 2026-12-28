using System.IO.Compression;

namespace NiceSlop.Core;

/// <summary>Итог установки карты или архива в игру: что скопировано, где резервные копии, была ли отмена.</summary>
public sealed class InstallOutcome
{
    public bool Ok { get; set; }
    public string Error { get; set; } = "";
    public string BackupDir { get; set; } = "";
    public bool RolledBack { get; set; }
    public List<string> InstalledFiles { get; set; } = new();
    public List<string> Backups { get; set; } = new();
    public List<string> RollbackErrors { get; set; } = new();
    public List<MapInfo> Maps { get; set; } = new();

    public string ExtendedError()
    {
        if (Error.Length == 0)
        {
            return "";
        }
        return RollbackErrors.Count == 0 ? Error : Error + "; откат: " + string.Join("; ", RollbackErrors);
    }
}

/// <summary>
/// Транзакционное копирование файлов: сначала резервные копии существующих файлов в профиль,
/// затем атомарная замена через временный файл. При любой ошибке уже заменённые файлы
/// возвращаются из резервных копий, а новые - удаляются.
/// </summary>
public sealed class FileInstallTransaction
{
    private sealed class Op
    {
        public string Source = "";
        public string Destination = "";
        public string? Backup;
        public bool Existed;
        public bool Done;
        public string Temp = "";
    }

    private readonly List<Op> _ops = new();

    public IReadOnlyList<string> Destinations => _ops.Select(op => op.Destination).ToList();
    public IReadOnlyList<string> Backups => _ops.Where(op => op.Existed && op.Backup is not null).Select(op => op.Backup!).ToList();

    public void Add(string source, string destination)
    {
        _ops.Add(new Op
        {
            Source = PathStandard.Normalize(source),
            Destination = PathStandard.Normalize(destination),
        });
    }

    private static bool Inside(string root, string target)
    {
        string fullRoot = PathStandard.NormalizeExisting(root);
        string fullTarget = PathStandard.NormalizeExisting(target);
        if (string.Equals(fullRoot, fullTarget, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }
        string prefix = fullRoot.EndsWith(Path.DirectorySeparatorChar) ? fullRoot : fullRoot + Path.DirectorySeparatorChar;
        return fullTarget.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Выполняет резервное копирование и копирование. При ошибке сам вызывает Rollback.</summary>
    public bool Execute(string backupRoot, string allowedRoot, out string error)
    {
        error = "";
        if (_ops.Count == 0)
        {
            error = "нет файлов для установки";
            return false;
        }
        var destinations = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var op in _ops)
        {
            if (!Inside(allowedRoot, op.Destination))
            {
                error = "путь назначения вне папки карт игры: " + op.Destination;
                return false;
            }
            if (!destinations.Add(op.Destination))
            {
                error = "два файла с одинаковым именем назначения: " + op.Destination;
                return false;
            }
            if (!File.Exists(op.Source))
            {
                error = "исходный файл не найден: " + op.Source;
                return false;
            }
        }
        // 1. Резервные копии существующих файлов (до любых изменений в папке игры).
        foreach (var op in _ops)
        {
            try
            {
                if (!File.Exists(op.Destination))
                {
                    continue;
                }
                if (string.IsNullOrWhiteSpace(backupRoot))
                {
                    error = "не задана папка резервных копий";
                    return false;
                }
                Directory.CreateDirectory(backupRoot);
                string backup = Path.Combine(backupRoot, Path.GetFileName(op.Destination));
                File.Copy(op.Destination, backup, overwrite: true);
                long expected = new FileInfo(op.Destination).Length;
                if (!File.Exists(backup) || new FileInfo(backup).Length != expected)
                {
                    error = "резервная копия не совпадает по размеру: " + op.Destination;
                    return false;
                }
                op.Backup = backup;
                op.Existed = true;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or
                                                  NotSupportedException or ArgumentException or System.Security.SecurityException)
            {
                // Ни один файл назначения ещё не изменён: откат не требуется.
                error = "не удалось создать резервную копию " + op.Destination + ": " + exception.Message;
                return false;
            }
        }
        // 2. Копирование через временный файл в той же папке.
        foreach (var op in _ops)
        {
            try
            {
                op.Temp = op.Destination + "." + Environment.ProcessId + "." + Guid.NewGuid().ToString("N") + ".niceslop.tmp";
                File.Copy(op.Source, op.Temp, overwrite: true);
                try
                {
                    File.SetLastWriteTimeUtc(op.Temp, File.GetLastWriteTimeUtc(op.Source));
                }
                catch (Exception)
                {
                    // Время изменения не критично для установки.
                }
                File.Move(op.Temp, op.Destination, overwrite: true);
                op.Temp = "";
                op.Done = true;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or
                                                  NotSupportedException or ArgumentException or System.Security.SecurityException)
            {
                error = "не удалось скопировать " + op.Source + " в " + op.Destination + ": " + exception.Message;
                CleanupTemps();
                Rollback(out string rollbackError);
                if (rollbackError.Length > 0)
                {
                    error += "; откат: " + rollbackError;
                }
                return false;
            }
        }
        return true;
    }

    private void CleanupTemps()
    {
        foreach (var op in _ops)
        {
            if (op.Temp.Length == 0)
            {
                continue;
            }
            try
            {
                if (File.Exists(op.Temp))
                {
                    File.Delete(op.Temp);
                }
            }
            catch (Exception)
            {
                // Временный файл мог быть уже удалён или занят; основная ошибка важнее.
            }
            op.Temp = "";
        }
    }

    /// <summary>Возвращает уже заменённые файлы в исходное состояние в обратном порядке.</summary>
    public bool Rollback(out string error)
    {
        var errors = new List<string>();
        for (int index = _ops.Count - 1; index >= 0; index--)
        {
            var op = _ops[index];
            if (!op.Done)
            {
                continue;
            }
            try
            {
                if (op.Existed)
                {
                    if (op.Backup is null || !File.Exists(op.Backup))
                    {
                        throw new IOException("резервная копия не найдена");
                    }
                    File.Copy(op.Backup, op.Destination, overwrite: true);
                }
                else if (File.Exists(op.Destination))
                {
                    File.Delete(op.Destination);
                }
                op.Done = false;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or
                                                  NotSupportedException or System.Security.SecurityException or ArgumentException)
            {
                errors.Add(op.Destination + ": " + exception.Message);
            }
        }
        error = string.Join("; ", errors);
        return errors.Count == 0;
    }
}

/// <summary>
/// Установка архива Source 1 из веб-каталога: распаковка в staging, проверка версии BSP,
/// копирование только BSP и одноимённых sidecar-файлов, резервные копии, откат и метаданные.
/// </summary>
public static class Source1WebInstaller
{
    public static InstallOutcome InstallArchive(string archivePath, string game, GameMapFolder target, RuntimePaths paths,
        CloudEntry entry, Action<string>? log = null, CancellationToken cancel = default)
    {
        var outcome = new InstallOutcome();
        if (game is not (MapGames.Css or MapGames.Csgo) || target.Game != game || !Directory.Exists(target.MapsDir))
        {
            outcome.Error = "не найдена папка карт игры " + MapGames.Label(game);
            return outcome;
        }
        string staging = Path.Combine(paths.TempDownloads, "source1_" + Guid.NewGuid().ToString("N"));
        FileInstallTransaction? transaction = null;
        var savedDocs = new List<(string Path, byte[]? Old)>();
        try
        {
            Directory.CreateDirectory(staging);
            try
            {
                using var archive = ZipFile.OpenRead(archivePath);
                Core.SafeExtract(archive, staging, cancel);
            }
            catch (InvalidDataException error)
            {
                outcome.Error = "архив повреждён или не является zip: " + error.Message;
                return outcome;
            }
            cancel.ThrowIfCancellationRequested();
            var all = Directory.EnumerateFiles(staging, "*", SearchOption.AllDirectories).ToList();
            var bsps = all.Where(file => string.Equals(Path.GetExtension(file), ".bsp", StringComparison.OrdinalIgnoreCase)).ToList();
            if (bsps.Count == 0)
            {
                outcome.Error = "в архиве нет BSP-карты";
                return outcome;
            }
            foreach (var bsp in bsps)
            {
                if (!MapGames.TryReadBspVersion(bsp, out int version, out string bspError))
                {
                    outcome.Error = $"BSP {Path.GetFileName(bsp)} не читается: {bspError}";
                    return outcome;
                }
                if (!MapGames.AcceptsBspVersion(game, version))
                {
                    outcome.Error = $"BSP {Path.GetFileName(bsp)} версии {version} не подходит для {MapGames.Label(game)} (ожидается {MapGames.ExpectedBspText(game)})";
                    return outcome;
                }
            }
            transaction = new FileInstallTransaction();
            var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var sidecar = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".nav", ".txt", ".jpg", ".png", ".kv", ".cache" };
            foreach (var bsp in bsps)
            {
                cancel.ThrowIfCancellationRequested();
                string stem = Path.GetFileNameWithoutExtension(bsp);
                foreach (var source in all)
                {
                    string ext = Path.GetExtension(source);
                    bool main = string.Equals(source, bsp, StringComparison.OrdinalIgnoreCase);
                    bool related = sidecar.Contains(ext) &&
                                   string.Equals(Path.GetFileNameWithoutExtension(source), stem, StringComparison.OrdinalIgnoreCase);
                    if (!main && !related)
                    {
                        continue;
                    }
                    string name = Path.GetFileName(source);
                    if (!usedNames.Add(name))
                    {
                        continue;
                    }
                    transaction.Add(source, Path.Combine(target.MapsDir, name));
                }
            }
            outcome.BackupDir = Path.Combine(paths.Base, "backups", "install",
                $"{DateTime.UtcNow:yyyyMMdd-HHmmss}-web-{GameMapLibrary.SafeFileKey(entry.Name ?? "")}-{Guid.NewGuid().ToString("N")[..8]}");
            if (!transaction.Execute(outcome.BackupDir, target.MapsDir, out string copyError))
            {
                outcome.Error = copyError;
                outcome.RolledBack = true;
                return outcome;
            }
            var transactionResult = transaction;
            outcome.InstalledFiles = transactionResult.Destinations.Select(destination => destination.ToString()).ToList();
            outcome.Backups = transactionResult.Backups.ToList();
            // Сканируем только целевую установку: новые файлы получают фактические размеры и имена.
            var scanned = GameMapLibrary.ScanDetailed(new GameScanOptions
            {
                KnownInstalls = new List<GameMapFolder> { target },
                MetaBase = paths.Base,
            });
            var installedMaps = new List<MapInfo>();
            foreach (var bsp in bsps)
            {
                string raw = Path.GetFileNameWithoutExtension(bsp);
                var map = scanned.Maps.FirstOrDefault(item => item.Game == game &&
                                                              string.Equals(item.RawId, raw, StringComparison.OrdinalIgnoreCase));
                if (map is null)
                {
                    RollbackWithError(outcome, transactionResult, savedDocs, $"после копирования карта {raw} не найдена сканером: {string.Join("; ", scanned.Issues.Select(issue => issue.Message))}");
                    return outcome;
                }
                map.Builtin = false;
                map.DownloadSource = entry.Source ?? "web";
                map.InfoVersion = 1;
                if (!string.IsNullOrWhiteSpace(entry.Title)) map.Title = entry.Title!;
                if (!string.IsNullOrWhiteSpace(entry.Author)) map.Author = entry.Author!;
                if (!string.IsNullOrWhiteSpace(entry.Tags)) map.Tags = entry.Tags!;
                if (!string.IsNullOrWhiteSpace(entry.MapName)) map.MapName = entry.MapName!;
                if (entry.Coauthors is { Count: > 0 }) map.Coauthors = entry.Coauthors.ToList();
                Core.RecomputeMode(map);
                // Явный режим из веб-каталога (включая старые MG/COOP/KZ/BHOP) важнее вывода из имени.
                string mode = Core.NormalizeMode(entry.Mode);
                if (mode.Length > 0)
                {
                    map.Mode = mode;
                }
                // Сохраняем старый документ метаданных, чтобы вернуть его при откате.
                string infoPath = GameMapLibrary.InfoPath(map, paths.Base);
                byte[]? oldDocument = File.Exists(infoPath) ? File.ReadAllBytes(infoPath) : null;
                if (!Storage.SaveMapInfo(map, paths))
                {
                    string saveError = map.InfoError.Length > 0 ? map.InfoError : "не удалось записать niceslop_info";
                    RestoreSavedDocs(savedDocs);
                    transactionResult.Rollback(out string rollbackError);
                    outcome.RolledBack = true;
                    outcome.Error = $"метаданные карты {raw} не сохранены: {saveError}" +
                                    (rollbackError.Length > 0 ? "; откат: " + rollbackError : "");
                    outcome.InstalledFiles.Clear();
                    outcome.Backups.Clear();
                    return outcome;
                }
                savedDocs.Add((infoPath, oldDocument));
                installedMaps.Add(map);
            }
            outcome.Ok = true;
            outcome.Maps = installedMaps;
            return outcome;
        }
        catch (OperationCanceledException)
        {
            if (transaction is not null)
            {
                transaction.Rollback(out _);
            }
            throw;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or
                                          NotSupportedException or ArgumentException or System.Security.SecurityException)
        {
            if (transaction is not null)
            {
                transaction.Rollback(out _);
            }
            RestoreSavedDocs(savedDocs);
            outcome.Error = error.Message;
            outcome.RolledBack = transaction is not null;
            outcome.InstalledFiles.Clear();
            outcome.Backups.Clear();
            return outcome;
        }
        finally
        {
            try
            {
                if (Directory.Exists(staging))
                {
                    Directory.Delete(staging, true);
                }
            }
            catch (Exception)
            {
                // Временная папка будет убрана следующей очисткой.
            }
        }
    }

    private static void RollbackWithError(InstallOutcome outcome, FileInstallTransaction transaction,
        List<(string Path, byte[]? Old)> savedDocs, string error)
    {
        RestoreSavedDocs(savedDocs);
        transaction.Rollback(out string rollbackError);
        outcome.Ok = false;
        outcome.RolledBack = true;
        outcome.Error = error + (rollbackError.Length > 0 ? "; откат: " + rollbackError : "");
        outcome.InstalledFiles.Clear();
        outcome.Backups.Clear();
    }

    // Возвращает документы метаданных, перезаписанные до ошибки установки.
    private static void RestoreSavedDocs(List<(string Path, byte[]? Old)> savedDocs)
    {
        for (int index = savedDocs.Count - 1; index >= 0; index--)
        {
            try
            {
                var (path, old) = savedDocs[index];
                if (old is null)
                {
                    if (File.Exists(path)) File.Delete(path);
                }
                else
                {
                    File.WriteAllBytes(path, old);
                }
            }
            catch (Exception)
            {
                // Ошибка восстановления старого документа не должна скрывать основную причину.
            }
        }
    }
}
