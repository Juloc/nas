using Base.Accounts;
using Base.Data;
using Base.Ui;
using Base.Web.Notifications;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Nas;

/// <summary>What was told is kept in the database; an interface so a test runs without one.</summary>
public interface INoticeStore
{
    /// <summary>True when this kind may be told now; the row is then written in the same transaction, so the notice is claimed once.</summary>
    Task<bool> ClaimAsync(string kind, DateTimeOffset now, CancellationToken ct);
    /// <summary>The NAS was seen asleep: the "did not sleep" notice may be told again (after <see cref="NoticeRules.Between"/>).</summary>
    Task SleptAsync(CancellationToken ct);
    Task<IReadOnlyList<Guid>> AdminsAsync(CancellationToken ct);
}

/// <summary>How a notice reaches one person.</summary>
public interface INoticeSender
{
    Task SendAsync(Guid person, Func<TextSet, NotificationDraft> draft, CancellationToken ct);
}

/// <summary>
/// Tells the administrators when waking or sleeping goes wrong. Call it after the write it tells about has committed. It never throws (a cancel aside): a notice that fails is a line of the log with the fault's type, never a fault of the loop or of a
/// request. The claim comes first, so a notice that could not be sent is not tried again for <see cref="NoticeRules.Between"/>.
/// </summary>
public sealed class NasNotices(INoticeStore store, INoticeSender sender, TimeProvider clock, ILogger<NasNotices> log)
{
    public Task WakeFailedAsync(bool noAnswer, CancellationToken ct) => TellAsync(NoticeKinds.WakeFailed, w => NoticeText.WakeFailed(w, noAnswer), ct);

    public Task StayedAwakeAsync(IReadOnlyList<string> reasons, int devices, CancellationToken ct) => TellAsync(NoticeKinds.StayedAwake, w => NoticeText.StayedAwake(w, reasons, devices), ct);

    public Task BackupFailedAsync(CancellationToken ct) => TellAsync(NoticeKinds.BackupFailed, NoticeText.BackupFailed, ct);

    public Task SleptAsync(CancellationToken ct) => Quietly(() => store.SleptAsync(ct), ct);

    private Task TellAsync(string kind, Func<TextSet, NotificationDraft> draft, CancellationToken ct) =>
        Quietly(async () =>
        {
            if (!await store.ClaimAsync(kind, clock.GetUtcNow(), ct)) return;
            foreach (var person in await store.AdminsAsync(ct))
                await Quietly(() => sender.SendAsync(person, draft, ct), ct);          // one failed send never stops the next person
        }, ct);

    private async Task Quietly(Func<Task> work, CancellationToken ct)
    {
        try { await work(); }
        catch (Exception e) when (!(e is OperationCanceledException && ct.IsCancellationRequested)) { log.LogWarning("A notice about the NAS failed ({Type}).", e.GetType().Name); }          // never the text
    }
}

/// <summary>The table <c>notices</c> and the administrators who can sign in; every call is one transaction of its own.</summary>
public sealed class PgNoticeStore(NpgsqlDataSource db) : INoticeStore
{
    public Task<bool> ClaimAsync(string kind, DateTimeOffset now, CancellationToken ct) =>
        db.InTransactionAsync(async (conn, tx) =>
        {
            var t = SqlTx.Over(conn, tx);
            var last = (await t.QueryAsync("select told_at, slept from notices where kind = $1 for update",
                static r => new ToldState(r.IsDBNull(0) ? null : r.GetFieldValue<DateTimeOffset>(0), r.GetBoolean(1)), ct, kind))[0];
            if (!NoticeRules.May(kind, last, now)) return false;
            await t.ExecAsync("update notices set told_at = $2, slept = false where kind = $1", ct, kind, now);
            return true;
        }, ct);

    public Task SleptAsync(CancellationToken ct) =>
        db.InTransactionAsync(async (conn, tx) => await SqlTx.Over(conn, tx).ExecAsync("update notices set slept = true where kind = $1 and not slept", ct, NoticeKinds.StayedAwake), ct);

    public Task<IReadOnlyList<Guid>> AdminsAsync(CancellationToken ct) =>
        db.InTransactionAsync<IReadOnlyList<Guid>>(async (conn, tx) =>
            await SqlTx.Over(conn, tx).QueryAsync("select id from users where state = 'active' and $1 = any(roles) order by id", static r => r.GetGuid(0), ct, Roles.Admin), ct);
}

/// <summary>The bell (and the phone's push) of the person, in the person's language.</summary>
public sealed class BellNoticeSender(Notifier notifier, PersonTexts words) : INoticeSender
{
    public async Task SendAsync(Guid person, Func<TextSet, NotificationDraft> draft, CancellationToken ct) =>
        await notifier.SendAsync(person, draft(await words.ForAsync(person, ct)), ct);
}
