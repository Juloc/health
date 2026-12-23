using Base.Ui;
using Health.Entries;

namespace Health.Sources;

/// <summary>"Datenschutz": in full what is read from Google, where it lies, who sees it and how it goes away again (Google asks an app for such a page). Fixed words only.</summary>
[Page(GoogleCard.Privacy, Perms.Read)]
public sealed class PrivacyPage : Page
{
    private static readonly string[] Parts = ["read", "stored", "seen", "google", "ai", "delete", "rules"];

    public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;

    public override void Define(PageBody page)
    {
        page.Title("privacy.title").Back("/quellen");
        foreach (var part in Parts) page.Add(new Card("privacy." + part, new El(Tag.P, new T("privacy." + part + "_text"))));
    }
}
