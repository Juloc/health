using Base.Service;
using Base.Ui;
using Health.Entries;

namespace Health.Routines;

/// <summary>"Delete" of the edit dialog: the routine goes to the bin at once (decision 484) and the person lands on Heute with a toast and Undo. The service names the owner, so another person's routine is 404 (DATA-03).</summary>
[Page("/routines/{id:guid}/delete", Perms.Write, PostOnly = true, MaxBody = 4096)]
public sealed class DeleteRoutinePage(DeleteRoutine delete) : Page
{
    public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;

    public override void Define(PageBody page) { }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var id = c.RouteGuid("id") ?? Guid.Empty;
        var result = await c.Run(delete, id);
        return result.Ok
            ? PageResult.Redirect("/", "hint.routine_deleted", null, new HintAction($"/routines/{id:D}/restore", "common.undo", Post: true))
            : PageResult.From(result.Error!);
    }
}

/// <summary>"Undo" of that toast: the routine comes back with its ticks.</summary>
[Page("/routines/{id:guid}/restore", Perms.Write, PostOnly = true, MaxBody = 4096)]
public sealed class RestoreRoutinePage(RestoreRoutine restore) : Page
{
    public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;

    public override void Define(PageBody page) { }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var result = await c.Run(restore, c.RouteGuid("id") ?? Guid.Empty);
        return result.Ok ? PageResult.Redirect("/", "hint.routine_restored") : PageResult.From(result.Error!);
    }
}
