using System.Globalization;
using Base.Ui;

namespace Health.Medicines;

/// <summary>
/// The card "Medikamente" of Heute: one row for each time of today with how many medicines it is and whether it is still open. The tick takes all that are open at that time, a second press takes back what was said. It names no medicine.
/// </summary>
internal static class MedicineCard
{
    public const string Part = "medicines";

    public static IComponent Of(IReadOnlyList<MedicationView> medicines, DateOnly today, bool canWrite)
    {
        var times = medicines.SelectMany(m => m.Today).GroupBy(i => i.Time).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => (Time: g.Key, States: g.Select(i => i.State).ToList())).ToList();
        IComponent body = times.Count == 0
            ? new QuietLine(Ic.Info, new T("medicine.nothing_today"))
            : new El(Tag.Div, [.. times.Select(t => (IComponent)new Row(t.Time, t.States, today, canWrite))]).Class("stack");
        return new Card("medicine.title", body) { Action = new LinkButton("/medikamente", "routine.all", ButtonKind.Quiet) };
    }

    private sealed class Row(string time, IReadOnlyList<string> states, DateOnly today, bool canWrite) : IComponent
    {
        public void Write(ref Html h)
        {
            var open = states.Any(s => s is IntakeState.Due or IntakeState.Open);
            var state = open ? "open" : states.Contains(IntakeState.Skipped) ? (states.Contains(IntakeState.Taken) ? "done" : IntakeState.Skipped) : IntakeState.Taken;
            var title = h.Plain("medicine.intake_at").Replace("{time}", time);
            var count = h.Plain(states.Count == 1 ? "medicine.count.one" : "medicine.count.other").Replace("{n}", states.Count.ToString(CultureInfo.InvariantCulture));
            var line = count + " · " + h.Plain("medicine.row." + state);
            if (!canWrite)
            {
                new El(Tag.A, new Text(title + " · " + line)).Set(Attr.Href, "/medikamente").Write(ref h);
                return;
            }
            new TickCell(title, "/medikamente", "/medikamente/slot/taken", "medicine.tick")
            {
                Done = !open,
                DoneAction = "/medikamente/slot/open",
                DoneLabelKey = "medicine.untick",
                Fields = [("day", today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)), ("time", time)],
                Meta = [new TickPart(line)],
                AnchorId = "slot-" + time.Replace(":", "", StringComparison.Ordinal),
                SwapParts = [Part],
            }.Write(ref h);
        }
    }
}
