using Base.Accounts;
using Base.Core;
using Base.Data;
using Base.Service;
using Base.Web.Settings;

namespace Nas.Plan;

/// <summary>What the area "Zeitfenster" shows: the weekly windows, the care window, the quick buttons' state and today (local).</summary>
public sealed record PlanView(IReadOnlyList<WindowRow> Windows, CareWindow Care, DateOnly? SkipDate, DateTimeOffset? StayUntil, DateOnly Today, DateTimeOffset Now, TimeZoneInfo Zone)
{
    public bool CanAdd => Windows.Count < NasInput.MaxWindows;
}

/// <summary>Reads the plan for the area "Zeitfenster". An administrator only.</summary>
[NoTool("the plan is read at the settings page")]
public sealed class ReadNasPlan(TimeProvider clock, Zones zones) : Service<None, PlanView>
{
    public override ServiceInfo Info => new(Op.Read, BasePermissions.Settings, Area.Admin);

    protected override async ValueTask<Result<PlanView>> Run(Call<None> c) => await BuildAsync(c.Sql, clock, zones, c.Ct);

    /// <summary>The plan as the page and the tool <c>nas_read_plan</c> show it: one place, so neither copies the other.</summary>
    internal static async Task<PlanView> BuildAsync(SqlScope sql, TimeProvider clock, Zones zones, CancellationToken ct)
    {
        var cfg = await NasStore.ReadConfigAsync(sql, ct);
        var rows = await NasStore.ReadWindowsAsync(sql, ct);
        var now = clock.GetUtcNow();
        var zone = zones.Default;
        return new PlanView(rows, new CareWindow(cfg.CareFrom, cfg.CareTo), cfg.SkipDate, cfg.StayUntil, DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime), now, zone);
    }
}

/// <summary>One window to read for its edit dialog.</summary>
[NoTool("the plan is read at the settings page")]
public sealed class ReadNasWindow : Service<Guid, WindowRow>
{
    public override ServiceInfo Info => new(Op.Read, BasePermissions.Settings, Area.Admin);

    protected override async ValueTask<Result<WindowRow>> Run(Call<Guid> c) =>
        await NasPlanStore.ReadWindowAsync(c.Sql, c.In, c.Ct) is { } w ? w : Error.NotFound("nas.window_unknown", "This window is not there (anymore).");
}

public sealed record WindowInput(Guid? Id, string? Label, IReadOnlyList<string>? Days, string? From, string? To);

/// <summary>Adds or changes one weekly window: label 1 to 40 characters, at least one day, start different from end, at most 12 windows. The history gets one line.</summary>
[NoTool("the plan is changed at the settings form")]
public class SaveNasWindow(TimeProvider clock) : Service<WindowInput, None>
{
    public override ServiceInfo Info => new(Op.Write, BasePermissions.Settings, Area.Admin);

    protected override Error? Validate(WindowInput i) => NasInput.CleanWindow(i.Label, i.Days, i.From, i.To).Check.Error;

    protected override async ValueTask<Result<None>> Run(Call<WindowInput> c)
    {
        var (w, _) = NasInput.CleanWindow(c.In.Label, c.In.Days, c.In.From, c.In.To);
        if (c.In.Id is { } id)
        {
            var before = c.Recording ? await NasPlanStore.ReadWindowAsync(c.Tx, id, c.Ct) : null;
            if (await NasPlanStore.UpdateWindowAsync(c.Tx, id, w, clock.GetUtcNow(), c.Caller.Name, c.Ct) == 0) return Error.NotFound("nas.window_unknown", "This window is not there (anymore).");
            if (before is not null) c.Changed("update", AiRecords.WindowEntity, id.ToString("D"), AiRecords.Window(before), AiRecords.Window(w));          // TOOL-06
        }
        else
        {
            if (await NasPlanStore.CountWindowsAsync(c.Tx, c.Ct) >= NasInput.MaxWindows) return Error.Conflict("nas.too_many_windows", "There are as many windows as the plan holds.");
            var made = Guid.CreateVersion7();
            await NasPlanStore.InsertWindowAsync(c.Tx, made, w, clock.GetUtcNow(), c.Caller.Name, c.Ct);
            if (c.Recording) c.Changed("create", AiRecords.WindowEntity, made.ToString("D"), null, AiRecords.Window(w));
        }
        await NasStore.AddEventAsync(c.Tx, clock.GetUtcNow(), "settings", "nas", c.Caller.Name, "window", c.Ct);
        return new None();
    }
}

/// <summary>Deletes one weekly window.</summary>
[NoTool("the plan is changed at the settings form")]
public class DeleteNasWindow(TimeProvider clock) : Service<Guid, None>
{
    public override ServiceInfo Info => new(Op.Write, BasePermissions.Settings, Area.Admin) { Danger = Danger.Dangerous };

    protected override async ValueTask<Result<None>> Run(Call<Guid> c)
    {
        if (await NasPlanStore.ReadWindowAsync(c.Tx, c.In, c.Ct) is not { } row || await NasPlanStore.DeleteWindowAsync(c.Tx, c.In, c.Ct) == 0) return Error.NotFound("nas.window_unknown", "This window is not there (anymore).");
        c.Archive(AiRecords.WindowEntity, c.In.ToString("D"), AiRecords.Window(row));          // TOOL-06: the AI's delete is never final (does nothing for a page); RestoreNasWindow puts it back
        await NasStore.AddEventAsync(c.Tx, clock.GetUtcNow(), "settings", "nas", c.Caller.Name, "window_deleted", c.Ct);
        return new None();
    }
}

/// <summary>Puts back a window the AI deleted (TOOL-06), with its old id. The person runs it from "what my AI did"; a window of that id that is there again and a full plan are refused.</summary>
[NoTool("the base puts back what the AI deleted: the button on 'what my AI did'")]
public sealed class RestoreNasWindow(TimeProvider clock) : Service<AiArchived, None>
{
    public override ServiceInfo Info => new(Op.Write, BasePermissions.Settings, Area.Admin);

    protected override async ValueTask<Result<None>> Run(Call<AiArchived> c)
    {
        if (c.In.Entity != AiRecords.WindowEntity || !Guid.TryParse(c.In.Id, out var id) || AiRecords.WindowFrom(c.In.Json) is not { } w) return Error.Conflict("nas.window_not_restorable", "This window cannot be put back.");
        if (await NasPlanStore.ReadWindowAsync(c.Tx, id, c.Ct) is not null) return Error.Conflict("nas.window_exists", "This window is there again already.");
        if (await NasPlanStore.CountWindowsAsync(c.Tx, c.Ct) >= NasInput.MaxWindows) return Error.Conflict("nas.too_many_windows", "There are as many windows as the plan holds.");
        await NasPlanStore.InsertWindowAsync(c.Tx, id, w, clock.GetUtcNow(), c.Caller.Name, c.Ct);
        await NasStore.AddEventAsync(c.Tx, clock.GetUtcNow(), "settings", "nas", c.Caller.Name, "window", c.Ct);
        return new None();
    }
}

public sealed record CareInput(string? From, string? To);

/// <summary>Saves the nightly care window.</summary>
[NoTool("the plan is changed at the settings form")]
public class SaveNasCare(TimeProvider clock) : Service<CareInput, None>
{
    public override ServiceInfo Info => new(Op.Write, BasePermissions.Settings, Area.Admin);

    protected override Error? Validate(CareInput i) => NasInput.CleanCare(i.From, i.To).Check.Error;

    protected override async ValueTask<Result<None>> Run(Call<CareInput> c)
    {
        var care = NasInput.CleanCare(c.In.From, c.In.To).Value;
        if (c.Recording)
        {
            var old = await NasStore.ReadConfigAsync(c.Tx, c.Ct);
            c.Changed("update", "care", AiRecords.NasId, AiRecords.Care(old.CareFrom, old.CareTo), AiRecords.Care(care.FromMin, care.ToMin));          // TOOL-06
        }
        await NasPlanStore.SaveCareAsync(c.Tx, care, c.Ct);
        await NasStore.AddEventAsync(c.Tx, clock.GetUtcNow(), "settings", "nas", c.Caller.Name, "care", c.Ct);
        return new None();
    }
}

/// <summary>"Heute bis ... wach lassen": keeps the NAS awake until a time today (the text "HH:mm"); null takes the choice back.</summary>
[NoTool("the quick buttons are for the person at the settings page")]
public sealed class StayNasAwake(TimeProvider clock, Zones zones) : Service<string?, None>
{
    // The tool <c>nas_stay_awake</c> takes a named argument and calls the same check and the same write.
    internal Error? Verify(string? until) => Validate(until);
    internal ValueTask<Result<None>> Apply(Call<string?> c) => Run(c);

    public override ServiceInfo Info => new(Op.Write, BasePermissions.Settings, Area.Admin);

    protected override Error? Validate(string? i)
    {
        if (i is null) return null;
        var v = new Validator();
        if (NasInput.ParseTime(i) is null) v.Fail("until", Validator.NotValid);
        return v.Error;
    }

    protected override async ValueTask<Result<None>> Run(Call<string?> c)
    {
        DateTimeOffset? until = null;
        if (c.In is not null)
        {
            until = WindowOverrides.StayUntilToday(clock.GetUtcNow(), zones.Default, NasInput.ParseTime(c.In)!.Value);
            if (until is null) return new Error(ErrorKind.Invalid, "invalid", "That time has passed.", new Dictionary<string, string> { ["until"] = "out_of_range" });
        }
        await NasPlanStore.SetStayUntilAsync(c.Tx, until, c.Ct);
        await NasStore.AddEventAsync(c.Tx, clock.GetUtcNow(), "settings", "nas", c.Caller.Name, until is null ? "stay_cleared" : "stay", c.Ct);
        return new None();
    }
}

/// <summary>"Heute Abend nicht": skips the weekly windows that start today (true), or takes it back (false).</summary>
[NoTool("the quick buttons are for the person at the settings page")]
public sealed class SkipNasEvening(TimeProvider clock, Zones zones) : Service<bool, None>
{
    internal ValueTask<Result<None>> Apply(Call<bool> c) => Run(c);   // the tool <c>nas_skip_evening</c> names its argument and calls this

    public override ServiceInfo Info => new(Op.Write, BasePermissions.Settings, Area.Admin);

    protected override async ValueTask<Result<None>> Run(Call<bool> c)
    {
        var now = clock.GetUtcNow();
        DateOnly? day = c.In ? DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zones.Default).DateTime) : null;
        await NasPlanStore.SetSkipDateAsync(c.Tx, day, c.Ct);
        await NasStore.AddEventAsync(c.Tx, now, "settings", "nas", c.Caller.Name, c.In ? "skip" : "skip_cleared", c.Ct);
        return new None();
    }
}
