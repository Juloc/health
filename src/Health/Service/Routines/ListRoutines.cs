using Base.Core;
using Base.Data;
using Base.Service;
using Health.Entries;

namespace Health.Routines;

/// <summary>
/// The person's routines in their order, each with today's tick and this week's count. "Today" and the week (ISO, from Monday) are those of the person's time zone. One statement; both tables name the owner and the routines leave out the bin (DATA-03).
/// </summary>
[Tool]
public sealed class ListRoutines(Zones zones, TimeProvider? clock = null) : Service<None, IReadOnlyList<RoutineToday>>
{
    public override ServiceInfo Info => new(Op.Read, Perms.Read);

    protected override async ValueTask<Result<IReadOnlyList<RoutineToday>>> Run(Call<None> c) =>
        await LoadAsync(c.Sql, c.UserId, Days.Today(zones.For(c.Caller), clock), c.Ct);

    /// <summary>The person's routines as they stand on <paramref name="today"/>, also for <see cref="ReadToday"/>.</summary>
    internal static async Task<List<RoutineToday>> LoadAsync(ISqlRead sql, Guid user, DateOnly today, CancellationToken ct)
    {
        var monday = Week.Monday(today);
        var rows = await sql.QueryAsync("""
            select r.id, r.name, r.weekdays, r.per_week, r.active,
              exists (select 1 from routine_days d where d.routine_id = r.id and d.user_id = $1 and d.day = $2::date),
              (select count(*)::int from routine_days d where d.routine_id = r.id and d.user_id = $1 and d.day between $3::date and $4::date)
            from routines r where r.user_id = $1 and r.deleted_at is null order by r.position, r.created_at, r.id
            """, static r => (Routine: RoutineColumns.Row(r), Done: r.GetBoolean(5), Count: r.GetInt32(6)), ct, user, today, monday, monday.AddDays(6));
        var weekday = Week.Weekday(today);
        return rows.Select(x =>
        {
            var due = x.Routine.Active && (x.Done || (x.Routine.PerWeek is { } times ? x.Count < times : x.Routine.Days.Contains(weekday)));
            return new RoutineToday(x.Routine.Id, x.Routine.Name, x.Routine.Days, x.Routine.PerWeek, x.Routine.Active, x.Done, x.Count, due);
        }).ToList();
    }
}
