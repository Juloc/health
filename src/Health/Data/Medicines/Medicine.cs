using System.Globalization;
using Base.Core;
using Health.Routines;

namespace Health.Medicines;

/// <summary>One medicine of a person. <see cref="Days"/> are the weekdays it is due on (1 is Monday; all seven is daily), <see cref="Times"/> the slots of a day in minutes after midnight, ascending.</summary>
public sealed record Medicine(Guid Id, string Name, string Dose, int[] Days, int[] Times, DateOnly? From, DateOnly? To, bool Active, string Note)
{
    /// <summary>When it was made and last changed; read only for one medicine (the dialog that changes it).</summary>
    public DateTimeOffset CreatedAt { get; init; }

    public DateTimeOffset UpdatedAt { get; init; }

    /// <summary>Name, dose and note cannot be opened; they are empty then. The times still count.</summary>
    public bool Unreadable { get; init; }

    /// <summary>Whether it is due at all on this day: not paused, inside from and to, on this weekday.</summary>
    public bool DueOn(DateOnly day) => Active && PlannedOn(day);

    /// <summary>The same without the pause: what the person may still tick for a past day.</summary>
    public bool PlannedOn(DateOnly day) => (From is not { } from || day >= from) && (To is not { } to || day <= to) && Days.Contains(Week.Weekday(day));
}

/// <summary>The states of an intake. <see cref="Taken"/> and <see cref="Skipped"/> are stored; <see cref="Open"/> (its time has not come) and <see cref="Due"/> (it has) are the two ways of having no row.</summary>
public static class IntakeState
{
    public const string Taken = "taken", Skipped = "skipped", Open = "open", Due = "due";
}

/// <summary>A time slot written and read as <c>HH:mm</c>, and the moment it stands for in a person's zone.</summary>
public static class Slots
{
    public static string Text(int slot) => (slot / 60).ToString("00", CultureInfo.InvariantCulture) + ":" + (slot % 60).ToString("00", CultureInfo.InvariantCulture);

    public static int? Parse(string? text) =>
        TimeOnly.TryParseExact(text?.Trim(), ["HH:mm", "H:mm", "HH:mm:ss"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var t) ? t.Hour * 60 + t.Minute : null;

    /// <summary>
    /// The moment of a slot of a local day. A time the clocks skip (spring) is read with the offset from before the change, so it comes one gap later (02:30 is 03:30); a time that happens twice (autumn) is the first of the two.
    /// </summary>
    public static DateTimeOffset Moment(DateOnly day, int slot, TimeZoneInfo zone)
    {
        var local = day.ToDateTime(new TimeOnly(slot / 60, slot % 60), DateTimeKind.Unspecified);
        var offset = zone.IsAmbiguousTime(local) ? zone.GetAmbiguousTimeOffsets(local).Max()
            : zone.IsInvalidTime(local) ? zone.GetUtcOffset(local.AddHours(-3))
            : zone.GetUtcOffset(local);
        return new DateTimeOffset(local, offset).ToUniversalTime();
    }
}

/// <summary>
/// What the dialog posts or a tool is given, as typed. <see cref="Days"/> null is daily, an empty list is "no weekday chosen" and wrong; <see cref="Times"/> are <c>HH:mm</c>, empty ones are left out. It checks itself (<see cref="Clean"/>) and names every wrong field at once (FORM-02).
/// </summary>
public sealed record MedicineInput(string Name, string[] Times, string? Dose = null, int[]? Days = null, string? From = null, string? To = null, string? Note = null)
{
    public const int NameMax = 100, DoseMax = 100, NoteMax = 500, TimesMax = 8;

    public sealed record Cleaned(string Name, string Dose, int[] Days, int[] Times, DateOnly? From, DateOnly? To, string Note, Validator Check);

    public Cleaned Clean()
    {
        var v = new Validator();
        var name = v.Text("name", Name, NameMax);
        var dose = (Dose ?? "").Trim();
        if (dose.Length > DoseMax) v.Fail("dose", Validator.TooLong);
        var note = (Note ?? "").Trim();
        if (note.Length > NoteMax) v.Fail("note", Validator.TooLong);

        int[] days = Days is null ? [1, 2, 3, 4, 5, 6, 7] : [.. Days.Distinct().Order()];
        if (days.Length == 0) v.Fail("days", Validator.Required);
        else if (days[0] < 1 || days[^1] > 7) v.Fail("days", Validator.NotValid);

        var times = new SortedSet<int>();
        var given = Times ?? [];
        for (var i = 0; i < given.Length; i++)
        {
            if (string.IsNullOrWhiteSpace(given[i])) continue;
            if (Slots.Parse(given[i]) is { } slot) times.Add(slot);
            else v.Fail("time" + (i + 1).ToString(CultureInfo.InvariantCulture), Validator.NotValid);
        }
        if (times.Count == 0) v.Fail("time1", Validator.Required);
        else if (times.Count > TimesMax) v.Fail("time1", Validator.OutOfRange);

        var from = Day(v, "from", From);
        var to = Day(v, "to", To);
        if (from is { } f && to is { } t && t < f) v.Fail("to", Validator.OutOfRange);
        return new Cleaned(name, dose, days, [.. times], from, to, note, v);
    }

    private static DateOnly? Day(Validator v, string field, string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        if (DateOnly.TryParseExact(text.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day)) return day;
        v.Fail(field, Validator.NotValid);
        return null;
    }
}
