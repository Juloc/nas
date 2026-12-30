using Base.Accounts;
using Base.Core;
using Base.Service;
using Base.Web.Settings;

namespace Nas;

/// <summary>
/// The answer "yes" to the question about a changed certificate: the fingerprint the question showed becomes the remembered one. It is refused when another certificate was seen meanwhile, so the person is asked again. The password goes to whoever
/// holds this certificate, so the step needs the confirming press (AUTH-15). An administrator only.
/// </summary>
[NoTool("whom the password of the NAS goes to is decided by the owner")]
public sealed class TrustNasCertificate(TimeProvider clock) : Service<string, None>
{
    public const string Purpose = "nas.trust_certificate";

    public override ServiceInfo Info => new(Op.Write, BasePermissions.Settings, Area.Admin) { StepUp = Purpose };

    protected override async ValueTask<Result<None>> Run(Call<string> c)
    {
        if (!await NasStore.TrustCertificateAsync(c.Tx, c.In, c.Ct))
            return new Error(ErrorKind.Conflict, NasErrors.CertificateMoved, "The NAS has shown another certificate since.");
        await NasStore.AddEventAsync(c.Tx, clock.GetUtcNow(), "settings", "nas", c.Caller.Name, "certificate", c.Ct);
        return new None();
    }
}
