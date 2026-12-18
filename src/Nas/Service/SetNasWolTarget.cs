using Base.Accounts;
using Base.Core;
using Base.Data;
using Base.Service;
using Base.Web.Settings;
using Npgsql;

namespace Nas;

/// <summary>What setting the Wake-on-LAN target came to: "set", "fixed" (a hand line of that name stands on the agent and wins) or "skipped" (the MAC or the waker is not filled in yet, nothing was sent).</summary>
public sealed record NasWolTargetAnswer(string Outcome);

/// <summary>
/// After the area "NAS" is saved: tells the JulOS host agent the Wake-on-LAN target (its name, the NAS's MAC and broadcast), so nobody writes the line <c>wol nas &lt;MAC&gt;</c> on the server by hand (agent 0.14.2). Sends nothing while the MAC,
/// the machine, the person or the target name is empty. Writes one history line with the outcome or the code, never the MAC.
/// </summary>
// Execute: the call goes to another machine and must not hold a transaction or the request's connection (SVC-01); it opens its own for the two short statements, like CheckNasConnection.
[NoTool("the target is set with the form of the area NAS")]
public sealed class SetNasWolTarget(NpgsqlDataSource db, IWaker waker, TimeProvider clock) : Service<None, NasWolTargetAnswer>
{
    public override ServiceInfo Info => new(Op.Execute, BasePermissions.Settings, Area.Admin);

    protected override async ValueTask<Result<NasWolTargetAnswer>> Run(Call<None> c)
    {
        var cfg = await db.InTransactionAsync(async (conn, tx) => await NasStore.ReadConfigAsync(SqlTx.Over(conn, tx), c.Ct), c.Ct);
        if (cfg.Mac.Length == 0 || !cfg.CanWake) return new NasWolTargetAnswer("skipped");
        var r = await waker.SetTargetAsync(new WakeTarget(cfg.JulosHost, cfg.JulosPerson, cfg.WolTarget), cfg.Mac, cfg.Broadcast, c.Ct);
        var detail = "wol_target:" + (r.Ok ? r.Value : r.Error!.Code);          // the history shows a code in words (NasHistoryPage.Reason)
        await db.InTransactionAsync(async (conn, tx) => await NasStore.AddEventAsync(SqlTx.Over(conn, tx), clock.GetUtcNow(), "settings", "nas", c.Caller.Name, detail, c.Ct), c.Ct);
        return r.Ok ? new NasWolTargetAnswer(r.Value) : r.Error!;
    }
}
