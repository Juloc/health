using Base.Service;
using Base.Ui;
using Health.Goals;
using Health.Medicines;
using Health.Routines;
using Health.Sources;
using Health.Workouts;

namespace Health.Entries;

/// <summary>
/// Heute, the start page: the card "Körper" with the newest value of each kind the person has, a small line of the last seven between the words and the value (where the row is wide enough) and the value at the right (<see cref="RowList"/> and <see cref="ListRow"/> of the base kit); a row leads to the
/// list of its kind. Under it the quiet line that says only the person sees these values, and the actions "New value" and "New routine". The card "Routinen" (<see cref="RoutineCard"/>) with the card "Medikamente" under it (<see cref="MedicineCard"/>, only with a medicine) stands beside the goals (under them on a phone), the values beside both when there is room. Nothing here but the person's own rows: <see cref="ReadToday"/> names the owner (DATA-03). With no entry yet the card is an empty
/// state with the first step. Before it, only when the person has a goal for steps, water or training, the card "Ziele heute" with a ring for each (training: the minutes of this week). One service call, five trips and the session with the shell: the budget says six. No value is ever part of the title or of an address (docs/PLAN.md, "Privacy").
/// </summary>
[Page("/", Perms.Read)]
[Budget(Calls = 1, Trips = 6)]      // one read: values, training, goals, routines and medicines (one trip each), behind the session with the shell
public sealed class HeutePage(ReadToday read, Zones zones, TimeProvider? clock = null) : Page
{
    private IReadOnlyList<KindToday> _today = [];
    private TrainingToday _training = new([], 0, null);
    private IReadOnlyList<GoalToday> _goals = [];       // the goals that count per day (steps, water)
    private IReadOnlyList<RoutineToday> _routines = [];
    private IReadOnlyList<MedicationView> _medicines = [];
    private bool _anyRoutine, _anyMedicine;
    private DateOnly _day;
    private bool _canWrite, _unreadable;

    public override async ValueTask Load(PageContext c)
    {
        _canWrite = c.Allows(Perms.Write);
        var result = await c.Run(read, default);
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _today = result.Value.Values;
        _training = result.Value.Training;
        _goals = [.. result.Value.Goals.Where(g => g.PerDay)];
        _routines = result.Value.Routines;
        _anyRoutine = result.Value.HasRoutines;
        _medicines = result.Value.Medicines;
        _anyMedicine = result.Value.HasMedicines;
        _day = Days.Today(zones.For(c.Caller), clock);
        var view = result.Value;
        _unreadable = _today.Any(t => t.LeftOut > 0) || _training.LeftOut > 0 || _training.GoalUnreadable
            || view.Goals.Any(g => g.Unreadable || g.LeftOut > 0) || _medicines.Any(m => m.Unreadable);
    }

    private static IComponent Row(KindToday t) =>
        new ListRow(Readings.Tile(t.Kind), new T(t.Kind.NameKey), Readings.Sub(t.Latest), new Readings.Value(t.Kind, t.Latest)) { Href = "/kind/" + t.Kind.Key, Mid = t.Recent.Count == 0 ? null : new Spark(t.Recent) { Min = null, Cat = t.Kind.Cat } };

    private static TrioItem Goal(GoalToday goal)
    {
        var kind = Kinds.Find(goal.Kind)!;
        return new TrioItem(new GoalText.Dial(kind, goal), new GoalText.Under(kind, goal), "/kind/" + kind.Key);
    }

    public override void Define(PageBody page)
    {
        page.Title("today.title");
        var values = _today.Count == 0
            ? new Card("today.body", new EmptyState(Ic.Activity, "today.empty", _canWrite ? "today.empty_text" : null))
            : new Card("today.body", new RowList(_today.Select(Row)) { Variant = ListVariant.Rows }) { Flush = true, Id = "body" };
        var quiet = new El(Tag.P, new Icon(Ic.Lock), new Text(" "), new T("today.private")).Class("muted");
        // with room, goals and routines stand at the left and the values, which need the width, at the right; on a phone one under the other in that order
        IComponent routines = new SwapPart(RoutineCard.Part, RoutineCard.Of(_routines, _anyRoutine, _day, _canWrite));
        TrioItem[] rings = [.. _goals.Select(Goal)];
        if (_training.GoalMinutes is { } minutes)
        {
            // training stands where the mockup has it: after the first ring (steps), before water
            var at = _goals.Count > 0 && _goals[0].Kind == Kinds.Steps ? 1 : 0;
            rings = [.. rings[..at], new TrioItem(new WorkoutText.Dial(_training.WeekMinutes, minutes), new WorkoutText.Under(minutes), "/training"), .. rings[at..]];
        }
        else if (_training.GoalUnreadable) rings = [.. rings, new TrioItem(new T(Readings.Unreadable), new T("workout.ring"), "/training")];
        IComponent[] left = rings.Length > 0 ? [new Card("today.goals", new NumberTrio(rings)), routines] : [routines];
        if (_anyMedicine) left = [.. left, new SwapPart(MedicineCard.Part, MedicineCard.Of(_medicines, _day, _canWrite))];
        if (_unreadable) page.Add(Readings.UnreadableNote);
        page.Add(new PanelRow((1, new El(Tag.Div, left).Class("stack")), (1, new El(Tag.Div, values, quiet).Class("stack"))));
        // "+ Eintrag" is the main action, "New routine" beside it: the top bar on a phone, the dock at the bottom of a wide screen; no second button under the text
        if (_canWrite)
            page.Add(new ActionBar(null, null,
                new LinkButton("/entries/new", "entry.add", ButtonKind.Primary) { IconName = Ic.Plus, Dialog = true },
                new LinkButton("/routines/new", "routine.add", ButtonKind.Quiet) { IconName = Ic.Check, Dialog = true },
                SourcesLink.Menu) { Pill = true });
        else page.Add(new ActionBar(null, null, SourcesLink.Menu));
    }
}
