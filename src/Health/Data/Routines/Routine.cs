using Base.Core;

namespace Health.Routines;

/// <summary>
/// One routine of a person. Either <see cref="Days"/> names the weekdays it is due on (1 is Monday, 7 is Sunday) and <see cref="PerWeek"/> is null, or <see cref="Days"/> is empty and
/// <see cref="PerWeek"/> says how often a week. A routine that is not <see cref="Active"/> is paused and never due.
/// </summary>
public sealed record Routine(Guid Id, string Name, int[] Days, int? PerWeek, bool Active)
{
    /// <summary>When it was made and last changed; read only for one routine (the dialog that changes it).</summary>
    public DateTimeOffset CreatedAt { get; init; }

    public DateTimeOffset UpdatedAt { get; init; }
}

/// <summary>A routine as it stands today, in the person's time zone: ticked today or not, how often this ISO week (Monday to Sunday), and whether Heute shows it.</summary>
public sealed record RoutineToday(Guid Id, string Name, int[] Days, int? PerWeek, bool Active, bool DoneToday, int DoneThisWeek, bool DueToday);

/// <summary>What the dialog posts or a tool is given: the name and either the weekdays or a number per week. It checks itself (<see cref="Clean"/>) and names every wrong field at once (FORM-02).</summary>
public sealed record RoutineInput(string Name, int[]? Days = null, int? PerWeek = null)
{
    public const int NameMax = 100;

    public sealed record Cleaned(string Name, int[] Days, int? PerWeek, Validator Check);

    public Cleaned Clean()
    {
        var v = new Validator();
        var name = v.Text("name", Name, NameMax);
        int[] days = [.. (Days ?? []).Distinct().Order()];
        if (PerWeek is { } times)
        {
            if (days.Length > 0 || times is < 1 or > 7) v.Fail("per_week", days.Length > 0 ? Validator.NotValid : Validator.OutOfRange);
        }
        else if (days.Length == 0) v.Fail("days", Validator.Required);
        else if (days[0] < 1 || days[^1] > 7) v.Fail("days", Validator.NotValid);
        return new Cleaned(name, days, PerWeek, v);
    }
}

/// <summary>The weekdays as the table holds them (one bit each) and the ISO week of a day.</summary>
public static class Week
{
    public static short Mask(IEnumerable<int> days) => (short)days.Aggregate(0, (mask, day) => mask | (1 << (day - 1)));

    public static int[] Days(short mask) => [.. Enumerable.Range(1, 7).Where(d => (mask & (1 << (d - 1))) != 0)];

    /// <summary>1 for Monday to 7 for Sunday.</summary>
    public static int Weekday(DateOnly day) => ((int)day.DayOfWeek + 6) % 7 + 1;

    public static DateOnly Monday(DateOnly day) => day.AddDays(1 - Weekday(day));
}
