using System.Text.Json.Serialization;
using Health.Sealing;
using Base.Core;
using Base.Data;
using Base.Service;
using Health.Entries;

namespace Health.Medicines;

/// <param name="Time">The time of the slot, <c>HH:mm</c> in the person's zone.</param>
/// <param name="State"><c>taken</c>, <c>skipped</c>, <c>due</c> (its time has come and nothing is said) or <c>open</c> (later today).</param>
public sealed record Intake(string Time, string State);

/// <summary>A medicine with its times as <c>HH:mm</c> and today's intakes.</summary>
/// <param name="Id">The medicine.</param>
/// <param name="Name">Its name.</param>
/// <param name="Dose">The dose in the person's words; empty for none.</param>
/// <param name="Days">The weekdays, 1 is Monday; all seven is daily.</param>
/// <param name="Times">The times of a day.</param>
/// <param name="From">The first day, when given.</param>
/// <param name="To">The last day, when given.</param>
/// <param name="Active">False: paused.</param>
/// <param name="Note">The note; empty for none.</param>
/// <param name="Today">Today's intakes, by time. A time that is no longer one of the medicine but was said today stays.</param>
public sealed record MedicationView(Guid Id, string Name, string Dose, int[] Days, string[] Times, DateOnly? From, DateOnly? To, bool Active, string Note, IReadOnlyList<Intake> Today)
{
    /// <summary>Name, dose and note cannot be opened; they are empty then.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Unreadable { get; init; }
}

/// <summary>
/// The person's medicines in their order, each with today's intakes. "Today" and whether a time has come are those of the person's zone. One statement; both tables name the owner and the medicines leave out the bin (DATA-03).
/// </summary>
[Tool(Main = true)]
public sealed class ListMedications(Zones zones, RowSeal seal, TimeProvider? clock = null) : Service<None, IReadOnlyList<MedicationView>>
{
    public override ServiceInfo Info => new(Op.Read, Perms.Read);

    protected override async ValueTask<Result<IReadOnlyList<MedicationView>>> Run(Call<None> c)
    {
        var medicines = await LoadAsync(c.Sql, seal, c.UserId, zones.For(c.Caller), clock, c.Ct);
        seal.Report(medicines.Count(m => m.Unreadable));
        return medicines;
    }

    /// <summary>The person's medicines with today's intakes, also for <see cref="ReadToday"/>.</summary>
    internal static async Task<List<MedicationView>> LoadAsync(ISqlRead sql, RowSeal seal, Guid user, TimeZoneInfo zone, TimeProvider? clock, CancellationToken ct)
    {
        var medicine = MedicineColumns.Row(seal, user);
        var now = (clock ?? TimeProvider.System).GetUtcNow();
        var today = Days.Today(zone, clock);
        var rows = await sql.QueryAsync($"""
            select {MedicineColumns.List},
              array(select i.slot from intakes i where i.medicine_id = m.id and i.user_id = $1 and i.day = $2::date order by i.slot),
              array(select i.state from intakes i where i.medicine_id = m.id and i.user_id = $1 and i.day = $2::date order by i.slot)
            from medicines m where m.user_id = $1 and m.deleted_at is null order by m.position, m.created_at, m.id
            """, r => (Medicine: medicine(r), Slots: r.GetFieldValue<short[]>(10), States: r.GetFieldValue<string[]>(11)), ct, user, today);
        return rows.Select(x =>
        {
            var m = x.Medicine;
            var said = x.Slots.Select((s, i) => (Slot: (int)s, State: x.States[i])).ToDictionary(s => s.Slot, s => s.State);
            var slots = new SortedSet<int>(said.Keys);
            if (m.DueOn(today)) slots.UnionWith(m.Times);
            var intakes = slots.Select(s => new Intake(Slots.Text(s), said.TryGetValue(s, out var state) ? state : Slots.Moment(today, s, zone) <= now ? IntakeState.Due : IntakeState.Open)).ToList();
            return new MedicationView(m.Id, m.Name, m.Dose, m.Days, [.. m.Times.Select(Slots.Text)], m.From, m.To, m.Active, m.Note, intakes) { Unreadable = m.Unreadable };
        }).ToList();
    }
}
