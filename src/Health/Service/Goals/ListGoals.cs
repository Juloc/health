using System.Text.Json.Serialization;
using Base.Core;
using Base.Data;
using Base.Service;
using Health.Entries;
using Health.Sealing;

namespace Health.Goals;

/// <param name="Kind">The id of the kind.</param>
/// <param name="Unit">Its unit in English.</param>
/// <param name="Direction">at_least, at_most or around.</param>
/// <param name="Target">The number aimed at.</param>
/// <param name="Target2">Blood pressure only: the lower number.</param>
/// <param name="PerDay">The goal counts per day (steps, water).</param>
/// <param name="Today">For a goal per day: today's sum (0 when nothing is written yet). Else null.</param>
public sealed record GoalToday(string Kind, string Unit, string Direction, [property: JsonIgnore] decimal Target, decimal? Target2, bool PerDay, decimal? Today)
{
    [JsonPropertyName("target")]
    public decimal? Answered => Unreadable ? null : Target;

    /// <summary>The goal's numbers cannot be opened.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Unreadable { get; init; }

    /// <summary>Values of today that cannot be opened: <see cref="Today"/> is without them.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int LeftOut { get; init; }
}

/// <summary>
/// The person's goals in the order of the catalogue, each counted per day with today's sum ("today" is today in the person's time zone). One statement; both tables name the owner and the entries leave out the bin (DATA-03).
/// </summary>
[Tool]
public sealed class ListGoals(Zones zones, RowSeal seal, TimeProvider? clock = null) : Service<None, IReadOnlyList<GoalToday>>
{
    public override ServiceInfo Info => new(Op.Read, Perms.Read);

    protected override async ValueTask<Result<IReadOnlyList<GoalToday>>> Run(Call<None> c)
    {
        var goals = await LoadAsync(c.Sql, seal, c.UserId, Days.Today(zones.For(c.Caller), clock), c.Ct);
        seal.Report(goals.Sum(g => g.LeftOut + (g.Unreadable ? 1 : 0)));
        return goals;
    }

    /// <summary>The person's goals with today's sums, also for <see cref="ReadToday"/>. The sums are added here: the values are sealed, so one row comes for each entry of today of a counted kind.</summary>
    internal static async Task<List<GoalToday>> LoadAsync(ISqlRead sql, RowSeal seal, Guid user, DateOnly today, CancellationToken ct)
    {
        var goal = GoalColumns.Row(seal, user);
        var goals = new Dictionary<string, Goal>(StringComparer.Ordinal);
        var rows = await sql.QueryAsync($"""
            select g.kind, g.direction, g.target, g.target2, g.sealed, e.id, e.value, e.sealed
            from goals g
            left join entries e on e.user_id = $1 and e.kind = g.kind and e.kind = any($3) and e.day = $2::date and e.deleted_at is null and {DayRule.Counts("e")}
            where g.user_id = $1
            """, r =>
        {
            var kind = r.GetString(0);
            if (!goals.ContainsKey(kind)) goals[kind] = goal(r);
            if (r.IsDBNull(5)) return (Kind: kind, Any: false, Value: (decimal?)null);
            var part = seal.Read(r, 7, Bindings.Entry(user, r.GetGuid(5)), static r => new EntryPart(r.GetDecimal(6)));
            return (Kind: kind, Any: true, Value: part?.Value);
        }, ct, user, today, Kinds.All.Where(k => k.PerDay).Select(k => k.Key).ToArray());

        var result = new List<GoalToday>();
        foreach (var kind in Kinds.All)
        {
            if (!goals.TryGetValue(kind.Key, out var mine)) continue;
            var values = rows.Where(r => r.Kind == kind.Key && r.Any).Select(r => r.Value).ToList();
            result.Add(new GoalToday(kind.Key, kind.Unit, mine.Direction, mine.Target, mine.Target2, kind.PerDay, kind.PerDay ? values.Sum(v => v ?? 0m) : null)
            {
                Unreadable = mine.Unreadable, LeftOut = values.Count(v => v is null),
            });
        }
        return result;
    }
}
