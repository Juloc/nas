using Base.Core;
using Base.Data;
using Base.Service;
using Npgsql;

namespace Nas.Wake;

/// <summary>A request for a lease. The app and its connection are what the door made of the key (never what the caller wrote); <see cref="Person"/> and <see cref="Reason"/> are only for the history.</summary>
public sealed record LeaseRequest(string App, Guid? Owner, string Person, string Reason, int? Minutes, bool Confirmed, bool ByPerson = false, bool FromOwnUi = false);

/// <summary>What a request for a lease answers: the lease, whether the NAS is up or waking, the seconds until it is ready, and until when the lease holds.</summary>
public sealed record LeaseAnswer(Guid LeaseId, string State, int ReadyInSeconds, DateTimeOffset Until);

public sealed record LeaseRenew(string App, Guid? Owner, Guid Id, int? Minutes);

/// <summary><see cref="Strict"/>: ending a lease that has ended already is an error (a tool must never say "ok" for nothing); the door says "done" again.</summary>
public sealed record LeaseEnd(string App, Guid? Owner, Guid Id, bool Strict = false);

/// <summary>
/// The one place that makes, renews and ends a lease for the door and for the tool door (PLAN 6, 8). It owns its transactions, because a request probes the NAS and may send a wake (another server) and must not hold a transaction while it does:
/// the services that call it are <see cref="Op.Execute"/> (SVC-01). One request is decided at a time (a lock in this process), so two requests of the AI cannot both pass "once in 60 minutes".
/// Rules: the verdict is <see cref="Rates.Check"/> over the app's row in <c>rules</c> (an app without a row is not allowed); a wake is sent only when the NAS is off by a probe and not already waking, and only when the verdict allows it;
/// a lease belongs to the app and the connection that made it, and no other can renew or end it; every outcome, a refusal too, is a line of the history with app, person and reason, never a key or a text of the other side.
/// </summary>
public sealed class LeaseDesk(NpgsqlDataSource db, NasAdapters adapters, IWaker waker, WakeSignal signal, TimeProvider clock, Func<TimeZoneInfo> zone, NasNotices? notices = null)
{
    /// <summary>The most leases of one app that may be live at once (a caller that renews does not need more; this stops a loop that asks again and again).</summary>
    public const int MaxLive = 20;

    private readonly SemaphoreSlim _gate = new(1, 1);

    public async Task<Result<LeaseAnswer>> RequestAsync(LeaseRequest r, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try { return await RequestLockedAsync(r, ct); }
        finally { _gate.Release(); }
    }

    private async Task<Result<LeaseAnswer>> RequestLockedAsync(LeaseRequest r, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var tz = zone();
        var local = TimeZoneInfo.ConvertTime(now, tz);
        var dayStart = new DateTimeOffset(local.Date, tz.GetUtcOffset(local.Date));
        var (cfg, rule, history, windows, live) = await db.InTransactionAsync(async (conn, tx) =>
        {
            var t = SqlTx.Over(conn, tx);
            var own = r.App == OwnButton.App && !r.FromOwnUi;          // the row of the own button is not for an app that calls itself "nas"
            return (await NasStore.ReadConfigAsync(t, ct), own ? null : await NasStore.ReadRuleAsync(t, r.App, ct), await NasStore.ReadHistoryAsync(t, r.App, dayStart, ct),
                await NasStore.ReadWindowsAsync(t, ct), await NasStore.CountActiveLeasesAsync(t, r.App, r.Owner, now, ct));
        }, ct);

        // the pause switch and the care window are looked at by the verdict; an app without a rule is not allowed
        var open = Windows.Evaluate(now, tz, windows, new CareWindow(cfg.CareFrom, cfg.CareTo), new WindowOverrides(cfg.SkipDate, cfg.StayUntil));
        var waking = cfg.WakeSentAt is { } sent && now - sent < NasCycle.WakeGiveUp;
        var up = false;
        if (rule is not null && cfg.Address.Length > 0 && !waking) up = (await adapters.Create(ProbeOnly(cfg)).ProbeAsync(ct)).Reachable;       // only a TCP connect to the two ports, never a login
        var verdict = Rates.Check(rule?.Wake, new WakeAsk(r.App, r.Confirmed, r.FromOwnUi, up || waking, cfg.Automatics, open.CareOpen, r.ByPerson), history, now, tz, cfg.DailyWakeCap);
        if (!verdict.Allowed) return await RefuseAsync(r.App, r.Person, "", r.Reason, Refusal(verdict), now, ct);
        if (cfg.Address.Length == 0) return await RefuseAsync(r.App, r.Person, "", r.Reason, Error.Conflict(NasErrors.NotConfigured, "The NAS has no address yet."), now, ct);
        if (live >= MaxLive) return await RefuseAsync(r.App, r.Person, "", r.Reason, new Error(ErrorKind.TooMany, "too_many_leases", "Too many leases are open for this app. Renew one instead.", RetryAfter: 60), now, ct);

        var lease = Leases.Create(rule!.Lease, r.App, r.Person, r.Reason, r.Minutes, now, Ids.New());
        var wake = !up && !waking;
        if (wake)
        {
            var sentOk = await waker.WakeAsync(new WakeTarget(cfg.JulosHost, cfg.JulosPerson, cfg.WolTarget), ct);
            if (!sentOk.Ok)
            {
                await WriteAsync(now, "wake", r.App, r.Person, "failed:" + sentOk.Error!.Code, ct);
                if (notices is not null) await notices.WakeFailedAsync(noAnswer: false, ct);
                return sentOk.Error;
            }
        }
        await db.InTransactionAsync(async (conn, tx) =>
        {
            var t = SqlTx.Over(conn, tx);
            await NasStore.InsertLeaseAsync(t, lease, r.Owner, ct);
            await NasStore.AddEventAsync(t, now, "lease", r.App, r.Person, Detail("new", r.Reason), ct);
            if (wake)
            {
                await NasStore.MarkWakeSentAsync(t, now, r.App, r.Person, ct);
                await NasStore.AddEventAsync(t, now, "wake", r.App, r.Person, r.ByPerson ? "sent:person" : "sent", ct);          // the daily cap counts both; the least time of the app only "sent"
            }
        }, ct);
        if (wake) signal.Poke();          // the loop watches the NAS from now on
        if (up) return new LeaseAnswer(lease.Id, NasStates.Awake, 0, lease.Until);
        var left = wake ? cfg.TypicalWakeSeconds : Math.Max(5, cfg.TypicalWakeSeconds - (int)(now - cfg.WakeSentAt!.Value).TotalSeconds);
        return new LeaseAnswer(lease.Id, NasStates.Waking, left, lease.Until);
    }

    public async Task<Result<LeaseAnswer>> RenewAsync(LeaseRenew r, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        return await db.InTransactionAsync<Result<LeaseAnswer>>(async (conn, tx) =>
        {
            var t = SqlTx.Over(conn, tx);
            var row = await NasStore.ReadLeaseAsync(t, r.Id, ct);
            var rule = row is null ? null : await NasStore.ReadRuleAsync(t, r.App, ct);
            if (row is null || row.Lease.App != r.App || row.OwnerId != r.Owner || rule is null)
                return await Refused(t, now, r.App, "", "renew", NotFound(), ct);
            var renewed = Leases.Renew(row.Lease, rule.Lease, r.Minutes, now);
            if (!renewed.Ok) return await Refused(t, now, r.App, row.Lease.Person, "renew", renewed.Error!, ct);
            await NasStore.RenewLeaseAsync(t, renewed.Value, ct);
            await NasStore.AddEventAsync(t, now, "lease", r.App, row.Lease.Person, "renew", ct);
            return new LeaseAnswer(r.Id, NasStates.Awake, 0, renewed.Value.Until);
        }, ct);
    }

    public async Task<Result<None>> EndAsync(LeaseEnd r, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        return await db.InTransactionAsync<Result<None>>(async (conn, tx) =>
        {
            var t = SqlTx.Over(conn, tx);
            var row = await NasStore.ReadLeaseAsync(t, r.Id, ct);
            if (row is null || row.Lease.App != r.App || row.OwnerId != r.Owner)
                return await Refused(t, now, r.App, "", "release", NotFound(), ct);
            if (row.Lease.EndedAt is not null || now >= row.Lease.Until)
                return r.Strict ? Error.Conflict("lease.unchanged", "The lease had ended already.") : new None();
            await NasStore.EndLeaseAsync(t, r.Id, now, Leases.Released, ct);
            await NasStore.AddEventAsync(t, now, "lease", r.App, row.Lease.Person, "released", ct);
            return new None();
        }, ct);
    }

    // what the history keeps of a refusal: the code, then what the app said it was for
    private static string Detail(string code, string reason) => reason.Length > 0 ? code + ":" + reason : code;

    private static Error NotFound() => Error.NotFound("lease_not_found", "There is no such lease of this app.");

    private static async Task<Error> Refused(SqlTx t, DateTimeOffset now, string app, string person, string what, Error error, CancellationToken ct)
    {
        await NasStore.AddEventAsync(t, now, "refused", app, person, what + ":" + error.Code, ct);
        return error;
    }

    private async Task<Result<LeaseAnswer>> RefuseAsync(string app, string person, string what, string reason, Error error, DateTimeOffset now, CancellationToken ct)
    {
        await WriteAsync(now, "refused", app, person, Detail(error.Code, reason), ct);
        return error;
    }

    private Task WriteAsync(DateTimeOffset now, string kind, string app, string person, string detail, CancellationToken ct) =>
        db.InTransactionAsync(async (conn, tx) => await NasStore.AddEventAsync(SqlTx.Over(conn, tx), now, kind, app, person, detail, ct), ct);

    // a verdict as the error the door answers: 429 with the seconds to wait, 409 paused, 403 for the rest
    private static Error Refusal(WakeVerdict v) => v.Code switch
    {
        WakeCodes.TooSoon => new Error(ErrorKind.TooMany, v.Code, "This app asked too soon after its last lease.", RetryAfter: v.RetryAfterSeconds),
        WakeCodes.DailyCap => new Error(ErrorKind.TooMany, v.Code, "The NAS was woken as often as the daily limit allows.", RetryAfter: v.RetryAfterSeconds),
        WakeCodes.Paused => Error.Conflict(v.Code, "The automatics of the NAS are off."),
        _ => Error.Forbidden(v.Code, "This app may not wake the NAS now."),
    };

    // a probe asks only the two ports; it needs the address and the port, not the account
    internal static NasConnection ProbeOnly(NasConfig cfg) => new(cfg.Address, cfg.DsmPort, cfg.DsmHttps, cfg.TrustOwnCert, "", new NasSecret(""));
}
