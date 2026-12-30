using Base.Core;
using Base.Service;

namespace Nas;

/// <summary>What an adapter can do (PLAN 3): wake on LAN is the waker's job, so this only says whether the NAS wants it; whether the NAS can be shut down over its API; whether it can tell its health.</summary>
public sealed record NasCaps(bool Wol, bool SleepByApi, bool Facts);

/// <summary>The answer of a probe: the SMB port and the NAS's management port, each open or not. Only both open count as reachable; one of two means it is starting or stopping.</summary>
public sealed record ProbeResult(bool Smb, bool Dsm)
{
    public bool Reachable => Smb && Dsm;
}

/// <summary>
/// One kind of NAS (PLAN 3). The rest of the app never knows which kind it talks to. An answer that is missing or not understood is an <see cref="Error"/> with a stable code (<see cref="NasErrors"/>), never an exception and never text
/// of the NAS: the caller treats every error as "stay awake" (DECISIONS 2).
/// </summary>
public interface INasAdapter
{
    NasCaps Caps { get; }

    /// <summary>Is it up? Only a TCP connect to the SMB port and the management port, 2 s each, never a login and never anything that could wake it.</summary>
    Task<ProbeResult> ProbeAsync(CancellationToken ct);

    /// <summary>Logs in, reads system, storage, disks and connections, logs out.</summary>
    Task<Result<NasFacts>> FactsAsync(CancellationToken ct);

    /// <summary>Logs in, asks the NAS to shut down, logs out. The caller has done every check before (the sleep decision and the re-check).</summary>
    Task<Result<None>> SleepAsync(CancellationToken ct);

    /// <summary>"Verbindung prüfen": a login and a logout, and a read that only an administrator may make.</summary>
    Task<Result<None>> CheckAsync(CancellationToken ct);

    /// <summary>
    /// Makes or renews the backup target (STATE 3b): the user and the shared folder of <paramref name="request"/>, the folder read-write for that user, an explicit deny for that user on every other share, SFTP on at its current port. Answers the SFTP port.
    /// A user or folder that is on the NAS while the app has no record of making it (<see cref="BackupTargetRequest.Known"/> false) is the owner's own: it is refused with <see cref="NasErrors.BackupNameTaken"/> and nothing is changed.
    /// <paramref name="claim"/> runs once the names are checked and before the first change, so the app has written down what it is about to make even when a later step fails.
    /// </summary>
    Task<Result<int>> EnsureBackupTargetAsync(BackupTargetRequest request, Func<CancellationToken, Task> claim, CancellationToken ct);
}

/// <summary>What the backup target needs: the names, the share whose volume holds the folder (the first configured share), the new password (only ever sent in a POST body) and whether the app made the target before.</summary>
public sealed record BackupTargetRequest(string User, string Folder, string FirstShare, NasSecret Password, bool Known);

/// <summary>The stable codes of what can go wrong with a NAS; each has a text in the texts files (I18N-02). None of them carries text from the NAS.</summary>
public static class NasErrors
{
    public const string Unreachable = "nas.unreachable", AuthFailed = "nas.auth_failed", TwoStep = "nas.two_step", Denied = "nas.denied",
        ApiUnsupported = "nas.api_unsupported", UnknownAnswer = "nas.unknown_answer", NotConfigured = "nas.not_configured", NoWaker = "nas.no_waker",
        // the waker through the hub (PLAN 5): what can go wrong between this app, the hub, the host agent and the packet
        NoAgentRight = "nas.no_agent_right", HubDenied = "nas.hub_denied", HubUnreachable = "nas.hub_unreachable", HubBusy = "nas.hub_busy", HostsUnreadable = "nas.hosts_unreadable", HostNotFound = "nas.host_not_found", UnknownPerson = "nas.unknown_person",
        NoAgent = "nas.no_agent", AgentOffline = "nas.agent_offline", AgentBadAnswer = "nas.agent_bad_answer", AgentTimeout = "nas.agent_timeout",
        WakerRefused = "nas.waker_refused", WakerBusy = "nas.waker_busy", WakerFailed = "nas.waker_failed",
        // the own Wake-on-LAN target on the agent (agent 0.14.2): a fifth target, a MAC or broadcast the agent refuses, an agent too old for it
        WolTooMany = "nas.wol_too_many", WolInvalid = "nas.wol_invalid", AgentTooOld = "nas.agent_too_old",
        // the backup target (STATE 3b): the NAS is asleep (the caller takes a nas.wake lease first), the user or folder is the owner's own, no volume to put the folder on, the SSH host key could not be read
        Asleep = "nas.asleep", BackupNameTaken = "nas.backup_name_taken", BackupNoVolume = "nas.backup_no_volume", HostKeyFailed = "nas.host_key_failed",
        // the certificate of the NAS is not the remembered one (nothing was sent), and the one the question showed is not the one seen last any more
        CertificateChanged = "nas.certificate_changed", CertificateMoved = "nas.certificate_moved";

    public static Error Of(string code, string message) => new(ErrorKind.Unavailable, code, message);
}

/// <summary>Where a wake goes (PLAN 5): the machine at the hub that runs the host agent, the person it belongs to, and the name of the Wake-on-LAN target in the agent's permission file. The MAC address is the agent's, not ours.</summary>
public sealed record WakeTarget(string HostId, string Person, string Target);

/// <summary>The waker (PLAN 5): sends the magic packet. <see cref="JulosAgentWaker"/> asks the JulOS host agent; <see cref="NoWaker"/> says there is none. A failure is an <see cref="Error"/> with a stable code, never a text of the other side.</summary>
public interface IWaker
{
    Task<Result<None>> WakeAsync(WakeTarget target, CancellationToken ct);

    /// <summary>Makes the target known to the sender of the packet (its MAC and broadcast), so no line is written by hand: "set", or "fixed" when a hand line of that name already stands and wins.</summary>
    Task<Result<string>> SetTargetAsync(WakeTarget target, string mac, string broadcast, CancellationToken ct);
}

/// <summary>
/// The waker when none is set up: it never pretends to wake anything. It answers with the error <see cref="NasErrors.NoWaker"/> ("kein Wecker eingerichtet"). <see cref="JulosAgentWaker"/> answers with the same error while the hub or the
/// machine is not set. A test uses its own fake that records.
/// </summary>
public sealed class NoWaker : IWaker
{
    public static Error Error => NasErrors.Of(NasErrors.NoWaker, "No waker is set up.");

    public Task<Result<None>> WakeAsync(WakeTarget target, CancellationToken ct) => Task.FromResult<Result<None>>(Error);

    public Task<Result<string>> SetTargetAsync(WakeTarget target, string mac, string broadcast, CancellationToken ct) => Task.FromResult<Result<string>>(Error);
}

/// <summary>A TCP connect with a time limit, behind an interface so a test needs no network.</summary>
public interface ITcpProbe
{
    Task<bool> CanConnectAsync(string host, int port, TimeSpan timeout, CancellationToken ct);
}

public sealed class TcpProbe : ITcpProbe
{
    public async Task<bool> CanConnectAsync(string host, int port, TimeSpan timeout, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(timeout);
        try
        {
            using var client = new System.Net.Sockets.TcpClient();
            await client.ConnectAsync(host, port, limit.Token);
            return true;
        }
        catch (Exception e) when (e is System.Net.Sockets.SocketException or OperationCanceledException or IOException or ObjectDisposedException) { ct.ThrowIfCancellationRequested(); return false; }
    }
}
