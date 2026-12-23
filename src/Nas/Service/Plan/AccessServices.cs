using Base.Accounts;
using Base.Core;
using Base.Service;
using Base.Web.Settings;

namespace Nas.Plan;

/// <summary>What the area "Weckregeln" shows: the rules of the apps, the leases that are live now and the devices that held the NAS awake at the last look.</summary>
public sealed record AccessView(IReadOnlyList<RuleRow> Rules, IReadOnlyList<Lease> Leases, IReadOnlyList<ConnectionFact> AwakeBy);

[NoTool("the rules are read at the settings page")]
public sealed class ReadNasAccess(TimeProvider clock) : Service<None, AccessView>
{
    public override ServiceInfo Info => new(Op.Read, BasePermissions.Settings, Area.Admin);

    protected override async ValueTask<Result<AccessView>> Run(Call<None> c)
    {
        var (rules, leases, awakeBy) = await NasPlanStore.ReadAccessAsync(c.Sql, clock.GetUtcNow(), c.Ct);
        return new AccessView(rules, leases, awakeBy);
    }
}

[NoTool("the rules are read at the settings page")]
public sealed class ReadNasRule : Service<string, RuleRow>
{
    public override ServiceInfo Info => new(Op.Read, BasePermissions.Settings, Area.Admin);

    protected override async ValueTask<Result<RuleRow>> Run(Call<string> c) =>
        await NasPlanStore.ReadRuleAsync(c.Sql, c.In, c.Ct) is { } r ? r : Error.NotFound("nas.rule_unknown", "This app has no rule (anymore).");
}

public sealed record RuleInput(string? App, bool IsNew, string? Kind, int? Every, string? HoursFrom, string? HoursTo, int? LeaseMinutes, int? LeaseMax);

/// <summary>Saves the rule of one app, or adds the rule of a new app (kebab-case name, 1 to 31 characters).</summary>
[NoTool("the rules are changed at the settings form")]
public class SaveNasRule(TimeProvider clock) : Service<RuleInput, None>
{
    public override ServiceInfo Info => new(Op.Write, BasePermissions.Settings, Area.Admin);

    protected override Error? Validate(RuleInput i) => NasInput.CleanRule(i.App, i.Kind, i.Every, i.HoursFrom, i.HoursTo, i.LeaseMinutes, i.LeaseMax, i.IsNew).Check.Error;

    protected override async ValueTask<Result<None>> Run(Call<RuleInput> c)
    {
        var (r, _) = NasInput.CleanRule(c.In.App, c.In.Kind, c.In.Every, c.In.HoursFrom, c.In.HoursTo, c.In.LeaseMinutes, c.In.LeaseMax, c.In.IsNew);
        var old = await NasPlanStore.ReadRuleAsync(c.Tx, r.App, c.Ct);
        var there = old is not null;
        if (c.In.IsNew && (there || r.App == OwnButton.App)) return new Error(ErrorKind.Invalid, "invalid", "This app has a rule already.", new Dictionary<string, string> { ["app"] = "taken" });
        if (!c.In.IsNew && !there) return Error.NotFound("nas.rule_unknown", "This app has no rule (anymore).");
        await NasPlanStore.UpsertRuleAsync(c.Tx, r, clock.GetUtcNow(), c.Caller.Name, c.Ct);
        if (c.Recording)          // TOOL-06
            c.Changed(there ? "update" : "create", AiRecords.RuleEntity, r.App, old is null ? null : AiRecords.Rule(old.Kind, old.EveryMinutes, old.HoursFrom, old.HoursTo, old.LeaseMinutes, old.LeaseMax),
                AiRecords.Rule(r.Kind, r.EveryMinutes, r.HoursFrom, r.HoursTo, r.LeaseMinutes, r.LeaseMax));
        await NasStore.AddEventAsync(c.Tx, clock.GetUtcNow(), "settings", r.App, c.Caller.Name, "rule", c.Ct);
        return new None();
    }
}

/// <summary>Which app's rule is meant.</summary>
public sealed record NasRuleName(string? App);

/// <summary>
/// Deletes the rule of one app, so it may not wake the NAS any more. A rule whose app has a live lease stays (end the lease first); the ended leases of the app go with it, the history keeps its lines.
/// </summary>
[NoTool("the rules are changed at the settings form")]
public class DeleteNasRule(TimeProvider clock) : Service<NasRuleName, None>
{
    public override ServiceInfo Info => new(Op.Write, BasePermissions.Settings, Area.Admin) { Danger = Danger.Dangerous };

    protected override async ValueTask<Result<None>> Run(Call<NasRuleName> c)
    {
        var now = clock.GetUtcNow();
        if (await NasPlanStore.LockRuleAsync(c.Tx, c.In.App ?? "", c.Ct) is not { } row) return Error.NotFound("nas.rule_unknown", "This app has no rule (anymore).");
        if (await NasPlanStore.HasLiveLeaseAsync(c.Tx, row.App, now, c.Ct)) return Error.Conflict("nas.rule_in_use", "This app has a lease that is running. End the lease first.");
        await NasPlanStore.DeleteRuleAsync(c.Tx, row.App, c.Ct);
        c.Archive(AiRecords.RuleEntity, row.App, AiRecords.Rule(row));          // TOOL-06: the AI's delete is never final (does nothing for a page); RestoreNasRule puts it back
        await NasStore.AddEventAsync(c.Tx, now, "settings", row.App, c.Caller.Name, "rule_deleted", c.Ct);
        return new None();
    }
}

/// <summary>Puts back a rule the AI deleted (TOOL-06). The person runs it from "what my AI did"; an app that has a rule again is refused.</summary>
[NoTool("the base puts back what the AI deleted: the button on 'what my AI did'")]
public sealed class RestoreNasRule(TimeProvider clock) : Service<AiArchived, None>
{
    public override ServiceInfo Info => new(Op.Write, BasePermissions.Settings, Area.Admin);

    protected override async ValueTask<Result<None>> Run(Call<AiArchived> c)
    {
        if (c.In.Entity != AiRecords.RuleEntity || AiRecords.RuleFrom(c.In.Id, c.In.Json) is not { } r) return Error.Conflict("nas.rule_not_restorable", "This rule cannot be put back.");
        if (await NasPlanStore.ReadRuleAsync(c.Tx, r.App, c.Ct) is not null) return Error.Conflict("nas.rule_exists", "This app has a rule again already.");
        var now = clock.GetUtcNow();
        await NasPlanStore.UpsertRuleAsync(c.Tx, r, now, c.Caller.Name, c.Ct);
        await NasStore.AddEventAsync(c.Tx, now, "settings", r.App, c.Caller.Name, "rule", c.Ct);
        return new None();
    }
}

/// <summary>Ends a live lease from the settings: the lease is marked released, the history says who ended it.</summary>
[NoTool("a lease is ended by the person at the settings page")]
public class EndNasLeaseFromSettings(TimeProvider clock) : Service<Guid, None>
{
    public override ServiceInfo Info => new(Op.Write, BasePermissions.Settings, Area.Admin);

    protected override async ValueTask<Result<None>> Run(Call<Guid> c)
    {
        var now = clock.GetUtcNow();
        if (await NasStore.ReadLeaseAsync(c.Tx, c.In, c.Ct) is not { } row) return Error.NotFound("lease_not_found", "No such lease.");
        if (!row.Lease.IsActive(now)) return Error.Conflict("lease.ended", "The lease has ended.");
        await NasStore.EndLeaseAsync(c.Tx, c.In, now, Leases.Released, c.Ct);
        if (c.Recording) c.Changed("end", AiRecords.LeaseEntity, c.In.ToString("D"), AiRecords.Lease(row.Lease), null);          // TOOL-06
        await NasStore.AddEventAsync(c.Tx, now, "lease", row.Lease.App, c.Caller.Name, "ended", c.Ct);
        return new None();
    }
}

/// <summary>One page of the history; <paramref name="Kind"/> narrows it to one kind (null: all).</summary>
public sealed record HistoryQuery(long? After, int Limit = 25, string? Kind = null);

public sealed record HistoryPage(IReadOnlyList<EventRow> Items, long? Next);

/// <summary>The history, newest first, one page at a time (a cursor, LIST-01).</summary>
[NoTool("the history is read at the settings page")]
public sealed class ReadNasHistory : Service<HistoryQuery, HistoryPage>
{
    public override ServiceInfo Info => new(Op.Read, BasePermissions.Settings, Area.Admin);

    protected override async ValueTask<Result<HistoryPage>> Run(Call<HistoryQuery> c)
    {
        var limit = Math.Clamp(c.In.Limit, 1, 100);
        var rows = await NasPlanStore.ReadEventsAsync(c.Sql, c.In.After, limit, c.In.Kind, null, null, null, c.Ct);
        return rows.Count > limit ? new HistoryPage(rows.Take(limit).ToList(), rows[limit - 1].Id) : new HistoryPage(rows, null);
    }
}
