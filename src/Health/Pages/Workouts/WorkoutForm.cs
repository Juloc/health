using Base.Ui;
using Health.Entries;

namespace Health.Workouts;

/// <summary>The fields of the dialogs "New training" and "Change training", written once so both read alike.</summary>
internal static class WorkoutForm
{
    public static IEnumerable<IComponent> Fields(FormState f, string type, string minutes, string km, string date, string time, string note)
    {
        yield return new FormSelect("type", "workout.field.type", f, [.. WorkoutTypes.All.Select(t => new Choice(t.Key, t.NameKey))], type);
        yield return new FormControl("minutes", "workout.field.minutes", f, maxLength: 4, start: minutes).Required().Autofocus().Hints("off", "numeric");
        yield return new FormControl("km", "workout.field.km", f, maxLength: 9, start: km).Hints("off", "decimal");
        yield return new FormControl("date", "entry.field.date", f, ControlKind.Date, start: date).Required();
        yield return new FormControl("time", "entry.field.time", f, ControlKind.Time, start: time).Required();
        yield return new FormControl("note", "entry.field.note", f, ControlKind.Multiline, maxLength: EntryInput.NoteMax, start: note).Hint("entry.field.note_hint");
    }

    /// <summary>The address a form leads back to: a local one the person came from, else the training page.</summary>
    public static string Back(string? given) => Base.Service.RequestChecks.LocalOrNull(given) is { Length: <= 300 } ok ? ok : "/training";
}
