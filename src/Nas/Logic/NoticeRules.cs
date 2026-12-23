using Base.Accounts;
using Base.Ui;
using Base.Web.Notifications;

namespace Nas;

/// <summary>The three kinds of trouble the administrators are told about, as the rows of the table <c>notices</c> name them.</summary>
public static class NoticeKinds
{
    public const string WakeFailed = "wake_failed", StayedAwake = "stayed_awake", BackupFailed = "backup_failed";
}

/// <summary>What was told last about one kind: when (null: never), and whether the NAS has slept since.</summary>
public sealed record ToldState(DateTimeOffset? ToldAt, bool SleptSince);

/// <summary>When to tell, as pure logic: no clock of its own, no I/O.</summary>
public static class NoticeRules
{
    /// <summary>At most one notice of a kind in this time.</summary>
    public static readonly TimeSpan Between = TimeSpan.FromHours(24);

    /// <summary>The NAS is "stuck awake" only after more than this in a row.</summary>
    public static readonly TimeSpan StuckAfter = TimeSpan.FromHours(12);

    public static bool May(string kind, ToldState last, DateTimeOffset now) =>
        last.ToldAt is not { } told || (now - told >= Between && (kind != NoticeKinds.StayedAwake || last.SleptSince));

    // the reasons that are trouble when nothing else holds the NAS awake
    private static bool Trouble(string reason) => reason is SleepDecision.Connections or SleepDecision.FactsUnknown or SleepDecision.NoVolumes or SleepDecision.Degraded;

    /// <summary>
    /// Since when nothing but trouble holds the NAS awake, after one more verdict. A window, the care window, "stay awake", a lease, a running job or the pause switch ends the run; the grace time after a connection closed neither starts nor
    /// ends one (a connection that comes and goes keeps the NAS awake all the same); the minimum time after a wake may stand beside the trouble.
    /// </summary>
    public static DateTimeOffset? StuckSince(DateTimeOffset? before, SleepVerdict verdict, DateTimeOffset now)
    {
        if (verdict.Code == SleepDecision.Grace) return before;
        if (verdict.Action == SleepAction.Sleep || !verdict.Reasons.Any(Trouble) || verdict.Reasons.Any(r => !Trouble(r) && r != SleepDecision.MinAwake)) return null;
        return before ?? now;
    }

    public static bool StuckTooLong(DateTimeOffset? since, DateTimeOffset now) => since is { } s && now - s > StuckAfter;

    /// <summary>The reasons of a verdict the notice names.</summary>
    public static IReadOnlyList<string> Named(SleepVerdict verdict) => [.. verdict.Reasons.Where(Trouble)];
}

/// <summary>The words of the notices in one person's language. No address, no key and no text of another machine: only the app's own texts and numbers.</summary>
public static class NoticeText
{
    public static NotificationDraft WakeFailed(TextSet words, bool noAnswer) =>
        new("nas.wake-failed", Plain(words, "nas.notice.wake.title"), Plain(words, noAnswer ? "nas.notice.wake.answer" : "nas.notice.wake.send"), NasHistoryPage.Address, "warn", "nas.wake-failed");

    public static NotificationDraft StayedAwake(TextSet words, IReadOnlyList<string> reasons, int devices)
    {
        var why = string.Join(", ", reasons.Select(r => Plain(words, "nas.sleep." + r)
            + (r == SleepDecision.Connections && devices > 0 ? " (" + Plain(words, "nas.notice.stayed.devices", ("n", devices.ToString(System.Globalization.CultureInfo.InvariantCulture))) + ")" : "")));
        return new("nas.stayed-awake", Plain(words, "nas.notice.stayed.title"), Plain(words, "nas.notice.stayed.body", ("why", why)), NasRulesPage.Address, "warn", "nas.stayed-awake");
    }

    public static NotificationDraft BackupFailed(TextSet words) =>
        new("nas.backup-failed", Plain(words, "nas.notice.backup.title"), Plain(words, "nas.notice.backup.body"), NasHistoryPage.Address, "warn", "nas.backup-failed");

    private static string Plain(TextSet words, string key, params (string Name, string Value)[] values) => PersonTexts.Plain(words, key, values);
}
