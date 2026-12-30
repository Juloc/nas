using Base.Core;

namespace Nas;

/// <summary>
/// The row of the one NAS as the app reads it (migration 001). The sealed password is NOT here: only whether there is one (<see cref="HasPassword"/>), so no page, log or event can ever show it.
/// The loop gets the opened password separately (<see cref="NasSecret"/>) and only for the moment it logs in. The person's sub (<c>JulosPerson</c>) is in no answer of a tool.
/// </summary>
public sealed record NasConfig(
    string Kind, string Address, string Mac, string Broadcast, string[] Shares, int DsmPort, bool DsmHttps, bool TrustOwnCert,
    string AccountName, bool HasPassword, bool Automatics, int MinAwakeMinutes, int GraceMinutes, int DailyWakeCap,
    int CareFrom, int CareTo, DateOnly? SkipDate, DateTimeOffset? StayUntil, DateTimeOffset? AwakeSince, DateTimeOffset? LastActiveAt, string? LastError, string[] PermanentClients,
    string JulosHost = "", [property: System.Text.Json.Serialization.JsonIgnore] string JulosPerson = "", string WolTarget = "nas", DateTimeOffset? WakeSentAt = null, string WakeApp = "", string WakePerson = "", int TypicalWakeSeconds = 120, string LastReasons = "", DateTimeOffset? LastProbeAt = null, IReadOnlyList<ConnectionFact>? AwakeBy = null, string CertPin = "", string CertSeen = "")
{
    /// <summary>The columns <see cref="From"/> reads, in this order. The sealed password is never selected here.</summary>
    public const string Columns =
        "kind, address, mac, broadcast, shares, dsm_port, dsm_https, trust_own_cert, account_name, password_sealed is not null, automatics, min_awake_minutes, grace_minutes, daily_wake_cap, care_from, care_to, skip_date, stay_until, awake_since, last_active_at, last_error, permanent_clients, julos_host, julos_person, wol_target, wake_sent_at, wake_app, wake_person, typical_wake_seconds, last_reasons, last_probe_at, awake_by, cert_pin, cert_seen";

    public static NasConfig From(Npgsql.NpgsqlDataReader r) => new(
        r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetFieldValue<string[]>(4), r.GetInt32(5), r.GetBoolean(6), r.GetBoolean(7),
        r.GetString(8), r.GetBoolean(9), r.GetBoolean(10), r.GetInt32(11), r.GetInt32(12), r.GetInt32(13), r.GetInt32(14), r.GetInt32(15),
        r.IsDBNull(16) ? null : DateOnly.FromDateTime(r.GetFieldValue<DateTime>(16)), r.IsDBNull(17) ? null : r.GetFieldValue<DateTimeOffset>(17),
        r.IsDBNull(18) ? null : r.GetFieldValue<DateTimeOffset>(18), r.IsDBNull(19) ? null : r.GetFieldValue<DateTimeOffset>(19), r.IsDBNull(20) ? null : r.GetString(20), r.GetFieldValue<string[]>(21),
        r.GetString(22), r.GetString(23), r.GetString(24), r.IsDBNull(25) ? null : r.GetFieldValue<DateTimeOffset>(25), r.GetString(26), r.GetString(27), r.GetInt32(28), r.GetString(29), r.IsDBNull(30) ? null : r.GetFieldValue<DateTimeOffset>(30),
        System.Text.Json.JsonSerializer.Deserialize<List<ConnectionFact>>(r.GetString(31)) ?? [], r.GetString(32), r.GetString(33));

    /// <summary>Whether the app has what it needs to talk to the NAS at all: an address, an account and a password.</summary>
    public bool CanContact => Address.Length > 0 && AccountName.Length > 0 && HasPassword;

    /// <summary>Whether the JulOS host, the person it belongs to and the Wake-on-LAN target are all set: without them no wake is sent (the waker says so).</summary>
    public bool CanWake => JulosHost.Length > 0 && JulosPerson.Length > 0 && WolTarget.Length > 0;
}

/// <summary>
/// A password that never shows itself: its text is only reached by <see cref="Reveal"/>, and <c>ToString</c>, a log line or a serialisation says "***" (C-07, SEC-06).
/// </summary>
public sealed class NasSecret(string value)
{
    public string Reveal() => value;

    public override string ToString() => "***";
}

/// <summary>How the adapter reaches the NAS, with the opened password. Its text form never shows the password.</summary>
public sealed record NasConnection(string Address, int DsmPort, bool Https, bool TrustOwnCert, string AccountName, NasSecret Password, int SmbPort = 445)
{
    public Uri BaseUri => new($"{(Https ? "https" : "http")}://{(Address.Contains(':') && !Address.StartsWith('[') ? $"[{Address}]" : Address)}:{DsmPort}/");

    /// <summary>The remembered certificate of the NAS (used over https with its own certificate).</summary>
    public NasCertificate Certificate { get; init; } = new();

    public override string ToString() => $"NasConnection {{ Address = {Address}, DsmPort = {DsmPort}, Https = {Https}, AccountName = {AccountName}, Password = *** }}";
}
