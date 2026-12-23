using Base.Data;
using Base.Core;
using Base.Service;
using Microsoft.Extensions.DependencyInjection;
using Nas.Plan;

namespace Nas.Tests;

/// <summary>The checks of the areas "Zeitfenster" and "Weckregeln" (pure) and their protection: every new service refuses a person without the settings permission, and ending a lease writes who ended it.</summary>
public class PlanTests
{
    private static readonly string[] Mon = ["1"];

    [Fact]
    public void A_window_needs_a_label_a_day_and_a_start_that_differs_from_the_end()
    {
        Assert.True(NasInput.CleanWindow("Evening", Mon, "18:00", "23:00").Check.Ok);
        Assert.True(NasInput.CleanWindow("Night", Mon, "22:00", "02:00").Check.Ok);          // over midnight
        Assert.Equal("invalid", NasInput.CleanWindow("Evening", Mon, "18:00", "18:00").Check.Error!.Fields!["to"]);
        Assert.Equal("required", NasInput.CleanWindow("Evening", [], "18:00", "23:00").Check.Error!.Fields!["days"]);
        Assert.Equal("invalid", NasInput.CleanWindow("Evening", ["8"], "18:00", "23:00").Check.Error!.Fields!["days"]);
        Assert.Equal("required", NasInput.CleanWindow("  ", Mon, "18:00", "23:00").Check.Error!.Fields!["label"]);
        Assert.Equal("too_long", NasInput.CleanWindow(new string('a', 41), Mon, "18:00", "23:00").Check.Error!.Fields!["label"]);
        Assert.True(NasInput.CleanWindow(new string('a', 40), Mon, "18:00", "23:00").Check.Ok);
        Assert.Equal("invalid", NasInput.CleanWindow("Evening", Mon, "25:00", "23:00").Check.Error!.Fields!["from"]);
        var all = NasInput.CleanWindow("Week", ["1", "2", "3", "4", "5", "6", "7"], "08:00", "09:30");
        Assert.Equal(127, all.Value.Days);
        Assert.Equal(570, all.Value.ToMin);
        Assert.Equal(12, NasInput.MaxWindows);
    }

    [Fact]
    public void The_care_window_must_start_and_end_at_different_times()
    {
        Assert.True(NasInput.CleanCare("03:00", "03:45").Check.Ok);
        Assert.Equal("invalid", NasInput.CleanCare("03:00", "03:00").Check.Error!.Fields!["care_to"]);
        Assert.Equal("required", NasInput.CleanCare("", "03:00").Check.Error!.Fields!["care_from"]);
    }

    [Theory]
    [InlineData("files", true)]
    [InlineData("paper-scan", true)]
    [InlineData("Files", false)]
    [InlineData("-files", false)]
    [InlineData("files-", false)]
    [InlineData("a--b", false)]
    [InlineData("", false)]
    [InlineData("abcdefghijklmnopqrstuvwxyzabcdef", false)]          // 32 characters: the database holds 31
    public void The_name_of_a_new_app_is_kebab_case(string app, bool ok) =>
        Assert.Equal(ok, NasInput.CleanRule(app, "ask", 0, "00:00", "00:00", 30, 60, isNew: true).Check.Ok);

    [Fact]
    public void A_rule_keeps_its_minutes_in_range_and_its_maximum_not_below_the_lease()
    {
        Assert.True(NasInput.CleanRule(null, "auto", 60, "07:00", "23:00", 10, 15, isNew: false).Check.Ok);
        Assert.Equal("invalid", NasInput.CleanRule(null, "sometimes", 0, "00:00", "00:00", 10, 15, false).Check.Error!.Fields!["kind"]);
        Assert.Equal("out_of_range", NasInput.CleanRule(null, "ask", 1441, "00:00", "00:00", 10, 15, false).Check.Error!.Fields!["every"]);
        Assert.Equal("out_of_range", NasInput.CleanRule(null, "ask", 0, "00:00", "00:00", 0, 15, false).Check.Error!.Fields!["lease_minutes"]);
        Assert.Equal("out_of_range", NasInput.CleanRule(null, "ask", 0, "00:00", "00:00", 30, 15, false).Check.Error!.Fields!["lease_max"]);
        Assert.Equal("required", NasInput.CleanRule(null, "ask", null, "00:00", "00:00", 30, 60, false).Check.Error!.Fields!["every"]);
    }

    [Fact]
    public void A_time_field_reads_hours_and_minutes_only()
    {
        Assert.Equal(450, NasInput.ParseTime("07:30"));
        Assert.Null(NasInput.ParseTime("7:30"));
        Assert.Null(NasInput.ParseTime("24:00"));
        Assert.Null(NasInput.ParseTime("12:60"));
        Assert.Equal("07:30", NasInput.FormatTime(450));
    }

    private static async Task<(Result<TOut> Result, string Permission)> RunAs<TIn, TOut>(AppKit kit, string token, Service<TIn, TOut> service, TIn input)
    {
        await using var scope = kit.App.Services.CreateAsyncScope();
        var request = scope.ServiceProvider.GetRequiredService<RequestScope>();
        await request.ResolveCallerAsync(token, default);
        return (await request.Run(service, input, default), service.Info.Permission);
    }

    [Fact]
    public async Task A_person_without_the_settings_permission_is_refused_by_every_new_service()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var member = await kit.AddPersonAsync("Member", "member");
        var s = kit.App.Services;
        var id = Guid.NewGuid();
        var refused = new List<Error?>
        {
            (await RunAs(kit, member.Token, s.GetRequiredService<ReadNasPlan>(), default(None))).Result.Error,
            (await RunAs(kit, member.Token, s.GetRequiredService<ReadNasWindow>(), id)).Result.Error,
            (await RunAs(kit, member.Token, s.GetRequiredService<SaveNasWindow>(), new WindowInput(null, "x", Mon, "18:00", "19:00"))).Result.Error,
            (await RunAs(kit, member.Token, s.GetRequiredService<DeleteNasWindow>(), id)).Result.Error,
            (await RunAs(kit, member.Token, s.GetRequiredService<SaveNasCare>(), new CareInput("03:00", "04:00"))).Result.Error,
            (await RunAs(kit, member.Token, s.GetRequiredService<StayNasAwake>(), "23:59")).Result.Error,
            (await RunAs(kit, member.Token, s.GetRequiredService<SkipNasEvening>(), true)).Result.Error,
            (await RunAs(kit, member.Token, s.GetRequiredService<ReadNasAccess>(), default(None))).Result.Error,
            (await RunAs(kit, member.Token, s.GetRequiredService<ReadNasRule>(), "files")).Result.Error,
            (await RunAs(kit, member.Token, s.GetRequiredService<SaveNasRule>(), new RuleInput("files", false, "ask", 0, "00:00", "00:00", 30, 60))).Result.Error,
            (await RunAs(kit, member.Token, s.GetRequiredService<DeleteNasRule>(), new NasRuleName("files"))).Result.Error,
            (await RunAs(kit, member.Token, s.GetRequiredService<EndNasLeaseFromSettings>(), id)).Result.Error,
            (await RunAs(kit, member.Token, s.GetRequiredService<ReadNasHistory>(), new HistoryQuery(null))).Result.Error,
        };
        Assert.All(refused, e => Assert.Equal(ErrorKind.Forbidden, e?.Kind));
    }

    [Fact]
    public async Task The_devices_that_keep_the_nas_awake_are_read_back_as_they_were_kept()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var admin = await kit.AddPersonAsync("Test Admin", "admin");
        var read = kit.App.Services.GetRequiredService<ReadNasAccess>();
        Assert.Empty((await RunAs(kit, admin.Token, read, default(None))).Result.Value.AwakeBy);
        ConnectionFact[] devices = [new("CIFS", "192.0.2.77", true), new("NFS", "192.0.2.78", null)];
        var now = kit.App.Services.GetRequiredService<TimeProvider>().GetUtcNow();
        await kit.App.Services.GetRequiredService<ICycleStore>().SaveStateAsync(now, now, now, null, "open_connections", devices, default);
        Assert.Equal(devices, (await RunAs(kit, admin.Token, read, default(None))).Result.Value.AwakeBy);
    }

    [Fact]
    public async Task Ending_a_lease_from_the_settings_ends_it_and_writes_who_did_it()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var admin = await kit.AddPersonAsync("Test Admin", "admin");
        var member = await kit.AddPersonAsync("Member", "member");
        var db = kit.App.Services.GetRequiredService<Npgsql.NpgsqlDataSource>();
        var id = Guid.CreateVersion7();
        var now = kit.App.Services.GetRequiredService<TimeProvider>().GetUtcNow();
        await using (var cmd = db.CreateCommand("insert into leases (id, app, person, reason, started_at, until) values ($1, 'files', 'Ines', 'x', $2, $3)"))
        {
            cmd.Parameters.AddWithValue(id); cmd.Parameters.AddWithValue(now.AddMinutes(-5)); cmd.Parameters.AddWithValue(now.AddMinutes(30));
            await cmd.ExecuteNonQueryAsync();
        }
        var end = kit.App.Services.GetRequiredService<EndNasLeaseFromSettings>();
        Assert.Equal(ErrorKind.Forbidden, (await RunAs(kit, member.Token, end, id)).Result.Error?.Kind);
        Assert.Equal(1, await db.ScalarAsync<int>("select count(*)::int from leases where id = '" + id + "' and ended_at is null", default));          // the refusal changed nothing
        Assert.True((await RunAs(kit, admin.Token, end, id)).Result.Ok);
        Assert.Equal("released", await db.ScalarAsync<string>("select end_reason from leases where id = '" + id + "'", default));
        Assert.Equal("Test Admin|files|ended", await db.ScalarAsync<string>("select person || '|' || app || '|' || detail from events where kind = 'lease' order by id desc limit 1", default));
        Assert.Equal(ErrorKind.Conflict, (await RunAs(kit, admin.Token, end, id)).Result.Error?.Kind);          // already ended
    }

    [Fact]
    public async Task The_rules_page_ends_a_lease_with_one_post_and_a_lease_that_is_gone_just_leads_back()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var admin = await kit.AddPersonAsync("Test Admin", "admin");
        var db = kit.App.Services.GetRequiredService<Npgsql.NpgsqlDataSource>();
        var id = Guid.CreateVersion7();
        var now = kit.App.Services.GetRequiredService<TimeProvider>().GetUtcNow();
        await using (var cmd = db.CreateCommand("insert into leases (id, app, person, reason, started_at, until) values ($1, 'files', 'Ines', 'x', $2, $3)"))
        {
            cmd.Parameters.AddWithValue(id); cmd.Parameters.AddWithValue(now.AddMinutes(-5)); cmd.Parameters.AddWithValue(now.AddMinutes(30));
            await cmd.ExecuteNonQueryAsync();
        }
        var action = $"{NasRulesPage.Address}?lease={id}";
        var html = await (await kit.Client.SendAsync(kit.Get(NasRulesPage.Address, admin.Token))).Content.ReadAsStringAsync();
        Assert.Contains($"action=\"{action}\"", html);          // the row's own form, no script and no question in between

        var done = await kit.PostAsync(action, admin.Token, NasRulesPage.Address, ("do", "end"));
        Assert.StartsWith(NasRulesPage.Address, done.Headers.Location?.ToString());
        Assert.Equal("released", await db.ScalarAsync<string>("select end_reason from leases where id = '" + id + "'", default));

        // the lease is over now (the rules page has no lease row left, so the token comes from another form): the same post leads back and says nothing
        var again = await kit.PostAsync(action, admin.Token, NasWindowsPage.Address, ("do", "end"));
        Assert.StartsWith(NasRulesPage.Address, again.Headers.Location?.ToString());
        Assert.Equal(1, await db.ScalarAsync<int>("select count(*)::int from events where kind = 'lease' and detail = 'ended'", default));
    }

    private static async Task LeaseAsync(Npgsql.NpgsqlDataSource db, string app, DateTimeOffset until)
    {
        await using var cmd = db.CreateCommand("insert into leases (id, app, person, reason, started_at, until) values ($1, $2, 'Ines', 'x', $3, $4)");
        cmd.Parameters.AddWithValue(Guid.CreateVersion7()); cmd.Parameters.AddWithValue(app); cmd.Parameters.AddWithValue(until.AddMinutes(-30)); cmd.Parameters.AddWithValue(until);
        await cmd.ExecuteNonQueryAsync();
    }

    [Fact]
    public async Task A_rule_is_deleted_at_its_page_with_its_ended_leases_and_not_while_a_lease_is_live()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var admin = await kit.AddPersonAsync("Test Admin", "admin");
        var db = kit.App.Services.GetRequiredService<Npgsql.NpgsqlDataSource>();
        var now = kit.App.Services.GetRequiredService<TimeProvider>().GetUtcNow();
        await LeaseAsync(db, "files", now.AddMinutes(-60));          // over
        await LeaseAsync(db, "files", now.AddMinutes(30));          // live
        var page = $"{NasRulesPage.Address}/files/delete";

        var refused = await kit.PostAsync(page, admin.Token, page);
        Assert.Null(refused.Headers.Location);          // the question again, with the reason
        Assert.Equal(1, await db.ScalarAsync<int>("select count(*)::int from rules where app = 'files'", default));
        Assert.Equal(2, await db.ScalarAsync<int>("select count(*)::int from leases where app = 'files'", default));

        await db.ExecAsync("update leases set ended_at = now(), end_reason = 'released' where app = 'files' and ended_at is null", default);
        var done = await kit.PostAsync(page, admin.Token, page);
        Assert.StartsWith(NasRulesPage.Address, done.Headers.Location?.ToString());
        Assert.Equal(0, await db.ScalarAsync<int>("select count(*)::int from rules where app = 'files'", default));
        Assert.Equal(0, await db.ScalarAsync<int>("select count(*)::int from leases where app = 'files'", default));
        Assert.Equal("Test Admin|files|rule_deleted", await db.ScalarAsync<string>("select person || '|' || app || '|' || detail from events where kind = 'settings' order by id desc limit 1", default));
    }

    [Fact]
    public async Task A_rule_deleted_by_the_tool_is_put_back()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var admin = await kit.AddPersonAsync("Test Admin", "admin");
        var db = kit.App.Services.GetRequiredService<Npgsql.NpgsqlDataSource>();
        const string rule = "select kind || '|' || wake_every_min || '|' || hours_from || '|' || hours_to || '|' || lease_minutes || '|' || lease_max from rules where app = 'ai'";
        var before = await db.ScalarAsync<string>(rule, default);
        var row = new RuleRow("ai", "auto", 60, 420, 1380, 10, 15);
        var delete = kit.App.Services.GetRequiredService<NasDeleteRule>();
        Assert.True((await RunAs(kit, admin.Token, delete, new NasRuleName("ai"))).Result.Ok);
        Assert.Equal(0, await db.ScalarAsync<int>("select count(*)::int from rules where app = 'ai'", default));
        Assert.Equal("nas.rule_unknown", (await RunAs(kit, admin.Token, delete, new NasRuleName("ai"))).Result.Error?.Code);

        var restore = kit.App.Services.GetRequiredService<RestoreNasRule>();
        var archived = new AiArchived(AiRecords.RuleEntity, "ai", AiRecords.Rule(row).ToJsonString());
        Assert.True((await RunAs(kit, admin.Token, restore, archived)).Result.Ok);
        Assert.Equal(before, await db.ScalarAsync<string>(rule, default));
        Assert.Equal("nas.rule_exists", (await RunAs(kit, admin.Token, restore, archived)).Result.Error?.Code);
    }

    [Fact]
    public async Task The_plan_holds_at_most_twelve_windows()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var admin = await kit.AddPersonAsync("Test Admin", "admin");
        var save = kit.App.Services.GetRequiredService<SaveNasWindow>();
        for (var i = 0; i < NasInput.MaxWindows; i++) Assert.True((await RunAs(kit, admin.Token, save, new WindowInput(null, "W" + i, Mon, "18:00", "19:00"))).Result.Ok);
        Assert.Equal("nas.too_many_windows", (await RunAs(kit, admin.Token, save, new WindowInput(null, "one more", Mon, "18:00", "19:00"))).Result.Error?.Code);
    }

    [Fact]
    public async Task The_history_pages_newest_first_and_the_next_page_holds_the_older_rows()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var admin = await kit.AddPersonAsync("Test Admin", "admin");
        var db = kit.App.Services.GetRequiredService<Npgsql.NpgsqlDataSource>();
        await db.ExecAsync("insert into events (at, kind, app, person, detail) select now() - (31 - g) * interval '1 hour', 'wake', 'files', 'Ines', 'row ' || g from generate_series(1, 30) g order by g", default);
        var read = kit.App.Services.GetRequiredService<ReadNasHistory>();
        var first = (await RunAs(kit, admin.Token, read, new HistoryQuery(null, 10))).Result.Value;
        Assert.Equal(10, first.Items.Count);
        Assert.Equal("row 30", first.Items[0].Detail);
        Assert.True(first.Items.Zip(first.Items.Skip(1)).All(p => p.First.Id > p.Second.Id && p.First.At > p.Second.At));
        var second = (await RunAs(kit, admin.Token, read, new HistoryQuery(first.Next, 10))).Result.Value;
        Assert.Equal("row 20", second.Items[0].Detail);
        Assert.All(second.Items, e => Assert.True(e.Id < first.Items.Min(f => f.Id)));
    }
}
