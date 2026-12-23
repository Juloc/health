using System.Globalization;
using Base.Ui;

namespace Health.Medicines;

/// <summary>
/// Today's intakes of the page "Medikamente", by time: the round tick takes the intake (a second press takes it back), the button beside it skips it or takes the skip back. Without script the page loads again.
/// </summary>
internal sealed class TodayIntakes(IReadOnlyList<MedicationView> medicines, DateOnly today, bool canWrite) : IComponent
{
    public const string Part = "intakes";

    public void Write(ref Html h)
    {
        var rows = medicines.SelectMany(m => m.Today.Select(i => (Medicine: m, Intake: i))).OrderBy(x => x.Intake.Time, StringComparer.Ordinal).ToList();
        h.Open(Tag.Div); h.Class("stack"u8);
        if (rows.Count == 0) new QuietLine(Ic.Info, new T("medicine.nothing_today")).Write(ref h);
        var day = today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        foreach (var (medicine, intake) in rows)
        {
            var id = medicine.Id.ToString("D");
            var taken = intake.State == IntakeState.Taken;
            var skipped = intake.State == IntakeState.Skipped;
            var line = string.Join(" · ", new[] { intake.Time, medicine.Dose, h.Plain("medicine.state." + intake.State) }.Where(p => p.Length > 0));
            var name = medicine.Unreadable ? h.Plain(Health.Entries.Readings.Unreadable) : medicine.Name;
            var anchor = "intake-" + medicine.Id.ToString("N") + "-" + intake.Time.Replace(":", "", StringComparison.Ordinal);
            if (!canWrite)
            {
                new El(Tag.P, new Text(name + " · " + line)).Write(ref h);
                continue;
            }
            (string, string)[] fields = [("day", day), ("time", intake.Time)];
            h.Open(Tag.Div); h.Class("cluster"u8); h.Class("between"u8);
            new TickCell(name, "/medikamente/" + id, $"/medikamente/{id}/taken", "medicine.tick")
            {
                Done = taken,
                DoneAction = $"/medikamente/{id}/open",
                DoneLabelKey = "medicine.untick",
                Fields = fields,
                Meta = [new TickPart(line)],
                AnchorId = anchor,
                SwapParts = [Part],
            }.Write(ref h);
            if (!taken)
                new PostButton($"/medikamente/{id}/{(skipped ? "open" : "skipped")}", skipped ? "medicine.unskip" : "medicine.skip") { Fields = fields }.Write(ref h);
            h.Close(Tag.Div);
        }
        h.Close(Tag.Div);
    }
}
