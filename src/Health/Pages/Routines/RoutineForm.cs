using System.Globalization;
using Base.Ui;

namespace Health.Routines;

/// <summary>What the dialogs "New routine" and "Change routine" show and read, written once: the name, then either the weekdays or a number per week (<see cref="ShownWhen"/>, no script).</summary>
internal static class RoutineForm
{
    private const string Days = "days", Week = "week";

    public static IEnumerable<IComponent> Fields(FormState f, Routine? routine)
    {
        yield return new FormControl("name", "routine.field.name", f, maxLength: RoutineInput.NameMax, start: routine?.Name ?? "").Required().Autofocus().Hints("off");
        yield return new FormSegmented("mode", "routine.field.mode", f, [new Choice(Days, "routine.mode.days"), new Choice(Week, "routine.mode.week")], routine?.PerWeek is null ? Days : Week);
        yield return new ShownWhen(f, "mode", [Days], new WeekdayChips("days", "routine.field.days", routine is { PerWeek: null } ? routine.Days : [1, 2, 3, 4, 5, 6, 7]) { State = f, Plain = true });
        yield return new ShownWhen(f, "mode", [Week], new FormControl("per_week", "routine.field.per_week", f, maxLength: 1, start: routine?.PerWeek?.ToString(CultureInfo.InvariantCulture) ?? "3").Hints("off", "numeric"));
    }

    /// <summary>The posted form as the input of the service; what does not belong to the chosen mode is left out, and a number that is none is out of range.</summary>
    public static RoutineInput Read(FormData form) =>
        form.Get("mode") == Week
            ? new RoutineInput(form.Get("name"), null, int.TryParse(form.Get("per_week"), NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : 0)
            : new RoutineInput(form.Get("name"), [.. form.GetAll("days").Select(d => int.TryParse(d, NumberStyles.None, CultureInfo.InvariantCulture, out var day) ? day : 0)], null);
}
