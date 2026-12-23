using Base.Service;
using Base.Ui;
using Base.Web.Settings;
using Nas.Wake;

namespace Nas;

/// <summary>Takes the post of the widget's button "Aufwecken" (the form's token and origin are checked as for every form) and leads back to the tile; a refusal is told in the tile's line.</summary>
[Page(Address, BasePermissions.Settings, PostOnly = true, MaxBody = 4096)]
public sealed class NasWidgetWakePage(WakeNasNow wake) : Page
{
    public const string Address = "/widgets/nas/wake";

    public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var r = await c.Run(wake, default);
        return PageResult.Redirect(r.Ok ? NasWidget.WideAddress : NasWidget.WideAddress + "&failed=" + Uri.EscapeDataString(r.Error!.Code));
    }

    public override void Define(PageBody page) => page.Title("nas.title");
}
