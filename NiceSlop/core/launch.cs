using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;

namespace NiceSlop.Core;

/// <summary>Результат проверки процесса игры: запущен, точно не запущен или проверить не удалось.</summary>
public sealed class ProcessProbeResult
{
    public bool Running { get; init; }
    public bool Known { get; init; }
    public int ProcessId { get; init; }
    public string Error { get; init; } = "";

    public static ProcessProbeResult RunningProcess(int pid) => new() { Running = true, Known = true, ProcessId = pid };
    public static ProcessProbeResult NotRunning() => new() { Known = true };
    public static ProcessProbeResult Unknown(string error) => new() { Known = false, Error = error };
}

/// <summary>Итог попытки запуска через Steam.</summary>
public enum LaunchOutcomeStatus
{
    Started,
    AlreadyRunningCancelled,
    ProbeFailed,
    Invalid,
    StartFailed,
}

public sealed class LaunchOutcome
{
    public LaunchOutcomeStatus Status { get; init; }
    public string Error { get; init; } = "";
    public string Game { get; init; } = "";
    public IReadOnlyList<string> Command { get; init; } = Array.Empty<string>();
}

/// <summary>
/// Защита запуска: проверка процесса до любой команды Steam, обязательный -insecure
/// до +map и отказ от прямого запуска игровых exe. Запуск в тестах подменяется делегатом.
/// </summary>
public static class LaunchGuard
{
    // Снимок процессов ядра Windows. В отличие от Process.GetProcessesByName он видит,
    // например, запущенную CS2, даже когда .NET-перечисление возвращает пустой список.
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct PROCESSENTRY32W
    {
        public uint dwSize;
        public uint cntUsage;
        public uint th32ProcessID;
        public IntPtr th32DefaultHeapID;
        public uint th32ModuleID;
        public uint cntThreads;
        public uint th32ParentProcessID;
        public int pcPriClassBase;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string szExeFile;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr CreateToolhelp32Snapshot(uint dwFlags, uint th32ProcessID);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Process32FirstW(IntPtr hSnapshot, ref PROCESSENTRY32W lppe);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Process32NextW(IntPtr hSnapshot, ref PROCESSENTRY32W lppe);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr hObject);

    /// <summary>Ищет процессы по имени образа: снимок Toolhelp32, затем .NET и tasklist.</summary>
    public static ProcessProbeResult ProbeProcess(string imageName)
    {
        var image = (imageName ?? "").Trim();
        if (image.Length == 0)
        {
            return ProcessProbeResult.Unknown("пустое имя процесса");
        }
        if (!image.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            image += ".exe";
        }
        string stem = image[..^4];
        bool known = false;
        var errors = new List<string>();
        // 1. Сначала системный снимок процессов. Именно он надёжно видит cs2.exe, который
        // Process.GetProcessesByName в этой среде пропускал, и не зависит от локали tasklist.
        if (OperatingSystem.IsWindows())
        {
            IntPtr snapshot = IntPtr.Zero;
            try
            {
                snapshot = CreateToolhelp32Snapshot(0x00000002, 0);
                if (snapshot == IntPtr.Zero || snapshot == new IntPtr(-1))
                {
                    errors.Add("Toolhelp32Snapshot недоступен: " + Marshal.GetLastWin32Error());
                }
                else
                {
                    var entry = new PROCESSENTRY32W { dwSize = (uint)Marshal.SizeOf<PROCESSENTRY32W>() };
                    if (Process32FirstW(snapshot, ref entry))
                    {
                        known = true;
                        do
                        {
                            if (string.Equals(entry.szExeFile, image, StringComparison.OrdinalIgnoreCase) && entry.th32ProcessID > 0)
                            {
                                return ProcessProbeResult.RunningProcess((int)entry.th32ProcessID);
                            }
                        }
                        while (Process32NextW(snapshot, ref entry));
                    }
                    else
                    {
                        errors.Add("Process32FirstW: " + Marshal.GetLastWin32Error());
                    }
                }
            }
            catch (Exception error)
            {
                errors.Add(error.Message);
            }
            finally
            {
                if (snapshot != IntPtr.Zero && snapshot != new IntPtr(-1))
                {
                    CloseHandle(snapshot);
                }
            }
        }
        // 2. Прямой список процессов .NET: дополнительная независимая проверка.
        try
        {
            var processes = Process.GetProcessesByName(stem);
            known = true;
            try
            {
                foreach (var process in processes)
                {
                    int id = process.Id;
                    if (id > 0)
                    {
                        return ProcessProbeResult.RunningProcess(id);
                    }
                }
            }
            finally
            {
                foreach (var process in processes)
                {
                    process.Dispose();
                }
            }
        }
        catch (Exception error)
        {
            errors.Add(error.Message);
        }
        // 3. Независимая проверка tasklist: если первые два способа не увидели процесс или дали сбой.
        try
        {
            var info = new ProcessStartInfo
            {
                FileName = "tasklist",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
            };
            info.ArgumentList.Add("/FI");
            info.ArgumentList.Add("IMAGENAME eq " + image);
            info.ArgumentList.Add("/NH");
            info.ArgumentList.Add("/FO");
            info.ArgumentList.Add("CSV");
            using var process = Process.Start(info);
            if (process is null)
            {
                errors.Add("tasklist не запустился");
            }
            else
            {
                var read = process.StandardOutput.ReadToEndAsync();
                if (process.WaitForExit(8000))
                {
                    string output = read.GetAwaiter().GetResult();
                    known = true;
                    foreach (var rawLine in output.Split('\n'))
                    {
                        string line = rawLine.Trim();
                        if (line.Length == 0 || line[0] != '"')
                        {
                            continue;
                        }
                        int end = line.IndexOf('"', 1);
                        if (end > 1 && string.Equals(line[1..end], image, StringComparison.OrdinalIgnoreCase))
                        {
                            // Имя образа совпало: процесс игры точно запущен.
                            return ProcessProbeResult.RunningProcess(0);
                        }
                    }
                }
                else
                {
                    try
                    {
                        process.Kill(entireProcessTree: true);
                    }
                    catch (Exception)
                    {
                        // Процесс уже завершился.
                    }
                    errors.Add("tasklist не ответил вовремя");
                }
            }
        }
        catch (Exception error)
        {
            errors.Add(error.Message);
        }
        return known ? ProcessProbeResult.NotRunning() : ProcessProbeResult.Unknown(string.Join("; ", errors));
    }

    /// <summary>Проверяет все процессы выбранной игры; при ошибке хотя бы одной проверки - Unknown.</summary>
    public static ProcessProbeResult ProbeGame(string game)
    {
        string? error = null;
        foreach (var image in MapGames.ProcessNames(game))
        {
            var result = ProbeProcess(image);
            if (result.Running)
            {
                return result;
            }
            if (!result.Known)
            {
                error = result.Error;
            }
        }
        return error is null ? ProcessProbeResult.NotRunning() : ProcessProbeResult.Unknown(error);
    }

    /// <summary>
    /// Проверяет команду запуска: только steam.exe, свой App ID игры, -insecure строго до +map/+map_workshop.
    /// Нарушение - ArgumentException, команда не запускается.
    /// </summary>
    public static void ValidateInsecureCommand(string game, IReadOnlyList<string>? command)
    {
        if (!MapGames.IsKnown(game))
        {
            throw new ArgumentException("unsupported game");
        }
        if (command is null || command.Count < 2)
        {
            throw new ArgumentException("empty launch command");
        }
        if (!command[0].EndsWith("steam.exe", StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("only Steam launch is allowed");
        }
        int insecure = IndexOfArgument(command, "-insecure");
        int mapCommand = -1;
        for (int index = 1; index < command.Count; index++)
        {
            if (command[index] is "+map" or "+map_workshop")
            {
                mapCommand = index;
                break;
            }
        }
        if (mapCommand < 0)
        {
            throw new ArgumentException("launch command has no +map");
        }
        if (insecure < 0)
        {
            throw new ArgumentException("-insecure is required");
        }
        if (insecure > mapCommand)
        {
            throw new ArgumentException("-insecure must come before +map");
        }
        int launch = IndexOfArgument(command, "-applaunch");
        string expected = MapGames.AppId(game);
        if (launch < 0 || launch + 1 >= command.Count || command[launch + 1] != expected)
        {
            throw new ArgumentException("wrong Steam app id for " + game);
        }
    }

    private static int IndexOfArgument(IReadOnlyList<string> command, string value)
    {
        for (int index = 0; index < command.Count; index++)
        {
            if (string.Equals(command[index], value, StringComparison.OrdinalIgnoreCase))
            {
                return index;
            }
        }
        return -1;
    }

    /// <summary>
    /// Запускает подготовленную команду: сначала проверяет процесс игры и -insecure, затем
    /// передаёт ProcessStartInfo делегату start. Пока игра запущена, start не вызывается.
    /// </summary>
    public static LaunchOutcome Start(
        string game,
        IReadOnlyList<string>? command,
        string workingDirectory,
        Func<string, ProcessProbeResult> probe,
        Func<ProcessProbeResult, bool> onRunning,
        Action<ProcessStartInfo> start)
    {
        try
        {
            ValidateInsecureCommand(game, command);
        }
        catch (ArgumentException error)
        {
            return new LaunchOutcome
            {
                Status = LaunchOutcomeStatus.Invalid,
                Error = error.Message,
                Game = game,
                Command = command ?? Array.Empty<string>(),
            };
        }
        // Повторяем проверку после каждого "Повторить". Предела попыток нет: пока процесс
        // игры жив, команда Steam не должна уйти даже после многократного повтора.
        while (true)
        {
            ProcessProbeResult result;
            try
            {
                result = probe(game);
            }
            catch (Exception error)
            {
                result = ProcessProbeResult.Unknown(error.Message);
            }
            if (!result.Known)
            {
                // Неизвестность трактуется осторожно: команда Steam не отправляется.
                return new LaunchOutcome
                {
                    Status = LaunchOutcomeStatus.ProbeFailed,
                    Error = result.Error,
                    Game = game,
                    Command = command!,
                };
            }
            if (!result.Running)
            {
                break;
            }
            if (!onRunning(result))
            {
                return new LaunchOutcome
                {
                    Status = LaunchOutcomeStatus.AlreadyRunningCancelled,
                    Game = game,
                    Command = command!,
                };
            }
        }
        var info = new ProcessStartInfo
        {
            FileName = command![0],
            UseShellExecute = false,
            WorkingDirectory = workingDirectory ?? "",
        };
        for (int index = 1; index < command.Count; index++)
        {
            info.ArgumentList.Add(command[index]);
        }
        try
        {
            start(info);
        }
        catch (Exception error)
        {
            return new LaunchOutcome
            {
                Status = LaunchOutcomeStatus.StartFailed,
                Error = error.Message,
                Game = game,
                Command = command,
            };
        }
        return new LaunchOutcome { Status = LaunchOutcomeStatus.Started, Game = game, Command = command };
    }

    /// <summary>Строка аргументов для журнала и проверок (без запуска процесса).</summary>
    public static string Describe(IReadOnlyList<string> command)
    {
        return string.Join(" ", command.Select(argument =>
            argument.Any(char.IsWhiteSpace) ? "\"" + argument + "\"" : argument));
    }
}
