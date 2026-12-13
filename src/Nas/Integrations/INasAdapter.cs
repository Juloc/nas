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
}

/// <summary>The stable codes of what can go wrong with a NAS; each has a text in the texts files (I18N-02). None of them carries text from the NAS.</summary>
public static class NasErrors
{
    public const string Unreachable = "nas.unreachable", AuthFailed = "nas.auth_failed", TwoStep = "nas.two_step", Denied = "nas.denied",
        ApiUnsupported = "nas.api_unsupported", UnknownAnswer = "nas.unknown_answer", NotConfigured = "nas.not_configured";

    public static Error Of(string code, string message) => new(ErrorKind.Unavailable, code, message);
}

/// <summary>The waker (PLAN 5): sends the magic packet. The real one is milestone 2 (the JulOS agent); M1 has only <see cref="RecordingWaker"/>.</summary>
public interface IWaker
{
    Task<Result<None>> WakeAsync(string mac, string broadcast, CancellationToken ct);
}

/// <summary>A waker that sends nothing and remembers what it was asked (for the tests and until the JulOS agent's request exists).</summary>
public sealed class RecordingWaker : IWaker
{
    private readonly List<(string Mac, string Broadcast)> _calls = [];

    public IReadOnlyList<(string Mac, string Broadcast)> Calls { get { lock (_calls) return [.. _calls]; } }

    public Task<Result<None>> WakeAsync(string mac, string broadcast, CancellationToken ct)
    {
        lock (_calls) _calls.Add((mac, broadcast));
        return Task.FromResult<Result<None>>(new None());
    }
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
