using Base.Core;
using Base.Service;

namespace Nas.Wake;

/// <summary>
/// <c>GET /api/nas/v1/status</c> (PLAN 8): the state from what the loop stored. It reads the database and nothing else: no probe, no login, no wake, however often a caller asks (R-04).
/// </summary>
public sealed class DoorNasStatus(Zones zones, TimeProvider clock) : Service<None, NasStatusView>
{
    public override ServiceInfo Info => ServiceInfo.Door(Op.Read);

    protected override async ValueTask<Result<NasStatusView>> Run(Call<None> c)
    {
        var cfg = await NasStore.ReadConfigAsync(c.Sql, c.Ct);
        var windows = await NasStore.ReadWindowsAsync(c.Sql, c.Ct);
        var live = await NasStore.ReadLiveLeasesAsync(c.Sql, c.Ct);
        return StatusView.Build(cfg, windows, live, clock.GetUtcNow(), zones.Default);
    }
}

/// <summary><c>POST /api/nas/v1/leases</c>. Execute: the request probes the NAS and may send a wake to another server, so no transaction of the framework is open meanwhile; <see cref="LeaseDesk"/> owns its statements.</summary>
public sealed class DoorRequestLease(LeaseDesk desk) : Service<LeaseRequest, LeaseAnswer>
{
    public override ServiceInfo Info => ServiceInfo.Door(Op.Execute);

    protected override Error? Validate(LeaseRequest i) => LeaseInput.Check(i.Person, i.Reason, i.Minutes);

    protected override async ValueTask<Result<LeaseAnswer>> Run(Call<LeaseRequest> c) => await desk.RequestAsync(c.In, c.Ct);
}

/// <summary><c>POST /api/nas/v1/leases/{id}/renew</c>: only the app and connection that made the lease can renew it.</summary>
public sealed class DoorRenewLease(LeaseDesk desk) : Service<LeaseRenew, LeaseAnswer>
{
    public override ServiceInfo Info => ServiceInfo.Door(Op.Execute);

    protected override Error? Validate(LeaseRenew i) => LeaseInput.Check("", "", i.Minutes);

    protected override async ValueTask<Result<LeaseAnswer>> Run(Call<LeaseRenew> c) => await desk.RenewAsync(c.In, c.Ct);
}

/// <summary><c>DELETE /api/nas/v1/leases/{id}</c>: only the app and connection that made the lease can end it.</summary>
public sealed class DoorEndLease(LeaseDesk desk) : Service<LeaseEnd, None>
{
    public override ServiceInfo Info => ServiceInfo.Door(Op.Execute);

    protected override async ValueTask<Result<None>> Run(Call<LeaseEnd> c) => await desk.EndAsync(c.In, c.Ct);
}
