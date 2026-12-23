using System.Globalization;
using Base.Core;
using Base.Service;
using Base.Ui;
using Health.Entries;

namespace Health.Workouts;

/// <summary>
/// "Training": one week, Monday to Sunday, in the person's time zone. A card with the links to the week before and after, the total against the goal and the bars of minutes per day, and the training of the week by day. The week is chosen by
/// <c>?week=yyyy-MM-dd</c> (any of its days); no value is ever part of an address or of the title. The person's own rows only (<see cref="ListWorkouts"/> names the owner, DATA-03).
/// </summary>
[Page("/training", Perms.Read)]
public sealed class TrainingPage(ListWorkouts list, Zones zones, TimeProvider? clock = null) : Page
{
    private WorkoutList _list = new([], null, default, default, default, 0, null, new int[7]);
    private DateOnly _today, _week;
    private bool _canWrite, _older;

    public override async ValueTask Load(PageContext c)
    {
        _canWrite = c.Allows(Perms.Write);
        _today = Days.Today(zones.For(c.Caller), clock);
        _week = Routines.Week.Monday(WorkoutDays.Parse(c.Query("week")) ?? _today);
        _older = c.Query("after") is { Length: > 0 };
        var result = await c.Run(list, new WorkoutQuery(Iso(_week), Iso(_week.AddDays(6)), c.Query("after"), PageRequest.MaxLimit));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _list = result.Value;
    }

    private static string Iso(DateOnly day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static string Address(DateOnly week) => "/training?week=" + Iso(week);

    public override void Define(PageBody page)
    {
        page.Title("nav.training");
        var here = Address(_week);
        if (_canWrite)
            page.Add(new ActionBar(null, null,
                new LinkButton("/training/new?return=" + Uri.EscapeDataString(here), "workout.add", ButtonKind.Primary) { IconName = Ic.Plus, Dialog = true },
                new LinkButton("/training/goal", "goal.title", ButtonKind.Quiet) { IconName = Ic.Star, Dialog = true }) { Pill = true });

        var stepper = new El(Tag.Div,
            new LinkButton(Address(_week.AddDays(-7)), "workout.week.previous", ButtonKind.Quiet) { IconName = Ic.Left, IconOnly = true },
            new El(Tag.Strong, new WeekName(_week)),
            new LinkButton(Address(_week.AddDays(7)), "workout.week.next", ButtonKind.Quiet) { IconName = Ic.Right, IconOnly = true }).Class("cluster between");
        var total = _list.GoalMinutes is { } goal
            ? new NumberTrio(new TrioItem(new WorkoutText.Dial(_list.WeekMinutes, goal), new WorkoutText.Under(goal)))
            : new NumberTrio(new TrioItem(new WorkoutText.Total(_list.WeekMinutes), new T("workout.total")));
        var card = new Card(null, stepper, total);

        IComponent days = _list.Items.Count == 0 ? new Card(null, new EmptyState(Ic.Activity, "workout.empty", "workout.empty_text")) : List(here);
        if (_list.LeftOut > 0 || _list.GoalUnreadable || _list.Items.Any(w => w.Unreadable)) page.Add(Readings.UnreadableNote);
        page.Add(new MainSide([card, Bars()], [days]));
    }

    private Chart Bars()
    {
        var points = _list.WeekMinutes == 0
            ? []
            : _list.DayMinutes.Select((m, i) => new ChartPoint(Iso(_week.AddDays(i)), [m]) { Day = _week.AddDays(i) }).ToList();
        return new Chart("training", [ChartSeries.Keyed("workout.minutes", 1)], points)
        {
            Kind = ChartKind.Bars,
            Empty = new EmptyState(Ic.Activity, "workout.empty") { Compact = true },
        };
    }

    private DayList<Workout> List(string here)
    {
        var back = "?return=" + Uri.EscapeDataString(here);
        return new DayList<Workout>(_list.Items, static w => w.Day, "workout.list", static (ref Html h, Workout w) => h.T(TypeOf(w).NameKey))
        {
            Lead = static (ref Html h, Workout w) => new Avatar { IconName = TypeOf(w).Icon, Cat = TypeOf(w).Cat, Square = true }.Write(ref h),
            Sub = static (ref Html h, Workout w) =>
            {
                h.Clock(w.At);
                h.Text(" · ");
                Readings.Source(ref h, w.Source, w.SourceName);
                if (w.Distance is { } metres) { h.Text(" · "); WorkoutText.Distance(ref h, metres); }
                if (w.Note.Length > 0) { h.Text(" · "); h.Text(w.Note); }
            },
            Amount = static (ref Html h, Workout w) =>
            {
                if (w.Unreadable) h.T(Readings.Unreadable); else WorkoutText.Minutes(ref h, w.Minutes);
            },
            Link = _canWrite ? (ref Html h, Workout w) =>
            {
                h.Use("c/DialogHost.js");
                h.SetUrl(Attr.Href, "/training/", w.Id, back);
                h.Flag(Attr.DataDialog);
            } : null,
            Today = _today,
            Earlier = _list.Next is { } next ? new DayMore(here + "&after=" + Uri.EscapeDataString(next)) : null,
            Later = _older ? new DayMore(here) : null,
        };
    }

    private static WorkoutType TypeOf(Workout w) => WorkoutTypes.Find(w.Type) ?? WorkoutTypes.All[^1];

    private sealed class WeekName(DateOnly monday) : IComponent
    {
        public void Write(ref Html h)
        {
            h.ShortDate(monday);
            h.Text(" – ");
            h.ShortDate(monday.AddDays(6));
        }
    }
}
