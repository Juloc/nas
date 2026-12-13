using Base.Core;

namespace Nas.Tests;

/// <summary>One round of the loop against a fake DSM and an in-memory store: nothing is sent while it is off, every doubt keeps the NAS awake, the shutdown is checked twice, and nothing private reaches the history.</summary>
public class NasCycleTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 14, 12, 0, 0, TimeSpan.Zero);     // a Monday noon

    private sealed class FakeStore(Func<int, CycleSnapshot> snapshot) : ICycleStore
    {
        public int Loads;
        public List<(string Kind, string App, string Detail)> Events { get; } = [];
        public List<string> Ended { get; } = [];
        public NasFacts? SavedFacts;
        public (DateTimeOffset? AwakeSince, DateTimeOffset? LastActive, string? Error)? State;

        public Task<CycleSnapshot> LoadAsync(CancellationToken ct) => Task.FromResult(snapshot(Loads++));
        public Task SaveFactsAsync(DateTimeOffset at, NasFacts facts, CancellationToken ct) { SavedFacts = facts; return Task.CompletedTask; }
        public Task SaveStateAsync(DateTimeOffset? awakeSince, DateTimeOffset? lastActiveAt, DateTimeOffset probedAt, string? lastError, CancellationToken ct) { State = (awakeSince, lastActiveAt, lastError); return Task.CompletedTask; }
        public Task EndLeaseAsync(Guid id, DateTimeOffset at, string reason, CancellationToken ct) { Ended.Add(reason); return Task.CompletedTask; }
        public Task AddEventAsync(DateTimeOffset at, string kind, string app, string person, string detail, CancellationToken ct) { Events.Add((kind, app, detail)); return Task.CompletedTask; }
    }

    private static NasConfig Config(bool automatics = true, DateTimeOffset? awakeSince = null, string? lastError = null, DateTimeOffset? lastActive = null) =>
        new("synology-dsm62", "192.0.2.20", "00:11:32:aa:bb:cc", "192.0.2.255", ["media"], 5001, true, true, "nas-app", true, automatics, 30, 10, 12, 180, 225, null, null,
            awakeSince ?? T0.AddHours(-3), lastActive ?? T0.AddHours(-1), lastError, []);

    private static NasConnection Conn => new("192.0.2.20", 5001, true, true, "nas-app", new NasSecret(FakeDsm.Password));

    private static CycleSnapshot Snap(NasConfig? cfg = null, bool account = true, WindowRow[]? windows = null, Lease[]? leases = null) =>
        new(cfg ?? Config(), account ? Conn : null, windows ?? [], leases ?? []);

    private static (NasCycle Cycle, FakeStore Store, FakeDsm Dsm, FakeTcp Tcp) Make(Func<int, CycleSnapshot> snapshot, int[]? open = null)
    {
        var store = new FakeStore(snapshot);
        var dsm = new FakeDsm();
        var tcp = new FakeTcp(open ?? [445, 5001]);
        var cycle = new NasCycle(store, new NasAdapters(_ => dsm, tcp), new ManualTime(T0), () => TimeZoneInfo.Utc);
        return (cycle, store, dsm, tcp);
    }

    private static bool ShutDown(FakeDsm dsm) => dsm.Requests.Any(q => q.Form.GetValueOrDefault("method") == "shutdown");

    [Fact]
    public async Task While_the_automatics_are_off_nothing_is_sent_to_the_nas()
    {
        var (cycle, store, dsm, tcp) = Make(_ => Snap(Config(automatics: false)));
        Assert.Equal(NasCycle.Off, (await cycle.RunOnceAsync(default)).Code);
        Assert.Empty(dsm.Requests);
        Assert.Empty(tcp.Asked);
        Assert.Empty(store.Events);
    }

    [Fact]
    public async Task Without_an_account_nothing_is_sent_either()
    {
        var (cycle, _, dsm, tcp) = Make(_ => Snap(account: false));
        Assert.Equal(NasCycle.Off, (await cycle.RunOnceAsync(default)).Code);
        Assert.Empty(dsm.Requests);
        Assert.Empty(tcp.Asked.Where(p => p == 5001));
    }

    [Fact]
    public async Task A_nas_that_is_down_is_only_probed_never_logged_in_to()
    {
        var (cycle, store, dsm, _) = Make(_ => Snap(), open: []);
        Assert.Equal(NasCycle.Down, (await cycle.RunOnceAsync(default)).Code);
        Assert.Empty(dsm.Requests);
        Assert.Null(store.State!.Value.AwakeSince);
    }

    [Fact]
    public async Task An_idle_nas_past_its_grace_is_shut_down_after_a_second_look_and_the_history_says_so()
    {
        var (cycle, store, dsm, _) = Make(_ => Snap());
        var r = await cycle.RunOnceAsync(default);
        Assert.Equal(NasCycle.Slept, r.Code);
        Assert.True(ShutDown(dsm));
        Assert.Equal(2, dsm.Requests.Count(q => q.Form.GetValueOrDefault("method") == "load_info"));        // read once to decide, once right before
        Assert.Contains(("sleep", "", "ok"), store.Events);
        Assert.Null(store.State!.Value.AwakeSince);
        Assert.NotNull(store.SavedFacts);
    }

    [Fact]
    public async Task A_lease_made_between_the_first_look_and_the_second_stops_the_shutdown()
    {
        var lease = Leases.Create(new LeaseRule(30, 120), "files", "Ines", "folder", null, T0, Guid.NewGuid());
        var (cycle, store, dsm, _) = Make(n => n == 0 ? Snap() : Snap(leases: [lease]));
        var r = await cycle.RunOnceAsync(default);
        Assert.Equal(NasCycle.Rechecked, r.Code);
        Assert.False(ShutDown(dsm));
        Assert.Contains(store.Events, e => e.Kind == "refused" && e.Detail == "sleep_recheck:lease");
    }

    [Fact]
    public async Task A_connection_that_opens_between_the_two_looks_stops_the_shutdown()
    {
        var (cycle, _, dsm, _) = Make(_ => Snap());
        var reads = 0;
        dsm.Override = (api, _) => api == "SYNO.Core.CurrentConnection" && ++reads == 2 ? FakeDsm.Ok("{\"items\":[{\"type\":\"CIFS\",\"who\":\"ines\"}],\"total\":1}") : null;
        Assert.Equal(NasCycle.Rechecked, (await cycle.RunOnceAsync(default)).Code);
        Assert.False(ShutDown(dsm));
    }

    [Fact]
    public async Task A_nas_that_is_awake_for_the_first_time_is_not_put_to_sleep_before_its_minimum_time()
    {
        var (cycle, store, dsm, _) = Make(_ => Snap(new NasConfig("synology-dsm62", "192.0.2.20", "", "", [], 5001, true, true, "nas-app", true, true, 30, 10, 12, 180, 225, null, null, null, null, null, [])));
        var r = await cycle.RunOnceAsync(default);
        Assert.Equal(NasCycle.Stayed, r.Code);
        Assert.False(ShutDown(dsm));
        Assert.Contains(("wake", "", "seen_up"), store.Events);
        Assert.Equal(T0, store.State!.Value.AwakeSince);
    }

    [Fact]
    public async Task An_open_window_keeps_it_awake()
    {
        var evening = new WindowRow(Guid.NewGuid(), WindowRow.Mask(DayOfWeek.Monday), 11 * 60, 13 * 60, "Mittag");
        var (cycle, _, dsm, _) = Make(_ => Snap(windows: [evening]));
        Assert.Equal(NasCycle.Stayed, (await cycle.RunOnceAsync(default)).Code);
        Assert.False(ShutDown(dsm));
    }

    [Fact]
    public async Task A_failed_read_keeps_it_awake_and_is_written_once_as_a_code()
    {
        var (cycle, store, dsm, _) = Make(_ => Snap());
        dsm.Throw = true;
        var r = await cycle.RunOnceAsync(default);
        Assert.Equal(NasCycle.Stayed, r.Code);
        Assert.Contains(("read_failed", "", NasErrors.Unreachable), store.Events);
        Assert.Equal(NasErrors.Unreachable, store.State!.Value.Error);
        // the same failure again is not written again
        var (cycle2, store2, dsm2, _) = Make(_ => Snap(Config(lastError: NasErrors.Unreachable)));
        dsm2.Throw = true;
        await cycle2.RunOnceAsync(default);
        Assert.DoesNotContain(store2.Events, e => e.Kind == "read_failed");
    }

    [Fact]
    public async Task A_wrong_password_keeps_it_awake_and_the_password_is_nowhere_in_the_history()
    {
        var dsm = new FakeDsm();
        var wrong = new NasConnection("192.0.2.20", 5001, true, true, "nas-app", new NasSecret("not-the-password-of-the-fake"));
        var withWrong = new FakeStore(_ => new CycleSnapshot(Config(), wrong, [], []));
        var cycle = new NasCycle(withWrong, new NasAdapters(_ => dsm, new FakeTcp(445, 5001)), new ManualTime(T0), () => TimeZoneInfo.Utc);
        var r = await cycle.RunOnceAsync(default);
        Assert.Equal(NasCycle.Stayed, r.Code);
        Assert.Contains(("read_failed", "", NasErrors.AuthFailed), withWrong.Events);
        var everything = string.Join('|', withWrong.Events.Select(e => $"{e.Kind}/{e.App}/{e.Detail}")) + withWrong.State;
        Assert.DoesNotContain("not-the-password-of-the-fake", everything);
        Assert.DoesNotContain(FakeDsm.Password, everything);
    }

    [Fact]
    public async Task The_history_of_a_whole_sleep_never_holds_the_password()
    {
        var (cycle, store, _, _) = Make(_ => Snap());
        await cycle.RunOnceAsync(default);
        Assert.DoesNotContain(FakeDsm.Password, string.Join('|', store.Events.Select(e => $"{e.Kind}/{e.App}/{e.Detail}")));
    }

    [Fact]
    public async Task A_nas_that_refuses_the_shutdown_is_written_as_refused_and_not_as_slept()
    {
        var (cycle, store, dsm, _) = Make(_ => Snap());
        dsm.Override = (api, _) => api == "SYNO.Core.System" ? FakeDsm.Fail(105) : null;
        var r = await cycle.RunOnceAsync(default);
        Assert.Equal(NasCycle.SleepFailed, r.Code);
        Assert.DoesNotContain(store.Events, e => e.Kind == "sleep");
        Assert.Contains(store.Events, e => e.Kind == "refused" && e.Detail.StartsWith("sleep_failed:"));
    }

    [Fact]
    public async Task A_lease_that_ran_out_is_ended_and_the_history_says_so()
    {
        var old = Leases.Create(new LeaseRule(30, 120), "files", "Ines", "folder", null, T0.AddHours(-2), Guid.NewGuid());
        var (cycle, store, _, _) = Make(_ => Snap(leases: [old]));
        await cycle.RunOnceAsync(default);
        Assert.Contains("expired", store.Ended);
        Assert.Contains(("lease", "files", "expired"), store.Events);
    }
}
