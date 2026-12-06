using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace DreddZapret.Core;

/// <summary>Ярлыки и полное удаление программы — то, чего не хватает портативной версии.</summary>
public static class AppShell
{
    private const string LinkName = "DreddZapret.lnk";

    public static string StartMenuLink =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), LinkName);

    public static string DesktopLink =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), LinkName);

    /// <summary>Ярлык в «Пуске»: чтобы программу можно было найти поиском, даже если она скачана в «Загрузки».
    /// Пересоздаём, если exe переложили в другую папку.</summary>
    public static void EnsureStartMenuLink()
    {
        var exe = Environment.ProcessPath;
        if (exe == null) return;
        if (File.Exists(StartMenuLink) && string.Equals(ReadTarget(StartMenuLink), exe, StringComparison.OrdinalIgnoreCase)) return;
        CreateLink(StartMenuLink, exe);
    }

    public static void CreateDesktopLink()
    {
        var exe = Environment.ProcessPath ?? throw new Exception("Не удалось определить путь к программе");
        CreateLink(DesktopLink, exe);
    }

    private static void CreateLink(string lnk, string target)
    {
        var type = Type.GetTypeFromProgID("WScript.Shell") ?? throw new Exception("WScript.Shell недоступен");
        dynamic shell = Activator.CreateInstance(type)!;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(lnk)!);
            dynamic sc = shell.CreateShortcut(lnk);
            sc.TargetPath = target;
            sc.WorkingDirectory = Path.GetDirectoryName(target);
            sc.IconLocation = target + ",0";
            sc.Description = "DreddZapret — Discord, YouTube и Telegram без VPN";
            sc.Save();
        }
        finally { System.Runtime.InteropServices.Marshal.FinalReleaseComObject(shell); }
    }

    private static string? ReadTarget(string lnk)
    {
        try
        {
            var type = Type.GetTypeFromProgID("WScript.Shell");
            if (type == null) return null;
            dynamic shell = Activator.CreateInstance(type)!;
            try { return (string)shell.CreateShortcut(lnk).TargetPath; }
            finally { System.Runtime.InteropServices.Marshal.FinalReleaseComObject(shell); }
        }
        catch { return null; }
    }

    /// <summary>Что удалим — показывается пользователю перед подтверждением.</summary>
    public static IReadOnlyList<string> UninstallItems()
    {
        var exe = Environment.ProcessPath ?? Path.Combine(Paths.AppDir, "DreddZapret.exe");
        return new[]
        {
            exe,
            Path.Combine(Paths.AppDir, "DreddZapret.old.exe"),
            Path.Combine(Paths.AppDir, "DreddZapret.new.exe"),
            Paths.CoreDir,
            Paths.CoreDir + ".old",
            TelegramProxy.Dir,
            Paths.ConfigFile,
            Path.Combine(Paths.AppDir, "zapretdredd.json"),
        };
    }

    /// <summary>PowerShell: дождаться выхода программы, удалить только перечисленное, папку — только если опустела.</summary>
    public static string CleanupScript(int pid, IEnumerable<string> items, string appDir)
    {
        static string Q(string s) => "'" + s.Replace("'", "''") + "'";
        var list = string.Join(",", items.Select(Q));
        var dir = Q(appDir.TrimEnd('\\'));
        return
            $"try {{ Wait-Process -Id {pid} -Timeout 30 -ErrorAction SilentlyContinue }} catch {{}}\n" +
            "Start-Sleep -Seconds 1\n" +
            $"foreach ($x in @({list})) {{ for ($i = 0; $i -lt 5 -and (Test-Path -LiteralPath $x); $i++) {{ Remove-Item -LiteralPath $x -Recurse -Force -ErrorAction SilentlyContinue; if (Test-Path -LiteralPath $x) {{ Start-Sleep -Milliseconds 700 }} }} }}\n" +
            $"if ((Test-Path -LiteralPath {dir}) -and -not (Get-ChildItem -LiteralPath {dir} -Force)) {{ Remove-Item -LiteralPath {dir} -Force -ErrorAction SilentlyContinue }}\n";
    }

    /// <summary>
    /// Полное удаление: службы, Telegram-прокси, автозапуск, ярлыки — сразу;
    /// файлы — отдельным скрытым PowerShell после выхода программы (запущенный exe сам себя не удалит).
    /// Удаляется только своё; чужие файлы в папке не трогаем, саму папку убираем, только если она опустела.
    /// </summary>
    public static async Task UninstallAsync(IProgress<string> log)
    {
        log.Report("Останавливаю обход и удаляю службы…");
        await ZapretRunner.RemoveServicesAsync();
        await ZapretRunner.StopAllAsync();

        log.Report("Убираю TG WS Proxy…");
        try { await TelegramProxy.StopAsync(); TelegramProxy.SetAutostart(false); } catch { }

        foreach (var l in new[] { StartMenuLink, DesktopLink })
        {
            try { if (File.Exists(l)) File.Delete(l); } catch { }
        }

        var script = CleanupScript(Environment.ProcessId, UninstallItems(), Paths.AppDir);
        var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));

        Process.Start(new ProcessStartInfo("powershell.exe",
            $"-NoProfile -NonInteractive -WindowStyle Hidden -ExecutionPolicy Bypass -EncodedCommand {encoded}")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = Path.GetTempPath(), // иначе папка программы будет «занята»
        });
    }
}
