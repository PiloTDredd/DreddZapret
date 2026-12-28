using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

namespace DreddZapret.Core;

/// <summary>Решения для быстрого подбора и самолечения: что пробовать, в каком порядке и можно ли сейчас.</summary>
public static class SelfHeal
{
    /// <summary>Сколько стратегий пробует самолечение: дольше моргать связью без спроса не стоит.</summary>
    public const int MaxCandidates = 5;

    /// <summary>Сначала те, что работали в прошлый раз, потом непроверенные, потом нерабочие.</summary>
    public static List<string> Order(IEnumerable<string> all, IReadOnlyDictionary<string, StrategyScore> scores) =>
        all.OrderBy(n => Rank(scores.GetValueOrDefault(n)))
            .ThenByDescending(n => scores.GetValueOrDefault(n)?.Ok ?? 0)
            .ThenBy(n => scores.GetValueOrDefault(n)?.AvgMs ?? 0)
            .ToList(); // сортировка устойчивая: непроверенные остаются в порядке списка

    /// <summary>Кандидаты на замену: без текущей и без тех, что недавно не прошли проверку.</summary>
    public static List<string> Candidates(IEnumerable<string> all, IReadOnlyDictionary<string, StrategyScore> scores, string? current) =>
        Order(all.Where(n => n != current && Rank(scores.GetValueOrDefault(n)) <= 1), scores).Take(MaxCandidates).ToList();

    /// <summary>Сколько помним неудачу. Провайдер меняет блокировки: нерабочая месяц назад могла ожить.</summary>
    public static readonly TimeSpan FailureMemory = TimeSpan.FromDays(7);

    /// <summary>0 — работала, 1 — не проверялась (или неудача давняя), 2 — не работает, 3 — не запускается.</summary>
    private static int Rank(StrategyScore? s) =>
        s == null ? 1 : s.Works ? 0 : DateTime.Now - s.At > FailureMemory ? 1 : s.StartFailed ? 3 : 2;

    /// <summary>Интернет вообще есть? Адреса, которые открываются и без обхода.</summary>
    public static async Task<bool> InternetAliveAsync()
    {
        using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false })
            { Timeout = TimeSpan.FromSeconds(6) };
        var tries = new[] { "https://ya.ru", "https://www.microsoft.com" }.Select(async url =>
        {
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Head, url);
                using var resp = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead);
                return true;
            }
            catch { return false; }
        });
        return (await Task.WhenAll(tries)).Any(ok => ok);
    }

    [DllImport("shell32.dll")]
    private static extern int SHQueryUserNotificationState(out int state);

    /// <summary>На экране игра, фильм или презентация во весь экран — перезапускать обход сейчас нельзя.</summary>
    public static bool FullscreenBusy()
    {
        // 2 — приложение во весь экран, 3 — игра в эксклюзивном режиме, 4 — презентация
        try { return SHQueryUserNotificationState(out var s) == 0 && s is (2 or 3 or 4); }
        catch { return false; }
    }
}
