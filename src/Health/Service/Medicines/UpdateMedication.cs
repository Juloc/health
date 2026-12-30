using System.Globalization;
using Base.Core;
using Base.Service;
using Health.Entries;
using Health.Routines;
using Health.Sealing;

namespace Health.Medicines;

/// <param name="Id">The medicine.</param>
/// <param name="Name">The new name; left out: it stays.</param>
/// <param name="Times">The new times of a day as HH:mm; left out: they stay.</param>
/// <param name="Dose">The new dose; an empty text clears it; left out: it stays.</param>
/// <param name="Days">The new weekdays (1 is Monday, all seven is daily); left out: they stay.</param>
/// <param name="From">The new first day (yyyy-MM-dd); an empty text clears it; left out: it stays.</param>
/// <param name="To">The new last day; an empty text clears it; left out: it stays.</param>
/// <param name="Note">The new note; an empty text clears it; left out: it stays.</param>
/// <param name="Active">False pauses the medicine, true takes it up again; left out: it stays.</param>
public sealed record MedicationChange(Guid Id, string? Name = null, string[]? Times = null, string? Dose = null, int[]? Days = null, string? From = null, string? To = null, string? Note = null, bool? Active = null);

/// <summary>
/// Changes a medicine of the person; what is not given stays, and what was said about earlier intakes stays. It is read first (the statement names the owner and leaves out the bin, DATA-03); the merged input then checks itself like a new one (FORM-02).
/// It overwrites what was there and keeps no earlier state (the base's undo takes an id alone, which cannot hold the old values), so a tool call of it always asks.
/// </summary>
[Tool]
public sealed class UpdateMedication(RowSeal seal) : Service<MedicationChange, None>
{
    public override ServiceInfo Info => new(Op.Write, Perms.Write) { Danger = Danger.Dangerous, GoesOut = false };

    protected override async ValueTask<Result<None>> Run(Call<MedicationChange> c)
    {
        var rows = await c.Tx.QueryAsync($"select {MedicineColumns.List} from medicines where id = $1 and user_id = $2 and deleted_at is null for update", MedicineColumns.Row(seal, c.UserId), c.Ct, c.In.Id, c.UserId);
        if (rows.Count != 1) return Error.NotFound();
        var old = rows[0];
        // what cannot be opened is never written over: with the right key it is still there
        if (old.Unreadable) return Error.Conflict("value.unreadable", "This medicine cannot be read, so it is not changed.");
        static string? Day(DateOnly? d) => d?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var merged = new MedicineInput(c.In.Name ?? old.Name, c.In.Times ?? [.. old.Times.Select(Slots.Text)], c.In.Dose ?? old.Dose, c.In.Days ?? old.Days,
            c.In.From ?? Day(old.From), c.In.To ?? Day(old.To), c.In.Note ?? old.Note).Clean();
        if (merged.Check.Error is { } problem) return problem;
        await c.Tx.ExecAsync("update medicines set sealed = $3, name = null, dose = null, note = null, weekdays = $4, times = $5, from_day = $6::date, to_day = $7::date, active = $8, updated_at = now(), updated_by = $2 where id = $1 and user_id = $2 and deleted_at is null",
            c.Ct, c.In.Id, c.UserId, seal.Seal(Bindings.Medicine(c.UserId, c.In.Id), new MedicinePart(merged.Name, merged.Dose, merged.Note)), Week.Mask(merged.Days), MedicineColumns.Times(merged.Times), merged.From, merged.To, c.In.Active ?? old.Active);
        return new None();
    }
}
