using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace DreddZapret.Core;

public sealed record TargetResult(string Name, string Group, bool Ok, double Ms);

public sealed record TestResult(string Strategy, TargetResult[] Targets, bool StartFailed = false)
{
    public int Ok => Targets.Count(t => t.Ok);
    public int Total => Targets.Length;
    public double AvgMs => Ok > 0 ? Targets.Where(t => t.Ok).Average(t => t.Ms) : 0;
    public string Failed => string.Join(", ", Targets.Where(t => !t.Ok).Select(t => t.Name));

    /// <summary>Сервис считается рабочим, если не открылось максимум 1 из его адресов.</summary>
    public static bool Works((int Ok, int Total) g) => g.Total > 0 && g.Total - g.Ok <= 1;

    public bool AllWork => Works(Group(Tester.Discord)) && Works(Group(Tester.YouTube));

    public (int Ok, int Total) Group(string group)
    {
        var g = Targets.Where(t => t.Group == group).ToList();
        return (g.Count(t => t.Ok), g.Count);
    }
}

/// <summary>
/// Проверка связи и автоподбор. Тело ответа читается до 64 КБ, чтобы поймать блокировку
/// «после 16–20 КБ», когда DPI пропускает только начало соединения.
/// </summary>
public static class Tester
{
    public const string Discord = "Discord";
    public const string YouTube = "YouTube";

    public static readonly (string Name, string Url, string Group)[] Targets =
    {
        ("Discord",         "https://discord.com",                Discord),
        ("Discord Gateway", "https://gateway.discord.gg",         Discord),
        ("Discord CDN",     "https://cdn.discordapp.com",         Discord),
        ("YouTube",         "https://www.youtube.com",            YouTube),
        ("YouTube Img",     "https://i.ytimg.com",                YouTube),
        ("GoogleVideo",     "https://redirector.googlevideo.com", YouTube),
    };

    private const int BodyLimit = 64 * 1024;
    private static readonly TimeSpan PerTargetTimeout = TimeSpan.FromSeconds(6);

    public static async Task<List<TestResult>> RunAllAsync(
        IReadOnlyList<string> strategies, IProgress<string> log, IProgress<double> progress, CancellationToken ct)
    {
        var results = new List<TestResult>();
        for (int i = 0; i < strategies.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var name = strategies[i];
            progress.Report((double)i / strategies.Count);
            log.Report($"[{i + 1}/{strategies.Count}] {name}…");

            await ZapretRunner.StopAllAsync();
            try
            {
                await Task.Run(() => ZapretRunner.StartProcess(name), ct);
            }
            catch (Exception ex)
            {
                log.Report($"   не запустилась: {ex.Message}");
                results.Add(new TestResult(name, Targets.Select(t => new TargetResult(t.Name, t.Group, false, 0)).ToArray(), StartFailed: true));
                continue;
            }

            await Task.Delay(1500, ct); // даём winws подняться
            var r = await TestOnceAsync(name, ct, retryFailed: false); // первый круг — быстро, без повторов
            results.Add(r);
            log.Report($"   {r.Ok}/{r.Total} ок, {r.AvgMs:0} мс" + (r.Failed.Length > 0 ? $"  (не прошло: {r.Failed})" : ""));
        }
        // Второй круг для лидеров: один прогон шумный, сеть может моргнуть.
        var leaders = results.Where(r => r.Ok > 0)
            .OrderByDescending(r => r.Ok).ThenBy(r => r.AvgMs)
            .Take(RecheckCount).ToList();
        var final = results.ToDictionary(r => r.Strategy, r => (First: r, Second: (TestResult?)null));
        if (leaders.Count > 1)
        {
            log.Report($"Перепроверяю {leaders.Count} лучших…");
            foreach (var lead in leaders)
            {
                ct.ThrowIfCancellationRequested();
                await ZapretRunner.StopAllAsync();
                try { await Task.Run(() => ZapretRunner.StartProcess(lead.Strategy), ct); }
                catch { continue; }
                await Task.Delay(1500, ct);
                var again = await TestOnceAsync(lead.Strategy, ct);
                final[lead.Strategy] = (lead, again);
                log.Report($"   {lead.Strategy}: {lead.Ok}/{lead.Total} → {again.Ok}/{again.Total}, {again.AvgMs:0} мс");
            }
        }
        await ZapretRunner.StopAllAsync();
        progress.Report(1);

        // Рейтинг: сумма успехов за оба прогона, потом скорость.
        // Для лидеров возвращаем более свежий (второй) результат.
        return final.Values
            .OrderByDescending(v => v.First.Ok + (v.Second?.Ok ?? v.First.Ok))
            .ThenBy(v => v.Second?.AvgMs ?? v.First.AvgMs)
            .Select(v => v.Second ?? v.First)
            .ToList();
    }

    private const int RecheckCount = 4;

    /// <param name="retryFailed">
    /// Не ответившие адреса проверить ещё раз на свежем соединении: на нестабильной сети
    /// один случайный таймаут не должен красить сервис в красный.
    /// </param>
    public static async Task<TestResult> TestOnceAsync(string strategy, CancellationToken ct = default, bool retryFailed = true)
    {
        var first = await ProbeAsync(Targets, ct);
        if (!retryFailed || first.All(t => t.Ok)) return new TestResult(strategy, first);

        var failed = Targets.Where(t => first.Any(f => f.Name == t.Name && !f.Ok)).ToArray();
        var second = await ProbeAsync(failed, ct);
        var merged = first.Select(f => f.Ok ? f : second.FirstOrDefault(x => x.Name == f.Name) ?? f).ToArray();
        return new TestResult(strategy, merged);
    }

    private static async Task<TargetResult[]> ProbeAsync((string Name, string Url, string Group)[] targets, CancellationToken ct)
    {
        // новый handler на каждый прогон — без переиспользования соединений
        using var handler = new SocketsHttpHandler
        {
            PooledConnectionLifetime = TimeSpan.Zero,
            AllowAutoRedirect = false,
            AutomaticDecompression = DecompressionMethods.None,
            ConnectTimeout = PerTargetTimeout,
        };
        using var http = new HttpClient(handler) { Timeout = PerTargetTimeout };
        http.DefaultRequestHeaders.UserAgent.ParseAdd(
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/130.0 Safari/537.36");

        var tasks = targets.Select(async t =>
        {
            var sw = Stopwatch.StartNew();
            // Общий таймаут на всё: и заголовки, и чтение тела. HttpClient.Timeout с ResponseHeadersRead
            // покрывает только заголовки — а DPI любит «подвесить» соединение посреди ответа.
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(PerTargetTimeout + TimeSpan.FromSeconds(2));
            try
            {
                using var resp = await http.GetAsync(t.Url, HttpCompletionOption.ResponseHeadersRead, limit.Token);
                await using var body = await resp.Content.ReadAsStreamAsync(limit.Token);
                var buf = new byte[8192];
                int total = 0, n;
                while (total < BodyLimit && (n = await body.ReadAsync(buf, limit.Token)) > 0) total += n;
                return new TargetResult(t.Name, t.Group, true, sw.Elapsed.TotalMilliseconds);
            }
            catch when (!ct.IsCancellationRequested)
            {
                return new TargetResult(t.Name, t.Group, false, sw.Elapsed.TotalMilliseconds);
            }
        }).ToArray();

        return await Task.WhenAll(tasks);
    }
}
