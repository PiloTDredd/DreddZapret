using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace DreddZapret.Core;

/// <summary>Чужая оболочка zapret / GoodbyeDPI: что именно нашли и как это выключить.</summary>
public sealed class OtherShell
{
    public string Name { get; set; } = "";
    public List<int> Pids { get; } = new();
    public List<string> Services { get; } = new();
    /// <summary>(куст HKCU/HKLM, подключ Run, имя значения)</summary>
    public List<(RegistryKey Hive, string RunKey, string Value)> RunEntries { get; } = new();
    public List<string> StartupFiles { get; } = new();
    public List<string> Tasks { get; } = new();

    public bool Running => Pids.Count > 0;
    public bool Autostart => Services.Count + RunEntries.Count + StartupFiles.Count + Tasks.Count > 0;
}

/// <summary>
/// Поиск других оболочек (Zapret-Zen, UnblockPro, Zapret GUI, NetFix, goodbyeDPI-UI…). Названий служб
/// у них не узнать заранее, поэтому ищем по признакам: процесс-родитель чужого winws, известные имена exe,
/// а также службы, автозагрузка и задачи планировщика, которые запускают winws/GoodbyeDPI не из нашей папки.
/// Выключаем обратимо: процессы закрываем, службу — «Отключена», автозагрузку — как Диспетчер задач,
/// задачу планировщика — «Отключена». Ничего не удаляем.
/// </summary>
public static class OtherShells
{
    /// <summary>Известные оболочки (имя процесса без .exe).</summary>
    private static readonly Regex KnownExe = new(
        @"^(zapret[_ -]?zen|zapret[_ -]?hub|unblock[_ -]?pro|zapret[_ -]?gui(\.service)?|netfix|zapret[_ -]?control|" +
        @"zapret2(-svc|-supervisor)?|goodbyedpi[_ -]?ui|cdpiui|zapret[_ -]?launcher)$",
        RegexOptions.IgnoreCase);

    /// <summary>Команда, по которой видно, что это обход (для служб, автозагрузки и задач).</summary>
    private static readonly Regex BypassCommand = new(
        @"winws2?\.exe|goodbyedpi|zapret[_ -]?zen|zapret[_ -]?hub|unblock[_ -]?pro|zapret[_ -]?gui|netfix|" +
        @"zapret[_ -]?control|zapret2|cdpiui|\\zapret[^\\]*\\.*\.(bat|cmd)",
        RegexOptions.IgnoreCase);

    private static readonly string[] RunKeys =
    {
        @"Software\Microsoft\Windows\CurrentVersion\Run",
        @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Run",
    };

    /// <summary>Наше — не трогаем: папка программы, служба «zapret» с нашим winws, TG WS Proxy.</summary>
    private static bool IsOurs(string text)
    {
        var appDir = Path.GetFullPath(Paths.AppDir).TrimEnd('\\');
        return text.Contains(appDir, StringComparison.OrdinalIgnoreCase)
               || text.Contains("DreddZapret", StringComparison.OrdinalIgnoreCase);
    }

    public static List<OtherShell> Find()
    {
        var found = new Dictionary<string, OtherShell>(StringComparer.OrdinalIgnoreCase);
        OtherShell Get(string name) =>
            found.TryGetValue(name, out var s) ? s : found[name] = new OtherShell { Name = name };

        FindProcesses(Get);
        FindServices(Get);
        FindRunEntries(Get);
        FindStartupFolder(Get);
        FindTasks(Get);
        return found.Values.ToList();
    }

    // ---------- процессы ----------

    private static void FindProcesses(Func<string, OtherShell> get)
    {
        var parents = ParentMap();
        foreach (var p in Process.GetProcesses())
        {
            using (p)
            {
                string? path = null;
                try { path = p.MainModule?.FileName; } catch { }
                if (path != null && IsOurs(path)) continue;

                if (KnownExe.IsMatch(p.ProcessName))
                {
                    get(DisplayName(path, p.ProcessName)).Pids.Add(p.Id);
                    continue;
                }
                // чужой winws: виноват тот, кто его запустил (если это не служба/консоль)
                if (path != null && Regex.IsMatch(p.ProcessName, "^winws2?$", RegexOptions.IgnoreCase)
                    && parents.TryGetValue(p.Id, out var ppid))
                {
                    try
                    {
                        using var parent = Process.GetProcessById(ppid);
                        if (parent.ProcessName is "services" or "cmd" or "conhost" or "powershell" or "explorer" or "svchost") continue;
                        string? pp = null;
                        try { pp = parent.MainModule?.FileName; } catch { }
                        if (pp != null && IsOurs(pp)) continue;
                        var shell = get(DisplayName(pp, parent.ProcessName));
                        if (!shell.Pids.Contains(parent.Id)) shell.Pids.Add(parent.Id);
                    }
                    catch { }
                }
            }
        }
    }

    private static string DisplayName(string? path, string fallback)
    {
        try
        {
            if (path != null)
            {
                var v = FileVersionInfo.GetVersionInfo(path);
                var n = !string.IsNullOrWhiteSpace(v.ProductName) ? v.ProductName : v.FileDescription;
                if (!string.IsNullOrWhiteSpace(n) && n.Length < 40) return n.Trim();
            }
        }
        catch { }
        return fallback;
    }

    // ---------- службы ----------

    private static void FindServices(Func<string, OtherShell> get)
    {
        try
        {
            using var root = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services");
            if (root == null) return;
            foreach (var name in root.GetSubKeyNames())
            {
                // WinDivert — общий драйвер, им же пользуемся мы; «zapret» и GoodbyeDPI ловит Diagnostics
                if (name.StartsWith("WinDivert", StringComparison.OrdinalIgnoreCase)) continue;
                if (name is "zapret" or "GoodbyeDPI" or "discordfix_zapret" or "winws1" or "winws2") continue;
                using var k = root.OpenSubKey(name);
                if (k?.GetValue("ImagePath") is not string image) continue;
                if (!BypassCommand.IsMatch(image) || IsOurs(image)) continue;
                if (k.GetValue("Start") is int start && start == 4) continue; // уже отключена
                var display = k.GetValue("DisplayName") as string;
                get(string.IsNullOrWhiteSpace(display) || display.StartsWith('@') ? name : display).Services.Add(name);
            }
        }
        catch { }
    }

    // ---------- автозагрузка ----------

    private static void FindRunEntries(Func<string, OtherShell> get)
    {
        foreach (var hive in new[] { Registry.CurrentUser, Registry.LocalMachine })
            foreach (var path in RunKeys)
            {
                try
                {
                    using var k = hive.OpenSubKey(path);
                    if (k == null) continue;
                    foreach (var v in k.GetValueNames())
                    {
                        if (k.GetValue(v) is not string cmd || !BypassCommand.IsMatch(cmd + " " + v) || IsOurs(cmd)) continue;
                        if (v.Equals("TgWsProxy", StringComparison.OrdinalIgnoreCase)) continue;
                        if (StartupDisabled(hive, path.Contains("WOW6432Node") ? "Run32" : "Run", v)) continue;
                        get(v).RunEntries.Add((hive, path, v));
                    }
                }
                catch { }
            }
    }

    private static void FindStartupFolder(Func<string, OtherShell> get)
    {
        foreach (var folder in new[] { Environment.SpecialFolder.Startup, Environment.SpecialFolder.CommonStartup })
        {
            try
            {
                var dir = Environment.GetFolderPath(folder);
                if (!Directory.Exists(dir)) continue;
                foreach (var f in Directory.GetFiles(dir))
                {
                    var file = Path.GetFileName(f);
                    // ярлык — бинарный, но путь к цели в нём хранится строкой: хватит поиска по тексту
                    string text;
                    try
                    {
                        var bytes = File.ReadAllBytes(f);
                        text = file + " " + System.Text.Encoding.Unicode.GetString(bytes) + " " + System.Text.Encoding.Latin1.GetString(bytes);
                    }
                    catch { text = file; }
                    if (!BypassCommand.IsMatch(text) || IsOurs(text)) continue;
                    var hive = folder == Environment.SpecialFolder.Startup ? Registry.CurrentUser : Registry.LocalMachine;
                    if (StartupDisabled(hive, "StartupFolder", file)) continue;
                    get(Path.GetFileNameWithoutExtension(f)).StartupFiles.Add(f);
                }
            }
            catch { }
        }
    }

    private static void FindTasks(Func<string, OtherShell> get)
    {
        try
        {
            var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "Tasks");
            foreach (var f in Directory.EnumerateFiles(root, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true }))
            {
                string xml;
                try { xml = File.ReadAllText(f); } catch { continue; }
                var commands = Regex.Matches(xml, @"<(Command|Arguments)>(.*?)</\1>", RegexOptions.Singleline)
                    .Select(m => m.Groups[2].Value).ToList();
                var all = string.Join(" ", commands);
                if (commands.Count == 0 || !BypassCommand.IsMatch(all) || IsOurs(all)) continue;
                // задача уже отключена (<Enabled>false</Enabled> в <Settings>)
                if (Regex.IsMatch(xml, @"<Settings>(?:(?!</Settings>).)*<Enabled>\s*false\s*</Enabled>",
                        RegexOptions.Singleline | RegexOptions.IgnoreCase)) continue;
                var name = "\\" + Path.GetRelativePath(root, f);
                get(Path.GetFileName(f)).Tasks.Add(name);
            }
        }
        catch { }
    }

    /// <summary>Автозагрузку выключают в Диспетчере задач: StartupApproved, первый байт 3 = выключено.</summary>
    private static bool StartupDisabled(RegistryKey hive, string kind, string value)
    {
        try
        {
            using var k = hive.OpenSubKey($@"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\{kind}");
            return k?.GetValue(value) is byte[] { Length: > 0 } b && (b[0] & 1) == 1;
        }
        catch { return false; }
    }

    // ---------- выключение ----------

    public static void Disable(IEnumerable<OtherShell> shells)
    {
        foreach (var s in shells)
        {
            foreach (var pid in s.Pids)
            {
                try { using var p = Process.GetProcessById(pid); p.Kill(entireProcessTree: true); p.WaitForExit(3000); }
                catch { }
            }
            foreach (var svc in s.Services)
            {
                Run("sc.exe", "stop", svc);
                Run("sc.exe", "config", svc, "start=", "disabled");
            }
            foreach (var (hive, key, value) in s.RunEntries)
                ApproveStartup(hive, key.Contains("WOW6432Node") ? "Run32" : "Run", value, enabled: false);
            foreach (var f in s.StartupFiles)
                ApproveStartup(f.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.Startup), StringComparison.OrdinalIgnoreCase)
                    ? Registry.CurrentUser : Registry.LocalMachine, "StartupFolder", Path.GetFileName(f), enabled: false);
            foreach (var t in s.Tasks)
            {
                Run("schtasks.exe", "/End", "/TN", t);
                Run("schtasks.exe", "/Change", "/TN", t, "/Disable");
            }
        }
        // их winws, оставшиеся без хозяина (наш не трогаем)
        foreach (var name in new[] { "winws", "winws2" })
            foreach (var p in Process.GetProcessesByName(name))
                using (p)
                {
                    string? path = null;
                    try { path = p.MainModule?.FileName; } catch { }
                    if (path == null || IsOurs(path)) continue;
                    try { p.Kill(); p.WaitForExit(3000); } catch { }
                }
    }

    /// <summary>Как кнопка «Отключить» в Диспетчере задач (включить обратно можно там же).</summary>
    private static void ApproveStartup(RegistryKey hive, string kind, string value, bool enabled)
    {
        try
        {
            using var k = hive.CreateSubKey($@"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\{kind}");
            var data = new byte[12];
            data[0] = (byte)(enabled ? 2 : 3);
            if (!enabled) BitConverter.GetBytes(DateTime.UtcNow.ToFileTimeUtc()).CopyTo(data, 4);
            k.SetValue(value, data, RegistryValueKind.Binary);
        }
        catch { }
    }

    private static void Run(string file, params string[] args)
    {
        try
        {
            var psi = new ProcessStartInfo(file) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var a in args) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi)!;
            _ = p.StandardOutput.ReadToEndAsync(); _ = p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(15000)) try { p.Kill(true); } catch { }
        }
        catch { }
    }

    // ---------- родитель процесса (Toolhelp) ----------

    private static Dictionary<int, int> ParentMap()
    {
        var map = new Dictionary<int, int>();
        var snap = CreateToolhelp32Snapshot(0x2 /* TH32CS_SNAPPROCESS */, 0);
        if (snap == IntPtr.Zero || snap == new IntPtr(-1)) return map;
        try
        {
            var e = new PROCESSENTRY32 { dwSize = (uint)Marshal.SizeOf<PROCESSENTRY32>() };
            if (Process32First(snap, ref e))
                do map[(int)e.th32ProcessID] = (int)e.th32ParentProcessID;
                while (Process32Next(snap, ref e));
        }
        finally { CloseHandle(snap); }
        return map;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct PROCESSENTRY32
    {
        public uint dwSize, cntUsage, th32ProcessID;
        public IntPtr th32DefaultHeapID;
        public uint th32ModuleID, cntThreads, th32ParentProcessID;
        public int pcPriClassBase;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szExeFile;
    }

    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint pid);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "Process32FirstW")] private static extern bool Process32First(IntPtr snap, ref PROCESSENTRY32 e);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "Process32NextW")] private static extern bool Process32Next(IntPtr snap, ref PROCESSENTRY32 e);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr h);
}
