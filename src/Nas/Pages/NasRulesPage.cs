using Base.Accounts;
using Base.Core;
using Base.Service;
using Base.Ui;
using Base.Web.Settings;
using Nas.Plan;

namespace Nas;

/// <summary>
/// The area "Weckregeln": which app may wake the NAS how (the rules: ask or auto, every N minutes, hours, lease minutes and maximum), each edited in a dialog and a new app added by name, and under it the leases that are live now,
/// each with a button "Beenden" that ends it at once (a small form that posts here, so it works without script). Only base's standard parts; an administrator only.
/// </summary>
[Page(Address, BasePermissions.Settings, MaxBody = 4096)]
public sealed class NasRulesPage(ReadNasAccess read, EndNasLeaseFromSettings end) : Page
{
    public const string Address = "/settings/nas/rules";
    public const string NewAddress = Address + "/new";
    /// <summary>The field <c>do</c> of the post that ends a lease; the lease's id stands in the address (<c>?lease=</c>), the one shape the row's button and the row's menu share.</summary>
    private const string EndStep = "end";
    private const string EndAddress = Address + "?lease=";

    private AccessView _view = null!;

    private static readonly Column<RuleRow>[] RuleColumns =
    [
        new("nas.rule.app", static (ref Html h, RuleRow r) => h.Text(r.App)) { Link = static (ref Html h, RuleRow r) => { h.SetUrl(Attr.Href, Address + "/", r.App); PlanPageParts.OpenAsDialog(ref h); } },
        new("nas.rule.kind", static (ref Html h, RuleRow r) => h.T("nas.kind." + r.Kind)),
        new("nas.rule.every", static (ref Html h, RuleRow r) => { if (r.EveryMinutes == 0) h.T("nas.rule.no_limit"); else h.T("nas.rule.minutes", ("n", r.EveryMinutes.ToString(System.Globalization.CultureInfo.InvariantCulture))); }),
        new("nas.rule.hours", static (ref Html h, RuleRow r) => { if (r.HoursFrom == r.HoursTo) h.T("nas.rule.all_day"); else h.Text(PlanPageParts.Span(r.HoursFrom, r.HoursTo)); }),
        new("nas.rule.lease", static (ref Html h, RuleRow r) => h.T("nas.rule.lease_of", ("n", r.LeaseMinutes.ToString(System.Globalization.CultureInfo.InvariantCulture)), ("max", r.LeaseMax.ToString(System.Globalization.CultureInfo.InvariantCulture)))) { OwnLine = true },
        new("nas.col.created", static (ref Html h, RuleRow r) => PlanPageParts.Made(ref h, r.CreatedAt, r.CreatedBy)) { PhoneHide = true },
        new("nas.col.changed", static (ref Html h, RuleRow r) => PlanPageParts.Made(ref h, r.UpdatedAt, r.UpdatedBy)) { PhoneHide = true },
    ];

    private static readonly Column<Lease>[] LeaseColumns =
    [
        new("nas.lease.app", static (ref Html h, Lease l) => h.Text(l.App)),
        new("nas.lease.person", static (ref Html h, Lease l) => h.Text(l.Person)),
        new("nas.lease.reason", static (ref Html h, Lease l) => h.Text(l.Reason)) { OwnLine = true, PhoneOrder = 9 },
        new("nas.lease.until", static (ref Html h, Lease l) => h.Stamp(l.Until)),
    ];

    private static readonly Column<ConnectionFact>[] AwakeColumns =
    [
        new("nas.awake.client", static (ref Html h, ConnectionFact d) => h.Text(d.Client)),
        new("nas.awake.type", static (ref Html h, ConnectionFact d) => h.Text(d.Type)),
        new("nas.awake.file", static (ref Html h, ConnectionFact d) => h.T(d.Active switch { true => "nas.awake.open", false => "nas.awake.idle", null => "nas.awake.unknown" })),
    ];

    public override async ValueTask Load(PageContext c)
    {
        var r = await c.Run(read, default);
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _view = r.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        if (form.Get("do") != EndStep || !Guid.TryParse(c.QueryOnce("lease"), out var id)) return PageResult.Fail(Error.Invalid("invalid", "This page takes no such step."));
        var done = await c.Run(end, id);
        if (done.Ok) return PageResult.Redirect(Address, "hint.nas_lease_ended");
        // a lease that is gone or has ended already: nothing to say, the list shows the truth
        return done.Error!.Kind is ErrorKind.NotFound or ErrorKind.Conflict ? PageResult.Redirect(Address) : PageResult.Fail(done.Error);
    }

    public override void Define(PageBody page)
    {
        page.Title("nas.rules_title").Sub("nas.rules_intro").Layout("narrow stack").Back("/settings");
        page.Add(new ActionBar(null, null, new LinkButton(NewAddress, "nas.rule.add", ButtonKind.Primary) { IconName = Ic.Plus, Dialog = true }));
        page.Add(new Card("nas.awake", new Table<ConnectionFact>(_view.AwakeBy, AwakeColumns, "nas.awake.empty") { LabelKey = "nas.awake", Empty = new EmptyState(Ic.Check, "nas.awake.empty") }));
        page.Add(new Card("nas.rules", new Table<RuleRow>(_view.Rules, RuleColumns, "nas.rule.empty")
        {
            LabelKey = "nas.rules",
            Empty = new EmptyState(Ic.Key, "nas.rule.empty", null, NewAddress, "nas.rule.add") { Dialog = true },
            Actions = static (ref Html h, RuleRow r) =>
            {
                RowAction.Link(ref h, Address + "/", r.App, "", "common.edit", Ic.Edit);
                RowAction.Link(ref h, Address + "/", r.App, "/delete", "common.delete", Ic.Trash, RowKind.Danger);
            },
        }));
        page.Add(new Card("nas.leases", new Table<Lease>(_view.Leases, LeaseColumns, "nas.lease.empty")
        {
            LabelKey = "nas.leases",
            RowMenu = new TableMenu<Lease>(static l => l.Id, MenuItem.Post("nas.lease.end", EndAddress + TableMenu<Lease>.IdMark, Ic.X, true, ("do", EndStep))) { PhoneOnly = true },
            Empty = new EmptyState(Ic.Clock, "nas.lease.empty"),
            Actions = static (ref Html h, Lease l) => RowAction.Post(ref h, EndAddress, l.Id, "", "nas.lease.end", Ic.X, RowKind.Danger, "do", EndStep, Address),
        }));
    }
}

/// <summary>The dialog to add the rule of a new app or to change a rule.</summary>
public abstract class NasRuleFormPage(ReadNasRule readOne, SaveNasRule save) : Page
{
    protected RuleRow? Row;

    protected abstract string? AppOf(PageContext c);

    public override async ValueTask Load(PageContext c)
    {
        if (AppOf(c) is not { } app) return;
        var r = await c.Run(readOne, app);
        if (!r.Ok) { c.Fail(r.Error!); return; }
        Row = r.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        int? Num(string name) => int.TryParse(form.Get(name), out var n) ? n : null;
        var app = AppOf(c);
        var done = await c.Run(save, new RuleInput(app ?? form.Get("app"), app is null, form.Get("kind"), Num("every"), form.Get("hours_from"), form.Get("hours_to"), Num("lease_minutes"), Num("lease_max")));
        return done.Ok ? PageResult.Redirect(NasRulesPage.Address, "hint.nas_rule_saved") : PlanPageParts.Again(done.Error!);
    }

    public override void Define(PageBody page)
    {
        const string id = "nas-rule-form";
        var r = Row;
        var fields = new List<IComponent>();
        if (r is null) fields.Add(new FormControl("app", "nas.rule.app", Form, ControlKind.Text, NasInput.MaxAppName).Hint("nas.rule.app_hint").Raw().Hints("off").Required().Autofocus());
        else fields.Add(new Muted(new El(Tag.Strong, new Text(r.App))));
        fields.Add(new FormSelect("kind", "nas.rule.kind", Form, [new Choice("ask", "nas.kind.ask"), new Choice("auto", "nas.kind.auto"), new Choice("own", "nas.kind.own")], r?.Kind ?? "ask").Hint("nas.rule.kind_hint"));
        fields.Add(new FormControl("every", "nas.rule.every", Form, ControlKind.Number, 4, N(r?.EveryMinutes ?? 0)).Hint("nas.rule.every_hint").Range("0", "1440"));
        fields.Add(new FormControl("hours_from", "nas.rule.hours_from", Form, ControlKind.Time, 5, NasInput.FormatTime(r?.HoursFrom ?? 0)).Hint("nas.rule.hours_hint"));
        fields.Add(new FormControl("hours_to", "nas.rule.hours_to", Form, ControlKind.Time, 5, NasInput.FormatTime(r?.HoursTo ?? 0)));
        fields.Add(new FormControl("lease_minutes", "nas.rule.lease_minutes", Form, ControlKind.Number, 4, N(r?.LeaseMinutes ?? 30)).Range("1", "1440"));
        fields.Add(new FormControl("lease_max", "nas.rule.lease_max", Form, ControlKind.Number, 4, N(r?.LeaseMax ?? 120)).Hint("nas.rule.lease_max_hint").Range("1", "1440"));
        var titleKey = r is null ? "nas.rule.add" : "nas.rule.edit";
        page.Title(titleKey).AddDialog(new DialogCard(titleKey, NasRulesPage.Address,
            [new ProblemNotice(Form.Problem), new Form(r is null ? NasRulesPage.NewAddress : $"{NasRulesPage.Address}/{r.App}", [.. fields]) { Id = id }],
            // deleting stands here too: a phone's row has no menu (the base's menu takes a Guid, a rule's key is its app name)
            r is null ? [] : [new LinkButton($"{NasRulesPage.Address}/{r.App}/delete", "common.delete", ButtonKind.QuietDanger) { IconName = Ic.Trash, Dialog = true }],
            [new LinkButton(NasRulesPage.Address, "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, new Button("common.save") { FormId = id, IconName = Ic.Check }]));
    }

    private static string N(int n) => n.ToString(System.Globalization.CultureInfo.InvariantCulture);
}

[Page(NasRulesPage.NewAddress, BasePermissions.Settings, MaxBody = 4096)]
public sealed class NasRuleNewPage(ReadNasRule readOne, SaveNasRule save) : NasRuleFormPage(readOne, save)
{
    protected override string? AppOf(PageContext c) => null;
}

[Page(NasRulesPage.Address + "/{app}", BasePermissions.Settings, MaxBody = 4096)]
public sealed class NasRuleEditPage(ReadNasRule readOne, SaveNasRule save) : NasRuleFormPage(readOne, save)
{
    protected override string? AppOf(PageContext c) => c.Route("app") ?? "";
}

/// <summary>The question before a rule is deleted (DIALOG-01).</summary>
[Page(NasRulesPage.Address + "/{app}/delete", BasePermissions.Settings, MaxBody = 4096)]
public sealed class NasRuleDeletePage(ReadNasRule readOne, DeleteNasRule delete) : Page
{
    private RuleRow? _row;

    private static string AppOf(PageContext c) => c.Route("app") ?? "";

    public override async ValueTask Load(PageContext c)
    {
        var r = await c.Run(readOne, AppOf(c));
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _row = r.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var done = await c.Run(delete, new NasRuleName(AppOf(c)));
        return done.Ok ? PageResult.Redirect(NasRulesPage.Address, "hint.nas_rule_deleted") : done.Error!.Kind == ErrorKind.NotFound ? PageResult.Redirect(NasRulesPage.Address) : PageResult.Again(done.Error);
    }

    public override void Define(PageBody page) =>
        page.Title("nas.rule.delete").AddDialog(new ConfirmDialog("nas.rule.delete",
            [new Muted(new El(Tag.Strong, new Text(_row?.App ?? ""))), new Muted("nas.rule.delete_text")],
            "common.delete", $"{NasRulesPage.Address}/{_row?.App}/delete", NasRulesPage.Address, problem: Form.Problem));
}
