using Base.Service;
using Base.Ui;
using Health.Entries;

namespace Health.Medicines;

/// <summary>"Medikamente": today's intakes by time on top, below the person's medicines. The person's own only (<see cref="ListMedications"/>, DATA-03). No name is ever part of the title or of an address.</summary>
[Page("/medikamente", Perms.Read)]
[Budget(Kb = 150)]      // every intake of today is two forms with the token; with 30 medicines twice a day (the budget test, far more than a person has) the page is just over 100 kB
public sealed class MedicinesPage(ListMedications list, Zones zones, TimeProvider? clock = null) : Page
{
    private IReadOnlyList<MedicationView> _medicines = [];
    private DateOnly _day;
    private bool _canWrite;

    public override async ValueTask Load(PageContext c)
    {
        _canWrite = c.Allows(Perms.Write);
        _day = Days.Today(zones.For(c.Caller), clock);
        var result = await c.Run(list, default);
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _medicines = result.Value;
    }

    public override void Define(PageBody page)
    {
        page.Title("medicine.title");
        if (_canWrite) page.Add(new ActionBar(null, null, new LinkButton("/medikamente/new", "medicine.add", ButtonKind.Primary) { IconName = Ic.Plus, Dialog = true }) { Pill = true });
        if (_medicines.Count == 0)
        {
            page.Add(new Card(null, new EmptyState("pill", "medicine.none", _canWrite ? "medicine.none_text" : null)));
            return;
        }
        // on a wide screen today stands at the left and the list at the right; on a phone one under the other
        var today = new Card("today.title", new SwapPart(TodayIntakes.Part, new TodayIntakes(_medicines, _day, _canWrite)));
        var all = new Card("medicine.list", new RowList(_medicines.Select(m => (IComponent)new ListRow(new Lead("pill"), m.Unreadable ? new T(Readings.Unreadable) : new Text(m.Name), new MedicineLine(m))
        {
            Href = _canWrite ? "/medikamente/" + m.Id.ToString("D") : null,
        }))) { Flush = true };
        if (_medicines.Any(m => m.Unreadable)) page.Add(Readings.UnreadableNote);
        page.Add(new PanelRow((1, today), (1, all)));
    }
}
