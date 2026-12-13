using Base.Core;

namespace Nas.Tests;

/// <summary>The Synology adapter against a fake DSM: it parses the answers, always logs out, keeps the password out of every address and error, and every failure is an error, never a guess.</summary>
public class SynologyAdapterTests
{
    private static NasConnection Conn(string password = FakeDsm.Password) => new("192.0.2.20", 5001, true, true, "nas-app", new NasSecret(password));

    private static (SynologyDsm62Adapter Adapter, FakeDsm Dsm, FakeTcp Tcp) Make(string password = FakeDsm.Password, params int[] open)
    {
        var dsm = new FakeDsm();
        var tcp = new FakeTcp(open);
        return (new SynologyDsm62Adapter(new HttpClient(dsm), Conn(password), tcp), dsm, tcp);
    }

    [Fact]
    public async Task Facts_are_read_from_the_answers_of_a_calm_nas()
    {
        var (adapter, dsm, _) = Make();
        var r = await adapter.FactsAsync(default);
        Assert.True(r.Ok, r.Error?.Code);
        var f = r.Value;
        Assert.Equal("DS412+", f.Model);
        Assert.Equal("DSM 6.2.4-25556 Update 8", f.DsmVersion);
        Assert.Equal(86400, f.UptimeSeconds);
        Assert.Equal(41, f.TemperatureC);
        var v = Assert.Single(f.Volumes);
        Assert.True(v.Healthy);
        Assert.Equal(3_000_000_000_000, v.SizeBytes);
        Assert.Equal(1_200_000_000_000, v.UsedBytes);
        Assert.Equal(2, f.Disks.Count);
        Assert.All(f.Disks, d => Assert.True(d.Healthy));
        Assert.Equal(0, f.ShareConnections);
        Assert.Empty(f.BusyJobs);
        Assert.Equal("SYNO.API.Info", dsm.Requests[0].Form["api"]);
    }

    [Fact]
    public async Task The_session_has_the_name_nas_app_and_is_ended_again()
    {
        var (adapter, dsm, _) = Make();
        await adapter.FactsAsync(default);
        var login = dsm.Requests.Single(q => q.Form.GetValueOrDefault("method") == "login");
        Assert.Equal("nas-app", login.Form["session"]);
        var logout = dsm.Requests.Last();
        Assert.Equal("logout", logout.Form["method"]);
        Assert.Equal(FakeDsm.Sid, logout.Form["_sid"]);
    }

    [Fact]
    public async Task The_password_is_only_in_the_body_of_the_login_and_never_in_an_address()
    {
        var (adapter, dsm, _) = Make();
        await adapter.FactsAsync(default);
        Assert.DoesNotContain(dsm.Requests, q => q.Url.Contains(FakeDsm.Password) || q.Url.Contains("passwd"));
        Assert.Single(dsm.Requests, q => q.Form.ContainsKey("passwd"));
    }

    [Fact]
    public async Task Connections_on_shares_are_counted_and_web_sessions_are_not()
    {
        var (adapter, dsm, _) = Make();
        dsm.Override = (api, _) => api == "SYNO.Core.CurrentConnection"
            ? FakeDsm.Ok("{\"items\":[{\"type\":\"HTTP\",\"who\":\"nas-app\"},{\"type\":\"DSM\",\"who\":\"x\"},{\"type\":\"CIFS\",\"who\":\"ines\",\"from\":\"192.0.2.10\",\"open_files\":2},{\"type\":\"NFS\",\"who\":\"srv\"},{\"type\":\"SOMETHING-NEW\",\"who\":\"?\"}],\"total\":5}")
            : null;
        Assert.Equal(3, (await adapter.FactsAsync(default)).Value.ShareConnections);   // an unknown type counts: when in doubt, awake
    }

    [Theory]
    [InlineData("scrubbing", "scrub")]
    [InlineData("repairing", "rebuild")]
    [InlineData("resyncing", "rebuild")]
    public async Task A_volume_that_is_busy_names_its_job_and_is_not_healthy(string status, string job)
    {
        var (adapter, dsm, _) = Make();
        dsm.Override = (api, _) => api == "SYNO.Storage.CGI.Storage" ? FakeDsm.Ok(FakeDsm.StorageOk.Replace("\"id\":\"volume_1\",\"status\":\"normal\"", "\"id\":\"volume_1\",\"status\":\"" + status + "\"")) : null;
        var f = (await adapter.FactsAsync(default)).Value;
        Assert.Contains(job, f.BusyJobs);
        Assert.False(f.Volumes[0].Healthy);
    }

    [Theory]
    [InlineData("degrade")]
    [InlineData("crashed")]
    [InlineData("something-new")]
    public async Task A_volume_that_is_not_normal_is_not_healthy(string status)
    {
        var (adapter, dsm, _) = Make();
        dsm.Override = (api, _) => api == "SYNO.Storage.CGI.Storage" ? FakeDsm.Ok(FakeDsm.StorageOk.Replace("\"id\":\"volume_1\",\"status\":\"normal\"", "\"id\":\"volume_1\",\"status\":\"" + status + "\"")) : null;
        Assert.False((await adapter.FactsAsync(default)).Value.Volumes[0].Healthy);
    }

    [Fact]
    public async Task A_failing_disk_is_not_healthy()
    {
        var (adapter, dsm, _) = Make();
        dsm.Override = (api, _) => api == "SYNO.Storage.CGI.Storage" ? FakeDsm.Ok(FakeDsm.StorageOk.Replace("\"id\":\"sdb\",\"model\":\"Test Disk\",\"temp\":36,\"status\":\"normal\"", "\"id\":\"sdb\",\"model\":\"Test Disk\",\"temp\":36,\"status\":\"crashed\"")) : null;
        Assert.Contains(false, (await adapter.FactsAsync(default)).Value.Disks.Select(d => d.Healthy));
    }

    [Fact]
    public async Task A_wrong_password_is_an_auth_error_that_does_not_name_the_password_and_logs_nothing_out()
    {
        var (adapter, dsm, _) = Make("wrong-password-for-the-test");
        var r = await adapter.FactsAsync(default);
        Assert.Equal(NasErrors.AuthFailed, r.Error!.Code);
        Assert.DoesNotContain("wrong-password-for-the-test", r.Error.Message + r.Error.Code);
        Assert.DoesNotContain(dsm.Requests, q => q.Form.GetValueOrDefault("method") == "logout");
        Assert.DoesNotContain(dsm.Requests, q => q.Form.GetValueOrDefault("method") == "load_info");
    }

    [Fact]
    public async Task An_account_that_needs_a_2_step_code_says_so()
    {
        var (adapter, dsm, _) = Make();
        dsm.Override = (api, method) => api == "SYNO.API.Auth" && method == "login" ? FakeDsm.Fail(403) : null;
        Assert.Equal(NasErrors.TwoStep, (await adapter.CheckAsync(default)).Error!.Code);
    }

    [Fact]
    public async Task A_plain_account_that_may_not_read_the_system_is_denied_and_is_still_logged_out()
    {
        var (adapter, dsm, _) = Make();
        dsm.Override = (api, _) => api == "SYNO.DSM.Info" ? FakeDsm.Fail(105) : null;
        Assert.Equal(NasErrors.Denied, (await adapter.CheckAsync(default)).Error!.Code);
        Assert.Equal("logout", dsm.Requests.Last().Form["method"]);
    }

    [Fact]
    public async Task A_failed_read_still_logs_out()
    {
        var (adapter, dsm, _) = Make();
        dsm.Override = (api, _) => api == "SYNO.Storage.CGI.Storage" ? FakeDsm.Fail(117) : null;
        var r = await adapter.FactsAsync(default);
        Assert.False(r.Ok);
        Assert.Equal("logout", dsm.Requests.Last().Form["method"]);
    }

    [Fact]
    public async Task An_answer_of_an_unknown_shape_is_an_error_not_a_guess()
    {
        var (adapter, dsm, _) = Make();
        dsm.Override = (api, _) => api == "SYNO.Storage.CGI.Storage" ? FakeDsm.Ok("{\"unexpected\":true}") : null;
        Assert.Equal(NasErrors.UnknownAnswer, (await adapter.FactsAsync(default)).Error!.Code);
        dsm.Override = (api, _) => api == "SYNO.DSM.Info" ? FakeDsm.Ok("{\"model\":\"x\"}") : null;       // no uptime
        Assert.Equal(NasErrors.UnknownAnswer, (await adapter.FactsAsync(default)).Error!.Code);
        dsm.Override = (api, _) => api == "SYNO.API.Info" ? "this is not json" : null;
        Assert.Equal(NasErrors.UnknownAnswer, (await adapter.FactsAsync(default)).Error!.Code);
        dsm.Override = (api, _) => api == "SYNO.API.Info" ? FakeDsm.Ok("{}") : null;          // a valid answer that lists no API
        Assert.Equal(NasErrors.ApiUnsupported, (await adapter.FactsAsync(default)).Error!.Code);
    }

    [Fact]
    public async Task A_nas_that_does_not_answer_is_unreachable()
    {
        var (adapter, dsm, _) = Make();
        dsm.Throw = true;
        Assert.Equal(NasErrors.Unreachable, (await adapter.FactsAsync(default)).Error!.Code);
        dsm.Throw = false;
        dsm.Status = System.Net.HttpStatusCode.InternalServerError;
        Assert.Equal(NasErrors.Unreachable, (await adapter.FactsAsync(default)).Error!.Code);
    }

    [Fact]
    public async Task An_error_of_the_adapter_means_stay_awake()
    {
        var (adapter, dsm, _) = Make();
        dsm.Throw = true;
        var facts = await adapter.FactsAsync(default);
        var now = new DateTimeOffset(2026, 12, 14, 12, 0, 0, TimeSpan.Zero);
        var verdict = SleepDecision.Decide(new SleepInput(now, true, true, facts.Ok ? facts.Value : null, now.AddHours(-5), now.AddHours(-1), new WindowState([], null), 0, 30, 10));
        Assert.Equal(SleepAction.StayAwake, verdict.Action);
        Assert.Contains(SleepDecision.FactsUnknown, verdict.Reasons);
    }

    [Fact]
    public async Task Sleep_asks_the_nas_to_shut_down_in_its_session_and_logs_out()
    {
        var (adapter, dsm, _) = Make();
        Assert.True((await adapter.SleepAsync(default)).Ok);
        var shutdown = dsm.Requests.Single(q => q.Form.GetValueOrDefault("method") == "shutdown");
        Assert.Equal(FakeDsm.Sid, shutdown.Form["_sid"]);
        Assert.Equal("logout", dsm.Requests.Last().Form["method"]);
    }

    [Fact]
    public async Task Sleep_that_the_nas_refuses_is_an_error()
    {
        var (adapter, dsm, _) = Make();
        dsm.Override = (api, _) => api == "SYNO.Core.System" ? FakeDsm.Fail(105) : null;
        Assert.False((await adapter.SleepAsync(default)).Ok);
    }

    [Fact]
    public async Task The_probe_is_two_tcp_connects_and_never_a_request_to_the_api()
    {
        var (adapter, dsm, tcp) = Make(open: [445, 5001]);
        var p = await adapter.ProbeAsync(default);
        Assert.True(p.Reachable);
        Assert.Equal([445, 5001], tcp.Asked.Order());
        Assert.Empty(dsm.Requests);
    }

    [Fact]
    public async Task A_nas_with_only_one_port_open_is_not_reachable()
    {
        Assert.False((await Make(open: [445]).Adapter.ProbeAsync(default)).Reachable);
        Assert.False((await Make(open: [5001]).Adapter.ProbeAsync(default)).Reachable);
        Assert.False((await Make(open: []).Adapter.ProbeAsync(default)).Reachable);
    }

    [Fact]
    public void The_connection_never_shows_its_password()
    {
        var c = Conn();
        Assert.DoesNotContain(FakeDsm.Password, c.ToString());
        Assert.DoesNotContain(FakeDsm.Password, c.Password.ToString());
        Assert.DoesNotContain(FakeDsm.Password, System.Text.Json.JsonSerializer.Serialize(c.Password));
    }

    [Fact]
    public async Task The_no_waker_never_pretends_to_wake()
    {
        var r = await new NoWaker().WakeAsync(new WakeTarget("00000000-0000-7000-8000-0000000000b1", "p", "nas"), default);
        Assert.False(r.Ok);
        Assert.Equal(NasErrors.NoWaker, r.Error!.Code);
    }

    [Fact]
    public async Task A_connection_carries_its_client_and_whether_it_has_open_files()
    {
        var (adapter, dsm, _) = Make();
        dsm.Override = (api, _) => api == "SYNO.Core.CurrentConnection"
            ? FakeDsm.Ok("{\"items\":[{\"type\":\"CIFS\",\"from\":\"192.0.2.10\",\"open_files\":0},{\"type\":\"CIFS\",\"from\":\"192.0.2.11\",\"open_files\":3},{\"type\":\"NFS\",\"from\":\"192.0.2.12\"}],\"total\":3}")
            : null;
        var c = (await adapter.FactsAsync(default)).Value.Connections;
        Assert.Equal([new ConnectionFact("CIFS", "192.0.2.10", false), new ConnectionFact("CIFS", "192.0.2.11", true), new ConnectionFact("NFS", "192.0.2.12", null)], c);
    }
}
