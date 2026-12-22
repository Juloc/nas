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

    /// <summary>The filters of the page: the word in the address, its text and the kind of the history it shows. An unknown word shows everything.</summary>
    private static readonly (string Word, string TextKey, string? Kind)[] Filters =
        [("", "nas.history.all", null), ("wake", "nas.history.wake", "wake"), ("refused", "nas.history.refused", "refused"), ("failed", "nas.history.failed", "read_failed")];

    private int _filter;

    private static void Title(ref Html h, EventRow e)
    {
        h.T("nas.event.kind." + e.Kind);
        if (e.App.Length > 0) h.Text(" · " + e.App);
    }

    private static void Sub(ref Html h, EventRow e)
    {
        h.Clock(e.At);
        if (e.Person.Length > 0) h.Text(" · " + e.Person);
        if (e.Detail.Length > 0) { h.Text(" · "); Reason(ref h, e.Detail); }
    }

    private static void Mark(ref Html h, EventRow e)
    {
        if (e.Kind == "refused") Badge.Gone("nas.history.refused").Write(ref h);
        else if (e.Kind == "read_failed") Badge.Danger("nas.history.failed_one").Write(ref h);
    }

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
        _filter = Math.Max(0, Array.FindIndex(Filters, f => f.Word == c.Query("show")));
        var r = await c.Run(read, new HistoryQuery(long.TryParse(c.Query("after"), out var after) ? after : null, Kind: Filters[_filter].Kind));
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _page = r.Value;
    }

    private static string At(string word, long? after)
    {
        var show = word.Length > 0 ? "show=" + word : "";
        var next = after is { } id ? "after=" + id.ToString(System.Globalization.CultureInfo.InvariantCulture) : "";
        return show.Length + next.Length == 0 ? Address : Address + "?" + show + (show.Length > 0 && next.Length > 0 ? "&" : "") + next;
    }

    public override void Define(PageBody page)
    {
        page.Title("nas.history_title").Sub("nas.history_intro").Layout("narrow stack").Back("/settings");
        page.Add(new Chips("nas.history.filter", [.. Filters.Select((f, i) => new Chip(At(f.Word, null), f.TextKey, i == _filter))]));
        page.Add(new ByDay(_page.Items, _page.Next is { } next ? new DayMore(At(Filters[_filter].Word, next)) : null));
    }

    /// <summary>The events under their days. The day is the one of the zone the page is written in (as the time of day of a row is), so it is asked for while writing.</summary>
    private sealed class ByDay(IReadOnlyList<EventRow> rows, DayMore? earlier) : IComponent
    {
        public void Write(ref Html h)
        {
            var zone = h.Context.Zone;
            DateOnly DayOf(DateTimeOffset at) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(at, zone).DateTime);
            new DayList<EventRow>(rows, e => DayOf(e.At), "nas.history_title", Title)
            {
                Sub = Sub, SubWraps = true, Amount = Mark, Today = DayOf(h.Context.Now), Empty = new EmptyState(Ic.List, "nas.event.empty"), Earlier = earlier,
            }.Write(ref h);
        }
    }
}
