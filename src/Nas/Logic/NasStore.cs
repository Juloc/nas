using Base.Accounts;
using Base.Data;

namespace Nas;

/// <summary>
/// The statements on the tables of the NAS (migration 001). A method takes a transaction and never opens one (SVC-01). The DSM password is sealed with the base's <see cref="SecretBox"/> (CODE-03: no crypto of our own),
/// bound to this one row, and is opened only by <see cref="OpenPassword"/> for the moment the adapter logs in. Nothing here logs.
/// </summary>
public sealed class NasStore(SecretBox box)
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
        return new NasConnection(config.Address, config.DsmPort, config.DsmHttps, config.TrustOwnCert, config.AccountName, new NasSecret(plain));
    }

    public byte[] SealPassword(string plain) => box.Encrypt(plain, PasswordOwner);

    public static ValueTask<int> SavePlaceAsync(SqlTx tx, NasInput.Place p, CancellationToken ct) =>
        tx.ExecAsync("update nas set address = $1, mac = $2, broadcast = $3, dsm_port = $4, dsm_https = $5, trust_own_cert = $6, shares = $7, permanent_clients = $8, updated_at = now() where id = 1", ct,
            p.Address, p.Mac, p.Broadcast, p.DsmPort, p.DsmHttps, p.TrustOwnCert, p.Shares, p.PermanentClients);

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

    /// <summary>Remembers what the loop saw: since when the NAS has been up, when a reason to stay awake last held, the last probe and the last read error (a code).</summary>
    public static ValueTask<int> SaveStateAsync(SqlTx tx, DateTimeOffset? awakeSince, DateTimeOffset? lastActiveAt, DateTimeOffset probedAt, string? lastError, CancellationToken ct) =>
        tx.ExecAsync("update nas set awake_since = $1, last_active_at = $2, last_probe_at = $3, last_error = $4 where id = 1", ct, awakeSince, lastActiveAt, probedAt, lastError);

    public static async ValueTask AddEventAsync(SqlTx tx, DateTimeOffset at, string kind, string app, string person, string detail, CancellationToken ct)
    {
        await tx.ExecAsync("insert into events (at, kind, app, person, detail) values ($1, $2, $3, $4, $5)", ct, at, kind, app, person, detail.Length > 200 ? detail[..200] : detail);
        await tx.ExecAsync("delete from events where id <= (select max(id) from events) - $1", ct, (long)KeepEvents);
    }

    public static Task<List<WindowRow>> ReadWindowsAsync(SqlTx tx, CancellationToken ct) =>
        tx.QueryAsync("select id, days, from_min, to_min, label from windows order by from_min, id", static r => new WindowRow(r.GetGuid(0), r.GetInt16(1), r.GetInt32(2), r.GetInt32(3), r.GetString(4)), ct).AsTask();

    public static Task<List<Lease>> ReadLiveLeasesAsync(SqlTx tx, CancellationToken ct) =>
        tx.QueryAsync("select id, app, person, reason, started_at, until, renewed_at, ended_at, end_reason from leases where ended_at is null",
            static r => new Lease(r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetFieldValue<DateTimeOffset>(4), r.GetFieldValue<DateTimeOffset>(5),
                r.IsDBNull(6) ? null : r.GetFieldValue<DateTimeOffset>(6), r.IsDBNull(7) ? null : r.GetFieldValue<DateTimeOffset>(7), r.IsDBNull(8) ? null : r.GetString(8)), ct).AsTask();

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
