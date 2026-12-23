using Base.Service;
using Base.Ui;
using Health.Entries;
using Health.Import;

namespace Health.Sources;

/// <summary>"Zurücknehmen" of a taken import: a post with the form token; the service names the owner and the 30 days (DATA-03). The toast says how many values went.</summary>
[Page("/quellen/import/{id:guid}/undo", Perms.Write, PostOnly = true, MaxBody = 4096)]
public sealed class UndoImportPage(UndoImport undo) : Page
{
    public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;

    public override void Define(PageBody page) { }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var result = await c.Run(undo, c.RouteGuid("id") ?? Guid.Empty);
        return result.Ok ? PageResult.Redirect("/quellen", "hint.import_undone", [("n", result.Value)]) : PageResult.From(result.Error!);
    }
}
