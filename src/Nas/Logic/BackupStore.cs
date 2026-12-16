using Base.Data;
using Nas.Backup;

namespace Nas;

/// <summary>The statements of the table <c>backup_target</c> (migration 004): one row, no password.</summary>
public static class BackupStore
{
    public static async Task<BackupTargetRow?> ReadAsync(SqlTx tx, CancellationToken ct) =>
        (await tx.QueryAsync($"select {BackupTargetRow.Columns} from backup_target where id = 1", BackupTargetRow.From, ct)).FirstOrDefault();

    /// <summary>The same read on the request's read connection (the GET of the door).</summary>
    public static async Task<BackupTargetRow?> ReadAsync(SqlScope sql, CancellationToken ct) =>
        (await sql.QueryAsync($"select {BackupTargetRow.Columns} from backup_target where id = 1", BackupTargetRow.From, ct)).FirstOrDefault();

    /// <summary>The names are claimed before the first change on the NAS, so a step that fails later does not leave a user that this app would then refuse as "the owner's".</summary>
    public static ValueTask<int> ClaimAsync(SqlTx tx, string madeFor, DateTimeOffset at, CancellationToken ct) =>
        tx.ExecAsync("insert into backup_target (id, user_name, folder, sftp_port, made_for, made_at) values (1, $1, $2, 0, $3, $4) on conflict (id) do nothing", ct, BackupNames.User, BackupNames.Folder, madeFor, at);

    /// <summary>The target is finished. A target that was not finished before (port 0) counts as made now; one that was made counts as renewed now.</summary>
    public static ValueTask<int> SaveAsync(SqlTx tx, string madeFor, int port, HostKey key, DateTimeOffset at, CancellationToken ct) =>
        tx.ExecAsync("update backup_target set sftp_port = $1, host_key_alg = $2, host_key_fp = $3, made_for = $4, made_at = case when sftp_port = 0 then $5 else made_at end, renewed_at = case when sftp_port = 0 then null else $5 end where id = 1", ct,
            port, key.Algorithm, key.Fingerprint, madeFor, at);
}
