namespace Nas.Tests;

/// <summary>The weekly plan, the care window and the quick buttons as pure logic (PLAN 7). 14 December 2026 is a Monday.</summary>
public class WindowsTests
{
    private static readonly TimeZoneInfo Utc = TimeZoneInfo.Utc;
    private static readonly TimeZoneInfo Plus1 = TimeZoneInfo.CreateCustomTimeZone("test+1", TimeSpan.FromHours(1), "test+1", "test+1");

    private static DateTimeOffset At(int day, int h, int m = 0, int offset = 0) => new(2026, 12, day, h, m, 0, TimeSpan.FromHours(offset));
    private static readonly int Weekdays = WindowRow.Mask(DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday);
    private static readonly int Weekend = WindowRow.Mask(DayOfWeek.Saturday, DayOfWeek.Sunday);
    private static readonly WindowRow Evening = new(Guid.NewGuid(), Weekdays, 18 * 60, 23 * 60, "Feierabend");
    private static readonly WindowRow Late = new(Guid.NewGuid(), WindowRow.Mask(DayOfWeek.Friday), 22 * 60, 2 * 60, "Freitag lang");
    private static readonly CareWindow NoCare = new(0, 0);

    private static WindowState Eval(DateTimeOffset now, WindowRow[] rows, CareWindow? care = null, WindowOverrides? o = null, TimeZoneInfo? zone = null) =>
        Windows.Evaluate(now, zone ?? Utc, rows, care ?? NoCare, o ?? WindowOverrides.None);

    [Fact]
    public void A_weekday_window_is_open_inside_and_closed_at_its_edges()
    {
        Assert.False(Eval(At(14, 17, 59), [Evening]).IsOpen);
        Assert.True(Eval(At(14, 18, 0), [Evening]).IsOpen);            // the start belongs to the window
        Assert.True(Eval(At(14, 22, 59), [Evening]).IsOpen);
        Assert.False(Eval(At(14, 23, 0), [Evening]).IsOpen);           // the end does not
    }

    [Fact]
    public void A_window_only_opens_on_its_days()
    {
        Assert.True(Eval(At(18, 19), [Evening]).IsOpen);               // Friday
        Assert.False(Eval(At(19, 19), [Evening]).IsOpen);              // Saturday
        Assert.False(Eval(At(20, 19), [Evening]).IsOpen);              // Sunday
        Assert.True(Eval(At(19, 19), [new WindowRow(Guid.NewGuid(), Weekend, 18 * 60, 23 * 60, "Wochenende")]).IsOpen);
    }

    [Fact]
    public void A_window_over_midnight_belongs_to_the_day_it_starts_on()
    {
        Assert.True(Eval(At(18, 23, 30), [Late]).IsOpen);              // Friday night
        Assert.True(Eval(At(19, 1, 59), [Late]).IsOpen);               // Saturday morning, still Friday's window
        Assert.False(Eval(At(19, 2, 0), [Late]).IsOpen);
        Assert.False(Eval(At(14, 1, 0), [Late]).IsOpen);               // Monday 01:00 is not Sunday's window: Late has no Sunday
        Assert.False(Eval(At(20, 1, 0), [Late]).IsOpen);               // Sunday morning: Saturday has no window
    }

    [Fact]
    public void The_weekday_edge_uses_the_local_day_not_the_utc_day()
    {
        // 23:30 UTC on Friday is already Saturday 00:30 at +1: Friday's overnight window still holds; the plain Friday evening window is over
        var now = At(18, 23, 30);
        Assert.True(Eval(now, [Late], zone: Plus1).IsOpen);
        Assert.False(Eval(now, [Evening], zone: Plus1).IsOpen);
        // 17:30 UTC on Monday is 18:30 at +1: the evening window is open there, closed in UTC
        Assert.True(Eval(At(14, 17, 30), [Evening], zone: Plus1).IsOpen);
        Assert.False(Eval(At(14, 17, 30), [Evening], zone: Utc).IsOpen);
    }

    [Fact]
    public void The_nightly_care_window_opens_every_day_and_is_marked_as_care()
    {
        var care = new CareWindow(180, 225);
        var inside = Eval(At(15, 3, 20), [], care);
        Assert.True(inside.CareOpen);
        Assert.Equal(WindowKind.Care, inside.Open.Single().Kind);
        Assert.False(Eval(At(15, 2, 59), [], care).IsOpen);
        Assert.False(Eval(At(15, 3, 45), [], care).IsOpen);
        Assert.True(Eval(At(20, 3, 0), [], care).IsOpen);              // a Sunday too
    }

    [Fact]
    public void A_care_window_over_midnight_works()
    {
        var care = new CareWindow(23 * 60 + 30, 30);
        Assert.True(Eval(At(15, 23, 45), [], care).CareOpen);
        Assert.True(Eval(At(16, 0, 10), [], care).CareOpen);
        Assert.False(Eval(At(16, 0, 30), [], care).CareOpen);
    }

    [Fact]
    public void Skip_today_skips_the_weekly_windows_that_start_today_but_not_the_care_window()
    {
        var skip = new WindowOverrides(new DateOnly(2026, 12, 14), null);
        Assert.False(Eval(At(14, 19), [Evening], o: skip).IsOpen);
        Assert.True(Eval(At(15, 19), [Evening], o: skip).IsOpen);      // tomorrow is not skipped
        Assert.True(Eval(At(14, 3, 10), [], new CareWindow(180, 225), skip).CareOpen);
        // a skipped Friday night window is also skipped after midnight
        Assert.False(Eval(At(19, 1, 0), [Late], o: new WindowOverrides(new DateOnly(2026, 12, 18), null)).IsOpen);
    }

    [Fact]
    public void Stay_until_keeps_it_open_until_the_moment_and_not_after()
    {
        var o = new WindowOverrides(null, At(14, 23));
        var state = Eval(At(14, 10), [], o: o);
        Assert.True(state.IsOpen);
        Assert.Equal(WindowKind.Stay, state.Open.Single().Kind);
        Assert.True(Eval(At(14, 22, 59), [], o: o).IsOpen);
        Assert.False(Eval(At(14, 23, 0), [], o: o).IsOpen);
    }

    [Fact]
    public void Stay_until_today_is_a_moment_on_the_local_day_and_nothing_once_it_has_passed()
    {
        Assert.Equal(At(14, 23), WindowOverrides.StayUntilToday(At(14, 10), Utc));
        Assert.Null(WindowOverrides.StayUntilToday(At(14, 23, 5), Utc));
        Assert.Equal(At(15, 23, offset: 1), WindowOverrides.StayUntilToday(At(15, 0, 30, offset: 1), Plus1));
    }

    [Fact]
    public void The_next_opening_is_found_across_days()
    {
        var state = Eval(At(14, 20), [Evening]);
        Assert.Equal(At(15, 18), state.NextOpens);
        Assert.Equal(At(21, 18), Eval(At(18, 23, 30), [Evening]).NextOpens);   // Friday late: next is Monday? no: Saturday and Sunday have none, so Monday 21 December
        Assert.Null(Eval(At(14, 12), []).NextOpens);
    }

    [Fact]
    public void A_broken_row_never_opens()
    {
        Assert.False(Eval(At(14, 19), [new WindowRow(Guid.NewGuid(), Weekdays, 600, 600, "same")]).IsOpen);
        Assert.False(Eval(At(14, 19), [new WindowRow(Guid.NewGuid(), 0, 0, 1000, "no days")]).IsOpen);
    }
}
