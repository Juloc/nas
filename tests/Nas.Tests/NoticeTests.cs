using Base.Accounts;
using Base.Ui;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Nas.Tests;

/// <summary>When the administrators are told and when not (pure), and a round that goes on when a notice fails. The loop's cases use the fake store of the loop tests.</summary>
public partial class NasCycleTests
{
    private sealed class FakeNotices : INoticeStore, INoticeSender
    {
        public List<string> Claimed { get; } = [];
        public int Slept;
        public int Sends;
        public bool SenderThrows, ClaimThrows;

        public Task<bool> ClaimAsync(string kind, DateTimeOffset now, CancellationToken ct)
        {
            if (ClaimThrows) throw new InvalidOperationException("no database");
            Claimed.Add(kind);
            return Task.FromResult(true);
        }

        public Task SleptAsync(CancellationToken ct) { Slept++; return Task.CompletedTask; }
        public Task<IReadOnlyList<Guid>> AdminsAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<Guid>>([Guid.NewGuid(), Guid.NewGuid()]);

        public Task SendAsync(Guid person, Func<TextSet, NotificationDraft> draft, CancellationToken ct)
        {
            Sends++;
            if (SenderThrows) throw new InvalidOperationException("the bell is broken");
            return Task.CompletedTask;
        }
    }

    private static NasCycle Telling(FakeStore store, FakeNotices notices, FakeDsm dsm, int[] open) =>
        new(store, new NasAdapters(_ => dsm, new FakeTcp(open)), new ManualTime(T0), () => TimeZoneInfo.Utc,
            new NasNotices(notices, notices, new ManualTime(T0), NullLogger<NasNotices>.Instance));

    private static FakeDsm Connected()
    {
        var dsm = new FakeDsm();
        dsm.Override = (api, _) => api == "SYNO.Core.CurrentConnection" ? FakeDsm.Ok("{\"items\":[{\"type\":\"CIFS\",\"from\":\"192.0.2.77\",\"open_files\":1}],\"total\":1}") : null;
        return dsm;
    }

    private static SleepVerdict Held(params string[] reasons) => new(SleepAction.StayAwake, reasons[0], reasons, T0);

    [Fact]
    public void A_notice_is_told_once_in_24_hours_and_did_not_sleep_only_again_after_a_sleep()
    {
        Assert.True(NoticeRules.May(NoticeKinds.WakeFailed, new ToldState(null, false), T0));
        Assert.False(NoticeRules.May(NoticeKinds.WakeFailed, new ToldState(T0.AddHours(-23), true), T0));
        Assert.True(NoticeRules.May(NoticeKinds.WakeFailed, new ToldState(T0.AddHours(-24), false), T0));
        Assert.True(NoticeRules.May(NoticeKinds.BackupFailed, new ToldState(T0.AddDays(-2), false), T0));
        Assert.True(NoticeRules.May(NoticeKinds.StayedAwake, new ToldState(null, false), T0));
        Assert.False(NoticeRules.May(NoticeKinds.StayedAwake, new ToldState(T0.AddDays(-5), false), T0));          // never slept since
        Assert.False(NoticeRules.May(NoticeKinds.StayedAwake, new ToldState(T0.AddHours(-2), true), T0));
        Assert.True(NoticeRules.May(NoticeKinds.StayedAwake, new ToldState(T0.AddHours(-25), true), T0));
    }

    [Fact]
    public void The_run_of_twelve_hours_counts_only_connections_unreadable_facts_and_a_sick_disk()
    {
        var since = T0.AddHours(-13);
        Assert.Equal(T0, NoticeRules.StuckSince(null, Held(SleepDecision.Connections), T0));
        Assert.Equal(since, NoticeRules.StuckSince(since, Held(SleepDecision.FactsUnknown), T0));
        Assert.Equal(since, NoticeRules.StuckSince(since, Held(SleepDecision.MinAwake, SleepDecision.Degraded), T0));
        Assert.Equal(since, NoticeRules.StuckSince(since, Held(SleepDecision.Grace) with { Reasons = [] }, T0));
        foreach (var other in new[] { SleepDecision.Window, SleepDecision.Care, SleepDecision.Stay, SleepDecision.Lease, SleepDecision.Busy, SleepDecision.Paused })
            Assert.Null(NoticeRules.StuckSince(since, Held(other, SleepDecision.Connections), T0));
        Assert.Null(NoticeRules.StuckSince(since, Held(SleepDecision.MinAwake), T0));
        Assert.Null(NoticeRules.StuckSince(since, new SleepVerdict(SleepAction.Sleep, SleepDecision.Ok, [], T0), T0));
        Assert.False(NoticeRules.StuckTooLong(T0.AddHours(-12), T0));
        Assert.True(NoticeRules.StuckTooLong(T0.AddHours(-12).AddMinutes(-1), T0));
        Assert.False(NoticeRules.StuckTooLong(null, T0));
    }

    [Fact]
    public async Task After_twelve_hours_with_an_open_connection_the_administrators_are_told_and_a_failing_send_does_not_break_the_round()
    {
        var store = new FakeStore(_ => Snap() with { StuckSince = T0.AddHours(-13) });
        var notices = new FakeNotices { SenderThrows = true };
        var r = await Telling(store, notices, Connected(), [445, 5001]).RunOnceAsync(default);
        Assert.Equal(NasCycle.Stayed, r.Code);
        Assert.Equal([NoticeKinds.StayedAwake], notices.Claimed);
        Assert.Equal(2, notices.Sends);          // the second person is tried although the first failed
        Assert.Empty(store.Stuck);          // the run goes on unchanged
    }

    [Fact]
    public async Task A_run_shorter_than_twelve_hours_is_only_remembered()
    {
        var store = new FakeStore(_ => Snap());
        var notices = new FakeNotices();
        await Telling(store, notices, Connected(), [445, 5001]).RunOnceAsync(default);
        Assert.Empty(notices.Claimed);
        Assert.Equal([(DateTimeOffset?)T0], store.Stuck);
    }

    [Fact]
    public async Task A_wake_without_an_answer_is_told_and_a_broken_claim_does_not_break_the_round()
    {
        var store = new FakeStore(_ => Snap(Config(noAwake: true, wakeSentAt: T0.AddMinutes(-5))));
        var notices = new FakeNotices();
        Assert.Equal(NasCycle.Down, (await Telling(store, notices, new FakeDsm(), []).RunOnceAsync(default)).Code);
        Assert.Equal([NoticeKinds.WakeFailed], notices.Claimed);
        notices.ClaimThrows = true;
        Assert.Equal(NasCycle.Down, (await Telling(store, notices, new FakeDsm(), []).RunOnceAsync(default)).Code);
    }

    [Fact]
    public async Task A_nas_that_fell_asleep_is_noted_for_the_next_notice()
    {
        var notices = new FakeNotices();
        await Telling(new FakeStore(_ => Snap()), notices, new FakeDsm(), []).RunOnceAsync(default);          // was up, now down
        await Telling(new FakeStore(_ => Snap()), notices, new FakeDsm(), [445, 5001]).RunOnceAsync(default);          // idle: put to sleep
        Assert.Equal(2, notices.Slept);
    }
}

/// <summary>The notices on a test database: each administrator in the own language, once, and no address in a text.</summary>
public class NoticeBellTests
{
    [Fact]
    public async Task Each_administrator_is_told_once_in_the_own_language_with_no_address()
    {
        await using var k = await DoorKit.StartAsync();
        var german = await k.Kit.AddPersonAsync("Erste Person", "admin");
        var english = await k.Kit.AddPersonAsync("Second Person", "admin");
        await k.SqlAsync("insert into user_settings (user_id, key, value) values ($1, 'lang', '\"de\"'::jsonb), ($2, 'lang', '\"en\"'::jsonb)", german.Id, english.Id);
        var notices = k.Kit.App.Services.GetRequiredService<NasNotices>();
        await notices.StayedAwakeAsync([SleepDecision.Connections], 2, default);
        await notices.StayedAwakeAsync([SleepDecision.Connections], 2, default);          // the second within 24 hours says nothing
        const string body = "select body from notifications where user_id = $1 and kind = 'nas.stayed-awake'";
        Assert.Equal("Seit über 12 Stunden wach: Ein Gerät ist noch verbunden (Geräte: 2).", await k.ScalarAsync<string>(body, german.Id));
        Assert.Equal("Awake for more than 12 hours: A device is still connected (Devices: 2).", await k.ScalarAsync<string>(body, english.Id));
        Assert.Equal(2L, await k.ScalarAsync<long>("select count(*) from notifications"));
        Assert.Equal(0L, await k.ScalarAsync<long>("select count(*) from notifications where body like '%192.0.2.%' or title like '%192.0.2.%'"));

        // asleep in between, a day later: told again
        await notices.SleptAsync(default);
        k.Clock.Advance(TimeSpan.FromHours(25));
        await notices.StayedAwakeAsync([SleepDecision.Degraded], 0, default);          // the same key: the later notice replaces the earlier
        Assert.Equal("Seit über 12 Stunden wach: Ein Volume ist nicht in Ordnung.", await k.ScalarAsync<string>(body + " order by id desc limit 1", german.Id));
    }
}
