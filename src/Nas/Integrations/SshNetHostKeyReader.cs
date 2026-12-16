using System.Security.Cryptography;
using Base.Core;
using Renci.SshNet;

namespace Nas;

/// <summary>The host key an SSH server showed: its algorithm (<c>ssh-ed25519</c>, <c>ssh-rsa</c>, ...) and its SHA-256 fingerprint as <c>SHA256:&lt;base64 without padding&gt;</c>, the form <c>ssh-keygen -l</c> prints.</summary>
public sealed record HostKey(string Algorithm, string Fingerprint)
{
    /// <summary>The one text the door hands out: <c>"&lt;algorithm&gt; SHA256:..."</c>.</summary>
    public string Display => Algorithm + " " + Fingerprint;

    /// <summary>The key's own type: SSH.NET names an RSA key by the signature it agreed on (<c>rsa-sha2-256</c>, <c>rsa-sha2-512</c>), while the key and its fingerprint are those of <c>ssh-rsa</c>, as <c>ssh-keygen -l</c> and known_hosts say.</summary>
    public static string AlgorithmOf(string name) => name is "rsa-sha2-256" or "rsa-sha2-512" ? "ssh-rsa" : name;

    public static string FingerprintOf(byte[] key) => "SHA256:" + Convert.ToBase64String(SHA256.HashData(key)).TrimEnd('=');
}

/// <summary>Reads the SSH host key of a server, behind an interface so a test needs no network. A failure is an <see cref="Error"/> with a code of <see cref="NasErrors"/>, never a text of the library.</summary>
public interface IHostKeyReader
{
    Task<Result<HostKey>> ReadAsync(string address, int port, CancellationToken ct);
}

/// <summary>
/// Reads the host key with SSH.NET (decision 27): connects, and in the host key event takes the algorithm and the SHA-256 fingerprint and says "do not trust", so the connection ends right there; no account is tried and nothing logs in.
/// At most 10 seconds. The address is the one the owner typed for the NAS (a LAN address), so no outbound guard stands in front of it.
/// </summary>
public sealed class SshNetHostKeyReader : IHostKeyReader
{
    public static readonly TimeSpan Limit = TimeSpan.FromSeconds(10);

    public async Task<Result<HostKey>> ReadAsync(string address, int port, CancellationToken ct)
    {
        HostKey? seen = null;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(Limit);
        // no password and no key: the connection is cut by CanTrust = false before any sign-in; the name is only the SSH user field, which is never sent
        var info = new Renci.SshNet.ConnectionInfo(address, port, "nas-app-hostkey", new NoneAuthenticationMethod("nas-app-hostkey")) { Timeout = Limit };
        using var client = new SshClient(info);
        client.HostKeyReceived += (_, e) =>
        {
            seen = new HostKey(HostKey.AlgorithmOf(e.HostKeyName), HostKey.FingerprintOf(e.HostKey));
            e.CanTrust = false;
        };
        try { await client.ConnectAsync(limit.Token); }
        catch (Exception e) when (seen is null)
        {
            ct.ThrowIfCancellationRequested();
            var unreachable = e is OperationCanceledException or TimeoutException or System.Net.Sockets.SocketException || e.InnerException is System.Net.Sockets.SocketException;
            return unreachable
                ? NasErrors.Of(NasErrors.Unreachable, "The NAS did not answer on its SSH port.")
                : NasErrors.Of(NasErrors.HostKeyFailed, "The SSH host key of the NAS could not be read.");
        }
        catch (Exception) { /* the refusal of the key: the connect fails on purpose, the key is what we came for */ }
        return seen is { } key ? key : NasErrors.Of(NasErrors.HostKeyFailed, "The SSH host key of the NAS could not be read.");
    }
}
