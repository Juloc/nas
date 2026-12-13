using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Base.Accounts;
using Base.Core;
using Base.Service;
using Base.Web;

namespace Nas;

/// <summary>The one connection to the hub as this app holds it: where to call, the key (never shown, never logged) and the rights the connect granted.</summary>
public sealed record HubLink(string Base, string Key, IReadOnlyList<string> Scopes)
{
    public override string ToString() => $"HubLink {{ Base = {Base}, Key = ***, Scopes = {string.Join(' ', Scopes)} }}";
}

/// <summary>Where the waker gets the hub connection from: a seam, so a test needs no hub.</summary>
public interface IHubLinkSource
{
    /// <summary>The hub connection, or null when this app is not connected to a hub (or the stored key is not the connection's key).</summary>
    Task<HubLink?> GetAsync(CancellationToken ct);
}

/// <summary>The hub connection of the base (<c>/settings/connect</c>): the hub's address and key, with the rights the connect granted (<see cref="HubRights.Agent"/> among them).</summary>
public sealed class HubLinkSource(HubKeyStore keys, AppConnections connections) : IHubLinkSource
{
    public async Task<HubLink?> GetAsync(CancellationToken ct)
    {
        var hub = await keys.GetAsync(ct);
        if (!hub.Complete) return null;
        return await connections.GetAsync(hub.Url!, ct) is { } c ? new HubLink(c.Base.TrimEnd('/'), c.Key, c.Scopes) : null;
    }
}

/// <summary>The scope name this app asks of the hub besides the sign-in (<c>BaseAppOptions.HubScopes</c>): the right to send requests to the host agent.</summary>
public static class HubRights
{
    public const string Agent = "agent";
}

/// <summary>The one HTTP client of the waker: no redirect (the hub's key goes only where it was given), no proxy, no cookie, short times. Kept apart so a test hands in a handler.</summary>
public sealed class JulosHttp(HttpClient client)
{
    public HttpClient Client { get; } = client;

    public static JulosHttp Create() => new(new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false, UseProxy = false, UseCookies = false, ConnectTimeout = TimeSpan.FromSeconds(5) }, disposeHandler: true) { Timeout = TimeSpan.FromSeconds(15) });
}

/// <summary>
/// The waker of milestone 2 (PLAN 5): asks the JulOS host agent on the server to send the Wake-on-LAN packet, through the hub's agent door (<c>POST /api/agent/v1/hosts/{id}/request</c>, JulOS docs/AGENT-DOOR.md) with the hub key as
/// Bearer. Without the hub connection or the machine, person and target it sends nothing and says <see cref="NasErrors.NoWaker"/> like <see cref="NoWaker"/>. Every failure is an <see cref="Error"/> with a stable code
/// (the table in <see cref="Of"/>); what the hub or the agent wrote is never copied into an error, a history line or a log, and the key is only ever in the one header.
/// </summary>
public sealed class JulosAgentWaker(IHubLinkSource links, JulosHttp http) : IWaker
{
    private const int MaxAnswerBytes = 64 * 1024, AgentSeconds = 10;

    public async Task<Result<None>> WakeAsync(WakeTarget target, CancellationToken ct)
    {
        if (target.HostId.Length == 0 || target.Person.Length == 0 || target.Target.Length == 0) return NoWaker.Error;
        var link = await links.GetAsync(ct);
        if (link is null) return NoWaker.Error;
        if (!link.Scopes.Contains(HubRights.Agent, StringComparer.Ordinal)) return Of(NasErrors.NoAgentRight);
        if (!Uri.TryCreate(link.Base + "/api/agent/v1/hosts/" + Uri.EscapeDataString(target.HostId) + "/request", UriKind.Absolute, out var url) || !Allowed(url)) return Of(NasErrors.HubUnreachable);

        using var request = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(JsonSerializer.Serialize(new { method = "POST", path = "/v1/host/wol", body = new { target = target.Target }, timeout = AgentSeconds }), Encoding.UTF8, "application/json"),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", link.Key);
        request.Headers.TryAddWithoutValidation("X-JulOS-Person", target.Person);
        try
        {
            using var response = await http.Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            var text = await ReadAsync(response, ct);
            return response.IsSuccessStatusCode ? Judge(text) : Of(CodeOf((int)response.StatusCode, text));
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or IOException or InvalidDataException && !ct.IsCancellationRequested) { return Of(NasErrors.HubUnreachable); }
    }

    /// <summary>https anywhere the owner's hub is; plain http only to this machine, a private address or a name without a dot (the base's own rule for the hub address, here once more before the key leaves).</summary>
    private static bool Allowed(Uri url)
    {
        if (url.Scheme == Uri.UriSchemeHttps) return true;
        if (url.Scheme != Uri.UriSchemeHttp) return false;
        var host = url.Host.Trim('[', ']');
        if (host.Equals("localhost", StringComparison.OrdinalIgnoreCase) || !host.Contains('.') && !IPAddress.TryParse(host, out _)) return true;
        if (!IPAddress.TryParse(host, out var ip)) return false;
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        if (IPAddress.IsLoopback(ip)) return true;
        var b = ip.GetAddressBytes();
        return ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork && (b[0] == 10 || b[0] == 172 && b[1] is >= 16 and <= 31 || b[0] == 192 && b[1] == 168);
    }

    private static async Task<string> ReadAsync(HttpResponseMessage response, CancellationToken ct)
    {
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        using var buffer = new MemoryStream();
        var chunk = new byte[4096];
        int n;
        while ((n = await stream.ReadAsync(chunk, ct)) > 0)
        {
            buffer.Write(chunk, 0, n);
            if (buffer.Length > MaxAnswerBytes) throw new InvalidDataException("too large");
        }
        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    /// <summary>The hub answered 200: the agent's own status and body are inside. Only <c>{"status":200,"body":{"sent":true}}</c> is a wake that was sent.</summary>
    private static Result<None> Judge(string text)
    {
        try
        {
            using var doc = JsonDocument.Parse(text);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("status", out var status) || status.ValueKind != JsonValueKind.Number || !status.TryGetInt32(out var code)) return Of(NasErrors.UnknownAnswer);
            if (code == 403) return Of(NasErrors.WakerRefused);
            if (code == 429) return Of(NasErrors.WakerBusy);
            var sent = root.TryGetProperty("body", out var body) && body.ValueKind == JsonValueKind.Object && body.TryGetProperty("sent", out var s) && s.ValueKind == JsonValueKind.True;
            return code == 200 && sent ? new None() : Of(NasErrors.WakerFailed);
        }
        catch (JsonException) { return Of(NasErrors.UnknownAnswer); }
    }

    /// <summary>The hub's error table (AGENT-DOOR.md): status and the code in <c>{"error":{"code"}}</c>; an unknown combination is a wrong answer.</summary>
    private static string CodeOf(int status, string text)
    {
        string? word = null;
        try
        {
            using var doc = JsonDocument.Parse(text);
            if (doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("error", out var e) && e.ValueKind == JsonValueKind.Object && e.TryGetProperty("code", out var c) && c.ValueKind == JsonValueKind.String) word = c.GetString();
        }
        catch (JsonException) { /* no code: the status alone decides */ }
        return status switch
        {
            401 => NasErrors.HubDenied,
            404 => NasErrors.HostNotFound,
            409 => word == "no_agent" ? NasErrors.NoAgent : NasErrors.AgentOffline,
            429 => NasErrors.HubBusy,
            502 => NasErrors.AgentBadAnswer,
            504 => NasErrors.AgentTimeout,
            _ => NasErrors.UnknownAnswer,
        };
    }

    private static Error Of(string code) => NasErrors.Of(code, "The wake could not be sent.");
}
