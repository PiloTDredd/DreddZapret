using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.ServiceProcess;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace DreddZapret.Core;

public enum IssueLevel { Warning, Error }

/// <summary>Найденная проблема. Fix == null — исправить можно только руками (подсказка в Hint).</summary>
public sealed class Issue
{
    public string Id { get; init; } = "";
    public IssueLevel Level { get; init; }
    public string Title { get; init; } = "";
    public string Hint { get; init; } = "";
    public string? FixLabel { get; init; }
    public Func<Task>? Fix { get; init; }

    public bool IsVpn => Id.StartsWith("vpn", StringComparison.Ordinal);
}

/// <summary>
/// Диагностика конфликтов. Основа — пункт «Run Diagnostics» из service.bat (Flowseal),
/// плюс проверка VPN с подменными адресами и чужих копий winws.
/// </summary>
public static class Diagnostics
{
    private static readonly string[] ConflictServices = { "GoodbyeDPI", "discordfix_zapret", "winws1", "winws2" };

    private static readonly Regex VpnAdapter = new(
        @"wintun|wireguard|tap-windows|\btap\b|\btun\b|openvpn|sing-?box|clash|mihomo|happ|outline|hiddify|v2ray|xray|amnezia|nekoray|hysteria|incy|tunnel",
        RegexOptions.IgnoreCase);

    public static Task<List<Issue>> RunAsync() => Task.Run(Run);

    private static List<Issue> Run()
    {
        var list = new List<Issue>();
        ServiceController[] services;
        try { services = ServiceController.GetServices(); }
        catch { services = Array.Empty<ServiceController>(); }

        bool Running(string name) => services.Any(s =>
            s.ServiceName.Equals(name, StringComparison.OrdinalIgnoreCase) && s.Status == ServiceControllerStatus.Running);
        List<string> Matching(Func<string, bool> pred) => services
            .Where(s => pred(s.ServiceName) || pred(s.DisplayName))
            .Select(s => s.DisplayName).Distinct().ToList();

        // --- Base Filtering Engine
        if (!Running("BFE"))
            list.Add(new Issue
            {
                Id = "bfe", Level = IssueLevel.Error,
                Title = "Не запущена служба Base Filtering Engine",
                Hint = "Без неё zapret не работает. Обычно её отключают «оптимизаторы» Windows.",
                FixLabel = "Запустить",
                Fix = () => Task.Run(() =>
                {
                    RunQuiet("sc.exe", "config", "BFE", "start=", "auto");
                    RunQuiet("net.exe", "start", "BFE");
                }),
            });

        // --- Чужие обходы (службы)
        var conflicts = ConflictServices
            .Where(n => services.Any(s => s.ServiceName.Equals(n, StringComparison.OrdinalIgnoreCase))).ToList();
        if (conflicts.Count > 0)
            list.Add(new Issue
            {
                Id = "conflict-svc", Level = IssueLevel.Error,
                Title = "Установлен другой обход: " + string.Join(", ", conflicts),
                Hint = "Два обхода одновременно мешают друг другу. Их службы стоит удалить.",
                FixLabel = "Удалить",
                Fix = () => Task.Run(() =>
                {
                    foreach (var s in conflicts) { RunQuiet("net.exe", "stop", s); RunQuiet("sc.exe", "delete", s); }
                    foreach (var d in new[] { "WinDivert", "WinDivert14" }) { RunQuiet("net.exe", "stop", d); RunQuiet("sc.exe", "delete", d); }
                }),
            });

        if (Process.GetProcessesByName("goodbyedpi").Length > 0)
            list.Add(new Issue
            {
                Id = "goodbyedpi", Level = IssueLevel.Error,
                Title = "Запущен GoodbyeDPI",
                Hint = "Он конфликтует с zapret. Закрой его (и убери из автозагрузки).",
                FixLabel = "Закрыть",
                Fix = () => Task.Run(() => KillAll("goodbyedpi")),
            });

        // --- Чужие winws (старые копии zapret)
        var ourBin = Path.GetFullPath(Paths.BinDir).TrimEnd('\\') + "\\";
        var foreign = new List<string>();
        foreach (var name in new[] { "winws", "winws2" })
            foreach (var p in Process.GetProcessesByName(name))
            {
                string? path = null;
                try { path = p.MainModule?.FileName; } catch { }
                if (path != null && !path.StartsWith(ourBin, StringComparison.OrdinalIgnoreCase))
                    foreign.Add(Path.GetDirectoryName(Path.GetDirectoryName(path)) ?? path);
                p.Dispose();
            }
        // --- Другие оболочки (Zapret-Zen, UnblockPro, Zapret GUI…): иначе после «Остановить» они поднимут свой winws снова
        var shells = OtherShells.Find();
        if (shells.Count > 0)
        {
            var active = shells.Any(x => x.Running || x.Services.Count > 0);
            var names = string.Join(", ", shells.Select(x => x.Name).Distinct().Take(3));
            list.Add(new Issue
            {
                Id = "other-shell", Level = active ? IssueLevel.Error : IssueLevel.Warning,
                Title = (active ? "Работает другая программа обхода: " : "Другая программа обхода в автозагрузке: ") + names,
                Hint = "Две программы обхода мешают друг другу — оставь одну. Я закрою её и выключу её автозапуск, ничего не удаляя " +
                       "(вернуть можно в Диспетчере задач → Автозагрузка или в её настройках).",
                FixLabel = "Выключить",
                Fix = () => Task.Run(() => OtherShells.Disable(shells)),
            });
        }
        var shellRunning = shells.Any(x => x.Running);

        var svcPath = ZapretServiceImagePath();
        var foreignSvc = svcPath != null && !svcPath.Contains(ourBin, StringComparison.OrdinalIgnoreCase);
        if ((foreign.Count > 0 && !shellRunning) || foreignSvc)
            list.Add(new Issue
            {
                Id = "foreign-zapret", Level = IssueLevel.Error,
                Title = "Работает другая копия zapret",
                Hint = (foreign.Count > 0 ? "Папка: " + Anonymize(foreign.Distinct().First()) + ". " : "") +
                       "Две копии мешают друг другу — останови чужую.",
                FixLabel = "Остановить",
                Fix = () => Task.Run(() =>
                {
                    if (foreignSvc) { RunQuiet("net.exe", "stop", "zapret"); RunQuiet("sc.exe", "delete", "zapret"); }
                    ZapretRunner.KillWinws();
                }),
            });

        // --- VPN
        var fakeIp = FakeIpDetected();
        if (fakeIp != null)
            list.Add(new Issue
            {
                Id = "vpn-fakeip", Level = IssueLevel.Error,
                Title = "Включён VPN / прокси (TUN-режим)",
                Hint = $"discord.com открывается через подменный адрес {fakeIp}. Пока он включён, zapret не помогает, а проверка и автоподбор показывают неверный результат. Выключи VPN полностью.",
            });
        else
        {
            // Только подключённый VPN (поднятый адаптер). Фоновые службы VPN-клиентов
            // (AmneziaVPN-service, HappService и т.п.) висят всегда и сами по себе не мешают.
            var adapters = ActiveVpnAdapters();
            if (adapters.Count > 0)
                list.Add(new Issue
                {
                    Id = "vpn", Level = IssueLevel.Warning,
                    Title = "Подключён VPN",
                    Hint = string.Join(", ", adapters.Distinct().Take(3)) +
                           ". Некоторые VPN мешают zapret — если что-то не работает, отключи его.",
                });
        }

        // --- Системный прокси
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Internet Settings");
            if (key?.GetValue("ProxyEnable") is int pe && pe == 1)
                list.Add(new Issue
                {
                    Id = "proxy", Level = IssueLevel.Warning,
                    Title = "Включён системный прокси",
                    Hint = $"{key.GetValue("ProxyServer")}. Если ты не пользуешься прокси — выключи его в Параметрах Windows → Сеть → Прокси.",
                });
        }
        catch { }

        // --- Известные конфликтующие программы
        if (Process.GetProcessesByName("AdguardSvc").Length > 0)
            list.Add(new Issue
            {
                Id = "adguard", Level = IssueLevel.Warning, Title = "Запущен Adguard",
                Hint = "Adguard может ломать Discord вместе с zapret. Если Discord не работает — выключи Adguard.",
            });
        void Known(string id, string title, Func<string, bool> pred, string hint)
        {
            var found = Matching(pred);
            if (found.Count > 0)
                list.Add(new Issue { Id = id, Level = IssueLevel.Error, Title = title, Hint = hint });
        }
        Known("killer", "Найдены службы Killer", n => n.Contains("Killer", StringComparison.OrdinalIgnoreCase),
              "Killer (сетевые драйверы MSI/Dell) конфликтует с zapret. Удали Killer Control Center или отключи его службы.");
        Known("intel", "Найдена Intel Connectivity Network Service",
              n => n.Contains("Intel", StringComparison.OrdinalIgnoreCase) && n.Contains("Connectivity", StringComparison.OrdinalIgnoreCase) && n.Contains("Network", StringComparison.OrdinalIgnoreCase),
              "Конфликтует с zapret. Отключи её в services.msc.");
        Known("checkpoint", "Найден Check Point",
              n => n.Contains("TracSrvWrapper", StringComparison.OrdinalIgnoreCase) || n.Equals("EPWD", StringComparison.OrdinalIgnoreCase),
              "Check Point конфликтует с zapret. Попробуй удалить его.");
        Known("smartbyte", "Найден SmartByte", n => n.Contains("SmartByte", StringComparison.OrdinalIgnoreCase),
              "SmartByte конфликтует с zapret. Удали или отключи его в services.msc.");

        // --- Файлы и путь
        // целостность файлов zapret (антивирус) — CoreIntegrity, показывает MainWindow с кнопкой «Переустановить»
        // --- Запущено прямо из архива (WinRAR/7-Zip/Проводник распаковывают во временную папку)
        if (RunFromTemp())
            list.Add(new Issue
            {
                Id = "from-archive", Level = IssueLevel.Error,
                Title = "Программа запущена прямо из архива",
                Hint = "Windows удалит эти файлы, как только закроешь архив, — и обход перестанет работать. " +
                       "Распакуй архив в отдельную папку, например C:\\DreddZapret, и запусти оттуда.",
            });
        // --- «Загрузки» часто чистят — вместе с программой пропадает и обход
        else if (InFolder(DownloadsDir()))
            list.Add(new Issue
            {
                Id = "downloads", Level = IssueLevel.Warning,
                Title = "Программа лежит в «Загрузках»",
                Hint = "Её легко удалить при чистке «Загрузок» — вместе с ней пропадёт обход. Перенеси папку с программой, " +
                       "например, в C:\\DreddZapret: сначала выключи «Запускать вместе с Windows», после переноса включи снова.",
            });
        if (Regex.IsMatch(Paths.AppDir, "[а-яА-ЯёЁ]"))
            list.Add(new Issue
            {
                Id = "cyrillic", Level = IssueLevel.Warning, Title = "В пути к программе есть русские буквы",
                Hint = "Иногда из-за этого обход не работает. Если так — перенеси папку, например, в C:\\DreddZapret.",
            });
        var oneDrive = Environment.GetEnvironmentVariable("OneDrive");
        if (!string.IsNullOrEmpty(oneDrive) && Paths.AppDir.StartsWith(oneDrive, StringComparison.OrdinalIgnoreCase))
            list.Add(new Issue
            {
                Id = "onedrive", Level = IssueLevel.Warning, Title = "Программа лежит в OneDrive",
                Hint = "OneDrive может мешать работе. Перенеси папку, например, в C:\\DreddZapret.",
            });

        // --- hosts
        try
        {
            var hosts = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), @"drivers\etc\hosts");
            if (File.Exists(hosts) && File.ReadAllLines(hosts).Any(l =>
                    !l.TrimStart().StartsWith('#') && (l.Contains("youtube.com", StringComparison.OrdinalIgnoreCase) || l.Contains("youtu.be", StringComparison.OrdinalIgnoreCase))))
                list.Add(new Issue
                {
                    Id = "hosts", Level = IssueLevel.Warning, Title = "В файле hosts есть записи YouTube",
                    Hint = "Они могут мешать YouTube. Если видео не грузится — убери строки с youtube.com из hosts.",
                });
        }
        catch { }

        return list.OrderByDescending(i => i.Level).ToList();
    }

    /// <summary>Если discord.com резолвится в 198.18.0.0/15 — это fake-IP режим VPN-клиента.</summary>
    private static string? FakeIpDetected()
    {
        foreach (var host in new[] { "discord.com", "www.youtube.com" })
        {
            try
            {
                foreach (var ip in Dns.GetHostAddresses(host).Where(a => a.AddressFamily == AddressFamily.InterNetwork))
                {
                    var b = ip.GetAddressBytes();
                    if (b[0] == 198 && (b[1] == 18 || b[1] == 19)) return ip.ToString();
                }
            }
            catch { }
        }
        return null;
    }

    public static bool IsVpnAdapter(NetworkInterface n) => VpnAdapter.IsMatch(n.Description) || VpnAdapter.IsMatch(n.Name);

    private static List<string> ActiveVpnAdapters()
    {
        try
        {
            return NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up &&
                            n.NetworkInterfaceType != NetworkInterfaceType.Loopback &&
                            IsVpnAdapter(n))
                .Select(n => n.Name).ToList();
        }
        catch { return new(); }
    }

    private static bool InFolder(string? folder)
    {
        if (string.IsNullOrEmpty(folder)) return false;
        var dir = Path.GetFullPath(Paths.AppDir).TrimEnd('\\') + "\\";
        return dir.StartsWith(Path.GetFullPath(folder).TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);
    }

    private static bool RunFromTemp() =>
        InFolder(Path.GetTempPath()) ||
        Regex.IsMatch(Paths.AppDir, @"\\(Rar\$EX|7z[A-Z0-9]+|Temp1_)", RegexOptions.IgnoreCase);

    /// <summary>Настоящая папка «Загрузки» (её могут перенести на другой диск).</summary>
    private static string? DownloadsDir()
    {
        try
        {
            var downloads = new Guid("374DE290-123F-4565-9164-39C4925E467B");
            if (SHGetKnownFolderPath(downloads, 0, IntPtr.Zero, out var p) == 0)
            {
                try { return Marshal.PtrToStringUni(p); }
                finally { Marshal.FreeCoTaskMem(p); }
            }
        }
        catch { }
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
    }

    [DllImport("shell32.dll")]
    private static extern int SHGetKnownFolderPath([MarshalAs(UnmanagedType.LPStruct)] Guid id, uint flags, IntPtr token, out IntPtr path);

    private static string? ZapretServiceImagePath()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"System\CurrentControlSet\Services\zapret");
            return key?.GetValue("ImagePath") as string;
        }
        catch { return null; }
    }

    /// <summary>Убираем имя пользователя из путей — отчёт уходит в публичный чат.</summary>
    public static string Anonymize(string s)
    {
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrEmpty(profile)) s = s.Replace(profile, "%USERPROFILE%", StringComparison.OrdinalIgnoreCase);
        var user = Environment.UserName;
        if (user.Length > 2) s = Regex.Replace(s, Regex.Escape(user), "<user>", RegexOptions.IgnoreCase);
        return s;
    }

    private static void KillAll(string name)
    {
        foreach (var p in Process.GetProcessesByName(name))
        {
            try { p.Kill(); p.WaitForExit(3000); } catch { }
            p.Dispose();
        }
    }

    private static bool RunQuiet(string file, params string[] args)
    {
        try
        {
            var psi = new ProcessStartInfo(file) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var a in args) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi)!;
            _ = p.StandardOutput.ReadToEndAsync(); _ = p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(15000)) { try { p.Kill(entireProcessTree: true); } catch { } return false; }
            return p.ExitCode == 0;
        }
        catch { return false; }
    }
}
