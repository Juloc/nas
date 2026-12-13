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

    public static Task<NasConfig> ReadConfigAsync(SqlTx tx, CancellationToken ct) =>
        tx.QueryAsync($"select {NasConfig.Columns} from nas where id = 1", NasConfig.From, ct).ContinueWith(t => t.Result[0], ct);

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
        tx.ExecAsync("update nas set address = $1, mac = $2, broadcast = $3, dsm_port = $4, dsm_https = $5, trust_own_cert = $6, shares = $7, updated_at = now() where id = 1", ct,
            p.Address, p.Mac, p.Broadcast, p.DsmPort, p.DsmHttps, p.TrustOwnCert, p.Shares);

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
}
