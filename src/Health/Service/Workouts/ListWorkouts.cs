using System.Globalization;
using System.Text.Json.Serialization;
using Base.Core;
using Base.Service;
using Health.Entries;
using Health.Sealing;

namespace Health.Workouts;

/// <param name="From">The first local day (yyyy-MM-dd); left out: the Monday of the week of <paramref name="To"/>.</param>
/// <param name="To">The last local day (yyyy-MM-dd); left out: the Sunday of this week, or six days after <paramref name="From"/>.</param>
/// <param name="After">The cursor of the previous page (its <c>next</c>).</param>
/// <param name="Limit">How many at most; kept between 1 and <see cref="PageRequest.MaxLimit"/>.</param>
public sealed record WorkoutQuery(string? From = null, string? To = null, string? After = null, int Limit = PageRequest.DefaultLimit);

/// <param name="Items">The training in the range, newest first, one page; the distance is in metres.</param>
/// <param name="Next">The cursor of the next page, or null.</param>
/// <param name="From">The first day of the range.</param>
/// <param name="To">The last day of the range.</param>
/// <param name="WeekFrom">The Monday of the week the total is of: the week of today when the range holds it, else of the last day of the range.</param>
/// <param name="WeekMinutes">The minutes of that week.</param>
/// <param name="GoalMinutes">The goal of minutes a week (at least), or null when none is set.</param>
/// <param name="DayMinutes">The minutes of each day of that week, Monday first.</param>
public sealed record WorkoutList(IReadOnlyList<Workout> Items, string? Next, DateOnly From, DateOnly To, DateOnly WeekFrom, int WeekMinutes, int? GoalMinutes, IReadOnlyList<int> DayMinutes)
{
    /// <summary>Trainings of the week that cannot be opened, so the minutes are without them.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int LeftOut { get; init; }

    /// <summary>A goal is set and cannot be opened.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool GoalUnreadable { get; init; }
}

/// <summary>
/// The person's training in a range of days (at most 400), one bounded page by cursor (LIST-01), with the total of one ISO week (Monday to Sunday, in the person's own time zone) against the goal. The statements name the owner and leave out the
/// bin (DATA-03).
/// </summary>
[Tool(Main = true)]
public sealed class ListWorkouts(Zones zones, RowSeal seal, TimeProvider? clock = null) : Service<WorkoutQuery, WorkoutList>
{
    public const int RangeMax = 400;

    public override ServiceInfo Info => new(Op.Read, Perms.Read);

    protected override Error? Validate(WorkoutQuery input)
    {
        var from = WorkoutDays.Parse(input.From);
        var to = WorkoutDays.Parse(input.To);
        if (from is null && !string.IsNullOrWhiteSpace(input.From) || to is null && !string.IsNullOrWhiteSpace(input.To)) return Error.Invalid("invalid", "A day is written yyyy-MM-dd.");
        if (from is { } f && to is { } t && (t < f || t.DayNumber - f.DayNumber >= RangeMax)) return Error.Invalid("invalid", "The range is at most 400 days and ends after it starts.");
        return null;
    }

    protected override async ValueTask<Result<WorkoutList>> Run(Call<WorkoutQuery> c)
    {
        var today = Days.Today(zones.For(c.Caller), clock);
        var from = WorkoutDays.Parse(c.In.From);
        var to = WorkoutDays.Parse(c.In.To) ?? (from is { } start ? start.AddDays(6) : Routines.Week.Monday(today).AddDays(6));
        var first = from ?? Routines.Week.Monday(to);
        if (to < first || to.DayNumber - first.DayNumber >= RangeMax) return Error.Invalid("invalid", "The range is at most 400 days and ends after it starts.");
        var week = Routines.Week.Monday(first <= today && today <= to ? today : to);

        var person = c.UserId;
        var sums = await c.Sql.QueryAsync($"""
            select g.sealed, g.target, w.*
            from (select 1) s
            left join goals g on g.user_id = $1 and g.kind = $3
            left join lateral (select {WorkoutColumns.List} from workouts where user_id = $1 and deleted_at is null and day >= $2::date and day <= $2::date + 6 order by started_at desc limit {WorkoutColumns.WeekMost}) w on true
            """, r => (Goal: WorkoutColumns.Goal(r, seal, person), Workout: r.IsDBNull(2) ? null : WorkoutColumns.Row(r, seal, person, 2)), c.Ct, c.UserId, week, WorkoutGoalInput.Key);
        var of = sums.Where(x => x.Workout is not null).Select(x => x.Workout!).ToList();
        int[] days = [.. Enumerable.Range(0, 7).Select(i => of.Where(w => !w.Unreadable && w.Day == week.AddDays(i)).Sum(w => w.Minutes))];
        var (goalMinutes, goalUnreadable) = sums[0].Goal;

        var limit = Math.Clamp(c.In.Limit, 1, PageRequest.MaxLimit);       // a limit is never trusted (LIST-01)
        var start0 = !TryAfter(c.In.After, out var at, out var id);
        var rows = await c.Sql.QueryAsync($"select {WorkoutColumns.List} from workouts where user_id = $1 and deleted_at is null and day >= $2::date and day <= $3::date and ($4::boolean or (started_at, id) < ($5::timestamptz, $6::uuid)) order by started_at desc, id desc limit $7",
            WorkoutColumns.Row(seal, person), c.Ct, c.UserId, first, to, start0, at, id, limit + 1);
        var page = Page<Workout>.From(rows, limit, r => Cursor.Encode(r.At.UtcTicks.ToString(CultureInfo.InvariantCulture), r.Id.ToString("N")));
        var leftOut = of.Count(w => w.Unreadable);
        seal.Report(leftOut + rows.Count(r => r.Unreadable && r.Day.DayNumber - week.DayNumber is < 0 or > 6) + (goalUnreadable ? 1 : 0));
        return new WorkoutList(page.Items, page.Next, first, to, week, days.Sum(), goalMinutes, days) { LeftOut = leftOut, GoalUnreadable = goalUnreadable };
    }

    private static bool TryAfter(string? after, out DateTimeOffset at, out Guid id)
    {
        (at, id) = (DateTimeOffset.UnixEpoch, Guid.Empty);
        if (!Cursor.TryDecode(after, 2, out var parts) || !long.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var ticks) || !Guid.TryParseExact(parts[1], "N", out id)) return false;
        if (ticks > DateTimeOffset.MaxValue.UtcTicks) return false;
        at = new DateTimeOffset(ticks, TimeSpan.Zero);
        return true;
    }
}
