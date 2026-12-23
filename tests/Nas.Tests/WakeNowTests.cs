using Base.Core;
using Base.Service;
using Microsoft.Extensions.DependencyInjection;
using Nas.Plan;
using Nas.Wake;

namespace Nas.Tests;

/// <summary>The person's own button on a test database: it wakes a sleeping NAS also with the automatics off, only extends an awake one, is for an administrator only, and its rule row stays out of sight.</summary>
public class WakeNowTests
{
    private static async Task<Result<LeaseAnswer>> PressAsync(DoorKit k, string token)
    {
        await using var scope = k.Kit.App.Services.CreateAsyncScope();
        var request = scope.ServiceProvider.GetRequiredService<RequestScope>();
        await request.ResolveCallerAsync(token, default);
        return await request.Run(k.Kit.App.Services.GetRequiredService<WakeNasNow>(), new None(), default);
    }

    [Fact]
    public async Task With_the_automatics_off_a_persons_click_wakes_and_makes_a_lease_of_30_minutes()
    {
        await using var k = await DoorKit.StartAsync();
        var admin = await k.Kit.AddPersonAsync("Test Admin", "admin");
        await k.SqlAsync("update nas set automatics = false");
        var r = await PressAsync(k, admin.Token);
        Assert.True(r.Ok);
        Assert.Equal(NasStates.Waking, r.Value.State);
        Assert.Equal(DoorKit.T0.AddMinutes(30), r.Value.Until);
        Assert.Single(k.Waker.Sent);
        var events = await k.EventsAsync();
        Assert.Contains(("lease", "nas", "Test Admin", "new"), events);
        Assert.Contains(("wake", "nas", "Test Admin", "sent:person"), events);
    }

    [Fact]
    public async Task An_awake_nas_only_gets_the_lease()
    {
        await using var k = await DoorKit.StartAsync();
        var admin = await k.Kit.AddPersonAsync("Test Admin", "admin");
        k.Tcp.Up = true;
        var r = await PressAsync(k, admin.Token);
        Assert.Equal(NasStates.Awake, r.Value.State);
        Assert.Empty(k.Waker.Sent);
        Assert.Equal(1, await k.ScalarAsync<int>("select count(*)::int from leases where app = 'nas'"));
    }

    [Fact]
    public async Task A_person_without_the_permission_is_refused_and_nothing_is_sent()
    {
        await using var k = await DoorKit.StartAsync();
        var member = await k.Kit.AddPersonAsync("Member", "member");
        Assert.Equal(ErrorKind.Forbidden, (await PressAsync(k, member.Token)).Error?.Kind);
        Assert.Empty(k.Waker.Sent);
        Assert.Equal(0, await k.ScalarAsync<int>("select count(*)::int from leases"));
    }

    [Fact]
    public async Task A_waker_that_is_not_set_up_is_said()
    {
        await using var k = await DoorKit.StartAsync();
        var admin = await k.Kit.AddPersonAsync("Test Admin", "admin");
        k.Waker.Fail = Error.Conflict("nas.no_waker", "No waker is set up.");
        Assert.Equal("nas.no_waker", (await PressAsync(k, admin.Token)).Error?.Code);
        Assert.Contains(await k.EventsAsync(), e => e is { Kind: "wake", Detail: "failed:nas.no_waker" });
    }

    [Fact]
    public async Task The_row_of_the_button_is_in_no_list_and_cannot_be_saved_deleted_or_used_by_an_app()
    {
        await using var k = await DoorKit.StartAsync();
        var admin = await k.Kit.AddPersonAsync("Test Admin", "admin");
        await using var scope = k.Kit.App.Services.CreateAsyncScope();
        var request = scope.ServiceProvider.GetRequiredService<RequestScope>();
        await request.ResolveCallerAsync(admin.Token, default);
        var s = k.Kit.App.Services;
        var access = await request.Run(s.GetRequiredService<ReadNasAccess>(), new None(), default);
        Assert.DoesNotContain(access.Value.Rules, r => r.App == OwnButton.App);
        Assert.False((await request.Run(s.GetRequiredService<SaveNasRule>(), new RuleInput("nas", true, "auto", 0, "00:00", "00:00", 30, 60), default)).Ok);
        Assert.False((await request.Run(s.GetRequiredService<SaveNasRule>(), new RuleInput("nas", false, "auto", 0, "00:00", "00:00", 30, 60), default)).Ok);
        Assert.False((await request.Run(s.GetRequiredService<DeleteNasRule>(), new NasRuleName("nas"), default)).Ok);
        Assert.Equal("own", await k.ScalarAsync<string>("select kind from rules where app = 'nas'"));

        var (key, _) = await k.ConnectAsync("nas", "nas.wake");          // a connected app that calls itself like the button
        var (status, body, _) = await k.SendAsync(HttpMethod.Post, "/leases", key, new { reason = "x", confirmed = true, person = "x" });
        Assert.Equal(System.Net.HttpStatusCode.Forbidden, status);
        Assert.Equal("wake_not_allowed", body.GetProperty("code").GetString());
    }
}
