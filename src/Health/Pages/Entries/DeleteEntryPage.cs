using Base.Service;
using Base.Ui;

namespace Health.Entries;

/// <summary>
/// The question before an entry is deleted, as a small dialog page, and the delete itself (a post). The entry is read first, so another person's entry, and one that is gone, are 404 before anything is shown (DATA-03); the delete names the owner again.
/// <c>next</c> is the page the person came from (a local address). A plain question instead of an undo toast: the table has no bin.
/// </summary>
[Page("/entries/{id:guid}/delete", Perms.Write, MaxBody = 4096)]
public sealed class DeleteEntryPage(ReadEntry read, DeleteEntry delete) : Page
{
    private EntryRow _entry = new(Guid.Empty, "", default, default, 0, null, "", "");
    private string _next = "/";

    public override async ValueTask Load(PageContext c)
    {
        _next = RequestChecks.LocalOrNull(c.Query("next")) is { Length: <= 300 } ok ? ok : "/";
        var result = await c.Run(read, c.RouteGuid("id") ?? Guid.Empty);
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _entry = result.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var result = await c.Run(delete, c.RouteGuid("id") ?? Guid.Empty);
        if (!result.Ok) return PageResult.From(result.Error!);
        return PageResult.Redirect(RequestChecks.LocalOrNull(form.Get("next")) is { Length: <= 300 } ok ? ok : "/", "hint.entry_deleted");
    }

    public override void Define(PageBody page)
    {
        var kind = Kinds.Find(_entry.Kind);
        IComponent what = kind is null ? new Moment(_entry.At) : new El(Tag.Strong, new T(kind.NameKey), new Text(" "), new Moment(_entry.At));
        page.Title("entry.delete_title").AddDialog(new ConfirmDialog("entry.delete_title", [new Muted(what), new Muted("entry.delete_text")], "entry.delete",
            $"/entries/{_entry.Id}/delete", _next) { Fields = [new HiddenField("next", _next)] });
    }
}
