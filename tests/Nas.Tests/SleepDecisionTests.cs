namespace Nas.Tests;

/// <summary>The sleep decision of PLAN 6: every reason to stay awake, the grace time, the minimum awake time, the pause switch and every fail-safe.</summary>
public class SleepDecisionTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 14, 12, 0, 0, TimeSpan.Zero);
    private static readonly WindowState Closed = new([], null);

    private static NasFacts Calm() => new("DS412+", "6.2.4", 3600, 38,
        [new VolumeFact("volume_1", 1000, 400, "normal", true)], [new DiskFact("sda", "disk", 35, "normal", true)], [], []);

    private static readonly ConnectionFact Other = new("CIFS", "192.0.2.77", false);

    private static SleepInput Idle() => new(Now, true, true, Calm(), Now.AddHours(-3), Now.AddMinutes(-30), Closed, 0, 30, 10);

    [Fact]
    public void With_no_reason_and_the_grace_over_it_sleeps()
    {
        var v = SleepDecision.Decide(Idle());
        Assert.Equal(SleepAction.Sleep, v.Action);
        Assert.Equal(SleepDecision.Ok, v.Code);
    }

    [Fact]
    public void An_open_weekly_window_keeps_it_awake()
    {
        var w = new WindowState([new OpenWindow(WindowKind.Weekly, "Feierabend", Now.AddHours(1))], null);
        var v = SleepDecision.Decide(Idle() with { Windows = w });
        Assert.Equal(SleepAction.StayAwake, v.Action);
        Assert.Contains(SleepDecision.Window, v.Reasons);
        Assert.Equal(Now, v.LastActiveAt);
    }

    [Fact]
    public void The_care_window_and_stay_until_keep_it_awake()
    {
        Assert.Contains(SleepDecision.Care, SleepDecision.Decide(Idle() with { Windows = new WindowState([new OpenWindow(WindowKind.Care, "", Now.AddMinutes(20))], null) }).Reasons);
        Assert.Contains(SleepDecision.Stay, SleepDecision.Decide(Idle() with { Windows = new WindowState([new OpenWindow(WindowKind.Stay, "", Now.AddHours(2))], null) }).Reasons);
    }

    [Fact]
    public void A_lease_keeps_it_awake()
    {
        var v = SleepDecision.Decide(Idle() with { ActiveLeases = 1 });
        Assert.Equal(SleepAction.StayAwake, v.Action);
        Assert.Contains(SleepDecision.Lease, v.Reasons);
    }

    [Fact]
    public void The_minimum_awake_time_holds_for_30_minutes_after_a_wake()
    {
        Assert.Contains(SleepDecision.MinAwake, SleepDecision.Decide(Idle() with { AwakeSince = Now.AddMinutes(-29) }).Reasons);
        Assert.Equal(SleepAction.Sleep, SleepDecision.Decide(Idle() with { AwakeSince = Now.AddMinutes(-30) }).Action);
    }

    [Fact]
    public void Not_knowing_since_when_it_is_up_keeps_it_awake()
    {
        Assert.Contains(SleepDecision.AwakeUnknown, SleepDecision.Decide(Idle() with { AwakeSince = null }).Reasons);
    }

    [Fact]
    public void The_grace_time_of_10_minutes_counts_from_the_last_reason()
    {
        var v = SleepDecision.Decide(Idle() with { LastActiveAt = Now.AddMinutes(-9) });
        Assert.Equal(SleepAction.StayAwake, v.Action);
        Assert.Equal(SleepDecision.Grace, v.Code);
        Assert.Equal(SleepAction.Sleep, SleepDecision.Decide(Idle() with { LastActiveAt = Now.AddMinutes(-10) }).Action);
    }

    [Fact]
    public void A_first_round_without_a_reason_starts_the_grace_and_does_not_sleep()
    {
        var v = SleepDecision.Decide(Idle() with { LastActiveAt = null });
        Assert.Equal(SleepAction.StayAwake, v.Action);
        Assert.Equal(Now, v.LastActiveAt);
    }

    [Fact]
    public void The_pause_switch_means_never_sleep()
    {
        var v = SleepDecision.Decide(Idle() with { AutomaticsOn = false });
        Assert.Equal(SleepAction.StayAwake, v.Action);
        Assert.Contains(SleepDecision.Paused, v.Reasons);
    }

    [Fact]
    public void Unknown_facts_keep_it_awake()
    {
        var v = SleepDecision.Decide(Idle() with { Facts = null });
        Assert.Equal(SleepAction.StayAwake, v.Action);
        Assert.Contains(SleepDecision.FactsUnknown, v.Reasons);
    }

    [Fact]
    public void A_nas_that_reports_no_volume_keeps_it_awake()
    {
        Assert.Contains(SleepDecision.NoVolumes, SleepDecision.Decide(Idle() with { Facts = Calm() with { Volumes = [] } }).Reasons);
    }

    [Fact]
    public void A_degraded_volume_or_disk_keeps_it_awake()
    {
        var badVolume = Calm() with { Volumes = [new VolumeFact("volume_1", 1000, 400, "degrade", false)] };
        var badDisk = Calm() with { Disks = [new DiskFact("sda", "disk", 35, "failing", false)] };
        Assert.Contains(SleepDecision.Degraded, SleepDecision.Decide(Idle() with { Facts = badVolume }).Reasons);
        Assert.Contains(SleepDecision.Degraded, SleepDecision.Decide(Idle() with { Facts = badDisk }).Reasons);
    }

    [Fact]
    public void A_running_job_keeps_it_awake()
    {
        var v = SleepDecision.Decide(Idle() with { Facts = Calm() with { BusyJobs = ["scrub"] } });
        Assert.Equal(SleepAction.StayAwake, v.Action);
        Assert.Contains(SleepDecision.Busy, v.Reasons);
    }

    [Fact]
    public void An_open_connection_on_a_share_keeps_it_awake()
    {
        var v = SleepDecision.Decide(Idle() with { Facts = Calm() with { Connections = [Other] } });
        Assert.Equal(SleepAction.StayAwake, v.Action);
        Assert.Contains(SleepDecision.Connections, v.Reasons);
    }

    [Fact]
    public void Several_reasons_are_all_named()
    {
        var v = SleepDecision.Decide(Idle() with { ActiveLeases = 2, Facts = Calm() with { Connections = [Other, Other, Other], BusyJobs = ["update"] } });
        Assert.Equal([SleepDecision.Lease, SleepDecision.Busy, SleepDecision.Connections], v.Reasons);
    }

    [Fact]
    public void A_nas_that_does_not_answer_is_left_alone()
    {
        var v = SleepDecision.Decide(Idle() with { Reachable = false });
        Assert.Equal(SleepAction.StayAwake, v.Action);
        Assert.Equal(SleepDecision.NotReachable, v.Code);
    }

    [Fact]
    public void Every_fail_safe_case_alone_prevents_sleep()
    {
        // the one rule behind all of them: from the calm state, exactly one doubt is enough to stay awake
        var doubts = new Func<SleepInput, SleepInput>[]
        {
            i => i with { AutomaticsOn = false }, i => i with { Facts = null }, i => i with { AwakeSince = null }, i => i with { ActiveLeases = 1 },
            i => i with { Facts = Calm() with { Connections = [Other] } }, i => i with { Facts = Calm() with { BusyJobs = ["rebuild"] } },
            i => i with { Facts = Calm() with { Volumes = [] } }, i => i with { Facts = Calm() with { Volumes = [new VolumeFact("v", 1, 1, "crashed", false)] } },
        };
        Assert.Equal(SleepAction.Sleep, SleepDecision.Decide(Idle()).Action);
        foreach (var doubt in doubts) Assert.Equal(SleepAction.StayAwake, SleepDecision.Decide(doubt(Idle())).Action);
    }

    private static readonly string[] Server = ["192.0.2.10"];

    [Fact]
    public void An_idle_session_of_a_permanent_client_does_not_keep_it_awake()
    {
        var v = SleepDecision.Decide(Idle() with { PermanentClients = Server, Facts = Calm() with { Connections = [new ConnectionFact("CIFS", "192.0.2.10", false)] } });
        Assert.Equal(SleepAction.Sleep, v.Action);
    }

    [Fact]
    public void A_session_of_a_permanent_client_whose_activity_the_nas_does_not_say_counts_as_idle()
    {
        var v = SleepDecision.Decide(Idle() with { PermanentClients = Server, Facts = Calm() with { Connections = [new ConnectionFact("CIFS", "192.0.2.10", null)] } });
        Assert.Equal(SleepAction.Sleep, v.Action);
    }

    [Fact]
    public void A_permanent_client_with_an_open_file_keeps_it_awake()
    {
        var v = SleepDecision.Decide(Idle() with { PermanentClients = Server, Facts = Calm() with { Connections = [new ConnectionFact("CIFS", "192.0.2.10", true)] } });
        Assert.Equal(SleepAction.StayAwake, v.Action);
        Assert.Contains(SleepDecision.Connections, v.Reasons);
    }

    [Fact]
    public void An_unknown_client_keeps_it_awake_even_when_others_are_permanent()
    {
        var v = SleepDecision.Decide(Idle() with { PermanentClients = Server, Facts = Calm() with { Connections = [new ConnectionFact("CIFS", "192.0.2.10", false), Other] } });
        Assert.Equal(SleepAction.StayAwake, v.Action);
        Assert.Contains(SleepDecision.Connections, v.Reasons);
    }

    [Fact]
    public void Without_a_list_every_connection_keeps_it_awake_and_a_host_name_never_matches()
    {
        Assert.Equal(SleepAction.StayAwake, SleepDecision.Decide(Idle() with { Facts = Calm() with { Connections = [new ConnectionFact("CIFS", "192.0.2.10", false)] } }).Action);
        Assert.Equal(SleepAction.StayAwake, SleepDecision.Decide(Idle() with { PermanentClients = Server, Facts = Calm() with { Connections = [new ConnectionFact("CIFS", "server.example", false)] } }).Action);
    }

    [Fact]
    public void An_ipv4_address_written_as_ipv6_still_matches()
    {
        var v = SleepDecision.Decide(Idle() with { PermanentClients = Server, Facts = Calm() with { Connections = [new ConnectionFact("CIFS", "::ffff:192.0.2.10", false)] } });
        Assert.Equal(SleepAction.Sleep, v.Action);
    }
}
