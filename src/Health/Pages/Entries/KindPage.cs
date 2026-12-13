using Base.Core;
using Base.Ui;

namespace Health.Entries;

/// <summary>
/// The entries of one kind (Verlauf points here for the weight): newest first, one page by cursor, the value and when and where it came from, the note, and a way to delete a row (a question first). The person's own rows only
/// (<see cref="ReadKindEntries"/> names the owner, DATA-03). A kind that is not in the catalogue is 404. The title is the name of the kind, never a value.
/// </summary>
[Page("/kind/{kind}", Perms.Read)]
public sealed class KindPage(ReadKindEntries read) : Page
{
    private Kind? _kind;
    private Page<EntryRow> _entries = new([], null);
    private bool _canWrite;
    private string _here = "/";

    public override async ValueTask Load(PageContext c)
    {
        _canWrite = c.Allows(Perms.Write);
        _here = c.Here;
        _kind = Kinds.Find(c.Route("kind"));
        if (_kind is null) { c.Fail(Error.NotFound()); return; }
        var result = await c.Run(read, new KindQuery(_kind.Key, c.Query("after")));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _entries = result.Value;
    }

    private IComponent Row(EntryRow e)
    {
        IComponent sub = e.Note.Length == 0 ? new T(Readings.SourceKey(e.Source)) : new El(Tag.Span, new T(Readings.SourceKey(e.Source)), new Text(" · " + e.Note));
        IComponent[] end = _canWrite
            ? [new Readings.Value(_kind!, e), new LinkButton($"/entries/{e.Id}/delete?next={Uri.EscapeDataString(_here)}", "entry.delete", ButtonKind.QuietDanger) { IconName = Ic.Trash, IconOnly = true, Dialog = true }]
            : [new Readings.Value(_kind!, e)];
        return new ListRow(new Lead(_kind!.Icon), new Moment(e.At), sub, end);
    }

    public override void Define(PageBody page)
    {
        var kind = _kind!;
        page.Title(kind.NameKey).Sub("kind.title.sub").Back("/").Layout("narrow stack");
        if (_entries.Items.Count == 0)
        {
            page.Add(new Card(null, new EmptyState(Ic.Activity, "kind.empty", "kind.empty_text", _canWrite ? "/entries/new?kind=" + kind.Key : null, "kind.add") { Dialog = true }));
            return;
        }
        page.Add(new Card(null, new RowList(_entries.Items.Select(Row))) { Flush = true });
        page.Add(new Pager(_entries.Next is { } next ? "?after=" + Uri.EscapeDataString(next) : null));
        if (_canWrite) page.Add(new ActionBar(null, null, new LinkButton("/entries/new?kind=" + kind.Key + "&return=" + Uri.EscapeDataString("/kind/" + kind.Key), "entry.add", ButtonKind.Primary) { IconName = Ic.Plus, Dialog = true }) { Pill = true });
    }
}
