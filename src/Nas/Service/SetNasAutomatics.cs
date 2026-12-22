using Base.Accounts;
using Base.Core;
using Base.Service;
using Base.Web.Settings;

namespace Nas;

/// <summary>
/// Turns the automatics on or off (the pause switch of PLAN 6, turned round). Turning on needs an address and an account with a password; turning off is always allowed and is the safe state: the app then never contacts the NAS and never puts it to sleep.
/// </summary>
[NoTool("the automatics of the NAS are turned on by the owner at the form")]
public sealed class SetNasAutomatics(TimeProvider clock) : Service<bool, None>
{
    internal ValueTask<Result<None>> Apply(Call<bool> c) => Run(c);   // the tool <c>nas_set_automatics</c> names its argument and calls this

    public override ServiceInfo Info => new(Op.Write, BasePermissions.Settings, Area.Admin);

    protected override async ValueTask<Result<None>> Run(Call<bool> c)
    {
        if (c.In)
        {
            var cfg = await NasStore.ReadConfigAsync(c.Tx, c.Ct);
            if (!cfg.CanContact) return Error.Conflict("nas.not_configured", "The address, the account and the password are needed first.");
        }
        await NasStore.SetAutomaticsAsync(c.Tx, c.In, c.Ct);
        await NasStore.AddEventAsync(c.Tx, clock.GetUtcNow(), "settings", "nas", c.Caller.Name, c.In ? "automatics_on" : "automatics_off", c.Ct);
        return new None();
    }
}
