using System.Text.Json.Serialization;
using Base.Core;
using Health.Entries;

namespace Health.Goals;

/// <summary>Which way a goal points: at least, at most, or around a number.</summary>
public static class Directions
{
    public const string AtLeast = "at_least", AtMost = "at_most", Around = "around";

    public static readonly IReadOnlyList<string> All = [AtLeast, AtMost, Around];
}

/// <summary>
/// One stored goal of a person: the kind, which way, the number, and for blood pressure the lower one. <see cref="Unreadable"/>: the numbers cannot be opened; <see cref="Target"/> then is no number at all (never shown or compared, null in a tool's answer).
/// </summary>
public sealed record Goal(string Kind, string Direction, [property: JsonIgnore] decimal Target, decimal? Target2)
{
    [JsonPropertyName("target")]
    public decimal? Answered => Unreadable ? null : Target;

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Unreadable { get; init; }

    /// <summary>
    /// Whether a value that changed by <paramref name="change"/> to <paramref name="latest"/> moved towards the goal: it is closer to it than before. A value that already met the goal and still does has not moved towards it.
    /// For blood pressure neither value may be farther away and one has to be closer.
    /// </summary>
    public bool Closer(decimal latest, decimal change, decimal? latest2 = null, decimal? change2 = null)
    {
        var first = Gap(Target, latest) - Gap(Target, latest - change);
        var second = Target2 is { } lower && latest2 is { } now && change2 is { } by ? Gap(lower, now) - Gap(lower, now - by) : 0m;
        return first <= 0m && second <= 0m && (first < 0m || second < 0m);
    }

    /// <summary>How far a value is from meeting the goal; 0 when it meets it.</summary>
    private decimal Gap(decimal target, decimal value) => Direction switch
    {
        Directions.AtLeast => Math.Max(0m, target - value),
        Directions.AtMost => Math.Max(0m, value - target),
        _ => Math.Abs(value - target),
    };
}

/// <summary>What the goal dialog posts or a tool is given, as typed. It checks itself (<see cref="Clean"/>) and names every wrong field at once (FORM-02), against the range of the kind.</summary>
public sealed record GoalInput(string Kind, string Direction, string Target, string? Target2 = null)
{
    public sealed record Cleaned(Goal Goal, Validator Check);

    public Cleaned Clean()
    {
        var v = new Validator();
        var kind = Kinds.Find(Kind);
        if (kind is null) v.Fail("kind", string.IsNullOrWhiteSpace(Kind) ? Validator.Required : Validator.NotValid);
        if (!Directions.All.Contains(Direction)) v.Fail("direction", string.IsNullOrWhiteSpace(Direction) ? Validator.Required : Validator.NotValid);
        var target = kind is null ? 0m : Kinds.Read(v, "target", Target, kind.Min, kind.Max, kind.Decimals, kind.AsClock);
        decimal? target2 = null;
        if (kind is { Min2: { } min2, Max2: { } max2 }) target2 = Kinds.Read(v, "target2", Target2 ?? "", min2, max2, kind.Decimals);
        // a day's sum is aimed at a number above nothing
        if (kind is { PerDay: true } && v.Ok && target <= 0m) v.Fail("target", Validator.OutOfRange);
        return new Cleaned(new Goal(kind?.Key ?? "", Direction, target, target2), v);
    }
}
