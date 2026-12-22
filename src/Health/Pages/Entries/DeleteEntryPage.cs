using Base.Service;
using Base.Ui;

namespace Health.Entries;

/// <summary>
/// "Delete" of the edit dialog: a post that moves the entry to the bin at once (decision 484) and leads back to <c>return</c> (a local address) with the toast "Entry deleted" and Undo. No question: the bin keeps it for 30 days. The service names the owner,
/// so another person's entry is 404 (DATA-03). The old address of the question answers nothing now (it is a post only).
/// </summary>
[Page("/entries/{id:guid}/delete", Perms.Write, PostOnly = true, MaxBody = 4096)]
public sealed class DeleteEntryPage(DeleteEntry delete) : Page
{
    public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;

    public override void Define(PageBody page) { }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var id = c.RouteGuid("id") ?? Guid.Empty;
        var result = await c.Run(delete, id);
        if (!result.Ok) return PageResult.From(result.Error!);
        var back = RequestChecks.LocalOrNull(form.Get("return")) is { Length: <= 300 } ok ? ok : "/";
        return PageResult.Redirect(back, "hint.entry_deleted", null, new HintAction($"/entries/{id:D}/restore?return={Uri.EscapeDataString(back)}", "common.undo", Post: true));
    }
}
