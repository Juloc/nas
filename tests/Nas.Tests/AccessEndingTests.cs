using Base.Accounts;
using Base.Service;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Nas.Tests;

/// <summary>C-32: blocking a person ends the leases that keep the NAS awake in their name, and only theirs.</summary>
public class AccessEndingTests
{
    [Fact]
    public async Task Blocking_a_person_ends_their_own_leases_and_leaves_the_others()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var admin = await kit.AddPersonAsync("Boss", "admin");
        var leaver = await kit.AddPersonAsync("Leaver", "admin");
        var db = kit.App.Services.GetRequiredService<NpgsqlDataSource>();
        foreach (var person in new[] { "Leaver", "Boss" })
        {
            await using var cmd = db.CreateCommand("insert into leases (id, app, person, reason, started_at, until) values (gen_random_uuid(), 'ai', $1, 'x', now(), now() + interval '1 hour')");
            cmd.Parameters.Add(new NpgsqlParameter { Value = person });
            await cmd.ExecuteNonQueryAsync();
        }

        await using var scope = kit.App.Services.CreateAsyncScope();
        var request = scope.ServiceProvider.GetRequiredService<RequestScope>();
        await request.ResolveCallerAsync(admin.Token, default);
        var blocked = await request.Run(scope.ServiceProvider.GetRequiredService<BlockPerson>(), new BlockInput(leaver.Id, true), default);

        Assert.True(blocked.Ok, blocked.Error?.Message);
        await using var open = db.CreateCommand("select string_agg(person, ',') from leases where ended_at is null");
        Assert.Equal("Boss", (string?)await open.ExecuteScalarAsync());
    }
}
