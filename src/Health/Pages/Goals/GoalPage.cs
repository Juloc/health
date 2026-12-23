using Base.Core;
using Base.Service;
using Base.Ui;
using Health.Entries;

namespace Health.Goals;

/// <summary>
/// The dialog "Goal" of a kind: which way, the number (two for blood pressure), and Remove when there is a goal. A wrong input shows the form again with every wrong field named (FORM-02). No value is ever part of an address. The person's own goal only
/// (<see cref="ListGoals"/> and <see cref="SetGoal"/> name the owner, DATA-03).
/// </summary>
[Page("/kind/{kind}/goal", Perms.Write)]
public sealed class GoalPage(ListGoals goals, SetGoal set) : Page
{
    private Kind? _kind;
    private GoalToday? _goal;

    public override async ValueTask Load(PageContext c)
    {
        _kind = Kinds.Find(c.Route("kind"));
        if (_kind is null) { c.Fail(Error.NotFound()); return; }
        var result = await c.Run(goals, default);
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _goal = result.Value.FirstOrDefault(g => g.Kind == _kind.Key);
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        await Load(c);
        if (_kind is null) return PageResult.From(Error.NotFound());
        var result = await c.Run(set, new GoalInput(_kind.Key, form.Get("direction") ?? "", form.Get("target") ?? "", form.Get("target2")));
        return result.Ok ? PageResult.Redirect("/kind/" + _kind.Key, "hint.goal_saved") : PageResult.From(result.Error!);
    }

    public override void Define(PageBody page)
    {
        var kind = _kind!;
        var back = "/kind/" + kind.Key;
        page.Title("goal.title").AddDialog(new FormDialog<Kind>("goal.title", back + "/goal", back, kind, Fields)
        {
            SubmitKey = "entry.save",
            FormId = "dialog-form",
            Start = _goal is null ? [] : [new LinkButton(back + "/goal/remove", "goal.remove", ButtonKind.QuietDanger) { IconName = Ic.Trash }],
        });
    }

    private IEnumerable<IComponent> Fields(Kind kind)
    {
        yield return new El(Tag.Strong, new T(kind.NameKey));
        if (_goal is { Unreadable: true }) yield return new El(Tag.P, new T(Readings.Unreadable));
        yield return new FormSegmented("direction", "goal.field.direction", Form, [.. Directions.All.Select(d => new Choice(d, "goal.direction." + d))],
            _goal?.Direction ?? (kind.PerDay ? Directions.AtLeast : Directions.Around));
        var target = new FormControl("target", kind.HasTwo ? "entry.field.value_upper" : "goal.field.target", Form, maxLength: 12, start: _goal is { Unreadable: false } g ? Readings.Plain(g.Target) : "").Required().Autofocus().Hints("off", "decimal");
        yield return target;
        if (kind.AsClock) yield return new QuietLine(Ic.Info, new T("entry.hint.sleep"));
        if (kind.PerDay) yield return new QuietLine(Ic.Info, new T("goal.hint.day"));
        if (kind.HasTwo) yield return new FormControl("target2", "entry.field.value2", Form, maxLength: 12, start: _goal?.Target2 is { } second ? Readings.Plain(second) : "").Required().Hints("off", "numeric");
    }
}
