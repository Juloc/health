using Base.Service;
using Base.Ui;
using Health.Entries;

namespace Health.Sources;

/// <summary>
/// "Quellen", where the values come from: the eight kinds as tiles, the cards of the ways in (Apple Health; Google Health only when the app names that provider) and the values that came in last. The person's own rows only
/// (<see cref="ReadToday"/> and <see cref="ReadSourcePage"/> name the owner, DATA-03). No value and no name of a device or file is part of the address or the title.
/// </summary>
[Page("/quellen", Perms.Read)]
[Budget(Calls = 2, Trips = 7)]      // today's values (two trips), the lists (three) and the Google connection (one), behind the session with the shell
public sealed class SourcesPage(ReadToday today, ReadSourcePage sources) : Page
{
    private IReadOnlyList<KindToday> _values = [];
    private SourcesView _view = new([], [], []);
    private bool _canWrite;
    private string? _problem;

    public override async ValueTask Load(PageContext c)
    {
        _canWrite = c.Allows(Perms.Write);
        var values = await c.Run(today, default);
        if (!values.Ok) { c.Fail(values.Error!); return; }
        _values = values.Value.Values;
        var view = await c.Run(sources, default);
        if (!view.Ok) { c.Fail(view.Error!); return; }
        _view = view.Value;
        _problem = Problem(c);
    }

    // a connect that did not work: the code of the finishing step, or the base's word after the way back from Google; only codes of this shape are looked up in the texts
    private static string? Problem(PageContext c) =>
        c.Query("google_error") is { Length: > 0 and <= 60 } code && (code.StartsWith("google.", StringComparison.Ordinal) || code.StartsWith("outside.", StringComparison.Ordinal)) && code.All(x => char.IsAsciiLetterLower(x) || x is '.' or '_') ? code
        : c.Query("outside") == GoogleState.Provider && c.Query("result") is ("denied" or "failed" or "noclient") and var result ? "google." + result : null;

    public override void Define(PageBody page)
    {
        page.Title("sources.title").Back("/settings");
        if (_values.Any(v => v.LeftOut > 0) || _view.Recent.Any(a => a.Unreadable) || _view.Trainings.Any(w => w.Unreadable)) page.Add(Readings.UnreadableNote);
        page.Add(new SourceTiles(_values, _view.Trainings));
        var apple = new AppleCard(_view, _canWrite);
        page.Add(_view.Google is { } google ? new PanelRow((1, new GoogleCard(google, _canWrite, _problem)), (1, apple)) : new PanelRow((1, apple)));
        if (_view.Recent.Count > 0) page.Add(new Card("sources.recent", Recent()) { Flush = true });
    }

    private Table<Arrived> Recent() => new(_view.Recent,
    [
        new("sources.col_value", static (ref Html h, Arrived a) => h.T(SourceText.NameKey(a.Kind))),
        new("sources.col_number", static (ref Html h, Arrived a) =>
        {
            if (a.Unreadable) h.T(Readings.Unreadable); else h.Text(SourceText.Value(h, a.Kind, a.Value, a.Value2));
        }) { End = true },
        new("sources.col_source", static (ref Html h, Arrived a) => SourceText.Source(a.Source).Write(ref h)),
        new("sources.col_device", static (ref Html h, Arrived a) => h.Text(a.Device ?? "–")) { PhoneHide = true },
        new("sources.col_when", static (ref Html h, Arrived a) => h.Stamp(a.At)),
    ], "sources.empty");
}
