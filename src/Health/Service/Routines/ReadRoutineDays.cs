using Base.Core;
using Base.Service;
using Health.Entries;

namespace Health.Routines;

/// <param name="Id">The routine.</param>
/// <param name="From">The first day; left out: 30 days up to <paramref name="To"/>.</param>
/// <param name="To">The last day; left out: today.</param>
public sealed record RoutineRange(Guid Id, DateOnly? From = null, DateOnly? To = null);

/// <summary>The days of a range on which the routine was done, oldest first.</summary>
public sealed record RoutineDays(Guid Id, DateOnly From, DateOnly To, IReadOnlyList<DateOnly> Days);

/// <summary>
/// On which days of a range a routine of the person was done. The range is at most 400 days. One statement: the routine (the owner, not in the bin) joined to its ticks, so another person's routine is not found and one with no tick is an empty list (DATA-03).
/// </summary>
[Tool]
public sealed class ReadRoutineDays(Zones zones, TimeProvider? clock = null) : Service<RoutineRange, RoutineDays>
{
    public const int MaxDays = 400;

    public override ServiceInfo Info => new(Op.Read, Perms.Read);

    protected override async ValueTask<Result<RoutineDays>> Run(Call<RoutineRange> c)
    {
        var to = c.In.To ?? Days.Today(zones.For(c.Caller), clock);
        var from = c.In.From ?? to.AddDays(-29);
        var v = new Validator();
        if (from > to || to.DayNumber - from.DayNumber >= MaxDays) v.Fail("from", Validator.OutOfRange);
        if (v.Error is { } problem) return problem;
        var rows = await c.Sql.QueryAsync("""
            select d.day from routines r
            left join routine_days d on d.routine_id = r.id and d.user_id = $2 and d.day between $3::date and $4::date
            where r.id = $1 and r.user_id = $2 and r.deleted_at is null order by d.day
            """, static r => r.IsDBNull(0) ? (DateOnly?)null : r.GetFieldValue<DateOnly>(0), c.Ct, c.In.Id, c.UserId, from, to);
        if (rows.Count == 0) return Error.NotFound();
        return new RoutineDays(c.In.Id, from, to, [.. rows.OfType<DateOnly>()]);
    }
}
