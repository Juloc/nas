namespace Nas.Tests;

public class LeasesTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 14, 19, 0, 0, TimeSpan.Zero);
    private static readonly LeaseRule Files = new(30, 240);
    private static readonly LeaseRule Ai = new(10, 15);

    private static Lease Make(LeaseRule rule, int? minutes = null) => Leases.Create(rule, "files", "Ines", "open folder", minutes, T0, Guid.NewGuid());

    [Fact]
    public void A_lease_gets_the_normal_length_or_the_asked_one_within_the_maximum()
    {
        Assert.Equal(T0.AddMinutes(30), Make(Files).Until);
        Assert.Equal(T0.AddMinutes(45), Make(Files, 45).Until);
        Assert.Equal(T0.AddMinutes(240), Make(Files, 9999).Until);     // never over the maximum
        Assert.Equal(T0.AddMinutes(1), Make(Files, 0).Until);          // never less than a minute
    }

    [Fact]
    public void A_lease_is_active_until_its_time_and_not_after()
    {
        var l = Make(Files);
        Assert.True(l.IsActive(T0.AddMinutes(29).AddSeconds(59)));
        Assert.False(l.IsActive(T0.AddMinutes(30)));
    }

    [Fact]
    public void Renewing_moves_the_end_forward_from_now()
    {
        var l = Make(Files);
        var r = Leases.Renew(l, Files, null, T0.AddMinutes(25));
        Assert.True(r.Ok);
        Assert.Equal(T0.AddMinutes(55), r.Value.Until);
        Assert.Equal(T0.AddMinutes(25), r.Value.RenewedAt);
    }

    [Fact]
    public void Renewing_never_passes_the_maximum_from_the_start_and_the_ai_gets_no_more_than_15_minutes()
    {
        var l = Make(Ai);
        var r = Leases.Renew(l, Ai, null, T0.AddMinutes(8));           // would be 18 minutes after the start
        Assert.Equal(T0.AddMinutes(15), r.Value.Until);
        var again = Leases.Renew(r.Value, Ai, null, T0.AddMinutes(14));
        Assert.Equal(T0.AddMinutes(15), again.Value.Until);
    }

    [Fact]
    public void Renewing_never_shortens_a_lease()
    {
        var l = Make(Files, 120);
        Assert.Equal(T0.AddMinutes(120), Leases.Renew(l, Files, 5, T0.AddMinutes(10)).Value.Until);
    }

    [Fact]
    public void An_expired_or_ended_lease_cannot_be_renewed()
    {
        var l = Make(Files);
        Assert.Equal("lease.ended", Leases.Renew(l, Files, null, T0.AddMinutes(31)).Error!.Code);
        var ended = Leases.End(l, T0.AddMinutes(5));
        Assert.Equal("lease.ended", Leases.Renew(ended, Files, null, T0.AddMinutes(6)).Error!.Code);
    }

    [Fact]
    public void Ending_is_final_and_keeps_the_first_end()
    {
        var l = Make(Files);
        var ended = Leases.End(l, T0.AddMinutes(5));
        Assert.False(ended.IsActive(T0.AddMinutes(5)));
        Assert.Equal("released", ended.EndReason);
        Assert.Equal(T0.AddMinutes(5), Leases.End(ended, T0.AddMinutes(9), "slept").EndedAt);
    }

    [Fact]
    public void A_lease_that_is_not_renewed_expires_by_itself_and_only_once()
    {
        var l = Make(Files);
        Assert.Null(Leases.ExpireIfDue(l, T0.AddMinutes(29)));
        var e = Leases.ExpireIfDue(l, T0.AddMinutes(31))!;
        Assert.Equal("expired", e.EndReason);
        Assert.Equal(l.Until, e.EndedAt);
        Assert.Null(Leases.ExpireIfDue(e, T0.AddMinutes(40)));
    }

    [Fact]
    public void Only_active_leases_count()
    {
        var a = Make(Files); var b = Make(Files, 5); var c = Leases.End(Make(Files), T0);
        Assert.Equal(1, Leases.ActiveCount([a, b, c], T0.AddMinutes(10)));
    }
}
