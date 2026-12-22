using System.Globalization;
using Base.Ui;

namespace Health.Routines;

/// <summary>
/// The card "Routinen" of Heute: a row for each routine that is due today, with the round tick (44 px to press) that posts the state it asks for, the name as a link (struck through when done) and the days or the week's count under it. A tick swaps the card
/// in place and a second press takes it back; without script the page loads again. With no routine at all one quiet line and the link that adds the first.
/// </summary>
internal static class RoutineCard
{
    public const string Part = "routines";

    public static IComponent Of(IReadOnlyList<RoutineToday> routines, DateOnly today, bool canWrite)
    {
        if (routines.Count == 0)
            return new Card("routine.title", canWrite
                ? [new El(Tag.P, new T("routine.none")).Class("muted"), new LinkButton("/routines/new", "routine.add", ButtonKind.Quiet) { IconName = Ic.Plus, Dialog = true }]
                : [new El(Tag.P, new T("routine.none")).Class("muted")]);
        var due = routines.Where(r => r.DueToday).ToList();
        IComponent body = due.Count == 0
            ? new El(Tag.P, new T("routine.nothing_due")).Class("muted")
            : new El(Tag.Div, [.. due.Select(r => Row(r, today, canWrite))]).Class("stack");
        return new Card("routine.title", body) { Action = new LinkButton("/routines", "routine.all", ButtonKind.Quiet) };
    }

    private static IComponent Row(RoutineToday r, DateOnly today, bool canWrite)
    {
        var href = "/routines/" + r.Id.ToString("D");
        return canWrite ? new Ticked(r, href, today) : new El(Tag.A, new Text(r.Name)).Set(Attr.Href, href);
    }

    private sealed class Ticked(RoutineToday r, string href, DateOnly today) : IComponent
    {
        public void Write(ref Html h) =>
            new TickCell(r.Name, href, href + "/tick", "routine.tick")
            {
                Done = r.DoneToday,
                DoneAction = href + "/untick",
                DoneLabelKey = "routine.untick",
                Fields = [("day", today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture))],
                Meta = [new TickPart(RoutineText.Plain(h, r.Days, r.PerWeek, done: r.DoneThisWeek))],
                AnchorId = "routine-" + r.Id.ToString("D"),
                SwapParts = [Part],
            }.Write(ref h);
    }
}
