using Base.Core;
using Base.Service;
using Base.Web.Settings;

namespace Nas.Wake;

/// <summary>What the widget shows, from what the loop stored: one trip, no probe, the NAS is never asked.</summary>
[NoTool("nas_status says this to the AI")]
public sealed class ReadNasWidget(Zones zones, TimeProvider clock) : Service<None, WidgetView>
{
    public override ServiceInfo Info => new(Op.Read, BasePermissions.Settings, Area.Admin);

    protected override async ValueTask<Result<WidgetView>> Run(Call<None> c)
    {
        var (cfg, windows, live) = await NasStore.ReadStateAsync(c.Sql, c.Ct);
        return WidgetView.Build(cfg, windows, live, clock.GetUtcNow(), zones.Default);
    }
}
