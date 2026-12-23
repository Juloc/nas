using Base.Service;
using Base.Ui;
using Base.Web.Settings;
using Nas.Wake;

namespace Nas;

/// <summary>
/// The widget "NAS" (SHELL-04), a part at <c>/widgets/nas</c> that a desk frames at the tile's size. 1x1: the state as an icon and one word. 2x1: the state, one line of why or until when, and while it sleeps the button "Aufwecken" at the end.
/// The button posts to <see cref="NasWidgetWakePage"/>, which leads back to the tile. Everything comes from memory; no address. Kit parts only, no colour but the tone of the state.
/// </summary>
[Part(Address, BasePermissions.Settings)]
public sealed class NasWidget(ReadNasWidget read) : Widget
{
    public const string Address = "/widgets/nas";

    /// <summary>The address of the tile that is 4x2 cells, the wide one (the frame asks for cells, decision 900: "2x1" would read as two cells).</summary>
    public const string WideAddress = Address + "?size=4x2";

    private WidgetView _view = null!;
    private string? _failed;

    protected override IReadOnlyList<string> Sizes => [WidgetSize.Small, WidgetSize.Wide];

    protected override async ValueTask LoadData(PageContext c)
    {
        var r = await c.Run(read, default);
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _view = r.Value;
        _failed = c.Query("failed") is { Length: > 0 } code ? (code == "nas.no_waker" ? "nas.widget.no_waker" : "nas.widget.failed") : null;
    }

    protected override IComponent Content(string size)
    {
        var (icon, tone) = _view.State switch
        {
            NasStates.Asleep => (Ic.Moon, (string?)null),
            NasStates.Waking => (Ic.Refresh, null),
            NasStates.Awake => (Ic.Sun, "c"),
            _ => (Ic.Help, null),
        };
        var wide = size == WidgetSize.Wide;
        IComponent[] end = wide && _view.State == NasStates.Asleep
            ? [new Form(NasWidgetWakePage.Address, new Button("nas.widget.wake", ButtonKind.Primary) { Size = ButtonSize.Small }) { Layout = "" }]
            : [];
        return new RowList(new ListRow(new Lead(icon, tone), new T("nas.widget." + _view.State), wide ? new Line(_view, _failed) : null, end)) { Variant = ListVariant.Dense };
    }

    private sealed class Line(WidgetView view, string? failed) : IComponent
    {
        public void Write(ref Html h)
        {
            if (failed is not null) { h.T(failed); return; }
            switch (view.State)
            {
                case NasStates.Asleep:
                    if (view.NextWindow is { } next) { h.T("nas.widget.next"); h.Text(" "); At(ref h, next); }
                    break;
                case NasStates.Waking:
                    h.T("nas.widget.sent");
                    break;
                case NasStates.Awake:
                    if (view.Until is { } until)
                    {
                        h.T("nas.widget.until"); h.Text(" "); At(ref h, until); h.Text(" (");
                        if (view.Label is { } label) h.Text(label); else h.T(view.LabelKey!);
                        h.Text(")");
                    }
                    else if (view.LabelKey is { } key) h.T(key);
                    else if (view.Reason is { } reason && h.Texts.TryGet("nas.sleep." + reason, out _)) h.T("nas.sleep." + reason);
                    break;
                default:
                    h.T(view.Automatics ? "nas.widget.no_look" : "nas.widget.automatics_off");
                    break;
            }
        }

        // the time of day; another day than today says its weekday first
        private static void At(ref Html h, DateTimeOffset at)
        {
            var zone = h.Context.Zone;
            var day = TimeZoneInfo.ConvertTime(at, zone).Date;
            if (day != TimeZoneInfo.ConvertTime(h.Context.Now, zone).Date) { h.Text(h.Texts.Format.Weekdays[((int)day.DayOfWeek + 6) % 7]); h.Text(" "); }
            h.Clock(at);
        }
    }
}
