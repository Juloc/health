using Base.Service;
using Base.Ui;
using Health.Entries;

namespace Health.Routines;

/// <summary>Every routine of the person, also those Heute does not show today (not due, or paused), so each can be opened and changed. The person's own only (<see cref="ListRoutines"/>, DATA-03).</summary>
[Page("/routines", Perms.Read)]
public sealed class RoutinesPage(ListRoutines list) : Page
{
    private IReadOnlyList<RoutineToday> _routines = [];
    private bool _canWrite;

    public override async ValueTask Load(PageContext c)
    {
        _canWrite = c.Allows(Perms.Write);
        var result = await c.Run(list, default);
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _routines = result.Value;
    }

    private static Card List(IEnumerable<RoutineToday> routines) =>
        new(null, new RowList(routines.Select(r => (IComponent)new ListRow(new Lead(Ic.Check), new Text(r.Name), new RoutineText(r.Days, r.PerWeek, r.Active)) { Href = "/routines/" + r.Id.ToString("D") }))) { Flush = true };

    public override void Define(PageBody page)
    {
        page.Title("routine.title").Back("/").Place("/");
        // on a wide screen two columns, in the order of the list: the first half at the left, the rest at the right; on a phone one card under the other
        var half = (_routines.Count + 1) / 2;
        if (_routines.Count == 0) page.Add(new Card(null, new EmptyState(Ic.Check, "routine.none", null)));
        else if (_routines.Count == 1) page.Add(List(_routines));
        else page.Add(new PanelRow((1, List(_routines.Take(half))), (1, List(_routines.Skip(half)))));
        if (_canWrite) page.Add(new ActionBar(null, null, new LinkButton("/routines/new", "routine.add", ButtonKind.Primary) { IconName = Ic.Plus, Dialog = true }) { Pill = true });
    }
}
