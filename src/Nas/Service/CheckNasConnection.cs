using Base.Accounts;
using Base.Core;
using Base.Data;
using Base.Service;
using Base.Web.Settings;
using Npgsql;

namespace Nas;

/// <summary>
/// "Verbindung prüfen": one login, one read that only an administrator may make, one logout, with the account as saved. It answers ok or an error with a code (<see cref="NasErrors"/>), writes one line to the history (the code only) and never shows the
/// password. It does not need the automatics and it is the only thing besides the loop that talks to the NAS.
/// </summary>
// Execute: the call goes to another machine and must not hold a transaction or the request's connection (SVC-01); it opens its own for the two short statements, which PERF-02 lets an Execute service do.
[NoTool("checking the account sends the password to the NAS; only the owner does that")]
public sealed class CheckNasConnection(NpgsqlDataSource db, NasStore store, NasAdapters adapters, TimeProvider clock) : Service<None, None>
{
    public override ServiceInfo Info => new(Op.Execute, BasePermissions.Settings, Area.Admin);

    protected override async ValueTask<Result<None>> Run(Call<None> c)
    {
        var (_, connection) = await db.InTransactionAsync(async (conn, tx) =>
        {
            var t = SqlTx.Over(conn, tx);
            var row = await NasStore.ReadConfigAsync(t, c.Ct);
            return (row, await store.OpenConnectionAsync(t, row, c.Ct));
        }, c.Ct);
        Result<None> result = connection is null
            ? NasErrors.Of(NasErrors.NotConfigured, "The address, the account and the password are needed first.")
            : await adapters.Create(connection).CheckAsync(c.Ct);
        var code = result.Ok ? "ok" : result.Error!.Code;
        await db.InTransactionAsync(async (conn, tx) => await NasStore.AddEventAsync(SqlTx.Over(conn, tx), clock.GetUtcNow(), "check", "nas", c.Caller.Name, code, c.Ct), c.Ct);
        return result;
    }
}
