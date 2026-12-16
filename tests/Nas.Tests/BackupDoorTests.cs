using System.Net;
using System.Text.Json;
using Base.Core;

namespace Nas.Tests;

/// <summary>
/// The backup target through the door end to end on a test database (STATE 3b): the key and its scope, "asleep" without a call to the NAS, the answer, a password that is never kept or shown again, rotation, and a name of the owner that is never taken over.
/// A fake NAS, a fake host key reader and a fake probe stand in for the real ones, so nothing real is ever asked.
/// </summary>
public class BackupDoorTests
{
    private const string Path = "/backup-target";

    private static string PasswordOf(JsonElement body) => body.GetProperty("password").GetString()!;

    // every place the password could be left behind: the logs, the history, the tables of the app, the addresses asked of the NAS
    private static async Task<string> EverythingAsync(DoorKit k)
    {
        var rows = new List<string>(k.Logs.Lines);
        foreach (var table in new[] { "events", "backup_target", "nas", "leases" })
            rows.Add(await k.ScalarAsync<string>($"select coalesce(string_agg(row_to_json(t)::text, ' '), '') from {table} t") ?? "");
        rows.AddRange(k.Dsm.Requests.Select(q => q.Url));
        return string.Join('\n', rows);
    }

    [Fact]
    public async Task The_backup_door_opens_only_for_a_key_with_the_scope_nas_backup_and_a_refusal_touches_nothing()
    {
        await using var k = await DoorKit.StartAsync();
        await k.SetUpBackupAsync();
        var (statusAndWake, _) = await k.ConnectAsync("files", "nas.status", "nas.wake");
        var (revoked, id) = await k.ConnectAsync("docker", "nas.backup");
        await k.RevokeAsync(id);
        var (good, _) = await k.ConnectAsync("docker2", "nas.backup");

        foreach (var key in new string?[] { null, "cak_not-a-real-key", revoked, statusAndWake })
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await k.SendAsync(HttpMethod.Post, Path, key)).Status);
            Assert.Equal(HttpStatusCode.Unauthorized, (await k.SendAsync(HttpMethod.Get, Path, key)).Status);
        }
        // and the key for backups opens nothing else
        Assert.Equal(HttpStatusCode.Unauthorized, (await k.SendAsync(HttpMethod.Get, "/status", good)).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await k.SendAsync(HttpMethod.Post, "/leases", good, new { reason = "x", confirmed = true })).Status);
        Assert.Empty(k.Dsm.Requests);
        Assert.Empty(k.HostKeys.Asked);
        Assert.Equal(0, k.Tcp.Asks);
        Assert.Equal(0L, await k.ScalarAsync<long>("select count(*) from backup_target"));
        Assert.Equal(HttpStatusCode.NotFound, (await k.SendAsync(HttpMethod.Get, Path, good)).Status);          // the right key gets in: nothing made yet
    }

    [Fact]
    public async Task A_sleeping_nas_is_nas_asleep_without_one_call_to_it_and_without_a_wake()
    {
        await using var k = await DoorKit.StartAsync();
        await k.SetUpBackupAsync(up: false);
        var (key, _) = await k.ConnectAsync("docker", "nas.backup");

        var r = await k.SendAsync(HttpMethod.Post, Path, key);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, r.Status);
        Assert.Equal("nas.asleep", r.Body.GetProperty("code").GetString());
        Assert.Empty(k.Dsm.Requests);          // not a discover, not a login
        Assert.Empty(k.HostKeys.Asked);
        Assert.Empty(k.Waker.Sent);          // the caller takes a nas.wake lease itself
        Assert.Equal(0L, await k.ScalarAsync<long>("select count(*) from backup_target"));
        Assert.Contains(await k.EventsAsync(), e => e is ("refused", "docker", "", "backup:nas.asleep"));
    }

    [Fact]
    public async Task The_first_post_makes_the_target_and_answers_with_the_password_once_and_get_answers_the_same_without_it()
    {
        await using var k = await DoorKit.StartAsync();
        await k.SetUpBackupAsync();
        var (key, _) = await k.ConnectAsync("docker", "nas.backup");
        Assert.Equal(HttpStatusCode.NotFound, (await k.SendAsync(HttpMethod.Get, Path, key)).Status);

        var made = await k.SendAsync(HttpMethod.Post, Path, key);
        Assert.Equal(HttpStatusCode.OK, made.Status);
        Assert.Equal("192.0.2.20", made.Body.GetProperty("host").GetString());
        Assert.Equal(2222, made.Body.GetProperty("port").GetInt32());
        Assert.Equal("app-backup", made.Body.GetProperty("user").GetString());
        Assert.Equal("app-backup", made.Body.GetProperty("folder").GetString());
        Assert.Equal(FakeHostKeyReader.Key.Display, made.Body.GetProperty("hostKey").GetString());
        var password = PasswordOf(made.Body);
        Assert.Matches("^[A-Za-z0-9]{40}$", password);
        Assert.Equal("no-store", made.Headers.CacheControl?.ToString());
        Assert.Equal(("192.0.2.20", 2222), Assert.Single(k.HostKeys.Asked));          // the key of the port SFTP really has
        Assert.Equal(password, k.Dsm.UserPasswords["app-backup"]);
        Assert.Empty(k.Waker.Sent);

        var got = await k.SendAsync(HttpMethod.Get, Path, key);
        Assert.Equal(HttpStatusCode.OK, got.Status);
        Assert.False(got.Body.TryGetProperty("password", out _));
        foreach (var name in new[] { "host", "port", "user", "folder", "hostKey" }) Assert.Equal(made.Body.GetProperty(name).ToString(), got.Body.GetProperty(name).ToString());
        Assert.Contains(await k.EventsAsync(), e => e is ("backup", "docker", "", "made"));
        Assert.Null(await k.ScalarAsync<DateTimeOffset?>("select renewed_at from backup_target"));
    }

    [Fact]
    public async Task The_password_is_never_in_a_log_the_history_a_table_an_address_or_a_get_and_the_table_has_no_column_for_it()
    {
        await using var k = await DoorKit.StartAsync();
        await k.SetUpBackupAsync();
        var (key, _) = await k.ConnectAsync("docker", "nas.backup");
        var password = PasswordOf((await k.SendAsync(HttpMethod.Post, Path, key)).Body);

        Assert.DoesNotContain(password, await EverythingAsync(k));
        var got = await k.SendAsync(HttpMethod.Get, Path, key);
        Assert.DoesNotContain(password, got.Body.ToString());
        Assert.Equal(1, k.Dsm.Requests.Count(q => q.Form.Values.Contains(password)));          // it went to the NAS once, in the body of one POST
        Assert.Equal(0L, await k.ScalarAsync<long>("select count(*) from information_schema.columns where table_name = 'backup_target' and table_schema = current_schema() and column_name ~* '(pass|secret|key$|token)'"));

        // a refused call says nothing of it either
        k.Dsm.Override = (api, method) => api == "SYNO.Core.User" && method == "set" ? FakeDsm.Fail(105) : null;
        var failed = await k.SendAsync(HttpMethod.Post, Path, key);
        Assert.Equal("nas.denied", failed.Body.GetProperty("code").GetString());
        Assert.False(failed.Body.TryGetProperty("password", out _));
        var secondTry = k.Dsm.Requests.Select(q => q.Form.GetValueOrDefault("password")).Where(p => p is not null && p != password).Single();
        Assert.DoesNotContain(secondTry!, await EverythingAsync(k));
        Assert.DoesNotContain(secondTry!, failed.Body.ToString());
    }

    [Fact]
    public async Task A_second_post_is_a_rotation_a_new_password_on_the_same_user_and_the_old_one_is_gone_from_the_nas()
    {
        await using var k = await DoorKit.StartAsync();
        await k.SetUpBackupAsync();
        var (key, _) = await k.ConnectAsync("docker", "nas.backup");
        var first = PasswordOf((await k.SendAsync(HttpMethod.Post, Path, key)).Body);
        k.Clock.Advance(TimeSpan.FromHours(1));
        k.Dsm.Changes.Clear();

        var again = await k.SendAsync(HttpMethod.Post, Path, key);
        Assert.Equal(HttpStatusCode.OK, again.Status);
        var second = PasswordOf(again.Body);
        Assert.NotEqual(first, second);
        Assert.Equal(second, k.Dsm.UserPasswords["app-backup"]);
        Assert.Equal(1, k.Dsm.Changes.Count(c => c == "SYNO.Core.User.set"));
        Assert.DoesNotContain("SYNO.Core.User.create", k.Dsm.Changes);
        Assert.DoesNotContain("SYNO.Core.Share.create", k.Dsm.Changes);
        Assert.NotNull(await k.ScalarAsync<DateTimeOffset?>("select renewed_at from backup_target"));
        Assert.Equal(1L, await k.ScalarAsync<long>("select count(*) from backup_target"));
        var kinds = (await k.EventsAsync()).Where(e => e.Kind == "backup").Select(e => e.Detail).ToArray();
        Assert.Equal(["made", "renewed"], kinds);
        Assert.DoesNotContain(first, await EverythingAsync(k));
        Assert.DoesNotContain(second, await EverythingAsync(k));
    }

    [Theory]
    [InlineData("user")]
    [InlineData("folder")]
    public async Task A_user_or_folder_the_owner_made_is_refused_with_409_and_nothing_on_the_nas_or_in_the_database_changes(string which)
    {
        await using var k = await DoorKit.StartAsync();
        await k.SetUpBackupAsync();
        var (key, _) = await k.ConnectAsync("docker", "nas.backup");
        if (which == "user") k.Dsm.UserPasswords["app-backup"] = "owners-own-password";
        else k.Dsm.ShareVolumes["app-backup"] = "/volume1";

        var r = await k.SendAsync(HttpMethod.Post, Path, key);
        Assert.Equal(HttpStatusCode.Conflict, r.Status);
        Assert.Equal("nas.backup_name_taken", r.Body.GetProperty("code").GetString());
        Assert.False(r.Body.TryGetProperty("password", out _));
        Assert.Empty(k.Dsm.Changes);
        Assert.Empty(k.Dsm.Permissions);
        Assert.False(k.Dsm.SftpOn);
        Assert.Empty(k.HostKeys.Asked);
        Assert.Equal(0L, await k.ScalarAsync<long>("select count(*) from backup_target"));
        if (which == "user") Assert.Equal("owners-own-password", k.Dsm.UserPasswords["app-backup"]);
        Assert.Contains(await k.EventsAsync(), e => e is ("refused", "docker", "", "backup:nas.backup_name_taken"));
        Assert.Equal(HttpStatusCode.NotFound, (await k.SendAsync(HttpMethod.Get, Path, key)).Status);
    }

    [Fact]
    public async Task A_host_key_that_cannot_be_read_ends_in_a_code_not_a_made_target_and_the_next_try_works_on_what_was_made()
    {
        await using var k = await DoorKit.StartAsync();
        await k.SetUpBackupAsync();
        var (key, _) = await k.ConnectAsync("docker", "nas.backup");
        k.HostKeys.Fail = NasErrors.Of(NasErrors.HostKeyFailed, "The SSH host key of the NAS could not be read.");

        var failed = await k.SendAsync(HttpMethod.Post, Path, key);
        Assert.Equal("nas.host_key_failed", failed.Body.GetProperty("code").GetString());
        Assert.False(failed.Body.TryGetProperty("password", out _));
        Assert.Equal(HttpStatusCode.NotFound, (await k.SendAsync(HttpMethod.Get, Path, key)).Status);          // not finished: nothing to hand out

        // the user was made before the key failed; the app wrote the name down first, so the next try is not "the owner's" and sets a new password
        k.HostKeys.Fail = null;
        var retry = await k.SendAsync(HttpMethod.Post, Path, key);
        Assert.Equal(HttpStatusCode.OK, retry.Status);
        Assert.Equal(PasswordOf(retry.Body), k.Dsm.UserPasswords["app-backup"]);
        Assert.Equal(HttpStatusCode.OK, (await k.SendAsync(HttpMethod.Get, Path, key)).Status);
        Assert.Contains(await k.EventsAsync(), e => e is ("backup", "docker", "", "made"));          // the first finished target counts as made, not renewed
    }

    [Fact]
    public async Task The_target_cuts_the_user_off_every_share_but_its_own()
    {
        await using var k = await DoorKit.StartAsync();
        await k.SetUpBackupAsync();
        var (key, _) = await k.ConnectAsync("docker", "nas.backup");
        await k.SendAsync(HttpMethod.Post, Path, key);

        Assert.Equal("/volume1", k.Dsm.ShareVolumes["app-backup"]);          // the volume of the first share in the settings
        Assert.Contains(("app-backup", "app-backup", false, true), k.Dsm.Permissions);
        Assert.Contains(("media", "app-backup", true, false), k.Dsm.Permissions);
        Assert.Contains(("paperless", "app-backup", true, false), k.Dsm.Permissions);
    }

    [Fact]
    public async Task Without_the_dsm_account_or_without_a_share_the_answer_is_a_code_and_the_nas_is_not_touched()
    {
        await using var k = await DoorKit.StartAsync();
        var (key, _) = await k.ConnectAsync("docker", "nas.backup");
        k.Tcp.Up = true;
        var none = await k.SendAsync(HttpMethod.Post, Path, key);
        Assert.Equal("nas.not_configured", none.Body.GetProperty("code").GetString());

        await k.SetUpBackupAsync();
        await k.SqlAsync("update nas set shares = '{}'");
        var noShare = await k.SendAsync(HttpMethod.Post, Path, key);
        Assert.Equal("nas.backup_no_volume", noShare.Body.GetProperty("code").GetString());
        Assert.Empty(k.Dsm.Requests);
    }
}
