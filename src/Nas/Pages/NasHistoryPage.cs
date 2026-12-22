using Base.Accounts;
using Base.Service;
using Base.Ui;
using Base.Web.Settings;
using Nas.Plan;

namespace Nas;

/// <summary>The area "Verlauf": what happened and who asked, the newest first, one page at a time (LIST-01). Text only: every value is written as text (SEC-05). An administrator only.</summary>
[Page(Address, BasePermissions.Settings)]
public sealed class NasHistoryPage(ReadNasHistory read) : Page
{
    public const string Address = "/settings/nas/history";

    private HistoryPage _page = new([], null);

    private static readonly Column<EventRow>[] Columns =
    [
        new("nas.event.at", static (ref Html h, EventRow e) => h.Stamp(e.At)) { Width = ColumnWidth.Medium },          // "yesterday, 22:32" on one line
        new("nas.event.kind", static (ref Html h, EventRow e) => h.T("nas.event.kind." + e.Kind)),
        new("nas.event.app", static (ref Html h, EventRow e) => h.Text(e.App)) { From = ColumnFrom.M },
        new("nas.event.person", static (ref Html h, EventRow e) => h.Text(e.Person)) { From = ColumnFrom.M },
        new("nas.event.detail", static (ref Html h, EventRow e) => Reason(ref h, e.Detail)) { OwnLine = true },
    ];

    /// <summary>
    /// The detail in words where the app has a text for its code (<c>err.&lt;code&gt;</c>): a code alone ("nas.auth_failed"), a code and what the app said it was for ("quiet_hours:Nachtsicherung"), or what was
    /// refused and its code ("backup:nas.unknown_answer@share.create#3301"; the step and DSM's number stay as they are behind the text). Anything else is shown as it was written.
    /// </summary>
    internal static void Reason(ref Html h, string detail)
    {
        if (detail.Length == 0) return;
        if (h.Texts.TryGet("err." + detail, out _)) { h.T("err." + detail); return; }
        var colon = detail.IndexOf(':');
        if (colon > 0)
        {
            var head = detail[..colon];
            var rest = detail[(colon + 1)..];
            if (h.Texts.TryGet("err." + head, out _)) { h.T("err." + head); h.Text(" · " + rest); return; }
            var end = rest.IndexOfAny(['@', '#', ' ']);
            var code = end < 0 ? rest : rest[..end];
            if (h.Texts.TryGet("err." + code, out _)) { h.T("err." + code); h.Text(" (" + head + (end < 0 ? "" : rest[end..]) + ")"); return; }
        }
        h.Text(detail);
    }

    public override async ValueTask Load(PageContext c)
    {
        var r = await c.Run(read, new HistoryQuery(long.TryParse(c.Query("after"), out var after) ? after : null));
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _page = r.Value;
    }

    public override void Define(PageBody page)
    {
        page.Title("nas.history_title").Sub("nas.history_intro").Layout("narrow stack").Back("/settings");
        page.Add(new Card(null, new Table<EventRow>(_page.Items, Columns, "nas.event.empty") { LabelKey = "nas.history_title", Empty = new EmptyState(Ic.List, "nas.event.empty") }));
        page.Add(new Pager(_page.Next is { } next ? "?after=" + next.ToString(System.Globalization.CultureInfo.InvariantCulture) : null));
    }
}
