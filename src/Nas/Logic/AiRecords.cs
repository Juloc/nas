using System.Globalization;
using System.Text.Json.Nodes;

namespace Nas;

/// <summary>What the base keeps of a change an AI made (TOOL-06): the fields a person needs to see, before and after, and the whole row of a deleted window. Never a password (<see cref="NasConfig"/> holds none).</summary>
public static class AiRecords
{
    public const string WindowEntity = "window", RuleEntity = "rule", LeaseEntity = "lease", NasEntity = "nas";

    /// <summary>The id of the one NAS row in a record.</summary>
    public const string NasId = "1";

    private static JsonArray Days(int mask) => new([.. Enumerable.Range(1, 7).Where(n => (mask & 1 << (n - 1)) != 0).Select(n => (JsonNode)n.ToString(CultureInfo.InvariantCulture))]);
    private static JsonArray List(IEnumerable<string> items) => new([.. items.Select(s => (JsonNode)s)]);

    public static JsonObject Window(string label, int days, int from, int to) => new() { ["label"] = label, ["days"] = Days(days), ["from"] = NasInput.FormatTime(from), ["to"] = NasInput.FormatTime(to) };
    public static JsonObject Window(WindowRow w) => Window(w.Label, w.Days, w.FromMin, w.ToMin);
    public static JsonObject Window(NasInput.Window w) => Window(w.Label, w.Days, w.FromMin, w.ToMin);

    /// <summary>The window an archived row describes, checked like a typed one, or null when it cannot be read.</summary>
    public static NasInput.Window? WindowFrom(string json)
    {
        try
        {
            if (JsonNode.Parse(json) is not JsonObject row || row["days"] is not JsonArray days) return null;
            var (w, check) = NasInput.CleanWindow((string?)row["label"], [.. days.Select(d => (string)d!)], (string?)row["from"], (string?)row["to"]);
            return check.Error is null ? w : null;
        }
        catch (Exception e) when (e is System.Text.Json.JsonException or InvalidOperationException) { return null; }
    }

    public static JsonObject Rule(string kind, int every, int from, int to, int minutes, int max) =>
        new() { ["kind"] = kind, ["every"] = every, ["hoursFrom"] = NasInput.FormatTime(from), ["hoursTo"] = NasInput.FormatTime(to), ["leaseMinutes"] = minutes, ["leaseMax"] = max };

    public static JsonObject Rule(RuleRow r) => Rule(r.Kind, r.EveryMinutes, r.HoursFrom, r.HoursTo, r.LeaseMinutes, r.LeaseMax);

    /// <summary>The rule of <paramref name="app"/> an archived row describes, checked like a new one, or null when it cannot be read.</summary>
    public static NasInput.Rule? RuleFrom(string app, string json)
    {
        try
        {
            if (JsonNode.Parse(json) is not JsonObject row) return null;
            var (r, check) = NasInput.CleanRule(app, (string?)row["kind"], (int?)row["every"], (string?)row["hoursFrom"], (string?)row["hoursTo"], (int?)row["leaseMinutes"], (int?)row["leaseMax"], isNew: true);
            return check.Error is null ? r : null;
        }
        catch (Exception e) when (e is System.Text.Json.JsonException or InvalidOperationException or FormatException) { return null; }
    }

    public static JsonObject Lease(Lease l) => new() { ["app"] = l.App, ["person"] = l.Person, ["until"] = l.Until.ToString("o") };

    public static JsonObject Care(int from, int to) => new() { ["from"] = NasInput.FormatTime(from), ["to"] = NasInput.FormatTime(to) };

    /// <summary>Today's quick choices and the switch.</summary>
    public static JsonObject Choices(NasConfig c) =>
        new() { ["stayUntil"] = c.StayUntil?.ToString("o"), ["skipDate"] = c.SkipDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), ["automatics"] = c.Automatics };

    public static JsonObject Place(NasConfig c) => new()
    {
        ["address"] = c.Address, ["mac"] = c.Mac, ["broadcast"] = c.Broadcast, ["dsmPort"] = c.DsmPort, ["dsmHttps"] = c.DsmHttps, ["trustOwnCert"] = c.TrustOwnCert, ["shares"] = List(c.Shares),
        ["permanentClients"] = List(c.PermanentClients), ["julosHost"] = c.JulosHost, ["wolTarget"] = c.WolTarget,
    };
}
