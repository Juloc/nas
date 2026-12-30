using Base.Accounts;
using Base.Service;
using Base.Ui;
using Base.Web.Settings;

namespace Nas;

/// <summary>The question before another certificate of the NAS is trusted: base's confirm dialog with the remembered and the new fingerprint. Nothing to ask: on to the place of the NAS.</summary>
[Page(Address, BasePermissions.Settings, MaxBody = 4096)]
public sealed class NasCertificatePage(ReadNasSettings read, TrustNasCertificate trust) : Page
{
    public const string Address = "/settings/nas/certificate";

    private NasConfig _cfg = null!;

    public override async ValueTask Load(PageContext c)
    {
        var r = await c.Run(read, default);
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _cfg = r.Value;
        if (_cfg.CertSeen.Length == 0) c.Redirect(NasPlacePage.Address);
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var done = await c.Run(trust, form.Get("fingerprint") ?? "");
        return done.Ok ? PageResult.Redirect(NasAccessPage.Address, "hint.nas_certificate_saved") : PageResult.Again(done.Error!);
    }

    /// <summary>The line on the settings pages of the NAS that leads to the question; nothing while there is none.</summary>
    internal static IComponent[] Ask(NasConfig cfg) => cfg.CertSeen.Length == 0
        ? []
        : [new Notice("warn", new El(Tag.P, new T("nas.cert_changed")), new LinkButton(Address, "nas.cert_look", ButtonKind.Quiet) { IconName = Ic.Lock })];

    // a long fingerprint wraps between its pairs, never inside one (two of them are compared by eye): a space of no width after each colon
    private static string ByPairs(string fingerprint) => fingerprint.Replace(":", ":\u200B", StringComparison.Ordinal);

    public override void Define(PageBody page) =>
        page.Title("nas.cert_title").AddDialog(new ConfirmDialog("nas.cert_title",
            [new Muted("nas.cert_text"), new Muted(new Say("nas.cert_old", ("value", ByPairs(_cfg.CertPin)))), new Muted(new Say("nas.cert_new", ("value", ByPairs(_cfg.CertSeen))))],
            "nas.cert_trust", Address, NasPlacePage.Address, icon: Ic.Check, problem: Form.Problem)
        { Confirms = TrustNasCertificate.Purpose, Fields = [new HiddenField("fingerprint", _cfg.CertSeen)] });
}
