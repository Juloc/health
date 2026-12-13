using Health.Entries;

namespace Health.Tests;

/// <summary>The catalogue of kinds and the check of an entry: pure logic, no database (docs/PLAN.md, "Data").</summary>
public class KindsTests
{
    private static EntryInput Input(string kind, string value, string value2 = "", string date = "2026-12-13", string time = "07:10", string note = "") =>
        new(kind, value, value2, date, time, note, "UTC");

    [Theory]
    [InlineData("weight", "20", true)]
    [InlineData("weight", "400", true)]
    [InlineData("weight", "19.9", false)]
    [InlineData("weight", "400.1", false)]
    [InlineData("weight", "78,4", true)]       // a comma is a decimal mark
    [InlineData("weight", "", false)]
    [InlineData("weight", "abc", false)]
    [InlineData("sleep", "0", true)]
    [InlineData("sleep", "24", true)]
    [InlineData("sleep", "24.01", false)]
    [InlineData("sleep", "7:10", true)]
    [InlineData("sleep", "7:75", false)]
    [InlineData("sleep", "24:30", false)]
    [InlineData("pulse", "20", true)]
    [InlineData("pulse", "250", true)]
    [InlineData("pulse", "19", false)]
    [InlineData("pulse", "251", false)]
    [InlineData("pulse", "58.5", false)]       // a whole-number kind takes no fraction
    [InlineData("steps", "0", true)]
    [InlineData("steps", "200000", true)]
    [InlineData("steps", "200001", false)]
    [InlineData("steps", "-1", false)]
    [InlineData("water", "0", true)]
    [InlineData("water", "20", true)]
    [InlineData("water", "20.1", false)]
    [InlineData("mood", "1", true)]
    [InlineData("mood", "5", true)]
    [InlineData("mood", "0", false)]
    [InlineData("mood", "6", false)]
    [InlineData("nonsense", "5", false)]
    public void A_value_is_checked_against_the_range_of_its_kind(string kind, string value, bool ok)
    {
        var clean = Input(kind, value).Clean();
        Assert.Equal(ok, clean.Check.Ok);
        if (!ok) Assert.NotNull(clean.Check.Error);
    }

    [Fact]
    public void Values_are_rounded_to_the_places_of_the_kind_and_sleep_can_be_typed_as_a_clock()
    {
        Assert.Equal(78.4m, Input("weight", "78,36").Clean().Value);
        Assert.Equal(7.17m, Input("sleep", "7:10").Clean().Value);
        Assert.Equal("7:10", Kinds.Clock(7.17m));
        Assert.Equal("0:00", Kinds.Clock(0m));
    }

    [Theory]
    [InlineData("120", "80", true)]
    [InlineData("120", "", false)]          // blood pressure needs the second value
    [InlineData("", "80", false)]
    [InlineData("49", "80", false)]
    [InlineData("261", "80", false)]
    [InlineData("120", "29", false)]
    [InlineData("120", "181", false)]
    [InlineData("50", "30", true)]
    [InlineData("260", "180", true)]
    [InlineData("120", "80.5", false)]
    public void Blood_pressure_needs_both_values_in_range(string sys, string dia, bool ok)
    {
        var clean = Input("bp", sys, dia).Clean();
        Assert.Equal(ok, clean.Check.Ok);
        if (ok) Assert.Equal(decimal.Parse(dia, System.Globalization.CultureInfo.InvariantCulture), clean.Value2);
    }

    [Fact]
    public void A_missing_second_value_is_named_and_a_second_value_of_another_kind_is_left_out()
    {
        var bad = Input("bp", "120").Clean().Check.Error!;
        Assert.True(bad.Fields!.ContainsKey("value2"));
        var weight = Input("weight", "80", "999").Clean();
        Assert.True(weight.Check.Ok);
        Assert.Null(weight.Value2);
    }

    [Fact]
    public void Every_wrong_field_is_named_at_once()
    {
        var error = new EntryInput("", "x", "", "not a date", "25:99", new string('n', EntryInput.NoteMax + 1), "UTC").Clean().Check.Error!;
        Assert.Equal(["date", "kind", "note", "time"], error.Fields!.Keys.Order().ToArray());
        var bp = Input("bp", "", "", "", "").Clean().Check.Error!;
        Assert.Equal(["date", "time", "value", "value2"], bp.Fields!.Keys.Order().ToArray());
    }

    [Fact]
    public void The_local_time_is_stored_as_the_moment_and_the_day_stays_the_local_day()
    {
        var clean = new EntryInput("weight", "80", "", "2026-12-13", "00:30", "", "Europe/Berlin").Clean();
        Assert.Equal(new DateOnly(2026, 12, 13), clean.Day);
        Assert.Equal(new DateTimeOffset(2026, 12, 12, 23, 30, 0, TimeSpan.Zero), clean.At);
    }

    [Fact]
    public void The_catalogue_is_fixed_and_has_the_seven_kinds()
    {
        Assert.Equal(["weight", "sleep", "pulse", "bp", "steps", "water", "mood"], Kinds.Keys);
        Assert.All(Kinds.All, k => Assert.Equal(k.Key == "bp", k.HasTwo));
    }
}
