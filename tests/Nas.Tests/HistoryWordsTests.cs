using System.Net;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Nas.Tests;

/// <summary>The page "Verlauf" says every code the app writes in words, and a caller's own words stay as they were written (as text, SEC-05).</summary>
public class HistoryWordsTests
{
    [Fact]
    public async Task Every_code_of_the_history_is_shown_in_words_and_a_callers_words_stay_as_they_are()
    {
        // every detail the app's own code writes (AddEventAsync), with one example of what may stand behind it
        string[] codes =
        [
            "timeout", "up:34", "seen_up", "sent", "sent:person", "failed:nas.no_agent", "nas.unreachable", "ok", "expired", "renew", "released", "ended", "place", "account", "account_password", "certificate", "certificate",
            "automatics_on", "automatics_off", "rule", "rule_deleted", "window", "window_deleted", "care", "stay", "stay_cleared", "skip", "skip_cleared", "made", "renewed", "wol_target:set", "wol_target:fixed",
            "wol_target:nas.agent_too_old", "sleep_failed:nas.denied", "renew:lease_not_found", "release:lease_not_found", "quiet_hours:Nachtsicherung", "backup:nas.unknown_answer@share.create#3301",
            .. new[] { "paused", "window", "care", "stay", "lease", "min_awake", "awake_unknown", "facts_unknown", "no_volumes", "degraded", "busy", "open_connections", "grace", "not_reachable" }.Select(c => "sleep_recheck:" + c),
        ];
        await using var kit = await AppKit.StartAsync(background: false);
        var admin = await kit.AddPersonAsync("Test Admin", "admin");
        await using var db = kit.App.Services.GetRequiredService<NpgsqlDataSource>().CreateCommand("insert into events (at, kind, app, person, detail) select now(), 'settings', '', '', d from unnest($1::text[]) d");
        db.Parameters.AddWithValue(codes.Append("new:window <b>").ToArray());
        await db.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);

        var subs = new List<string>();
        for (var url = NasHistoryPage.Address; url.Length > 0;)
        {
            var response = await kit.Client.SendAsync(kit.Get(url, admin.Token), TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var html = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
            Assert.DoesNotContain("window <b>", html);
            subs.AddRange(Regex.Matches(html, @"\d\d:\d\d(?:</time>)? · ([^<]+)").Select(m => WebUtility.HtmlDecode(m.Groups[1].Value)));
            var next = Regex.Match(html, @"href=""([^""]*after=\d+)""");
            url = next.Success ? WebUtility.HtmlDecode(next.Groups[1].Value) : "";
        }
        Assert.Equal(codes.Length + 1, subs.Count);
        Assert.Contains(subs, s => s.EndsWith(" · window <b>", StringComparison.Ordinal));          // not "window saved"
        Assert.Contains(subs, s => s.EndsWith(" · Nachtsicherung", StringComparison.Ordinal));
        Assert.Contains(subs, s => s.EndsWith("(share.create#3301)", StringComparison.Ordinal));
        Assert.All(subs, s => Assert.DoesNotMatch(@"[a-z]_[a-z]|^[a-z.]+(:|$)", s));
    }
}
