using Base.Core;
using Base.Data;
using Base.Service;
using Base.Ui;
using Health.Entries;
using Health.Import;

namespace Health.Sources;

/// <summary>
/// "Import ansehen", one run: while the file is read a quiet card that follows by itself (without script it reloads), then what it would bring with the choice of the kinds and the actions "take" and "discard", and afterwards what became of
/// it. Another person's run is not found (<see cref="ReadImport"/> names the owner, DATA-03). The address holds the id of the run only.
/// </summary>
[Page("/quellen/import/{id:guid}", Perms.Write, MaxBody = 4096)]
[Budget(Calls = 2, Trips = 8)]      // the run with its preview (the items, what is there already, the person's weight)
public sealed class ImportPage(ReadImport read, TakeImport take, CancelImport cancel, TimeProvider? clock = null) : Page
{
    public const string FormId = "take", KindField = "kind";

    private const string UndoForm = "undo";

    private ImportView? _view;

    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(read, new ImportQuery(c.RouteGuid("id") ?? Guid.Empty));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _view = result.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var id = c.RouteGuid("id") ?? Guid.Empty;
        if (form.Get("do") == "discard")
        {
            var dropped = await c.Run(cancel, id);
            return dropped.Ok ? PageResult.Redirect("/quellen", "hint.import_discarded") : PageResult.From(dropped.Error!);
        }
        var kinds = form.GetAll(KindField).ToList();
        if (kinds.Count == 0)
        {
            // another person's run is "not found" before anything about the form is said
            var found = await c.Run(read, new ImportQuery(id));
            if (!found.Ok) return PageResult.From(found.Error!);
            var v = new Validator();
            v.Fail(KindField, Validator.Required);
            return PageResult.From(v.Error!);
        }
        var taken = await c.Run(take, new TakeRequest(id, kinds));
        return taken.Ok ? PageResult.Redirect("/quellen", "hint.import_taken", [("n", taken.Value.Values.Sum())]) : PageResult.From(taken.Error!);
    }

    public override void Define(PageBody page)
    {
        var view = _view!;
        page.Title("import.title").Back("/quellen");
        var here = "/quellen/import/" + view.Id.ToString("D");
        switch (view.State)
        {
            case ImportStates.Reading:
                page.Add(JobPanel.Region("import", here + "/reading", NotifyHost.Stream, ImportReading.Progress(view), here, "/quellen"));
                return;
            case ImportStates.Failed:
                page.Add(new JobPanel(ImportReading.Progress(view), here, "/quellen"));
                return;
            case ImportStates.Ready:
                var fresh = view.Kinds.Sum(k => k.New);
                if (view.LeftOut > 0) page.Add(Readings.UnreadableNote);
                page.Add(new ImportPreview(view, Form));
                page.Add(new ActionBar(null, null,
                [
                    .. fresh > 0 ? (IComponent[])[new Button("import.take", ButtonKind.Primary) { IconName = Ic.Check, FormId = FormId, Name = "do", Value = "take" }] : [],
                    new Button("import.discard", ButtonKind.QuietDanger) { IconName = Ic.Trash, FormId = FormId, Name = "do", Value = "discard" },
                ]) { Pill = true });
                return;
            case ImportStates.Taken:
                page.Add(new ImportTaken(view));
                if (view.TakenAt > (clock ?? TimeProvider.System).GetUtcNow() - Bin.Keep)
                {
                    page.Add(new Form(here + "/undo") { Id = UndoForm, Layout = "" });
                    page.Add(new ActionBar(null, null, new Button("apple.undo", ButtonKind.Primary) { IconName = Ic.Refresh, FormId = UndoForm }) { Pill = true });
                }
                return;
            default:
                page.Add(new Card(null, new El(Tag.P, new T("import." + view.State)), new LinkButton("/quellen", "sources.title", ButtonKind.Primary)));
                return;
        }
    }
}
