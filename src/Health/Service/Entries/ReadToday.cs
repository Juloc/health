using Base.Core;
using Base.Service;
using Health.Goals;
using Health.Medicines;
using Health.Routines;
using Health.Sealing;
using Health.Workouts;

namespace Health.Entries;

/// <summary>
/// What Heute shows: for each kind the person has, its newest entry and the values of its last seven entries for the spark, in the order of the catalogue; and today's training with the minutes of this week against the goal.
/// Five statements: the values by a lateral read along the index (user, kind, at desc), seven rows per kind at most, and the training of the week with the weekly goal (today's rows, at most twenty, and the week's sum are taken from it here). Both name the owner (DATA-03); a kind with no entry of the person
/// is not in the answer. With it come the routines due today, the medicines with an intake today and the goals, one statement each, read as their own lists read them. "Today" and the week (Monday to Sunday) are those of the person's own time zone.
/// </summary>
[Tool(Main = true)]
public sealed class ReadToday(Zones zones, RowSeal seal, TimeProvider? clock = null) : Service<None, TodayView>
{
    public const int SparkValues = 7;

    public const int WorkoutsShown = 20;

    public override ServiceInfo Info => new(Op.Read, Perms.Read);

    protected override async ValueTask<Result<TodayView>> Run(Call<None> c)
    {
        var rows = await c.Sql.QueryAsync($"""
            select e.*
            from unnest($2::text[]) with ordinality as k(kind, ord)
            cross join lateral (select {EntryColumns.List} from entries c where c.user_id = $1 and c.kind = k.kind and c.deleted_at is null and {DayRule.Counts("c")} order by c.at desc limit {SparkValues}) e
            order by k.ord, e.at desc
            """, EntryColumns.Row(seal, c.UserId), c.Ct, c.UserId, Kinds.Keys.ToArray());
        var values = new List<KindToday>();
        foreach (var kind in Kinds.All)
        {
            var mine = rows.Where(r => r.Kind == kind.Key).ToList();       // newest first
            if (mine.Count == 0) continue;
            values.Add(new KindToday(kind, mine[0], [.. mine.AsEnumerable().Reverse().Where(r => !r.Unreadable).Select(r => (double)r.Value)]) { LeftOut = mine.Count(r => r.Unreadable) });
        }

        // the training of the week (today's is part of it) and the weekly goal: the minutes are sealed, so they are added up here
        var day = Days.Today(zones.For(c.Caller), clock);
        var person = c.UserId;
        var week = await c.Sql.QueryAsync($"""
            select g.sealed, g.target, w.*
            from (select 1) s
            left join goals g on g.user_id = $1 and g.kind = $3
            left join lateral (select {WorkoutColumns.List} from workouts where user_id = $1 and deleted_at is null and day >= $2::date and day <= $2::date + 6 order by started_at desc limit {WorkoutColumns.WeekMost}) w on true
            order by w.started_at desc
            """, r => (Goal: WorkoutColumns.Goal(r, seal, person), Workout: r.IsDBNull(2) ? null : WorkoutColumns.Row(r, seal, person, 2)),
            c.Ct, c.UserId, Week.Monday(day), WorkoutGoalInput.Key);
        var training = week.Where(t => t.Workout is not null).Select(t => t.Workout!).ToList();
        var (goalMinutes, goalUnreadable) = week[0].Goal;
        var leftOut = training.Count(w => w.Unreadable);

        var goals = await ListGoals.LoadAsync(c.Sql, seal, c.UserId, day, c.Ct);
        var routines = await ListRoutines.LoadAsync(c.Sql, c.UserId, day, c.Ct);
        var medicines = await ListMedications.LoadAsync(c.Sql, seal, c.UserId, zones.For(c.Caller), clock, c.Ct);
        seal.Report(rows.Count(r => r.Unreadable) + leftOut + (goalUnreadable ? 1 : 0) + goals.Sum(g => g.LeftOut + (g.Unreadable ? 1 : 0)) + medicines.Count(m => m.Unreadable));
        return new TodayView(values, new TrainingToday([.. training.Where(w => w.Day == day).Take(WorkoutsShown)], training.Sum(w => w.Unreadable ? 0 : w.Minutes), goalMinutes) { LeftOut = leftOut, GoalUnreadable = goalUnreadable },
            goals, [.. routines.Where(r => r.DueToday)], routines.Count > 0, [.. medicines.Where(m => m.Today.Count > 0)], medicines.Count > 0);
    }
}
