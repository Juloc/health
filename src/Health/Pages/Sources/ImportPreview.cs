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
        new NumberStrip("import.file",
            new NumberBox("plus", SourceText.Number(h, fresh), "import.new") { ShowIcon = true, Sub = h.Plain("import.new_sub") },
            new NumberBox(Ic.Check, SourceText.Number(h, there), "import.there") { ShowIcon = true, Sub = h.Plain("import.there_sub") },
            new NumberBox(Ic.Activity, view is { From: { } from, To: { } to } ? SourceText.Length(h, from, to) : "–", "import.period")
            {
                ShowIcon = true, Sub = view is { From: { } a, To: { } b } ? SourceText.Period(h, a, b) : null,
            },
            new NumberBox("upload", SourceText.Number(h, view.Devices.Count), "import.devices") { ShowIcon = true, Sub = view.Devices.Count > 0 ? string.Join(", ", view.Devices) : null })
        { Many = true, Raised = true }.Write(ref h);

        var left = new List<IComponent> { Choice(h), new Card("import.twice", new TextSteps(new T("import.twice1"), new T("import.twice2"), new T("import.twice3"))) };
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
            rows[i] = new CheckRow(kind.Kind, SourceText.NameKey(kind.Kind), On: kind.New > 0, Sub: sub, Icon: Kinds.Find(kind.Kind)?.Icon ?? Ic.Activity);
            counts.Add(kind.Kind + ":" + kind.New.ToString(CultureInfo.InvariantCulture));
        }
        IComponent[] body = [new Form("/quellen/import/" + view.Id.ToString("D"), new CheckList(ImportPage.KindField, "import.kinds", form, rows)) { Id = ImportPage.FormId }];
        if (view.Kinds.All(k => k.New == 0)) body = [new El(Tag.P, new T("import.nothing")), .. body];
        return new Card("import.choose", body) { Data = [("data-import-counts", string.Join(',', counts)), ("data-import-label", h.Plain("import.take_n"))] };
    }

    /// <summary>One line: the person's weights and the file's new ones together, as they will be after taking (a chart of two series has no gaps, and their days differ).</summary>
    private Chart Course(in Html h)
    {
        var points = view.Weight.GroupBy(p => p.Day).OrderBy(g => g.Key)
            .Select(g => new ChartPoint(g.Key.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), [(double)Math.Round(g.Average(p => p.Value), 1)]) { Day = g.Key }).ToList();
        var label = view.Weight.Any(p => !p.FromFile) ? "import.weight_both" : "import.weight_file";
        return new Chart("import-weight", [ChartSeries.Keyed(label, 0) with { Cat = Kinds.Find(Kinds.Weight)!.Cat }], points) { TitleKey = "import.weight", Kind = ChartKind.Lines, Scale = ChartScale.Close };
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
