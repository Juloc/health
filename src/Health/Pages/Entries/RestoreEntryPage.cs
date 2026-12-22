using Base.Service;
using Base.Ui;

namespace Health.Entries;

/// <summary>"Undo" of the toast after a delete: the entry comes back from the bin (a post with the form token; the service names the owner and the 30 days, DATA-03) and the person goes back to <c>return</c> (a local address).</summary>
[Page("/entries/{id:guid}/restore", Perms.Write, PostOnly = true, MaxBody = 4096)]
public sealed class RestoreEntryPage(RestoreEntry restore) : Page
{
    public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;

    public override void Define(PageBody page) { }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var result = await c.Run(restore, c.RouteGuid("id") ?? Guid.Empty);
        if (!result.Ok) return PageResult.From(result.Error!);
        return PageResult.Redirect(RequestChecks.LocalOrNull(c.Query("return")) is { Length: <= 300 } ok ? ok : "/", "hint.entry_restored");
    }
}
