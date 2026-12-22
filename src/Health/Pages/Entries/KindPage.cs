using Base.Core;
using Base.Service;
using Base.Ui;
using Health.Goals;

namespace Health.Entries;

/// <summary>
/// The page of one kind (Verlauf points here for the weight): a card with the kind's tile, name, goal in words and which way the values go (only the direction, never good or bad), the choice of the span, three numbers (the latest, the change in the span, the average),
/// the chart of one value per day and under it the entries by day, endless by cursor. A whole row opens the entry. The person's own rows only (<see cref="ReadTrend"/> and <see cref="ListEntries"/> name the owner, DATA-03). A kind that is not in the
/// catalogue is 404. The title is the name of the kind, never a value, and no value is part of an address.
/// </summary>
[Page("/kind/{kind}", Perms.Read)]
public sealed class KindPage(ListEntries read, ReadTrend trend, Zones zones, TimeProvider? clock = null) : Page
{
    private Kind? _kind;
    private Page<EntryRow> _entries = new([], null);
    private Trend _trend = new("", "", "30d", "day", [], null, null, null, null, null, null, null);
    private BackSpan _span = BackSpan.Month;
    private DateOnly _today;
    private bool _canWrite, _older;

    public override async ValueTask Load(PageContext c)
    {
        _canWrite = c.Allows(Perms.Write);
        _kind = Kinds.Find(c.Route("kind"));
        if (_kind is null) { c.Fail(Error.NotFound()); return; }
        _span = BackSpans.FromQuery(c.Query("span"), BackSpan.Month, ReadTrend.Offered);
        _today = Days.Today(zones.For(c.Caller), clock);
        _older = c.Query("after") is { Length: > 0 };
        var course = await c.Run(trend, new TrendQuery(_kind.Key, BackSpans.Name(_span)));
        if (!course.Ok) { c.Fail(course.Error!); return; }
        _trend = course.Value;
        var result = await c.Run(read, new EntryQuery(_kind.Key, After: c.Query("after")));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _entries = result.Value;
    }

    public override void Define(PageBody page)
    {
        var kind = _kind!;
        var path = "/kind/" + kind.Key;
        page.Title(kind.NameKey).Back("/").Layout("narrow stack");
        if (_canWrite)
            page.Add(new ActionBar(null, null,
                new LinkButton("/entries/new?kind=" + kind.Key + "&return=" + Uri.EscapeDataString(path), "entry.add", ButtonKind.Primary) { IconName = Ic.Plus, Dialog = true },
                new LinkButton(path + "/goal", "goal.title", ButtonKind.Quiet) { IconName = Ic.Star, Dialog = true }) { Pill = true });

        IComponent[] badge = _trend.Change is { } change ? [TrendBadge(kind, change)] : [];
        var head = new RowList(new ListRow(Readings.Tile(kind), new T(kind.NameKey), _trend.Goal is { } goal ? new GoalText.Line(kind, goal) : new T("goal.none"), badge));
        var chooser = new SpanChooser(path, _span) { Spans = ReadTrend.Offered };
        if (_trend.Points.Count == 0)
            page.Add(new Card(null, head, chooser));
        else
            page.Add(new Card(null, head, chooser, new NumberTrio(
                new TrioItem(new Amount(kind, _trend.Latest, _trend.Latest2), new T("trend.latest")),
                new TrioItem(new Amount(kind, _trend.Change, _trend.Change2, signed: true), new T("trend.change." + _trend.Span)),
                new TrioItem(new Amount(kind, _trend.Average, _trend.Average2), new T("trend.average")))));
        page.Add(Course(kind));

        if (_entries.Items.Count == 0)
            page.Add(new Card(null, new EmptyState(Ic.Activity, "kind.empty", "kind.empty_text")));
        else
            page.Add(KindDays.List(kind, _entries, _today, _canWrite, _trend.Span, _older));
    }

    private static Badge TrendBadge(Kind kind, decimal change)
    {
        // the direction of the number the page shows: a change that rounds to nothing is "steady"
        var shown = Math.Round(kind.AsClock ? change * 60m : change, kind.AsClock ? 0 : kind.Decimals, MidpointRounding.AwayFromZero);
        var (key, icon) = shown > 0 ? ("trend.rises", "arrow-up") : shown < 0 ? ("trend.falls", "arrow-down") : ("trend.steady", "minus");
        return new Badge(key, BadgeKind.Neutral) { IconName = icon };
    }

    /// <summary>The chart of the course: one area for a kind with one value, two lines for blood pressure. The scale and the marks are the base chart's own.</summary>
    private Chart Course(Kind kind)
    {
        var two = kind.HasTwo;
        ChartSeries[] series = two
            ? [ChartSeries.Keyed("trend.upper", kind.ChartColour), ChartSeries.Keyed("trend.lower", 0)]
            : [ChartSeries.Keyed(kind.NameKey, kind.ChartColour)];
        var points = _trend.Points.Select(p => new ChartPoint(p.Day.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
            two ? [(double)p.Value, (double)(p.Value2 ?? 0m)] : [(double)p.Value]) { Day = p.Day }).ToList();
        return new Chart("trend", series, points)
        {
            Kind = two ? ChartKind.Lines : ChartKind.Area,
            Format = kind.AsClock ? static v => Kinds.Clock((decimal)v) : null,
            Empty = new EmptyState(Ic.Activity, "trend.empty") { Compact = true },
        };
    }

    /// <summary>A number of the trio with its unit: <c>81,2 kg</c>, <c>121/79 mmHg</c>; with <paramref name="signed"/> a change with its sign (<c>−1,7 kg</c>).</summary>
    private sealed class Amount(Kind kind, decimal? value, decimal? value2, bool signed = false) : IComponent
    {
        public void Write(ref Html h)
        {
            if (value is not { } first) { h.Text("–"); return; }
            One(ref h, first);
            if (value2 is { } second) { h.Text("/"); One(ref h, second); }
            Readings.Unit(ref h, kind);
        }

        private void One(ref Html h, decimal number)
        {
            if (!signed) { Readings.Number(ref h, kind, number, null); return; }
            var rounded = Math.Round(kind.AsClock ? number * 60m : number, kind.AsClock ? 0 : kind.Decimals, MidpointRounding.AwayFromZero);
            h.Text(rounded > 0 ? "+" : rounded < 0 ? "−" : "±");
            Readings.Number(ref h, kind, Math.Abs(number), null);
        }
    }
}
