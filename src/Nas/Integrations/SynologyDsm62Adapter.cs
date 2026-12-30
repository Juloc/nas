using System.Globalization;
using System.Text.Json;
using Base.Core;
using Base.Service;

namespace Nas;

/// <summary>
/// The Synology adapter for DSM 6.2 (DECISIONS 5 and 7): the DSM Web API with the administrator account the owner made for the app. It asks <c>SYNO.API.Info</c> at run time for the path and the versions of every API it uses, logs in with the
/// session name "nas-app", reads, and always logs out again. The password goes only in the body of the login POST, never into an address, a log or an error. Every API name, version and field marked <c>zu pruefen on DSM 6.2.4</c> is from the
/// documentation or memory and has not been seen on the real NAS yet (the owner types the account in himself; nothing here contacts a real NAS in a test).
/// </summary>
public sealed partial class SynologyDsm62Adapter(HttpClient http, NasConnection connection, ITcpProbe tcp) : INasAdapter
{
    public const string Session = "nas-app";
    private static readonly JsonElement Empty = JsonDocument.Parse("{}").RootElement.Clone();
    private static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(2);

    // zu pruefen on DSM 6.2.4: the names and the highest version each call is made with; the version actually used is the lower of this and what SYNO.API.Info says
    private static readonly (string Api, int Version) Auth = ("SYNO.API.Auth", 3);
    private static readonly (string Api, int Version) SystemInfo = ("SYNO.DSM.Info", 2);
    private static readonly (string Api, int Version) Storage = ("SYNO.Storage.CGI.Storage", 1);
    private static readonly (string Api, int Version) Connections = ("SYNO.Core.CurrentConnection", 1);
    private static readonly (string Api, int Version) Power = ("SYNO.Core.System", 1);

    // the connection types that are a person in the DSM web interface (including this app's own login); every other type, and every type not known, is an open connection on a share
    private static readonly HashSet<string> WebTypes = new(["HTTP", "HTTPS", "DSM", "WEB"], StringComparer.OrdinalIgnoreCase);

    public NasCaps Caps => new(Wol: true, SleepByApi: true, Facts: true);

    public async Task<ProbeResult> ProbeAsync(CancellationToken ct)
    {
        var smb = tcp.CanConnectAsync(connection.Address, connection.SmbPort, ProbeTimeout, ct);
        var dsm = tcp.CanConnectAsync(connection.Address, connection.DsmPort, ProbeTimeout, ct);
        return new ProbeResult(await smb, await dsm);
    }

    public Task<Result<None>> CheckAsync(CancellationToken ct) =>
        InSession<None>(ct, async (apis, sid) =>
        {
            // a read that only an administrator may make: a plain account is told "no" here, with its own code
            var info = await Call(apis, SystemInfo, "getinfo", sid, [], ct);
            return info.Ok ? new None() : info.Error!;
        });

    public Task<Result<NasFacts>> FactsAsync(CancellationToken ct) =>
        InSession<NasFacts>(ct, async (apis, sid) =>
        {
            var info = await Call(apis, SystemInfo, "getinfo", sid, [], ct);
            if (!info.Ok) return info.Error!;
            var storage = await Call(apis, Storage, "load_info", sid, [], ct);
            if (!storage.Ok) return storage.Error!;
            var conns = await Call(apis, Connections, "list", sid, [("start", "0"), ("limit", "-1")], ct);   // zu pruefen on DSM 6.2.4: parameters of list
            if (!conns.Ok) return conns.Error!;
            return Parse(info.Value, storage.Value, conns.Value);
        });

    public Task<Result<None>> SleepAsync(CancellationToken ct) =>
        InSession<None>(ct, async (apis, sid) =>
        {
            // zu pruefen on DSM 6.2.4: SYNO.Core.System shutdown, with force off so DSM itself still refuses while something holds a file
            var r = await Call(apis, Power, "shutdown", sid, [("force", "false"), ("local", "true")], ct);
            return r.Ok ? new None() : r.Error!;
        });

    /// <summary>Reads the three answers into facts. An answer that does not have the shape fails as a whole (the NAS then stays awake); nothing of the NAS's own text is kept except status words that are compared and then dropped.</summary>
    public static Result<NasFacts> Parse(JsonElement info, JsonElement storage, JsonElement connections)
    {
        try
        {
            var model = Text(info, "model");
            var version = Text(info, "version_string");
            var uptime = Number(info, "uptime") ?? throw new FormatException("uptime");
            var temperature = Number(info, "temperature") is { } t ? (int?)t : null;

            var busy = new List<string>();
            var volumes = new List<VolumeFact>();
            foreach (var v in Array(storage, "volumes"))
            {
                var status = Text(v, "status").ToLowerInvariant();
                var size = v.TryGetProperty("size", out var s) ? s : default;
                // zu pruefen on DSM 6.2.4: the volume statuses; "background" is healthy but busy, anything not "normal" or "background" counts as not healthy
                volumes.Add(new VolumeFact(Text(v, "id"), Number(size, "total") ?? 0, Number(size, "used") ?? 0, Short(status), status is "normal" or "background"));
                Busy(status, busy);
            }
            var disks = new List<DiskFact>();
            foreach (var d in Array(storage, "disks"))
            {
                var status = Text(d, "status").ToLowerInvariant();
                // zu pruefen on DSM 6.2.4: the disk statuses; a spare or an unused disk is fine
                disks.Add(new DiskFact(Text(d, "id"), Text(d, "model"), Number(d, "temp") is { } c ? (int?)c : null, Short(status), status is "normal" or "initialized" or "not_use"));
                Busy(status, busy);
            }
            foreach (var p in OptionalArray(storage, "storagePools"))
            {
                Busy(Text(p, "status").ToLowerInvariant(), busy);
                // zu pruefen on DSM 6.2.4: the field that tells a running data scrub
                Busy(Text(p, "scrubbingStatus").ToLowerInvariant(), busy);
            }

            var open = new List<ConnectionFact>();
            foreach (var c in Array(connections, "items"))
                if (!WebTypes.Contains(Text(c, "type"))) open.Add(new ConnectionFact(Short(Text(c, "type")), Short(Text(c, "from")), ActiveOf(c)));

            return new NasFacts(model, version, uptime, temperature, volumes, disks, open, [.. busy.Distinct()]);
        }
        catch (Exception e) when (e is FormatException or InvalidOperationException or KeyNotFoundException or JsonException or OverflowException)
        {
            return NasErrors.Of(NasErrors.UnknownAnswer, "The NAS answered in a form this app does not understand.");
        }
    }

    // Whether a connection has an open file or a running transfer. zu pruefen on DSM 6.2.4: the list of current connections may carry a count of open files per connection (named here "open_files");
    // when the field is missing the answer is "not said" (null), never a guess: the sleep decision then treats a listed permanent client as idle and every other client as blocking anyway.
    private static bool? ActiveOf(JsonElement c)
    {
        if (c.ValueKind != JsonValueKind.Object) return null;
        foreach (var name in new[] { "open_files", "openFiles", "files" })
            if (Number(c, name) is { } n) return n > 0;
        return null;
    }

    // the job codes: only these words ever leave the adapter
    private static void Busy(string status, List<string> into)
    {
        if (status.Contains("scrub")) into.Add("scrub");
        if (status.Contains("repair") || status.Contains("rebuild") || status.Contains("resync") || status.Contains("reshape") || status.Contains("expand") || status.Contains("migrat")) into.Add("rebuild");
        if (status.Contains("upgrad") || status.Contains("updat")) into.Add("update");
        if (status.Contains("backup")) into.Add("backup");
    }

    private static string Short(string s) => s.Length > 32 ? s[..32] : s;

    // a missing or null text is empty; a status that is missing is then "not healthy" for a volume or disk (it is not "normal"), so the NAS stays awake
    private static string Text(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) ? v.ValueKind switch { JsonValueKind.String => v.GetString() ?? "", JsonValueKind.Number => v.GetRawText(), JsonValueKind.Null => "", _ => throw new FormatException(name) } : "";

    // DSM writes numbers as numbers or as strings of digits
    private static long? Number(JsonElement e, string name)
    {
        if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(name, out var v)) return null;
        return v.ValueKind switch
        {
            JsonValueKind.Number => v.TryGetInt64(out var n) ? n : (long)v.GetDouble(),
            JsonValueKind.String when long.TryParse(v.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) => n,
            JsonValueKind.Null => null,
            _ => throw new FormatException(name),
        };
    }

    private static IEnumerable<JsonElement> Array(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array ? v.EnumerateArray() : throw new FormatException(name);

    private static IEnumerable<JsonElement> OptionalArray(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array ? v.EnumerateArray() : [];

    private sealed record Api(string Path, int Min, int Max);

    /// <summary>Discovers the APIs, logs in, runs the work and logs out, whatever the work does.</summary>
    private async Task<Result<T>> InSession<T>(CancellationToken ct, Func<Dictionary<string, Api>, string, Task<Result<T>>> work)
    {
        var apis = await Discover(ct);
        if (!apis.Ok) return apis.Error!;
        var login = await Login(apis.Value, ct);
        if (!login.Ok) return login.Error!;
        try { return await work(apis.Value, login.Value); }
        finally { await Logout(apis.Value, login.Value); }
    }

    private async Task<Result<Dictionary<string, Api>>> Discover(CancellationToken ct)
    {
        // zu pruefen on DSM 6.2.4: SYNO.API.Info lives at entry.cgi on 6.x and is also reachable at query.cgi
        var answer = await Send("query.cgi", [("api", "SYNO.API.Info"), ("version", "1"), ("method", "query"), ("query", "all")], ct);
        if (!answer.Ok) return answer.Error!;
        var map = new Dictionary<string, Api>(StringComparer.Ordinal);
        try
        {
            foreach (var p in answer.Value.EnumerateObject())
            {
                var path = p.Value.GetProperty("path").GetString();
                var max = p.Value.GetProperty("maxVersion").GetInt32();
                var min = p.Value.GetProperty("minVersion").GetInt32();
                if (path is { Length: > 0 } && path.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '/' or '_' or '-') && !path.Contains("..")) map[p.Name] = new Api(path, min, max);
            }
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or KeyNotFoundException or FormatException) { return NasErrors.Of(NasErrors.UnknownAnswer, "The NAS answered in a form this app does not understand."); }
        return map;
    }

    private static Result<(string Path, int Version)> Pick(Dictionary<string, Api> apis, (string Api, int Version) want)
    {
        if (!apis.TryGetValue(want.Api, out var a)) return NasErrors.Of(NasErrors.ApiUnsupported, "The NAS does not offer an API this app needs.");
        var v = Math.Min(want.Version, a.Max);
        if (v < a.Min) return NasErrors.Of(NasErrors.ApiUnsupported, "The NAS offers no version of an API that this app speaks.");
        return (a.Path, v);
    }

    private async Task<Result<string>> Login(Dictionary<string, Api> apis, CancellationToken ct)
    {
        var pick = Pick(apis, Auth);
        if (!pick.Ok) return pick.Error!;
        var answer = await Send(pick.Value.Path, [("api", Auth.Api), ("version", pick.Value.Version.ToString(CultureInfo.InvariantCulture)), ("method", "login"), ("account", connection.AccountName), ("passwd", connection.Password.Reveal()), ("session", Session), ("format", "sid")], ct);
        if (!answer.Ok) return answer.Error!;
        return answer.Value.ValueKind == JsonValueKind.Object && answer.Value.TryGetProperty("sid", out var sid) && sid.GetString() is { Length: > 0 } s
            ? s : NasErrors.Of(NasErrors.UnknownAnswer, "The NAS answered in a form this app does not understand.");
    }

    private async Task Logout(Dictionary<string, Api> apis, string sid)
    {
        try
        {
            var pick = Pick(apis, Auth);
            if (pick.Ok)
            {
                using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                await Send(pick.Value.Path, [("api", Auth.Api), ("version", pick.Value.Version.ToString(CultureInfo.InvariantCulture)), ("method", "logout"), ("session", Session), ("_sid", sid)], limit.Token);
            }
        }
        catch (Exception e) when (e is OperationCanceledException or HttpRequestException) { /* the session ends by itself on the NAS; nothing to do */ }
    }

    private async Task<Result<JsonElement>> Call(Dictionary<string, Api> apis, (string Api, int Version) api, string method, string sid, (string, string)[] extra, CancellationToken ct)
    {
        var pick = Pick(apis, api);
        if (!pick.Ok) return pick.Error!;
        return await Send(pick.Value.Path, [("api", api.Api), ("version", pick.Value.Version.ToString(CultureInfo.InvariantCulture)), ("method", method), .. extra, ("_sid", sid)], ct);
    }

    /// <summary>One POST of a form; the answer's "data" (or an empty object) when "success" is true, else an error with a code of ours.</summary>
    private async Task<Result<JsonElement>> Send(string path, (string Key, string Value)[] form, CancellationToken ct)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(connection.BaseUri, "webapi/" + path))
            {
                Content = new FormUrlEncodedContent(form.Select(p => new KeyValuePair<string, string>(p.Key, p.Value))),
            };
            HttpResponseMessage sent;
            try { sent = await http.SendAsync(request, HttpCompletionOption.ResponseContentRead, ct); }
            finally { await connection.Certificate.SaveAsync(CancellationToken.None); }
            using var response = sent;
            if (!response.IsSuccessStatusCode) return NasErrors.Of(NasErrors.Unreachable, "The NAS did not answer the request.");
            var body = await response.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("success", out var ok) || ok.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                return NasErrors.Of(NasErrors.UnknownAnswer, "The NAS answered in a form this app does not understand.");
            if (!ok.GetBoolean()) return Failure(root);
            return root.TryGetProperty("data", out var data) ? data.Clone() : Empty;
        }
        catch (JsonException) { return NasErrors.Of(NasErrors.UnknownAnswer, "The NAS answered in a form this app does not understand."); }
        catch (HttpRequestException) when (connection.Certificate.Refused is not null) { return NasErrors.Of(NasErrors.CertificateChanged, "The NAS shows another certificate than before."); }
        catch (HttpRequestException) { return NasErrors.Of(NasErrors.Unreachable, "The NAS did not answer the request."); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return NasErrors.Of(NasErrors.Unreachable, "The NAS did not answer in time."); }
    }

    // zu pruefen on DSM 6.2.4: the error codes of SYNO.API.Auth (400 wrong account or password, 401 account off, 402 no permission, 403 and 404 a 2-step code) and the common ones (105 and 119 no permission or session)
    private static Error Failure(JsonElement root)
    {
        var code = root.TryGetProperty("error", out var e) && e.ValueKind == JsonValueKind.Object && e.TryGetProperty("code", out var c) && c.TryGetInt32(out var n) ? n : -1;
        return code switch
        {
            400 or 401 => NasErrors.Of(NasErrors.AuthFailed, "The NAS refused the account or the password."),
            402 or 105 or 106 or 107 or 119 => NasErrors.Of(NasErrors.Denied, "The account may not do this on the NAS."),
            403 or 404 => NasErrors.Of(NasErrors.TwoStep, "The account asks for a 2-step code, which this app cannot give."),
            101 or 102 or 103 or 104 => NasErrors.Of(NasErrors.ApiUnsupported, "The NAS does not know this API call."),
            _ => NasErrors.Of(NasErrors.UnknownAnswer, "The NAS answered with an error this app does not know.") with { Fields = new Dictionary<string, string> { ["dsm"] = code.ToString(CultureInfo.InvariantCulture) } },
        };
    }
}

/// <summary>Makes the adapter for a connection. A test replaces <see cref="Handler"/> with a fake, so no real NAS is ever asked.</summary>
public sealed class NasAdapters(Func<NasConnection, HttpMessageHandler>? handler = null, ITcpProbe? tcp = null)
{
    public INasAdapter Create(NasConnection c)
    {
        var http = new HttpClient(handler?.Invoke(c) ?? Handler(c), disposeHandler: true) { Timeout = TimeSpan.FromSeconds(20) };
        return new SynologyDsm62Adapter(http, c, tcp ?? new TcpProbe());
    }

    /// <summary>A connection of its own per use; only a certificate of the NAS itself may be waved through, and only when the owner said so, and then only the one remembered (DECISIONS 11). No redirects: the password must only ever go to the address the owner typed.</summary>
    private static HttpMessageHandler Handler(NasConnection c)
    {
        var h = new SocketsHttpHandler { AllowAutoRedirect = false, ConnectTimeout = TimeSpan.FromSeconds(5), PooledConnectionLifetime = TimeSpan.FromSeconds(30) };
        if (c.Https && c.TrustOwnCert) h.SslOptions.RemoteCertificateValidationCallback = (_, certificate, _, _) => certificate is not null && c.Certificate.Check(NasCertificate.FingerprintOf(certificate));
        return h;
    }
}
