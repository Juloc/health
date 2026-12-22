using Base.Core;
using Base.Service;
using Base.Ui;
using Health.Entries;

namespace Health.Goals;

/// <summary>The question before a goal goes (there is no bin for it, decision 485), and the post that removes it. The service names the owner (DATA-03).</summary>
[Page("/kind/{kind}/goal/remove", Perms.Write, MaxBody = 4096)]
public sealed class RemoveGoalPage(RemoveGoal remove) : Page
{
    private Kind? _kind;

    public override ValueTask Load(PageContext c)
    {
        _kind = Kinds.Find(c.Route("kind"));
        if (_kind is null) c.Fail(Error.NotFound());
        return ValueTask.CompletedTask;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        await Load(c);
        if (_kind is null) return PageResult.From(Error.NotFound());
        var result = await c.Run(remove, new GoalKind(_kind.Key));
        return result.Ok ? PageResult.Redirect("/kind/" + _kind.Key, "hint.goal_removed") : PageResult.From(result.Error!);
    }

    public override void Define(PageBody page)
    {
        var back = "/kind/" + _kind!.Key;
        page.Title("goal.remove").AddDialog(new Confirm("goal.remove", "goal.remove.question", null, null, "goal.remove", back + "/goal/remove", back));
    }
}
