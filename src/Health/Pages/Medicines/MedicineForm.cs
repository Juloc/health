using System.Globalization;
using Base.Ui;

namespace Health.Medicines;

/// <summary>
/// What the dialogs "New medicine" and "Change medicine" show and read, written once: name, dose, daily or weekdays, how many times a day and that many time fields (<see cref="ShownWhen"/>, no script), from, to and a note.
/// </summary>
internal static class MedicineForm
{
    private const string Daily = "daily", Weekdays = "days";

    private static string N(int n) => n.ToString(CultureInfo.InvariantCulture);

    public static IEnumerable<IComponent> Fields(FormState f, Medicine? m)
    {
        yield return new FormControl("name", "medicine.field.name", f, maxLength: MedicineInput.NameMax, start: m?.Name ?? "").Required().Autofocus().Hints("off");
        yield return new FormControl("dose", "medicine.field.dose", f, maxLength: MedicineInput.DoseMax, start: m?.Dose ?? "").Hints("off");
        var daily = m is null || m.Days.Length == 7;
        yield return new FormSegmented("mode", "routine.field.mode", f, [new Choice(Daily, "routine.daily"), new Choice(Weekdays, "routine.mode.days")], daily ? Daily : Weekdays);
        yield return new ShownWhen(f, "mode", [Weekdays], new WeekdayChips("days", "routine.field.days", daily ? [] : m!.Days) { State = f, Plain = true });
        var count = m?.Times.Length ?? 1;
        yield return new FormSelect("count", "medicine.field.count", f, [.. Enumerable.Range(1, MedicineInput.TimesMax).Select(i => new Choice(N(i), "", Text: N(i)))], N(count));
        for (var i = 1; i <= MedicineInput.TimesMax; i++)
        {
            var start = m is not null && i <= m.Times.Length ? Slots.Text(m.Times[i - 1]) : m is null && i == 1 ? "08:00" : "";
            var field = new FormControl("time" + N(i), "medicine.field.time" + N(i), f, ControlKind.Time, start: start);
            yield return i == 1 ? field : new ShownWhen(f, "count", [.. Enumerable.Range(i, MedicineInput.TimesMax - i + 1).Select(N)], field);
        }
        yield return new FormControl("from", "medicine.field.from", f, ControlKind.Date, start: Day(m?.From));
        yield return new FormControl("to", "medicine.field.to", f, ControlKind.Date, start: Day(m?.To));
        yield return new FormControl("note", "entry.field.note", f, ControlKind.Multiline, maxLength: MedicineInput.NoteMax, start: m?.Note ?? "");
    }

    private static string Day(DateOnly? day) => day?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "";

    /// <summary>The posted form as the input of the service: only the chosen number of times, one left empty is wrong; daily is no weekdays at all.</summary>
    public static MedicineInput Read(FormData form)
    {
        var count = int.TryParse(form.Get("count"), NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? Math.Clamp(n, 1, MedicineInput.TimesMax) : 1;
        string[] times = [.. Enumerable.Range(1, count).Select(i => form.Get("time" + N(i)) is { Length: > 0 } t ? t : "-")];
        int[]? days = form.Get("mode") == Weekdays ? [.. form.GetAll("days").Select(d => int.TryParse(d, NumberStyles.None, CultureInfo.InvariantCulture, out var day) ? day : 0)] : null;
        return new MedicineInput(form.Get("name"), times, form.Get("dose"), days, form.Get("from"), form.Get("to"), form.Get("note"));
    }
}
