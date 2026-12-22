using Base.Service;
using Base.Ui;
using Health.Entries;

namespace Health.Medicines;

/// <summary>"Delete" of the edit dialog: the medicine goes to the bin at once (decision 484) and the person lands on the page with a toast and Undo. The service names the owner, so another person's medicine is 404 (DATA-03).</summary>
[Page("/medikamente/{id:guid}/delete", Perms.Write, PostOnly = true, MaxBody = 4096)]
public sealed class DeleteMedicinePage(DeleteMedication delete) : Page
{
    public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;

    public override void Define(PageBody page) { }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var id = c.RouteGuid("id") ?? Guid.Empty;
        var result = await c.Run(delete, id);
        return result.Ok
            ? PageResult.Redirect("/medikamente", "hint.medicine_deleted", null, new HintAction($"/medikamente/{id:D}/restore", "common.undo", Post: true))
            : PageResult.From(result.Error!);
    }
}

/// <summary>"Undo" of that toast: the medicine comes back with its intakes.</summary>
[Page("/medikamente/{id:guid}/restore", Perms.Write, PostOnly = true, MaxBody = 4096)]
public sealed class RestoreMedicinePage(RestoreMedication restore) : Page
{
    public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;

    public override void Define(PageBody page) { }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var result = await c.Run(restore, c.RouteGuid("id") ?? Guid.Empty);
        return result.Ok ? PageResult.Redirect("/medikamente", "hint.medicine_restored") : PageResult.From(result.Error!);
    }
}
