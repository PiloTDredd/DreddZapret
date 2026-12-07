using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace DreddZapret.Core;

/// <summary>
/// Telegram через Flowseal/tg-ws-proxy (MIT): локальный MTProto-прокси 127.0.0.1:1443,
/// который гонит трафик Telegram через WebSocket. Мы только скачиваем его exe,
/// кладём в портативном режиме рядом с программой, запускаем и даём ссылку tg://proxy.
/// </summary>
public static class TelegramProxy
{
    public const string Repo = "Flowseal/tg-ws-proxy";

    private static string AssetName =>
        RuntimeInformation.OSArchitecture == Architecture.Arm64 ? "TgWsProxy_windows_arm64.exe" : "TgWsProxy_windows.exe";

    public static string Dir => Path.Combine(Paths.AppDir, "tgws");
    public static string Exe => Path.Combine(Dir, "TgWsProxy.exe");
    /// <summary>Папка рядом с exe включает у tg-ws-proxy портативный режим: конфиг и логи лежат в ней, а не в %APPDATA%.</summary>
    private static string DataDir => Path.Combine(Dir, "TgWsProxy_data");
    private static string ConfigFile => Path.Combine(DataDir, "config.json");
    private static string VersionFile => Path.Combine(Dir, "version.txt");

    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunValue = "TgWsProxy"; // то же имя, что пишет сам tg-ws-proxy, — его меню видит галочку

    public static bool Installed => File.Exists(Exe);

    public static string? LocalVersion()
    {
        try { return File.Exists(VersionFile) ? File.ReadAllText(VersionFile).Trim() : null; }
        catch { return null; }
    }

    // ---------- Процессы ----------

    private static bool IsOurs(Process p)
    {
        try
        {
            var path = p.MainModule?.FileName;
            return path != null && Path.GetFullPath(path).StartsWith(Path.GetFullPath(Dir) + "\\", StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    private static Process[] All() =>
        Process.GetProcesses().Where(p => p.ProcessName.StartsWith("TgWsProxy", StringComparison.OrdinalIgnoreCase)).ToArray();

    public static bool IsRunning() => All().Any(IsOurs);

    /// <summary>Запущен чужой TG WS Proxy (скачанный пользователем отдельно). Два сразу не уживутся — у него свой мьютекс.</summary>
    public static bool ForeignRunning() => All().Any(p => !IsOurs(p));

    // ---------- Установка ----------

    public static async Task InstallOrUpdateAsync(IProgress<string> log, IProgress<string>? status)
    {
        var (version, url, sha, size) = await Updater.GetLatestAssetAsync(Repo, AssetName);
        log.Report($"Скачиваю TG WS Proxy {version}…");
        Directory.CreateDirectory(Dir);
        var tmp = Exe + ".download";
        await Updater.DownloadVerifiedAsync(url, tmp, sha, size, status);

        var wasRunning = IsRunning();
        if (wasRunning) await StopAsync();
        File.Move(tmp, Exe, overwrite: true);
        File.WriteAllText(VersionFile, version);
        EnsureConfig();
        log.Report($"TG WS Proxy {version} установлен");
        if (wasRunning) await StartAsync();
    }

    public static async Task<string?> LatestVersionAsync() =>
        (await Updater.GetLatestAssetAsync(Repo, AssetName)).Version;

    /// <summary>
    /// Конфиг заранее: свой секрет, без собственной проверки обновлений (обновляем мы)
    /// и с отметкой «первый запуск пройден» — иначе tg-ws-proxy откроет своё окно-инструкцию.
    /// </summary>
    private static void EnsureConfig()
    {
        Directory.CreateDirectory(DataDir);
        JsonObject cfg;
        try { cfg = File.Exists(ConfigFile) ? JsonNode.Parse(File.ReadAllText(ConfigFile)) as JsonObject ?? new() : new(); }
        catch { cfg = new(); }

        cfg["host"] ??= "127.0.0.1";
        cfg["port"] ??= 1443;
        if (cfg["secret"]?.GetValue<string>() is not { Length: 32 })
            cfg["secret"] = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
        cfg["check_updates"] = false;
        cfg["language"] ??= "ru";

        File.WriteAllText(ConfigFile, cfg.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        // свои разовые окна tg-ws-proxy не показывает, если есть маркеры: инструкция первого запуска
        // и предупреждение про IPv6 (про IPv6 честно говорит наша диагностика)
        foreach (var name in new[] { ".first_run_done_mtproto", ".ipv6_warned" })
        {
            var marker = Path.Combine(DataDir, name);
            if (!File.Exists(marker)) File.WriteAllText(marker, "");
        }
    }

    private static (string Host, int Port, string Secret) ReadConfig()
    {
        EnsureConfig();
        var cfg = JsonNode.Parse(File.ReadAllText(ConfigFile))!.AsObject();
        var host = cfg["host"]?.GetValue<string>() ?? "127.0.0.1";
        if (host is "0.0.0.0" or "") host = "127.0.0.1";
        var port = cfg["port"]?.GetValue<int>() ?? 1443;
        return (host, port, cfg["secret"]!.GetValue<string>());
    }

    /// <summary>Ссылка, по которой Telegram Desktop сам добавит прокси (как «Открыть в Telegram» у tg-ws-proxy).</summary>
    public static string Link()
    {
        var (host, port, secret) = ReadConfig();
        return $"tg://proxy?server={host}&port={port}&secret=dd{secret}";
    }

    public static string Address()
    {
        var (host, port, _) = ReadConfig();
        return $"{host}:{port}";
    }

    // ---------- Запуск / остановка ----------

    public static async Task StartAsync()
    {
        if (!Installed) throw new Exception("TG WS Proxy не установлен");
        if (IsRunning()) return;
        if (ForeignRunning())
            throw new Exception("Уже запущен другой TG WS Proxy. Закрой его (правый клик по его значку в трее → Выход) и попробуй снова.");
        EnsureConfig();
        var (host, port, _) = ReadConfig();

        var p = Process.Start(new ProcessStartInfo(Exe, "--portable")
        {
            WorkingDirectory = Dir,
            UseShellExecute = false,
            CreateNoWindow = true,
        }) ?? throw new Exception("Не удалось запустить TG WS Proxy");

        // ждём, пока прокси начнёт слушать порт
        for (int i = 0; i < 40; i++)
        {
            await Task.Delay(250);
            if (p.HasExited && !IsRunning())
                throw new Exception($"TG WS Proxy сразу закрылся (код {p.ExitCode}). Возможно, его удалил антивирус — добавь папку «tgws» в исключения.");
            if (await PortOpenAsync(host, port)) return;
        }
        throw new Exception($"TG WS Proxy запущен, но не отвечает на {host}:{port}. Возможно, порт занят другой программой.");
    }

    public static async Task StopAsync()
    {
        foreach (var p in All().Where(IsOurs))
        {
            try { p.Kill(entireProcessTree: true); p.WaitForExit(3000); }
            catch { /* уже закрылся */ }
        }
        await Task.Delay(300);
    }

    private static async Task<bool> PortOpenAsync(string host, int port)
    {
        try
        {
            using var c = new TcpClient();
            var t = c.ConnectAsync(host, port);
            return await Task.WhenAny(t, Task.Delay(400)) == t && c.Connected;
        }
        catch { return false; }
    }

    // ---------- Автозапуск ----------

    /// <summary>Автозапуск при входе в Windows — через ту же запись Run, что ставит сам tg-ws-proxy.</summary>
    public static void SetAutostart(bool on)
    {
        using var k = Registry.CurrentUser.CreateSubKey(RunKey);
        if (on) k.SetValue(RunValue, $"\"{Exe}\"");
        else if (IsOurAutostart()) k.DeleteValue(RunValue, throwOnMissingValue: false);
    }

    private static bool IsOurAutostart()
    {
        using var k = Registry.CurrentUser.OpenSubKey(RunKey);
        return k?.GetValue(RunValue) is string v && v.Trim('"').Equals(Exe, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Убрать всё своё: процесс, автозапуск, папку tgws.</summary>
    public static async Task UninstallAsync()
    {
        await StopAsync();
        try { SetAutostart(false); } catch { }
        if (Directory.Exists(Dir)) Directory.Delete(Dir, true);
    }
}
