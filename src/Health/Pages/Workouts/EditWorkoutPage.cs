using System.Globalization;
using Base.Core;
using Base.Service;
using Base.Ui;
using Health.Entries;

namespace Health.Workouts;

/// <summary>
/// "Change training" as a form dialog on the training's own address, with Delete set apart at the bottom left (to the bin at once, the toast has Undo). It is read first, so another person's training, one in the bin and one that is gone are 404 before
/// anything is shown (DATA-03); the change names the owner again.
/// </summary>
[Page("/training/{id:guid}", Perms.Write)]
public sealed class EditWorkoutPage(ReadWorkout read, UpdateWorkout update, Zones zones) : Page
{
    private Workout _workout = new(Guid.Empty, "other", default, default, 1, null, "", 1, default, default);
    private string _date = "", _time = "", _back = "/training";

    public override async ValueTask Load(PageContext c)
    {
        _back = WorkoutForm.Back(c.Query("return"));
        var result = await c.Run(read, c.RouteGuid("id") ?? Guid.Empty);
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _workout = result.Value;
        (_date, _time) = EntryInput.Local(_workout.At, zones.For(c.Caller).Id);
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var found = await c.Run(read, c.RouteGuid("id") ?? Guid.Empty);
        if (!found.Ok) return PageResult.From(found.Error!);
        _workout = found.Value;
        _back = WorkoutForm.Back(c.Query("return"));
        var result = await c.Run(update, new WorkoutChange(_workout.Id, form.Get("type"), form.Get("minutes"), form.Get("km") ?? "", form.Get("date"), form.Get("time"), form.Get("note")));
        return result.Ok ? PageResult.Redirect(_back, "hint.workout_saved") : PageResult.From(result.Error!);
    }

    public override void Define(PageBody page)
    {
        var id = _workout.Id.ToString("D");
        page.Title("workout.edit").Place("/training").AddDialog(new FormDialog<Workout>("workout.edit", "/training/" + id + "?return=" + Uri.EscapeDataString(_back), _back, _workout,
            w => [.. w.Unreadable ? [new El(Tag.P, new T(Readings.Unreadable))] : (IComponent[])[], .. WorkoutForm.Fields(Form, w.Type, w.Unreadable ? "" : w.Minutes.ToString(CultureInfo.InvariantCulture), UpdateWorkout.Km(w.Distance), _date, _time, w.Note), new MadeLine(w.CreatedAt, w.UpdatedAt)])
        {
            SubmitKey = "entry.save",
            FormId = "dialog-form",
            Start = [new PostButton($"/training/{id}/delete", "entry.delete") { Kind = ButtonKind.QuietDanger, Mini = false, IconName = Ic.Trash, Fields = [("return", _back)] }],
        });
    }
}
