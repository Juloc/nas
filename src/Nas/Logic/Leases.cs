using Base.Core;

namespace Nas;

/// <summary>What a rule gives a lease: its normal length and the longest it may ever last from its start (PLAN 6).</summary>
public sealed record LeaseRule(int LeaseMinutes, int MaxMinutes);

/// <summary>"Keep it awake for me for N minutes" (PLAN 6): active until <see cref="Until"/> unless it was ended.</summary>
public sealed record Lease(Guid Id, string App, string Person, string Reason, DateTimeOffset StartedAt, DateTimeOffset Until, DateTimeOffset? RenewedAt, DateTimeOffset? EndedAt, string? EndReason)
{
    public bool IsActive(DateTimeOffset now) => EndedAt is null && now < Until;
}

/// <summary>Make, renew, expire and end a lease as pure logic. A lease that is not renewed ends by itself; one can never be renewed past its maximum counted from its start.</summary>
public static class Leases
{
    public const string Released = "released", Expired = "expired", Slept = "slept";

    /// <summary>A new lease: the asked minutes (the rule's normal length when none) within 1 and the rule's maximum.</summary>
    public static Lease Create(LeaseRule rule, string app, string person, string reason, int? minutes, DateTimeOffset now, Guid id)
    {
        var m = Math.Clamp(minutes ?? rule.LeaseMinutes, 1, rule.MaxMinutes);
        return new Lease(id, app, person, reason, now, now.AddMinutes(m), null, null, null);
    }

    /// <summary>
    /// Renews to <c>now + minutes</c>, never beyond start + maximum and never shorter than it was. A lease that has ended or run out cannot be renewed (not found: the caller asks anew, which is a wake again).
    /// </summary>
    public static Result<Lease> Renew(Lease lease, LeaseRule rule, int? minutes, DateTimeOffset now)
    {
        if (!lease.IsActive(now)) return Error.NotFound("lease.ended", "The lease has ended.");
        var m = Math.Clamp(minutes ?? rule.LeaseMinutes, 1, rule.MaxMinutes);
        var cap = lease.StartedAt.AddMinutes(rule.MaxMinutes);
        var until = now.AddMinutes(m);
        if (until > cap) until = cap;
        if (until < lease.Until) until = lease.Until;
        return lease with { Until = until, RenewedAt = now };
    }

    public static Lease End(Lease lease, DateTimeOffset now, string reason = Released) =>
        lease.EndedAt is null ? lease with { EndedAt = now, EndReason = reason } : lease;

    /// <summary>The lease marked as run out when its time has passed and nobody ended it; otherwise null.</summary>
    public static Lease? ExpireIfDue(Lease lease, DateTimeOffset now) =>
        lease.EndedAt is null && now >= lease.Until ? lease with { EndedAt = lease.Until, EndReason = Expired } : null;

    public static int ActiveCount(IEnumerable<Lease> leases, DateTimeOffset now) => leases.Count(l => l.IsActive(now));
}
