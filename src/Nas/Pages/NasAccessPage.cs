using Base.Accounts;
using Base.Core;
using Base.Service;
using Base.Ui;
using Base.Web.Settings;

namespace Nas;

/// <summary>
/// The area "Zugang": the DSM account (its name and a write-only password field), the button "Verbindung prüfen" and the switch for the automatics. The password is never shown again: the page only says whether one is stored. Saving the account is the confirming press
/// (AUTH-15), so its form names the purpose. An administrator only.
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
                var saved = await c.Run(saveAccess, new NasAccessInput(form.Get("account"), form.Get("password")));
                return saved.Ok ? PageResult.Redirect(Address, "hint.nas_access_saved") : PageResult.From(saved.Error!);
            }
            case "check":
            {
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
        page.Add(new Card("nas.account",
            new Form(Address,
                new HiddenField("do", "save"),
                new FormControl("account", "nas.account_name", Form, ControlKind.Text, 64, _cfg.AccountName).Hint("nas.account_hint").Raw().Hints("off"),
                new FormControl("password", "nas.password", Form, ControlKind.Password, 200).Hint(_cfg.HasPassword ? "nas.password_stored_hint" : "nas.password_new_hint").Hints("new-password").Reveal().NoEcho(),
                new Notice(_cfg.HasPassword ? "ok" : "warn", new T(_cfg.HasPassword ? "nas.password_stored" : "nas.password_missing"))) { Id = access, Confirms = SaveNasAccess.Purpose }));
        page.Add(new ActionBar(null, null, new LinkButton("/settings", "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, new Button("common.save") { FormId = access, IconName = Ic.Check }) { Pill = true, ShowOnChangeOf = access });

        var form = new Form(Address, new HiddenField("do", "check"), new Notice("", new T("nas.check_text")), new Button("nas.check_button") { IconName = Ic.Refresh });
        if (_checkError is not null) page.Add(new Card("nas.check", new ProblemNotice(_checkError), form));
        else if (_checked) page.Add(new Card("nas.check", new Notice("ok", new T("nas.check_ok")), form));
        else page.Add(new Card("nas.check", form));

        page.Add(new Card("nas.automatics",
            new Form(Address,
                new HiddenField("do", "automatics"),
                new FormSwitch("automatics", "nas.automatics_label", Form, _cfg.Automatics, "nas.automatics_hint"),
                new Button("common.save") { IconName = Ic.Check }) { Id = auto }));
    }
}
