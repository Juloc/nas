using Base.Core;
using Base.Service;
using Base.Accounts;
using Base.Web.Settings;
using Nas.Wake;

namespace Nas.Backup;

/// <summary>
/// <c>POST /api/nas/v1/backup-target</c> (scope <c>nas.backup</c>): makes the backup target on the NAS, or sets a new password on the one the app made (rotation). Execute: it talks to the NAS, so no transaction of the framework is open
/// meanwhile; <see cref="BackupDesk"/> owns its statements.
/// </summary>
public sealed class DoorMakeBackupTarget(BackupDesk desk) : Service<BackupAsk, BackupAnswer>
{
    public override ServiceInfo Info => ServiceInfo.Door(Op.Execute);

    protected override async ValueTask<Result<BackupAnswer>> Run(Call<BackupAsk> c) => await desk.MakeAsync(c.In, c.Ct);
}

/// <summary><c>GET /api/nas/v1/backup-target</c>: the same answer without the password, from the database; it never asks the NAS. 404 while none is made.</summary>
public sealed class DoorReadBackupTarget : Service<None, BackupAnswer>
{
    public override ServiceInfo Info => ServiceInfo.Door(Op.Read);

    protected override async ValueTask<Result<BackupAnswer>> Run(Call<None> c)
    {
        var row = await BackupStore.ReadAsync(c.Sql, c.Ct);
        if (row is not { Made: true }) return Error.NotFound("backup_not_found", "No backup target has been made yet.");
        var cfg = await NasStore.ReadConfigAsync(c.Sql, c.Ct);
        return new BackupAnswer(cfg.Address, row.SftpPort, row.User, row.Folder, null, row.HostKeyAlgorithm + " " + row.HostKeyFingerprint);
    }
}

/// <summary>What the AI is told about the backup target: whether it is made, where and since when. It has no password field and never one (the password is answered once to the Docker-App's door).</summary>
public sealed record NasBackupTargetAnswer(bool Exists, string? Host, int? Port, string? User, string? Folder, string? HostKey, DateTimeOffset? MadeAt, DateTimeOffset? RenewedAt);

/// <summary>The tool <c>nas_read_backup_target</c>: reads the same row as <see cref="DoorReadBackupTarget"/>, from the database; it never asks the NAS. Making, renewing or removing the target is never a tool.</summary>
[Tool]
public sealed class NasReadBackupTarget : Service<None, NasBackupTargetAnswer>
{
    public override ServiceInfo Info => new(Op.Read, BasePermissions.Settings, Area.Admin);

    protected override async ValueTask<Result<NasBackupTargetAnswer>> Run(Call<None> c)
    {
        var row = await BackupStore.ReadAsync(c.Sql, c.Ct);
        if (row is not { Made: true }) return new NasBackupTargetAnswer(false, null, null, null, null, null, null, null);
        var cfg = await NasStore.ReadConfigAsync(c.Sql, c.Ct);
        return new NasBackupTargetAnswer(true, cfg.Address, row.SftpPort, row.User, row.Folder, row.HostKeyAlgorithm + " " + row.HostKeyFingerprint, row.MadeAt, row.RenewedAt);
    }
}
