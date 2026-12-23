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

    /// <summary>The app wanted to put the NAS to sleep and did not: written as "refused", but nobody was refused anything.</summary>
    private static bool StayedAwake(EventRow e) => e.Kind == "refused" && e.Detail.StartsWith("sleep_", StringComparison.Ordinal);

    private static void Title(ref Html h, EventRow e)
    {
        h.T("nas.event.kind." + (StayedAwake(e) ? "stayed" : e.Kind));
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
        if (StayedAwake(e)) return;
        if (e.Kind == "refused") Badge.Gone("nas.history.refused").Write(ref h);
        else if (e.Kind == "read_failed") Badge.Danger("nas.history.failed_one").Write(ref h);
    }

    /// <summary>
    /// The detail in words where the app has a text for its code: an error (<c>err.&lt;code&gt;</c>) alone ("nas.auth_failed") or with what the app said it was for ("quiet_hours:Nachtsicherung"), or what happened
    /// (<c>nas.event.detail.&lt;code&gt;</c>), alone ("expired") or with more behind it ("new:&lt;the caller's reason&gt;", "up:34", "renew:lease_not_found", "backup:nas.unknown_answer@share.create#3301"; the step and DSM's number
    /// stay as they are behind the text). A caller's own words ("new:") and anything unknown are shown as they were written.
    /// </summary>
    internal static void Reason(ref Html h, string detail)
    {
        if (detail.Length == 0) return;
        if (Known(ref h, Happened, detail) || Known(ref h, "err.", detail)) return;          // what happened first: the base has general errors of the same name ("failed")
        var colon = detail.IndexOf(':');
        var head = colon > 0 ? detail[..colon] : "";
        var rest = detail[(colon + 1)..];
        if (head == "up") { h.T(Happened + "up", ("n", rest)); return; }
        if (head.Length == 0 || !Known(ref h, Happened, head))
        {
            if (head.Length > 0 && Known(ref h, "err.", head)) h.Text(" · " + rest);          // what the app said it was for
            else h.Text(detail);
            return;
        }
        h.Text(" · ");
        var end = head == "new" ? -1 : rest.IndexOfAny(['@', '#', ' ']);
        var code = end < 0 ? rest : rest[..end];
        if (head == "new" || !(head == "sleep_recheck" ? Known(ref h, "nas.sleep.", code) : Known(ref h, Happened, code) || Known(ref h, "err.", code))) h.Text(rest);          // the caller's own words are never read as a code
        else if (end >= 0) h.Text(" (" + rest[end..].Trim('@', ' ') + ")");
    }

    private const string Happened = "nas.event.detail.";

    /// <summary>Writes the text of a code. False (and nothing written) when the app has none.</summary>
    private static bool Known(ref Html h, string prefix, string code)
    {
        if (!h.Texts.TryGet(prefix + code, out _)) return false;
        h.T(prefix + code);
        return true;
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
