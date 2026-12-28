using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Threading;
using System.Threading.Tasks;

namespace DreddZapret.Core;

public sealed record TargetResult(string Name, string Group, bool Ok, double Ms, string? Error = null);

public sealed record TestResult(string Strategy, TargetResult[] Targets, bool StartFailed = false)
{
    public int Ok => Targets.Count(t => t.Ok);
    public int Total => Targets.Length;
    public double AvgMs => Ok > 0 ? Targets.Where(t => t.Ok).Average(t => t.Ms) : 0;
    public string Failed => string.Join(", ", Targets.Where(t => !t.Ok).Select(t => t.Name));

    /// <summary>
    /// Сервис работает, если открылись все его ключевые адреса (<see cref="Tester.Critical"/>),
    /// а из остальных не открылось максимум 1.
    /// </summary>
    public bool Works(string group)
    {
        var g = Targets.Where(t => t.Group == group).ToList();
        return g.Count > 0 && g.Count(t => !t.Ok) <= 1 && g.All(t => t.Ok || !Tester.Critical.Contains(t.Name));
    }

    public bool AllWork => Works(Tester.Discord) && Works(Tester.YouTube);

    public (int Ok, int Total) Group(string group)
    {
        var g = Targets.Where(t => t.Group == group).ToList();
        return (g.Count(t => t.Ok), g.Count);
    }
}

/// <summary>
/// Проверка связи и автоподбор. Адреса — как в utils/targets.txt у Flowseal.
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
        ("Discord Updates", "https://updates.discord.com",        Discord),
        ("YouTube",         "https://www.youtube.com",            YouTube),
        ("youtu.be",        "https://youtu.be",                   YouTube),
        ("YouTube Img",     "https://i.ytimg.com",                YouTube),
        ("GoogleVideo",     "https://redirector.googlevideo.com", YouTube),
    };

    /// <summary>Без этих адресов сервиса нет: Discord не подключится без Gateway, видео не пойдёт без GoogleVideo.</summary>
    public static readonly string[] Critical = { "Discord", "Discord Gateway", "YouTube", "GoogleVideo" };

    private static readonly TimeSpan PerTargetTimeout = TimeSpan.FromSeconds(6);

    /// <summary>Чем запускать и проверять стратегии. Подменяется в тестах, чтобы не трогать сеть и winws.</summary>
    public sealed record Runner(Func<string, CancellationToken, Task> Start, Func<Task> Stop,
        Func<string, CancellationToken, bool, Task<TestResult>> Probe, TimeSpan Settle);

    private static readonly Runner Real = new(
        (name, ct) => Task.Run(() => ZapretRunner.StartProcess(name), ct),
        ZapretRunner.StopAllAsync, TestOnceAsync, TimeSpan.FromMilliseconds(1500));

    /// <param name="stopAtFirst">
    /// Быстрый режим: остановиться на первой стратегии, с которой оба сервиса открылись дважды подряд.
    /// Она будет первой в результатах. Если такой нет — обычный полный перебор.
    /// </param>
    public static async Task<List<TestResult>> RunAllAsync(
        IReadOnlyList<string> strategies, IProgress<string> log, IProgress<double> progress, CancellationToken ct,
        bool stopAtFirst = false, Runner? runner = null)
    {
        var run = runner ?? Real;
        var results = new List<TestResult>();
        for (int i = 0; i < strategies.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var name = strategies[i];
            progress.Report((double)i / strategies.Count);
            log.Report($"[{i + 1}/{strategies.Count}] {name}…");

            await run.Stop();
            try
            {
                await run.Start(name, ct);
            }
            catch (Exception ex)
            {
                log.Report($"   не запустилась: {ex.Message}");
                results.Add(new TestResult(name, Targets.Select(t => new TargetResult(t.Name, t.Group, false, 0)).ToArray(), StartFailed: true));
                continue;
            }

            await Task.Delay(run.Settle, ct); // даём winws подняться
            var r = await run.Probe(name, ct, false); // первый круг — быстро, без повторов
            results.Add(r);
            log.Report($"   {r.Ok}/{r.Total} ок, {r.AvgMs:0} мс" + (r.Failed.Length > 0 ? $"  (не прошло: {r.Failed})" : ""));

            if (!stopAtFirst || !r.AllWork) continue;
            var confirm = await run.Probe(name, ct, false);
            results[^1] = confirm;
            log.Report($"   ещё раз: {confirm.Ok}/{confirm.Total} ок, {confirm.AvgMs:0} мс");
            if (!confirm.AllWork) continue;
            await run.Stop();
            progress.Report(1);
            results.RemoveAt(results.Count - 1);
            results.Insert(0, confirm);
            return results;
        }
        // Второй круг для лидеров: один прогон шумный, сеть может моргнуть.
        var leaders = results.Where(r => r.Ok > 0)
            .OrderByDescending(r => r.AllWork).ThenByDescending(r => r.Ok).ThenBy(r => r.AvgMs)
            .Take(RecheckCount).ToList();
        var final = results.ToDictionary(r => r.Strategy, r => (First: r, Second: (TestResult?)null));
        if (leaders.Count > 1)
        {
            log.Report($"Перепроверяю {leaders.Count} лучших…");
            foreach (var lead in leaders)
            {
                ct.ThrowIfCancellationRequested();
                await run.Stop();
                try { await run.Start(lead.Strategy, ct); }
                catch { continue; }
                await Task.Delay(run.Settle, ct);
                var again = await run.Probe(lead.Strategy, ct, true);
                final[lead.Strategy] = (lead, again);
                log.Report($"   {lead.Strategy}: {lead.Ok}/{lead.Total} → {again.Ok}/{again.Total}, {again.AvgMs:0} мс");
            }
        }
        await run.Stop();
        progress.Report(1);

        // Рейтинг: сначала те, где работают оба сервиса, потом сумма успехов за оба прогона, потом скорость.
        // Для лидеров возвращаем более свежий (второй) результат.
        return final.Values
            .OrderByDescending(v => (v.Second ?? v.First).AllWork)
            .ThenByDescending(v => v.First.Ok + (v.Second?.Ok ?? v.First.Ok))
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
        // Как Flowseal (utils/test zapret.ps1): мимо системного прокси, только заголовки (HEAD),
        // отдельно TLS 1.2 и TLS 1.3. Адрес открылся, если хоть одна попытка получила ответ с любым HTTP-кодом.
        // Тело не читаем: на YouTube это давало ложные «не работает» на всех стратегиях.
        using var tls12 = NewHttp(SslProtocols.Tls12);
        using var tls13 = NewHttp(SslProtocols.Tls13);

        var tasks = targets.Select(async t =>
        {
            var a = HeadAsync(tls13, t.Url, ct);
            var b = HeadAsync(tls12, t.Url, ct);
            var r = await Task.WhenAll(a, b);
            var ok = r.Where(x => x.Error == null).Select(x => x.Ms).DefaultIfEmpty(-1).Min();
            return ok >= 0
                ? new TargetResult(t.Name, t.Group, true, ok)
                // причину берём у TLS 1.2: TLS 1.3 на Windows 10 падает всегда, это не про блокировку
                : new TargetResult(t.Name, t.Group, false, r.Max(x => x.Ms), r[1].Error);
        }).ToArray();

        return await Task.WhenAll(tasks);
    }

    private static HttpClient NewHttp(SslProtocols protocol)
    {
        // новый handler на каждый прогон — без переиспользования соединений
        var handler = new SocketsHttpHandler
        {
            UseProxy = false,
            PooledConnectionLifetime = TimeSpan.Zero,
            AllowAutoRedirect = false,
            AutomaticDecompression = DecompressionMethods.None,
            ConnectTimeout = PerTargetTimeout,
            SslOptions = new SslClientAuthenticationOptions { EnabledSslProtocols = protocol },
        };
        var http = new HttpClient(handler, disposeHandler: true) { Timeout = PerTargetTimeout };
        http.DefaultRequestHeaders.UserAgent.ParseAdd(
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/130.0 Safari/537.36");
        return http;
    }

    private static async Task<(double Ms, string? Error)> HeadAsync(HttpClient http, string url, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Head, url);
            using var resp = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
            return (sw.Elapsed.TotalMilliseconds, null);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            return (sw.Elapsed.TotalMilliseconds, Describe(ex));
        }
    }

    /// <summary>Коротко, почему адрес не открылся — для подсказки у точек и будущей проверки DNS.</summary>
    private static string Describe(Exception ex)
    {
        if (ex is HttpRequestException { HttpRequestError: HttpRequestError.NameResolutionError }) return "DNS";
        if (ex is HttpRequestException { HttpRequestError: HttpRequestError.SecureConnectionError }) return "TLS";
        for (var e = ex; e != null; e = e.InnerException)
        {
            switch (e)
            {
                case SocketException { SocketErrorCode: SocketError.HostNotFound or SocketError.NoData }:
                    return "DNS";
                case AuthenticationException:
                    return "TLS";
                case SocketException { SocketErrorCode: SocketError.ConnectionReset }:
                    return "сброс";
                case SocketException { SocketErrorCode: SocketError.ConnectionRefused }:
                    return "отказ";
                case TimeoutException or TaskCanceledException:
                    return "таймаут";
            }
        }
        return "ошибка";
    }
}
