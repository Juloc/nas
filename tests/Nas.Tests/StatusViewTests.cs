namespace Nas.Tests;

/// <summary>The status as pure logic over what the loop stored (PLAN 8): the five states, until when, why, the next window, the address and the shares.</summary>
public class StatusViewTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 14, 12, 0, 0, TimeSpan.Zero);          // a Monday noon

    private static NasConfig Config(bool automatics = true, DateTimeOffset? probed = null, DateTimeOffset? awake = null, string reasons = "", DateTimeOffset? wakeSent = null) =>
        new("synology-dsm62", "192.0.2.20", "", "", ["media", "paperless"], 5001, true, true, "nas-app", true, automatics, 30, 10, 12, 180, 225, null, null, awake, null, null, [],
            WakeSentAt: wakeSent, LastReasons: reasons, LastProbeAt: probed ?? T0.AddMinutes(-1), TypicalWakeSeconds: 100);

    private static NasStatusView Build(NasConfig cfg, WindowRow[]? windows = null, Lease[]? live = null) =>
        StatusView.Build(cfg, windows ?? [], live ?? [], T0, TimeZoneInfo.Utc);

    [Fact]
    public void A_nas_that_was_not_there_at_the_last_look_is_asleep_and_its_shares_are_not_ready()
    {
        var s = Build(Config());
        Assert.Equal(NasStates.Asleep, s.State);
        Assert.Null(s.Since);
        Assert.Null(s.AwakeUntil);
        Assert.Equal("192.0.2.20", s.Address);
        Assert.Equal(100, s.TypicalWakeSeconds);
        Assert.Equal([new ShareState("media", false), new ShareState("paperless", false)], s.Shares);
    }

    [Fact]
    public void A_wake_in_the_last_five_minutes_is_waking_and_an_older_one_is_not()
    {
        Assert.Equal(NasStates.Waking, Build(Config(wakeSent: T0.AddMinutes(-4))).State);
        Assert.Equal(NasStates.Asleep, Build(Config(wakeSent: T0.AddMinutes(-5))).State);
    }

    [Fact]
    public void An_awake_nas_says_since_when_until_when_and_why_and_its_shares_are_ready()
    {
        var lease = Leases.Create(new LeaseRule(30, 120), "files", "p", "folder", null, T0.AddMinutes(-5), Guid.NewGuid());          // until 12:25
        var s = Build(Config(awake: T0.AddHours(-1), reasons: "lease,min_awake"), live: [lease]);
        Assert.Equal(NasStates.Awake, s.State);
        Assert.Equal(T0.AddHours(-1), s.Since);
        Assert.Equal(T0.AddMinutes(25), s.AwakeUntil);
        Assert.Equal("lease", s.Reason);
        Assert.All(s.Shares, x => Assert.True(x.Ready));
    }

    [Fact]
    public void An_awake_nas_with_no_reason_left_is_sleeping_soon()
    {
        Assert.Equal(NasStates.SleepingSoon, Build(Config(awake: T0.AddHours(-3), reasons: "")).State);
    }

    [Fact]
    public void Until_is_the_latest_of_the_leases_the_open_windows_and_the_minimum_time_and_the_next_window_is_named()
    {
        var evening = new WindowRow(Guid.NewGuid(), WindowRow.Mask(DayOfWeek.Monday), 11 * 60, 14 * 60, "Mittag");
        var next = new WindowRow(Guid.NewGuid(), WindowRow.Mask(DayOfWeek.Monday), 18 * 60, 22 * 60, "Abend");
        var s = Build(Config(awake: T0.AddHours(-1), reasons: "window"), [evening, next]);
        Assert.Equal(T0.AddHours(2), s.AwakeUntil);
        Assert.Equal("window", s.Reason);
        Assert.Equal(T0.AddHours(6), s.NextWindow);
    }

    [Fact]
    public void Without_a_recent_look_or_an_address_or_with_the_automatics_off_the_state_is_unknown()
    {
        Assert.Equal(NasStates.Unknown, Build(Config(probed: T0.AddMinutes(-7))).State);
        Assert.Equal(NasStates.Asleep, Build(Config(probed: T0.AddMinutes(-6))).State);          // exactly three rounds is still a look
        Assert.Equal(NasStates.Unknown, Build(Config(automatics: false)).State);
        Assert.Equal(NasStates.Unknown, Build(Config() with { Address = "" }).State);
        Assert.Equal(NasStates.Unknown, Build(Config() with { LastProbeAt = null }).State);
    }
}
