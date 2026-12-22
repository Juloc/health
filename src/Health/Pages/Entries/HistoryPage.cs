using Base.Core;
using Base.Service;
using Base.Ui;
using Base.Web.Settings;

namespace Health.Entries;

/// <summary>
/// "Verlauf" of the menu. A get leads on to the kind chosen last (the person's setting <see cref="Setting"/>), else to the weight; the choice of a kind on the page of a kind posts here (a change takes a form with the token, SEC-04), is kept and leads
/// to that kind with the same span. The address holds the kind and the span, never a value.
/// </summary>
[Page("/history", Perms.Read, MaxBody = 4096)]
public sealed class HistoryPage(ReadHistoryKind read, SaveSettings save) : Page
{
    /// <summary>The person's setting that holds the kind chosen last.</summary>
    public const string Setting = "history.kind";

    public override async ValueTask Load(PageContext c)
    {
        var last = await c.Run(read, default);
        if (!last.Ok) { c.Fail(last.Error!); return; }
        c.Redirect("/kind/" + last.Value);
    }

    public override void Define(PageBody page) { }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        if (Kinds.Find(form.Get("kind")) is not { } kind) return PageResult.From(Error.NotFound());
        var saved = await c.Run(save, new SaveSettingsInput([SettingChange.Text(Setting, kind.Key)]));
        if (!saved.Ok) return PageResult.From(saved.Error!);
        var span = BackSpans.Parse(form.Get("span")) is { } chosen && ReadTrend.Offered.Contains(chosen) ? "?span=" + BackSpans.Name(chosen) : "";
        return PageResult.Redirect("/kind/" + kind.Key + span);
    }
}
