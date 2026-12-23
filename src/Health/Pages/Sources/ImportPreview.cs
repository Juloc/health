using System.Globalization;
using Base.Ui;
using Health.Entries;
using Health.Import;
using Health.Workouts;

namespace Health.Sources;

/// <summary>What a read file would bring: four numbers, the choice of the kinds, how nothing comes twice, the weight's course and a few of the values.</summary>
internal sealed class ImportPreview(ImportView view, FormState form) : IComponent
{
    public void Write(ref Html h)
    {
        var fresh = view.Kinds.Sum(k => k.New);
        var there = view.Kinds.Sum(k => k.AlreadyThere);
        var period = view is { From: { } from, To: { } to } ? SourceText.Length(h, from, to) : "–";
        new OnlyWide(new NumberStrip("import.file",
            new NumberBox("plus", SourceText.Number(h, fresh), "import.new") { ShowIcon = true, Cat = 2, Sub = h.Plain("import.new_sub") },
            new NumberBox(Ic.Check, SourceText.Number(h, there), "import.there") { ShowIcon = true, Cat = 0, Sub = h.Plain("import.there_sub") },
            new NumberBox(Ic.Clock, period, "import.period")
            {
                ShowIcon = true, Cat = 6, Sub = view is { From: { } a, To: { } b } ? SourceText.Period(h, a, b) : null,
            },
            new NumberBox(Ic.Phone, SourceText.Number(h, view.Devices.Count), "import.devices") { ShowIcon = true, Cat = 1, Sub = view.Devices.Count > 0 ? string.Join(", ", view.Devices) : null })
        { Many = true, Raised = true }).Write(ref h);
        new OnlyPhone(new Card("import.your_file", new NumberTrio(
            new TrioItem(new Text(SourceText.Number(h, fresh)), new T("import.new")),
            new TrioItem(new Text(SourceText.Number(h, there)), new T("import.there")),
            new TrioItem(new Text(period), new T("import.period"))))).Write(ref h);

        var left = new List<IComponent> { Choice(h), new Card("import.twice", new RowList(Rule(Ic.Check, "import.twice1"), Rule(Ic.Clock, "import.twice2"), Rule(Ic.Edit, "import.twice3"))) };
        var right = new List<IComponent>();
        if (view.Weight.Count > 0) right.Add(Course(h));
        if (view.Examples.Count > 0) right.Add(new Card("import.examples", new RowList(view.Examples.Select(Example)) { Variant = ListVariant.Rows }));
        var first = new El(Tag.Div, [.. left]).Class("stack");
        if (right.Count == 0) new PanelRow((1, first)).Write(ref h);
        else new PanelRow((1, first), (1, new El(Tag.Div, [.. right]).Class("stack"))).Write(ref h);
    }

    /// <summary>The kinds as rows with a box each. A kind with nothing new is not ticked. The counts stand in the card's data too, so the script writes their sum into the button.</summary>
    private Card Choice(in Html h)
    {
        var rows = new CheckRow[view.Kinds.Count];
        var counts = new List<string>();
        for (var i = 0; i < rows.Length; i++)
        {
            var kind = view.Kinds[i];
            var unit = kind.Kind == Kinds.Steps ? "import.days" : kind.Kind == Kinds.Sleep ? "import.nights" : "import.values";
            var sub = SourceText.Count(h, unit, kind.New);
            if (kind.AlreadyThere > 0) sub += ", " + SourceText.Count(h, "import.there_n", kind.AlreadyThere);
            var own = Kinds.Find(kind.Kind);
            rows[i] = new CheckRow(kind.Kind, SourceText.NameKey(kind.Kind), On: kind.New > 0, Sub: sub, Icon: own?.Icon ?? "flame") { Cat = own?.Cat ?? 3, Spark = Shapes.Close([.. kind.Line.Select(p => (double)p.Value)]) };
            counts.Add(kind.Kind + ":" + kind.New.ToString(CultureInfo.InvariantCulture));
        }
        IComponent[] body = [new Form("/quellen/import/" + view.Id.ToString("D"), new CheckList(ImportPage.KindField, "import.choose", form, rows)) { Id = ImportPage.FormId }];
        if (view.Kinds.All(k => k.New == 0)) body = [new El(Tag.P, new T("import.nothing")), .. body];
        return new Card(null, body) { Data = [("data-import-counts", string.Join(',', counts)), ("data-import-label", h.Plain("import.take_n"))] };
    }

    private static ListRow Rule(string icon, string key) => new(new Lead(icon), new T(key), new T(key + "_sub"));

    /// <summary>Two lines: what comes from the file and what the person has already (no second line when the person has no weight in the span of the file).</summary>
    private Chart Course(in Html h)
    {
        var course = Shapes.Course(view.Weight);
        var years = course[0].Day.Year != course[^1].Day.Year;
        var labels = Shapes.YearLabels(course);
        var there = course.Any(p => !double.IsNaN(p.Have));
        var points = new List<ChartPoint>(course.Count);
        for (var i = 0; i < course.Count; i++)
        {
            var p = course[i];
            double[] values = there ? [p.File, p.Have] : [p.File];
            points.Add(years
                ? new ChartPoint(labels[i], values, h.Plain("fmt.month." + p.Day.Month.ToString(CultureInfo.InvariantCulture)) + " " + p.Day.Year.ToString(CultureInfo.InvariantCulture))
                : new ChartPoint(p.Day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), values) { Day = p.Day });
        }
        var file = ChartSeries.Keyed("import.weight_file", 0) with { Cat = Kinds.Find(Kinds.Weight)!.Cat };
        ChartSeries[] series = there ? [file, ChartSeries.Keyed("import.weight_there", 1, "neutral")] : [file];
        return new Chart("import-weight", series, points) { TitleKey = "import.weight", Kind = ChartKind.Lines, Scale = ChartScale.Close };
    }

    private static ListRow Example(ImportExample e)
    {
        var nameKey = e.Kind == Item.Workout ? (WorkoutTypes.Find(e.Type) ?? WorkoutTypes.All[^1]).NameKey : SourceText.NameKey(e.Kind);
        return new ListRow(SourceText.Tile(e.Kind, e.Type), new T(nameKey), new When(e), new Amount(e));
    }

    private sealed class When(ImportExample e) : IComponent
    {
        public void Write(ref Html h)
        {
            h.ShortDate(e.Day);
            if (e.Source is { Length: > 0 }) { h.Text(" · "); h.Text(e.Source); }
        }
    }

    private sealed class Amount(ImportExample e) : IComponent
    {
        public void Write(ref Html h) => h.Text(SourceText.Value(h, e.Kind, e.Value, e.Value2));
    }
}
