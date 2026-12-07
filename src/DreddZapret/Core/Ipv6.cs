using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace DreddZapret.Core;

public enum Ipv6State
{
    /// <summary>Глобального IPv6 нет (или выключен) — всё идёт по IPv4.</summary>
    Off,
    /// <summary>Адрес IPv6 есть, но интернет по нему не открывается: сайты тормозят на первом подключении.</summary>
    Broken,
    /// <summary>IPv6 работает. Часть трафика может идти по нему мимо списков IP zapret и мимо DNS «Перевала».</summary>
    Works,
}

/// <summary>Проверка IPv6 и выключение его на адаптере (галочка «IP версии 6» в свойствах сети).</summary>
public static class Ipv6
{
    /// <summary>Адаптеры с интернетом, у которых есть глобальный IPv6-адрес (2000::/3).</summary>
    public static List<NetworkInterface> GlobalAdapters()
    {
        try
        {
            return DnsFix.InternetAdapters()
                .Where(n => n.GetIPProperties().UnicastAddresses.Any(a => IsGlobal(a.Address)))
                .ToList();
        }
        catch { return new(); }
    }

    private static bool IsGlobal(IPAddress ip) =>
        ip.AddressFamily == AddressFamily.InterNetworkV6 && (ip.GetAddressBytes()[0] & 0xE0) == 0x20;

    public static async Task<Ipv6State> CheckAsync(CancellationToken ct = default)
    {
        if (GlobalAdapters().Count == 0) return Ipv6State.Off;
        // DNS-серверы Cloudflare и Google по IPv6 — отвечают всегда, если IPv6 живой
        var targets = new[] { "2606:4700:4700::1111", "2001:4860:4860::8888", "2606:4700:4700::1001" };
        var results = await Task.WhenAll(targets.Select(t => ConnectsAsync(IPAddress.Parse(t), ct)));
        return results.Any(r => r) ? Ipv6State.Works : Ipv6State.Broken;
    }

    private static async Task<bool> ConnectsAsync(IPAddress ip, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(4));
        try
        {
            using var s = new Socket(AddressFamily.InterNetworkV6, SocketType.Stream, ProtocolType.Tcp);
            await s.ConnectAsync(new IPEndPoint(ip, 443), cts.Token);
            return true;
        }
        catch { return false; }
    }

    /// <summary>Выключить IPv6 на адаптерах. Возвращает их имена — чтобы потом включить обратно.</summary>
    public static async Task<List<string>> DisableAsync()
    {
        var names = GlobalAdapters().Select(n => n.Name).ToList();
        if (names.Count == 0) return names;
        await DnsFix.RunPowerShellAsync("$ErrorActionPreference='Stop'\n" + string.Concat(names.Select(n =>
            $"Disable-NetAdapterBinding -Name {Quote(n)} -ComponentID ms_tcpip6 -Confirm:$false\n")));
        return names;
    }

    public static async Task EnableAsync(IEnumerable<string> names)
    {
        var list = names.ToList();
        if (list.Count == 0) return;
        await DnsFix.RunPowerShellAsync("$ErrorActionPreference='Continue'\n" + string.Concat(list.Select(n =>
            $"Enable-NetAdapterBinding -Name {Quote(n)} -ComponentID ms_tcpip6 -Confirm:$false\n")));
    }

    private static string Quote(string s) => "'" + s.Replace("'", "''") + "'";
}
