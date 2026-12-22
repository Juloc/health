using System.Globalization;
using Base.Core;
using Base.Service;
using Base.Ui;
using Health.Entries;

namespace Health.Routines;

/// <summary>
/// The page of one routine: its days, this week as a strip (a dot for each day it was done) and this year as a grid of one square per ISO week. The person's own routine only (<see cref="ReadRoutine"/> and <see cref="ReadRoutineDays"/> name the owner,
/// DATA-03). The title is the routine's name. No praise and no count of days in a row.
/// </summary>
[Page("/routines/{id:guid}", Perms.Read)]
public sealed class RoutinePage(ReadRoutine read, ReadRoutineDays days, Zones zones, TimeProvider? clock = null) : Page
{
    private Routine _routine = new(Guid.Empty, "", [], null, true);
    private HashSet<DateOnly> _done = [];
    private DateOnly _today;
    private bool _canWrite;

    public override async ValueTask Load(PageContext c)
    {
        _canWrite = c.Allows(Perms.Write);
        var id = c.RouteGuid("id") ?? Guid.Empty;
        var found = await c.Run(read, id);
        if (!found.Ok) { c.Fail(found.Error!); return; }
        _routine = found.Value;
        _today = Days.Today(zones.For(c.Caller), clock);
        // the whole ISO year of today: it starts on a Monday and holds this week
        var year = ISOWeek.GetYear(_today.ToDateTime(default));
        var from = DateOnly.FromDateTime(ISOWeek.ToDateTime(year, 1, DayOfWeek.Monday));
        var ticks = await c.Run(days, new RoutineRange(id, from, from.AddDays(ISOWeek.GetWeeksInYear(year) * 7 - 1)));
        if (!ticks.Ok) { c.Fail(ticks.Error!); return; }
        _done = [.. ticks.Value.Days];
    }

    public override void Define(PageBody page)
    {
        var here = "/routines/" + _routine.Id.ToString("D");
        page.TitleOf(_routine.Name).Back("/").Place("/");
        if (_canWrite) page.Add(new ActionBar(null, null, new LinkButton(here + "/edit", "common.edit", ButtonKind.Primary) { IconName = Ic.Edit, Dialog = true }) { Pill = true });

        var monday = Week.Monday(_today);
        var strip = new WeekStrip("routine.week", [.. Enumerable.Range(0, 7).Select(monday.AddDays)
            .Select(d => new StripDay(new DayHead(Week.Weekday(d), d.Day, d == _today), _done.Contains(d) ? 1 : 0))]);

        var year = ISOWeek.GetYear(_today.ToDateTime(default));
        var weeks = new int[ISOWeek.GetWeeksInYear(year)];
        foreach (var d in _done) weeks[ISOWeek.GetWeekOfYear(d.ToDateTime(default)) - 1]++;

        var thisWeek = _done.Count(d => d >= monday && d <= monday.AddDays(6));
        var days = new El(Tag.P, new RoutineText(_routine.Days, _routine.PerWeek, _routine.Active)).Class("muted");
        var week = _routine.PerWeek is null
            ? new Card("routine.week", days, strip)
            : new Card("routine.week", days, strip, new El(Tag.P, new RoutineText(_routine.Days, _routine.PerWeek, done: thisWeek)).Class("muted"));
        var grid = new Card("routine.year", new YearGrid("routine.year", year, weeks) { CurrentWeek = ISOWeek.GetWeekOfYear(_today.ToDateTime(default)) },
            new El(Tag.P, new Count(_done.Count)).Class("muted"));
        // side by side on a wide screen, one under the other on a phone
        page.Add(new PanelRow((2, week), (3, grid)));
    }

    private sealed class Count(int days) : IComponent
    {
        public void Write(ref Html h) => h.Plural("routine.year_count", days);
    }
}
