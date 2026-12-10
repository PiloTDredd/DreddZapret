using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.NetworkInformation;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace DreddZapret.Core;

/// <summary>Какой DNS включили мы. None — системный не трогали.</summary>
public enum DnsMode { None, Secure, Ai }

/// <summary>DoH-сервер: IP (его пишем в адаптер) + имя для сертификата и адрес запроса.</summary>
public sealed record DohServer(string Name, string[] V4, string[] V6, string Template);

/// <summary>Что было на адаптере до нас — чтобы вернуть как было.</summary>
public sealed class AdapterDnsBackup
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    /// <summary>Пусто — DNS выдавал роутер (DHCP).</summary>
    public string V4 { get; set; } = "";
    public string V6 { get; set; } = "";
}

public enum DnsVerdict { Ok, Spoofed, Unknown }

/// <summary>Как отвечает DNS-сервер: по DoH, только обычным DNS или никак.</summary>
public enum DnsReach { None, PlainOnly, Doh }

public sealed record DnsHostCheck(string Host, DnsVerdict Verdict, string Detail);

public sealed record DnsCheck(DnsHostCheck[] Hosts)
{
    public bool Spoofed => Hosts.Any(h => h.Verdict == DnsVerdict.Spoofed);
    public string SpoofedHosts => string.Join(", ", Hosts.Where(h => h.Verdict == DnsVerdict.Spoofed).Select(h => h.Host));
}

/// <summary>
/// Подмена DNS провайдером и её исправление.
/// Проверка: сравниваем ответ системного DNS с ответом через DoH; если адреса разные —
/// проверяем сертификат на «системном» адресе (у CDN адреса законно бывают разными, а у заглушки сертификат чужой).
/// Исправление (Windows 11): DNS адаптера = Cloudflare/Google, для этих адресов включён автопереход на DoH
/// с откатом на обычный DNS (AllowFallbackToUdp) — чтобы не оставить человека без интернета.
/// «Нейросети» — то же самое, но DNS «Перевал» (pereval.top): он отдаёт свой прокси для ChatGPT/Claude/Gemini.
/// </summary>
public static class DnsFix
{
    public static readonly DohServer Cloudflare = new("Cloudflare",
        new[] { "1.1.1.1", "1.0.0.1" }, new[] { "2606:4700:4700::1111", "2606:4700:4700::1001" },
        "https://cloudflare-dns.com/dns-query");

    public static readonly DohServer Google = new("Google",
        new[] { "8.8.8.8", "8.8.4.4" }, new[] { "2001:4860:4860::8888", "2001:4860:4860::8844" },
        "https://dns.google/dns-query");

    /// <summary>Запасной, если Cloudflare и Google режут. Вариант без фильтра рекламы — чтобы ничего не ломал.</summary>
    public static readonly DohServer AdGuard = new("AdGuard",
        new[] { "94.140.14.140", "94.140.14.141" }, new[] { "2a10:50c0::1:ff", "2a10:50c0::2:ff" },
        "https://unfiltered.adguard-dns.com/dns-query");

    /// <summary>Имя бесплатного тарифа «Перевала»: по его A-записи узнаём актуальный IP.</summary>
    public const string PerevalHost = "free.pereval.top";

    /// <summary>Вшитый адрес «Перевала» — если узнать свежий не получилось.</summary>
    public static readonly string[] PerevalDefaultV4 = { "153.80.200.170" };

    /// <summary>Бесплатный тариф «Перевала». IPv6-адреса у него нет. IP может смениться — см. <see cref="RefreshPerevalAsync"/>.</summary>
    public static DohServer Pereval { get; private set; } = new("Перевал",
        PerevalDefaultV4, Array.Empty<string>(),
        $"https://{PerevalHost}/dns-query");

    /// <summary>Подставить адреса «Перевала» (сохранённые в настройках или свежие из DNS).</summary>
    public static void UsePerevalV4(IReadOnlyCollection<string>? v4)
    {
        var ok = v4?.Where(a => IPAddress.TryParse(a, out var ip) && ip.AddressFamily == AddressFamily.InterNetwork).ToArray();
        if (ok is { Length: > 0 }) Pereval = Pereval with { V4 = ok };
    }

    /// <summary>
    /// Узнать текущий IP «Перевала» по его DNS-записи (через Cloudflare/Google/AdGuard, мимо провайдера).
    /// Если адрес сменился — подставляет новый и возвращает true.
    /// </summary>
    public static async Task<bool> RefreshPerevalAsync(CancellationToken ct = default)
    {
        foreach (var s in SecureServers)
        {
            IPAddress[] ips;
            try { ips = await ResolveDohAsync(s, PerevalHost, ct); }
            catch { continue; }
            // адреса Cloudflare/Google/AdGuard не берём: их DoH-записи в Windows встроенные, при откате их удалять нельзя
            var known = SecureServers.SelectMany(x => x.V4).ToHashSet();
            var fresh = ips.Where(ip => !IsBogon(ip) && !IsFakeIp(ip)).Select(ip => ip.ToString())
                .Where(a => !known.Contains(a)).Distinct().OrderBy(a => a).ToArray();
            if (fresh.Length == 0) continue;
            if (fresh.SequenceEqual(Pereval.V4.OrderBy(a => a))) return false;
            Pereval = Pereval with { V4 = fresh };
            return true;
        }
        return false;
    }

    public static readonly DohServer[] SecureServers = { Cloudflare, Google, AdGuard };

    /// <summary>Что проверяем на подмену.</summary>
    private static readonly string[] CheckHosts = { "discord.com", "www.youtube.com" };

    /// <summary>Сервис из списка «Перевала» — по нему проверяем, что нейросети пошли через него.</summary>
    public const string AiProbeHost = "chatgpt.com";

    /// <summary>Системный DoH умеет только Windows 11 (сборка 22000+).</summary>
    public static bool SystemDohSupported => Environment.OSVersion.Version.Build >= 22000;

    public static DohServer? ServerByName(string? name) =>
        new[] { Cloudflare, Google, AdGuard, Pereval }.FirstOrDefault(s => s.Name == name);

    // ================= Проверка =================

    public static async Task<DnsCheck> CheckAsync(CancellationToken ct = default)
    {
        var doh = await FirstReachableAsync(SecureServers, ct);
        var tasks = CheckHosts.Select(h => CheckHostAsync(h, doh, ct));
        return new DnsCheck(await Task.WhenAll(tasks));
    }

    private static async Task<DnsHostCheck> CheckHostAsync(string host, DohServer? doh, CancellationToken ct)
    {
        IPAddress[] sys;
        try { sys = (await Dns.GetHostAddressesAsync(host, AddressFamily.InterNetwork, ct)); }
        catch { sys = Array.Empty<IPAddress>(); }

        if (sys.Any(IsFakeIp)) return new(host, DnsVerdict.Unknown, "адрес выдаёт VPN");
        if (doh == null) return new(host, DnsVerdict.Unknown, "DoH недоступен");

        IPAddress[] real;
        try { real = await ResolveDohAsync(doh, host, ct); }
        catch { return new(host, DnsVerdict.Unknown, "DoH недоступен"); }
        if (real.Length == 0) return new(host, DnsVerdict.Unknown, "DoH не ответил");

        if (sys.Length == 0) return new(host, DnsVerdict.Spoofed, "системный DNS не находит адрес");
        var bogus = sys.FirstOrDefault(IsBogon);
        if (bogus != null) return new(host, DnsVerdict.Spoofed, $"системный DNS отдаёт {bogus}");
        if (sys.Intersect(real).Any()) return new(host, DnsVerdict.Ok, "");

        // Адреса разные — для CDN это нормально. Решает сертификат на «системном» адресе.
        var sysTls = await TlsProbeAsync(sys[0], host, ct);
        if (sysTls == TlsOutcome.Ok) return new(host, DnsVerdict.Ok, "");
        if (sysTls == TlsOutcome.BadCertificate) return new(host, DnsVerdict.Spoofed, $"{sys[0]} — чужой сертификат");
        // Не достучались: если «настоящий» адрес открывается, а системный нет — это подмена, а не DPI.
        var realTls = await TlsProbeAsync(real[0], host, ct);
        return realTls == TlsOutcome.Ok
            ? new(host, DnsVerdict.Spoofed, $"{sys[0]} не отвечает, {real[0]} отвечает")
            : new(host, DnsVerdict.Ok, "");
    }

    /// <summary>VPN-клиенты в режиме fake-IP выдают 198.18.0.0/15.</summary>
    public static bool IsFakeIp(IPAddress ip)
    {
        var b = ip.GetAddressBytes();
        return b.Length == 4 && b[0] == 198 && (b[1] == 18 || b[1] == 19);
    }

    private static bool IsBogon(IPAddress ip)
    {
        var b = ip.GetAddressBytes();
        if (b.Length != 4) return false;
        return b[0] is 0 or 10 or 127
               || (b[0] == 169 && b[1] == 254)
               || (b[0] == 172 && b[1] >= 16 && b[1] <= 31)
               || (b[0] == 192 && b[1] == 168)
               || (b[0] == 100 && b[1] >= 64 && b[1] <= 127);
    }

    private enum TlsOutcome { Ok, BadCertificate, Failed }

    private static async Task<TlsOutcome> TlsProbeAsync(IPAddress ip, string host, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(5));
        try
        {
            using var tcp = new TcpClient(ip.AddressFamily);
            await tcp.ConnectAsync(ip, 443, cts.Token);
            await using var ssl = new SslStream(tcp.GetStream());
            await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = host }, cts.Token);
            return TlsOutcome.Ok;
        }
        catch (AuthenticationException) { return TlsOutcome.BadCertificate; }
        catch { return TlsOutcome.Failed; }
    }

    // ================= DoH-клиент (RFC 8484, GET) =================

    /// <summary>Первый ответивший DoH-сервер (запрос идёт прямо на его IP — системный DNS не участвует).</summary>
    public static async Task<DohServer?> FirstReachableAsync(IEnumerable<DohServer> servers, CancellationToken ct = default)
    {
        foreach (var s in servers)
        {
            try { if ((await ResolveDohAsync(s, "www.google.com", ct)).Length > 0) return s; }
            catch { }
        }
        return null;
    }

    public static async Task<bool> ReachableAsync(DohServer s, CancellationToken ct = default) =>
        await ProbeAsync(s, ct) != DnsReach.None;

    /// <summary>
    /// Как отвечает сервер. DoH бывает сломан или порезан, а обычный DNS на том же IP работает —
    /// Windows тогда сама откатится на него (AllowFallbackToUdp), так что сервер пригоден.
    /// </summary>
    public static async Task<DnsReach> ProbeAsync(DohServer s, CancellationToken ct = default)
    {
        try { if ((await ResolveDohAsync(s, "www.google.com", ct)).Length > 0) return DnsReach.Doh; }
        catch { }
        try { if ((await ResolveUdpAsync(s, "www.google.com", ct)).Length > 0) return DnsReach.PlainOnly; }
        catch { }
        return DnsReach.None;
    }

    /// <summary>Обычный DNS-запрос (UDP 53) прямо на IP сервера.</summary>
    public static async Task<IPAddress[]> ResolveUdpAsync(DohServer s, string name, CancellationToken ct = default)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(3));
        using var udp = new UdpClient(AddressFamily.InterNetwork);
        var q = BuildQuery(name);
        var id = (ushort)Random.Shared.Next(1, ushort.MaxValue);
        q[0] = (byte)(id >> 8); q[1] = (byte)id;
        var ep = new IPEndPoint(IPAddress.Parse(s.V4[0]), 53);
        await udp.SendAsync(q, ep, cts.Token);
        while (true)
        {
            var r = await udp.ReceiveAsync(cts.Token);
            if (r.RemoteEndPoint.Equals(ep) && r.Buffer.Length >= 12 && r.Buffer[0] == q[0] && r.Buffer[1] == q[1])
                return ParseA(r.Buffer);
        }
    }

    /// <summary>Ответ сервера: по DoH, если нет — обычным DNS.</summary>
    private static async Task<IPAddress[]> ResolveAnyAsync(DohServer s, string name, CancellationToken ct)
    {
        try { var a = await ResolveDohAsync(s, name, ct); if (a.Length > 0) return a; }
        catch { }
        return await ResolveUdpAsync(s, name, ct);
    }

    public static async Task<IPAddress[]> ResolveDohAsync(DohServer s, string name, CancellationToken ct = default)
    {
        var ip = IPAddress.Parse(s.V4[0]);
        using var handler = new SocketsHttpHandler
        {
            UseProxy = false,
            PooledConnectionLifetime = TimeSpan.Zero,
            ConnectTimeout = TimeSpan.FromSeconds(4),
            // имя сервера — для SNI и сертификата, а соединяемся прямо с его IP
            ConnectCallback = async (ctx, token) =>
            {
                var sock = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
                try { await sock.ConnectAsync(new IPEndPoint(ip, ctx.DnsEndPoint.Port), token); }
                catch { sock.Dispose(); throw; }
                return new NetworkStream(sock, ownsSocket: true);
            },
        };
        using var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(6) };
        var q = Convert.ToBase64String(BuildQuery(name)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        using var req = new HttpRequestMessage(HttpMethod.Get, $"{s.Template}?dns={q}");
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/dns-message"));
        using var resp = await http.SendAsync(req, ct);
        resp.EnsureSuccessStatusCode();
        return ParseA(await resp.Content.ReadAsByteArrayAsync(ct));
    }

    private static byte[] BuildQuery(string name)
    {
        var b = new List<byte> { 0, 0, 1, 0, 0, 1, 0, 0, 0, 0, 0, 0 }; // id=0 (как велит RFC 8484), RD, 1 вопрос
        foreach (var label in name.TrimEnd('.').Split('.'))
        {
            var bytes = Encoding.ASCII.GetBytes(label);
            b.Add((byte)bytes.Length);
            b.AddRange(bytes);
        }
        b.AddRange(new byte[] { 0, 0, 1, 0, 1 }); // корень, QTYPE=A, QCLASS=IN
        return b.ToArray();
    }

    private static IPAddress[] ParseA(byte[] m)
    {
        if (m.Length < 12) return Array.Empty<IPAddress>();
        int qd = m[4] << 8 | m[5], an = m[6] << 8 | m[7];
        int p = 12;
        for (int i = 0; i < qd; i++) { p = SkipName(m, p) + 4; }
        var res = new List<IPAddress>();
        for (int i = 0; i < an && p < m.Length; i++)
        {
            p = SkipName(m, p);
            if (p + 10 > m.Length) break;
            int type = m[p] << 8 | m[p + 1], len = m[p + 8] << 8 | m[p + 9];
            p += 10;
            if (type == 1 && len == 4 && p + 4 <= m.Length) res.Add(new IPAddress(m.AsSpan(p, 4)));
            p += len;
        }
        return res.ToArray();
    }

    private static int SkipName(byte[] m, int p)
    {
        while (p < m.Length)
        {
            var len = m[p];
            if (len == 0) return p + 1;
            if ((len & 0xC0) == 0xC0) return p + 2;
            p += len + 1;
        }
        return p;
    }

    // ================= Включение / откат =================

    /// <summary>Адаптеры, через которые реально ходит интернет (есть шлюз), без VPN и виртуальных.</summary>
    internal static List<NetworkInterface> InternetAdapters() =>
        NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up
                        && n.NetworkInterfaceType is not (NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
                        && !Diagnostics.IsVpnAdapter(n)
                        && n.GetIPProperties().GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork
                                                                         && !g.Address.Equals(IPAddress.Any)))
            .ToList();

    /// <summary>Снимок текущих (ручных) DNS на адаптерах. Пустая строка — DNS от роутера.</summary>
    public static List<AdapterDnsBackup> Snapshot() =>
        InternetAdapters().Select(n => new AdapterDnsBackup
        {
            Id = n.Id, Name = n.Name,
            V4 = StaticDns(@"Tcpip\Parameters\Interfaces", n.Id),
            V6 = StaticDns(@"Tcpip6\Parameters\Interfaces", n.Id),
        }).ToList();

    private static string StaticDns(string path, string id)
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Services\{path}\{id}");
            return (key?.GetValue("NameServer") as string ?? "").Trim();
        }
        catch { return ""; }
    }

    /// <summary>Прописать сервер на все интернет-адаптеры и включить для него DoH с откатом на обычный DNS.</summary>
    /// <param name="staleDohIps">Старые адреса, чьи DoH-записи в Windows больше не нужны (сменился IP «Перевала»).</param>
    public static async Task ApplyAsync(DohServer s, IEnumerable<string>? staleDohIps = null)
    {
        var adapters = InternetAdapters();
        if (adapters.Count == 0) throw new InvalidOperationException("Не нашёл сетевой адаптер с интернетом.");

        var sb = new StringBuilder("$ErrorActionPreference='Stop'\n");
        if (SystemDohSupported && staleDohIps != null)
            foreach (var ip in staleDohIps.Except(s.V4).Where(a => IPAddress.TryParse(a, out _)))
                sb.Append($"Remove-DnsClientDohServerAddress -ServerAddress '{ip}' -ErrorAction SilentlyContinue\n");
        if (SystemDohSupported)
            foreach (var ip in s.V4.Concat(s.V6))
                sb.Append($"if (Get-DnsClientDohServerAddress -ServerAddress '{ip}' -ErrorAction SilentlyContinue) " +
                          $"{{ Set-DnsClientDohServerAddress -ServerAddress '{ip}' -DohTemplate '{s.Template}' -AllowFallbackToUdp $true -AutoUpgrade $true }} " +
                          $"else {{ Add-DnsClientDohServerAddress -ServerAddress '{ip}' -DohTemplate '{s.Template}' -AllowFallbackToUdp $true -AutoUpgrade $true }}\n");
        var list = string.Join(",", s.V4.Concat(s.V6).Select(a => $"'{a}'"));
        foreach (var n in adapters)
            sb.Append($"Set-DnsClientServerAddress -InterfaceIndex {IfIndex(n)} -ServerAddresses @({list})\n");
        sb.Append("Clear-DnsClientCache\n");
        await RunPowerShellAsync(sb.ToString());
    }

    /// <summary>Вернуть DNS на адаптерах как было до нас.</summary>
    public static async Task RestoreAsync(IReadOnlyList<AdapterDnsBackup> backup, IEnumerable<string>? perevalV4 = null)
    {
        var byId = NetworkInterface.GetAllNetworkInterfaces().ToDictionary(n => n.Id, StringComparer.OrdinalIgnoreCase);
        var sb = new StringBuilder("$ErrorActionPreference='Continue'\n");
        foreach (var b in backup)
        {
            if (!byId.TryGetValue(b.Id, out var n)) continue;
            var idx = IfIndex(n);
            var saved = Split(b.V4).Concat(Split(b.V6)).ToList();
            sb.Append(saved.Count == 0
                ? $"Set-DnsClientServerAddress -InterfaceIndex {idx} -ResetServerAddresses\n"
                : $"Set-DnsClientServerAddress -InterfaceIndex {idx} -ResetServerAddresses; " +
                  $"Set-DnsClientServerAddress -InterfaceIndex {idx} -ServerAddresses @({string.Join(",", saved.Select(a => $"'{a}'"))})\n");
        }
        // запись «Перевала» в списке DoH-серверов Windows — наша, убираем
        if (SystemDohSupported)
            foreach (var ip in Pereval.V4.Concat(PerevalDefaultV4).Concat(perevalV4 ?? Array.Empty<string>())
                         .Distinct().Where(a => IPAddress.TryParse(a, out _)))
                sb.Append($"Remove-DnsClientDohServerAddress -ServerAddress '{ip}' -ErrorAction SilentlyContinue\n");
        sb.Append("Clear-DnsClientCache\n");
        await RunPowerShellAsync(sb.ToString());
    }

    private static IEnumerable<string> Split(string s) =>
        s.Split(new[] { ',', ' ', ';' }, StringSplitOptions.RemoveEmptyEntries).Where(a => IPAddress.TryParse(a, out _));

    private static int IfIndex(NetworkInterface n)
    {
        var p = n.GetIPProperties();
        try { return p.GetIPv4Properties().Index; }
        catch { return p.GetIPv6Properties().Index; }
    }

    /// <summary>Сейчас системный DNS отвечает тем же, что и сервер напрямую? (проверка, что настройка подхватилась)</summary>
    public static async Task<bool> SystemUsesAsync(DohServer s, string host, CancellationToken ct = default)
    {
        try
        {
            var direct = await ResolveAnyAsync(s, host, ct);
            var sys = await Dns.GetHostAddressesAsync(host, AddressFamily.InterNetwork, ct);
            return direct.Intersect(sys).Any();
        }
        catch { return false; }
    }

    internal static async Task RunPowerShellAsync(string script)
    {
        var psi = new ProcessStartInfo("powershell.exe")
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
            StandardErrorEncoding = Encoding.UTF8, StandardOutputEncoding = Encoding.UTF8,
        };
        foreach (var a in new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-EncodedCommand",
                                  Convert.ToBase64String(Encoding.Unicode.GetBytes(
                                      "[Console]::OutputEncoding=[Text.Encoding]::UTF8\n" + script)) })
            psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        var err = p.StandardError.ReadToEndAsync();
        _ = p.StandardOutput.ReadToEndAsync();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        try { await p.WaitForExitAsync(cts.Token); }
        catch (OperationCanceledException) { try { p.Kill(true); } catch { } throw new TimeoutException("Настройка DNS зависла."); }
        if (p.ExitCode != 0)
        {
            var text = Regex.Replace((await err).Trim(), @"\s+", " ");
            throw new InvalidOperationException("Не удалось настроить DNS: " + (text.Length > 300 ? text[..300] + "…" : text));
        }
    }
}
