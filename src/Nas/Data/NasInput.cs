using System.Net;
using System.Text.RegularExpressions;
using Base.Core;

namespace Nas;

/// <summary>What the settings forms check, once, for the page and for the service: every wrong field is named at once (FORM-02).</summary>
public static partial class NasInput
{
    [GeneratedRegex(@"^[0-9a-f]{2}(:[0-9a-f]{2}){5}$")]
    private static partial Regex MacPattern();

    [GeneratedRegex(@"^[A-Za-z0-9]([A-Za-z0-9-]{0,61}[A-Za-z0-9])?(\.[A-Za-z0-9]([A-Za-z0-9-]{0,61}[A-Za-z0-9])?)*$")]
    private static partial Regex HostPattern();

    [GeneratedRegex(@"^[^\s/\\:*?""<>|]{1,80}$")]
    private static partial Regex SharePattern();

    [GeneratedRegex(@"^[A-Za-z0-9._:-]{1,80}$")]
    private static partial Regex PersonPattern();

    [GeneratedRegex(@"^[A-Za-z0-9._-]{1,32}$")]
    private static partial Regex TargetPattern();

    /// <summary>A host name or an IPv4 or IPv6 address and nothing else: no scheme, path, port or credentials, so the app can only talk to a machine, never to a made-up address.</summary>
    public static bool IsHost(string s) => s.Length is > 0 and <= 253 && (IPAddress.TryParse(s, out _) || HostPattern().IsMatch(s));

    /// <summary>A MAC address as six pairs; written with ":" or "-", stored lower case with ":".</summary>
    public static string? NormalizeMac(string s)
    {
        var t = s.Trim().ToLowerInvariant().Replace('-', ':');
        return MacPattern().IsMatch(t) ? t : null;
    }

    public static string[] ParseShares(string text) =>
        [.. text.Split(['\n', '\r', ',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct(StringComparer.Ordinal)];

    /// <summary>
    /// A client address as the app compares it: an IP address in its plain form (an IPv4 address inside an IPv6 one is the IPv4 address), or null when the text is no IP address. DSM may name a client by host name in "from"; such a value never matches the list.
    /// </summary>
    public static string? NormalizeClient(string s)
    {
        if (!IPAddress.TryParse(s.Trim(), out var ip)) return null;
        return (ip.IsIPv4MappedToIPv6 ? ip.MapToIPv4() : ip).ToString();
    }

    /// <summary>The id of a JulOS machine as the hub writes it: a UUID, stored in lower case.</summary>
    public static string? NormalizeHostId(string s) => s.Length == 36 && Guid.TryParse(s, out var g) ? g.ToString("D") : null;

    public sealed record Place(string Address, string Mac, string Broadcast, int DsmPort, bool DsmHttps, bool TrustOwnCert, string[] Shares, string[] PermanentClients,
        string JulosHost = "", string JulosPerson = "", string WolTarget = "nas");

    /// <summary>The area "NAS": an empty address, MAC or broadcast is allowed (not set yet); a given one must be valid.</summary>
    public static (Place Value, Validator Check) CleanPlace(string? address, string? mac, string? broadcast, int? port, bool https, bool trust, string? shares, string? permanentClients = null,
        string? julosHost = null, string? julosPerson = null, string? wolTarget = null)
    {
        var v = new Validator();
        var a = v.OptionalText("address", address, 253);
        if (a.Length > 0 && !IsHost(a)) v.Fail("address", Validator.NotValid);
        var m = v.OptionalText("mac", mac, 17);
        if (m.Length > 0) { if (NormalizeMac(m) is { } ok) m = ok; else v.Fail("mac", Validator.NotValid); }
        var b = v.OptionalText("broadcast", broadcast, 45);
        if (b.Length > 0 && (!IPAddress.TryParse(b, out var ip) || ip.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork)) v.Fail("broadcast", Validator.NotValid);
        var p = v.Int("dsm_port", port, 1, 65535);
        var list = ParseShares(shares ?? "");
        if (list.Length > 20 || list.Any(s => !SharePattern().IsMatch(s))) v.Fail("shares", Validator.NotValid);
        var clients = ParseShares(permanentClients ?? "").Select(NormalizeClient).ToList();
        if (clients.Count > 20 || clients.Any(c => c is null)) v.Fail("permanent_clients", Validator.NotValid);
        // the waker (PLAN 5): the machine of the JulOS host agent, the person it belongs to, the target name in the agent's permission file; each may be empty (no waker yet), a given one must be valid
        var host = v.OptionalText("julos_host", julosHost, 36);
        if (host.Length > 0) { if (NormalizeHostId(host) is { } id) host = id; else v.Fail("julos_host", Validator.NotValid); }
        var person = v.OptionalText("julos_person", julosPerson, 80);
        if (person.Length > 0 && !PersonPattern().IsMatch(person)) v.Fail("julos_person", Validator.NotValid);
        var target = v.OptionalText("wol_target", wolTarget, 32);
        if (target.Length > 0 && !TargetPattern().IsMatch(target)) v.Fail("wol_target", Validator.NotValid);
        return (new Place(a, m, b, p, https, trust, list, [.. clients.OfType<string>().Distinct()], host, person, target), v);
    }

    public sealed record Access(string AccountName, string? NewPassword);

    /// <summary>The area "Zugang": the account name (required once a password is stored), and a password that is only taken when the field is filled (write-only).</summary>
    public static (Access Value, Validator Check) CleanAccess(string? accountName, string? password)
    {
        var v = new Validator();
        var name = v.OptionalText("account", accountName, 64);
        string? pw = null;
        if (!string.IsNullOrEmpty(password))
        {
            if (password.Length > 200 || password.Any(char.IsControl)) v.Fail("password", Validator.NotValid);
            else pw = password;
            if (name.Length == 0) v.Fail("account", Validator.Required);
        }
        return (new Access(name, pw), v);
    }
}
