using Base.Accounts;
using Base.Service;
using Base.Ui;
using Base.Web.Settings;

namespace Nas;

/// <summary>The area "NAS": where the NAS is (address, MAC, broadcast, DSM port, shares) and the waker; saving also sets the Wake-on-LAN target on the host agent. Only base's standard form parts; an administrator only.</summary>
[Page(Address, BasePermissions.Settings, MaxBody = 4096)]
public sealed class NasPlacePage(ReadNasSettings read, SaveNasPlace save, SetNasWolTarget setTarget) : Page
{
    public const string Address = "/settings/nas";

    private NasConfig _cfg = null!;

    public override async ValueTask Load(PageContext c)
    {
        var r = await c.Run(read, default);
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _cfg = r.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        int? port = int.TryParse(form.Get("dsm_port"), out var p) ? p : null;
        var result = await c.Run(save, new NasPlaceInput(form.Get("address"), form.Get("mac"), form.Get("broadcast"), port, form.Get("dsm_https") == "1", form.Get("trust_own_cert") == "1", form.Get("shares"), form.Get("permanent_clients"), form.Get("julos_host"), form.Get("julos_person"), form.Get("wol_target")));
        if (!result.Ok) return PageResult.From(result.Error!);
        // the place is saved; now the host agent learns the Wake-on-LAN target, so no line is written on the server by hand. A refusal shows on the form, the values stay saved.
        var target = await c.Run(setTarget, default);
        return target.Ok ? PageResult.Redirect(Address, "hint.nas_saved") : PageResult.From(target.Error!);
    }

    public override void Define(PageBody page)
    {
        const string id = "nas-place";
        page.Title("nas.title").Layout("narrow stack").Back("/settings");
        page.Add(new Card("nas.place",
            new Form(Address,
                new FormControl("address", "nas.address", Form, ControlKind.Text, 253, _cfg.Address).Hint("nas.address_hint").Raw().Hints("off"),
                new FormControl("mac", "nas.mac", Form, ControlKind.Text, 17, _cfg.Mac).Hint("nas.mac_hint").Raw().Hints("off"),
                new FormControl("broadcast", "nas.broadcast", Form, ControlKind.Text, 45, _cfg.Broadcast).Hint("nas.broadcast_hint").Raw().Hints("off", "decimal"),
                new FormControl("dsm_port", "nas.dsm_port", Form, ControlKind.Number, 5, _cfg.DsmPort.ToString()).Range("1", "65535").Hint("nas.dsm_port_hint"),
                new FormSwitch("dsm_https", "nas.https", Form, _cfg.DsmHttps, "nas.https_hint"),
                new FormSwitch("trust_own_cert", "nas.trust_cert", Form, _cfg.TrustOwnCert, "nas.trust_cert_hint"),
                new FormControl("shares", "nas.shares", Form, ControlKind.Multiline, 2000, string.Join('\n', _cfg.Shares)).Hint("nas.shares_hint"),
                new FormControl("permanent_clients", "nas.permanent", Form, ControlKind.Multiline, 1000, string.Join('\n', _cfg.PermanentClients)).Hint("nas.permanent_hint"),
                new FormControl("julos_host", "nas.julos_host", Form, ControlKind.Text, 36, _cfg.JulosHost).Hint("nas.julos_host_hint").Raw().Hints("off"),
                new FormControl("julos_person", "nas.julos_person", Form, ControlKind.Text, 80, _cfg.JulosPerson).Hint("nas.julos_person_hint").Raw().Hints("off"),
                new FormControl("wol_target", "nas.wol_target", Form, ControlKind.Text, 32, _cfg.WolTarget).Hint("nas.wol_target_hint").Raw().Hints("off")) { Id = id }));
        page.Add(new ActionBar(null, null, new LinkButton("/settings", "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, new Button("common.save") { FormId = id, IconName = Ic.Check }) { Pill = true, ShowOnChangeOf = id });
    }
}
