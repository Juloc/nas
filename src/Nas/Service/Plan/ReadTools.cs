using System.Globalization;
using Base.Accounts;
using Base.Core;
using Base.Service;
using Base.Web.Settings;

namespace Nas.Plan;

// The read tools of the NAS for the AI (plan "MCP", TOOL-01). Each is a thin service under the tool's own name (the name of a tool is its class name in snake case); what it reads comes from the same store methods as the settings pages, so no SQL is copied.
// None of the answers holds a password: the account is only "there is one" (NasConfig.HasPassword).

public sealed record NasHistoryQuery(long? After = null, int? Limit = null, string? Kind = null, string? App = null, string? Day = null);

/// <summary>The history of wakes, sleeps, refusals and settings changes, newest first. <c>day</c> is a local day "yyyy-MM-dd" in the NAS's time zone.</summary>
[Tool]
public sealed class NasReadHistory(Zones zones) : Service<NasHistoryQuery, HistoryPage>
{
    public override ServiceInfo Info => new(Op.Read, BasePermissions.Settings, Area.Admin) { ForeignText = true };          // the reasons other apps gave

    protected override Error? Validate(NasHistoryQuery i)
    {
        var v = new Validator();
        if (i.Day is not null && !TryDay(i.Day, out _)) v.Fail("day", Validator.NotValid);
        if (i.Limit is { } l && l is < 1 or > 100) v.Fail("limit", Validator.OutOfRange);
        return v.Error;
    }

    protected override async ValueTask<Result<HistoryPage>> Run(Call<NasHistoryQuery> c)
    {
        var limit = Math.Clamp(c.In.Limit ?? 25, 1, 100);
        DateTimeOffset? from = null, to = null;
        if (c.In.Day is not null && TryDay(c.In.Day, out var day))
        {
            var zone = zones.Default;
            var start = day.ToDateTime(TimeOnly.MinValue);
            var end = start.AddDays(1);
            from = new DateTimeOffset(start, zone.GetUtcOffset(start));
            to = new DateTimeOffset(end, zone.GetUtcOffset(end));
        }
        var kind = string.IsNullOrWhiteSpace(c.In.Kind) ? null : c.In.Kind.Trim();
        var app = string.IsNullOrWhiteSpace(c.In.App) ? null : c.In.App.Trim();
        var rows = await NasPlanStore.ReadEventsAsync(c.Sql, c.In.After, limit, kind, app, from, to, c.Ct);
        return rows.Count > limit ? new HistoryPage(rows.Take(limit).ToList(), rows[limit - 1].Id) : new HistoryPage(rows, null);
    }

    private static bool TryDay(string s, out DateOnly day) => DateOnly.TryParseExact(s, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out day);
}

/// <summary>One weekly window as a model reads it: the days are "1" (Monday) to "7" (Sunday), the times "HH:mm", the same as <c>nas_save_window</c> takes.</summary>
public sealed record NasWindowLine(Guid Id, string Label, IReadOnlyList<string> Days, string From, string To);

public sealed record NasPlanAnswer(IReadOnlyList<NasWindowLine> Windows, string CareFrom, string CareTo, DateOnly? SkipDate, DateTimeOffset? StayUntil, DateOnly Today, string Zone);

/// <summary>The awake windows, the care window and today's quick choices.</summary>
[Tool]
public sealed class NasReadPlan(TimeProvider clock, Zones zones) : Service<None, NasPlanAnswer>
{
    public override ServiceInfo Info => new(Op.Read, BasePermissions.Settings, Area.Admin);

    protected override async ValueTask<Result<NasPlanAnswer>> Run(Call<None> c)
    {
        var p = await ReadNasPlan.BuildAsync(c.Sql, clock, zones, c.Ct);
        var windows = p.Windows.Select(w => new NasWindowLine(w.Id, w.Label, Enumerable.Range(1, 7).Where(n => (w.Days & 1 << (n - 1)) != 0).Select(n => n.ToString(CultureInfo.InvariantCulture)).ToList(), NasInput.FormatTime(w.FromMin), NasInput.FormatTime(w.ToMin))).ToList();
        return new NasPlanAnswer(windows, NasInput.FormatTime(p.Care.FromMin), NasInput.FormatTime(p.Care.ToMin), p.SkipDate, p.StayUntil, p.Today, p.Zone.Id);
    }
}

/// <summary>One app's rule with the hours as "HH:mm", the same as <c>nas_save_rule</c> takes.</summary>
public sealed record NasRuleLine(string App, string Kind, int EveryMinutes, string HoursFrom, string HoursTo, int LeaseMinutes, int LeaseMax);

public sealed record NasAccessAnswer(IReadOnlyList<NasRuleLine> Rules, IReadOnlyList<Lease> Leases, IReadOnlyList<ConnectionFact> AwakeBy);

/// <summary>The rules of every app, the leases that are live now and the devices that hold the NAS awake.</summary>
[Tool]
public sealed class NasReadAccess(TimeProvider clock) : Service<None, NasAccessAnswer>
{
    public override ServiceInfo Info => new(Op.Read, BasePermissions.Settings, Area.Admin) { ForeignText = true };          // the reasons of the leases, written by other apps

    protected override async ValueTask<Result<NasAccessAnswer>> Run(Call<None> c)
    {
        var (rules, leases, awakeBy) = await NasPlanStore.ReadAccessAsync(c.Sql, clock.GetUtcNow(), c.Ct);
        return new NasAccessAnswer(rules.Select(r => new NasRuleLine(r.App, r.Kind, r.EveryMinutes, NasInput.FormatTime(r.HoursFrom), NasInput.FormatTime(r.HoursTo), r.LeaseMinutes, r.LeaseMax)).ToList(), leases, awakeBy);
    }
}
