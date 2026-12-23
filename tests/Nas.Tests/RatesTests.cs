namespace Nas.Tests;

public class RatesTests
{
    private static readonly TimeZoneInfo Utc = TimeZoneInfo.Utc;
    private static DateTimeOffset At(int h, int m = 0, int day = 14) => new(2026, 12, day, h, m, 0, TimeSpan.Zero);

    private static readonly WakeRule Ai = new("ai", WakeKind.Auto, 60, 7 * 60, 23 * 60);
    private static readonly WakeRule Files = new("files", WakeKind.Ask, 0, 0, 0);
    private static readonly WakeRule Care = new("care", WakeKind.Own, 0, 0, 0);
    private static readonly WakeHistory None = new(null, 0);

    private static WakeAsk Ask(string app, bool confirmed = false, bool ui = false, bool awake = false, bool on = true, bool care = false) => new(app, confirmed, ui, awake, on, care);

    [Fact]
    public void An_ask_app_without_the_click_is_refused_and_with_it_allowed()
    {
        Assert.Equal(WakeCodes.NotConfirmed, Rates.Check(Files, Ask("files"), None, At(12), Utc, 12).Code);
        Assert.True(Rates.Check(Files, Ask("files", confirmed: true), None, At(12), Utc, 12).Allowed);
    }

    [Fact]
    public void An_awake_nas_gives_every_app_with_a_rule_its_lease_without_a_click_or_a_wait()
    {
        Assert.True(Rates.Check(Files, Ask("files", awake: true), None, At(12), Utc, 12).Allowed);
        Assert.True(Rates.Check(Care, Ask("care", awake: true), None, At(12), Utc, 12).Allowed);
        Assert.Equal(WakeCodes.NotAllowed, Rates.Check(null, Ask("stranger", awake: true), None, At(12), Utc, 12).Code);
    }

    [Fact]
    public void The_ai_may_wake_without_a_click()
    {
        Assert.True(Rates.Check(Ai, Ask("ai"), None, At(12), Utc, 12).Allowed);
    }

    [Fact]
    public void The_ai_rate_is_once_in_60_minutes()
    {
        var last = At(12);
        var at59 = Rates.Check(Ai, Ask("ai"), new WakeHistory(last, 1), At(12, 59), Utc, 12);
        Assert.False(at59.Allowed);
        Assert.Equal(WakeCodes.TooSoon, at59.Code);
        Assert.Equal(60, at59.RetryAfterSeconds);
        Assert.True(Rates.Check(Ai, Ask("ai"), new WakeHistory(last, 1), At(13, 0), Utc, 12).Allowed);   // exactly 60 minutes
        Assert.True(Rates.Check(Ai, Ask("ai"), new WakeHistory(last, 1), At(13, 1), Utc, 12).Allowed);   // 61 minutes
    }

    [Fact]
    public void The_ai_rate_counts_only_wakes_not_leases_on_an_awake_nas()
    {
        Assert.True(Rates.Check(Ai, Ask("ai", awake: true), new WakeHistory(At(12), 0), At(12, 30), Utc, 12).Allowed);
    }

    [Fact]
    public void The_ai_may_only_ask_from_07_to_23()
    {
        Assert.Equal(WakeCodes.QuietHours, Rates.Check(Ai, Ask("ai"), None, At(6, 59), Utc, 12).Code);
        Assert.True(Rates.Check(Ai, Ask("ai"), None, At(7, 0), Utc, 12).Allowed);
        Assert.True(Rates.Check(Ai, Ask("ai"), None, At(22, 59), Utc, 12).Allowed);
        Assert.Equal(WakeCodes.QuietHours, Rates.Check(Ai, Ask("ai"), None, At(23, 0), Utc, 12).Code);
        Assert.Equal(WakeCodes.QuietHours, Rates.Check(Ai, Ask("ai"), None, At(3, 0), Utc, 12).Code);
    }

    [Fact]
    public void The_hours_limit_only_the_start_of_a_sleeping_nas()
    {
        Assert.True(Rates.Check(Ai, Ask("ai", awake: true), None, At(3), Utc, 12).Allowed);
        Assert.True(Rates.Check(Docker, Ask("docker", awake: true), None, At(12), Utc, 12).Allowed);          // a backup by day on a NAS that is awake anyway
        Assert.Equal(WakeCodes.QuietHours, Rates.Check(Docker, Ask("docker"), None, At(12), Utc, 12).Code);
    }

    [Fact]
    public void Quiet_hours_use_the_local_clock()
    {
        var plus2 = TimeZoneInfo.CreateCustomTimeZone("t", TimeSpan.FromHours(2), "t", "t");
        Assert.Equal(WakeCodes.QuietHours, Rates.Check(Ai, Ask("ai"), None, At(21, 30), plus2, 12).Code);   // 23:30 there
        Assert.True(Rates.Check(Ai, Ask("ai"), None, At(5, 30), plus2, 12).Allowed);                       // 07:30 there
    }

    [Fact]
    public void Hours_over_midnight_are_understood()
    {
        Assert.True(Rates.InHours(23 * 60 + 30, 22 * 60, 6 * 60));
        Assert.True(Rates.InHours(5 * 60, 22 * 60, 6 * 60));
        Assert.False(Rates.InHours(12 * 60, 22 * 60, 6 * 60));
    }

    [Fact]
    public void The_daily_cap_stops_a_real_wake_and_says_when_it_ends()
    {
        var v = Rates.Check(Files, Ask("files", confirmed: true), new WakeHistory(null, 12), At(22), Utc, 12);
        Assert.Equal(WakeCodes.DailyCap, v.Code);
        Assert.Equal(2 * 3600, v.RetryAfterSeconds);
        Assert.True(Rates.Check(Files, Ask("files", confirmed: true), new WakeHistory(null, 11), At(22), Utc, 12).Allowed);
    }

    [Fact]
    public void The_daily_cap_does_not_stop_a_lease_on_a_nas_that_is_awake_and_the_own_button_passes_it()
    {
        Assert.True(Rates.Check(Files, Ask("files", confirmed: true, awake: true), new WakeHistory(null, 12), At(22), Utc, 12).Allowed);
        Assert.True(Rates.Check(Files, Ask("nas", ui: true), new WakeHistory(null, 40), At(22), Utc, 12).Allowed);
    }

    [Fact]
    public void With_the_automatics_off_a_real_wake_is_refused_as_paused()
    {
        Assert.Equal(WakeCodes.Paused, Rates.Check(Files, Ask("files", confirmed: true, on: false), None, At(12), Utc, 12).Code);
        Assert.True(Rates.Check(Files, Ask("files", confirmed: true, on: false, awake: true), None, At(12), Utc, 12).Allowed);
    }

    [Fact]
    public void A_job_of_the_care_window_wakes_only_inside_it()
    {
        Assert.Equal(WakeCodes.OutsideCare, Rates.Check(Care, Ask("care"), None, At(3), Utc, 12).Code);
        Assert.True(Rates.Check(Care, Ask("care", care: true), None, At(3), Utc, 12).Allowed);
    }

    [Fact]
    public void An_unknown_app_is_not_allowed()
    {
        Assert.Equal(WakeCodes.NotAllowed, Rates.Check(null, Ask("stranger", confirmed: true), None, At(12), Utc, 12).Code);
    }

    // the docker app's nightly backup (migrations 005, 006): auto, 03:00 to 05:00, at most once in 2 hours, no click
    private static readonly WakeRule Docker = new("docker", WakeKind.Auto, 120, 3 * 60, 5 * 60);

    [Fact]
    public void The_nightly_backup_wakes_without_a_click_only_in_its_hours_and_once_a_night()
    {
        Assert.True(Rates.Check(Docker, Ask("docker"), None, At(3, 30), Utc, 12).Allowed);
        Assert.Equal(WakeCodes.QuietHours, Rates.Check(Docker, Ask("docker"), None, At(12), Utc, 12).Code);
        Assert.Equal(WakeCodes.TooSoon, Rates.Check(Docker, Ask("docker"), new WakeHistory(At(3, 30), 1), At(4, 10), Utc, 12).Code);
        Assert.True(Rates.Check(Docker, Ask("docker"), new WakeHistory(At(3, 30), 1), At(3, 30, day: 15), Utc, 12).Allowed);
    }

    [Fact]
    public void A_persons_click_always_wakes_also_with_the_automatics_off()
    {
        var click = new WakeAsk("docker", true, false, false, true, false, ByPerson: true);
        Assert.True(Rates.Check(Docker, click, None, At(14), Utc, 12).Allowed);          // outside its hours
        Assert.True(Rates.Check(Docker, click, new WakeHistory(At(13, 30), 1), At(14), Utc, 12).Allowed);          // within its least time
        Assert.True(Rates.Check(Docker, click, new WakeHistory(null, 12), At(14), Utc, 12).Allowed);          // past the daily cap
        Assert.True(Rates.Check(Docker, click with { AutomaticsOn = false }, None, At(14), Utc, 12).Allowed);
        Assert.True(Rates.Check(Docker, click with { AutomaticsOn = false, NasAwake = true }, None, At(14), Utc, 12).Allowed);
        // the AI's tool path says confirmed but is no person's click: its hours still hold
        Assert.Equal(WakeCodes.QuietHours, Rates.Check(Ai, Ask("ai", confirmed: true), None, At(2), Utc, 12).Code);
        // a setup by day does not block the night
        Assert.True(Rates.Check(Docker, Ask("docker"), new WakeHistory(At(14), 1), At(3, 30, day: 15), Utc, 12).Allowed);
    }
}
