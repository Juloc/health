using Base.Service;
using Base.Ui;

namespace Health.Settings;

/// <summary>
/// The settings of the app: the areas of the base (the look, the account, the devices, the people, the installation), which are pages of the base. The app has no setting of its own yet (units and goals come with their slices). Any signed-in person may open it.
/// </summary>
[Page("/settings", Permissions.Session)]
public sealed class SettingsPage : Page
{
    public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;

    public override void Define(PageBody page)
    {
        page.Title("settings.title").Layout("narrow stack");
        page.Add(new SettingsAreas());
    }
}
