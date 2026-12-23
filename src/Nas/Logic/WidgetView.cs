namespace Nas;

/// <summary>
/// What the widget shows: the state (the four words of the tile; "sleeping soon" counts as awake), the moment the NAS stays awake until and what holds it then (the words of a window, or a text key), else the code of a reason, and for a sleeping
/// NAS the next start of a window. No address and no name of another machine.
/// </summary>
public sealed record WidgetView(string State, DateTimeOffset? Until, string? Label, string? LabelKey, string? Reason, DateTimeOffset? NextWindow, bool Automatics)
{
    public static WidgetView Build(NasConfig cfg, IReadOnlyList<WindowRow> windows, IReadOnlyList<Lease> live, DateTimeOffset now, TimeZoneInfo zone)
    {
        var status = StatusView.Build(cfg, windows, live, now, zone);
        var state = status.State == NasStates.SleepingSoon ? NasStates.Awake : status.State;
        if (state == NasStates.Asleep) return new WidgetView(state, null, null, null, null, status.NextWindow, cfg.Automatics);
        if (state != NasStates.Awake) return new WidgetView(state, null, null, null, null, null, cfg.Automatics);

        // what lasts longest says until when and why
        var open = Windows.Evaluate(now, zone, windows, new CareWindow(cfg.CareFrom, cfg.CareTo), new WindowOverrides(cfg.SkipDate, cfg.StayUntil)).Open;
        var holds = open.Select(w => (w.Ends, Label: w.Kind == WindowKind.Weekly && w.Label.Length > 0 ? w.Label : null,
                Key: w.Kind switch { WindowKind.Care => "nas.widget.care", WindowKind.Stay => "nas.widget.stay", _ => w.Label.Length > 0 ? null : "nas.widget.window" }))
            .Concat(live.Where(l => l.IsActive(now)).Select(l => (Ends: l.Until, Label: (string?)null, Key: (string?)"nas.widget.lease")))
            .OrderByDescending(h => h.Ends).ToList();
        if (holds.Count > 0) return new WidgetView(state, holds[0].Ends, holds[0].Label, holds[0].Key, null, null, cfg.Automatics);
        return status.State == NasStates.SleepingSoon
            ? new WidgetView(state, null, null, "nas.widget.soon", null, null, cfg.Automatics)
            : new WidgetView(state, null, null, null, status.Reason, null, cfg.Automatics);
    }
}
