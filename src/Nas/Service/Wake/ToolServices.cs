using Base.Core;
using Base.Service;

namespace Nas.Wake;

/// <summary>
/// The tools of the NAS for the AI through the tool door (PLAN 8, DECISIONS 17). The NAS is one machine of the installation, not a row of a person, so these services name no owner (DATA-03); who may call them is the permission, held by
/// the administrator only. A call through the tool door counts as the app "ai": its row in <c>rules</c> (kind auto, one wake in 60 minutes, a lease of 10 minutes, up to 2 hours when asked) decides, whoever the person is.
/// </summary>
public static class AiApp
{
    public const string Key = "ai";

    public static string PersonOf(Caller caller) => caller.Name.Length > LeaseInput.MaxPerson ? caller.Name[..LeaseInput.MaxPerson] : caller.Name;
}

/// <summary>Reads the state of the NAS from memory. It never asks the NAS and never wakes it.</summary>
[Tool(Main = true)]
public sealed class NasStatus(Zones zones, TimeProvider clock) : Service<None, NasStatusView>
{
    public override ServiceInfo Info => new(Op.Read, "nas.read");

    protected override async ValueTask<Result<NasStatusView>> Run(Call<None> c) =>
        StatusView.Build(await NasStore.ReadConfigAsync(c.Sql, c.Ct), await NasStore.ReadWindowsAsync(c.Sql, c.Ct), await NasStore.ReadLiveLeasesAsync(c.Sql, c.Ct), clock.GetUtcNow(), zones.Default);
}

public sealed record NasWakeInput(string? Reason = null, int? Minutes = null);

/// <summary>What the AI is told after a wake: the lease (<see cref="Id"/>, the id the undo takes), whether the NAS is up or waking and in how many seconds it is ready.</summary>
public sealed record NasWakeAnswer(Guid Id, string State, int ReadyInSeconds, DateTimeOffset Until);

/// <summary>
/// Wakes the NAS for a short lease. Execute: it probes and may send a wake to another server. A routine write that the owner frees on the page of the AI tools; the NAS app's own rate of the app "ai" still holds for a real wake (kind auto, once in 60 minutes,
/// the hours of the rule if it has any, 12 a day), also for a freed tool.
/// </summary>
[Tool(Main = true)]
public sealed class NasWake(LeaseDesk desk) : Service<NasWakeInput, NasWakeAnswer>
{
    public override ServiceInfo Info => new(Op.Execute, "nas.wake") { Undo = typeof(NasRelease), GoesOut = false };

    protected override Error? Validate(NasWakeInput i) => LeaseInput.Check("", i.Reason ?? "", i.Minutes);

    protected override async ValueTask<Result<NasWakeAnswer>> Run(Call<NasWakeInput> c)
    {
        var r = await desk.RequestAsync(new LeaseRequest(AiApp.Key, null, AiApp.PersonOf(c.Caller), (c.In.Reason ?? "").Trim(), c.In.Minutes, Confirmed: true), c.Ct);
        return r.Ok ? new NasWakeAnswer(r.Value.LeaseId, r.Value.State, r.Value.ReadyInSeconds, r.Value.Until) : r.Error!;
    }
}

/// <summary>Ends a lease the AI made with <see cref="NasWake"/>; it is the Undo of that tool and a tool of its own. A lease that has ended already is an error, never "ok" (TOOL-03).</summary>
[Tool]
public sealed class NasRelease(LeaseDesk desk) : Service<Guid, None>
{
    public override ServiceInfo Info => new(Op.Execute, "nas.wake") { GoesOut = false };

    protected override async ValueTask<Result<None>> Run(Call<Guid> c) => await desk.EndAsync(new LeaseEnd(AiApp.Key, null, c.In, Strict: true), c.Ct);
}
