using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace DreddZapret.Core;

/// <summary>
/// Целы ли файлы zapret. Антивирусы (чаще всего Защитник Windows) считают winws и WinDivert
/// «хакерскими утилитами» и удаляют их или обнуляют — тогда вместо понятной ошибки человек видел
/// «не удалось прочитать команду winws» или «winws завершился сразу».
/// </summary>
public static class CoreIntegrity
{
    private static readonly string[] BinFiles = { "WinDivert.dll", "WinDivert64.sys", "cygwin1.dll" };

    /// <summary>Что сломано (имена файлов). Пусто — всё цело или zapret ещё не ставили.</summary>
    public static List<string> Problems()
    {
        var list = new List<string>();
        if (!Directory.Exists(Paths.CoreDir)) return list;

        if (!Usable(Paths.ServiceBat)) list.Add("service.bat");

        var strategies = Strategies.List();
        if (strategies.Count == 0) list.Add("general*.bat");

        // какой winws нужен стратегиям: в 1.9+ это winws2.exe, в старых — winws.exe
        var exes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var broken = new List<string>();
        foreach (var s in strategies)
        {
            try { exes.Add(Strategies.Build(s).ExeName); }
            catch { broken.Add(s + ".bat"); }
        }
        if (exes.Count == 0 && strategies.Count > 0) exes.Add("winws2.exe");
        if (broken.Count > 0)
            list.Add(broken.Count == strategies.Count ? "все general*.bat" : string.Join(", ", broken.Take(3)) + (broken.Count > 3 ? "…" : ""));

        foreach (var f in exes.Concat(BinFiles))
            if (!Usable(Path.Combine(Paths.BinDir, f))) list.Add(f);

        return list;
    }

    public static bool Damaged => Problems().Count > 0;

    /// <summary>Файл есть и не пустой (антивирус иногда оставляет файл нулевой длины).</summary>
    private static bool Usable(string path)
    {
        try { return new FileInfo(path) is { Exists: true, Length: > 0 }; }
        catch { return false; }
    }

    /// <summary>Текст ошибки от winws/стратегии похож на последствия антивируса?</summary>
    public static bool LooksLikeAvDamage(Exception ex) =>
        ex is FileNotFoundException or DirectoryNotFoundException or InvalidDataException
        || Regex.IsMatch(ex.Message, "winws|WinDivert|не удалось прочитать команду", RegexOptions.IgnoreCase);

    public const string ExclusionHint =
        "Добавь папку с DreddZapret в исключения антивируса, потом нажми «Переустановить».\n" +
        "Защитник Windows: Безопасность Windows → Защита от вирусов и угроз → Управление настройками → " +
        "Исключения → Добавить исключение → Папка.";
}
