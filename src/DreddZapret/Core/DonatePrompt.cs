using System;

namespace DreddZapret.Core;

public enum DonateReason { None, Healed, LongUse }

/// <summary>
/// Когда уместно показать плашку «Поддержать»: после пользы и редко.
/// Всё считается на этом компьютере и никуда не отправляется.
/// </summary>
public static class DonatePrompt
{
    public static readonly TimeSpan FirstAfter = TimeSpan.FromDays(14);
    public static readonly TimeSpan NotOftenerThan = TimeSpan.FromDays(60);

    /// <param name="healed">Самолечение только что починило связь.</param>
    public static DonateReason Pick(AppConfig cfg, bool healed, DateTime now)
    {
        if (cfg.Donated) return DonateReason.None;
        if (now - cfg.DonateShownAt < NotOftenerThan) return DonateReason.None;
        if (healed) return DonateReason.Healed;
        return cfg.WorkingSince != default && now - cfg.WorkingSince >= FirstAfter ? DonateReason.LongUse : DonateReason.None;
    }
}
