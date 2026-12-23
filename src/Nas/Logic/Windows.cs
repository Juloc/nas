namespace Nas;

/// <summary>One row of the weekly plan (PLAN 7): the days as a bit mask (bit 0 = Monday ... bit 6 = Sunday), a time span in minutes of the local day, a label. A span whose end is before its start runs over midnight and belongs to the day it starts on.</summary>
public sealed record WindowRow(Guid Id, int Days, int FromMin, int ToMin, string Label,
    DateTimeOffset? CreatedAt = null, string CreatedBy = "", DateTimeOffset? UpdatedAt = null, string UpdatedBy = "")
{
    public static int Mask(params DayOfWeek[] days) => days.Aggregate(0, (m, d) => m | 1 << Index(d));

    /// <summary>Monday is 0, Sunday is 6.</summary>
    public static int Index(DayOfWeek d) => ((int)d + 6) % 7;

    public bool Valid => Days is >= 1 and <= 127 && FromMin is >= 0 and <= 1439 && ToMin is >= 0 and <= 1439 && FromMin != ToMin;
}

/// <summary>The nightly care window (default 03:00 to 03:45), every day; the end before the start runs over midnight.</summary>
public sealed record CareWindow(int FromMin, int ToMin)
{
    public static readonly CareWindow Default = new(180, 225);
}

/// <summary>The quick buttons of PLAN 7: "Heute Abend nicht" skips the weekly windows that START on that local day; "Heute bis 23:00 wach lassen" keeps the NAS awake until a moment.</summary>
public sealed record WindowOverrides(DateOnly? SkipDate, DateTimeOffset? StayUntil)
{
    public static readonly WindowOverrides None = new(null, null);

    /// <summary>"Stay awake until 23:00 today": that moment on the local day of <paramref name="now"/>; null when it has passed.</summary>
    public static DateTimeOffset? StayUntilToday(DateTimeOffset now, TimeZoneInfo zone, int minuteOfDay = 23 * 60)
    {
        var local = TimeZoneInfo.ConvertTime(now, zone);
        var wall = local.Date.AddMinutes(minuteOfDay);
        var at = new DateTimeOffset(wall, zone.GetUtcOffset(wall));
        return at > now ? at : null;
    }
}

public enum WindowKind { Weekly, Care, Stay }

/// <summary>One reason the NAS is awake by the clock: which kind, its label, and when it ends.</summary>
public sealed record OpenWindow(WindowKind Kind, string Label, DateTimeOffset Ends);

public sealed record WindowState(IReadOnlyList<OpenWindow> Open, DateTimeOffset? NextOpens)
{
    public bool IsOpen => Open.Count > 0;
    public bool CareOpen => Open.Any(w => w.Kind == WindowKind.Care);
}

/// <summary>The awake windows as pure logic: no clock of its own, no I/O; the caller hands in the moment (from the TimeProvider, CODE-05) and the rows.</summary>
public static class Windows
{
    public static WindowState Evaluate(DateTimeOffset now, TimeZoneInfo zone, IReadOnlyList<WindowRow> rows, CareWindow care, WindowOverrides overrides)
    {
        var local = TimeZoneInfo.ConvertTime(now, zone).DateTime;
        var open = new List<OpenWindow>();
        foreach (var span in Spans(local.Date.AddDays(-1), local.Date.AddDays(1), rows, care, overrides))
            if (span.Start <= local && local < span.End) open.Add(new OpenWindow(span.Kind, span.Label, At(span.End, zone)));
        if (overrides.StayUntil is { } stay && now < stay) open.Add(new OpenWindow(WindowKind.Stay, "", stay));
        // the next start after now, looking one week ahead
        DateTimeOffset? next = null;
        foreach (var span in Spans(local.Date, local.Date.AddDays(8), rows, care, overrides))
            if (span.Start > local && (next is null || At(span.Start, zone) < next)) next = At(span.Start, zone);
        return new WindowState(open, next);
    }

    private readonly record struct Span(DateTime Start, DateTime End, WindowKind Kind, string Label);

    // every span that STARTS on a day from first to last (both included) as wall-clock times; a span that starts on a skipped day is left out (the care window is never skipped)
    private static IEnumerable<Span> Spans(DateTime first, DateTime last, IReadOnlyList<WindowRow> rows, CareWindow care, WindowOverrides overrides)
    {
        for (var day = first.Date; day <= last.Date; day = day.AddDays(1))
        {
            var skipped = overrides.SkipDate is { } s && s == DateOnly.FromDateTime(day);
            if (!skipped)
                foreach (var r in rows)
                    if (r.Valid && (r.Days >> WindowRow.Index(day.DayOfWeek) & 1) == 1)
                        yield return new Span(day.AddMinutes(r.FromMin), day.AddMinutes(r.ToMin > r.FromMin ? r.ToMin : r.ToMin + 1440), WindowKind.Weekly, r.Label);
            if (care.FromMin != care.ToMin)
                yield return new Span(day.AddMinutes(care.FromMin), day.AddMinutes(care.ToMin > care.FromMin ? care.ToMin : care.ToMin + 1440), WindowKind.Care, "");
        }
    }

    private static DateTimeOffset At(DateTime wall, TimeZoneInfo zone) => new(wall, zone.IsInvalidTime(wall) ? zone.GetUtcOffset(wall.AddHours(1)) : zone.GetUtcOffset(wall));
}
