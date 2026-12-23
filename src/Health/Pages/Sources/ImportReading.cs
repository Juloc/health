using Base.Core;
using Base.Service;
using Base.Ui;
using Health.Entries;
using Health.Import;

namespace Health.Sources;

/// <summary>The part the page of a run asks while the file is read: the same panel, with the state of now. Another person's run is not found (DATA-03).</summary>
[Part("/quellen/import/{id:guid}/reading", Perms.Read)]
public sealed class ImportReading(ReadImport read) : Part
{
    private ImportView? _view;

    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(read, new ImportQuery(c.RouteGuid("id") ?? Guid.Empty));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _view = result.Value;
    }

    public override IComponent Define()
    {
        var here = "/quellen/import/" + (_view?.Id ?? Guid.Empty).ToString("D");
        return new JobPanel(_view is null ? null : Progress(_view), here, "/quellen");
    }

    internal static JobProgress Progress(ImportView view) => view.State switch
    {
        ImportStates.Reading => new("running", "reading", 0, 0, null),
        ImportStates.Failed => new("failed", null, 0, 0, view.Error),
        ImportStates.Cancelled => new("gone", null, 0, 0, null),
        _ => new("done", null, 0, 0, null),
    };
}
