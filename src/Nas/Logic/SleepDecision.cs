namespace Nas;

public enum SleepAction { StayAwake, Sleep }

/// <summary>
/// Everything the decision looks at (PLAN 6). <see cref="Facts"/> is null when they could not be read or understood: then the NAS stays awake. <see cref="AwakeSince"/> is null when the app does not know since when it is up.
/// </summary>
public sealed record SleepInput(
    DateTimeOffset Now, bool AutomaticsOn, bool Reachable, NasFacts? Facts, DateTimeOffset? AwakeSince, DateTimeOffset? LastActiveAt,
    WindowState Windows, int ActiveLeases, int MinAwakeMinutes, int GraceMinutes, IReadOnlyCollection<string>? PermanentClients = null);

/// <summary>What to do and why: <see cref="Reasons"/> are the codes of every reason the NAS stays awake (empty while it may sleep), <see cref="LastActiveAt"/> the new value to keep for the next round.</summary>
public sealed record SleepVerdict(SleepAction Action, string Code, IReadOnlyList<string> Reasons, DateTimeOffset? LastActiveAt)
{
    /// <summary>The devices behind the reason <c>open_connections</c>: one line per client and kind, at most <see cref="SleepDecision.MaxBlockers"/>.</summary>
    public IReadOnlyList<ConnectionFact> AwakeBy { get; init; } = [];
}

/// <summary>
/// The rule of PLAN 6 as pure logic. The NAS may sleep only when none of these holds: the pause switch (automatics off), an open window (weekly, care or "stay until"), a lease, the minimum awake time after a wake, a job running,
/// an open connection on a share, a degraded volume or disk, facts that are unknown. Then it waits the grace time after the last reason ended. A mistake costs power, never data (DECISIONS 2): every doubt is a reason to stay awake.
/// </summary>
public static class SleepDecision
{
    public const string Paused = "paused", Window = "window", Care = "care", Stay = "stay", Lease = "lease", MinAwake = "min_awake", AwakeUnknown = "awake_unknown", FactsUnknown = "facts_unknown",
        NoVolumes = "no_volumes", Degraded = "degraded", Busy = "busy", Connections = "open_connections", Grace = "grace", NotReachable = "not_reachable", Ok = "ok";

    /// <summary>
    /// Whether an open connection keeps the NAS awake. Every connection does, except an idle one of a client the owner named as a permanent connection (the home server keeps its shares mounted all day, "Dauerverbindungen"): that one blocks only when the NAS
    /// says it has an open file or a running transfer. When the NAS does not say (<see cref="ConnectionFact.Active"/> null), a listed client counts as idle, as the owner decided. A client that is not listed, or not an IP address, always blocks.
    /// </summary>
    public static bool Blocks(ConnectionFact c, IReadOnlyCollection<string>? permanent) =>
        !(permanent is { Count: > 0 } && NasInput.NormalizeClient(c.Client) is { } client && permanent.Contains(client) && c.Active != true);

    public const int MaxBlockers = 20;

    /// <summary>The connections that keep the NAS awake, a device with several of one kind once (an open file on any of them counts).</summary>
    private static List<ConnectionFact> BlockersOf(NasFacts f, IReadOnlyCollection<string>? permanent) =>
        [.. f.Connections.Where(c => Blocks(c, permanent)).GroupBy(c => (c.Type, c.Client))
            .Select(g => new ConnectionFact(g.Key.Type, g.Key.Client, g.Any(c => c.Active == true) ? true : g.Any(c => c.Active is null) ? null : false)).Take(MaxBlockers)];

    public static SleepVerdict Decide(SleepInput i)
    {
        if (!i.Reachable) return new SleepVerdict(SleepAction.StayAwake, NotReachable, [], i.LastActiveAt);
        var reasons = new List<string>();
        IReadOnlyList<ConnectionFact> blockers = [];
        if (!i.AutomaticsOn) reasons.Add(Paused);
        if (i.Windows.Open.Any(w => w.Kind == WindowKind.Weekly)) reasons.Add(Window);
        if (i.Windows.Open.Any(w => w.Kind == WindowKind.Care)) reasons.Add(Care);
        if (i.Windows.Open.Any(w => w.Kind == WindowKind.Stay)) reasons.Add(Stay);
        if (i.ActiveLeases > 0) reasons.Add(Lease);
        if (i.AwakeSince is not { } since) reasons.Add(AwakeUnknown);
        else if (i.Now < since.AddMinutes(i.MinAwakeMinutes)) reasons.Add(MinAwake);
        if (i.Facts is not { } f) reasons.Add(FactsUnknown);
        else
        {
            if (f.Volumes.Count == 0) reasons.Add(NoVolumes);
            if (f.Volumes.Any(v => !v.Healthy) || f.Disks.Any(d => !d.Healthy)) reasons.Add(Degraded);
            if (f.BusyJobs.Count > 0) reasons.Add(Busy);
            blockers = BlockersOf(f, i.PermanentClients);
            if (blockers.Count > 0) reasons.Add(Connections);
        }
        if (reasons.Count > 0) return new SleepVerdict(SleepAction.StayAwake, reasons[0], reasons, i.Now) { AwakeBy = blockers };
        // no reason left: the grace time counts from the last round that had one (a first round without one starts it now)
        var last = i.LastActiveAt ?? i.Now;
        if (i.Now < last.AddMinutes(i.GraceMinutes)) return new SleepVerdict(SleepAction.StayAwake, Grace, [], last);
        return new SleepVerdict(SleepAction.Sleep, Ok, [], last);
    }
}
