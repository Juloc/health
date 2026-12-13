using Base.Ui;

namespace Health.Entries;

/// <summary>
/// Heute, the start page: the card "Körper" with the newest value of each kind the person has, a small line of the last seven beside it and the value at the right (<see cref="RowList"/> and <see cref="ListRow"/> of the base kit); a row leads to the
/// list of its kind. Under it the quiet line that says only the person sees these values, and the "+ Eintrag" action. Nothing here but the person's own rows: <see cref="ReadToday"/> names the owner (DATA-03). With no entry yet the card is an empty
/// state with the first step. One service call, one trip. No value is ever part of the title or of an address (docs/PLAN.md, "Privacy").
/// </summary>
[Page("/", Perms.Read)]
public sealed class HeutePage(ReadToday read) : Page
{
    private IReadOnlyList<KindToday> _today = [];
    private bool _canWrite;

    public override async ValueTask Load(PageContext c)
    {
        _canWrite = c.Allows(Perms.Write);
        var result = await c.Run(read, default);
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _today = result.Value;
    }

    private static IComponent Row(KindToday t) =>
        new ListRow(new Lead(t.Kind.Icon), new T(t.Kind.NameKey), Readings.Sub(t.Latest), new Spark(t.Recent) { Min = null }, new Readings.Value(t.Kind, t.Latest)) { Href = "/kind/" + t.Kind.Key };

    public override void Define(PageBody page)
    {
        page.Title("today.title").Layout("narrow stack");
        if (_today.Count == 0)
            page.Add(new Card("today.body", _canWrite
                ? new EmptyState(Ic.Activity, "today.empty", "today.empty_text", "/entries/new", "entry.add") { Dialog = true }
                : new EmptyState(Ic.Activity, "today.empty")));
        else
            page.Add(new Card("today.body", new RowList(_today.Select(Row)) { Variant = ListVariant.Rows }) { Flush = true, Id = "body" });
        page.Add(new El(Tag.P, new Icon(Ic.Lock), new Text(" "), new T("today.private")).Class("muted"));
        // "+ Eintrag" stands in the pill; the empty state already offers it as the first step
        if (_canWrite && _today.Count > 0)
            page.Add(new ActionBar(null, null, new LinkButton("/entries/new", "entry.add", ButtonKind.Primary) { IconName = Ic.Plus, Dialog = true }) { Pill = true });
    }
}
