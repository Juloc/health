using Base.Core;
using Base.Service;
using Base.Ui;
using Health.Goals;
using Health.Sources;

namespace Health.Entries;

/// <summary>
/// The page of one kind (Verlauf points here for the weight): a card with the kind's tile, name (beside it the menu of the other kinds, which keeps the span), unit, goal and, but for steps and water, which way the values go (only the direction, never good or bad), the choice of the span, three numbers (the latest, the change in the span, the average; for steps and water today, the average day and the highest day),
/// the chart of one value per day and beside it (on a phone under it) the entries by day, endless by cursor. A whole row opens the entry. The person's own rows only (<see cref="ReadTrend"/> and <see cref="ListEntries"/> name the owner, DATA-03). A kind that is not in the
/// catalogue is 404. The title is the name of the kind, never a value, and no value is part of an address.
/// </summary>
[Page("/kind/{kind}", Perms.Read)]
public sealed class KindPage(ListEntries read, ReadTrend trend, Zones zones, TimeProvider? clock = null) : Page
{
    private Kind? _kind;
    private Page<EntryRow> _entries = new([], null);
    private Trend _trend = new("", "", "30d", "day", [], null, null, null, null, null, null, null, null, null);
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
        page.Title(kind.NameKey).Back("/");
        if (_canWrite)
            page.Add(new ActionBar(null, null,
                new LinkButton("/entries/new?kind=" + kind.Key + "&return=" + Uri.EscapeDataString(path), "entry.add", ButtonKind.Primary) { IconName = Ic.Plus, Dialog = true },
                new LinkButton(path + "/goal", "goal.title", ButtonKind.Quiet) { IconName = Ic.Star, Dialog = true },
                SourcesLink.Menu) { Pill = true });
        else page.Add(new ActionBar(null, null, SourcesLink.Menu));

        // a kind counted per day says nothing with a change from the first day to the last: it shows today, the average day and the highest one, and no direction
        IComponent[] badge = !kind.PerDay && _trend.Change is { } change ? [TrendBadge(kind, change)] : [];
        // the other kinds, to go to with the same span: each is a post, because the chosen kind is remembered for "Verlauf" (a write takes the token, SEC-04); a menu of the browser's own, so it works without script
        var others = new Menu("kind.choose", [.. Kinds.All.Where(k => k.Key != kind.Key).Select(k => MenuItem.Post(k.NameKey, "/history", k.Icon, false, ("kind", k.Key), ("span", _trend.Span)))]) { IconName = Ic.Down };
        var head = new RowList(new ListRow(Readings.Tile(kind), new T(kind.NameKey), new Under(kind, _trend.Goal), [.. badge, others]));
        var chooser = new SpanChooser(path, _span) { Spans = ReadTrend.Offered };
        // the change is drawn in the good colour only when there is a goal and it moved towards it; else it stands like the other numbers, never in a warning colour
        var closer = !kind.PerDay && _trend is { Goal: { Unreadable: false } goal, Latest: { } latest, Change: { } by } && Shown(kind, by) != 0m && goal.Closer(latest, by, _trend.Latest2, _trend.Change2);
        var card = _trend.Points.Count == 0 ? new Card(null, head, chooser) : new Card(null, head, chooser, closer ? new TonedNumbers(kind, _trend) : new NumberTrio(Numbers(kind)));
        IComponent days = _entries.Items.Count == 0
            ? new Card(null, new EmptyState(Ic.Activity, "kind.empty", "kind.empty_text"))
            : KindDays.List(kind, _entries, _today, _canWrite, _trend.Span, _older);
        // on a wide screen the course stands at the left and the entries at the right; on a phone one under the other
        if (_trend.LeftOut > 0 || _trend.Goal is { Unreadable: true } || _entries.Items.Any(e => e.Unreadable)) page.Add(Readings.UnreadableNote);
        page.Add(new MainSide([card, Course(kind)], [days]));
    }

    private TrioItem[] Numbers(Kind kind) => kind.PerDay
        ?
        [
            new(new Amount(kind, _trend.Today, null), new T("trend.today")),
            new(new Amount(kind, _trend.Average, null), new T("trend.average_day")),
            new(new Amount(kind, _trend.Highest, null), new T("trend.highest")),
        ]
        :
        [
            new(new Amount(kind, _trend.Latest, _trend.Latest2), new T("trend.latest")),
            new(new Amount(kind, _trend.Change, _trend.Change2, signed: true), new T("trend.change." + _trend.Span)),
            new(new Amount(kind, _trend.Average, _trend.Average2), new T("trend.average")),
        ];

    /// <summary>The line under the name: the unit, written here once for the three numbers, and the goal.</summary>
    private sealed class Under(Kind kind, Goal? goal) : IComponent
    {
        public void Write(ref Html h)
        {
            h.T(kind.UnitKey);
            h.Text(" · ");
            if (goal is null) h.T("goal.none"); else new GoalText.Line(kind, goal).Write(ref h);
        }
    }

    /// <summary>A change as the page shows it: rounded to the places of the kind, for sleep in minutes.</summary>
    private static decimal Shown(Kind kind, decimal change) => Math.Round(kind.AsClock ? change * 60m : change, kind.AsClock ? 0 : kind.Decimals, MidpointRounding.AwayFromZero);

    private static Badge TrendBadge(Kind kind, decimal change)
    {
        // the direction of the number the page shows: a change that rounds to nothing is "steady"
        var shown = Shown(kind, change);
        var (key, icon) = shown > 0 ? ("trend.rises", "arrow-up") : shown < 0 ? ("trend.falls", "arrow-down") : ("trend.steady", "minus");
        return new Badge(key, BadgeKind.Neutral) { IconName = icon };
    }

    /// <summary>The chart of the course: one area for a kind with one value, two lines for blood pressure. The scale and the marks are the base chart's own.</summary>
    private Chart Course(Kind kind)
    {
        var two = kind.HasTwo;
        ChartSeries[] series = two
            ? [ChartSeries.Keyed("trend.upper", 0) with { Cat = kind.Cat }, ChartSeries.Keyed("trend.lower", 1) with { Cat = 0 }]
            : [ChartSeries.Keyed(kind.NameKey, 0) with { Cat = kind.Cat }];
        var points = _trend.Points.Select(p => new ChartPoint(p.Day.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
            two ? [(double)p.Value, (double)(p.Value2 ?? 0m)] : [(double)p.Value]) { Day = p.Day }).ToList();
        ChartTarget[] targets = _trend.Goal is not { Unreadable: false } goal ? []
            : goal.Target2 is { } lower ? [ChartTarget.Keyed("goal.title", (double)goal.Target), ChartTarget.Keyed("goal.title", (double)lower)]
            : [ChartTarget.Keyed("goal.title", (double)goal.Target)];
        return new Chart("trend", series, points)
        {
            // what is counted over a day starts at zero; a weight or a pulse would be a flat line from there, so its scale stays close to the values and the goal
            Kind = kind.PerDay ? ChartKind.Area : ChartKind.Lines,
            Scale = kind.PerDay ? null : ChartScale.Close,
            Targets = targets,
            Format = kind.AsClock ? static v => Kinds.Clock((decimal)v) : null,
            Empty = new EmptyState(Ic.Activity, "trend.empty") { Compact = true },
        };
    }

    /// <summary>A number of the trio, without its unit (it stands under the name): <c>81,2</c>, <c>121/79</c>; with <paramref name="signed"/> a change with its sign (<c>−1,7</c>).</summary>
    private sealed class Amount(Kind kind, decimal? value, decimal? value2, bool signed = false) : IComponent
    {
        public void Write(ref Html h)
        {
            if (value is not { } first) { h.Text("–"); return; }
            One(ref h, first);
            if (value2 is { } second) { h.Text("/"); One(ref h, second); }
        }

        private void One(ref Html h, decimal number)
        {
            if (!signed) { Readings.Number(ref h, kind, number, null); return; }
            var rounded = Shown(kind, number);
            h.Text(rounded > 0 ? "+" : rounded < 0 ? "−" : "±");
            Readings.Number(ref h, kind, Math.Abs(number), null);
        }
    }

    /// <summary>
    /// The same three numbers with the change in the good colour: the base's number strip, whose change mark is the one part that carries a tone for a number. The middle box holds only that mark (the zero-width space keeps the
    /// box as high as its neighbours).
    /// </summary>
    private sealed class TonedNumbers(Kind kind, Trend trend) : IComponent
    {
        public void Write(ref Html h)
        {
            var latest = Words(ref h, trend.Latest!.Value, trend.Latest2);
            var average = Words(ref h, trend.Average!.Value, trend.Average2);
            var first = trend.Change!.Value;
            var change = Signed(ref h, first) + (trend.Change2 is { } second ? "/" + Signed(ref h, second) : "");
            new NumberStrip("trend.numbers",
                new NumberBox(kind.Icon, latest, "trend.latest"),
                new NumberBox(kind.Icon, "\u200B", "trend.change." + trend.Span) { Change = new NumberChange(change, first < 0m ? ChangeDirection.Down : ChangeDirection.Up, "ok") },
                new NumberBox(kind.Icon, average, "trend.average")).Write(ref h);
        }

        private string Words(ref Html h, decimal value, decimal? value2)
        {
            var one = One(ref h, value);
            return value2 is { } second ? one + "/" + One(ref h, second) : one;
        }

        private string Signed(ref Html h, decimal number)
        {
            var rounded = Shown(kind, number);
            return (rounded > 0 ? "+" : rounded < 0 ? "−" : "±") + One(ref h, Math.Abs(number));
        }

        private string One(ref Html h, decimal number) => kind.AsClock ? Kinds.Clock(number) : Fmt.Number(ref h, (double)number, kind.Decimals);
    }
}
