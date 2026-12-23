namespace Nas;

public enum WakeKind { Ask, Auto, Own }

/// <summary>The rule of one calling app (PLAN 6): its kind, the least minutes between two wakes (0: no limit) and the hours it may wake a sleeping NAS in (equal start and end: all day; an end before the start runs over midnight).</summary>
public sealed record WakeRule(string App, WakeKind Kind, int EveryMinutes, int HoursFrom, int HoursTo)
{
    public bool AllDay => HoursFrom == HoursTo;
}

/// <summary>One request for a lease. <paramref name="FromOwnUi"/> is the person's own button in the NAS app itself.</summary>
/// <paramref name="ByPerson"/>: a person pressed a button in the calling app for this lease (the door's confirmed with a person); no limit of the app holds then, not even the pause switch.
public sealed record WakeAsk(string App, bool Confirmed, bool FromOwnUi, bool NasAwake, bool AutomaticsOn, bool CareWindowOpen, bool ByPerson = false);

/// <summary>What the history says: when this app last really woke the NAS without a person's click (a lease on an awake NAS and a person's click do not count), and how many real wakes happened on the local day.</summary>
public sealed record WakeHistory(DateTimeOffset? LastLeaseOfApp, int WakesToday);

public sealed record WakeVerdict(bool Allowed, string Code, int RetryAfterSeconds = 0)
{
    public static WakeVerdict Ok => new(true, WakeCodes.Ok);
}

/// <summary>The stable codes of a refusal (PLAN 6: 403 wake_not_allowed, 429 retryAfter, 409 paused); each has a text in the texts files.</summary>
public static class WakeCodes
{
    public const string Ok = "ok", NotAllowed = "wake_not_allowed", NotConfirmed = "not_confirmed", QuietHours = "quiet_hours", OutsideCare = "outside_care",
        TooSoon = "too_soon", DailyCap = "daily_cap", Paused = "paused";
}

/// <summary>Which request may get a lease: "ask" apps only after the person's click, hours, the least time between two wakes, a daily cap; an awake NAS and a person's click pass them all. Pure: no clock, no I/O.</summary>
public static class Rates
{
    public static WakeVerdict Check(WakeRule? rule, WakeAsk ask, WakeHistory history, DateTimeOffset now, TimeZoneInfo zone, int dailyCap)
    {
        // the person's own button in the NAS app is the confirmation itself and the one way past the daily cap (PLAN 6)
        if (ask.FromOwnUi) return WakeVerdict.Ok;
        if (rule is null) return new WakeVerdict(false, WakeCodes.NotAllowed);
        // every limit below is there for the start of a sleeping NAS; one that is awake (or waking) gives an app with a rule its lease at once
        if (ask.NasAwake) return WakeVerdict.Ok;
        // a person's click in the calling app always wakes, also while the automatics are off; the history keeps its line
        if (ask.ByPerson) return WakeVerdict.Ok;
        if (rule.Kind == WakeKind.Ask && !ask.Confirmed) return new WakeVerdict(false, WakeCodes.NotConfirmed);
        if (rule.Kind == WakeKind.Own && !ask.CareWindowOpen) return new WakeVerdict(false, WakeCodes.OutsideCare);
        var local = TimeZoneInfo.ConvertTime(now, zone);
        if (!rule.AllDay && !InHours(local.Hour * 60 + local.Minute, rule.HoursFrom, rule.HoursTo)) return new WakeVerdict(false, WakeCodes.QuietHours);
        if (rule.EveryMinutes > 0 && history.LastLeaseOfApp is { } last && now < last.AddMinutes(rule.EveryMinutes))
            return new WakeVerdict(false, WakeCodes.TooSoon, (int)Math.Ceiling((last.AddMinutes(rule.EveryMinutes) - now).TotalSeconds));
        if (!ask.AutomaticsOn) return new WakeVerdict(false, WakeCodes.Paused);
        if (history.WakesToday >= dailyCap)
        {
            var midnight = new DateTimeOffset(local.Date.AddDays(1), zone.GetUtcOffset(local.Date.AddDays(1)));
            return new WakeVerdict(false, WakeCodes.DailyCap, Math.Max(1, (int)Math.Ceiling((midnight - now).TotalSeconds)));
        }
        return WakeVerdict.Ok;
    }

    public static bool InHours(int minuteOfDay, int from, int to) => from < to ? minuteOfDay >= from && minuteOfDay < to : minuteOfDay >= from || minuteOfDay < to;
}
