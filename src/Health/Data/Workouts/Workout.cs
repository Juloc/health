using System.Globalization;
using System.Text.Json.Serialization;
using Base.Core;
using Base.Ui;
using Health.Entries;

namespace Health.Workouts;

/// <summary>One type of training of the fixed catalogue (<see cref="WorkoutTypes"/>). The name is a text (<c>workout.type.{key}</c>); <see cref="Cat"/> is the colour of the kit's categories.</summary>
public sealed record WorkoutType(string Key, string Icon, int Cat)
{
    public string NameKey => "workout.type." + Key;
}

/// <summary>The fixed catalogue of the types of training. The icons are those the base's sprite already has.</summary>
public static class WorkoutTypes
{
    public static readonly IReadOnlyList<WorkoutType> All =
    [
        new("run", "flame", 3),
        new("walk", Ic.Sun, 2),
        new("bike", Ic.Refresh, 0),
        new("strength", Ic.Bolt, 6),
        new("swim", "drop", 1),
        new("yoga", "heart", 5),
        new("other", Ic.Activity, 8),
    ];

    public static IReadOnlyList<string> Keys { get; } = [.. All.Select(t => t.Key)];

    public static WorkoutType? Find(string? key) => All.FirstOrDefault(t => t.Key == key);
}

/// <summary>
/// One stored training. <see cref="Distance"/> is in metres, null when none was written. <see cref="Unreadable"/>: its sealed part cannot be opened; <see cref="Minutes"/> then is no number at all (never shown or summed, null in a tool's answer).
/// </summary>
public sealed record Workout(Guid Id, string Type, DateTimeOffset At, DateOnly Day, [property: JsonIgnore] int Minutes, int? Distance, string Note, int Version, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt)
{
    [JsonPropertyName("minutes")]
    public int? Answered => Unreadable ? null : Minutes;

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Unreadable { get; init; }

    /// <summary>Where it came from: <c>hand</c>, <c>apple</c> or <c>google</c>.</summary>
    public string Source { get; init; } = "hand";

    /// <summary>The device or app of a fetched training, where known; for the pages alone (a name out of a file).</summary>
    [JsonIgnore]
    public string? SourceName { get; init; }
}

/// <summary>
/// What the form of a training posts or a tool is given, as typed: the type, the minutes, the distance in kilometres, the local day (yyyy-MM-dd) and time (HH:mm) of the start and the note. It checks itself (<see cref="Clean"/>) and names every wrong
/// field at once (FORM-02). The person's time zone is not typed: the caller of <see cref="Clean"/> knows it.
/// </summary>
public sealed record WorkoutInput(string Type, string Minutes, string? Km = null, string? Date = null, string? Time = null, string? Note = null)
{
    public const int MinutesMin = 1, MinutesMax = 1440;
    public const decimal KmMax = 1000m;

    public sealed record Cleaned(string Type, int Minutes, int? Distance, DateTimeOffset At, DateOnly Day, string Note, Validator Check);

    /// <summary>With <paramref name="now"/> a day that is left out is today and a time that is left out is the time of now (for today) or noon; without it both are required, as on the form.</summary>
    public Cleaned Clean(string zoneId = "UTC", DateTimeOffset? now = null)
    {
        var date = Date;
        var time = Time;
        if (now is { } moment)
        {
            var (today, clock) = EntryInput.Local(moment, zoneId);
            if (string.IsNullOrWhiteSpace(date)) date = today;
            if (string.IsNullOrWhiteSpace(time)) time = date.Trim() == today ? clock : "12:00";
        }
        var v = new Validator();
        var type = WorkoutTypes.Find(Type);
        if (type is null) v.Fail("type", string.IsNullOrWhiteSpace(Type) ? Validator.Required : Validator.NotValid);
        var minutes = (int)Kinds.Read(v, "minutes", Minutes, MinutesMin, MinutesMax, 0);
        int? distance = null;
        if (!string.IsNullOrWhiteSpace(Km))
        {
            // kilometres with metres as their smallest step; less than one metre is no distance
            var km = Kinds.Read(v, "km", Km, 0.001m, KmMax, 3);
            distance = (int)(km * 1000m);
        }
        var note = v.OptionalText("note", Note ?? "", EntryInput.NoteMax, multiline: true);

        var at = default(DateTimeOffset);
        var dayOk = DateOnly.TryParseExact((date ?? "").Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day);
        if (!dayOk) v.Fail("date", string.IsNullOrWhiteSpace(date) ? Validator.Required : Validator.NotValid);
        else if (!WorkoutDays.InRange(day)) { v.Fail("date", Validator.OutOfRange); dayOk = false; }
        var timeOk = TimeOnly.TryParseExact((time ?? "").Trim(), ["HH:mm", "HH:mm:ss", "H:mm"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var timeOfDay);
        if (!timeOk) v.Fail("time", string.IsNullOrWhiteSpace(time) ? Validator.Required : Validator.NotValid);
        if (dayOk && timeOk) at = EntryInput.ToUtc(day, timeOfDay, zoneId);
        return new Cleaned(type?.Key ?? "", minutes, distance, at, day, note, v);
    }
}

/// <summary>The weekly goal in minutes, as typed: at least this many a week.</summary>
public sealed record WorkoutGoalInput(string Minutes)
{
    public const int Max = 7 * WorkoutInput.MinutesMax;

    /// <summary>The key of the goal's row in the table of goals (no kind of body value has it).</summary>
    public const string Key = "workout";

    public sealed record Cleaned(int Minutes, Validator Check);

    public Cleaned Clean()
    {
        var v = new Validator();
        return new Cleaned((int)Kinds.Read(v, "minutes", Minutes, 1, Max, 0), v);
    }
}

/// <summary>The days a training can have: a year far enough from the ends of the calendar that a week around it exists.</summary>
public static class WorkoutDays
{
    public static bool InRange(DateOnly day) => day.Year is >= 1900 and <= 2999;

    public static DateOnly? Parse(string? text) =>
        DateOnly.TryParseExact((text ?? "").Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) && InRange(d) ? d : null;
}
