using Base.Service;
using Base.Ui;

namespace Health.Entries;

/// <summary>
/// "New entry" as a dialog page (DIALOG-01): the kind, the value, the lower value (blood pressure only), the day and the time (now, in the person's time zone, to begin with) and a note. A wrong input shows the form again with every wrong field named
/// (FORM-02); a good one saves and leads to Heute (or to the list the person came from) with a hint. The kind may be preset by <c>?kind=weight</c>; no value is ever part of an address.
/// </summary>
[Page("/entries/new", Perms.Write)]
public sealed class NewEntryPage(CreateEntry create, Zones zones) : Page
{
    private string _kind = Kinds.Weight, _date = "", _time = "", _zone = "UTC", _back = "/";

    public override ValueTask Load(PageContext c)
    {
        _back = RequestChecks.LocalOrNull(c.Query("return")) is { Length: <= 300 } ok ? ok : "/";
        if (Kinds.Find(c.Query("kind")) is { } kind) _kind = kind.Key;
        var zone = zones.For(c.Caller);
        _zone = zone.Id;
        var now = TimeZoneInfo.ConvertTime((c.Request.HttpContext.RequestServices.GetService(typeof(TimeProvider)) as TimeProvider ?? TimeProvider.System).GetUtcNow(), zone)         // the clock of the host (CODE-05);
        _date = now.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        _time = now.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture);
        return ValueTask.CompletedTask;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        await Load(c);
        var result = await c.Run(create, new EntryInput(form.Get("kind"), form.Get("value"), form.Get("value2"), form.Get("date"), form.Get("time"), form.Get("note"), _zone));
        return result.Ok ? PageResult.Redirect(_back, "hint.saved") : PageResult.From(result.Error!);
    }

    public override void Define(PageBody page)
    {
        const string id = "dialog-form";
        var kinds = Kinds.All.Select(k => new Choice(k.Key, k.NameKey)).ToArray();
        page.Title("entry.new").AddDialog(new DialogCard("entry.new", _back,
            [new Form("/entries/new" + (_back == "/" ? "" : "?return=" + Uri.EscapeDataString(_back)),
                new FormSelect("kind", "entry.field.kind", Form, kinds, _kind),
                new FormControl("value", "entry.field.value", Form, maxLength: 12).Required().Hints("off", "decimal").Hint("entry.field.value_hint"),
                new FormControl("value2", "entry.field.value2", Form, maxLength: 12).Hints("off", "numeric").Hint("entry.field.value2_hint"),
                new FormControl("date", "entry.field.date", Form, ControlKind.Date, start: _date).Required(),
                new FormControl("time", "entry.field.time", Form, ControlKind.Time, start: _time).Required(),
                new FormControl("note", "entry.field.note", Form, ControlKind.Multiline, maxLength: EntryInput.NoteMax).Hint("entry.field.note_hint")) { Id = id }],
            [],
            [new LinkButton(_back, "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, new Button("entry.save", ButtonKind.Primary) { FormId = id, IconName = Ic.Check }]));
    }
}
