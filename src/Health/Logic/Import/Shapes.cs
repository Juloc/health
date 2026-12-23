using System.Globalization;
using Base.Ui;
using Health.Entries;
using Health.Import;

namespace Health.Sources;

/// <summary>What the pages of the sources make of values before they draw them: the order of the kinds, the small line and the two lines of the weight's course. Pure.</summary>
public static class Shapes
{
    /// <summary>The order of the kinds on "Quellen": what moves every day first.</summary>
    public static readonly IReadOnlyList<string> Order = [Kinds.Steps, Kinds.Sleep, Kinds.Weight, Kinds.Pulse, Item.Workout, Kinds.BloodPressure, Kinds.Water, Kinds.Mood];

    /// <summary>
    /// The values of a small line lowered so that the smallest is its bottom: the line of a tile and of a row then stays close to the values instead of starting at zero (the base parts start a spark at 0).
    /// </summary>
    public static IReadOnlyList<double> Close(IReadOnlyList<double> values)
    {
        if (values.Count == 0) return values;
        var min = values.Min();
        return [.. values.Select(v => v - min)];
    }

    /// <summary>One place of the weight's course: the file's new weights and the person's own, averaged; <see cref="double.NaN"/> where one of them has none (a gap).</summary>
    public readonly record struct CoursePoint(DateOnly Day, double File, double Have);

    public const int CourseBins = 40;

    /// <summary>The span cut into at most <see cref="CourseBins"/> equal stretches of days, so both lines share their places and do not break each other; a stretch with no value of either is left out.</summary>
    public static List<CoursePoint> Course(IReadOnlyList<WeightPoint> weights)
    {
        if (weights.Count == 0) return [];
        var from = weights.Min(p => p.Day).DayNumber;
        var days = weights.Max(p => p.Day).DayNumber - from + 1;
        var bins = Math.Min(CourseBins, weights.Select(p => p.Day).Distinct().Count());
        static double Mean(IEnumerable<WeightPoint> points) => points.Any() ? (double)Math.Round(points.Average(p => p.Value), 1) : double.NaN;
        return [.. weights.GroupBy(p => (long)(p.Day.DayNumber - from) * bins / days).OrderBy(g => g.Key)
            .Select(g => new CoursePoint(g.Min(p => p.Day), Mean(g.Where(p => p.FromFile)), Mean(g.Where(p => !p.FromFile))))];
    }

    /// <summary>The label of each place when the course spans years: the year, written once under the axis (an earlier repeat among the labels the axis shows is left empty).</summary>
    public static string[] YearLabels(IReadOnlyList<CoursePoint> points)
    {
        var labels = points.Select(p => p.Day.Year.ToString(CultureInfo.InvariantCulture)).ToArray();
        var axis = ChartMath.AxisIndices(points.Count);
        var seen = new HashSet<int>();
        for (var k = axis.Length - 1; k >= 0; k--)
            if (!seen.Add(points[axis[k]].Day.Year)) labels[axis[k]] = "";
        return labels;
    }
}
