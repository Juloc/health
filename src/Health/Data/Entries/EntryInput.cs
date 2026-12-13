using System.Globalization;
using Base.Core;

namespace Health.Entries;

/// <summary>
/// What the form of an entry posts, as the person typed it: the kind, the value, the second value (blood pressure only), the local day and time, the note. <paramref name="Zone"/> is the id of the person's time zone, which the page knows
/// and the person does not type. It checks itself (<see cref="Clean"/>) and names every wrong field at once (FORM-02); a second value of a kind that has one value is left out, not an error.
/// </summary>
public sealed record EntryInput(string Kind, string Value, string Value2, string Date, string Time, string Note, string Zone = "UTC")
{
    public const int NoteMax = 1000;

    /// <summary>The entry as it is stored, and the check that says whether it may be.</summary>
    public sealed record Cleaned(string Kind, decimal Value, decimal? Value2, DateTimeOffset At, DateOnly Day, string Note, Validator Check);

    public Cleaned Clean()
    {
        var v = new Validator();
        var kind = Kinds.Find(Kind);
        if (kind is null) v.Fail("kind", string.IsNullOrWhiteSpace(Kind) ? Validator.Required : Validator.NotValid);
        var value = kind is null ? 0m : Kinds.Read(v, "value", Value, kind.Min, kind.Max, kind.Decimals, kind.AsClock);
        decimal? value2 = null;
        if (kind is { Min2: { } min2, Max2: { } max2 }) value2 = Kinds.Read(v, "value2", Value2, min2, max2, kind.Decimals);
        var note = v.OptionalText("note", Note, NoteMax, multiline: true);

        var day = default(DateOnly);
        var at = default(DateTimeOffset);
        var dayOk = DateOnly.TryParseExact((Date ?? "").Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out day);
        if (!dayOk) v.Fail("date", string.IsNullOrWhiteSpace(Date) ? Validator.Required : Validator.NotValid);
        var timeOk = TimeOnly.TryParseExact((Time ?? "").Trim(), ["HH:mm", "HH:mm:ss", "H:mm"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var time);
        if (!timeOk) v.Fail("time", string.IsNullOrWhiteSpace(Time) ? Validator.Required : Validator.NotValid);
        if (dayOk && timeOk) at = ToUtc(day, time, Zone);
        return new Cleaned(kind?.Key ?? "", value, value2, at, day, note, v);
    }

    /// <summary>The moment of a local day and time in a zone (UTC when the zone is not known); a time that the zone skips (the hour of the spring change) moves forward by an hour.</summary>
    public static DateTimeOffset ToUtc(DateOnly day, TimeOnly time, string zoneId)
    {
        TimeZoneInfo zone;
        try { zone = TimeZoneInfo.FindSystemTimeZoneById(zoneId); }
        catch (Exception e) when (e is TimeZoneNotFoundException or InvalidTimeZoneException) { zone = TimeZoneInfo.Utc; }
        var local = day.ToDateTime(time, DateTimeKind.Unspecified);
        if (zone.IsInvalidTime(local)) local = local.AddHours(1);
        return new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(local, zone), TimeSpan.Zero);
    }
}

/// <summary>One stored entry.</summary>
public sealed record EntryRow(Guid Id, string Kind, DateTimeOffset At, DateOnly Day, decimal Value, decimal? Value2, string Source, string Note);

/// <summary>What Heute shows for one kind: the newest entry and the values of the last seven entries, oldest first, for the spark (blood pressure: the systolic).</summary>
public sealed record KindToday(Kind Kind, EntryRow Latest, IReadOnlyList<double> Recent);
