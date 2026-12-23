using Base.Core;
using System.Globalization;
using System.Text.RegularExpressions;

namespace Nas;

/// <summary>What the forms of the areas "Zeitfenster" and "Weckregeln" check, once, for the page and for the service: every wrong field is named at once (FORM-02). Pure: no clock, no I/O.</summary>
public static partial class NasInput
{
    /// <summary>The most weekly windows the plan holds (PLAN 7).</summary>
    public const int MaxWindows = 12;

    /// <summary>The longest name of an app: the database keeps it in a column that holds 31 characters (rules.app, events.app).</summary>
    public const int MaxAppName = 31;

    [GeneratedRegex(@"^[a-z][a-z0-9]*(-[a-z0-9]+)*$")]
    private static partial Regex AppPattern();

    /// <summary>"07:30" as the minute of the day (450), or null when it is no time of day. Only the form of a time field: two digits, a colon, two digits.</summary>
    public static int? ParseTime(string? s)
    {
        var t = (s ?? "").Trim();
        if (t.Length != 5 || t[2] != ':' || !char.IsAsciiDigit(t[0]) || !char.IsAsciiDigit(t[1]) || !char.IsAsciiDigit(t[3]) || !char.IsAsciiDigit(t[4])) return null;
        var h = int.Parse(t[..2], CultureInfo.InvariantCulture);
        var m = int.Parse(t[3..], CultureInfo.InvariantCulture);
        return h < 24 && m < 60 ? h * 60 + m : null;
    }

    /// <summary>450 as "07:30", the value of a time field.</summary>
    public static string FormatTime(int minuteOfDay) => $"{minuteOfDay / 60:00}:{minuteOfDay % 60:00}";

    public sealed record Window(string Label, int Days, int FromMin, int ToMin);

    /// <summary>A weekly window: a label of 1 to 40 characters, at least one day (1 Monday to 7 Sunday, as the chips post them), a start and an end that differ.</summary>
    public static (Window Value, Validator Check) CleanWindow(string? label, IEnumerable<string>? days, string? from, string? to)
    {
        var v = new Validator();
        var l = v.Text("label", label, 40);
        var mask = 0;
        foreach (var d in days ?? [])
        {
            if (int.TryParse(d, NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n is >= 1 and <= 7) mask |= 1 << (n - 1);
            else { v.Fail("days", Validator.NotValid); break; }
        }
        if (mask == 0) v.Fail("days", Validator.Required);
        var f = Time(v, "from", from);
        var t = Time(v, "to", to);
        if (v.Ok && f == t) v.Fail("to", Validator.NotValid);
        return (new Window(l, mask, f, t), v);
    }

    public sealed record Care(int FromMin, int ToMin);

    /// <summary>The care window: a start and an end that differ (an end before the start runs over midnight).</summary>
    public static (Care Value, Validator Check) CleanCare(string? from, string? to)
    {
        var v = new Validator();
        var f = Time(v, "care_from", from);
        var t = Time(v, "care_to", to);
        if (v.Ok && f == t) v.Fail("care_to", Validator.NotValid);
        return (new Care(f, t), v);
    }

    public sealed record Rule(string App, string Kind, int EveryMinutes, int HoursFrom, int HoursTo, int LeaseMinutes, int LeaseMax);

    /// <summary>
    /// The rule of one app: its name (kebab-case, 1 to 31 characters; only checked for a new rule, an existing one keeps its name), the kind, the least minutes between two leases, the hours it may ask in (equal: all day), the lease length and its maximum.
    /// </summary>
    public static (Rule Value, Validator Check) CleanRule(string? app, string? kind, int? every, string? hoursFrom, string? hoursTo, int? leaseMinutes, int? leaseMax, bool isNew)
    {
        var v = new Validator();
        var a = (app ?? "").Trim();
        if (isNew)
        {
            if (a.Length == 0) v.Fail("app", Validator.Required);
            else if (a.Length > MaxAppName) v.Fail("app", Validator.TooLong);
            else if (!AppPattern().IsMatch(a)) v.Fail("app", Validator.NotValid);
        }
        var k = v.OneOf("kind", kind, ["ask", "auto", "own"]);
        var e = v.Int("every", every, 0, 1440);
        var hf = Time(v, "hours_from", hoursFrom);
        var ht = Time(v, "hours_to", hoursTo);
        var lm = v.Int("lease_minutes", leaseMinutes, 1, 1440);
        var lx = v.Int("lease_max", leaseMax, 1, 1440);
        if (v.Ok && lx < lm) v.Fail("lease_max", Validator.OutOfRange);
        return (new Rule(a, k, e, hf, ht, lm, lx), v);
    }

    private static int Time(Validator v, string field, string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) { v.Fail(field, Validator.Required); return 0; }
        if (ParseTime(text) is { } m) return m;
        v.Fail(field, Validator.NotValid);
        return 0;
    }
}
