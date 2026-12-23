using Base.Accounts;
using Base.Core;
using Base.Service;
using Base.Web.Settings;

namespace Nas;

/// <summary>The machines of the signed-in person at the hub, for the choice on the area "NAS".</summary>
// Execute: the call goes to another server and must not sit on the request's connection or in a transaction (SVC-01).
[NoTool("the machine is chosen at the form of the area NAS")]
public sealed class ReadNasMachines(HubPeople people, IJulosHosts hosts) : Service<None, MachineList>
{
    public override ServiceInfo Info => new(Op.Execute, BasePermissions.Settings, Area.Admin) { ReadsOnly = true };

    protected override async ValueTask<Result<MachineList>> Run(Call<None> c) =>
        await people.SubOfAsync(c.UserId, c.Ct) is { } sub ? await hosts.ReadAsync(sub, c.Ct) : MachineList.Failed(MachineState.NoSub);
}
