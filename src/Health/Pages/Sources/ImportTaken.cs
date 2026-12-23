using Base.Ui;
using Health.Import;

namespace Health.Sources;

/// <summary>A taken import: what it brought, kind by kind, and the span it covers.</summary>
internal sealed class ImportTaken(ImportView view) : IComponent
{
    public void Write(ref Html h)
    {
        var rows = new List<IComponent>(view.Kinds.Count);
        foreach (var kind in view.Kinds)
            rows.Add(new ListRow(SourceText.Tile(kind.Kind, null), new T(SourceText.NameKey(kind.Kind)), null, new Text(SourceText.Count(h, "apple.values", kind.New))));
        var body = new List<IComponent>();
        var total = SourceText.Count(h, "apple.values", view.Kinds.Sum(k => k.New));
        body.Add(new El(Tag.P, new Text(view is { From: { } from, To: { } to } ? total + " · " + SourceText.Period(h, from, to) : total)).Class("muted"));
        body.Add(new RowList(rows) { Variant = ListVariant.Rows });
        new Card("import.taken_title", [.. body]).Write(ref h);
    }
}
