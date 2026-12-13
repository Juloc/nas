using Base.Accounts;
using Base.Core;
using Base.Service;
using Base.Web.Settings;

namespace Nas;

/// <summary>The account name and the password field of the area "Zugang". A password that is empty is not a change: the sealed one stays.</summary>
public sealed record NasAccessInput(string? AccountName, string? Password);

/// <summary>
/// Saves the DSM account (DECISIONS 5): the name, and a new password only when one is typed. It is an administrator's password for a machine on the network, so the step needs the confirming press (AUTH-15, <c>nas.set_account</c>). The password is sealed
/// at once (<see cref="NasStore.SealPassword"/>), is never read back, and the history line says only that the account or the password changed.
/// </summary>
[NoTool("an AI never types the password of the NAS account")]
public sealed class SaveNasAccess(NasStore store, TimeProvider clock) : Service<NasAccessInput, None>
{
    public const string Purpose = "nas.set_account";

    public override ServiceInfo Info => new(Op.Write, BasePermissions.Settings, Area.Admin) { StepUp = Purpose, Secret = true };

    protected override Error? Validate(NasAccessInput i) => NasInput.CleanAccess(i.AccountName, i.Password).Check.Error;

    protected override async ValueTask<Result<None>> Run(Call<NasAccessInput> c)
    {
        var (access, _) = NasInput.CleanAccess(c.In.AccountName, c.In.Password);
        await store.SaveAccessAsync(c.Tx, access, c.Ct);
        await NasStore.AddEventAsync(c.Tx, clock.GetUtcNow(), "settings", "nas", c.Caller.Name, access.NewPassword is null ? "account" : "account_password", c.Ct);
        return new None();
    }
}
