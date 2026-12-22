using Base.Core;
using Health.Entries;

namespace Health.Goals;

/// <summary>Which way a goal points: at least, at most, or around a number.</summary>
public static class Directions
{
    public const string AtLeast = "at_least", AtMost = "at_most", Around = "around";

    public static readonly IReadOnlyList<string> All = [AtLeast, AtMost, Around];
}

/// <summary>One stored goal of a person: the kind, which way, the number, and for blood pressure the lower one.</summary>
public sealed record Goal(string Kind, string Direction, decimal Target, decimal? Target2);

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
