using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace DreddZapret.Core;

public sealed record StrategyCommand(string ExeName, string Arguments);

/// <summary>
/// Стратегии = general*.bat из релиза. Мы не запускаем батник, а вытаскиваем из него
/// командную строку winws так же, как это делает service.bat при установке службы.
/// </summary>
public static class Strategies
{
    public static List<string> List()
    {
        if (!Directory.Exists(Paths.CoreDir)) return new();
        return Directory.GetFiles(Paths.CoreDir, "*.bat")
            .Select(Path.GetFileNameWithoutExtension)
            .Where(n => n != null && !n.StartsWith("service", StringComparison.OrdinalIgnoreCase))
            .Select(n => n!)
            .OrderBy(n => Regex.Replace(n, @"\d+", m => m.Value.PadLeft(8, '0')), StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public static StrategyCommand Build(string strategyName)
    {
        var bat = Path.Combine(Paths.CoreDir, strategyName + ".bat");
        if (!File.Exists(bat)) throw new FileNotFoundException($"Нет стратегии «{strategyName}»");

        var (gf, gfTcp, gfUdp) = ZapretSettings.GameFilterVars();
        var (ytOpt, ytProfile) = ZapretSettings.YoutubeWsVars();

        var sb = new StringBuilder("--chdir");
        string? exe = null;
        int capture = 0;

        foreach (var rawLine in File.ReadAllLines(bat))
        {
            // for /f пропускает пустые строки и срезает ведущие пробелы
            var line = rawLine.TrimStart();
            if (line.Length == 0) continue;

            if (capture == 0)
            {
                if (!line.StartsWith("start ", StringComparison.OrdinalIgnoreCase)) continue;
                var m = Regex.Match(line, @"(winws2?\.exe)""", RegexOptions.IgnoreCase);
                if (!m.Success) continue;
                exe = m.Groups[1].Value;
                line = line[(m.Index + m.Length)..];
                capture = 1;
            }

            if (line.EndsWith("^")) line = line[..^1];
            else capture = 2;

            line = line.Trim()
                .Replace("%BIN%", ".\\")
                .Replace("%LISTS%", "..\\lists\\")
                .Replace("%LUA%", "..\\lua\\")
                .Replace("%GameFilterTCP%", gfTcp)
                .Replace("%GameFilterUDP%", gfUdp)
                .Replace("%GameFilter%", gf)
                .Replace("%YoutubeWSOptions%", ytOpt)
                .Replace("%YoutubeWSProfile%", ytProfile);

            if (line.Length > 0) sb.Append(' ').Append(line);
            if (capture == 2) break;
        }

        if (capture != 2 || exe == null)
            throw new InvalidDataException($"Не удалось прочитать команду winws из «{strategyName}.bat»");

        return new StrategyCommand(exe, sb.ToString());
    }
}
