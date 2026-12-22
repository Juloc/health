using Base.Service;
using Base.Ui;
using Health.Entries;

namespace Health.Workouts;

/// <summary>"Delete" of the edit dialog: the training goes to the bin at once (decision 484) and the person goes back with a toast and Undo. The service names the owner, so another person's training is 404 (DATA-03).</summary>
[Page("/training/{id:guid}/delete", Perms.Write, PostOnly = true, MaxBody = 4096)]
public sealed class DeleteWorkoutPage(DeleteWorkout delete) : Page
{
    public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;

    public override void Define(PageBody page) { }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var id = c.RouteGuid("id") ?? Guid.Empty;
        var result = await c.Run(delete, id);
        if (!result.Ok) return PageResult.From(result.Error!);
        var back = WorkoutForm.Back(form.Get("return"));
        return PageResult.Redirect(back, "hint.workout_deleted", null, new HintAction($"/training/{id:D}/restore?return={Uri.EscapeDataString(back)}", "common.undo", Post: true));
    }
}

/// <summary>"Undo" of that toast.</summary>
[Page("/training/{id:guid}/restore", Perms.Write, PostOnly = true, MaxBody = 4096)]
public sealed class RestoreWorkoutPage(RestoreWorkout restore) : Page
{
    public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;

    public override void Define(PageBody page) { }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var result = await c.Run(restore, c.RouteGuid("id") ?? Guid.Empty);
        return result.Ok ? PageResult.Redirect(WorkoutForm.Back(c.Query("return")), "hint.workout_restored") : PageResult.From(result.Error!);
    }
}
