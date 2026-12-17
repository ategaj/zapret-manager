using System.Diagnostics;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace ZapretManager.Core;

public enum ServiceState
{
    NotInstalled,
    Stopped,
    StartPending,
    StopPending,
    Running,
    Unknown,
}

public sealed record ServiceStatus(
    bool Installed,
    ServiceState State,
    bool AutoStart,
    string? ImagePath,
    string? StrategyName,
    bool PointsToOurEngine,
    int WinwsProcessCount)
{
    public bool IsRunning => Installed && State == ServiceState.Running;
}

public static class ServiceManager
{
    private const string ServiceRegistryPath = @"SYSTEM\CurrentControlSet\Services\" + AppPaths.ServiceName;

    public static ServiceStatus GetStatus()
    {
        using var key = Registry.LocalMachine.OpenSubKey(ServiceRegistryPath);
        if (key == null)
        {
            return new ServiceStatus(false, ServiceState.NotInstalled, false, null, null, false,
                CountWinwsProcesses());
        }

        string? imagePath = key.GetValue("ImagePath") as string;
        string? strategy = key.GetValue("zapret-discord-youtube") as string;
        bool autoStart = false;
        object? startVal = key.GetValue("Start");
        if (startVal is int startInt) autoStart = startInt == 2;
        else if (startVal is long startLong) autoStart = startLong == 2;

        bool ours = !string.IsNullOrEmpty(imagePath) &&
                    imagePath.Contains(AppPaths.EngineExePath, StringComparison.OrdinalIgnoreCase);

        ServiceState state = QueryStateFromSc();
        int winwsCount = CountWinwsProcesses();
        if (state == ServiceState.Unknown)
            state = winwsCount > 0 ? ServiceState.Running : ServiceState.Stopped;

        return new ServiceStatus(true, state, autoStart, imagePath, strategy, ours, winwsCount);
    }

    public static int CountWinwsProcesses()
    {
        try
        {
            return Process.GetProcessesByName("winws2").Length + Process.GetProcessesByName("winws").Length;
        }
        catch
        {
            return 0;
        }
    }

    private static ServiceState QueryStateFromSc()
    {
        var r = ProcessRunner.RunSc($"query {AppPaths.ServiceName}");
        if (r.ExitCode == 1060) return ServiceState.NotInstalled;
        if (r.ExitCode != 0) return ServiceState.Unknown;

        var m = Regex.Match(r.StdOut, @":\s*([1-4])\s+([A-Z_]+)");
        if (m.Success)
        {
            return m.Groups[1].Value switch
            {
                "1" => ServiceState.Stopped,
                "2" => ServiceState.StartPending,
                "3" => ServiceState.StopPending,
                "4" => ServiceState.Running,
                _ => ServiceState.Unknown,
            };
        }

        return ServiceState.Unknown;
    }

    /// <summary>Stops the service and kills any winws/winws2 processes, waiting until everything has exited.</summary>
    public static void StopAndKill()
    {
        var st = GetStatus();
        if (st.Installed)
        {
            ProcessRunner.RunSc($"stop {AppPaths.ServiceName}", 15000);
            WaitUntil(() => QueryStateFromSc() is ServiceState.Stopped or ServiceState.NotInstalled, 8000);
        }

        KillWinwsProcesses();
        WaitUntil(() => CountWinwsProcesses() == 0, 5000);
    }

    public static void KillWinwsProcesses()
    {
        foreach (string name in new[] { "winws2", "winws" })
        {
            Process[] procs;
            try { procs = Process.GetProcessesByName(name); } catch { continue; }
            foreach (var p in procs)
            {
                try
                {
                    if (!p.HasExited)
                    {
                        p.Kill(entireProcessTree: true);
                        p.WaitForExit(2000);
                    }
                }
                catch { }
                finally { p.Dispose(); }
            }
        }
    }

    public static void EnableTcpTimestamps()
    {
        try { ProcessRunner.Run("netsh.exe", "interface tcp set global timestamps=enabled", 10000); }
        catch { }
    }

    public static void ReinstallAndStart(string strategyName)
    {
        strategyName = EngineManager.NormalizeStrategyName(strategyName);
        string exe = AppPaths.EngineExePath;
        if (!File.Exists(exe))
            throw new InvalidOperationException("Движок zapret не установлен. Нажмите «Включить» ещё раз.");

        string args = BatParser.BuildArguments(AppPaths.EngineDir, strategyName);
        string stored = $"\"{exe}\" {args}";
        string escapedBinPath = stored.Replace("\"", "\\\"");

        Logger.Info($"Установка службы zapret со стратегией «{strategyName}»…");

        StopAndKill();
        DeleteService();
        EnableTcpTimestamps();

        string createArgs =
            $"create {AppPaths.ServiceName} binPath= \"{escapedBinPath}\" DisplayName= \"zapret\" start= auto";
        var create = ProcessRunner.RunSc(createArgs);
        if (create.ExitCode != 0)
            throw new InvalidOperationException(
                $"Не удалось создать службу zapret (код {create.ExitCode}): {create.Combined}");

        ProcessRunner.RunSc($"description {AppPaths.ServiceName} \"Zapret DPI bypass software\"");

        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(ServiceRegistryPath, writable: true);
            key?.SetValue("zapret-discord-youtube", strategyName, RegistryValueKind.String);
        }
        catch (Exception ex)
        {
            Logger.Warn("Не удалось записать имя стратегии в реестр: " + ex.Message);
        }

        var start = ProcessRunner.RunSc($"start {AppPaths.ServiceName}", 25000);
        bool ok = WaitUntil(() =>
        {
            var s = GetStatus();
            return s.State == ServiceState.Running && s.WinwsProcessCount > 0;
        }, 10000);

        Thread.Sleep(600);
        var after = GetStatus();
        if (!ok || after.State != ServiceState.Running || after.WinwsProcessCount == 0)
        {
            string detail = string.IsNullOrWhiteSpace(start.Combined) ? "" : " " + start.Combined;
            Logger.Error($"Служба zapret не запустилась. sc start: {start.ExitCode}.{detail}");
            throw new InvalidOperationException(
                $"Служба обхода не запустилась (код {start.ExitCode}).{detail}");
        }

        Logger.Info($"Служба zapret запущена, стратегия «{strategyName}».");
    }

    /// <summary>Starts an already installed service (without reinstalling), returns true if it is running.</summary>
    public static bool TryStartExisting()
    {
        var st = GetStatus();
        if (!st.Installed) return false;
        if (st.State == ServiceState.Running && st.WinwsProcessCount > 0) return true;

        ProcessRunner.RunSc($"start {AppPaths.ServiceName}", 25000);
        bool ok = WaitUntil(() =>
        {
            var s = GetStatus();
            return s.State == ServiceState.Running && s.WinwsProcessCount > 0;
        }, 8000);
        Thread.Sleep(400);
        return ok && CountWinwsProcesses() > 0;
    }

    public static void StopServiceOnly()
    {
        var st = GetStatus();
        if (!st.Installed) return;
        ProcessRunner.RunSc($"stop {AppPaths.ServiceName}", 15000);
        WaitUntil(() => QueryStateFromSc() is ServiceState.Stopped or ServiceState.NotInstalled, 8000);
        if (CountWinwsProcesses() > 0) KillWinwsProcesses();
    }

    public static void DeleteService()
    {
        for (int attempt = 0; attempt < 12; attempt++)
        {
            using var key = Registry.LocalMachine.OpenSubKey(ServiceRegistryPath);
            if (key == null) return;

            var r = ProcessRunner.RunSc($"delete {AppPaths.ServiceName}");
            if (r.ExitCode == 0 || r.ExitCode == 1060)
            {
                WaitUntil(() =>
                {
                    using var k = Registry.LocalMachine.OpenSubKey(ServiceRegistryPath);
                    return k == null;
                }, 3000);
                return;
            }

            Thread.Sleep(400);
        }
    }

    public static void DisableAutoStart()
    {
        if (!GetStatus().Installed) return;
        ProcessRunner.RunSc($"config {AppPaths.ServiceName} start= demand");
    }

    /// <summary>Stops the WinDivert kernel driver so its .sys file in the engine folder is no longer locked.</summary>
    public static void StopWinDivert()
    {
        ProcessRunner.RunSc("stop WinDivert", 8000);
        WaitUntil(() =>
        {
            var r = ProcessRunner.RunSc("query WinDivert", 8000);
            if (r.ExitCode == 1060) return true;
            var m = Regex.Match(r.StdOut, @":\s*([1-4])\s+([A-Z_]+)");
            return m.Success && m.Groups[1].Value == "1";
        }, 4000);
    }

    public static bool WaitUntil(Func<bool> condition, int timeoutMs, int stepMs = 150)
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            try { if (condition()) return true; } catch { }
            Thread.Sleep(stepMs);
        }

        try { return condition(); } catch { return false; }
    }
}
