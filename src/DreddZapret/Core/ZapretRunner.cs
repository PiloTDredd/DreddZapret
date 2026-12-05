using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.ServiceProcess;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace DreddZapret.Core;

public enum RunState { Stopped, RunningProcess, RunningService }

/// <summary>Запуск/остановка winws: обычным процессом или службой Windows «zapret».</summary>
public static class ZapretRunner
{
    public const string ServiceName = "zapret";
    private const string ServiceRegKey = @"System\CurrentControlSet\Services\zapret";
    private const string StrategyRegValue = "zapret-discord-youtube"; // как в service.bat
    private static readonly string[] WinwsNames = { "winws2", "winws" };

    // ---------- Состояние ----------
    public static bool AnyWinwsRunning() =>
        WinwsNames.Any(n => Process.GetProcessesByName(n).Length > 0);

    public static ServiceController? GetService() =>
        ServiceController.GetServices().FirstOrDefault(s =>
            s.ServiceName.Equals(ServiceName, StringComparison.OrdinalIgnoreCase));

    public static bool ServiceInstalled() => GetService() != null;

    public static RunState GetState()
    {
        using var svc = GetService();
        if (svc is { Status: ServiceControllerStatus.Running or ServiceControllerStatus.StartPending })
            return RunState.RunningService;
        return AnyWinwsRunning() ? RunState.RunningProcess : RunState.Stopped;
    }

    public static string? InstalledServiceStrategy()
    {
        using var key = Registry.LocalMachine.OpenSubKey(ServiceRegKey);
        return key?.GetValue(StrategyRegValue) as string;
    }

    // ---------- Процесс ----------
    public static void StartProcess(string strategy)
    {
        var cmd = Strategies.Build(strategy);
        PrepareSystem();
        var psi = new ProcessStartInfo
        {
            FileName = Path.Combine(Paths.BinDir, cmd.ExeName),
            Arguments = cmd.Arguments,
            WorkingDirectory = Paths.BinDir,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        var p = Process.Start(psi) ?? throw new Exception("Не удалось запустить winws");
        // winws сразу падает, если аргументы кривые или WinDivert не загрузился
        if (p.WaitForExit(1500))
            throw new Exception($"winws завершился сразу (код {p.ExitCode}). Возможно, мешает другой обход или антивирус.");
    }

    public static async Task StopAllAsync()
    {
        await Task.Run(() =>
        {
            using (var svc = GetService())
            {
                if (svc != null && svc.Status != ServiceControllerStatus.Stopped)
                {
                    try { svc.Stop(); svc.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(10)); }
                    catch { /* добьём процесс ниже */ }
                }
            }
            KillWinws();
        });
    }

    public static void KillWinws()
    {
        foreach (var name in WinwsNames)
            foreach (var p in Process.GetProcessesByName(name))
            {
                try { p.Kill(); p.WaitForExit(3000); } catch { }
                p.Dispose();
            }
    }

    // ---------- Служба ----------
    public static void InstallService(string strategy)
    {
        var cmd = Strategies.Build(strategy);
        PrepareSystem();
        RemoveServiceOnly();

        var binPath = $"\"{Path.Combine(Paths.BinDir, cmd.ExeName)}\" {cmd.Arguments}";
        // ArgumentList сам экранирует кавычки внутри binPath как \" — ровно то, что ждёт sc.exe
        Run("sc.exe", "create", ServiceName, "binPath=", binPath, "DisplayName=", "zapret", "start=", "auto");
        Run("sc.exe", "description", ServiceName, "Zapret DPI bypass software (DreddZapret)");

        using (var key = Registry.LocalMachine.OpenSubKey(ServiceRegKey, writable: true))
            key?.SetValue(StrategyRegValue, strategy, RegistryValueKind.String);

        using var svc = GetService() ?? throw new Exception("Служба не создалась");
        svc.Start();
        svc.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(10));
    }

    /// <summary>Полное удаление, как пункт «Remove Services» в service.bat.</summary>
    public static async Task RemoveServicesAsync()
    {
        await Task.Run(() =>
        {
            RemoveServiceOnly();
            KillWinws();
            foreach (var drv in new[] { "WinDivert", "WinDivert14" })
            {
                RunQuiet("net.exe", "stop", drv);
                RunQuiet("sc.exe", "delete", drv);
            }
        });
    }

    private static void RemoveServiceOnly()
    {
        if (!ServiceInstalled()) return;
        RunQuiet("net.exe", "stop", ServiceName);
        RunQuiet("sc.exe", "delete", ServiceName);
        // ждём, пока SCM реально удалит службу
        for (int i = 0; i < 20 && ServiceInstalled(); i++) System.Threading.Thread.Sleep(250);
    }

    // ---------- Подготовка ----------
    private static void PrepareSystem()
    {
        ZapretSettings.EnsureUserLists();
        // service.bat :tcp_enable — включает TCP timestamps, нужны части стратегий
        var output = RunCapture("netsh.exe", "interface", "tcp", "show", "global");
        var tsLine = output.Split('\n').FirstOrDefault(l => l.Contains("imestamps", StringComparison.OrdinalIgnoreCase));
        if (tsLine == null || !tsLine.Contains("enabled", StringComparison.OrdinalIgnoreCase))
            RunQuiet("netsh.exe", "interface", "tcp", "set", "global", "timestamps=enabled");
    }

    // ---------- Утилиты ----------
    private static ProcessStartInfo Psi(string file, string[] args)
    {
        var psi = new ProcessStartInfo(file)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        return psi;
    }

    /// <summary>
    /// Запуск системной утилиты с жёстким таймаутом: вывод читаем асинхронно,
    /// зависшую команду (бывает у «net stop») убиваем — интерфейс не должен вставать колом.
    /// </summary>
    private static (int Code, string Output) Exec(string file, string[] args, int timeoutMs)
    {
        using var p = Process.Start(Psi(file, args))!;
        var stdout = p.StandardOutput.ReadToEndAsync();
        var stderr = p.StandardError.ReadToEndAsync();
        if (!p.WaitForExit(timeoutMs))
        {
            try { p.Kill(entireProcessTree: true); } catch { }
            return (-1, $"{file} не ответил за {timeoutMs / 1000} с");
        }
        p.WaitForExit(); // дочитать вывод
        return (p.ExitCode, (stdout.Result + stderr.Result).Trim());
    }

    private static void Run(string file, params string[] args)
    {
        var (code, output) = Exec(file, args, 30000);
        if (code != 0) throw new Exception($"{file} {args[0]}: {output}");
    }

    private static void RunQuiet(string file, params string[] args)
    {
        try { Exec(file, args, 15000); } catch { }
    }

    private static string RunCapture(string file, params string[] args)
    {
        try { return Exec(file, args, 10000).Output; }
        catch { return ""; }
    }
}
