using Base.Data;
using Npgsql;

namespace Nas;

/// <summary>The loop's door to PostgreSQL: every call is one transaction of its own (a worker has no request).</summary>
public sealed class PgCycleStore(NpgsqlDataSource db, NasStore store) : ICycleStore
{
    public async Task<CycleSnapshot> LoadAsync(CancellationToken ct) =>
        await db.InTransactionAsync(async (conn, tx) =>
        {
            var t = SqlTx.Over(conn, tx);
            var cfg = await NasStore.ReadConfigAsync(t, ct);
            // the password is opened only while the automatics are on: with them off nothing here touches it
            var connection = cfg.Automatics ? await store.OpenConnectionAsync(t, cfg, ct) : null;
            return new CycleSnapshot(cfg, connection, await NasStore.ReadWindowsAsync(t, ct), await NasStore.ReadLiveLeasesAsync(t, ct), await NasStore.ReadStuckSinceAsync(t, ct));
        }, ct);

    public Task SaveFactsAsync(DateTimeOffset at, NasFacts facts, CancellationToken ct) => Write(t => NasStore.SaveFactsAsync(t, at, facts, ct).AsTask(), ct);

    public Task SaveStateAsync(DateTimeOffset? awakeSince, DateTimeOffset? lastActiveAt, DateTimeOffset probedAt, string? lastError, string reasons, IReadOnlyList<ConnectionFact> awakeBy, CancellationToken ct) =>
        Write(t => NasStore.SaveStateAsync(t, awakeSince, lastActiveAt, probedAt, lastError, reasons, awakeBy, ct).AsTask(), ct);

    public Task ClearWakeAsync(int? observedSeconds, CancellationToken ct) => Write(t => NasStore.ClearWakeAsync(t, observedSeconds, ct).AsTask(), ct);

    public Task SaveStuckAsync(DateTimeOffset? since, CancellationToken ct) => Write(t => NasStore.SaveStuckAsync(t, since, ct).AsTask(), ct);

    public Task EndLeaseAsync(Guid id, DateTimeOffset at, string reason, CancellationToken ct) => Write(t => NasStore.EndLeaseAsync(t, id, at, reason, ct).AsTask(), ct);

    public Task AddEventAsync(DateTimeOffset at, string kind, string app, string person, string detail, CancellationToken ct) =>
        Write(t => NasStore.AddEventAsync(t, at, kind, app, person, detail, ct).AsTask(), ct);

    private Task Write(Func<SqlTx, Task> work, CancellationToken ct) =>
        db.InTransactionAsync(async (conn, tx) => await work(SqlTx.Over(conn, tx)), ct);
}
