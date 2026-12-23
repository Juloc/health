using Base.Core;
using Base.Service;
using Health.Goals;
using Health.Medicines;
using Health.Routines;
using Health.Workouts;

namespace Health.Entries;

/// <summary>
/// What Heute shows: for each kind the person has, its newest entry and the values of its last seven entries for the spark, in the order of the catalogue; and today's training with the minutes of this week against the goal.
/// Five statements: the values by a lateral read along the index (user, kind, at desc), seven rows per kind at most, and the training of the day (at most twenty rows) with the week's sum. Both name the owner (DATA-03); a kind with no entry of the person
/// is not in the answer. With it come the routines due today, the medicines with an intake today and the goals, one statement each, read as their own lists read them. "Today" and the week (Monday to Sunday) are those of the person's own time zone.
/// </summary>
[Tool(Main = true)]
public sealed class ReadToday(Zones zones, TimeProvider? clock = null) : Service<None, TodayView>
{
    public const int SparkValues = 7;

    public const int WorkoutsShown = 20;

    public override ServiceInfo Info => new(Op.Read, Perms.Read);

    protected override async ValueTask<Result<TodayView>> Run(Call<None> c)
    {
        var rows = await c.Sql.QueryAsync($"""
            select e.id, e.kind, e.at, e.day, e.value, e.value2, e.source, e.note, e.created_at, e.updated_at, e.created_by, e.updated_by, e.source_name
            from unnest($2::text[]) with ordinality as k(kind, ord)
            cross join lateral (select {EntryColumns.List} from entries c where c.user_id = $1 and c.kind = k.kind and c.deleted_at is null and {DayRule.Counts("c")} order by c.at desc limit {SparkValues}) e
            order by k.ord, e.at desc
            """, EntryColumns.Row, c.Ct, c.UserId, Kinds.Keys.ToArray());
        var values = new List<KindToday>();
        foreach (var kind in Kinds.All)
        {
            var mine = rows.Where(r => r.Kind == kind.Key).ToList();       // newest first
            if (mine.Count == 0) continue;
            values.Add(new KindToday(kind, mine[0], [.. mine.AsEnumerable().Reverse().Select(r => (double)r.Value)]));
        }

        var day = Days.Today(zones.For(c.Caller), clock);
        var training = await c.Sql.QueryAsync($"""
            select s.week, s.goal, w.*
            from (select (select coalesce(sum(minutes), 0)::int from workouts where user_id = $1 and deleted_at is null and day >= $3::date and day <= $3::date + 6) as week,
                         (select target::int from goals where user_id = $1 and kind = $4) as goal) s
            left join lateral (select {WorkoutColumns.List} from workouts where user_id = $1 and deleted_at is null and day = $2::date order by started_at desc limit {WorkoutsShown}) w on true
            order by w.started_at desc
            """, static r => (Week: r.GetInt32(0), Goal: r.IsDBNull(1) ? (int?)null : r.GetInt32(1), Workout: r.IsDBNull(2) ? null : WorkoutColumns.Row(r, 2)),
            c.Ct, c.UserId, day, Week.Monday(day), WorkoutGoalInput.Key);

        var goals = await ListGoals.LoadAsync(c.Sql, c.UserId, day, c.Ct);
        var routines = await ListRoutines.LoadAsync(c.Sql, c.UserId, day, c.Ct);
        var medicines = await ListMedications.LoadAsync(c.Sql, c.UserId, zones.For(c.Caller), clock, c.Ct);
        return new TodayView(values, new TrainingToday([.. training.Where(t => t.Workout is not null).Select(t => t.Workout!)], training[0].Week, training[0].Goal),
            goals, [.. routines.Where(r => r.DueToday)], routines.Count > 0, [.. medicines.Where(m => m.Today.Count > 0)], medicines.Count > 0);
    }
}
