using System.Net;
using System.Text.RegularExpressions;

namespace Nas.Tests;

/// <summary>The widget "NAS": the view as pure logic, then the pages on a test database: each state, the budget, no address, the button only while it sleeps.</summary>
public class WidgetTests
{
    private static readonly DateTimeOffset T0 = DoorKit.T0;          // a Monday noon, UTC

    private static NasConfig Config(bool awake, bool automatics = true, DateTimeOffset? wakeSentAt = null, string reasons = "") =>
        new("synology-dsm62", "192.0.2.20", "", "", [], 5001, true, true, "nas-app", true, automatics, 30, 10, 12, 180, 225, null, null,
            awake ? T0.AddHours(-2) : null, null, null, [], WakeSentAt: wakeSentAt, LastReasons: reasons, LastProbeAt: T0.AddMinutes(-1));

    private static WidgetView View(NasConfig cfg, WindowRow[]? windows = null, Lease[]? leases = null) =>
        WidgetView.Build(cfg, windows ?? [], leases ?? [], T0, TimeZoneInfo.Utc);

    [Fact]
    public void Each_state_has_its_line()
    {
        var evening = new WindowRow(Guid.NewGuid(), WindowRow.Mask(DayOfWeek.Monday), 18 * 60, 23 * 60, "Feierabend");
        var asleep = View(Config(awake: false), [evening]);
        Assert.Equal((NasStates.Asleep, (DateTimeOffset?)T0.AddHours(6)), (asleep.State, asleep.NextWindow));
        Assert.Equal(NasStates.Waking, View(Config(awake: false, wakeSentAt: T0.AddMinutes(-1))).State);
        Assert.Equal(NasStates.Unknown, View(Config(awake: true, automatics: false)).State);
        var lunch = evening with { FromMin = 11 * 60, ToMin = 13 * 60 };
        var awake = View(Config(awake: true, reasons: "window"), [lunch]);
        Assert.Equal((NasStates.Awake, (DateTimeOffset?)T0.AddHours(1), "Feierabend"), (awake.State, awake.Until, awake.Label));
        var lease = Leases.Create(new LeaseRule(120, 120), "files", "Ines", "", null, T0, Guid.NewGuid());
        Assert.Equal("nas.widget.lease", View(Config(awake: true, reasons: "window,lease"), [lunch], [lease]).LabelKey);          // the longer one says until when
        Assert.Equal(SleepDecision.Connections, View(Config(awake: true, reasons: "open_connections")).Reason);
        Assert.Equal("nas.widget.soon", View(Config(awake: true)).LabelKey);
    }

    [Theory]
    [InlineData("asleep", "Schläft", true)]
    [InlineData("waking", "Wacht auf", false)]
    [InlineData("awake", "Wach", false)]
    [InlineData("unknown", "Unbekannt", false)]
    public async Task The_widget_answers_for_each_state_within_the_budget_and_names_no_address(string state, string word, bool button)
    {
        await using var k = await DoorKit.StartAsync();
        var admin = await k.Kit.AddPersonAsync("Test Admin", "admin");
        await k.SqlAsync("insert into user_settings (user_id, key, value) values ($1, 'lang', '\"de\"'::jsonb)", admin.Id);
        await k.SqlAsync("update nas set last_probe_at = $1", T0.AddMinutes(-1));
        if (state == "waking") await k.SqlAsync("update nas set wake_sent_at = $1", T0.AddMinutes(-1));
        if (state == "awake") await k.SqlAsync("update nas set awake_since = $1, last_reasons = 'open_connections'", T0.AddHours(-1));
        if (state == "unknown") await k.SqlAsync("update nas set last_probe_at = null");

        foreach (var size in new[] { "2x2", "4x2" })          // the cells a desk asks for: the small and the wide tile
        {
            var response = await k.Kit.Client.SendAsync(k.Kit.Get("/widgets/nas?size=" + size, admin.Token));
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var html = WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync());
            Assert.Contains(word, html);
            Assert.DoesNotContain("192.0.2.", html);
            Assert.DoesNotContain("00:11:32", html);
            Assert.Equal(button && size == "4x2", html.Contains("Aufwecken"));
            Assert.True(int.Parse(Regex.Match(response.Headers.GetValues("X-Base-Counts").Single(), @"trips=(\d+)").Groups[1].Value) <= 3);
        }
        Assert.Equal(0, k.Tcp.Asks);          // nothing is probed
        Assert.Empty(k.Waker.Sent);
    }

    [Fact]
    public async Task The_button_posts_with_the_token_wakes_and_shows_the_wide_tile_again()
    {
        await using var k = await DoorKit.StartAsync();
        var admin = await k.Kit.AddPersonAsync("Test Admin", "admin");
        await k.SqlAsync("update nas set last_probe_at = $1", T0.AddMinutes(-1));
        var response = await k.Kit.PostAsync("/widgets/nas/wake", admin.Token, "/widgets/nas?size=4x2");
        Assert.Equal(HttpStatusCode.SeeOther, response.StatusCode);
        Assert.Equal("/widgets/nas?size=4x2", response.Headers.Location!.OriginalString);
        Assert.Single(k.Waker.Sent);
    }

    [Fact]
    public async Task A_person_without_the_permission_gets_no_widget_and_cannot_post()
    {
        await using var k = await DoorKit.StartAsync();
        var member = await k.Kit.AddPersonAsync("Member", "member");
        Assert.Equal(HttpStatusCode.Forbidden, (await k.Kit.Client.SendAsync(k.Kit.Get("/widgets/nas", member.Token))).StatusCode);
    }
}
