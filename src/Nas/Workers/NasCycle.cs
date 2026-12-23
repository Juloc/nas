using Base.Core;
using Base.Service;

namespace Nas;

/// <summary>What one round of the loop needs from the database: the settings, the plan, the leases that are not ended. The account's password is already opened in <see cref="Connection"/> (null: no account or no password).</summary>
public sealed record CycleSnapshot(NasConfig Config, NasConnection? Connection, IReadOnlyList<WindowRow> Windows, IReadOnlyList<Lease> LiveLeases, DateTimeOffset? StuckSince = null);

/// <summary>The loop's door to the database, as an interface so a test runs a round without one.</summary>
public interface ICycleStore
{
    Task<CycleSnapshot> LoadAsync(CancellationToken ct);
    Task SaveFactsAsync(DateTimeOffset at, NasFacts facts, CancellationToken ct);
    Task SaveStateAsync(DateTimeOffset? awakeSince, DateTimeOffset? lastActiveAt, DateTimeOffset probedAt, string? lastError, string reasons, IReadOnlyList<ConnectionFact> awakeBy, CancellationToken ct);
    /// <summary>The wake that was watched is over (the NAS answered, or the time ran out): forgets it, and when the NAS came up after <paramref name="observedSeconds"/> keeps that in the average for "readyInSeconds".</summary>
    Task ClearWakeAsync(int? observedSeconds, CancellationToken ct);
    /// <summary>Since when nothing but trouble has held the NAS awake (null: it is not).</summary>
    Task SaveStuckAsync(DateTimeOffset? since, CancellationToken ct);
    Task EndLeaseAsync(Guid id, DateTimeOffset at, string reason, CancellationToken ct);
    Task AddEventAsync(DateTimeOffset at, string kind, string app, string person, string detail, CancellationToken ct);
}

/// <summary>What a round did, for the log line and the tests: a short code, never anything of the NAS's own text.</summary>
public sealed record CycleResult(string Code, SleepVerdict? Verdict = null);

/// <summary>
/// One round of the background loop (PLAN 4): end the leases that ran out; probe; if it is up, read the facts (login, read, logout) and store them; decide; on "sleep" check everything again right before and only then shut down. While the automatics
/// are off, or without an account, nothing at all is sent to the NAS. Every doubt keeps the NAS awake. A wake that was sent (PLAN 5) is watched here: the NAS counts as waking until both ports answer, the minimum awake time starts then, and after
/// <see cref="WakeGiveUp"/> without an answer the round says so in the history and lets go. Events carry codes, never a password and never text of the NAS.
/// </summary>
public sealed class NasCycle(ICycleStore store, NasAdapters adapters, TimeProvider clock, Func<TimeZoneInfo> zone, NasNotices? notices = null)
{
    public const string Off = "off", Down = "down", Waking = "waking", Stayed = "awake", Slept = "slept", Rechecked = "recheck_stayed", SleepFailed = "sleep_failed";

    /// <summary>How long a sent wake is watched before the app gives up (PLAN 5: 5 minutes; a DS412+ boots in 1 to 3).</summary>
    public static readonly TimeSpan WakeGiveUp = TimeSpan.FromMinutes(5);

    public async Task<CycleResult> RunOnceAsync(CancellationToken ct)
    {
        var snap = await store.LoadAsync(ct);
        var cfg = snap.Config;
        var now = clock.GetUtcNow();
        snap = await ExpireLeasesAsync(snap, now, ct);          // a lease that was not renewed ends by itself, also while the NAS is down or the automatics are off (the database only, nothing is sent)
        if (!cfg.Automatics || snap.Connection is null)
        {
            if (cfg.WakeSentAt is not null) await store.ClearWakeAsync(null, ct);          // nothing is watched while the app is not to contact the NAS
            if (snap.StuckSince is not null) await store.SaveStuckAsync(null, ct);
            return new CycleResult(Off);
        }

        var adapter = adapters.Create(snap.Connection);
        var probe = await adapter.ProbeAsync(ct);
        if (!probe.Reachable)
        {
            await store.SaveStateAsync(null, cfg.LastActiveAt, now, null, "", [], ct);
            if (snap.StuckSince is not null) await store.SaveStuckAsync(null, ct);
            if (cfg.AwakeSince is not null && notices is not null) await notices.SleptAsync(ct);          // it was up and is not any more
            if (cfg.WakeSentAt is not { } sent) return new CycleResult(Down);
            if (now - sent < WakeGiveUp) return new CycleResult(Waking);
            await store.AddEventAsync(now, "wake", cfg.WakeApp, cfg.WakePerson, "timeout", ct);
            await store.ClearWakeAsync(null, ct);
            if (notices is not null) await notices.WakeFailedAsync(noAnswer: true, ct);
            return new CycleResult(Down);
        }
        if (cfg.WakeSentAt is { } woken)
        {
            // the NAS the app woke is up: how long it took (the average for "readyInSeconds") and who woke it
            var seconds = (int)Math.Max(0, (now - woken).TotalSeconds);
            await store.AddEventAsync(now, "wake", cfg.WakeApp, cfg.WakePerson, "up:" + seconds, ct);
            await store.ClearWakeAsync(seconds, ct);
        }
        else if (cfg.AwakeSince is null) await store.AddEventAsync(now, "wake", "", "", "seen_up", ct);       // seen up without a wake of ours: somebody else started it
        var awakeSince = cfg.AwakeSince ?? now;          // the minimum awake time counts from the moment the NAS was seen up (after a wake: when both ports answered)

        var read = await adapter.FactsAsync(ct);
        if (read.Ok) await store.SaveFactsAsync(now, read.Value, ct);
        else if (cfg.LastError != read.Error!.Code) await store.AddEventAsync(now, "read_failed", "", "", read.Error.Code, ct);     // once per kind of failure, not every two minutes

        var verdict = Decide(snap, probe.Reachable, read.Ok ? read.Value : null, awakeSince, cfg.LastActiveAt, now);
        await store.SaveStateAsync(awakeSince, verdict.LastActiveAt, now, read.Ok ? null : read.Error!.Code, Reasons(verdict), verdict.AwakeBy, ct);
        await WatchStuckAsync(snap, verdict, now, ct);
        if (verdict.Action != SleepAction.Sleep) return new CycleResult(Stayed, verdict);

        // right before: everything is read again, with a fresh plan and fresh leases, and must say "sleep" a second time
        snap = await store.LoadAsync(ct);
        if (!snap.Config.Automatics || snap.Connection is null) return new CycleResult(Off);
        adapter = adapters.Create(snap.Connection);
        now = clock.GetUtcNow();
        snap = await ExpireLeasesAsync(snap, now, ct);
        var probe2 = await adapter.ProbeAsync(ct);
        var read2 = probe2.Reachable ? await adapter.FactsAsync(ct) : default;
        var again = Decide(snap, probe2.Reachable, probe2.Reachable && read2.Ok ? read2.Value : null, awakeSince, verdict.LastActiveAt, now);
        if (again.Action != SleepAction.Sleep)
        {
            await store.AddEventAsync(now, "refused", "", "", "sleep_recheck:" + again.Code, ct);
            await store.SaveStateAsync(awakeSince, again.LastActiveAt, now, null, Reasons(again), again.AwakeBy, ct);
            return new CycleResult(Rechecked, again);
        }
        var shutdown = await adapter.SleepAsync(ct);
        if (!shutdown.Ok)
        {
            await store.AddEventAsync(now, "refused", "", "", "sleep_failed:" + shutdown.Error!.Code, ct);
            return new CycleResult(SleepFailed, again);
        }
        await store.AddEventAsync(now, "sleep", "", "", "ok", ct);
        await store.SaveStateAsync(null, null, now, null, "", [], ct);
        if (notices is not null) await notices.SleptAsync(ct);
        return new CycleResult(Slept, again);
    }

    // how long nothing but trouble has held the NAS awake; a pause in the rounds (the server was off) starts the run anew, because nobody looked
    private async Task WatchStuckAsync(CycleSnapshot snap, SleepVerdict verdict, DateTimeOffset now, CancellationToken ct)
    {
        var before = snap.Config.LastProbeAt is { } probed && now - probed > StatusView.StaleAfter ? null : snap.StuckSince;
        var since = NoticeRules.StuckSince(before, verdict, now);
        if (since != snap.StuckSince) await store.SaveStuckAsync(since, ct);
        if (notices is not null && since is not null && NoticeRules.StuckTooLong(since, now) && NoticeRules.Named(verdict) is { Count: > 0 } named)
            await notices.StayedAwakeAsync(named, verdict.AwakeBy.Select(c => c.Client).Distinct().Count(), ct);
    }

    // the codes of the reasons to stay awake, kept for the status door (it never asks the NAS); empty while the NAS may sleep
    private static string Reasons(SleepVerdict v)
    {
        var text = string.Join(',', v.Reasons);
        return text.Length > 200 ? text[..200] : text;
    }

    // ends the leases that ran out (and says so in the history); what is left is the snapshot's live leases
    private async Task<CycleSnapshot> ExpireLeasesAsync(CycleSnapshot snap, DateTimeOffset now, CancellationToken ct)
    {
        var alive = new List<Lease>();
        foreach (var l in snap.LiveLeases)
        {
            if (Leases.ExpireIfDue(l, now) is { } done)
            {
                await store.EndLeaseAsync(l.Id, done.EndedAt!.Value, Leases.Expired, ct);
                await store.AddEventAsync(now, "lease", l.App, l.Person, "expired", ct);
            }
            else alive.Add(l);
        }
        return snap with { LiveLeases = alive };
    }

    private SleepVerdict Decide(CycleSnapshot snap, bool reachable, NasFacts? facts, DateTimeOffset? awakeSince, DateTimeOffset? lastActive, DateTimeOffset now)
    {
        var cfg = snap.Config;
        var windows = Windows.Evaluate(now, zone(), snap.Windows, new CareWindow(cfg.CareFrom, cfg.CareTo), new WindowOverrides(cfg.SkipDate, cfg.StayUntil));
        return SleepDecision.Decide(new SleepInput(now, cfg.Automatics, reachable, facts, awakeSince, lastActive, windows, Leases.ActiveCount(snap.LiveLeases, now), cfg.MinAwakeMinutes, cfg.GraceMinutes, cfg.PermanentClients));
    }
}
