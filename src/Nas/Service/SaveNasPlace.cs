using Base.Accounts;
using Base.Core;
using Base.Service;
using Base.Web.Settings;

namespace Nas;

public sealed record NasPlaceInput(string? Address, string? Mac, string? Broadcast, int? DsmPort, bool DsmHttps, bool TrustOwnCert, string? Shares, string? PermanentClients = null, string? JulosHost = null);

/// <summary>
/// Saves where the NAS is (the area "NAS"): address, MAC, broadcast, DSM port, the shares and the JulOS machine that wakes it. A machine that was not saved before must be in the list the hub gives for the person who saves, and their sub is stored
/// with it; an unchanged machine keeps the stored person. Another address or port, or https switched off, takes the stored password away (it is typed again for the new place). The Wake-on-LAN target is no input: the stored one is kept. The history gets one line without the values.
/// </summary>
// The hub is asked only when the machine changes, inside the write's transaction (the framework has opened it): a bounded wait of JulosHosts.Wait, with nothing written or locked yet. The one rule for the form and the tool stands here.
[NoTool("the place of the NAS is changed at the form")]
public class SaveNasPlace(TimeProvider clock, HubPeople people, IJulosHosts hosts) : Service<NasPlaceInput, None>
{
    public override ServiceInfo Info => new(Op.Write, BasePermissions.Settings, Area.Admin);

    protected override Error? Validate(NasPlaceInput i) => NasInput.CleanPlace(i.Address, i.Mac, i.Broadcast, i.DsmPort, i.DsmHttps, i.TrustOwnCert, i.Shares, i.PermanentClients, i.JulosHost).Check.Error;

    protected override async ValueTask<Result<None>> Run(Call<NasPlaceInput> c)
    {
        var (place, _) = NasInput.CleanPlace(c.In.Address, c.In.Mac, c.In.Broadcast, c.In.DsmPort, c.In.DsmHttps, c.In.TrustOwnCert, c.In.Shares, c.In.PermanentClients, c.In.JulosHost);
        var cfg = await NasStore.ReadConfigAsync(c.Tx, c.Ct);
        var person = cfg.JulosPerson;
        if (place.JulosHost != cfg.JulosHost)
        {
            person = "";
            if (place.JulosHost.Length > 0)
            {
                var sub = await people.SubOfAsync(c.UserId, c.Ct);
                var list = sub is null ? MachineList.Failed(MachineState.NoSub) : await hosts.ReadAsync(sub, c.Ct);
                if (list.State == MachineState.Unreadable) return new Error(ErrorKind.Unavailable, NasErrors.HostsUnreadable, "The list of machines could not be read.");
                if (!list.Machines.Any(m => m.HasAgent && m.Id == place.JulosHost))
                    return new Error(ErrorKind.Invalid, "invalid", "This machine is not in your list.", new Dictionary<string, string> { ["julos_host"] = Validator.NotValid });
                person = sub!;
            }
        }
        var before = c.Recording ? AiRecords.Place(cfg) : null;
        await NasStore.SavePlaceAsync(c.Tx, place with { JulosPerson = person, WolTarget = cfg.WolTarget.Length > 0 ? cfg.WolTarget : "nas" }, c.Ct);
        var otherMachine = cfg.Address.Length > 0 && (!string.Equals(place.Address, cfg.Address, StringComparison.OrdinalIgnoreCase) || place.DsmPort != cfg.DsmPort);
        if (otherMachine || (cfg.DsmHttps && !place.DsmHttps)) await NasStore.ForgetForNewPlaceAsync(c.Tx, otherMachine, c.Ct);
        if (before is not null) c.Changed("update", "place", AiRecords.NasId, before, AiRecords.Place(await NasStore.ReadConfigAsync(c.Tx, c.Ct)));          // TOOL-06
        await NasStore.AddEventAsync(c.Tx, clock.GetUtcNow(), "settings", "nas", c.Caller.Name, "place", c.Ct);
        return new None();
    }
}
