using Base.Accounts;
using Base.Service;
using Base.Ui;
using Base.Web.Settings;

namespace Nas;

/// <summary>The area "NAS": where the NAS is (address, MAC, broadcast, DSM port, shares) and the JulOS machine that wakes it, chosen from the person's machines; saving also sets the Wake-on-LAN target on the host agent. Only base's standard form parts; an administrator only.</summary>
// Budget: reading the person's machines asks the hub, which takes the sub and the hub connection from the database on connections of their own (PERF-02); a refused post also runs the two writes before the page is read again.
[Budget(Calls = 4, Trips = 8)]
[Page(Address, BasePermissions.Settings, MaxBody = 4096)]
public sealed class NasPlacePage(ReadNasSettings read, SaveNasPlace save, SetNasWolTarget setTarget, ReadNasMachines readMachines) : Page
{
    public const string Address = "/settings/nas";

    private NasConfig _cfg = null!;
    private MachineList _machines = null!;

    public override async ValueTask Load(PageContext c)
    {
        var r = await c.Run(read, default);
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _cfg = r.Value;
        var m = await c.Run(readMachines, default);
        if (!m.Ok) { c.Fail(m.Error!); return; }
        _machines = m.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        int? port = int.TryParse(form.Get("dsm_port"), out var p) ? p : null;
        var result = await c.Run(save, new NasPlaceInput(form.Get("address"), form.Get("mac"), form.Get("broadcast"), port, form.Get("dsm_https") == "1", form.Get("trust_own_cert") == "1", form.Get("shares"), form.Get("permanent_clients"), form.Get("julos_host")));
        if (!result.Ok) return PageResult.From(result.Error!);
        // the place is saved; now the host agent learns the Wake-on-LAN target, so no line is written on the server by hand. A refusal shows on the form, the values stay saved.
        var target = await c.Run(setTarget, default);
        return target.Ok ? PageResult.Redirect(Address, "hint.nas_saved") : PageResult.From(target.Error!);
    }

    public override void Define(PageBody page)
    {
        const string id = "nas-place";
        page.Title("nas.title").Layout("narrow stack").Back("/settings");
        foreach (var ask in NasCertificatePage.Ask(_cfg)) page.Add(ask);
        page.Add(new Card("nas.place",
            new Form(Address, [
                new FormControl("address", "nas.address", Form, ControlKind.Text, 253, _cfg.Address).Hint("nas.address_hint").Raw().Hints("off"),
                new FormControl("mac", "nas.mac", Form, ControlKind.Text, 17, _cfg.Mac).Hint("nas.mac_hint").Raw().Hints("off"),
                new FormControl("broadcast", "nas.broadcast", Form, ControlKind.Text, 45, _cfg.Broadcast).Hint("nas.broadcast_hint").Raw().Hints("off", "decimal"),
                new FormControl("dsm_port", "nas.dsm_port", Form, ControlKind.Number, 5, _cfg.DsmPort.ToString()).Range("1", "65535").Hint("nas.dsm_port_hint"),
                new FormSwitch("dsm_https", "nas.https", Form, _cfg.DsmHttps, "nas.https_hint"),
                new FormSwitch("trust_own_cert", "nas.trust_cert", Form, _cfg.TrustOwnCert, "nas.trust_cert_hint"),
                new FormControl("shares", "nas.shares", Form, ControlKind.Multiline, 2000, string.Join('\n', _cfg.Shares)).Hint("nas.shares_hint"),
                new FormControl("permanent_clients", "nas.permanent", Form, ControlKind.Multiline, 1000, string.Join('\n', _cfg.PermanentClients)).Hint("nas.permanent_hint"),
                new FormSelect("julos_host", "nas.julos_host", Form, MachineChoices(), _cfg.JulosHost).Hint("nas.julos_host_hint"),
                .. MachineNotice()]) { Id = id }));
        page.Add(new ActionBar(null, null, new LinkButton("/settings", "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, new Button("common.save") { FormId = id, IconName = Ic.Check }) { Pill = true, ShowOnChangeOf = id });
    }

    /// <summary>"Keiner", the machines with an agent by name, and the saved one when the list does not offer it, so saving never loses it.</summary>
    private Choice[] MachineChoices()
    {
        var choices = new List<Choice> { new("", "nas.julos_none") };
        choices.AddRange(_machines.Machines.Where(m => m.HasAgent).OrderBy(m => m.Name, StringComparer.OrdinalIgnoreCase).Select(m => new Choice(m.Id, "", Text: m.Name)));
        var saved = _cfg.JulosHost;
        if (saved.Length > 0 && choices.All(c => c.Value != saved))
            choices.Add(new Choice(saved, "nas.julos_previous", Text: _machines.Machines.FirstOrDefault(m => m.Id == saved)?.Name));
        return [.. choices];
    }

    /// <summary>What to do when there is no list; nothing when there is one.</summary>
    private IComponent[] MachineNotice() => _machines.State switch
    {
        MachineState.Listed => [],
        MachineState.Unreadable => [new Notice("warn", new T("nas.julos_unreadable"))],
        var state => [new Notice("warn", new El(Tag.P, new T(state == MachineState.NoRight ? "nas.julos_no_right" : "nas.julos_no_hub")), new LinkButton("/settings/connect", "nas.julos_connect", ButtonKind.Quiet) { IconName = Ic.Key })],
    };
}
