using Health.Entries;

namespace Health.Import;

/// <summary>The sums and averages of the preview page: the small lines, the weight course and the examples. Pure.</summary>
internal static class Preview
{
    public const int LinePoints = 30, WeightPoints = 120, ExamplesShown = 10, DevicesShown = 20;

    // the span cut into equal stretches of whole days; the point stands on the first day of its stretch that has a value
    private static IEnumerable<ImportPoint> Line(IEnumerable<(DateOnly Day, decimal Value, decimal? Value2)> values, DateOnly from, DateOnly to, int points, int decimals)
    {
        var days = to.DayNumber - from.DayNumber + 1;
        return values.GroupBy(v => (long)(v.Day.DayNumber - from.DayNumber) * points / Math.Max(days, points))
            .OrderBy(g => g.Key)
            .Select(g => new ImportPoint(g.Min(v => v.Day), Round(g.Average(v => v.Value), decimals), g.Average(v => v.Value2) is { } second ? Round(second, decimals) : null));
    }

    private static decimal Round(decimal value, int decimals) => Math.Round(value, decimals, MidpointRounding.AwayFromZero);

    private static int Decimals(string kind) => kind == Item.Workout ? 0 : kind == Kinds.Sleep ? 2 : Kinds.Find(kind)!.Decimals;

    public static List<ImportKind> KindsOf(IReadOnlyList<Match> matches)
    {
        if (matches.Count == 0) return [];
        var from = matches.Min(m => m.Item.Day);
        var to = matches.Max(m => m.Item.Day);
        return [.. matches.GroupBy(m => m.Item.Kind).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => new ImportKind(g.Key,
            g.Count(m => !m.There), g.Count(m => m.There), g.Min(m => m.Item.Day), g.Max(m => m.Item.Day),
            [.. g.Select(m => m.Item.Source).OfType<string>().Distinct().Order(StringComparer.Ordinal).Take(DevicesShown)],
            // a day of training is the sum of its trainings, of every other kind the average of its values
            [.. Line(g.Key == Item.Workout ? g.GroupBy(m => m.Item.Day).Select(d => (d.Key, d.Sum(m => m.Item.Value), (decimal?)null)) : g.Select(m => (m.Item.Day, m.Item.Value, m.Item.Value2)), from, to, LinePoints, Decimals(g.Key))]))];
    }

    /// <summary>
    /// The weight over the days of the file: the person's values as they are and, apart, the file's new ones. At most <see cref="WeightPoints"/> points, half of them for each.
    /// </summary>
    public static List<WeightPoint> Weight(IReadOnlyList<Match> matches, IReadOnlyList<(DateOnly Day, decimal Value)> have)
    {
        var mine = matches.Where(m => m.Item.Kind == Kinds.Weight).ToList();
        if (mine.Count == 0) return [];
        var from = mine.Min(m => m.Item.Day);
        var to = mine.Max(m => m.Item.Day);
        IEnumerable<WeightPoint> Points(IEnumerable<(DateOnly, decimal, decimal?)> values, bool fromFile) =>
            Line(values, from, to, WeightPoints / 2, Decimals(Kinds.Weight)).Select(p => new WeightPoint(p.Day, p.Value, fromFile));
        return [.. Points(have.Where(h => h.Day >= from && h.Day <= to).Select(h => (h.Day, h.Value, (decimal?)null)), false)
            .Concat(Points(mine.Where(m => !m.There).Select(m => (m.Item.Day, m.Item.Value, (decimal?)null)), true))
            .OrderBy(p => p.Day).ThenBy(p => p.FromFile)];
    }

    /// <summary>New values to show, the newest of each kind in turn.</summary>
    public static List<ImportExample> Examples(IReadOnlyList<Match> matches) =>
        [.. matches.Where(m => !m.There).GroupBy(m => m.Item.Kind).OrderBy(g => g.Key, StringComparer.Ordinal)
            .SelectMany(g => g.OrderByDescending(m => m.Item.At).Take(ExamplesShown).Select((m, turn) => (m.Item, turn)))
            .OrderBy(x => x.turn).ThenBy(x => x.Item.Kind, StringComparer.Ordinal).Take(ExamplesShown)
            .Select(x => new ImportExample(x.Item.Kind, x.Item.Type, x.Item.Day, x.Item.Value, x.Item.Value2, x.Item.Source))];
}
