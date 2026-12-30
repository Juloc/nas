using Base.Accounts;
using Base.Core;
using Base.Service;
using Base.Ui;
using Base.Web.Settings;

namespace Nas;

/// <summary>
/// The area "Zugang": the DSM account (its name and a write-only password field) with one button "Speichern und prüfen", and the switch for the automatics. The button saves what was typed and checks the connection at once, so the result stands in the
/// same card and nothing typed is lost; with nothing changed it only checks. The password is never shown again: the page only says whether one is stored. The button is the confirming press of the save (AUTH-15), so its form names the purpose.
/// An administrator only.
/// </summary>
[Page(Address, BasePermissions.Settings, MaxBody = 4096)]
public sealed class NasAccessPage(ReadNasSettings read, SaveNasAccess saveAccess, SetNasAutomatics setAutomatics, CheckNasConnection check) : Page
{
    public const string Address = "/settings/nas/access";

    private NasConfig _cfg = null!;
    private Error? _checkError;
    private bool _checked;

    public override async ValueTask Load(PageContext c) => await LoadConfig(c);

    private async ValueTask LoadConfig(PageContext c)
    {
        var r = await c.Run(read, default);
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _cfg = r.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        switch (form.Get("do"))
        {
            case "save":
            {
                await LoadConfig(c);
                var account = form.Get("account");
                var password = form.Get("password");
                var unchanged = string.IsNullOrEmpty(password) && (account ?? "").Trim() == _cfg.AccountName && _cfg.HasPassword;
                if (!unchanged)
                {
                    var saved = await c.Run(saveAccess, new NasAccessInput(account, password));
                    if (!saved.Ok) return PageResult.From(saved.Error!);
                }
                var done = await c.Run(check, default);
                _checked = true;
                if (!done.Ok) _checkError = done.Error;
                await LoadConfig(c);
                return PageResult.Render();
            }
            case "automatics":
            {
                var set = await c.Run(setAutomatics, form.Get("automatics") == "1");
                return set.Ok ? PageResult.Redirect(Address, "hint.nas_automatics_saved") : PageResult.From(set.Error!);
            }
            default: return PageResult.Fail(Error.Invalid("invalid", "This page takes no such step."));
        }
    }

    public override void Define(PageBody page)
    {
        const string access = "nas-access", auto = "nas-automatics";
        page.Title("nas.access_title").Layout("narrow stack").Back("/settings");
        IComponent result = _checkError is not null ? new ProblemNotice(_checkError)
            : _checked ? new Notice("ok", new T("nas.check_ok"))
            : new Notice("", new T("nas.check_text"));
        foreach (var ask in NasCertificatePage.Ask(_cfg)) page.Add(ask);
        page.Add(new Card("nas.account",
            new Form(Address,
                new HiddenField("do", "save"),
                new FormControl("account", "nas.account_name", Form, ControlKind.Text, 64, _cfg.AccountName).Hint("nas.account_hint").Raw().Hints("off"),
                new FormControl("password", "nas.password", Form, ControlKind.Password, 200).Hint(_cfg.HasPassword ? "nas.password_stored_hint" : "nas.password_new_hint").Hints("new-password").Reveal().NoEcho(),
                new Notice(_cfg.HasPassword ? "ok" : "warn", new T(_cfg.HasPassword ? "nas.password_stored" : "nas.password_missing")),
                result,
                PlanPageParts.Actions(new Button("nas.save_check") { IconName = Ic.Check })) { Id = access, Confirms = SaveNasAccess.Purpose }));

        page.Add(new Card("nas.automatics",
            new Form(Address, [
                new HiddenField("do", "automatics"),
                new FormSwitch("automatics", "nas.automatics_label", Form, _cfg.Automatics, "nas.automatics_hint"),
                // the switch saves at once and a refused save says only that it was not saved: the reason stands here before anybody tries
                .. _cfg.CanContact || _cfg.Automatics ? (IComponent[])[] : [new Notice("", new T("nas.automatics_needs"))]]) { Id = auto, Autosave = true }));
    }
}
