using Base.Core;
using Base.Service;
using Nas.Plan;

namespace Nas;

// The write tools of the NAS for the AI (plan "MCP", TOOL-01, TOOL-03). Each one is a thin service under the tool's own name (the name of a tool is its class name in snake case) that runs the very same code as the settings form:
// the tools below that take the form's input are subclasses of the form's service (same check, same write, same history line); the ones whose form input is a bare value take a named argument and hand it to the form's service.
// No tool names an Undo: base's contract wants one Guid that undoes the call alone, and none of these has one (the base keeps the values before and after, and a deleted window can be put back, TOOL-06). Never a tool: SaveNasAccess (the DSM password, C-07) and
// making, renewing or removing the backup target (a password answered once). The history line of each carries the person's name, as for the form.

/// <summary>Creates (no <c>id</c>) or changes (with the <c>id</c> of <c>nas_read_plan</c>) one weekly awake window. Routine.</summary>
[Tool]
public sealed class NasSaveWindow(TimeProvider clock) : SaveNasWindow(clock)
{
    public override ServiceInfo Info => base.Info with { GoesOut = false };
}

/// <summary>Deletes one weekly window; the NAS then sleeps in those hours. Dangerous: it always asks the owner, who can put the window back (TOOL-06).</summary>
[Tool]
public sealed class NasDeleteWindow(TimeProvider clock) : DeleteNasWindow(clock)
{
    public override ServiceInfo Info => base.Info with { Restore = typeof(RestoreNasWindow), GoesOut = false };
}

/// <summary>Sets the hours of the nightly care window. Routine.</summary>
[Tool]
public sealed class NasSaveCare(TimeProvider clock) : SaveNasCare(clock)
{
    public override ServiceInfo Info => base.Info with { GoesOut = false };
}

/// <summary>Changes one app's rule (who may wake the NAS and how often). It hands out a right, so it is Dangerous and always asks the owner.</summary>
[Tool]
public sealed class NasSaveRule(TimeProvider clock) : SaveNasRule(clock)
{
    public override ServiceInfo Info => base.Info with { GoesOut = false, Danger = Danger.Dangerous };
}

/// <summary>Deletes one app's rule, so it may not wake the NAS any more. Dangerous: it always asks the owner, who can put the rule back (TOOL-06).</summary>
[Tool]
public sealed class NasDeleteRule(TimeProvider clock) : DeleteNasRule(clock)
{
    public override ServiceInfo Info => base.Info with { Restore = typeof(RestoreNasRule), GoesOut = false };
}

/// <summary>Ends any live lease so the NAS may sleep. Routine.</summary>
[Tool]
public sealed class NasEndLease(TimeProvider clock) : EndNasLeaseFromSettings(clock)
{
    public override ServiceInfo Info => base.Info with { GoesOut = false };          // only the app's own lease
}

/// <summary>Checks the stored DSM account against the NAS. Routine; the answer holds no password.</summary>
[Tool]
public sealed class NasCheckConnection(Npgsql.NpgsqlDataSource db, NasStore store, NasAdapters adapters, TimeProvider clock) : CheckNasConnection(db, store, adapters, clock)
{
    public override ServiceInfo Info => base.Info with { GoesOut = true };          // the stored password goes to the address that is saved
}

/// <summary>Changes where the NAS is (address, shares, wake target). Where traffic goes: Dangerous, it always asks the owner. The account and its password are not part of it.</summary>
[Tool]
public sealed class NasSavePlace(TimeProvider clock, Base.Accounts.HubPeople people, IJulosHosts hosts) : SaveNasPlace(clock, people, hosts)
{
    public override ServiceInfo Info => base.Info with { GoesOut = true, Danger = Danger.Dangerous };          // the app signs in with the stored password at the address it is given: only his own yes to exactly this one
}

/// <summary>Sends the wake target to the JulOS agent again. Routine.</summary>
[Tool]
public sealed class NasSetWolTarget(Npgsql.NpgsqlDataSource db, IWaker waker, TimeProvider clock) : SetNasWolTarget(db, waker, clock)
{
    public override ServiceInfo Info => base.Info with { GoesOut = false };          // it reaches only the owner's own agent, never the outside
}

/// <summary>Runs one of the quick choices and tells the base what changed (TOOL-06). The inner call is a new one without the journal, so the record is made here.</summary>
internal static class ChoiceRecord
{
    public static async ValueTask<Result<None>> Run<T>(Call<T> c, Func<ValueTask<Result<None>>> run)
    {
        if (!c.Recording) return await run();
        var before = AiRecords.Choices(await NasStore.ReadConfigAsync(c.Tx, c.Ct));
        var result = await run();
        if (result.Ok) c.Changed("update", AiRecords.NasEntity, AiRecords.NasId, before, AiRecords.Choices(await NasStore.ReadConfigAsync(c.Tx, c.Ct)));
        return result;
    }
}

public sealed record NasStayAwakeInput(string? Until = null);

/// <summary>Keeps the NAS awake until a time today ("HH:mm"), or takes that choice back when <c>until</c> is left out. Routine.</summary>
[Tool]
public sealed class NasStayAwake(StayNasAwake inner) : Service<NasStayAwakeInput, None>
{
    public override ServiceInfo Info => new(Op.Write, Base.Accounts.BasePermissions.Settings, Area.Admin) { GoesOut = false };

    protected override Error? Validate(NasStayAwakeInput i) => inner.Verify(i.Until);

    protected override ValueTask<Result<None>> Run(Call<NasStayAwakeInput> c) => ChoiceRecord.Run(c, () => inner.Apply(new Call<string?>(c.In.Until, c.Caller, c.Tx, c.Ct, c.Client)));
}

public sealed record NasSkipEveningInput(bool Skip);

/// <summary>Skips tonight's awake window (<c>skip</c> true), or takes the skip back (false). Routine.</summary>
[Tool]
public sealed class NasSkipEvening(SkipNasEvening inner) : Service<NasSkipEveningInput, None>
{
    public override ServiceInfo Info => new(Op.Write, Base.Accounts.BasePermissions.Settings, Area.Admin) { GoesOut = false };

    protected override ValueTask<Result<None>> Run(Call<NasSkipEveningInput> c) => ChoiceRecord.Run(c, () => inner.Apply(new Call<bool>(c.In.Skip, c.Caller, c.Tx, c.Ct, c.Client)));
}

public sealed record NasAutomaticsInput(bool On);

/// <summary>Turns the app's sleep and wake control on or off; off leaves the NAS as it is. Dangerous: it always asks the owner.</summary>
[Tool]
public sealed class NasSetAutomatics(SetNasAutomatics inner) : Service<NasAutomaticsInput, None>
{
    public override ServiceInfo Info => new(Op.Write, Base.Accounts.BasePermissions.Settings, Area.Admin) { Danger = Danger.Dangerous, GoesOut = false };

    protected override ValueTask<Result<None>> Run(Call<NasAutomaticsInput> c) => ChoiceRecord.Run(c, () => inner.Apply(new Call<bool>(c.In.On, c.Caller, c.Tx, c.Ct, c.Client)));
}
