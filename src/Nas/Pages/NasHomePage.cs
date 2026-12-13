using Base.Service;
using Base.Ui;

namespace Nas;

/// <summary>
/// The address "/" (where a sign-in leads): the app has no page of its own besides the settings forms in this first milestone (DECISIONS 12), so it leads on to the settings.
/// </summary>
[Page("/", Permissions.Session)]
public sealed class NasHomePage : Page
{
    public override ValueTask Load(PageContext c)
    {
        c.Redirect("/settings");
        return ValueTask.CompletedTask;
    }

    public override void Define(PageBody page) => page.Title("nas.title");
}
