using Base.Core;
using Base.Service;
using Base.Ui;

namespace Health.Entries;

/// <summary>
/// "Change value" as a form dialog on the entry's own address: the kind as a line (a kind never changes), the value, the day, the time and the note, with Delete set apart at the bottom left (it goes to the bin at once and the toast has Undo).
/// The entry is read first, so another person's entry, one in the bin and one that is gone are 404 before anything is shown (DATA-03); the change names the owner again. <c>return</c> is the page the person came from (a local address).
/// </summary>
[Page("/entries/{id:guid}", Perms.Write)]
public sealed class EditEntryPage(ReadEntry read, UpdateEntry update, Zones zones) : Page
{
    private EntryRow _entry = new(Guid.Empty, Kinds.Weight, default, default, 0, null, "", "", default, default, null, null);
    private string _date = "", _time = "", _back = "/";

    public override async ValueTask Load(PageContext c)
    {
        _back = RequestChecks.LocalOrNull(c.Query("return")) is { Length: <= 300 } ok ? ok : "/";
        var result = await c.Run(read, c.RouteGuid("id") ?? Guid.Empty);
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _entry = result.Value;
        (_date, _time) = EntryInput.Local(_entry.At, zones.For(c.Caller).Id);
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var found = await c.Run(read, c.RouteGuid("id") ?? Guid.Empty);
        if (!found.Ok) return PageResult.From(found.Error!);
        _entry = found.Value;
        _back = RequestChecks.LocalOrNull(c.Query("return")) is { Length: <= 300 } ok ? ok : "/";
        var result = await c.Run(update, new EntryChange(_entry.Id, form.Get("value"), form.Get("value2"), form.Get("date"), form.Get("time"), form.Get("note")));
        return result.Ok ? PageResult.Redirect(_back, "hint.saved") : PageResult.From(result.Error!);
    }

    public override void Define(PageBody page)
    {
        var kind = Kinds.Find(_entry.Kind) ?? Kinds.All[0];
        var here = "/entries/" + _entry.Id.ToString("D") + (_back == "/" ? "" : "?return=" + Uri.EscapeDataString(_back));
        page.Title("entry.edit").AddDialog(new FormDialog<Kind>("entry.edit", here, _back, kind, k => [new El(Tag.Strong, new T(k.NameKey)), new El(Tag.P, new Readings.From(_entry.Source, _entry.SourceName)), .. _entry.Unreadable ? [new El(Tag.P, new T(Readings.Unreadable))] : (IComponent[])[], .. EntryForm.Fields(Form, k, k.Key, _date, _time, _entry.Unreadable ? "" : Readings.Plain(_entry.Value), _entry.Value2 is { } s ? Readings.Plain(s) : "", _entry.Note), new MadeLine(_entry.CreatedAt, _entry.UpdatedAt)])
        {
            SubmitKey = "entry.save",
            FormId = "dialog-form",
            Start = [new PostButton($"/entries/{_entry.Id:D}/delete", "entry.delete") { Kind = ButtonKind.QuietDanger, Mini = false, IconName = Ic.Trash, Fields = [("return", _back)] }],
        });
    }
}
