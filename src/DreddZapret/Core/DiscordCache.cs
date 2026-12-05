using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;

namespace DreddZapret.Core;

/// <summary>Очистка кэша Discord — как в service.bat (Flowseal): закрыть клиент и удалить Cache/Code Cache/GPUCache.</summary>
public static class DiscordCache
{
    private static readonly (string Exe, string Folder)[] Clients =
    {
        ("Discord", "discord"),
        ("DiscordPTB", "discordptb"),
        ("DiscordCanary", "discordcanary"),
        ("DiscordDevelopment", "discorddevelopment"),
    };

    /// <summary>Возвращает строки для лога. Пустой список — Discord не найден.</summary>
    public static List<string> Clear()
    {
        var log = new List<string>();
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        foreach (var (exe, folder) in Clients)
        {
            var dir = Path.Combine(appData, folder);
            if (!Directory.Exists(dir)) continue;

            foreach (var p in Process.GetProcessesByName(exe))
            {
                try { p.Kill(); p.WaitForExit(5000); } catch { }
                p.Dispose();
            }

            int removed = 0;
            foreach (var sub in new[] { "Cache", "Code Cache", "GPUCache" })
            {
                var path = Path.Combine(dir, sub);
                if (!Directory.Exists(path)) continue;
                try { Directory.Delete(path, true); removed++; }
                catch (Exception ex) { log.Add($"{exe}: не удалось удалить {sub} ({ex.Message})"); }
            }
            log.Add($"{exe}: кэш очищен ({removed} папки)");
        }
        return log;
    }
}
