using Base.Service;
using Base.Ui;
using Health.Entries;

namespace Health.Workouts;

/// <summary>"New training" as a form dialog (DIALOG-01): type, minutes, distance, day and time (now, in the person's time zone, to begin with) and a note. A wrong input shows the form again with every wrong field named (FORM-02).</summary>
[Page("/training/new", Perms.Write)]
public sealed class NewWorkoutPage(AddWorkout add, Zones zones, TimeProvider? clock = null) : Page
{
    private string _date = "", _time = "", _back = "/training";

    public override ValueTask Load(PageContext c)
    {
        _back = WorkoutForm.Back(c.Query("return"));
        (_date, _time) = EntryInput.Local((clock ?? TimeProvider.System).GetUtcNow(), zones.For(c.Caller).Id);
        return ValueTask.CompletedTask;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        await Load(c);
        var result = await c.Run(add, new WorkoutInput(form.Get("type") ?? "", form.Get("minutes") ?? "", form.Get("km"), form.Get("date"), form.Get("time"), form.Get("note")));
        return result.Ok ? PageResult.Redirect(_back, "hint.workout_saved") : PageResult.From(result.Error!);
    }

    public override void Define(PageBody page)
    {
        page.Title("workout.new").Place("/training").AddDialog(new FormDialog<string>("workout.new", "/training/new?return=" + Uri.EscapeDataString(_back), _back, WorkoutTypes.All[0].Key,
            type => WorkoutForm.Fields(Form, type, "", "", _date, _time, ""))
        {
            SubmitKey = "entry.save",
            FormId = "dialog-form",
        });
    }
}
