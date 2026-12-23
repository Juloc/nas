using Base.Core;
using Base.Service;
using Base.Web.Settings;

namespace Nas.Wake;

/// <summary>
/// The person's own button "Aufwecken": a lease of 30 minutes in the person's name, and a wake when the NAS is off (an awake NAS only gets the lease). A person's click always wakes, also while the automatics are off (<see cref="WakeAsk.FromOwnUi"/>).
/// Execute: it probes and may send a wake to another server. A waker that is not set up is the error of the waker, and the history says it.
/// </summary>
[NoTool("nas_wake is the tool for this")]
public sealed class WakeNasNow(LeaseDesk desk) : Service<None, LeaseAnswer>
{
    public override ServiceInfo Info => new(Op.Execute, BasePermissions.Settings, Area.Admin);

    protected override async ValueTask<Result<LeaseAnswer>> Run(Call<None> c) =>
        await desk.RequestAsync(new LeaseRequest(OwnButton.App, null, AiApp.PersonOf(c.Caller), "", null, Confirmed: true, ByPerson: true, FromOwnUi: true), c.Ct);
}
