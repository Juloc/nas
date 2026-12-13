using System.Net;
using System.Text;
using System.Web;

namespace Nas.Tests;

/// <summary>A DSM 6.2 that answers from a table instead of the network: no real NAS is ever asked. It records every request (the address and the form).</summary>
internal sealed class FakeDsm : HttpMessageHandler
{
    public const string Password = "throwaway-test-password-1";
    public const string Sid = "SID-FAKE-123";

    public List<(string Url, Dictionary<string, string> Form)> Requests { get; } = [];
    public Func<string, string, string?>? Override { get; set; }          // (api, method) -> a JSON answer, or null for the default
    public bool Throw { get; set; }
    public HttpStatusCode Status { get; set; } = HttpStatusCode.OK;

    public static string Ok(string data) => "{\"success\":true,\"data\":" + data + "}";
    public static string Fail(int code) => "{\"success\":false,\"error\":{\"code\":" + code + "}}";

    private static readonly string Info =
        "{\"SYNO.API.Auth\":{\"path\":\"auth.cgi\",\"minVersion\":1,\"maxVersion\":6},\"SYNO.DSM.Info\":{\"path\":\"entry.cgi\",\"minVersion\":1,\"maxVersion\":2}," +
        "\"SYNO.Storage.CGI.Storage\":{\"path\":\"entry.cgi\",\"minVersion\":1,\"maxVersion\":1},\"SYNO.Core.CurrentConnection\":{\"path\":\"entry.cgi\",\"minVersion\":1,\"maxVersion\":1}," +
        "\"SYNO.Core.System\":{\"path\":\"entry.cgi\",\"minVersion\":1,\"maxVersion\":1}}";

    public const string DsmInfo = "{\"model\":\"DS412+\",\"version_string\":\"DSM 6.2.4-25556 Update 8\",\"uptime\":86400,\"temperature\":41}";
    public const string StorageOk =
        "{\"disks\":[{\"id\":\"sda\",\"model\":\"Test Disk\",\"temp\":34,\"status\":\"normal\"},{\"id\":\"sdb\",\"model\":\"Test Disk\",\"temp\":36,\"status\":\"normal\"}]," +
        "\"volumes\":[{\"id\":\"volume_1\",\"status\":\"normal\",\"size\":{\"total\":\"3000000000000\",\"used\":\"1200000000000\"}}],\"storagePools\":[{\"id\":\"pool_1\",\"status\":\"normal\"}]}";
    public const string NoConnections = "{\"items\":[],\"total\":0}";

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        if (Throw) throw new HttpRequestException("connection refused");
        var parsed = HttpUtility.ParseQueryString(request.Content is null ? "" : request.Content.ReadAsStringAsync(ct).Result);
        var form = parsed.AllKeys.Where(k => k is not null).ToDictionary(k => k!, k => parsed[k]!);
        Requests.Add((request.RequestUri!.ToString(), form));
        var api = form.GetValueOrDefault("api", "");
        var method = form.GetValueOrDefault("method", "");
        var body = Override?.Invoke(api, method) ?? (api, method) switch
        {
            ("SYNO.API.Info", "query") => Ok(Info),
            ("SYNO.API.Auth", "login") => form.GetValueOrDefault("passwd") == Password ? Ok("{\"sid\":\"" + Sid + "\"}") : Fail(400),
            ("SYNO.API.Auth", "logout") => Ok("{}"),
            ("SYNO.DSM.Info", "getinfo") => Ok(DsmInfo),
            ("SYNO.Storage.CGI.Storage", "load_info") => Ok(StorageOk),
            ("SYNO.Core.CurrentConnection", "list") => Ok(NoConnections),
            ("SYNO.Core.System", "shutdown") => Ok("{}"),
            _ => Fail(103),
        };
        return Task.FromResult(new HttpResponseMessage(Status) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
    }
}

/// <summary>A TCP probe that answers from a table.</summary>
internal sealed class FakeTcp(params int[] open) : ITcpProbe
{
    public List<int> Asked { get; } = [];

    public Task<bool> CanConnectAsync(string host, int port, TimeSpan timeout, CancellationToken ct)
    {
        lock (Asked) Asked.Add(port);
        return Task.FromResult(open.Contains(port));
    }
}
