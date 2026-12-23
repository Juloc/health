using Health.Import;
using Health.Sources;

namespace Health.Tests;

/// <summary>What the pages of the sources make of values before they draw them: the order of the kinds, the small line and the two lines of the weight's course.</summary>
public class ShapeTests
{
    private static WeightPoint Point(int year, int month, decimal value, bool fromFile) => new(new DateOnly(year, month, 1), value, fromFile);

    [Fact]
    public void The_kinds_stand_in_the_order_of_the_page() =>
        Assert.Equal(["steps", "sleep", "weight", "pulse", "workout", "bp", "water", "mood"], Shapes.Order);

    [Fact]
    public void A_small_line_starts_at_its_smallest_value()
    {
        Assert.Equal([1.0, 0.0, 3.0], Shapes.Close([81, 80, 83]));
        Assert.Empty(Shapes.Close([]));
    }

    [Fact]
    public void Each_line_of_the_course_has_a_gap_where_it_has_no_value()
    {
        var course = Shapes.Course([Point(2021, 1, 90, true), Point(2022, 1, 88, true), Point(2022, 1, 86, false), Point(2023, 1, 84, false)]);

        Assert.Equal(3, course.Count);
        Assert.Equal((90, true), (course[0].File, double.IsNaN(course[0].Have)));
        Assert.Equal((88.0, 86.0), (course[1].File, course[1].Have));
        Assert.Equal((true, 84), (double.IsNaN(course[2].File), course[2].Have));
    }

    [Fact]
    public void Many_days_are_averaged_into_a_fixed_number_of_places()
    {
        var days = Enumerable.Range(0, 400).Select(i => new WeightPoint(new DateOnly(2021, 1, 1).AddDays(i), 80, true)).ToList();

        Assert.Equal(Shapes.CourseBins, Shapes.Course(days).Count);
        Assert.Empty(Shapes.Course([]));
    }

    [Fact]
    public void A_year_is_written_once_under_the_axis()
    {
        var points = Enumerable.Range(0, 24).Select(i => new Shapes.CoursePoint(new DateOnly(2021, 1, 1).AddMonths(i), 80, double.NaN)).ToList();

        var shown = Base.Ui.ChartMath.AxisIndices(points.Count).Select(i => Shapes.YearLabels(points)[i]).Where(l => l.Length > 0).ToList();

        Assert.Equal(shown.Distinct(), shown);
    }
}
