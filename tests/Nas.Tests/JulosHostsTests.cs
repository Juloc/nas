using System.Net;
using System.Text.RegularExpressions;
using Base.Data;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Nas.Tests;

/// <summary>The JulOS machine of the area "NAS": the hub's list (JulOS docs/HOSTS-DOOR.md), the choice on the page and what a save accepts. No hub is needed.</summary>
public class JulosHostsTests
{
    private const string Key = "hub-key-throwaway-0123456789abcdef", Sub = "sub-throwaway-test-person";
    private const string Server = "00000000-0000-7000-8000-0000000000b1", Spare = "00000000-0000-7000-8000-0000000000b3", Old = "00000000-0000-7000-8000-0000000000b9";

    private const string Answer = "{\"hosts\":[{\"id\":\"" + Server + "\",\"name\":\"Server\",\"hostname\":\"server.example.com\",\"os\":\"Debian 13\",\"agent\":{\"online\":true}}," +
        "{\"id\":\"" + Spare + "\",\"name\":\"Spare\",\"hostname\":null,\"os\":null,\"agent\":null}]}";

    private static JulosHosts Make(FakeHub hub, params string[] scopes) => new(new FixedHub(new HubLink("https://hub.example.com", Key, scopes)), new JulosHttp(new HttpClient(hub)));

    private static FakeHub Hub(HttpStatusCode status, string body) => new((_, _) => (status, body));

    [Fact]
    public async Task The_list_is_read_for_the_person_and_a_machine_without_an_agent_is_marked()
    {
        var hub = Hub(HttpStatusCode.OK, Answer);
        var list = await Make(hub, "agent", "hosts").ReadAsync(Sub, default);
        Assert.Equal(MachineState.Listed, list.State);
        Assert.Equal([new JulosMachine(Server, "Server", true), new JulosMachine(Spare, "Spare", false)], list.Machines);
        var asked = Assert.Single(hub.Requests);
        Assert.Equal(("https://hub.example.com/api/hosts/v1", "Bearer " + Key, Sub), (asked.Url, asked.Authorization, asked.Person));
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, "")]
    [InlineData(HttpStatusCode.NotFound, "{\"error\":{\"code\":\"unknown_person\"}}")]
    [InlineData(HttpStatusCode.OK, "<html>")]
    [InlineData(HttpStatusCode.OK, "{\"hosts\":7}")]
    [InlineData(HttpStatusCode.OK, "[]")]
    public async Task A_refusal_or_an_answer_of_another_shape_is_not_readable(HttpStatusCode status, string body) =>
        Assert.Equal(MachineState.Unreadable, (await Make(Hub(status, body), "hosts").ReadAsync(Sub, default)).State);

    [Fact]
    public async Task A_too_large_answer_is_not_readable_and_without_the_right_nothing_is_asked()
    {
        Assert.Equal(MachineState.Unreadable, (await Make(Hub(HttpStatusCode.OK, "{\"hosts\":[],\"x\":\"" + new string('x', 70_000) + "\"}"), "hosts").ReadAsync(Sub, default)).State);
        var hub = Hub(HttpStatusCode.OK, Answer);
        Assert.Equal(MachineState.NoRight, (await Make(hub, "agent").ReadAsync(Sub, default)).State);
        Assert.Empty(hub.Requests);
    }

    private static async Task<(AppKit Kit, NpgsqlDataSource Db, string Token)> StartAsync(FakeHub hub, params string[] scopes)
    {
        var kit = await AppKit.StartAsync(background: false, configure: b =>
        {
            b.Services.AddSingleton<IHubLinkSource>(new FixedHub(new HubLink("https://hub.example.com", Key, scopes)));
            b.Services.AddSingleton(new JulosHttp(new HttpClient(hub)));
        });
        var admin = await kit.AddPersonAsync("Test Admin", "admin");
        var db = kit.App.Services.GetRequiredService<NpgsqlDataSource>();
        await using var sub = db.CreateCommand($"update users set hub_sub = '{Sub}' where id = '{admin.Id}'");
        await sub.ExecuteNonQueryAsync();
        return (kit, db, admin.Token);
    }

    private static async Task RunSqlAsync(NpgsqlDataSource db, string sql)
    {
        await using var cmd = db.CreateCommand(sql);
        await cmd.ExecuteNonQueryAsync();
    }

    private static Task<HttpResponseMessage> SaveAsync(AppKit kit, string token, string host) =>
        kit.PostAsync(NasPlacePage.Address, token, NasPlacePage.Address, ("address", "192.0.2.20"), ("dsm_port", "5001"), ("dsm_https", "1"), ("julos_host", host));

    private const string Stored = "select julos_host || '|' || julos_person || '|' || wol_target from nas";

    [Fact]
    public async Task A_new_machine_must_be_in_the_list_and_an_unchanged_one_keeps_its_person()
    {
        var (kit, db, token) = await StartAsync(Hub(HttpStatusCode.OK, Answer), "hosts");
        await using var _ = kit;
        await RunSqlAsync(db, $"update nas set julos_host = '{Old}', julos_person = 'someone-else', wol_target = 'cellar'");

        // the saved machine is not in the list: it stays a choice, and saving it again keeps the person and the target
        var html = await (await kit.Client.SendAsync(kit.Get(NasPlacePage.Address, token))).Content.ReadAsStringAsync();
        Assert.Contains($"value=\"{Old}\"", html);
        Assert.Contains($"value=\"{Server}\"", html);
        Assert.DoesNotContain(Spare, html);          // no agent, no choice
        Assert.DoesNotContain(Key, html);
        Assert.DoesNotContain(Sub, html);
        Assert.DoesNotContain("someone-else", html);
        await SaveAsync(kit, token, Old);
        Assert.Equal($"{Old}|someone-else|cellar", await db.ScalarAsync<string>(Stored, default));

        // a machine that is not in the list, or has no agent, is refused and nothing changes
        foreach (var other in new[] { "00000000-0000-7000-8000-0000000000b7", Spare })
        {
            await SaveAsync(kit, token, other);
            Assert.Equal($"{Old}|someone-else|cellar", await db.ScalarAsync<string>(Stored, default));
        }

        // one of the list is taken, with the sub of the person who chose it
        await SaveAsync(kit, token, Server);
        Assert.Equal($"{Server}|{Sub}|cellar", await db.ScalarAsync<string>(Stored, default));
        await SaveAsync(kit, token, "");
        Assert.Equal("||cellar", await db.ScalarAsync<string>(Stored, default));
    }

    [Fact]
    public async Task Without_the_right_to_read_the_machines_the_page_still_shows_the_saved_one_and_says_what_to_do()
    {
        var hub = Hub(HttpStatusCode.OK, Answer);
        var (kit, db, token) = await StartAsync(hub, "agent");
        await using var _ = kit;
        await RunSqlAsync(db, $"update nas set julos_host = '{Old}', julos_person = 'someone-else'");

        var response = await kit.Client.SendAsync(kit.Get(NasPlacePage.Address, token));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var html = await response.Content.ReadAsStringAsync();
        Assert.Contains($"value=\"{Old}\"", html);
        Assert.Contains("href=\"/settings/connect\"", html);
        Assert.DoesNotContain("julos_person", html);
        Assert.Empty(hub.Requests);
        var trips = int.Parse(Regex.Match(response.Headers.GetValues("X-Base-Counts").Single(), @"trips=(\d+)").Groups[1].Value);
        Assert.True(trips <= int.Parse(Regex.Match(response.Headers.GetValues("X-Base-Budget").Single(), @"trips=(\d+)").Groups[1].Value), $"{trips} trips");
        await SaveAsync(kit, token, Old);
        Assert.Equal($"{Old}|someone-else|nas", await db.ScalarAsync<string>(Stored, default));
    }
}
