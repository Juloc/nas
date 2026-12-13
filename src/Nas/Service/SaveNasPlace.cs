using Base.Accounts;
using Base.Core;
using Base.Service;
using Base.Web.Settings;

namespace Nas;

public sealed record NasPlaceInput(string? Address, string? Mac, string? Broadcast, int? DsmPort, bool DsmHttps, bool TrustOwnCert, string? Shares, string? PermanentClients = null);

/// <summary>Saves where the NAS is (the area "NAS"): address, MAC, broadcast, DSM port and the shares. The history gets one line without the values.</summary>
[NoTool("the place of the NAS is changed at the form")]
public sealed class SaveNasPlace(TimeProvider clock) : Service<NasPlaceInput, None>
{
    public override ServiceInfo Info => new(Op.Write, BasePermissions.Settings, Area.Admin);

    protected override Error? Validate(NasPlaceInput i) => NasInput.CleanPlace(i.Address, i.Mac, i.Broadcast, i.DsmPort, i.DsmHttps, i.TrustOwnCert, i.Shares, i.PermanentClients).Check.Error;

    protected override async ValueTask<Result<None>> Run(Call<NasPlaceInput> c)
    {
        var (place, _) = NasInput.CleanPlace(c.In.Address, c.In.Mac, c.In.Broadcast, c.In.DsmPort, c.In.DsmHttps, c.In.TrustOwnCert, c.In.Shares, c.In.PermanentClients);
        await NasStore.SavePlaceAsync(c.Tx, place, c.Ct);
        await NasStore.AddEventAsync(c.Tx, clock.GetUtcNow(), "settings", "nas", c.Caller.Name, "place", c.Ct);
        return new None();
    }
}
