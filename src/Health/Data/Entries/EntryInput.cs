using System.Text.Json.Serialization;
using System.Globalization;
using Base.Core;

namespace Health.Entries;

/// <summary>
/// What the form of an entry posts or a tool is given, as typed: the kind, the value, the second value (blood pressure only), the local day (yyyy-MM-dd) and time (HH:mm), the note. It checks itself (<see cref="Clean"/>) and names every
/// wrong field at once (FORM-02); a second value of a kind that has one value is left out, not an error. The person's time zone is not typed: the caller of <see cref="Clean"/> knows it.
/// </summary>
public sealed record EntryInput(string Kind, string Value, string? Value2 = null, string? Date = null, string? Time = null, string? Note = null)
{
    public const int NoteMax = 1000;

    /// <summary>The entry as it is stored, and the check that says whether it may be.</summary>
    public sealed record Cleaned(string Kind, decimal Value, decimal? Value2, DateTimeOffset At, DateOnly Day, string Note, Validator Check);

    /// <summary>
    /// Reads the input in the person's zone <paramref name="zoneId"/>. With <paramref name="now"/> a day that is left out is today and a time that is left out is the time of now (for today) or noon (for another day), so a tool
    /// need only give the value; without it a day and a time are required, as on the form.
    /// </summary>
    public Cleaned Clean(string zoneId = "UTC", DateTimeOffset? now = null)
    {
        var date = Date;
        var time = Time;
        if (now is { } moment)
        {
            var local = TimeZoneInfo.ConvertTime(moment, ZoneOf(zoneId));
            var today = local.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            if (string.IsNullOrWhiteSpace(date)) date = today;
            if (string.IsNullOrWhiteSpace(time)) time = date.Trim() == today ? local.ToString("HH:mm", CultureInfo.InvariantCulture) : "12:00";
        }
        var v = new Validator();
        var kind = Kinds.Find(Kind);
        if (kind is null) v.Fail("kind", string.IsNullOrWhiteSpace(Kind) ? Validator.Required : Validator.NotValid);
        var value = kind is null ? 0m : Kinds.Read(v, "value", Value, kind.Min, kind.Max, kind.Decimals, kind.AsClock);
        decimal? value2 = null;
        if (kind is { Min2: { } min2, Max2: { } max2 }) value2 = Kinds.Read(v, "value2", Value2 ?? "", min2, max2, kind.Decimals);
        var note = v.OptionalText("note", Note ?? "", NoteMax, multiline: true);

        var day = default(DateOnly);
        var at = default(DateTimeOffset);
        var dayOk = DateOnly.TryParseExact((date ?? "").Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out day);
        if (!dayOk) v.Fail("date", string.IsNullOrWhiteSpace(date) ? Validator.Required : Validator.NotValid);
        var timeOk = TimeOnly.TryParseExact((time ?? "").Trim(), ["HH:mm", "HH:mm:ss", "H:mm"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var timeOfDay);
        if (!timeOk) v.Fail("time", string.IsNullOrWhiteSpace(time) ? Validator.Required : Validator.NotValid);
        if (dayOk && timeOk) at = ToUtc(day, timeOfDay, zoneId);
        return new Cleaned(kind?.Key ?? "", value, value2, at, day, note, v);
    }

    private static TimeZoneInfo ZoneOf(string zoneId)
    {
        try { return TimeZoneInfo.FindSystemTimeZoneById(zoneId); }
        catch (Exception e) when (e is TimeZoneNotFoundException or InvalidTimeZoneException) { return TimeZoneInfo.Utc; }
    }

    /// <summary>The local day and time of a moment in a zone, the way <see cref="Clean"/> reads them (the edit form shows a stored entry with them).</summary>
    public static (string Date, string Time) Local(DateTimeOffset at, string zoneId)
    {
        var local = TimeZoneInfo.ConvertTime(at, ZoneOf(zoneId));
        return (local.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), local.ToString("HH:mm", CultureInfo.InvariantCulture));
    }

    /// <summary>The moment of a local day and time in a zone (UTC when the zone is not known); a time that the zone skips (the hour of the spring change) moves forward by an hour.</summary>
    public static DateTimeOffset ToUtc(DateOnly day, TimeOnly time, string zoneId)
    {
        var zone = ZoneOf(zoneId);
        var local = day.ToDateTime(time, DateTimeKind.Unspecified);
        if (zone.IsInvalidTime(local)) local = local.AddHours(1);
        return new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(local, zone), TimeSpan.Zero);
    }
}

/// <summary>
/// One stored entry. <see cref="Unreadable"/>: its sealed part cannot be opened; <see cref="Value"/> then is no value at all (0, never shown, never summed, and <c>value</c> is null in a tool's answer).
/// </summary>
public sealed record EntryRow(Guid Id, string Kind, DateTimeOffset At, DateOnly Day, [property: JsonIgnore] decimal Value, decimal? Value2, string Source, string Note, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt, Guid? CreatedBy, Guid? UpdatedBy)
{
    [JsonPropertyName("value")]
    public decimal? Answered => Unreadable ? null : Value;

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Unreadable { get; init; }

    /// <summary>The device or app a fetched value came from, where known. A name out of a file: not part of a tool's answer, the pages alone show it.</summary>
    [JsonIgnore]
    public string? SourceName { get; init; }
}

/// <summary>What Heute shows for one kind: the newest entry and the values of the last seven entries, oldest first, for the spark (blood pressure: the systolic; one that cannot be opened is left out).</summary>
public sealed record KindToday(Kind Kind, EntryRow Latest, IReadOnlyList<double> Recent)
{
    /// <summary>Values of the last seven that cannot be opened: <see cref="Recent"/> is without them.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int LeftOut { get; init; }
}

/// <summary>Today's training (newest first), the minutes of this week and the weekly goal in minutes (null: none set).</summary>
public sealed record TrainingToday(IReadOnlyList<Health.Workouts.Workout> Workouts, int WeekMinutes, int? GoalMinutes)
{
    /// <summary>Trainings of the week that cannot be opened, so <see cref="WeekMinutes"/> is without them.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int LeftOut { get; init; }

    /// <summary>A goal is set and cannot be opened.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool GoalUnreadable { get; init; }
}

/// <summary>
/// What Heute and read_today answer: the latest value of each kind, today's training, the goals (with today's sum for those counted per day), the routines due today and the medicines with an intake today.
/// <see cref="HasRoutines"/> and <see cref="HasMedicines"/> say whether the person has any at all, also when none is due today.
/// </summary>
public sealed record TodayView(IReadOnlyList<KindToday> Values, TrainingToday Training, IReadOnlyList<Health.Goals.GoalToday> Goals,
    IReadOnlyList<Health.Routines.RoutineToday> Routines, bool HasRoutines, IReadOnlyList<Health.Medicines.MedicationView> Medicines, bool HasMedicines);
