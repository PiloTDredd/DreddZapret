using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace DreddZapret.Core;

/// <summary>
/// Свои сайты для обхода: lists\list-general-user.txt. Формат как у zapret —
/// домен на строку, поддомены покрываются автоматически.
/// </summary>
public static class UserSites
{
    private const string Header = "# Never leave this file empty";
    private const string Placeholder = "domain.example.abc"; // заглушка из оригинала, файл не должен быть пустым

    private static string FilePath => Path.Combine(Paths.ListsDir, "list-general-user.txt");
    private static string GeneralList => Path.Combine(Paths.ListsDir, "list-general.txt");

    private static readonly Regex DomainRx = new(@"^(?=.{3,253}$)([a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?\.)+([a-z]{2,63}|xn--[a-z0-9-]{2,59})$", RegexOptions.IgnoreCase);

    public static List<string> Read()
    {
        if (!File.Exists(FilePath)) return new();
        return File.ReadAllLines(FilePath)
            .Select(l => l.Trim())
            .Where(l => l.Length > 0 && !l.StartsWith('#') && !l.Equals(Placeholder, StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>«https://www.rutracker.org/forum/» → «rutracker.org». null — не похоже на адрес сайта.</summary>
    public static string? Normalize(string input)
    {
        var s = input.Trim().ToLowerInvariant();
        s = Regex.Replace(s, @"^[a-z]+://", "");
        s = s.Split('/', '?', '#')[0];
        s = s.Split(':')[0];
        if (s.StartsWith("www.")) s = s[4..];
        s = s.TrimEnd('.');
        try { s = new System.Globalization.IdnMapping().GetAscii(s); } catch { return null; } // кириллические домены
        return DomainRx.IsMatch(s) ? s : null;
    }

    /// <summary>Уже есть в общем списке zapret (вместе с родительским доменом)?</summary>
    public static bool InGeneralList(string domain)
    {
        if (!File.Exists(GeneralList)) return false;
        var set = File.ReadAllLines(GeneralList).Select(l => l.Trim().TrimStart('^').ToLowerInvariant()).ToHashSet();
        for (var d = domain; d.Contains('.'); d = d[(d.IndexOf('.') + 1)..])
            if (set.Contains(d)) return true;
        return false;
    }

    public static void Add(string domain) => Write(Read().Append(domain));

    public static void Remove(string domain) =>
        Write(Read().Where(d => !d.Equals(domain, StringComparison.OrdinalIgnoreCase)));

    private static void Write(IEnumerable<string> domains)
    {
        var list = domains.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var sb = new StringBuilder(Header + "\r\n");
        if (list.Count == 0) sb.Append(Placeholder + "\r\n");
        foreach (var d in list) sb.Append(d + "\r\n");
        Directory.CreateDirectory(Paths.ListsDir);
        File.WriteAllText(FilePath, sb.ToString(), Encoding.ASCII);
    }

    /// <summary>Открывается ли сайт прямо сейчас (с тем, что сейчас включено).</summary>
    public static async Task<(bool Ok, double Ms, string Detail)> CheckAsync(string domain, CancellationToken ct = default)
    {
        using var handler = new SocketsHttpHandler
        {
            PooledConnectionLifetime = TimeSpan.Zero,
            AllowAutoRedirect = true,
            MaxAutomaticRedirections = 3,
            ConnectTimeout = TimeSpan.FromSeconds(7),
        };
        using var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(10) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd(
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/130.0 Safari/537.36");

        var sw = Stopwatch.StartNew();
        // таймаут на всё целиком: чтение тела HttpClient.Timeout не покрывает
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(12));
        try
        {
            using var resp = await http.GetAsync("https://" + domain, HttpCompletionOption.ResponseHeadersRead, limit.Token);
            await using var body = await resp.Content.ReadAsStreamAsync(limit.Token);
            var buf = new byte[8192];
            int total = 0, n;
            while (total < 64 * 1024 && (n = await body.ReadAsync(buf, limit.Token)) > 0) total += n;
            return (true, sw.Elapsed.TotalMilliseconds, $"HTTP {(int)resp.StatusCode}");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        { return (false, sw.Elapsed.TotalMilliseconds, "завис или не ответил вовремя — похоже на блокировку"); }
        catch (HttpRequestException ex) when (ex.InnerException is System.Net.Sockets.SocketException se &&
                                              se.SocketErrorCode == System.Net.Sockets.SocketError.HostNotFound)
        { return (false, 0, "такого сайта нет (DNS)"); }
        catch (Exception ex) { return (false, sw.Elapsed.TotalMilliseconds, Friendly(ex)); }
    }

    /// <summary>Сетевые ошибки — понятными словами.</summary>
    private static string Friendly(Exception ex)
    {
        var all = ex.ToString();
        if (all.Contains("EOF") || all.Contains("forcibly closed") || all.Contains("reset", StringComparison.OrdinalIgnoreCase)
            || all.Contains("разорвано", StringComparison.OrdinalIgnoreCase))
            return "соединение оборвано — похоже на блокировку";
        if (all.Contains("SSL", StringComparison.OrdinalIgnoreCase) || all.Contains("certificate", StringComparison.OrdinalIgnoreCase)
            || all.Contains("сертификат", StringComparison.OrdinalIgnoreCase))
            return "ошибка защищённого соединения";
        if (all.Contains("refused", StringComparison.OrdinalIgnoreCase) || all.Contains("отверг", StringComparison.OrdinalIgnoreCase))
            return "сайт не принимает подключения";
        if (all.Contains("timed out", StringComparison.OrdinalIgnoreCase) || all.Contains("превышен", StringComparison.OrdinalIgnoreCase))
            return "не ответил вовремя";
        return "ошибка соединения";
    }
}
