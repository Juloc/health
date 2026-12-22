using Base.Ui;
using Health.Goals;

namespace Health.Entries;

/// <summary>
/// Heute, the start page: the card "Körper" with the newest value of each kind the person has, a small line of the last seven beside it and the value at the right (<see cref="RowList"/> and <see cref="ListRow"/> of the base kit); a row leads to the
/// list of its kind. Under it the quiet line that says only the person sees these values, and the "+ Eintrag" action. Nothing here but the person's own rows: <see cref="ReadToday"/> names the owner (DATA-03). With no entry yet the card is an empty
/// state with the first step. Above it, only when the person has a goal for steps or water, the card "Ziele heute" with a ring for each. Two service calls, two trips. No value is ever part of the title or of an address (docs/PLAN.md, "Privacy").
/// </summary>
[Page("/", Perms.Read)]
public sealed class HeutePage(ReadToday read, ListGoals goals) : Page
{
    private IReadOnlyList<KindToday> _today = [];
    private IReadOnlyList<GoalToday> _goals = [];       // the goals that count per day (steps, water)
    private bool _canWrite;

    public override async ValueTask Load(PageContext c)
    {
        _canWrite = c.Allows(Perms.Write);
        var result = await c.Run(read, default);
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _today = result.Value;
        var set = await c.Run(goals, default);
        if (!set.Ok) { c.Fail(set.Error!); return; }
        _goals = [.. set.Value.Where(g => g.PerDay)];
    }

    private static IComponent Row(KindToday t) =>
        new ListRow(Readings.Tile(t.Kind), new T(t.Kind.NameKey), Readings.Sub(t.Latest), new Readings.Value(t.Kind, t.Latest)) { Href = "/kind/" + t.Kind.Key, Extra = [new Spark(t.Recent) { Min = null, Cat = t.Kind.Cat }] };

    private static TrioItem Goal(GoalToday goal)
    {
        var kind = Kinds.Find(goal.Kind)!;
        return new TrioItem(new GoalText.Dial(kind, goal), new GoalText.Under(kind, goal), "/kind/" + kind.Key);
    }

    public override void Define(PageBody page)
    {
        page.Title("today.title").Layout(_goals.Count == 0 ? "narrow stack" : "columns");
        var values = _today.Count == 0
            ? new Card("today.body", new EmptyState(Ic.Activity, "today.empty", _canWrite ? "today.empty_text" : null))
            : new Card("today.body", new RowList(_today.Select(Row)) { Variant = ListVariant.Rows }) { Flush = true, Id = "body" };
        var quiet = new El(Tag.P, new Icon(Ic.Lock), new Text(" "), new T("today.private")).Class("muted");
        if (_goals.Count == 0)
        {
            page.Add(values);
            page.Add(quiet);
        }
        else
        {
            // on a wide screen the goals stand at the left and the values at the right; on a phone the goals come first
            // the card of the goals is only as high as its content: the column around it takes the height of the row
            page.Add(new El(Tag.Div, new Card("today.goals", new NumberTrio([.. _goals.Select(Goal)]))).Class("stack"));
            page.Add(new El(Tag.Div, values, quiet).Class("stack"));
        }
        // "+ Eintrag" is the page's one action: the top bar on a phone, the dock at the bottom of a wide screen; no second button under the text
        if (_canWrite)
            page.Add(new ActionBar(null, null, new LinkButton("/entries/new", "entry.add", ButtonKind.Primary) { IconName = Ic.Plus, Dialog = true }) { Pill = true });
    }
}
