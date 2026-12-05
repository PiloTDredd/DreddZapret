using System;
using System.IO;
using System.Linq;
using System.Text;

namespace DreddZapret.Core;

/// <summary>
/// Настройки zapret. Хранятся в тех же файлах, что использует service.bat
/// (utils\game_filter.enabled, utils\youtube_ws.enabled, lists\ipset-all.txt),
/// поэтому GUI и оригинальные батники видят одно и то же.
/// </summary>
public static class ZapretSettings
{
    // ---------- Game filter ----------
    public static readonly string[] GameModes = { "disabled", "all", "tcp", "udp" };
    private const string DefaultRange = "1024-65535";
    private const string Dummy = "12"; // service.bat подставляет 12, когда фильтр выключен

    private static string GameFile => Path.Combine(Paths.UtilsDir, "game_filter.enabled");

    public static (string Mode, string Tcp, string Udp) ReadGameFilter()
    {
        string mode = "disabled", tcp = DefaultRange, udp = DefaultRange;
        if (!File.Exists(GameFile)) return (mode, tcp, udp);
        foreach (var raw in File.ReadAllLines(GameFile))
        {
            var line = raw.Trim();
            var idx = line.IndexOf('=');
            var key = (idx < 0 ? line : line[..idx]).Trim().ToLowerInvariant();
            var val = idx < 0 ? "" : line[(idx + 1)..].Trim();
            switch (key)
            {
                case "mode": mode = val.ToLowerInvariant(); break;
                case "all": mode = "all"; break;
                case "tcp": if (val == "") mode = "tcp"; else tcp = val; break;
                case "udp": if (val == "") mode = "udp"; else udp = val; break;
            }
        }
        if (!GameModes.Contains(mode)) mode = "disabled";
        return (mode, tcp, udp);
    }

    public static void WriteGameMode(string mode)
    {
        var (_, tcp, udp) = ReadGameFilter();
        Directory.CreateDirectory(Paths.UtilsDir);
        File.WriteAllText(GameFile, $"mode={mode}\r\ntcp={tcp}\r\nudp={udp}\r\n", Encoding.ASCII);
    }

    public static (string GameFilter, string Tcp, string Udp) GameFilterVars()
    {
        var (mode, tcp, udp) = ReadGameFilter();
        return mode switch
        {
            "all" => (tcp, tcp, udp),
            "tcp" => (tcp, tcp, Dummy),
            "udp" => (udp, Dummy, udp),
            _ => (Dummy, Dummy, Dummy),
        };
    }

    // ---------- YouTube WS ----------
    public static readonly string[] YoutubeWsModes = { "disabled", "ws-fake", "ws-disorder", "ws-disorder2" };
    private static string YtFile => Path.Combine(Paths.UtilsDir, "youtube_ws.enabled");

    public static string ReadYoutubeWs()
    {
        if (!File.Exists(YtFile)) return "ws-disorder"; // дефолт service.bat
        foreach (var raw in File.ReadAllLines(YtFile))
        {
            var line = raw.Trim();
            if (line.StartsWith("mode=", StringComparison.OrdinalIgnoreCase))
            {
                var m = line[5..].Trim().ToLowerInvariant();
                return YoutubeWsModes.Contains(m) ? m : "disabled";
            }
        }
        return "disabled";
    }

    public static void WriteYoutubeWs(string mode)
    {
        Directory.CreateDirectory(Paths.UtilsDir);
        File.WriteAllText(YtFile, $"mode={mode}\r\n", Encoding.ASCII);
    }

    public static (string Options, string Profile) YoutubeWsVars()
    {
        var mode = ReadYoutubeWs();
        string actions, extra = "";
        switch (mode)
        {
            case "ws-fake":
                actions = "--lua-desync=fake:blob=gz:tcp_seq=-10000:tcp_ack=-66000:ip_id=zero:repeats=5 --lua-desync=multidisorder:pos=1,midsld:ip_id=zero";
                extra = "--blob=gz:0x00000000";
                break;
            case "ws-disorder":
                actions = "--lua-desync=multidisorder:pos=1,midsld-1:ip_id=zero";
                break;
            case "ws-disorder2":
                actions = "--lua-desync=multidisorder:pos=1,sld+2,midsld+2,endhost-3:ip_id=zero";
                break;
            default:
                return ("", "");
        }
        var options = "--wf-tcp-empty=1 --ipcache-hostname=1 --lua-init=@\"..\\lua\\wssize-compensate.lua\" --lua-init=@\"..\\lua\\wssize-retry.lua\"";
        if (extra != "") options += " " + extra;
        var profile = "--name=GooglevideoWS --filter-tcp=443 --hostlist-domains=googlevideo.com --payload=all --in-range=-s1 " +
                      "--lua-desync=wssize_first_retry --lua-desync=wssize_compensate --in-range=x " +
                      $"--lua-desync=wssize:wsize=1:scale=1 --payload=tls_client_hello {actions} --new";
        return (options, profile);
    }

    // ---------- IPSet ----------
    public static readonly string[] IpsetModes = { "loaded", "none", "any" };
    private const string PlaceholderIp = "203.0.113.113/32";
    private static string IpsetFile => Path.Combine(Paths.ListsDir, "ipset-all.txt");
    private static string IpsetBackup => IpsetFile + ".backup";

    public static bool IpsetBackupExists => File.Exists(IpsetBackup);

    public static string ReadIpset()
    {
        if (!File.Exists(IpsetFile)) return "any";
        var text = File.ReadAllText(IpsetFile);
        if (text.Trim().Length == 0) return "any";
        return text.Contains(PlaceholderIp) ? "none" : "loaded";
    }

    /// <summary>Переключение как в service.bat. Возвращает ошибку или null.</summary>
    public static string? WriteIpset(string target)
    {
        var current = ReadIpset();
        if (current == target) return null;

        if (current == "loaded")
        {
            File.Copy(IpsetFile, IpsetBackup, overwrite: true);
        }

        switch (target)
        {
            case "none":
                File.WriteAllText(IpsetFile, PlaceholderIp + "\r\n", Encoding.ASCII);
                return null;
            case "any":
                File.WriteAllText(IpsetFile, "", Encoding.ASCII);
                return null;
            case "loaded":
                if (!File.Exists(IpsetBackup))
                    return "Нет сохранённого списка. Нажми «Обновить списки IP».";
                File.Copy(IpsetBackup, IpsetFile, overwrite: true);
                File.Delete(IpsetBackup);
                return null;
        }
        return null;
    }

    // ---------- Пользовательские списки ----------
    public static void EnsureUserLists()
    {
        if (!Directory.Exists(Paths.ListsDir)) return;
        void Make(string name, string content)
        {
            var p = Path.Combine(Paths.ListsDir, name);
            if (!File.Exists(p)) File.WriteAllText(p, content, Encoding.ASCII);
        }
        Make("ipset-exclude-user.txt", PlaceholderIp + "\r\n");
        Make("list-general-user.txt", "# Never leave this file empty\r\ndomain.example.abc\r\n");
        Make("list-exclude-user.txt", "domain.example.abc\r\n");
    }
}
