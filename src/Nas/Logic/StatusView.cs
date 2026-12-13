namespace Nas;

/// <summary>The words of the state the status door gives (PLAN 8).</summary>
public static class NasStates
{
    public const string Asleep = "asleep", Waking = "waking", Awake = "awake", SleepingSoon = "sleeping_soon", Unknown = "unknown";
}

public sealed record ShareState(string Name, bool Ready);

/// <summary>What <c>GET /status</c> and the tool <c>nas_status</c> say (PLAN 8). Everything comes from what the loop stored; nothing asks the NAS.</summary>
public sealed record NasStatusView(string State, DateTimeOffset? Since, DateTimeOffset? AwakeUntil, string? Reason, DateTimeOffset? NextWindow, int TypicalWakeSeconds, string Address, IReadOnlyList<ShareState> Shares);

/// <summary>
/// The status as pure logic over the stored state (PLAN 8): no probe, no wake, no clock of its own. <c>unknown</c> when the app has no recent look at the NAS (no address, the automatics off, the last round older than <see cref="StaleAfter"/>), because a wrong
/// "asleep" would make a caller ask the person for a wake that is not needed, and a wrong "awake" would make it open a share that is not there (DECISIONS 2: when in doubt, say so).
/// </summary>
public static class StatusView
{
    /// <summary>Three rounds of the loop: a look older than this is not trusted.</summary>
    public static readonly TimeSpan StaleAfter = TimeSpan.FromMinutes(6);

    public static NasStatusView Build(NasConfig cfg, IReadOnlyList<WindowRow> windows, IReadOnlyList<Lease> live, DateTimeOffset now, TimeZoneInfo zone)
    {
        var state = StateOf(cfg, now);
        var shares = cfg.Shares.Select(n => new ShareState(n, state is NasStates.Awake or NasStates.SleepingSoon)).ToList();
        var win = Windows.Evaluate(now, zone, windows, new CareWindow(cfg.CareFrom, cfg.CareTo), new WindowOverrides(cfg.SkipDate, cfg.StayUntil));
        DateTimeOffset? until = null;
        string? reason = null;
        if (state is NasStates.Awake or NasStates.SleepingSoon or NasStates.Waking)
        {
            var ends = new List<DateTimeOffset>();
            ends.AddRange(live.Where(l => l.IsActive(now)).Select(l => l.Until));
            ends.AddRange(win.Open.Select(w => w.Ends));
            if (cfg.AwakeSince is { } since && now < since.AddMinutes(cfg.MinAwakeMinutes)) ends.Add(since.AddMinutes(cfg.MinAwakeMinutes));
            if (ends.Count > 0) until = ends.Max();
            reason = cfg.LastReasons.Length > 0 ? cfg.LastReasons.Split(',')[0] : state == NasStates.Waking ? "waking" : null;
            if (reason is null && live.Any(l => l.IsActive(now))) reason = SleepDecision.Lease;
        }
        return new NasStatusView(state, state is NasStates.Awake or NasStates.SleepingSoon ? cfg.AwakeSince : null, until, reason, win.NextOpens, cfg.TypicalWakeSeconds, cfg.Address, shares);
    }

    private static string StateOf(NasConfig cfg, DateTimeOffset now)
    {
        if (cfg.Address.Length == 0) return NasStates.Unknown;
        if (cfg.WakeSentAt is { } sent && now - sent < NasCycle.WakeGiveUp) return NasStates.Waking;
        if (!cfg.Automatics || cfg.LastProbeAt is not { } probed || now - probed > StaleAfter) return NasStates.Unknown;
        if (cfg.AwakeSince is null) return NasStates.Asleep;
        return cfg.LastReasons.Length == 0 ? NasStates.SleepingSoon : NasStates.Awake;
    }
}
