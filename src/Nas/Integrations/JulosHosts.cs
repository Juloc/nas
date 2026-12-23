using System.Net.Http.Headers;
using System.Text.Json;
using Base.Web.Net;

namespace Nas;

/// <summary>One machine of the person's list at the hub; only one with an agent (<paramref name="HasAgent"/>) can send a wake.</summary>
public sealed record JulosMachine(string Id, string Name, bool HasAgent);

/// <summary>Whether the list could be read, and if not, why: what the person has to do differs.</summary>
public enum MachineState { Listed, NoHub, NoSub, NoRight, Unreadable }

public sealed record MachineList(MachineState State, IReadOnlyList<JulosMachine> Machines)
{
    public static MachineList Failed(MachineState state) => new(state, []);
}

/// <summary>The machines of a person at the hub: a seam, so a test needs no hub.</summary>
public interface IJulosHosts
{
    Task<MachineList> ReadAsync(string personSub, CancellationToken ct);
}

/// <summary>
/// Reads the hub's hosts door (<c>GET /api/hosts/v1</c>, JulOS docs/HOSTS-DOOR.md) with the hub key as Bearer and the person's sub in <c>X-JulOS-Person</c>, through the waker's HTTP client, outbound guard and size limit, and waits at
/// most <see cref="Wait"/>. Every failure is a state, never a text of the other side; the key and the sub are only ever in their headers.
/// </summary>
public sealed class JulosHosts(IHubLinkSource links, JulosHttp http) : IJulosHosts
{
    /// <summary>The longest a page or a save waits for the hub.</summary>
    public static readonly TimeSpan Wait = TimeSpan.FromSeconds(3);

    /// <summary>The hub keeps at most 20 machines per person; more than this is not its answer.</summary>
    private const int MaxMachines = 50, MaxName = 100;

    public async Task<MachineList> ReadAsync(string personSub, CancellationToken ct)
    {
        var link = await links.GetAsync(ct);
        if (link is null) return MachineList.Failed(MachineState.NoHub);
        if (!link.Scopes.Contains(HubRights.Hosts, StringComparer.Ordinal)) return MachineList.Failed(MachineState.NoRight);
        if (!Outbound.CheckAddress(link.Base, JulosHttp.Rules).Ok || !Uri.TryCreate(link.Base + "/api/hosts/v1", UriKind.Absolute, out var url)) return MachineList.Failed(MachineState.Unreadable);

        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", link.Key);
        request.Headers.TryAddWithoutValidation("X-JulOS-Person", personSub);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(Wait);
        try
        {
            using var response = await http.Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit.Token);
            return response.IsSuccessStatusCode ? Parse(await JulosAgentWaker.ReadAsync(response, limit.Token)) : MachineList.Failed(MachineState.Unreadable);
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException or IOException or InvalidDataException && !ct.IsCancellationRequested) { return MachineList.Failed(MachineState.Unreadable); }
    }

    /// <summary><c>{"hosts":[{"id","name","agent":{...}|null}]}</c>. An entry without an id (a UUID) or a name is left out; anything else than that shape is not readable.</summary>
    public static MachineList Parse(string text)
    {
        try
        {
            using var doc = JsonDocument.Parse(text);
            if (doc.RootElement.ValueKind != JsonValueKind.Object || !doc.RootElement.TryGetProperty("hosts", out var hosts) || hosts.ValueKind != JsonValueKind.Array) return MachineList.Failed(MachineState.Unreadable);
            var found = new List<JulosMachine>();
            foreach (var h in hosts.EnumerateArray().Take(MaxMachines))
            {
                if (h.ValueKind != JsonValueKind.Object || Word(h, "id") is not { } raw || NasInput.NormalizeHostId(raw) is not { } id || Word(h, "name") is not { Length: > 0 } name) continue;
                found.Add(new JulosMachine(id, name.Length > MaxName ? name[..MaxName] : name, h.TryGetProperty("agent", out var a) && a.ValueKind == JsonValueKind.Object));
            }
            return new MachineList(MachineState.Listed, found);
        }
        catch (JsonException) { return MachineList.Failed(MachineState.Unreadable); }
    }

    private static string? Word(JsonElement o, string name) => o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}
