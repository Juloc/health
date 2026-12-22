using Base.Core;
using Base.Data;
using Base.Service;
using Health.Goals;
using Npgsql;

namespace Health.Entries;

/// <param name="Kind">The id of the kind (<see cref="Kinds"/>).</param>
/// <param name="Span">7d, 30d (the default), 90d, 1y or all.</param>
public sealed record TrendQuery(string Kind, string? Span = null);

/// <summary>One place of the course: a day, or the Monday of a week, or the first of a month (<see cref="Trend.Step"/>), with its value and, for blood pressure, the lower one.</summary>
public sealed record TrendPoint(DateOnly Day, decimal Value, decimal? Value2);

/// <summary>
/// The course of one kind over a span. For a kind counted per day (steps, water) <c>Today</c> is today's sum and <c>Highest</c> the highest day of the span (both null for the other kinds). <see cref="Step"/> says what one place of <see cref="Points"/> stands for: <c>day</c>, <c>week</c> or <c>month</c> (the average of the days in it). <see cref="Latest"/> is the value of the newest day of the span,
/// <see cref="Change"/> that value less the one of the oldest day, <see cref="Average"/> the average of the days; the <c>2</c> ones are the lower value of blood pressure. All null when the span has no value.
/// </summary>
public sealed record Trend(string Kind, string Unit, string Span, string Step, IReadOnlyList<TrendPoint> Points,
    decimal? Latest, decimal? Latest2, decimal? Change, decimal? Change2, decimal? Average, decimal? Average2, decimal? Today, decimal? Highest, Goal? Goal);

/// <summary>
/// The course of one kind of the person: ONE value per day (the last one written for that day; for steps and water the sum of the day), worked out by the database and bounded. A span of more than <see cref="DaysAsDays"/> days (only "all" can be one) is
/// drawn by week, a span of more than <see cref="DaysAsDays"/> weeks by month, and never more than <see cref="MaxPoints"/> places. The day of an entry is the person's own calendar day (<c>entries.day</c>); "today" is today in the person's time zone.
/// The goal of the kind comes with it, if one is set. Both statements name the owner, the first leaves out the bin (DATA-03).
/// </summary>
[Tool(Main = true)]
public sealed class ReadTrend(Zones zones, TimeProvider? clock = null) : Service<TrendQuery, Trend>
{
    public const int DaysAsDays = 370, MaxPoints = 370;

    public override ServiceInfo Info => new(Op.Read, Perms.Read);

    protected override Error? Validate(TrendQuery input)
    {
        if (Kinds.Find(input.Kind) is null) return Error.Invalid("invalid", "This kind does not exist.");
        return string.IsNullOrWhiteSpace(input.Span) || Offered.Contains(Span(input.Span)) ? null : Error.Invalid("invalid", "The span is 7d, 30d, 90d, 1y or all.");
    }

    /// <summary>The spans of the page and the tool.</summary>
    public static readonly IReadOnlyList<Base.Ui.BackSpan> Offered = [Base.Ui.BackSpan.Week, Base.Ui.BackSpan.Month, Base.Ui.BackSpan.Quarter, Base.Ui.BackSpan.Year, Base.Ui.BackSpan.All];

    private static Base.Ui.BackSpan Span(string? text) => Base.Ui.BackSpans.Parse(text?.Trim()) ?? Base.Ui.BackSpan.Month;

    /// <summary>The first day of a span that ends today: "7 days" are today and the six before it; a year is a calendar year.</summary>
    public static DateOnly? First(Base.Ui.BackSpan span, DateOnly today) => span switch
    {
        Base.Ui.BackSpan.Week => today.AddDays(-6),
        Base.Ui.BackSpan.Month => today.AddDays(-29),
        Base.Ui.BackSpan.Quarter => today.AddDays(-89),
        Base.Ui.BackSpan.Year => today.AddYears(-1).AddDays(1),
        _ => null,
    };

    private sealed record Row(string Step, TrendPoint Point, decimal Latest, decimal? Latest2, decimal Oldest, decimal? Oldest2, decimal Average, decimal? Average2, decimal Today, decimal Highest);

    private static Row Read(NpgsqlDataReader r)
    {
        static decimal? N(NpgsqlDataReader r, int i) => r.IsDBNull(i) ? null : r.GetDecimal(i);
        return new Row(r.GetString(0), new TrendPoint(r.GetFieldValue<DateOnly>(1), r.GetDecimal(2), N(r, 3)), r.GetDecimal(4), N(r, 5), r.GetDecimal(6), N(r, 7), r.GetDecimal(8), N(r, 9), r.GetDecimal(10), r.GetDecimal(11));
    }

    protected override async ValueTask<Result<Trend>> Run(Call<TrendQuery> c)
    {
        var kind = Kinds.Find(c.In.Kind)!;
        var span = Span(c.In.Span);
        var today = Days.Today(zones.For(c.Caller), clock);
        var rows = await c.Sql.QueryAsync($"""
            with daily as (
              select day,
                case when $5::boolean then sum(value) else (array_agg(value order by at desc, id desc))[1] end as v,
                (array_agg(value2 order by at desc, id desc))[1] as v2
              from entries e where user_id = $1 and kind = $2 and deleted_at is null and {DayRule.Counts("e")} and ($3::date is null or day >= $3::date) and day <= $4::date
              group by day),
            whole as (
              select case when max(day) - min(day) < {DaysAsDays} then 'day' when max(day) - min(day) < {DaysAsDays * 7} then 'week' else 'month' end as step,
                (array_agg(v order by day desc))[1] as latest, (array_agg(v2 order by day desc))[1] as latest2,
                (array_agg(v order by day))[1] as oldest, (array_agg(v2 order by day))[1] as oldest2,
                avg(v) as average, avg(v2) as average2,
                coalesce(sum(v) filter (where day = $4::date), 0) as today, max(v) as highest
              from daily)
            select w.step, date_trunc(w.step, d.day::timestamp)::date as bucket, round(avg(d.v), 4), round(avg(d.v2), 4), w.latest, w.latest2, w.oldest, w.oldest2, round(w.average, 4), round(w.average2, 4), w.today, w.highest
            from daily d cross join whole w
            group by w.step, bucket, w.latest, w.latest2, w.oldest, w.oldest2, w.average, w.average2, w.today, w.highest
            order by bucket desc limit {MaxPoints}
            """, Read, c.Ct, c.UserId, kind.Key, First(span, today), today, kind.PerDay);
        var goals = await c.Sql.QueryAsync($"select {GoalColumns.List} from goals where user_id = $1 and kind = $2", GoalColumns.Row, c.Ct, c.UserId, kind.Key);
        var goal = goals.Count == 1 ? goals[0] : null;
        var name = Base.Ui.BackSpans.Name(span);
        if (rows.Count == 0) return new Trend(kind.Key, kind.Unit, name, "day", [], null, null, null, null, null, null, null, null, goal);
        var w = rows[0];
        decimal? Round(decimal? v) => v is { } n ? Math.Round(n, kind.AsClock ? 2 : kind.Decimals, MidpointRounding.AwayFromZero) : null;
        return new Trend(kind.Key, kind.Unit, name, w.Step, [.. rows.AsEnumerable().Reverse().Select(r => r.Point)],
            w.Latest, w.Latest2, w.Latest - w.Oldest, w.Latest2 - w.Oldest2, Round(w.Average), Round(w.Average2), kind.PerDay ? w.Today : null, kind.PerDay ? w.Highest : null, goal);
    }
}
