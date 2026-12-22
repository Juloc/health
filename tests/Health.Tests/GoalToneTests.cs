using Health.Goals;

namespace Health.Tests;

/// <summary>When a change is drawn in the good colour: only when the value came closer to the goal.</summary>
public class GoalToneTests
{
    [Theory]
    [InlineData("at_least", 8000, 7000, 1000, true)]       // up, still below
    [InlineData("at_least", 8000, 7000, -500, false)]      // down, away
    [InlineData("at_least", 8000, 9000, 500, false)]       // met before and after
    [InlineData("at_least", 8000, 8500, 1000, true)]       // came to meet it
    [InlineData("at_most", 80, 82, -2, true)]              // down towards
    [InlineData("at_most", 80, 84, 2, false)]              // up, away
    [InlineData("at_most", 80, 75, 2, false)]              // met before and after
    [InlineData("around", 80, 79, 2, true)]                // 77 to 79
    [InlineData("around", 80, 81, -2, true)]               // 83 to 81
    [InlineData("around", 80, 83, 2, false)]               // 81 to 83
    [InlineData("around", 80, 81, 2, false)]               // 79 to 81: as far as before
    [InlineData("at_most", 80, 82, 0, false)]              // no change
    [InlineData("around", 80, 82, 0, false)]
    public void A_change_is_good_only_when_it_came_closer(string direction, int target, int latest, int change, bool closer) =>
        Assert.Equal(closer, new Goal("weight", direction, target, null).Closer(latest, change));

    [Theory]
    [InlineData(125, -5, 79, 0, true)]                     // upper closer, lower as before
    [InlineData(125, -5, 90, 6, false)]                    // upper closer, lower farther
    [InlineData(120, 0, 82, -4, true)]
    public void For_blood_pressure_neither_value_may_move_away(int upper, int upperChange, int lower, int lowerChange, bool closer) =>
        Assert.Equal(closer, new Goal("bp", Directions.Around, 120, 80).Closer(upper, upperChange, lower, lowerChange));
}
