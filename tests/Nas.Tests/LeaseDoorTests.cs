using System.Net;
using System.Text.Json;
using Base.Core;
using Base.Service;
using Microsoft.Extensions.DependencyInjection;

namespace Nas.Tests;

/// <summary>
/// The door /api/nas/v1 end to end on a test database (PLAN 8): the key and its scope, the answers 202, 200, 204, 403, 404, 409, 429, the rules of each app, the wake that is sent only when the NAS is off and allowed, and a history of every outcome.
/// Needs the test database (BASE_TEST_DB); a fake waker and a fake probe stand in for the hub and the NAS, so nothing real is ever asked.
/// </summary>
public class LeaseDoorTests
{
    private static readonly string[] Both = ["nas.status", "nas.wake"];

    private static string Code(JsonElement body) => body.GetProperty("code").GetString()!;

    [Fact]
    public async Task The_door_refuses_no_key_a_wrong_key_a_key_without_the_scope_and_a_revoked_key()
    {
        await using var k = await DoorKit.StartAsync();
        var (statusOnly, _) = await k.ConnectAsync("files", "nas.status");
        var (wakeOnly, _) = await k.ConnectAsync("paper", "nas.wake");
        var (revoked, id) = await k.ConnectAsync("jularr", Both);
        await k.RevokeAsync(id);
        var (good, _) = await k.ConnectAsync("ai", Both);

        Assert.Equal(HttpStatusCode.Unauthorized, (await k.SendAsync(HttpMethod.Get, "/status", null)).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await k.SendAsync(HttpMethod.Get, "/status", "cak_not-a-real-key")).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await k.SendAsync(HttpMethod.Get, "/status", revoked)).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await k.SendAsync(HttpMethod.Get, "/status", wakeOnly)).Status);          // a key for waking cannot read the status
        Assert.Equal(HttpStatusCode.Unauthorized, (await k.SendAsync(HttpMethod.Post, "/leases", statusOnly, new { reason = "x", confirmed = true })).Status);          // nor the other way round
        Assert.Equal(HttpStatusCode.Unauthorized, (await k.SendAsync(HttpMethod.Post, "/leases", revoked, new { reason = "x", confirmed = true })).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await k.SendAsync(HttpMethod.Delete, $"/leases/{Guid.NewGuid()}", null)).Status);
        Assert.Equal(HttpStatusCode.OK, (await k.SendAsync(HttpMethod.Get, "/status", good)).Status);
        Assert.Empty(k.Waker.Sent);
        Assert.Equal(0, k.Tcp.Asks);
        // the refusal says nothing about the key
        var refused = await k.SendAsync(HttpMethod.Get, "/status", "cak_not-a-real-key");
        Assert.DoesNotContain("not-a-real-key", refused.Body.ToString());
    }

    [Fact]
    public async Task Status_answers_from_what_the_loop_stored_and_never_probes_or_wakes()
    {
        await using var k = await DoorKit.StartAsync();
        var (key, _) = await k.ConnectAsync("files", Both);
        await k.SqlAsync("update nas set shares = '{media,paperless}', last_probe_at = $1, awake_since = null", DoorKit.T0.AddMinutes(-1));
        for (var i = 0; i < 5; i++)
        {
            var (status, body, _) = await k.SendAsync(HttpMethod.Get, "/status", key);
            Assert.Equal(HttpStatusCode.OK, status);
            Assert.Equal("asleep", body.GetProperty("state").GetString());
            Assert.Equal("192.0.2.20", body.GetProperty("address").GetString());
            Assert.Equal(["media", "paperless"], body.GetProperty("shares").EnumerateArray().Select(s => s.GetProperty("name").GetString()).ToArray());
            Assert.All(body.GetProperty("shares").EnumerateArray(), s => Assert.False(s.GetProperty("ready").GetBoolean()));
            Assert.Equal(120, body.GetProperty("typicalWakeSeconds").GetInt32());
        }
        Assert.Equal(0, k.Tcp.Asks);          // not one probe
        Assert.Empty(k.Waker.Sent);           // not one wake
        Assert.DoesNotContain(await k.EventsAsync(), e => e.Kind is "wake" or "lease");

        // awake with a lease: the status says until when and why, still from memory
        await k.SqlAsync("update nas set awake_since = $1, last_reasons = 'lease,min_awake'", DoorKit.T0.AddMinutes(-10));
        var awake = (await k.SendAsync(HttpMethod.Get, "/status", key)).Body;
        Assert.Equal("awake", awake.GetProperty("state").GetString());
        Assert.Equal("lease", awake.GetProperty("reason").GetString());
        Assert.All(awake.GetProperty("shares").EnumerateArray(), s => Assert.True(s.GetProperty("ready").GetBoolean()));
        Assert.Equal(0, k.Tcp.Asks);
    }

    [Fact]
    public async Task A_status_without_a_recent_look_or_with_the_automatics_off_is_unknown_not_a_guess()
    {
        await using var k = await DoorKit.StartAsync();
        var (key, _) = await k.ConnectAsync("files", Both);
        Assert.Equal("unknown", (await k.SendAsync(HttpMethod.Get, "/status", key)).Body.GetProperty("state").GetString());          // no round yet
        await k.SqlAsync("update nas set last_probe_at = $1", DoorKit.T0.AddMinutes(-30));
        Assert.Equal("unknown", (await k.SendAsync(HttpMethod.Get, "/status", key)).Body.GetProperty("state").GetString());          // a look that is too old
        await k.SqlAsync("update nas set last_probe_at = $1, automatics = false", DoorKit.T0.AddMinutes(-1));
        Assert.Equal("unknown", (await k.SendAsync(HttpMethod.Get, "/status", key)).Body.GetProperty("state").GetString());          // the app does not look while it is paused
    }

    [Fact]
    public async Task An_ask_app_without_the_click_is_403_and_nothing_is_sent_and_with_it_the_wake_goes_out_and_the_answer_is_202()
    {
        await using var k = await DoorKit.StartAsync();
        var (key, _) = await k.ConnectAsync("files", Both);

        var refused = await k.SendAsync(HttpMethod.Post, "/leases", key, new { reason = "open folder media", minutes = 30, confirmed = false, person = "person-1" });
        Assert.Equal(HttpStatusCode.Forbidden, refused.Status);
        Assert.Equal("not_confirmed", Code(refused.Body));
        Assert.Empty(k.Waker.Sent);
        Assert.Equal(0L, await k.ScalarAsync<long>("select count(*) from leases"));
        Assert.Contains(await k.EventsAsync(), e => e is ("refused", "files", "person-1", "not_confirmed:open folder media"));

        var woken = await k.SendAsync(HttpMethod.Post, "/leases", key, new { reason = "open folder media", minutes = 30, confirmed = true, person = "person-1" });
        Assert.Equal(HttpStatusCode.Accepted, woken.Status);
        Assert.Equal("waking", woken.Body.GetProperty("state").GetString());
        Assert.Equal(120, woken.Body.GetProperty("readyInSeconds").GetInt32());
        Assert.True(Guid.TryParse(woken.Body.GetProperty("leaseId").GetString(), out _));
        var sent = Assert.Single(k.Waker.Sent);
        Assert.Equal(new WakeTarget(DoorKit.HostId, DoorKit.HostId[..^1] + "2", "nas"), sent);          // the target of the settings, never the caller's person
        Assert.True(k.Tcp.Asks > 0);          // it looked whether the NAS was off
        var events = await k.EventsAsync();
        Assert.Contains(events, e => e is ("wake", "files", "person-1", "sent:person"));
        Assert.Contains(events, e => e is ("lease", "files", "person-1", "new:open folder media"));
        Assert.NotNull(await k.ScalarAsync<DateTimeOffset?>("select wake_sent_at from nas"));          // the loop watches from here
    }

    [Fact]
    public async Task A_lease_on_a_nas_that_is_up_is_200_and_sends_nothing_and_a_second_ask_while_it_wakes_sends_no_second_packet()
    {
        await using var k = await DoorKit.StartAsync();
        var (files, _) = await k.ConnectAsync("files", Both);
        var (paper, _) = await k.ConnectAsync("paper", Both);

        k.Tcp.Up = true;
        var up = await k.SendAsync(HttpMethod.Post, "/leases", files, new { reason = "work", confirmed = true });
        Assert.Equal(HttpStatusCode.OK, up.Status);
        Assert.Equal("awake", up.Body.GetProperty("state").GetString());
        Assert.Empty(k.Waker.Sent);
        Assert.DoesNotContain(await k.EventsAsync(), e => e.Kind == "wake");          // a lease on an awake NAS is no wake and counts for no daily cap

        k.Tcp.Up = false;
        await k.SendAsync(HttpMethod.Post, "/leases", files, new { reason = "work", confirmed = true });
        Assert.Single(k.Waker.Sent);
        k.Clock.Advance(TimeSpan.FromSeconds(30));
        var joined = await k.SendAsync(HttpMethod.Post, "/leases", paper, new { reason = "document", confirmed = true });
        Assert.Equal(HttpStatusCode.Accepted, joined.Status);
        Assert.Single(k.Waker.Sent);          // the NAS is already waking: the second app waits with it
        Assert.Equal(90, joined.Body.GetProperty("readyInSeconds").GetInt32());
    }

    [Fact]
    public async Task The_ai_may_wake_without_a_click_but_a_second_wake_within_60_minutes_is_429_with_retryAfter()
    {
        await using var k = await DoorKit.StartAsync();
        var (ai, _) = await k.ConnectAsync("ai", Both);
        var first = await k.SendAsync(HttpMethod.Post, "/leases", ai, new { reason = "needs a file" });
        Assert.Equal(HttpStatusCode.Accepted, first.Status);
        Assert.Equal(10, (first.Body.GetProperty("until").GetDateTimeOffset() - DoorKit.T0).TotalMinutes);          // the AI's lease is 10 minutes

        k.Clock.Advance(TimeSpan.FromMinutes(30));
        var second = await k.SendAsync(HttpMethod.Post, "/leases", ai, new { reason = "again" });
        Assert.Equal(HttpStatusCode.TooManyRequests, second.Status);
        Assert.Equal("too_soon", Code(second.Body));
        Assert.Equal(30 * 60, second.Body.GetProperty("retryAfter").GetInt32());
        Assert.Equal("1800", second.Headers.GetValues("Retry-After").Single());
        Assert.Single(k.Waker.Sent);

        k.Clock.Advance(TimeSpan.FromMinutes(30));
        Assert.Equal(HttpStatusCode.Accepted, (await k.SendAsync(HttpMethod.Post, "/leases", ai, new { reason = "later" })).Status);
        Assert.Equal(2, k.Waker.Sent.Count);
    }

    [Fact]
    public async Task A_persons_click_passes_the_apps_hours_and_least_time_and_does_not_block_the_nightly_run()
    {
        await using var k = await DoorKit.StartAsync();
        var (docker, _) = await k.ConnectAsync("docker", Both);
        var click = new { reason = "Sicherungsziel einrichten", minutes = 15, confirmed = true, person = "person-1" };
        Assert.Equal(HttpStatusCode.Accepted, (await k.SendAsync(HttpMethod.Post, "/leases", docker, click)).Status);          // noon: outside 03:00-05:00
        k.Clock.Advance(TimeSpan.FromMinutes(10));
        Assert.Equal(HttpStatusCode.Accepted, (await k.SendAsync(HttpMethod.Post, "/leases", docker, click)).Status);          // within its 2 hours
        Assert.Equal(2, k.Waker.Sent.Count);
        Assert.Contains(await k.EventsAsync(), e => e is ("wake", "docker", "person-1", "sent:person"));

        // the night: the clicks do not count against the least time of the nightly run
        k.Clock.Advance(TimeSpan.FromHours(16.5));          // 04:40
        var night = new { reason = "Nachtsicherung", minutes = 120 };
        Assert.Equal(HttpStatusCode.Accepted, (await k.SendAsync(HttpMethod.Post, "/leases", docker, night)).Status);
        k.Clock.Advance(TimeSpan.FromMinutes(10));
        Assert.Equal("too_soon", Code((await k.SendAsync(HttpMethod.Post, "/leases", docker, night)).Body));          // its own real wake does count
    }

    [Fact]
    public async Task A_backup_by_day_gets_its_lease_when_the_nas_is_awake_anyway_and_wakes_nothing()
    {
        await using var k = await DoorKit.StartAsync();
        var (docker, _) = await k.ConnectAsync("docker", Both);
        await k.SqlAsync("update rules set hours_from = 180, hours_to = 300 where app = 'docker'");          // hours the owner set himself; the rule has none by itself
        k.Tcp.Up = true;          // noon, outside them, no person
        var asked = await k.SendAsync(HttpMethod.Post, "/leases", docker, new { reason = "Sicherung jetzt", minutes = 120 });
        Assert.True(asked.Status is HttpStatusCode.OK or HttpStatusCode.Created or HttpStatusCode.Accepted, asked.Status.ToString());
        Assert.Equal("awake", asked.Body.GetProperty("state").GetString());
        Assert.Empty(k.Waker.Sent);
        k.Tcp.Up = false;
        Assert.Equal("quiet_hours", Code((await k.SendAsync(HttpMethod.Post, "/leases", docker, new { reason = "Sicherung jetzt" })).Body));          // asleep: the hours hold for a wake nobody pressed
    }

    [Fact]
    public async Task Hours_the_owner_sets_for_the_ai_still_hold_for_a_wake()
    {
        await using var k = await DoorKit.StartAsync();
        var (ai, _) = await k.ConnectAsync("ai", Both);
        await k.SqlAsync("update rules set hours_from = 420, hours_to = 1380 where app = 'ai'");
        k.Clock.Advance(TimeSpan.FromHours(12));          // midnight
        var night = await k.SendAsync(HttpMethod.Post, "/leases", ai, new { reason = "at night" });
        Assert.Equal(HttpStatusCode.Forbidden, night.Status);
        Assert.Equal("quiet_hours", Code(night.Body));
        Assert.Empty(k.Waker.Sent);
    }

    [Fact]
    public async Task The_daily_cap_stops_a_real_wake_with_429_until_midnight_and_a_lease_on_an_awake_nas_still_passes()
    {
        await using var k = await DoorKit.StartAsync();
        await k.SqlAsync("update nas set daily_wake_cap = 2");
        var (files, _) = await k.ConnectAsync("files", Both);
        for (var i = 0; i < 2; i++)
        {
            Assert.Equal(HttpStatusCode.Accepted, (await k.SendAsync(HttpMethod.Post, "/leases", files, new { reason = "n" + i, confirmed = true })).Status);
            k.Clock.Advance(TimeSpan.FromMinutes(10));          // the watched wake is over; the NAS did not come up, so the next ask is a real wake again
        }
        var capped = await k.SendAsync(HttpMethod.Post, "/leases", files, new { reason = "third", confirmed = true });
        Assert.Equal(HttpStatusCode.TooManyRequests, capped.Status);
        Assert.Equal("daily_cap", Code(capped.Body));
        Assert.Equal((int)(DoorKit.T0.Date.AddDays(1) - DoorKit.T0.AddMinutes(20).UtcDateTime).TotalSeconds, capped.Body.GetProperty("retryAfter").GetInt32());
        Assert.Equal(2, k.Waker.Sent.Count);

        k.Tcp.Up = true;
        Assert.Equal(HttpStatusCode.OK, (await k.SendAsync(HttpMethod.Post, "/leases", files, new { reason = "awake", confirmed = true })).Status);
    }

    [Fact]
    public async Task An_unknown_app_and_a_paused_nas_are_refused_with_their_codes_and_sent_nothing()
    {
        await using var k = await DoorKit.StartAsync();
        var (stranger, _) = await k.ConnectAsync("stranger", Both);
        var (files, _) = await k.ConnectAsync("files", Both);
        var (odd, _) = await k.ConnectAsync("Not A Name!", Both);

        var unknown = await k.SendAsync(HttpMethod.Post, "/leases", stranger, new { reason = "x", confirmed = true });
        Assert.Equal(HttpStatusCode.Forbidden, unknown.Status);
        Assert.Equal("wake_not_allowed", Code(unknown.Body));
        Assert.Equal("wake_not_allowed", Code((await k.SendAsync(HttpMethod.Post, "/leases", odd, new { reason = "x", confirmed = true })).Body));

        await k.SqlAsync("update nas set automatics = false");
        var paused = await k.SendAsync(HttpMethod.Post, "/leases", files, new { reason = "x", confirmed = true });
        Assert.Equal(HttpStatusCode.Conflict, paused.Status);
        Assert.Equal("paused", Code(paused.Body));
        Assert.Empty(k.Waker.Sent);
        Assert.Equal(0L, await k.ScalarAsync<long>("select count(*) from leases"));
        var events = await k.EventsAsync();
        Assert.Contains(events, e => e is ("refused", "stranger", "", "wake_not_allowed:x"));
        Assert.Contains(events, e => e is ("refused", "files", "", "paused:x"));
    }

    [Fact]
    public async Task The_backup_and_the_ai_wake_at_any_hour_and_a_persons_click_wakes_with_the_automatics_off()
    {
        await using var k = await DoorKit.StartAsync();
        var (docker, _) = await k.ConnectAsync("docker", Both);
        var (ai, _) = await k.ConnectAsync("ai", Both);
        var (files, _) = await k.ConnectAsync("files", Both);
        Assert.Equal(HttpStatusCode.Accepted, (await k.SendAsync(HttpMethod.Post, "/leases", docker, new { reason = "Sicherung jetzt" })).Status);          // noon, nobody pressed
        k.Clock.Advance(TimeSpan.FromHours(14));          // 02:00
        Assert.Equal(HttpStatusCode.Accepted, (await k.SendAsync(HttpMethod.Post, "/leases", ai, new { reason = "at night" })).Status);
        await k.SqlAsync("update nas set automatics = false");
        k.Clock.Advance(TimeSpan.FromHours(1));
        Assert.Equal(HttpStatusCode.Accepted, (await k.SendAsync(HttpMethod.Post, "/leases", files, new { reason = "open a folder", confirmed = true, person = "person-1" })).Status);
        Assert.Equal(3, k.Waker.Sent.Count);
    }

    [Fact]
    public async Task One_app_cannot_renew_or_end_the_lease_of_another_app_and_the_owner_can_do_both()
    {
        await using var k = await DoorKit.StartAsync();
        var (files, _) = await k.ConnectAsync("files", Both);
        var (paper, _) = await k.ConnectAsync("paper", Both);
        var (twin, _) = await k.ConnectAsync("files", Both);          // another connection that calls itself the same
        k.Tcp.Up = true;
        var made = await k.SendAsync(HttpMethod.Post, "/leases", files, new { reason = "folder", minutes = 10, confirmed = true, person = "p1" });
        var id = made.Body.GetProperty("leaseId").GetString();

        foreach (var other in new[] { paper, twin })
        {
            var renew = await k.SendAsync(HttpMethod.Post, $"/leases/{id}/renew", other, new { minutes = 30 });
            Assert.Equal(HttpStatusCode.NotFound, renew.Status);
            Assert.Equal("lease_not_found", Code(renew.Body));
            Assert.Equal(HttpStatusCode.NotFound, (await k.SendAsync(HttpMethod.Delete, $"/leases/{id}", other)).Status);
        }
        Assert.Equal(1L, await k.ScalarAsync<long>("select count(*) from leases where ended_at is null"));          // still live, still ten minutes
        Assert.Equal(10, (await k.ScalarAsync<DateTimeOffset>("select until from leases") - DoorKit.T0).TotalMinutes);

        k.Clock.Advance(TimeSpan.FromMinutes(5));
        var renewed = await k.SendAsync(HttpMethod.Post, $"/leases/{id}/renew", files, new { minutes = 30 });
        Assert.Equal(HttpStatusCode.OK, renewed.Status);
        Assert.Equal(35, (renewed.Body.GetProperty("until").GetDateTimeOffset() - DoorKit.T0).TotalMinutes);
        Assert.Equal(HttpStatusCode.NoContent, (await k.SendAsync(HttpMethod.Delete, $"/leases/{id}", files)).Status);
        Assert.Equal(0L, await k.ScalarAsync<long>("select count(*) from leases where ended_at is null"));
        Assert.Equal(HttpStatusCode.NoContent, (await k.SendAsync(HttpMethod.Delete, $"/leases/{id}", files)).Status);          // ending twice is still "done"
        Assert.Equal(HttpStatusCode.NotFound, (await k.SendAsync(HttpMethod.Post, $"/leases/{id}/renew", files)).Status);          // an ended lease is not renewed: the app asks anew
        var events = await k.EventsAsync();
        Assert.Contains(events, e => e.Kind == "refused" && e.App == "paper" && e.Detail == "renew:lease_not_found");
        Assert.Contains(events, e => e is ("lease", "files", "p1", "released"));
    }

    [Fact]
    public async Task A_lease_is_never_renewed_past_the_longest_the_rule_allows()
    {
        await using var k = await DoorKit.StartAsync();
        var (paper, _) = await k.ConnectAsync("paper", Both);          // 15 minutes, at most 60
        k.Tcp.Up = true;
        var id = (await k.SendAsync(HttpMethod.Post, "/leases", paper, new { reason = "doc", confirmed = true })).Body.GetProperty("leaseId").GetString();
        JsonElement last = default;
        for (var i = 0; i < 5; i++)          // every 10 minutes, as an app that renews while the person works
        {
            k.Clock.Advance(TimeSpan.FromMinutes(10));
            last = (await k.SendAsync(HttpMethod.Post, $"/leases/{id}/renew", paper, new { minutes = 1440 })).Body;
        }
        Assert.Equal(60, (last.GetProperty("until").GetDateTimeOffset() - DoorKit.T0).TotalMinutes);
    }

    [Fact]
    public async Task A_wrong_body_is_400_and_never_a_crash()
    {
        await using var k = await DoorKit.StartAsync();
        var (files, _) = await k.ConnectAsync("files", Both);
        Assert.Equal(HttpStatusCode.BadRequest, (await k.SendAsync(HttpMethod.Post, "/leases", files, new { minutes = "soon", confirmed = true })).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await k.SendAsync(HttpMethod.Post, "/leases", files, new { reason = "x", minutes = 100000, confirmed = true })).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await k.SendAsync(HttpMethod.Post, "/leases", files, new { reason = new string('x', 201), confirmed = true })).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await k.SendAsync(HttpMethod.Post, "/leases", files, new { reason = "line\nbreak", confirmed = true })).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await k.SendAsync(HttpMethod.Post, "/leases", files, null)).Status);
        Assert.Empty(k.Waker.Sent);
    }

    [Fact]
    public async Task A_waker_that_fails_gives_a_clear_code_an_event_and_no_lease_and_the_wake_is_not_counted()
    {
        await using var k = await DoorKit.StartAsync();
        var (files, _) = await k.ConnectAsync("files", Both);
        foreach (var code in new[] { NasErrors.AgentOffline, NasErrors.AgentTimeout, NasErrors.NoAgent, NasErrors.NoWaker })
        {
            k.Waker.Fail = NasErrors.Of(code, "text of the other side that must not be copied");
            var r = await k.SendAsync(HttpMethod.Post, "/leases", files, new { reason = "folder", confirmed = true, person = "p1" });
            Assert.Equal(HttpStatusCode.ServiceUnavailable, r.Status);
            Assert.Equal(code, Code(r.Body));
            Assert.Contains(await k.EventsAsync(), e => e is ("wake", "files", "p1", var d) && d == "failed:" + code);
        }
        Assert.Equal(0L, await k.ScalarAsync<long>("select count(*) from leases"));
        Assert.Null(await k.ScalarAsync<DateTimeOffset?>("select wake_sent_at from nas"));
        Assert.DoesNotContain(await k.EventsAsync(), e => e.Kind == "wake" && e.Detail.StartsWith("sent", StringComparison.Ordinal));          // a wake that was not sent does not count
        k.Waker.Fail = null;
        Assert.Equal(HttpStatusCode.Accepted, (await k.SendAsync(HttpMethod.Post, "/leases", files, new { reason = "folder", confirmed = true })).Status);          // and the next try works
    }

    [Fact]
    public async Task Without_a_hub_connection_the_real_waker_sends_nothing_and_says_so()
    {
        await using var k = await DoorKit.StartAsync(useFakeWaker: false, more: b => b.Services.AddSingleton<IHubLinkSource>(new NoHub()));
        var (files, _) = await k.ConnectAsync("files", Both);
        var r = await k.SendAsync(HttpMethod.Post, "/leases", files, new { reason = "x", confirmed = true });
        Assert.Equal(HttpStatusCode.ServiceUnavailable, r.Status);
        Assert.Equal(NasErrors.NoWaker, Code(r.Body));
        Assert.Equal(0L, await k.ScalarAsync<long>("select count(*) from leases"));
    }

    private sealed class NoHub : IHubLinkSource
    {
        public Task<HubLink?> GetAsync(CancellationToken ct) => Task.FromResult<HubLink?>(null);
    }

    [Fact]
    public async Task No_key_and_no_text_of_the_hub_is_in_any_answer_event_or_log_line()
    {
        const string hubKey = "hub-key-throwaway-0123456789abcdef", leak = "SECRET-TEXT-OF-THE-HUB";
        var hub = new FakeHub((_, _) => (HttpStatusCode.Conflict, "{\"error\":{\"code\":\"agent_offline\",\"message\":\"" + leak + " " + hubKey + "\"}}"));
        await using var k = await DoorKit.StartAsync(useFakeWaker: false, more: b =>
        {
            b.Services.AddSingleton<IHubLinkSource>(new FixedHub(new HubLink("https://hub.example.com", hubKey, ["agent"])));
            b.Services.AddSingleton(new JulosHttp(new HttpClient(hub)));
        });
        var (files, _) = await k.ConnectAsync("files", Both);
        var answers = new List<string>();
        var r = await k.SendAsync(HttpMethod.Post, "/leases", files, new { reason = "folder", confirmed = true, person = "p1" });
        answers.Add(r.Body.ToString());
        answers.Add((await k.SendAsync(HttpMethod.Get, "/status", files)).Body.ToString());
        Assert.Equal(HttpStatusCode.ServiceUnavailable, r.Status);
        Assert.Equal(NasErrors.AgentOffline, Code(r.Body));
        Assert.Single(hub.Requests);          // the real waker really asked the hub once

        var everything = string.Join('|', answers) + string.Join('|', (await k.EventsAsync()).Select(e => $"{e.Kind}/{e.App}/{e.Person}/{e.Detail}")) + string.Join('|', k.Logs.Lines);
        foreach (var secret in new[] { hubKey, files, leak }) Assert.DoesNotContain(secret, everything);
        Assert.DoesNotContain(FakeDsm.Password, everything);
    }

    [Fact]
    public async Task The_wake_goes_through_the_hub_with_the_key_the_person_and_the_target_and_a_good_answer_makes_a_lease()
    {
        const string hubKey = "hub-key-throwaway-0123456789abcdef";
        var hub = new FakeHub((_, _) => (HttpStatusCode.OK, "{\"status\":200,\"body\":{\"sent\":true,\"target\":\"nas\"}}"));
        await using var k = await DoorKit.StartAsync(useFakeWaker: false, more: b =>
        {
            b.Services.AddSingleton<IHubLinkSource>(new FixedHub(new HubLink("https://hub.example.com", hubKey, ["agent"])));
            b.Services.AddSingleton(new JulosHttp(new HttpClient(hub)));
        });
        var (files, _) = await k.ConnectAsync("files", Both);
        var r = await k.SendAsync(HttpMethod.Post, "/leases", files, new { reason = "folder", confirmed = true });
        Assert.Equal(HttpStatusCode.Accepted, r.Status);
        var asked = Assert.Single(hub.Requests);
        Assert.Equal($"https://hub.example.com/api/agent/v1/hosts/{DoorKit.HostId}/request", asked.Url);
        Assert.Equal("Bearer " + hubKey, asked.Authorization);
        Assert.Equal(DoorKit.HostId[..^1] + "2", asked.Person);
        Assert.Equal("{\"method\":\"POST\",\"path\":\"/v1/host/wol\",\"body\":{\"target\":\"nas\"},\"timeout\":10}", asked.Body);
    }

    [Fact]
    public async Task The_tool_door_wake_is_refused_without_approval_and_runs_once_the_owner_freed_it_as_the_app_ai()
    {
        await using var k = await DoorKit.StartAsync();
        var owner = await k.Kit.AddPersonAsync("Test Owner", "admin");
        var data = k.Kit.App.Services.GetRequiredService<Base.Data.DataSources>().Write;
        await using (var tx = await Base.Data.SqlTx.BeginAsync(data, default))
        {
            var made = (await new Base.Accounts.AccessTokenStore(data).CreateAsync(tx, owner.Id, owner.Id, "laptop", 30, false, DoorKit.T0, default))!;
            await tx.CommitAsync(default);
            k.ToolToken = made.Token;
        }
        var tools = await k.ToolsAsync(all: true);
        Assert.Contains("nas_status", tools.Keys);
        Assert.Contains("nas_wake", tools.Keys);
        Assert.Contains("nas_release", tools.Keys);
        Assert.True(tools["nas_status"].GetProperty("annotations").GetProperty("readOnlyHint").GetBoolean());

        // the read runs; the write asks first and does nothing
        Assert.False((await k.CallAsync("nas_status")).Error);
        var asked = await k.CallAsync("nas_wake", new { reason = "needs a file" });
        Assert.True(asked.Error);
        Assert.Contains("approval_needed", asked.Text);
        Assert.Empty(k.Waker.Sent);
        Assert.Equal(0L, await k.ScalarAsync<long>("select count(*) from leases"));

        // freed: it runs under the rule of the app "ai": a 10 minute lease, once in 60 minutes
        await k.SqlAsync($"insert into freed_tools (user_id, tool, mode, freed_at) values ('{owner.Id}', 'nas_wake', 'free', now())");
        var done = await k.CallAsync("nas_wake", new { reason = "needs a file" });
        Assert.False(done.Error, done.Text);
        var answer = JsonDocument.Parse(done.Text).RootElement;
        Assert.Equal("waking", answer.GetProperty("state").GetString());
        Assert.Single(k.Waker.Sent);
        Assert.Equal("ai", await k.ScalarAsync<string>("select app from leases"));
        Assert.Equal("Test Owner", await k.ScalarAsync<string>("select person from leases"));
        Assert.Equal(10, (await k.ScalarAsync<DateTimeOffset>("select until from leases") - DoorKit.T0).TotalMinutes);

        // the app's own rate still holds for a freed tool
        k.Clock.Advance(TimeSpan.FromMinutes(5));
        var again = await k.CallAsync("nas_wake", new { reason = "again" });
        Assert.True(again.Error);
        Assert.Contains("too_soon", again.Text);
        Assert.Single(k.Waker.Sent);

        // an awake NAS gives the lease at once, for the minutes asked, two hours at most
        k.Tcp.Up = true;
        k.Clock.Advance(TimeSpan.FromMinutes(5));          // the first wake is no longer under way
        var hold = await k.CallAsync("nas_wake", new { reason = "a long read", minutes = 600 });
        Assert.False(hold.Error, hold.Text);
        Assert.Equal(k.Clock.GetUtcNow().AddMinutes(120), await k.ScalarAsync<DateTimeOffset>("select max(until) from leases"));
        Assert.Single(k.Waker.Sent);

        // the undo is the release; it ends only the AI's own lease, and twice is an error, never "ok" for nothing
        var id = answer.GetProperty("id").GetString();
        await k.SqlAsync($"insert into freed_tools (user_id, tool, mode, freed_at) values ('{owner.Id}', 'nas_release', 'free', now())");
        Assert.False((await k.CallAsync("nas_release", new { id })).Error);
        var twice = await k.CallAsync("nas_release", new { id });
        Assert.True(twice.Error);
        Assert.Contains("lease.unchanged", twice.Text);
        var foreign = await k.CallAsync("nas_release", new { id = Guid.NewGuid() });
        Assert.True(foreign.Error);
        Assert.Contains("lease_not_found", foreign.Text);
    }
}

/// <summary>A hub that answers from a function and remembers what it was asked (the address, the key header, the person header, the body).</summary>
internal sealed class FakeHub(Func<string, string, (HttpStatusCode Status, string Body)> answer) : HttpMessageHandler
{
    public List<(string Url, string? Authorization, string? Person, string Body)> Requests { get; } = [];

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct);
        Requests.Add((request.RequestUri!.ToString(), request.Headers.Authorization?.ToString(), request.Headers.TryGetValues("X-JulOS-Person", out var p) ? p.Single() : null, body));
        var (status, text) = answer(request.RequestUri.ToString(), body);
        return new HttpResponseMessage(status) { Content = new StringContent(text, System.Text.Encoding.UTF8, "application/json") };
    }
}

internal sealed class FixedHub(HubLink? link) : IHubLinkSource
{
    public Task<HubLink?> GetAsync(CancellationToken ct) => Task.FromResult(link);
}
