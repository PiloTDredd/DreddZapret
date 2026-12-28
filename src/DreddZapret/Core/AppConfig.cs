using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DreddZapret.Core;

/// <summary>Последний результат проверки стратегии — показывается в списке стратегий.</summary>
public sealed class StrategyScore
{
    public int Ok { get; set; }
    public int Total { get; set; }
    public double AvgMs { get; set; }
    public DateTime At { get; set; }
    public bool StartFailed { get; set; }
    /// <summary>Работали и Discord, и YouTube. null — результат сохранён версией до 1.3.</summary>
    public bool? AllWork { get; set; }

    /// <summary>Рабочая ли стратегия. У старых результатов есть только счёт: максимум один сбой.</summary>
    [JsonIgnore]
    public bool Works => !StartFailed && Total > 0 && (AllWork ?? Total - Ok <= 1);
}

public sealed class AppConfig
{
    public string? Strategy { get; set; }
    public bool StartBypassOnLaunch { get; set; }
    public bool CheckUpdatesOnLaunch { get; set; } = true;
    public bool FirstRunDone { get; set; }

    /// <summary>Сторож: периодически проверять Discord/YouTube и уведомлять, если отвалились.</summary>
    public bool WatchdogEnabled { get; set; } = true;
    public int WatchdogMinutes { get; set; } = 10;

    /// <summary>Самолечение: если связь отвалилась, сторож сам переключит на рабочую стратегию.</summary>
    public bool SelfHealEnabled { get; set; } = true;

    /// <summary>Telegram через TG WS Proxy — включён пользователем.</summary>
    public bool TelegramEnabled { get; set; }

    /// <summary>Сколько раз уже показывали «я свернулся в трей» (показываем первые разы, потом не надоедаем).</summary>
    public int TrayHintCount { get; set; }

    /// <summary>Когда впервые увидели, что обход работает, и когда последний раз показали плашку «Поддержать».</summary>
    public DateTime WorkingSince { get; set; }
    public DateTime DonateShownAt { get; set; }

    /// <summary>Нажал «Уже поддержал» — больше никогда не просим.</summary>
    public bool Donated { get; set; }

    /// <summary>Когда последний раз сами обновляли список IP (раз в неделю — тихо).</summary>
    public DateTime IpsetUpdatedAt { get; set; }

    /// <summary>Какой DNS включили мы (None — системный не трогали) и что было на адаптерах до этого.</summary>
    public DnsMode DnsMode { get; set; }
    public string? DnsServer { get; set; }
    public List<AdapterDnsBackup> DnsBackup { get; set; } = new();

    /// <summary>Адреса «Перевала», с которыми его включили (берём из его DNS-записи — вдруг сменятся).</summary>
    public List<string> PerevalV4 { get; set; } = new();

    /// <summary>Адаптеры, на которых IPv6 выключили мы (чтобы включить обратно).</summary>
    public List<string> Ipv6DisabledAdapters { get; set; } = new();

    public Dictionary<string, StrategyScore> Scores { get; set; } = new();

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static AppConfig Load()
    {
        try
        {
            // до переименования программа называлась ZapretDredd — подхватываем старые настройки
            var legacy = Path.Combine(Paths.AppDir, "zapretdredd.json");
            if (!File.Exists(Paths.ConfigFile) && File.Exists(legacy))
                File.Move(legacy, Paths.ConfigFile);

            if (File.Exists(Paths.ConfigFile))
                return JsonSerializer.Deserialize<AppConfig>(File.ReadAllText(Paths.ConfigFile)) ?? new();
        }
        catch { /* битый конфиг — начинаем с нуля */ }
        return new();
    }

    public void Save()
    {
        try { File.WriteAllText(Paths.ConfigFile, JsonSerializer.Serialize(this, Json)); }
        catch (Exception) { /* не критично */ }
    }

    public void Remember(TestResult r)
    {
        Scores[r.Strategy] = new StrategyScore
            { Ok = r.Ok, Total = r.Total, AvgMs = r.AvgMs, At = DateTime.Now, StartFailed = r.StartFailed, AllWork = r.AllWork };
    }
}
