using Base.Core;

namespace Nas.Tests;

/// <summary>The backup target through the Synology adapter against a fake DSM: what it makes, what it refuses, and that the password only ever travels in a POST body.</summary>
public class BackupAdapterTests
{
    private const string NewPassword = "Zq81nXcVbN3mPz0LkJhGfDsA9wErTyUi5oPaSdFg";

    private static (SynologyDsm62Adapter Adapter, FakeDsm Dsm) Make()
    {
        var dsm = new FakeDsm();
        var conn = new NasConnection("192.0.2.20", 5001, true, true, "nas-app", new NasSecret(FakeDsm.Password));
        return (new SynologyDsm62Adapter(new HttpClient(dsm), conn, new FakeTcp()), dsm);
    }

    private static BackupTargetRequest Ask(bool known = false, string firstShare = "media") => new("app-backup", "app-backup", firstShare, new NasSecret(NewPassword), known);

    [Fact]
    public async Task A_first_run_makes_the_user_the_folder_the_permissions_and_switches_sftp_on_keeping_its_port()
    {
        var (adapter, dsm) = Make();
        var claimed = 0;
        var r = await adapter.EnsureBackupTargetAsync(Ask(), _ => { claimed++; return Task.CompletedTask; }, default);

        Assert.True(r.Ok, r.Error?.Code);
        Assert.Equal(2222, r.Value);          // the port SFTP had, not a port of ours
        Assert.Equal(1, claimed);
        Assert.Equal(NewPassword, dsm.UserPasswords["app-backup"]);
        Assert.Equal("/volume1", dsm.ShareVolumes["app-backup"]);          // the volume of the first configured share
        Assert.Contains(("app-backup", "app-backup", false, true), dsm.Permissions);          // read-write on its own folder
        Assert.Contains(("media", "app-backup", true, false), dsm.Permissions);          // explicit deny on every other share
        Assert.Contains(("paperless", "app-backup", true, false), dsm.Permissions);
        Assert.Equal(3, dsm.Permissions.Count);
        Assert.True(dsm.SftpOn);
        Assert.Equal(2222, dsm.SftpPort);
        Assert.Equal("logout", dsm.Requests.Last().Form["method"]);
    }

    [Fact]
    public async Task The_password_travels_only_in_the_body_of_a_post_never_in_an_address_and_a_failure_does_not_carry_it()
    {
        var (adapter, dsm) = Make();
        await adapter.EnsureBackupTargetAsync(Ask(), _ => Task.CompletedTask, default);
        Assert.DoesNotContain(dsm.Requests, q => q.Url.Contains(NewPassword) || q.Url.Contains("password"));
        Assert.Equal(1, dsm.Requests.Count(q => q.Form.Values.Contains(NewPassword)));          // exactly one request holds it: users create

        var (second, failing) = Make();
        failing.Override = (api, method) => api == "SYNO.Core.User" && method == "create" ? FakeDsm.Fail(105) : null;
        var r = await second.EnsureBackupTargetAsync(Ask(), _ => Task.CompletedTask, default);
        Assert.False(r.Ok);
        Assert.Equal(NasErrors.Denied, r.Error!.Code);
        Assert.DoesNotContain(NewPassword, r.Error.Message);
        Assert.Equal("logout", failing.Requests.Last().Form["method"]);          // the session is ended whatever happened
    }

    [Fact]
    public async Task A_refusal_names_the_step_and_dsms_number_and_an_answer_not_understood_names_its_fields_but_never_a_value()
    {
        var (adapter, dsm) = Make();
        dsm.Override = (api, method) => api == "SYNO.Core.Share" && method == "create" ? FakeDsm.Fail(3301) : null;
        var r = await adapter.EnsureBackupTargetAsync(Ask(), _ => Task.CompletedTask, default);
        Assert.Equal(NasErrors.UnknownAnswer, r.Error!.Code);
        Assert.Equal("backup:nas.unknown_answer@share.create#3301", Nas.Backup.BackupDesk.Detail(r.Error));

        var (second, odd) = Make();
        odd.Override = (api, method) => api == "SYNO.Core.FileServ.FTP.SFTP" && method == "get" ? FakeDsm.Ok("{\"enable\":false,\"secret_port\":\"x\"}") : null;
        var s = await second.EnsureBackupTargetAsync(Ask(), _ => Task.CompletedTask, default);
        Assert.Equal("backup:nas.unknown_answer@sftp.get [enable,secret_port]", Nas.Backup.BackupDesk.Detail(s.Error!));
        Assert.DoesNotContain(NewPassword, Nas.Backup.BackupDesk.Detail(s.Error!));
    }

    [Fact]
    public async Task An_sftp_port_named_portnum_is_read_and_given_back_under_the_same_name()
    {
        var (adapter, dsm) = Make();
        string? sent = null;
        dsm.Override = (api, method) => (api, method) switch
        {
            ("SYNO.Core.FileServ.FTP.SFTP", "get") => FakeDsm.Ok("{\"enable\":false,\"portnum\":2022}"),
            ("SYNO.Core.FileServ.FTP.SFTP", "set") => (sent = dsm.Requests.Last().Form.GetValueOrDefault("portnum")) is null ? FakeDsm.Fail(120) : FakeDsm.Ok("{}"),
            _ => null,
        };
        var r = await adapter.EnsureBackupTargetAsync(Ask(), _ => Task.CompletedTask, default);
        Assert.True(r.Ok, r.Error?.Code);
        Assert.Equal(2022, r.Value);
        Assert.Equal("2022", sent);
    }

    [Theory]
    [InlineData("user")]
    [InlineData("folder")]
    public async Task A_user_or_folder_of_the_owner_is_refused_and_nothing_is_changed_nor_claimed(string which)
    {
        var (adapter, dsm) = Make();
        if (which == "user") dsm.UserPasswords["app-backup"] = "owners-own";
        else dsm.ShareVolumes["App-Backup"] = "/volume1";
        var claimed = 0;
        var r = await adapter.EnsureBackupTargetAsync(Ask(known: false), _ => { claimed++; return Task.CompletedTask; }, default);

        Assert.False(r.Ok);
        Assert.Equal(NasErrors.BackupNameTaken, r.Error!.Code);
        Assert.Equal(ErrorKind.Conflict, r.Error.Kind);
        Assert.Equal(0, claimed);
        Assert.Empty(dsm.Changes);
        Assert.Empty(dsm.Permissions);
        Assert.False(dsm.SftpOn);
        if (which == "user") Assert.Equal("owners-own", dsm.UserPasswords["app-backup"]);
    }

    [Fact]
    public async Task What_the_app_made_before_gets_a_new_password_and_nothing_is_made_twice()
    {
        var (adapter, dsm) = Make();
        await adapter.EnsureBackupTargetAsync(Ask(), _ => Task.CompletedTask, default);
        dsm.Changes.Clear();
        dsm.Permissions.Clear();

        var again = new BackupTargetRequest("app-backup", "app-backup", "media", new NasSecret("Another0Password1With2Forty3Chars4Abcdef5"), Known: true);
        var r = await adapter.EnsureBackupTargetAsync(again, _ => Task.CompletedTask, default);
        Assert.True(r.Ok, r.Error?.Code);
        Assert.Equal("Another0Password1With2Forty3Chars4Abcdef5", dsm.UserPasswords["app-backup"]);
        Assert.Equal(["SYNO.Core.User.set", "SYNO.Core.Share.Permission.set", "SYNO.Core.Share.Permission.set", "SYNO.Core.Share.Permission.set"], dsm.Changes);          // no create, no SFTP change (it is on)
    }

    [Fact]
    public async Task A_first_share_that_is_not_on_the_nas_is_nas_backup_no_volume_and_nothing_is_changed()
    {
        var (adapter, dsm) = Make();
        var r = await adapter.EnsureBackupTargetAsync(Ask(firstShare: "gone"), _ => Task.CompletedTask, default);
        Assert.False(r.Ok);
        Assert.Equal(NasErrors.BackupNoVolume, r.Error!.Code);
        Assert.Empty(dsm.Changes);
    }
}
