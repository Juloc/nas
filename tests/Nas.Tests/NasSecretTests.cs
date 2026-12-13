using Base.Data;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Nas.Tests;

/// <summary>The DSM password: sealed in the database, opened only for the adapter, and in no page, setting output, text form or history line.</summary>
public class NasSecretTests
{
    private const string Password = "throwaway-db-test-password-9";

    [Fact]
    public async Task The_password_is_sealed_in_the_database_and_opens_only_for_the_connection()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var db = kit.App.Services.GetRequiredService<NpgsqlDataSource>();
        var store = kit.App.Services.GetRequiredService<NasStore>();

        await db.InTransactionAsync(async (conn, tx) =>
        {
            var t = SqlTx.Over(conn, tx);
            await NasStore.SavePlaceAsync(t, new NasInput.Place("192.0.2.20", "", "", 5001, true, true, ["media"], ["192.0.2.10"]), default);
            await store.SaveAccessAsync(t, new NasInput.Access("nas-app", Password), default);
        });

        // the stored bytes are not the password, in any plain form
        var stored = await db.ScalarAsync<byte[]>("select password_sealed from nas where id = 1", default);
        Assert.NotNull(stored);
        Assert.DoesNotContain(Password, System.Text.Encoding.UTF8.GetString(stored!));
        Assert.DoesNotContain(Password, Convert.ToBase64String(stored!));

        await db.InTransactionAsync(async (conn, tx) =>
        {
            var t = SqlTx.Over(conn, tx);
            var cfg = await NasStore.ReadConfigAsync(t, default);
            Assert.True(cfg.HasPassword);
            Assert.DoesNotContain(Password, cfg.ToString());
            var connection = await store.OpenConnectionAsync(t, cfg, default);
            Assert.Equal(Password, connection!.Password.Reveal());
            Assert.DoesNotContain(Password, connection.ToString());
        });
    }

    [Fact]
    public async Task A_save_without_a_new_password_keeps_the_stored_one_and_an_empty_account_takes_it_away()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var db = kit.App.Services.GetRequiredService<NpgsqlDataSource>();
        var store = kit.App.Services.GetRequiredService<NasStore>();
        await db.InTransactionAsync(async (conn, tx) =>
        {
            var t = SqlTx.Over(conn, tx);
            await NasStore.SavePlaceAsync(t, new NasInput.Place("192.0.2.20", "", "", 5001, true, true, ["media"], []), default);     // without an address nothing opens (CanContact)
            await store.SaveAccessAsync(t, new NasInput.Access("nas-app", Password), default);
        });
        await db.InTransactionAsync(async (conn, tx) => await store.SaveAccessAsync(SqlTx.Over(conn, tx), new NasInput.Access("renamed", null), default));
        Assert.Equal(Password, await Open(db, store));
        await db.InTransactionAsync(async (conn, tx) => await store.SaveAccessAsync(SqlTx.Over(conn, tx), new NasInput.Access("", null), default));
        Assert.Null(await Open(db, store));
    }

    private static Task<string?> Open(NpgsqlDataSource db, NasStore store) =>
        db.InTransactionAsync(async (conn, tx) =>
        {
            var t = SqlTx.Over(conn, tx);
            var cfg = await NasStore.ReadConfigAsync(t, default);
            return (await store.OpenConnectionAsync(t, cfg, default))?.Password.Reveal();
        });

    [Fact]
    public async Task The_settings_pages_never_contain_the_password_and_a_wrong_row_does_not_open()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var db = kit.App.Services.GetRequiredService<NpgsqlDataSource>();
        var store = kit.App.Services.GetRequiredService<NasStore>();
        await db.InTransactionAsync(async (conn, tx) => await store.SaveAccessAsync(SqlTx.Over(conn, tx), new NasInput.Access("nas-app", Password), default));
        var admin = await kit.AddPersonAsync("Test Admin", "admin");
        foreach (var route in new[] { "/settings/nas", "/settings/nas/access", "/settings" })
        {
            var response = await kit.Client.SendAsync(kit.Get(route, admin.Token));
            var html = await response.Content.ReadAsStringAsync();
            Assert.Equal(System.Net.HttpStatusCode.OK, response.StatusCode);
            Assert.DoesNotContain(Password, html);
        }
        // the sealed value is bound to its row: another owner id does not open it
        var box = kit.App.Services.GetRequiredService<Base.Accounts.SecretBox>();
        var sealedValue = await db.ScalarAsync<byte[]>("select password_sealed from nas where id = 1", default);
        Assert.Null(box.Decrypt(sealedValue!, Guid.NewGuid()));
    }

    [Theory]
    [InlineData("192.0.2.20", true)]
    [InlineData("nas.example", true)]
    [InlineData("2001:db8::1", true)]
    [InlineData("http://nas.example", false)]
    [InlineData("nas.example/path", false)]
    [InlineData("user@nas.example", false)]
    [InlineData("nas example", false)]
    [InlineData("nas.example:5001", false)]
    public void Only_a_host_or_an_address_is_taken_as_the_address_of_the_nas(string value, bool valid) =>
        Assert.Equal(valid, NasInput.IsHost(value));

    [Fact]
    public void Wrong_fields_of_the_forms_are_all_named_at_once()
    {
        var (_, place) = NasInput.CleanPlace("http://x", "nonsense", "not-an-ip", 70000, true, true, "bad/share");
        Assert.Equal(["address", "broadcast", "dsm_port", "mac", "shares"], place.Error!.Fields!.Keys.Order());
        var (_, access) = NasInput.CleanAccess("", "a-password");
        Assert.Equal("required", access.Error!.Fields!["account"]);
        Assert.Equal("00:11:32:aa:bb:cc", NasInput.NormalizeMac("00-11-32-AA-BB-CC"));
    }

    [Fact]
    public void The_list_of_permanent_clients_takes_only_ip_addresses_and_writes_them_plain()
    {
        var (ok, check) = NasInput.CleanPlace("192.0.2.20", "", "", 5001, true, true, "", "192.0.2.10\n::ffff:192.0.2.11, 192.0.2.10");
        Assert.True(check.Ok);
        Assert.Equal(["192.0.2.10", "192.0.2.11"], ok.PermanentClients);
        Assert.Equal("invalid", NasInput.CleanPlace("", "", "", 5001, true, true, "", "server.example").Check.Error!.Fields!["permanent_clients"]);
    }

    [Fact]
    public void The_waker_fields_may_be_empty_and_a_given_one_must_be_valid_and_all_wrong_ones_are_named_at_once()
    {
        var (ok, check) = NasInput.CleanPlace("192.0.2.20", "", "", 5001, true, true, "", null, "00000000-0000-7000-8000-0000000000B1", "person-1", "nas");
        Assert.True(check.Ok);
        Assert.Equal("00000000-0000-7000-8000-0000000000b1", ok.JulosHost);          // written in lower case
        Assert.Equal("nas", ok.WolTarget);
        Assert.True(NasInput.CleanPlace("", "", "", 5001, true, true, "", null, "", "", "").Check.Ok);          // none set: the app just cannot wake
        var (_, wrong) = NasInput.CleanPlace("", "", "", 5001, true, true, "", null, "not-a-guid", "a person", "x y");
        Assert.Equal(["julos_host", "julos_person", "wol_target"], wrong.Error!.Fields!.Keys.Order());
        Assert.False(NasInput.CleanPlace("", "", "", 5001, true, true, "", null, "", new string('p', 81), "").Check.Ok);
        Assert.False(NasInput.CleanPlace("", "", "", 5001, true, true, "", null, "", "", new string('t', 33)).Check.Ok);
    }
}
