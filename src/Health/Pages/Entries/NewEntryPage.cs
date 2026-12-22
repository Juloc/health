using Base.Service;
using Base.Ui;

namespace Health.Entries;

/// <summary>
/// "New value" as a form dialog (DIALOG-01): the kind, the value (the cursor starts there), the lower value while blood pressure is chosen, the day and the time (now, in the person's time zone, to begin with) and a note. A wrong input shows the form again with every wrong field named (FORM-02); a good one saves and leads to Heute (or to the list the person came from) with a
/// hint. The kind may be preset by <c>?kind=weight</c>; no value is ever part of an address.
/// </summary>
[Page("/entries/new", Perms.Write)]
public sealed class NewEntryPage(AddEntry add, Zones zones, TimeProvider? clock = null) : Page
{
    private string _kind = Kinds.Weight, _date = "", _time = "", _zone = "UTC", _back = "/";

    public override ValueTask Load(PageContext c)
    {
        _back = RequestChecks.LocalOrNull(c.Query("return")) is { Length: <= 300 } ok ? ok : "/";
        if (Kinds.Find(c.Query("kind")) is { } kind) _kind = kind.Key;
        var zone = zones.For(c.Caller);
        _zone = zone.Id;
        var now = TimeZoneInfo.ConvertTime((clock ?? TimeProvider.System).GetUtcNow(), zone);         // the clock of the host (CODE-05)
        _date = now.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        _time = now.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture);
        return ValueTask.CompletedTask;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        await Load(c);
        if (Kinds.Find(form.Get("kind")) is { } kind) _kind = kind.Key;
        var result = await c.Run(add, new EntryInput(_kind, form.Get("value"), form.Get("value2"), form.Get("date"), form.Get("time"), form.Get("note")));
        return result.Ok ? PageResult.Redirect(_back, "hint.saved") : PageResult.From(result.Error!);
    }

    public override void Define(PageBody page)
    {
        page.Title("entry.new").AddDialog(new FormDialog<string>("entry.new", "/entries/new" + (_back == "/" ? "" : "?return=" + Uri.EscapeDataString(_back)), _back, _kind,
            kind => EntryForm.Fields(Form, null, kind, _date, _time))
        {
            SubmitKey = "entry.save",
            FormId = "dialog-form",
        });
    }
}
