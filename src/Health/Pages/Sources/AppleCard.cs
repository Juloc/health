using Base.Data;
using Base.Ui;

namespace Health.Sources;

/// <summary>
/// The card "Apple Health": the file drop for the export, how to get the file, and the last imports. While a file is read or waits to be taken the drop is gone and the card leads to that run (one at a time).
/// </summary>
internal sealed class AppleCard(SourcesView view, bool canWrite) : IComponent
{
    public void Write(ref Html h)
    {
        var parts = new List<IComponent> { new El(Tag.P, new T("apple.text")) };
        var open = view.Imports.FirstOrDefault(i => i.State is "reading" or "ready");
        if (open is not null)
        {
            parts.Add(new El(Tag.P, new T("apple." + open.State)));
            if (canWrite) parts.Add(new El(Tag.P, new LinkButton("/quellen/import/" + open.Id.ToString("D"), "apple.look", ButtonKind.Primary)));
        }
        else if (canWrite)
        {
            if (view.Imports.Count > 0 && view.Imports[0].State == "failed") parts.Add(new El(Tag.P, new Failure(view.Imports[0].Error)));
            parts.Add(new FileDrop(UploadPage.Address, UploadPage.Field) { TitleKey = "apple.drop", HintKey = "apple.drop_hint", Accept = ".zip", SendOnChoose = true });
        }
        parts.Add(new FoldCard("apple.how", new TextSteps(new Step("apple.how1", "apple.how1_sub"), new Step("apple.how2", "apple.how2_sub"), new Step("apple.how3", "apple.how3_sub"))));
        var done = view.Imports.Where(i => i.State is "taken" or "undone").ToList();
        if (done.Count > 0)
        {
            var oldest = h.Context.Now - Bin.Keep;
            parts.Add(new RowList(done.Select(i => Row(i, canWrite && i.State == "taken" && i.TakenAt > oldest))) { Variant = ListVariant.Rows });
        }
        new Card("apple.title", [.. parts]).Write(ref h);
    }

    private static ListRow Row(ImportLine line, bool undo) =>
        new(new Avatar { IconName = "upload", Square = true }, new Title(line.StartedAt), new Sub(line),
            undo ? [new PostButton($"/quellen/import/{line.Id:D}/undo", "apple.undo")] : []);

    private sealed class Failure(string? code) : IComponent
    {
        public void Write(ref Html h) => SourceText.Failure(ref h, code);
    }

    private sealed class Step(string key, string sub) : IComponent
    {
        public void Write(ref Html h)
        {
            h.Open(Tag.Strong); h.T(key); h.Close(Tag.Strong);
            h.Text(" · ");
            h.T(sub);
        }
    }

    private sealed class Title(DateTimeOffset at) : IComponent
    {
        public void Write(ref Html h)
        {
            h.T("apple.import_of");
            h.Text(" ");
            h.ShortDate(at);
        }
    }

    private sealed class Sub(ImportLine line) : IComponent
    {
        public void Write(ref Html h)
        {
            if (line.State == "undone") { h.T("apple.undone"); return; }
            h.Text(SourceText.Count(h, "apple.values", line.Count));
            if (line is { From: { } from, To: { } to }) { h.Text(" · "); h.Text(SourceText.Period(h, from, to)); }
        }
    }
}
