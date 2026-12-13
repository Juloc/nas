using Base.Service;
using Base.Ui;
using Base.Web.Settings;

namespace Nas;

/// <summary>The settings of the app: the base's standard list of areas (the phone shows it as a list; the wide screen has the same areas in its side menu) and where the NAS app's own areas begin.</summary>
[Page("/settings", Permissions.Session)]
public sealed class NasSettingsPage : Page
{
    public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;

    public override void Define(PageBody page)
    {
        page.Title("settings.title").Layout("narrow stack");
        page.Add(new SettingsAreas());
    }
}
