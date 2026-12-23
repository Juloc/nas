using Base.Accounts;
using Base.Core;
using Base.Service;
using Base.Ui;
using Base.Web.Settings;
using Nas.Plan;

namespace Nas;

/// <summary>
/// The area "Zeitfenster": the weekly windows when the NAS stays awake (a table, each row edited and deleted in a dialog), the nightly care window and the two quick buttons "Heute bis ... wach lassen" and "Heute Abend nicht" (PLAN 7).
/// Only base's standard parts; an administrator only.
/// </summary>
[Page(Address, BasePermissions.Settings, MaxBody = 4096)]
public sealed class NasWindowsPage(ReadNasPlan read, SaveNasCare saveCare, StayNasAwake stay, SkipNasEvening skip) : Page
{
    public const string Address = "/settings/nas/windows";

    private PlanView _plan = null!;

    private static readonly Column<WindowRow>[] Columns =
    [
        new("nas.win.label", static (ref Html h, WindowRow w) => h.Text(w.Label)) { Link = static (ref Html h, WindowRow w) => { h.SetUrl(Attr.Href, Address + "/", w.Id); PlanPageParts.OpenAsDialog(ref h); } },
        new("nas.win.days", static (ref Html h, WindowRow w) =>
        {
            var first = true;
            for (var i = 0; i < 7; i++)
                if ((w.Days >> i & 1) == 1) { if (!first) h.Text(", "); first = false; h.T("fmt.weekday." + (i + 1)); }
        }),
        new("nas.win.span", static (ref Html h, WindowRow w) => h.Text(PlanPageParts.Span(w.FromMin, w.ToMin))),
        new("nas.col.created", static (ref Html h, WindowRow w) => PlanPageParts.Made(ref h, w.CreatedAt, w.CreatedBy)) { PhoneHide = true },
        new("nas.col.changed", static (ref Html h, WindowRow w) => PlanPageParts.Made(ref h, w.UpdatedAt, w.UpdatedBy)) { PhoneHide = true },
    ];

    public override async ValueTask Load(PageContext c)
    {
        var r = await c.Run(read, default);
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _plan = r.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        Result<None> done;
        switch (form.Get("do"))
        {
            case "care": done = await c.Run(saveCare, new CareInput(form.Get("care_from"), form.Get("care_to"))); break;
            case "stay": done = await c.Run(stay, form.Get("until")); break;
            case "stay_clear": done = await c.Run(stay, null); break;
            case "skip": done = await c.Run(skip, true); break;
            case "skip_clear": done = await c.Run(skip, false); break;
            default: return PageResult.Fail(Error.Invalid("invalid", "This page takes no such step."));
        }
        return done.Ok ? PageResult.Redirect(Address, "hint.nas_plan_saved") : PlanPageParts.Again(done.Error!);
    }

    public override void Define(PageBody page)
    {
        page.Title("nas.windows_title").Sub("nas.windows_intro").Layout("narrow stack").Back("/settings");
        if (_plan.CanAdd) page.Add(new ActionBar(null, null, new LinkButton(NasWindowEditPage.NewAddress, "nas.win.add", ButtonKind.Primary) { IconName = Ic.Plus, Dialog = true }));
        page.Add(new Card("nas.win.list", new Table<WindowRow>(_plan.Windows, Columns, "nas.win.empty")
        {
            LabelKey = "nas.win.list",
            RowMenu = new TableMenu<WindowRow>(static w => w.Id, MenuItem.Link("common.edit", Address + "/" + TableMenu<WindowRow>.IdMark, Ic.Edit, dialog: true),
                MenuItem.Link("common.delete", Address + "/" + TableMenu<WindowRow>.IdMark + "/delete", Ic.Trash, danger: true, dialog: true)) { PhoneOnly = true },
            Empty = new EmptyState(Ic.Clock, "nas.win.empty", "nas.win.empty_text", NasWindowEditPage.NewAddress, "nas.win.add") { Dialog = true },
            Actions = static (ref Html h, WindowRow w) =>
            {
                RowAction.Link(ref h, Address + "/", w.Id, "", "common.edit", Ic.Edit);
                RowAction.Link(ref h, Address + "/", w.Id, "/delete", "common.delete", Ic.Trash, RowKind.Danger);
            },
        }));
        if (!_plan.CanAdd) page.Add(new Notice("warn", new T("nas.win.full")));

        page.Add(new Card("nas.care",
            new Form(Address,
                new HiddenField("do", "care"),
                new FormControl("care_from", "nas.care_from", Form, ControlKind.Time, 5, NasInput.FormatTime(_plan.Care.FromMin)).Hint("nas.care_hint"),
                new FormControl("care_to", "nas.care_to", Form, ControlKind.Time, 5, NasInput.FormatTime(_plan.Care.ToMin))) { Id = "nas-care", Autosave = true }));

        var skipped = _plan.SkipDate == _plan.Today;
        var staying = _plan.StayUntil is { } until && until > _plan.Now;
        var quick = new List<IComponent>();
        if (staying)
            quick.Add(new Form(Address, new HiddenField("do", "stay_clear"),
                new Notice("ok", new Say("nas.quick.staying", ("time", NasInput.FormatTime(TimeOfDay(_plan.StayUntil!.Value))))),
                PlanPageParts.Actions(new Button("nas.quick.stay_clear", ButtonKind.Quiet) { IconName = Ic.X })) { Id = "nas-stay-clear" });
        else
            quick.Add(new Form(Address, new HiddenField("do", "stay"),
                new FormControl("until", "nas.quick.until", Form, ControlKind.Time, 5, "23:00").Hint("nas.quick.until_hint"),
                PlanPageParts.Actions(new Button("nas.quick.stay") { IconName = Ic.Moon })) { Id = "nas-stay" });
        quick.Add(skipped
            ? new Form(Address, new HiddenField("do", "skip_clear"), new Notice("ok", new T("nas.quick.skipped")), PlanPageParts.Actions(new Button("nas.quick.skip_clear", ButtonKind.Tonal) { IconName = Ic.X })) { Id = "nas-skip-clear" }
            : new Form(Address, new HiddenField("do", "skip"), new Notice("", new T("nas.quick.skip_text")), PlanPageParts.Actions(new Button("nas.quick.skip", ButtonKind.Tonal) { IconName = Ic.Pause })) { Id = "nas-skip" });
        page.Add(new Card("nas.quick", new El(Tag.Div, [.. quick]).Class("stack").Class("l")));          // two forms: a card alone puts no room between its parts
    }

    private int TimeOfDay(DateTimeOffset at)
    {
        var local = TimeZoneInfo.ConvertTime(at, _plan.Zone);
        return local.Hour * 60 + local.Minute;
    }
}

/// <summary>The dialog to add a window or to change one: label, days, from and to. The same form for both; the address says which.</summary>
public abstract class NasWindowFormPage(ReadNasWindow readOne, SaveNasWindow save) : Page
{
    public const string NewAddress = NasWindowsPage.Address + "/new";

    protected WindowRow? Row;
    private IReadOnlyList<string> _days = [];

    protected abstract Guid? IdOf(PageContext c);

    public override async ValueTask Load(PageContext c)
    {
        if (IdOf(c) is not { } id) return;
        var r = await c.Run(readOne, id);
        if (!r.Ok) { c.Fail(r.Error!); return; }
        Row = r.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        _days = form.GetAll("days");
        var done = await c.Run(save, new WindowInput(IdOf(c), form.Get("label"), _days, form.Get("from"), form.Get("to")));
        return done.Ok ? PageResult.Redirect(NasWindowsPage.Address, "hint.nas_plan_saved") : PlanPageParts.Again(done.Error!);
    }

    public override void Define(PageBody page)
    {
        const string id = "nas-window-form";
        var chosen = _days.Count > 0 ? _days.Select(d => int.TryParse(d, out var n) ? n : 0).ToList()
            : Row is { } r ? Enumerable.Range(1, 7).Where(d => (r.Days >> (d - 1) & 1) == 1).ToList() : [];
        var action = Row is { } row ? $"{NasWindowsPage.Address}/{row.Id}" : NewAddress;
        var days = new List<IComponent> { new Muted("nas.win.days"), new WeekdayChips("days", "nas.win.days", chosen) };
        if (Form.Error("days") is not null) days.Add(new Notice("danger", new T("nas.win.days_needed")));
        page.Title(Row is null ? "nas.win.add" : "nas.win.edit").AddDialog(new DialogCard(Row is null ? "nas.win.add" : "nas.win.edit", NasWindowsPage.Address,
            [new ProblemNotice(Form.Problem),
             new Form(action,
                [new FormControl("label", "nas.win.label", Form, ControlKind.Text, 40, Row?.Label ?? "").Hint("nas.win.label_hint").Required().Autofocus(), .. days,
                 new FormControl("from", "nas.win.from", Form, ControlKind.Time, 5, Row is { } a ? NasInput.FormatTime(a.FromMin) : "18:00").Required(),
                 new FormControl("to", "nas.win.to", Form, ControlKind.Time, 5, Row is { } b ? NasInput.FormatTime(b.ToMin) : "23:00").Hint("nas.win.to_hint").Required()]) { Id = id }],
            [], [new LinkButton(NasWindowsPage.Address, "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, new Button("common.save") { FormId = id, IconName = Ic.Check }]));
    }
}

[Page(NewAddress, BasePermissions.Settings, MaxBody = 4096)]
public sealed class NasWindowNewPage(ReadNasWindow readOne, SaveNasWindow save) : NasWindowFormPage(readOne, save)
{
    protected override Guid? IdOf(PageContext c) => null;
}

[Page(NasWindowsPage.Address + "/{id:guid}", BasePermissions.Settings, MaxBody = 4096)]
public sealed class NasWindowEditPage(ReadNasWindow readOne, SaveNasWindow save) : NasWindowFormPage(readOne, save)
{
    protected override Guid? IdOf(PageContext c) => c.RouteGuid("id") ?? Guid.Empty;
}

/// <summary>The question before a window is deleted (DIALOG-01).</summary>
[Page(NasWindowsPage.Address + "/{id:guid}/delete", BasePermissions.Settings, MaxBody = 4096)]
public sealed class NasWindowDeletePage(ReadNasWindow readOne, DeleteNasWindow delete) : Page
{
    private WindowRow? _row;

    private static Guid IdOf(PageContext c) => c.RouteGuid("id") ?? Guid.Empty;

    public override async ValueTask Load(PageContext c)
    {
        var r = await c.Run(readOne, IdOf(c));
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _row = r.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var done = await c.Run(delete, IdOf(c));
        return done.Ok ? PageResult.Redirect(NasWindowsPage.Address, "hint.nas_window_deleted") : done.Error!.Kind == ErrorKind.NotFound ? PageResult.Redirect(NasWindowsPage.Address) : PageResult.Again(done.Error);
    }

    public override void Define(PageBody page) =>
        page.Title("nas.win.delete").AddDialog(new ConfirmDialog("nas.win.delete",
            [new Muted(new El(Tag.Strong, new Text(_row?.Label ?? ""))), new Muted(new Text(PlanPageParts.Span(_row?.FromMin ?? 0, _row?.ToMin ?? 0))), new Muted("nas.win.delete_text")],
            "common.delete", $"{NasWindowsPage.Address}/{_row?.Id}/delete", NasWindowsPage.Address, problem: Form.Problem));
}
