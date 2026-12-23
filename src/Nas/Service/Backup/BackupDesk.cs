using Base.Core;
using Base.Data;
using Base.Service;
using Npgsql;
using Nas.Wake;

namespace Nas.Backup;

/// <summary>What a request for the backup target is made from: the app and nothing else (the door took it from the key; the caller chooses no name).</summary>
public sealed record BackupAsk(string App);

/// <summary>The answer of the door: where to connect, as whom, and the host key to pin. <see cref="Password"/> is in the answer of the POST only; a GET leaves it null (and the door leaves it out).</summary>
public sealed record BackupAnswer(string Host, int Port, string User, string Folder, string? Password, string HostKey);

/// <summary>
/// The one place that makes the backup target (STATE 3b, decision 27). It owns its transactions, because it probes and talks to the NAS and must not hold one meanwhile (the services that call it are <see cref="Op.Execute"/>, SVC-01).
/// One request at a time (a lock in this process). Order: the NAS must be up by a probe (else <see cref="NasErrors.Asleep"/>, and the caller takes a wake lease first); a new password; the adapter makes or renews the target and writes the
/// names down before its first change; the host key is read; the row and a line of the history (app, made or renewed, never a secret) are saved. The password is a local value that goes into the adapter's POST body and into the answer, nowhere else.
/// </summary>
public sealed class BackupDesk(NpgsqlDataSource db, NasStore store, NasAdapters adapters, IHostKeyReader keys, TimeProvider clock, NasNotices notices)
{
    private readonly SemaphoreSlim _gate = new(1, 1);

    public async Task<Result<BackupAnswer>> MakeAsync(BackupAsk ask, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try { return await MakeLockedAsync(ask, ct); }
        finally { _gate.Release(); }
    }

    private async Task<Result<BackupAnswer>> MakeLockedAsync(BackupAsk ask, CancellationToken ct)
    {
        var (cfg, connection, before) = await db.InTransactionAsync(async (conn, tx) =>
        {
            var t = SqlTx.Over(conn, tx);
            var row = await NasStore.ReadConfigAsync(t, ct);
            return (row, await store.OpenConnectionAsync(t, row, ct), await BackupStore.ReadAsync(t, ct));
        }, ct);
        if (connection is null) return await RefuseAsync(ask.App, NasErrors.Of(NasErrors.NotConfigured, "The address, the account and the password are needed first."), ct);

        // asleep: only a connect to the two ports, never a login and never a wake; the caller takes a nas.wake lease and asks again
        if (!(await adapters.Create(LeaseDesk.ProbeOnly(cfg)).ProbeAsync(ct)).Reachable)
            return await RefuseAsync(ask.App, NasErrors.Of(NasErrors.Asleep, "The NAS is asleep. Take a nas.wake lease first and ask again when it is awake."), ct);
        if (cfg.Shares.Length == 0) return await RefuseAsync(ask.App, NasErrors.Of(NasErrors.BackupNoVolume, "No share is set, so there is no volume for the backup folder."), ct);

        var password = BackupPassword.Make();
        var request = new BackupTargetRequest(BackupNames.User, BackupNames.Folder, cfg.Shares[0], new NasSecret(password), Known: before is not null);
        var port = await adapters.Create(connection).EnsureBackupTargetAsync(request, claim => ClaimAsync(ask.App, claim), ct);
        if (!port.Ok) return await RefuseAsync(ask.App, port.Error!, ct);

        var key = await keys.ReadAsync(cfg.Address, port.Value, ct);
        if (!key.Ok) return await RefuseAsync(ask.App, key.Error!, ct);

        var now = clock.GetUtcNow();
        var renewed = before is { Made: true };
        await db.InTransactionAsync(async (conn, tx) =>
        {
            var t = SqlTx.Over(conn, tx);
            await BackupStore.SaveAsync(t, ask.App, port.Value, key.Value, now, ct);
            await NasStore.AddEventAsync(t, now, "backup", ask.App, "", renewed ? "renewed" : "made", ct);
        }, ct);
        return new BackupAnswer(cfg.Address, port.Value, BackupNames.User, BackupNames.Folder, password, key.Value.Display);
    }

    private Task ClaimAsync(string app, CancellationToken ct) =>
        db.InTransactionAsync(async (conn, tx) => await BackupStore.ClaimAsync(SqlTx.Over(conn, tx), app, clock.GetUtcNow(), ct), ct);

    // every refusal is a line of the history with the code, the step of the NAS it came from, DSM's number and the field names of an answer not understood: never a text or a value of the NAS
    private async Task<Result<BackupAnswer>> RefuseAsync(string app, Error error, CancellationToken ct)
    {
        await db.InTransactionAsync(async (conn, tx) => await NasStore.AddEventAsync(SqlTx.Over(conn, tx), clock.GetUtcNow(), "refused", app, "", Detail(error), ct), ct);
        // a NAS that is asleep is no failure: the caller takes a wake lease and asks again
        if (error.Code != NasErrors.Asleep) await notices.BackupFailedAsync(ct);
        return error;
    }

    public static string Detail(Error error)
    {
        var f = error.Fields;
        var d = "backup:" + error.Code;
        if (f is null) return d;
        if (f.TryGetValue("step", out var step)) d += "@" + step;
        if (f.TryGetValue("dsm", out var dsm)) d += "#" + dsm;
        if (f.TryGetValue("keys", out var keys)) d += " [" + keys + "]";
        return d.Length > 200 ? d[..200] : d;
    }
}
