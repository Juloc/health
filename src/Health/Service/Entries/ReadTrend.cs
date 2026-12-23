using System.Text.Json.Serialization;
using Base.Core;
using Base.Service;
using Health.Goals;
using Health.Sealing;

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
    decimal? Latest, decimal? Latest2, decimal? Change, decimal? Change2, decimal? Average, decimal? Average2, decimal? Today, decimal? Highest, Goal? Goal)
{
    /// <summary>Values of the span that cannot be opened: the numbers and the course are without them.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int LeftOut { get; init; }
}

/// <summary>
/// The course of one kind of the person: ONE value per day (the last one written for that day; for steps and water the sum of the day), worked out here because the values are sealed, and bounded: at most the newest <see cref="MaxDays"/> days
/// (15 years; steps and water: the newest <see cref="MaxRows"/> entries) are read. A span of more than <see cref="DaysAsDays"/> days (only "all" can be one) is
/// drawn by week, a span of more than <see cref="DaysAsDays"/> weeks by month, and never more than <see cref="MaxPoints"/> places. The day of an entry is the person's own calendar day (<c>entries.day</c>); "today" is today in the person's time zone.
/// The goal of the kind comes with it, if one is set. Both statements name the owner, the first leaves out the bin (DATA-03).
/// </summary>
[Tool(Main = true)]
public sealed class ReadTrend(Zones zones, RowSeal seal, TimeProvider? clock = null) : Service<TrendQuery, Trend>
{
    public const int DaysAsDays = 370, MaxPoints = 370, MaxDays = 5500, MaxRows = 20000;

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

    private sealed record Row(DateOnly Day, EntryPart? Part);

    protected override async ValueTask<Result<Trend>> Run(Call<TrendQuery> c)
    {
        var kind = Kinds.Find(c.In.Kind)!;
        var span = Span(c.In.Span);
        var today = Days.Today(zones.For(c.Caller), clock);
        var person = c.UserId;
        // the values are sealed, so the days are worked out here; only the span's days are read: of a counted kind every row of a day, of every other kind the last one alone
        var limit = kind.PerDay ? MaxRows : MaxDays;
        var rows = await c.Sql.QueryAsync($"""
            select {(kind.PerDay ? "" : "distinct on (day)")} day, id, value, value2, sealed
            from entries e where user_id = $1 and kind = $2 and deleted_at is null and {DayRule.Counts("e")} and ($3::date is null or day >= $3::date) and day <= $4::date
            order by day desc, at desc, id desc limit {limit}
            """, r => new Row(r.GetFieldValue<DateOnly>(0),
                seal.Read(r, 4, Bindings.Entry(person, r.GetGuid(1)), static r => new EntryPart(r.GetDecimal(2), r.IsDBNull(3) ? null : r.GetDecimal(3)))),
            c.Ct, c.UserId, kind.Key, First(span, today), today);
        var goals = await c.Sql.QueryAsync($"select {GoalColumns.List} from goals where user_id = $1 and kind = $2", GoalColumns.Row(seal, person), c.Ct, c.UserId, kind.Key);
        var goal = goals.Count == 1 ? goals[0] : null;

        // a counted day of which the limit cut a part off would be a sum too small: it is left away
        if (kind.PerDay && rows.Count == MaxRows) rows.RemoveAll(r => r.Day == rows[^1].Day);
        var leftOut = rows.Count(r => r.Part is null);
        seal.Report(leftOut + (goal is { Unreadable: true } ? 1 : 0));
        // one value per day, the newest day first
        var days = rows.Where(r => r.Part is not null).GroupBy(r => r.Day)
            .Select(g => new TrendPoint(g.Key, kind.PerDay ? g.Sum(r => r.Part!.Value) : g.First().Part!.Value, g.First().Part!.Value2)).ToList();

        var name = Base.Ui.BackSpans.Name(span);
        if (days.Count == 0) return new Trend(kind.Key, kind.Unit, name, "day", [], null, null, null, null, null, null, null, null, goal) { LeftOut = leftOut };
        var (newest, oldest) = (days[0], days[^1]);
        var reach = newest.Day.DayNumber - oldest.Day.DayNumber;
        var step = reach < DaysAsDays ? "day" : reach < DaysAsDays * 7 ? "week" : "month";
        DateOnly Bucket(DateOnly day) => step == "day" ? day : step == "week" ? day.AddDays(-(((int)day.DayOfWeek + 6) % 7)) : new DateOnly(day.Year, day.Month, 1);
        static decimal? Mean(IEnumerable<decimal?> values) => values.Average() is { } mean ? Math.Round(mean, 4, MidpointRounding.AwayFromZero) : null;
        var points = days.GroupBy(d => Bucket(d.Day)).Take(MaxPoints)
            .Select(g => new TrendPoint(g.Key, Mean(g.Select(d => (decimal?)d.Value))!.Value, Mean(g.Select(d => d.Value2)))).Reverse().ToList();
        decimal? Round(decimal? v) => v is { } n ? Math.Round(n, kind.AsClock ? 2 : kind.Decimals, MidpointRounding.AwayFromZero) : null;
        return new Trend(kind.Key, kind.Unit, name, step, points, newest.Value, newest.Value2, newest.Value - oldest.Value, newest.Value2 - oldest.Value2,
            Round(Mean(days.Select(d => (decimal?)d.Value))), Round(Mean(days.Select(d => d.Value2))),
            kind.PerDay ? days.Where(d => d.Day == today).Sum(d => d.Value) : null, kind.PerDay ? days.Max(d => d.Value) : null, goal) { LeftOut = leftOut };
    }
}
