using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Nas;

/// <summary>
/// The certificate of the NAS over one connection (only where its own certificate is accepted): with nothing remembered the first one shown is remembered, the same one passes, another one ends the handshake, so nothing is sent over it.
/// <see cref="Check"/> runs inside the handshake; <see cref="SaveAsync"/> writes down afterwards what is new.
/// </summary>
public sealed class NasCertificate(string pin = "", bool refusedBefore = false, Func<string, string, CancellationToken, Task>? save = null)
{
    private readonly object _gate = new();
    private string _pin = pin;
    private bool _write;

    /// <summary>The fingerprint of a certificate that was refused over this connection, or null.</summary>
    public string? Refused { get; private set; }

    /// <summary>"SHA256:" and the SHA-256 of the certificate as hex with colons, the form <c>openssl x509 -fingerprint -sha256</c> prints.</summary>
    public static string FingerprintOf(X509Certificate certificate) => "SHA256:" + string.Join(':', certificate.GetCertHash(HashAlgorithmName.SHA256).Select(b => b.ToString("X2")));

    public bool Check(string fingerprint)
    {
        lock (_gate)
        {
            if (_pin.Length == 0) { _pin = fingerprint; _write = true; }
            if (_pin != fingerprint) { Refused = fingerprint; _write = true; return false; }
            // the remembered one is back: a refusal noted earlier is over
            if (refusedBefore) { refusedBefore = false; _write = true; }
            Refused = null;
            return true;
        }
    }

    /// <summary>Writes the remembered fingerprint and the refused one, when the last handshake changed something.</summary>
    public Task SaveAsync(CancellationToken ct)
    {
        string pinNow, seen;
        lock (_gate)
        {
            if (!_write || save is null) return Task.CompletedTask;
            (_write, pinNow, seen) = (false, _pin, Refused ?? "");
        }
        return save(pinNow, seen, ct);
    }
}
