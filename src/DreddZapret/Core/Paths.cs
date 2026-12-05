using System;
using System.IO;

namespace DreddZapret.Core;

/// <summary>Пути. Приложение портативное: всё лежит рядом с exe.</summary>
public static class Paths
{
    public static string AppDir { get; } = AppContext.BaseDirectory;

    /// <summary>Сюда распаковывается релиз flowseal/zapret-discord-youtube.</summary>
    public static string CoreDir => Path.Combine(AppDir, "zapret");
    public static string BinDir => Path.Combine(CoreDir, "bin");
    public static string ListsDir => Path.Combine(CoreDir, "lists");
    public static string UtilsDir => Path.Combine(CoreDir, "utils");
    public static string ServiceBat => Path.Combine(CoreDir, "service.bat");

    public static string ConfigFile => Path.Combine(AppDir, "dreddzapret.json");

    public static bool CoreInstalled =>
        File.Exists(ServiceBat) && Directory.Exists(BinDir);
}
