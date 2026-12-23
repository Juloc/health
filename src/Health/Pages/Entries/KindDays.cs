using System.Globalization;
using Base.Core;
using Base.Ui;

namespace Health.Entries;

/// <summary>The entries of one kind by day (<see cref="DayList{TRow}"/>), for the page of the kind and for the part that brings the earlier days, so both write them alike. A whole row opens the entry.</summary>
internal static class KindDays
{
    private static string Query(string span, string after) => "?span=" + span + "&after=" + Uri.EscapeDataString(after);

    /// <summary>
    /// The list of one page of entries. <paramref name="span"/> is the span of the chart above it, kept in the addresses; <paramref name="older"/> says the page is one behind the newest (a link leads back); <paramref name="fragment"/> writes only the days, for the part.
    /// </summary>
    public static DayList<EntryRow> List(Kind kind, Page<EntryRow> page, DateOnly today, bool canWrite, string span, bool older = false, bool fragment = false)
    {
        var back = "?return=" + Uri.EscapeDataString("/kind/" + kind.Key);
        return new DayList<EntryRow>(page.Items, static e => e.Day, "kind.entries", (ref Html h, EntryRow e) =>
        {
            if (e.Unreadable) { h.T(Readings.Unreadable); return; }
            Readings.Number(ref h, kind, e.Value, e.Value2);
            Readings.Unit(ref h, kind);
        })
        {
            Lead = static (ref Html h, EntryRow e) => h.Clock(e.At),
            Sub = static (ref Html h, EntryRow e) =>
            {
                Readings.Source(ref h, e.Source, e.SourceName);
                if (e.Note.Length > 0) { h.Text(" · "); h.Text(e.Note); }
            },
            Link = canWrite ? (ref Html h, EntryRow e) =>
            {
                h.Use("c/DialogHost.js");
                h.SetUrl(Attr.Href, "/entries/", e.Id, back);
                h.Flag(Attr.DataDialog);
            } : null,
            Today = today,
            Earlier = page.Next is { } next ? new DayMore("/kind/" + kind.Key + Query(span, next), "/parts/entries/" + kind.Key + Query(span, next)) : null,
            Later = older ? new DayMore("/kind/" + kind.Key + "?span=" + span) : null,
            Fragment = fragment,
        };
    }
}

/// <summary>The earlier days of a kind, added in place by the list's script when its end comes near. The person's own rows only (<see cref="ListEntries"/> names the owner, DATA-03).</summary>
[Part("/parts/entries/{kind}", Perms.Read)]
public sealed class KindDaysPart(ListEntries read, Base.Service.Zones zones, TimeProvider? clock = null) : Part
{
    private Kind? _kind;
    private Page<EntryRow> _entries = new([], null);
    private DateOnly _today;
    private bool _canWrite;
    private string _span = "30d";

    public override async ValueTask Load(PageContext c)
    {
        _kind = Kinds.Find(c.Route("kind"));
        if (_kind is null) { c.Fail(Error.NotFound()); return; }
        _canWrite = c.Allows(Perms.Write);
        _span = BackSpans.Name(BackSpans.FromQuery(c.Query("span"), BackSpan.Month, ReadTrend.Offered));
        _today = Days.Today(zones.For(c.Caller), clock);
        var result = await c.Run(read, new EntryQuery(_kind.Key, After: c.Query("after")));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _entries = result.Value;
    }

    public override IComponent Define() => KindDays.List(_kind ?? Kinds.All[0], _entries, _today, _canWrite, _span, fragment: true);
}
