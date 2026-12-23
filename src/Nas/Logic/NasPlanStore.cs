using Base.Data;
using Npgsql;

namespace Nas;

/// <summary>One line of the history (the table <c>events</c>): plain text, never a password or a text of the NAS.</summary>
public sealed record EventRow(long Id, DateTimeOffset At, string Kind, string App, string Person, string Detail);

/// <summary>An app's rule as the settings show it: the pair of <see cref="WakeRuleRow"/> flattened for a table.</summary>
public sealed record RuleRow(string App, string Kind, int EveryMinutes, int HoursFrom, int HoursTo, int LeaseMinutes, int LeaseMax,
    DateTimeOffset? CreatedAt = null, string CreatedBy = "", DateTimeOffset? UpdatedAt = null, string UpdatedBy = "");

/// <summary>
/// The statements of the settings areas "Zeitfenster", "Weckregeln" and "Verlauf" (migration 001: windows, rules, leases, events, and the care window and quick buttons of the one NAS row).
/// A method takes a transaction or a read scope and never opens one (SVC-01); the history line of a change is written by the service with <see cref="NasStore.AddEventAsync"/>.
/// </summary>
public static class NasPlanStore
{
    private static RuleRow RuleOf(NpgsqlDataReader r) => new(r.GetString(0), r.GetString(1), r.GetInt32(2), r.GetInt32(3), r.GetInt32(4), r.GetInt32(5), r.GetInt32(6),
        r.IsDBNull(7) ? null : r.GetFieldValue<DateTimeOffset>(7), r.GetString(8), r.IsDBNull(9) ? null : r.GetFieldValue<DateTimeOffset>(9), r.GetString(10));

    private const string RuleColumns = "app, kind, wake_every_min, hours_from, hours_to, lease_minutes, lease_max, created_at, created_by, updated_at, updated_by";

    public static async Task<RuleRow?> ReadRuleAsync(SqlTx tx, string app, CancellationToken ct) =>
        (await tx.QueryAsync($"select {RuleColumns} from rules where app = $1 and app <> 'nas'", RuleOf, ct, app)).FirstOrDefault();

    public static async Task<RuleRow?> ReadRuleAsync(SqlScope sql, string app, CancellationToken ct) =>
        (await sql.QueryAsync($"select {RuleColumns} from rules where app = $1 and app <> 'nas'", RuleOf, ct, app)).FirstOrDefault();

    /// <summary>The rule, its row locked until the transaction ends: no lease of the app can start meanwhile (a lease refers to the rule).</summary>
    public static async Task<RuleRow?> LockRuleAsync(SqlTx tx, string app, CancellationToken ct) =>
        (await tx.QueryAsync($"select {RuleColumns} from rules where app = $1 and app <> 'nas' for update", RuleOf, ct, app)).FirstOrDefault();

    public static async Task<bool> HasLiveLeaseAsync(SqlTx tx, string app, DateTimeOffset now, CancellationToken ct) =>
        (await tx.QueryAsync("select count(*)::int from leases where app = $1 and ended_at is null and until > $2", static r => r.GetInt32(0), ct, app, now))[0] > 0;

    /// <summary>Removes the rule and, before it, the leases of its app (they refer to it); the history keeps its lines. The caller has checked that none is live.</summary>
    public static async Task DeleteRuleAsync(SqlTx tx, string app, CancellationToken ct)
    {
        await tx.ExecAsync("delete from leases where app = $1", ct, app);
        await tx.ExecAsync("delete from rules where app = $1", ct, app);
    }

    /// <summary>Adds the rule (made by <paramref name="by"/> at <paramref name="at"/>) or changes the one of that app (changed by them then; who made it stays).</summary>
    public static ValueTask<int> UpsertRuleAsync(SqlTx tx, NasInput.Rule r, DateTimeOffset at, string by, CancellationToken ct) =>
        tx.ExecAsync("insert into rules (app, kind, wake_every_min, hours_from, hours_to, lease_minutes, lease_max, created_at, created_by) values ($1, $2, $3, $4, $5, $6, $7, $8, $9) " +
            "on conflict (app) do update set kind = $2, wake_every_min = $3, hours_from = $4, hours_to = $5, lease_minutes = $6, lease_max = $7, updated_at = $8, updated_by = $9", ct,
            r.App, r.Kind, r.EveryMinutes, r.HoursFrom, r.HoursTo, r.LeaseMinutes, r.LeaseMax, at, by);

    /// <summary>What the area "Weckregeln" shows, in one trip: every rule, the leases that are live now (not ended and not run out, the one that ends first at the top) and the devices that held the NAS awake at the last look.</summary>
    public static async Task<(List<RuleRow> Rules, List<Lease> Leases, List<ConnectionFact> AwakeBy)> ReadAccessAsync(SqlScope sql, DateTimeOffset now, CancellationToken ct)
    {
        var batch = sql.Batch();
        var rules = batch.Add($"select {RuleColumns} from rules where app <> 'nas' order by app", RuleOf);
        var leases = batch.Add("select id, app, person, reason, started_at, until, renewed_at, ended_at, end_reason from leases where ended_at is null and until > $1 order by until, id",
            static r => new Lease(r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetFieldValue<DateTimeOffset>(4), r.GetFieldValue<DateTimeOffset>(5),
                r.IsDBNull(6) ? null : r.GetFieldValue<DateTimeOffset>(6), r.IsDBNull(7) ? null : r.GetFieldValue<DateTimeOffset>(7), r.IsDBNull(8) ? null : r.GetString(8)), now);
        var awake = batch.Add("select awake_by from nas where id = 1", static r => System.Text.Json.JsonSerializer.Deserialize<List<ConnectionFact>>(r.GetString(0)) ?? []);
        await batch.RunAsync(ct);
        return (rules.Items, leases.Items, awake.Items is [var devices, ..] ? devices : []);
    }

    public static async Task<int> CountWindowsAsync(SqlTx tx, CancellationToken ct) =>
        (await tx.QueryAsync("select count(*)::int from windows", static r => r.GetInt32(0), ct))[0];

    public static async Task<WindowRow?> ReadWindowAsync(SqlScope sql, Guid id, CancellationToken ct) =>
        (await sql.QueryAsync("select id, days, from_min, to_min, label from windows where id = $1", static r => new WindowRow(r.GetGuid(0), r.GetInt16(1), r.GetInt32(2), r.GetInt32(3), r.GetString(4)), ct, id)).FirstOrDefault();

    public static async Task<WindowRow?> ReadWindowAsync(SqlTx tx, Guid id, CancellationToken ct) =>
        (await tx.QueryAsync("select id, days, from_min, to_min, label from windows where id = $1", static r => new WindowRow(r.GetGuid(0), r.GetInt16(1), r.GetInt32(2), r.GetInt32(3), r.GetString(4)), ct, id)).FirstOrDefault();

    public static ValueTask<int> InsertWindowAsync(SqlTx tx, Guid id, NasInput.Window w, DateTimeOffset at, string by, CancellationToken ct) =>
        tx.ExecAsync("insert into windows (id, days, from_min, to_min, label, created_at, created_by) values ($1, $2, $3, $4, $5, $6, $7)", ct, id, (short)w.Days, w.FromMin, w.ToMin, w.Label, at, by);

    public static ValueTask<int> UpdateWindowAsync(SqlTx tx, Guid id, NasInput.Window w, DateTimeOffset at, string by, CancellationToken ct) =>
        tx.ExecAsync("update windows set days = $2, from_min = $3, to_min = $4, label = $5, updated_at = $6, updated_by = $7 where id = $1", ct, id, (short)w.Days, w.FromMin, w.ToMin, w.Label, at, by);

    public static ValueTask<int> DeleteWindowAsync(SqlTx tx, Guid id, CancellationToken ct) => tx.ExecAsync("delete from windows where id = $1", ct, id);

    public static ValueTask<int> SaveCareAsync(SqlTx tx, NasInput.Care c, CancellationToken ct) =>
        tx.ExecAsync("update nas set care_from = $1, care_to = $2, updated_at = now() where id = 1", ct, c.FromMin, c.ToMin);

    public static ValueTask<int> SetStayUntilAsync(SqlTx tx, DateTimeOffset? until, CancellationToken ct) =>
        tx.ExecAsync("update nas set stay_until = $1, updated_at = now() where id = 1", ct, until);

    public static ValueTask<int> SetSkipDateAsync(SqlTx tx, DateOnly? day, CancellationToken ct) =>
        tx.ExecAsync("update nas set skip_date = $1, updated_at = now() where id = 1", ct, day);

    /// <summary>The newest events first, the ones older than the event of <paramref name="after"/> (a cursor, never an offset, LIST-01), narrowed by kind, app and a span of time (from, to excluded; null: no filter); one more than <paramref name="limit"/> is read to know whether there is a next page.</summary>
    public static async Task<List<EventRow>> ReadEventsAsync(SqlScope sql, long? after, int limit, string? kind, string? app, DateTimeOffset? from, DateTimeOffset? to, CancellationToken ct) =>
        await sql.QueryAsync("select id, at, kind, app, person, detail from events where ($1::bigint is null or id < $1) and ($3::text is null or kind = $3) and ($4::text is null or app = $4) and ($5::timestamptz is null or at >= $5) and ($6::timestamptz is null or at < $6) order by id desc limit $2",
            static r => new EventRow(r.GetInt64(0), r.GetFieldValue<DateTimeOffset>(1), r.GetString(2), r.GetString(3), r.GetString(4), r.GetString(5)), ct, after, limit + 1, kind, app, from, to);
}
