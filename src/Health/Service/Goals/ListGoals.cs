using Base.Core;
using Base.Data;
using Base.Service;
using Health.Entries;

namespace Health.Goals;

/// <param name="Kind">The id of the kind.</param>
/// <param name="Unit">Its unit in English.</param>
/// <param name="Direction">at_least, at_most or around.</param>
/// <param name="Target">The number aimed at.</param>
/// <param name="Target2">Blood pressure only: the lower number.</param>
/// <param name="PerDay">The goal counts per day (steps, water).</param>
/// <param name="Today">For a goal per day: today's sum (0 when nothing is written yet). Else null.</param>
public sealed record GoalToday(string Kind, string Unit, string Direction, decimal Target, decimal? Target2, bool PerDay, decimal? Today);

/// <summary>
/// The person's goals in the order of the catalogue, each counted per day with today's sum ("today" is today in the person's time zone). One statement; both tables name the owner and the entries leave out the bin (DATA-03).
/// </summary>
[Tool]
public sealed class ListGoals(Zones zones, TimeProvider? clock = null) : Service<None, IReadOnlyList<GoalToday>>
{
    public override ServiceInfo Info => new(Op.Read, Perms.Read);

    protected override async ValueTask<Result<IReadOnlyList<GoalToday>>> Run(Call<None> c) =>
        await LoadAsync(c.Sql, c.UserId, Days.Today(zones.For(c.Caller), clock), c.Ct);

    /// <summary>The person's goals with today's sums, also for <see cref="ReadToday"/>.</summary>
    internal static async Task<List<GoalToday>> LoadAsync(ISqlRead sql, Guid user, DateOnly today, CancellationToken ct)
    {
        var rows = await sql.QueryAsync($"""
            select g.kind, g.direction, g.target, g.target2,
              coalesce((select sum(e.value) from entries e where e.user_id = $1 and e.kind = g.kind and e.day = $2::date and e.deleted_at is null and {DayRule.Counts("e")}), 0)
            from goals g where g.user_id = $1
            """, static r => (Goal: GoalColumns.Row(r), Sum: r.GetDecimal(4)), ct, user, today);
        var result = new List<GoalToday>();
        foreach (var kind in Kinds.All)
            foreach (var row in rows.Where(r => r.Goal.Kind == kind.Key))
                result.Add(new GoalToday(kind.Key, kind.Unit, row.Goal.Direction, row.Goal.Target, row.Goal.Target2, kind.PerDay, kind.PerDay ? row.Sum : null));
        return result;
    }
}
