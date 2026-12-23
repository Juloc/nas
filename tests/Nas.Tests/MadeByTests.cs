using Base.Data;
using Base.Service;
using Microsoft.Extensions.DependencyInjection;
using Nas.Plan;

namespace Nas.Tests;

/// <summary>Who made and last changed a rule or a window (migration 008): the form's services and the AI's tools write both, and the two tables show them.</summary>
public class MadeByTests
{
    [Fact]
    public async Task The_form_writes_who_made_and_who_changed_a_window_and_a_rule_and_the_tables_show_them()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var admin = await kit.AddPersonAsync("Test Admin", "admin");
        var other = await kit.AddPersonAsync("Other Admin", "admin");
        var db = kit.App.Services.GetRequiredService<Npgsql.NpgsqlDataSource>();

        // the rules of before the migration have no known time and no name
        Assert.Equal("|", await db.ScalarAsync<string>("select coalesce(created_at::text, '') || '|' || created_by from rules where app = 'files'", default));

        var made = await kit.PostAsync(NasWindowFormPage.NewAddress, admin.Token, NasWindowFormPage.NewAddress, ("label", "Evening"), ("days", "1"), ("from", "18:00"), ("to", "19:00"));
        Assert.StartsWith(NasWindowsPage.Address, made.Headers.Location?.ToString());
        var id = await db.ScalarAsync<Guid>("select id from windows", default);
        Assert.Equal("Test Admin|true|", await db.ScalarAsync<string>("select created_by || '|' || (updated_at is null)::text || '|' || updated_by from windows", default));
        await kit.PostAsync($"{NasWindowsPage.Address}/{id}", other.Token, $"{NasWindowsPage.Address}/{id}", ("label", "Late"), ("days", "1"), ("from", "18:00"), ("to", "20:00"));
        Assert.Equal("Test Admin|Other Admin|true", await db.ScalarAsync<string>("select created_by || '|' || updated_by || '|' || (updated_at is not null)::text from windows", default));

        await kit.PostAsync($"{NasRulesPage.Address}/files", other.Token, $"{NasRulesPage.Address}/files", ("kind", "ask"), ("every", "0"), ("hours_from", "00:00"), ("hours_to", "00:00"), ("lease_minutes", "30"), ("lease_max", "60"));
        Assert.Equal("|Other Admin|true", await db.ScalarAsync<string>("select created_by || '|' || updated_by || '|' || (created_at is null)::text from rules where app = 'files'", default));

        var windows = await (await kit.Client.SendAsync(kit.Get(NasWindowsPage.Address, admin.Token))).Content.ReadAsStringAsync();
        Assert.Contains(" · Test Admin", System.Net.WebUtility.HtmlDecode(windows));
        Assert.Contains(" · Other Admin", System.Net.WebUtility.HtmlDecode(windows));
        var rules = await (await kit.Client.SendAsync(kit.Get(NasRulesPage.Address, admin.Token))).Content.ReadAsStringAsync();
        Assert.Contains(" · Other Admin", System.Net.WebUtility.HtmlDecode(rules));
    }

    [Fact]
    public async Task A_tool_of_the_ai_writes_the_persons_name_too()
    {
        await using var k = await DoorKit.StartAsync();
        var owner = await k.Kit.AddPersonAsync("Test Owner", "admin");
        var data = k.Kit.App.Services.GetRequiredService<Base.Data.DataSources>().Write;
        await using (var tx = await Base.Data.SqlTx.BeginAsync(data, default))
        {
            var token = (await new Base.Accounts.AccessTokenStore(data).CreateAsync(tx, owner.Id, owner.Id, "laptop", 30, false, DoorKit.T0, default))!;
            await tx.CommitAsync(default);
            k.ToolToken = token.Token;
        }
        await k.SqlAsync($"insert into freed_tools (user_id, tool, mode, freed_at) values ('{owner.Id}', 'nas_save_window', 'free', now())");
        var saved = await k.CallAsync("nas_save_window", new { label = "Evening", days = new[] { "1" }, from = "18:00", to = "19:00" });
        Assert.False(saved.Error, saved.Text);
        Assert.Equal("Test Owner", await k.ScalarAsync<string>("select created_by from windows"));
        Assert.Equal(DoorKit.T0, await k.ScalarAsync<DateTimeOffset>("select created_at from windows"));
    }
}
