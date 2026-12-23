using Base.Core;
using Base.Service;
using Base.Ui;
using Health.Entries;

namespace Health.Workouts;

/// <summary>The dialog of the weekly goal of training, with Remove when there is one. The person's own goal only.</summary>
[Page("/training/goal", Perms.Write)]
public sealed class WorkoutGoalPage(ListWorkouts list, SetWorkoutGoal set) : Page
{
    private int? _goal;
    private bool _unreadable;

    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(list, new WorkoutQuery(Limit: 1));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _goal = result.Value.GoalMinutes;
        _unreadable = result.Value.GoalUnreadable;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        await Load(c);
        var result = await c.Run(set, new WorkoutGoalInput(form.Get("minutes") ?? ""));
        return result.Ok ? PageResult.Redirect("/training", "hint.goal_saved") : PageResult.From(result.Error!);
    }

    public override void Define(PageBody page)
    {
        page.Title("goal.title").Place("/training").AddDialog(new FormDialog<int?>("goal.title", "/training/goal", "/training", _goal,
            goal =>
            [
                new FormControl("minutes", "workout.field.goal", Form, maxLength: 5, start: goal?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "").Required().Autofocus().Hints("off", "numeric"),
                new QuietLine(Ic.Info, new T("workout.goal.hint")),
                .. _unreadable ? [new El(Tag.P, new T(Readings.Unreadable))] : (IComponent[])[],
            ])
        {
            SubmitKey = "entry.save",
            FormId = "dialog-form",
            Start = _goal is null && !_unreadable ? [] : [new LinkButton("/training/goal/remove", "goal.remove", ButtonKind.QuietDanger) { IconName = Ic.Trash }],
        });
    }
}

/// <summary>The question before the goal goes (there is no bin for it), and the post that removes it.</summary>
[Page("/training/goal/remove", Perms.Write, MaxBody = 4096)]
public sealed class RemoveWorkoutGoalPage(RemoveWorkoutGoal remove) : Page
{
    public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var result = await c.Run(remove, default);
        return result.Ok ? PageResult.Redirect("/training", "hint.goal_removed") : PageResult.From(result.Error!);
    }

    public override void Define(PageBody page) =>
        page.Title("goal.remove").Place("/training").AddDialog(new Confirm("goal.remove", "workout.goal.remove_question", null, null, "goal.remove", "/training/goal/remove", "/training"));
}
