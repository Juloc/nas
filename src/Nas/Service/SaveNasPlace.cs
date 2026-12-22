using Base.Accounts;
using Base.Core;
using Base.Service;
using Base.Web.Settings;

namespace Nas;

public sealed record NasPlaceInput(string? Address, string? Mac, string? Broadcast, int? DsmPort, bool DsmHttps, bool TrustOwnCert, string? Shares, string? PermanentClients = null, string? JulosHost = null, string? JulosPerson = null, string? WolTarget = null);

/// <summary>Saves where the NAS is (the area "NAS"): address, MAC, broadcast, DSM port, the shares and the waker (JulOS host, person, Wake-on-LAN target). The history gets one line without the values.</summary>
[NoTool("the place of the NAS is changed at the form")]
public class SaveNasPlace(TimeProvider clock) : Service<NasPlaceInput, None>
{
    public override ServiceInfo Info => new(Op.Write, BasePermissions.Settings, Area.Admin);

    protected override Error? Validate(NasPlaceInput i) => NasInput.CleanPlace(i.Address, i.Mac, i.Broadcast, i.DsmPort, i.DsmHttps, i.TrustOwnCert, i.Shares, i.PermanentClients, i.JulosHost, i.JulosPerson, i.WolTarget).Check.Error;

    protected override async ValueTask<Result<None>> Run(Call<NasPlaceInput> c)
    {
        var (place, _) = NasInput.CleanPlace(c.In.Address, c.In.Mac, c.In.Broadcast, c.In.DsmPort, c.In.DsmHttps, c.In.TrustOwnCert, c.In.Shares, c.In.PermanentClients, c.In.JulosHost, c.In.JulosPerson, c.In.WolTarget);
        var before = c.Recording ? AiRecords.Place(await NasStore.ReadConfigAsync(c.Tx, c.Ct)) : null;
        await NasStore.SavePlaceAsync(c.Tx, place, c.Ct);
        if (before is not null) c.Changed("update", "place", AiRecords.NasId, before, AiRecords.Place(await NasStore.ReadConfigAsync(c.Tx, c.Ct)));          // TOOL-06
        await NasStore.AddEventAsync(c.Tx, clock.GetUtcNow(), "settings", "nas", c.Caller.Name, "place", c.Ct);
        return new None();
    }
}
