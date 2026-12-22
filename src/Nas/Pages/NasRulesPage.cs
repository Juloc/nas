using Base.Accounts;
using Base.Core;
using Base.Service;
using Base.Ui;
using Base.Web.Settings;
using Nas.Plan;

namespace Nas;

/// <summary>
/// The area "Zugriffe": which app may wake the NAS how (the rules: ask or auto, every N minutes, hours, lease minutes and maximum), each edited in a dialog and a new app added by name, and under it the leases that are live now,
/// each with a button "Beenden" that asks first. Only base's standard parts; an administrator only.
/// </summary>
[Page(Address, BasePermissions.Settings)]
public sealed class NasRulesPage(ReadNasAccess read) : Page
{
    public const string Address = "/settings/nas/rules";
    public const string NewAddress = Address + "/new";
    public const string LeasesAddress = "/settings/nas/leases";

    private AccessView _view = null!;

    private static readonly Column<RuleRow>[] RuleColumns =
    [
        new("nas.rule.app", static (ref Html h, RuleRow r) => h.Text(r.App)),
        new("nas.rule.kind", static (ref Html h, RuleRow r) => h.T("nas.kind." + r.Kind)),
        new("nas.rule.every", static (ref Html h, RuleRow r) => { if (r.EveryMinutes == 0) h.T("nas.rule.no_limit"); else h.T("nas.rule.minutes", ("n", r.EveryMinutes.ToString(System.Globalization.CultureInfo.InvariantCulture))); }),
        new("nas.rule.hours", static (ref Html h, RuleRow r) => { if (r.HoursFrom == r.HoursTo) h.T("nas.rule.all_day"); else h.Text(PlanPageParts.Span(r.HoursFrom, r.HoursTo)); }),
        new("nas.rule.lease", static (ref Html h, RuleRow r) => h.T("nas.rule.lease_of", ("n", r.LeaseMinutes.ToString(System.Globalization.CultureInfo.InvariantCulture)), ("max", r.LeaseMax.ToString(System.Globalization.CultureInfo.InvariantCulture)))),
    ];

    private static readonly Column<Lease>[] LeaseColumns =
    [
        new("nas.lease.app", static (ref Html h, Lease l) => h.Text(l.App)),
        new("nas.lease.person", static (ref Html h, Lease l) => h.Text(l.Person)),
        new("nas.lease.reason", static (ref Html h, Lease l) => h.Text(l.Reason)),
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

    public override void Define(PageBody page)
    {
        page.Title("nas.rules_title").Sub("nas.rules_intro").Layout("narrow stack").Back("/settings");
        page.Action(new LinkButton(NewAddress, "nas.rule.add", ButtonKind.Primary) { IconName = Ic.Plus });
        page.Add(new Card("nas.awake", new Table<ConnectionFact>(_view.AwakeBy, AwakeColumns, "nas.awake.empty") { LabelKey = "nas.awake", Empty = new EmptyState(Ic.Check, "nas.awake.empty") }));
        page.Add(new Card("nas.rules", new Table<RuleRow>(_view.Rules, RuleColumns, "nas.rule.empty")
        {
            LabelKey = "nas.rules",
            Empty = new EmptyState(Ic.Key, "nas.rule.empty", null, NewAddress, "nas.rule.add"),
            Actions = static (ref Html h, RuleRow r) => RowAction.Link(ref h, Address + "/", r.App, "", "common.edit", Ic.Edit),
        }));
        page.Add(new Card("nas.leases", new Table<Lease>(_view.Leases, LeaseColumns, "nas.lease.empty")
        {
            LabelKey = "nas.leases",
            Empty = new EmptyState(Ic.Clock, "nas.lease.empty"),
            Actions = static (ref Html h, Lease l) => RowAction.Link(ref h, LeasesAddress + "/", l.Id, "/end", "nas.lease.end", Ic.X, RowKind.Danger),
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
            [], [new LinkButton(NasRulesPage.Address, "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, new Button("common.save") { FormId = id, IconName = Ic.Check }]));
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

/// <summary>The question before a live lease is ended from the settings (DIALOG-01): the NAS may then go to sleep when nothing else keeps it awake.</summary>
[Page(NasRulesPage.LeasesAddress + "/{id:guid}/end", BasePermissions.Settings, MaxBody = 4096)]
public sealed class NasLeaseEndPage(ReadNasAccess read, EndNasLeaseFromSettings end) : Page
{
    private Lease? _lease;

    private static Guid IdOf(PageContext c) => c.RouteGuid("id") ?? Guid.Empty;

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
        _lease = r.Value.Leases.FirstOrDefault(l => l.Id == IdOf(c));
        if (_lease is null) c.Fail(Error.NotFound("lease_not_found", "No such lease."));
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var done = await c.Run(end, IdOf(c));
        return done.Ok ? PageResult.Redirect(NasRulesPage.Address, "hint.nas_lease_ended") : done.Error!.Kind is ErrorKind.NotFound or ErrorKind.Conflict ? PageResult.Redirect(NasRulesPage.Address) : PageResult.Again(done.Error);
    }

    public override void Define(PageBody page) =>
        page.Title("nas.lease.end").AddDialog(new ConfirmDialog("nas.lease.end",
            [new Muted(new El(Tag.Strong, new Text(_lease?.App ?? ""))), new Muted(new Text(_lease?.Person ?? "")), new Muted("nas.lease.end_text")],
            "nas.lease.end", $"{NasRulesPage.LeasesAddress}/{_lease?.Id}/end", NasRulesPage.Address, icon: Ic.X, problem: Form.Problem));
}
