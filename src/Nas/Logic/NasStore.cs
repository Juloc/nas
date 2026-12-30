using Base.Accounts;
using Base.Data;
using Npgsql;

namespace Nas;

/// <summary>
/// The statements on the tables of the NAS (migration 001). A method takes a transaction and never opens one (SVC-01). The DSM password is sealed with the base's <see cref="SecretBox"/> (CODE-03: no crypto of our own),
/// bound to this one row, and is opened only by <see cref="OpenPassword"/> for the moment the adapter logs in. Nothing here logs.
/// </summary>
/// <summary>A lease with the connected app that made it (its id in the connected apps; null when the AI's tool door made it).</summary>
public sealed record LeaseRow(Lease Lease, Guid? OwnerId);

/// <summary>An app's rule: what it may ask (<see cref="WakeRule"/>) and what lease it gets (<see cref="LeaseRule"/>).</summary>
public sealed record WakeRuleRow(WakeRule Wake, LeaseRule Lease);

public sealed class NasStore(SecretBox box, NpgsqlDataSource db)
{
    // the sealed password is bound to this fixed id, so a copy of the value in another row or column does not open
    private static readonly Guid PasswordOwner = new("6d0e9a1c-3b52-4f0a-9c7e-2a41b8d5f301");

    public const int KeepEvents = 2000;
    public static readonly TimeSpan KeepFacts = TimeSpan.FromDays(7);

    public static async Task<NasConfig> ReadConfigAsync(SqlTx tx, CancellationToken ct) =>
        (await tx.QueryAsync($"select {NasConfig.Columns} from nas where id = 1", NasConfig.From, ct))[0];

    /// <summary>The account for the adapter, or null when there is no password or it cannot be opened (another key, damaged): the loop then does not contact the NAS.</summary>
    public async Task<NasConnection?> OpenConnectionAsync(SqlTx tx, NasConfig config, CancellationToken ct)
    {
        if (!config.CanContact) return null;
        var sealedValue = (await tx.QueryAsync("select password_sealed from nas where id = 1", static r => r.IsDBNull(0) ? null : r.GetFieldValue<byte[]>(0), ct))[0];
        if (sealedValue is null || box.Decrypt(sealedValue, PasswordOwner) is not { } plain) return null;
        return new NasConnection(config.Address, config.DsmPort, config.DsmHttps, config.TrustOwnCert, config.AccountName, new NasSecret(plain))
        {
            Certificate = new NasCertificate(config.CertPin, config.CertSeen.Length > 0, (pin, seen, token) => SaveCertificateAsync(config.Address, config.DsmPort, pin, seen, token)),
        };
    }

    // only for the place it was seen at, and never over another remembered one: two first connections agree on the one that was written first
    private async Task SaveCertificateAsync(string address, int port, string pin, string seen, CancellationToken ct)
    {
        await using var cmd = db.CreateCommand("update nas set cert_pin = $3, cert_seen = $4 where id = 1 and address = $1 and dsm_port = $2 and cert_pin in ('', $3)");
        foreach (var value in new object[] { address, port, pin, seen }) cmd.Parameters.Add(new NpgsqlParameter { Value = value });
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public byte[] SealPassword(string plain) => box.Encrypt(plain, PasswordOwner);

    public static ValueTask<int> SavePlaceAsync(SqlTx tx, NasInput.Place p, CancellationToken ct) =>
        tx.ExecAsync("update nas set address = $1, mac = $2, broadcast = $3, dsm_port = $4, dsm_https = $5, trust_own_cert = $6, shares = $7, permanent_clients = $8, julos_host = $9, julos_person = $10, wol_target = $11, updated_at = now() where id = 1", ct,
            p.Address, p.Mac, p.Broadcast, p.DsmPort, p.DsmHttps, p.TrustOwnCert, p.Shares, p.PermanentClients, p.JulosHost, p.JulosPerson, p.WolTarget);

    /// <summary>The NAS moved (another address or port) or lost https: the password was typed for the old place and goes; another address or port also forgets the certificate.</summary>
    public static ValueTask<int> ForgetForNewPlaceAsync(SqlTx tx, bool otherMachine, CancellationToken ct) =>
        tx.ExecAsync("update nas set password_sealed = null, cert_pin = case when $1 then '' else cert_pin end, cert_seen = case when $1 then '' else cert_seen end where id = 1", ct, otherMachine);

    /// <summary>Trusts the certificate that was refused, when it is still the one the question showed.</summary>
    public static async ValueTask<bool> TrustCertificateAsync(SqlTx tx, string fingerprint, CancellationToken ct) =>
        await tx.ExecAsync("update nas set cert_pin = cert_seen, cert_seen = '', last_error = null, updated_at = now() where id = 1 and cert_seen = $1 and cert_seen <> ''", ct, fingerprint) == 1;

    /// <summary>Saves the account name; a new password replaces the sealed one, no new password keeps it. An empty account name takes the password away too.</summary>
    public async ValueTask SaveAccessAsync(SqlTx tx, NasInput.Access a, CancellationToken ct)
    {
        if (a.AccountName.Length == 0)
            await tx.ExecAsync("update nas set account_name = '', password_sealed = null, automatics = false, updated_at = now() where id = 1", ct);
        else if (a.NewPassword is { } pw)
            await tx.ExecAsync("update nas set account_name = $1, password_sealed = $2, updated_at = now() where id = 1", ct, a.AccountName, SealPassword(pw));
        else
            await tx.ExecAsync("update nas set account_name = $1, updated_at = now() where id = 1", ct, a.AccountName);
    }

    public static ValueTask<int> SetAutomaticsAsync(SqlTx tx, bool on, CancellationToken ct) =>
        tx.ExecAsync("update nas set automatics = $1, updated_at = now() where id = 1", ct, on);

    /// <summary>Remembers what the loop saw: since when the NAS has been up, when a reason to stay awake last held, the last probe, the last read error (a code) and the devices that held it awake.</summary>
    public static ValueTask<int> SaveStateAsync(SqlTx tx, DateTimeOffset? awakeSince, DateTimeOffset? lastActiveAt, DateTimeOffset probedAt, string? lastError, string reasons, IReadOnlyList<ConnectionFact> awakeBy, CancellationToken ct) =>
        tx.ExecAsync("update nas set awake_since = $1, last_active_at = $2, last_probe_at = $3, last_error = $4, last_reasons = $5, awake_by = $6::jsonb where id = 1", ct, awakeSince, lastActiveAt, probedAt, lastError, reasons, System.Text.Json.JsonSerializer.Serialize(awakeBy));

    /// <summary>The watched wake is over. After a wake that took <paramref name="observedSeconds"/> the average for "readyInSeconds" moves a quarter of the way there (10 s to 15 min).</summary>
    public static ValueTask<int> ClearWakeAsync(SqlTx tx, int? observedSeconds, CancellationToken ct) =>
        tx.ExecAsync("update nas set wake_sent_at = null, wake_app = '', wake_person = '', typical_wake_seconds = case when $1::int is null then typical_wake_seconds else least(900, greatest(10, (typical_wake_seconds * 3 + $1::int) / 4)) end where id = 1", ct, observedSeconds);

    /// <summary>A wake was sent for <paramref name="app"/> and <paramref name="person"/>: the loop now watches until both ports answer.</summary>
    public static ValueTask<int> MarkWakeSentAsync(SqlTx tx, DateTimeOffset at, string app, string person, CancellationToken ct) =>
        tx.ExecAsync("update nas set wake_sent_at = $1, wake_app = $2, wake_person = $3 where id = 1", ct, at, app, person);

    public static async ValueTask AddEventAsync(SqlTx tx, DateTimeOffset at, string kind, string app, string person, string detail, CancellationToken ct)
    {
        await tx.ExecAsync("insert into events (at, kind, app, person, detail) values ($1, $2, $3, $4, $5)", ct, at, kind, app, person, detail.Length > 200 ? detail[..200] : detail);
        await tx.ExecAsync("delete from events where id <= (select max(id) from events) - $1", ct, (long)KeepEvents);
    }

    private const string WindowsSql = "select id, days, from_min, to_min, label, created_at, created_by, updated_at, updated_by from windows order by from_min, id";
    private const string LeaseColumns = "id, app, person, reason, started_at, until, renewed_at, ended_at, end_reason, owner_id";

    private static WindowRow WindowOf(NpgsqlDataReader r) => new(r.GetGuid(0), r.GetInt16(1), r.GetInt32(2), r.GetInt32(3), r.GetString(4),
        r.IsDBNull(5) ? null : r.GetFieldValue<DateTimeOffset>(5), r.GetString(6), r.IsDBNull(7) ? null : r.GetFieldValue<DateTimeOffset>(7), r.GetString(8));

    private static LeaseRow LeaseOf(NpgsqlDataReader r) =>
        new(new Lease(r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetFieldValue<DateTimeOffset>(4), r.GetFieldValue<DateTimeOffset>(5),
            r.IsDBNull(6) ? null : r.GetFieldValue<DateTimeOffset>(6), r.IsDBNull(7) ? null : r.GetFieldValue<DateTimeOffset>(7), r.IsDBNull(8) ? null : r.GetString(8)), r.IsDBNull(9) ? null : r.GetGuid(9));

    public static Task<List<WindowRow>> ReadWindowsAsync(SqlTx tx, CancellationToken ct) => tx.QueryAsync(WindowsSql, WindowOf, ct).AsTask();

    /// <summary>The same read on the request's read connection (a read service of the status door and the tool door).</summary>
    public static Task<List<WindowRow>> ReadWindowsAsync(SqlScope sql, CancellationToken ct) => sql.QueryAsync(WindowsSql, WindowOf, ct).AsTask();

    public static async Task<NasConfig> ReadConfigAsync(SqlScope sql, CancellationToken ct) =>
        (await sql.QueryAsync($"select {NasConfig.Columns} from nas where id = 1", NasConfig.From, ct))[0];

    public static async Task<List<Lease>> ReadLiveLeasesAsync(SqlTx tx, CancellationToken ct) =>
        [.. (await tx.QueryAsync($"select {LeaseColumns} from leases where ended_at is null", LeaseOf, ct)).Select(l => l.Lease)];

    public static async Task<List<Lease>> ReadLiveLeasesAsync(SqlScope sql, CancellationToken ct) =>
        [.. (await sql.QueryAsync($"select {LeaseColumns} from leases where ended_at is null", LeaseOf, ct)).Select(l => l.Lease)];

    /// <summary>One lease with the connected app that made it (null: the tool door), or null when there is none of that id.</summary>
    public static async Task<LeaseRow?> ReadLeaseAsync(SqlTx tx, Guid id, CancellationToken ct) =>
        (await tx.QueryAsync($"select {LeaseColumns} from leases where id = $1", LeaseOf, ct, id)).FirstOrDefault();

    public static ValueTask<int> InsertLeaseAsync(SqlTx tx, Lease l, Guid? ownerId, CancellationToken ct) =>
        tx.ExecAsync("insert into leases (id, app, person, reason, started_at, until, owner_id) values ($1, $2, $3, $4, $5, $6, $7)", ct, l.Id, l.App, l.Person, l.Reason, l.StartedAt, l.Until, ownerId);

    public static ValueTask<int> RenewLeaseAsync(SqlTx tx, Lease l, CancellationToken ct) =>
        tx.ExecAsync("update leases set until = $2, renewed_at = $3 where id = $1 and ended_at is null", ct, l.Id, l.Until, l.RenewedAt);

    public static async Task<WakeRuleRow?> ReadRuleAsync(SqlTx tx, string app, CancellationToken ct) =>
        (await tx.QueryAsync("select app, kind, wake_every_min, hours_from, hours_to, lease_minutes, lease_max from rules where app = $1",
            static r => new WakeRuleRow(new WakeRule(r.GetString(0), r.GetString(1) switch { "auto" => WakeKind.Auto, "own" => WakeKind.Own, _ => WakeKind.Ask }, r.GetInt32(2), r.GetInt32(3), r.GetInt32(4)),
                new LeaseRule(r.GetInt32(5), r.GetInt32(6))), ct, app)).FirstOrDefault();

    /// <summary>What the history says of one app: when it last really woke the NAS without a person's click (detail "sent"; a person's click is "sent:person", a lease on an awake NAS wakes nothing), and the real wakes of all apps since <paramref name="dayStart"/>, the start of the local day.</summary>
    public static async Task<WakeHistory> ReadHistoryAsync(SqlTx tx, string app, DateTimeOffset dayStart, CancellationToken ct)
    {
        var last = (await tx.QueryAsync("select max(at) from events where kind = 'wake' and detail = 'sent' and app = $1", static r => r.IsDBNull(0) ? (DateTimeOffset?)null : r.GetFieldValue<DateTimeOffset>(0), ct, app))[0];
        var wakes = (await tx.QueryAsync("select count(*)::int from events where kind = 'wake' and detail in ('sent', 'sent:person') and at >= $1", static r => r.GetInt32(0), ct, dayStart))[0];
        return new WakeHistory(last, wakes);
    }

    public static async Task<int> CountActiveLeasesAsync(SqlTx tx, string app, Guid? owner, DateTimeOffset now, CancellationToken ct) =>
        (await tx.QueryAsync("select count(*)::int from leases where app = $1 and owner_id is not distinct from $2 and ended_at is null and until > $3", static r => r.GetInt32(0), ct, app, owner, now))[0];

    public static ValueTask<int> EndLeaseAsync(SqlTx tx, Guid id, DateTimeOffset at, string reason, CancellationToken ct) =>
        tx.ExecAsync("update leases set ended_at = $2, end_reason = $3 where id = $1 and ended_at is null", ct, id, at, reason);

    public static async ValueTask SaveFactsAsync(SqlTx tx, DateTimeOffset at, NasFacts f, CancellationToken ct)
    {
        await tx.ExecAsync("insert into facts (at, model, dsm_version, uptime_seconds, temperature_c, connections, volumes, disks, busy) values ($1, $2, $3, $4, $5, $6, $7::jsonb, $8::jsonb, $9) on conflict (at) do nothing", ct,
            at, f.Model, f.DsmVersion, f.UptimeSeconds, f.TemperatureC, f.ShareConnections, System.Text.Json.JsonSerializer.Serialize(f.Volumes), System.Text.Json.JsonSerializer.Serialize(f.Disks), f.BusyJobs.ToArray());
        // the last 7 days in full, older ones one row per day (the last of the day)
        await tx.ExecAsync("delete from facts where at < $1 and at <> (select max(f2.at) from facts f2 where date_trunc('day', f2.at) = date_trunc('day', facts.at))", ct, at - KeepFacts);
    }
}
