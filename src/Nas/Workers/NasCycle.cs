using Base.Core;
using Base.Service;

namespace Nas;

/// <summary>What one round of the loop needs from the database: the settings, the plan, the leases that are not ended. The account's password is already opened in <see cref="Connection"/> (null: no account or no password).</summary>
public sealed record CycleSnapshot(NasConfig Config, NasConnection? Connection, IReadOnlyList<WindowRow> Windows, IReadOnlyList<Lease> LiveLeases);

/// <summary>The loop's door to the database, as an interface so a test runs a round without one.</summary>
public interface ICycleStore
{
    Task<CycleSnapshot> LoadAsync(CancellationToken ct);
    Task SaveFactsAsync(DateTimeOffset at, NasFacts facts, CancellationToken ct);
    Task SaveStateAsync(DateTimeOffset? awakeSince, DateTimeOffset? lastActiveAt, DateTimeOffset probedAt, string? lastError, CancellationToken ct);
    Task EndLeaseAsync(Guid id, DateTimeOffset at, string reason, CancellationToken ct);
    Task AddEventAsync(DateTimeOffset at, string kind, string app, string person, string detail, CancellationToken ct);
}

/// <summary>What a round did, for the log line and the tests: a short code, never anything of the NAS's own text.</summary>
public sealed record CycleResult(string Code, SleepVerdict? Verdict = null);

/// <summary>
/// One round of the background loop (PLAN 4): probe; if it is up, read the facts (login, read, logout) and store them; decide; on "sleep" check everything again right before and only then shut down. While the automatics are off, or without
/// an account, nothing at all is sent to the NAS. Every doubt keeps the NAS awake. Events carry codes, never a password and never text of the NAS.
/// </summary>
public sealed class NasCycle(ICycleStore store, NasAdapters adapters, TimeProvider clock, Func<TimeZoneInfo> zone)
{
    public const string Off = "off", Down = "down", Stayed = "awake", Slept = "slept", Rechecked = "recheck_stayed", SleepFailed = "sleep_failed";

    public async Task<CycleResult> RunOnceAsync(CancellationToken ct)
    {
        var snap = await store.LoadAsync(ct);
        var cfg = snap.Config;
        if (!cfg.Automatics || snap.Connection is null) return new CycleResult(Off);

        var adapter = adapters.Create(snap.Connection);
        var now = clock.GetUtcNow();
        var probe = await adapter.ProbeAsync(ct);
        if (!probe.Reachable)
        {
            await store.SaveStateAsync(null, cfg.LastActiveAt, now, null, ct);
            return new CycleResult(Down);
        }
        if (cfg.AwakeSince is null) await store.AddEventAsync(now, "wake", "", "", "seen_up", ct);       // seen up: who woke it is known to the waker (M2), not here
        var awakeSince = cfg.AwakeSince ?? now;

        var read = await adapter.FactsAsync(ct);
        if (read.Ok) await store.SaveFactsAsync(now, read.Value, ct);
        else if (cfg.LastError != read.Error!.Code) await store.AddEventAsync(now, "read_failed", "", "", read.Error.Code, ct);     // once per kind of failure, not every two minutes

        var verdict = await Decide(snap, probe.Reachable, read.Ok ? read.Value : null, awakeSince, cfg.LastActiveAt, now, ct);
        await store.SaveStateAsync(awakeSince, verdict.LastActiveAt, now, read.Ok ? null : read.Error!.Code, ct);
        if (verdict.Action != SleepAction.Sleep) return new CycleResult(Stayed, verdict);

        // right before: everything is read again, with a fresh plan and fresh leases, and must say "sleep" a second time
        snap = await store.LoadAsync(ct);
        if (!snap.Config.Automatics || snap.Connection is null) return new CycleResult(Off);
        adapter = adapters.Create(snap.Connection);
        now = clock.GetUtcNow();
        var probe2 = await adapter.ProbeAsync(ct);
        var read2 = probe2.Reachable ? await adapter.FactsAsync(ct) : default;
        var again = await Decide(snap, probe2.Reachable, probe2.Reachable && read2.Ok ? read2.Value : null, awakeSince, verdict.LastActiveAt, now, ct);
        if (again.Action != SleepAction.Sleep)
        {
            await store.AddEventAsync(now, "refused", "", "", "sleep_recheck:" + again.Code, ct);
            await store.SaveStateAsync(awakeSince, again.LastActiveAt, now, null, ct);
            return new CycleResult(Rechecked, again);
        }
        var shutdown = await adapter.SleepAsync(ct);
        if (!shutdown.Ok)
        {
            await store.AddEventAsync(now, "refused", "", "", "sleep_failed:" + shutdown.Error!.Code, ct);
            return new CycleResult(SleepFailed, again);
        }
        await store.AddEventAsync(now, "sleep", "", "", "ok", ct);
        await store.SaveStateAsync(null, null, now, null, ct);
        return new CycleResult(Slept, again);
    }

    // expires the leases that ran out (and says so in the history), then asks the pure decision
    private async Task<SleepVerdict> Decide(CycleSnapshot snap, bool reachable, NasFacts? facts, DateTimeOffset? awakeSince, DateTimeOffset? lastActive, DateTimeOffset now, CancellationToken ct)
    {
        var active = 0;
        foreach (var l in snap.LiveLeases)
        {
            if (Leases.ExpireIfDue(l, now) is { } done)
            {
                await store.EndLeaseAsync(l.Id, done.EndedAt!.Value, Leases.Expired, ct);
                await store.AddEventAsync(now, "lease", l.App, l.Person, "expired", ct);
            }
            else active++;
        }
        var cfg = snap.Config;
        var windows = Windows.Evaluate(now, zone(), snap.Windows, new CareWindow(cfg.CareFrom, cfg.CareTo), new WindowOverrides(cfg.SkipDate, cfg.StayUntil));
        return SleepDecision.Decide(new SleepInput(now, cfg.Automatics, reachable, facts, awakeSince, lastActive, windows, active, cfg.MinAwakeMinutes, cfg.GraceMinutes, cfg.PermanentClients));
    }
}
