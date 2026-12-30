using Base.Core;
using Base.Service;
using Health.Entries;

namespace Health.Medicines;

/// <param name="Id">The medicine.</param>
/// <param name="Time">The time of the slot as HH:mm, as list_medications gives it.</param>
/// <param name="State">taken, skipped or open (takes back what was said).</param>
/// <param name="Day">The day of the person's own calendar, today or at most 7 days back; left out: today.</param>
public sealed record IntakeInput(Guid Id, string Time, string State, DateOnly? Day = null);

/// <summary>
/// Says of one intake of a medicine of the person that it was taken or skipped, or takes that back. It sets the state and never toggles: the same state twice changes nothing. Today and the 7 days before it only. The slot must be one the medicine
/// has on that day, or one that was said already. The medicine is looked up with its owner and outside the bin first (DATA-03).
/// </summary>
[Tool(Main = true)]
public sealed class RecordIntake(Zones zones, TimeProvider? clock = null) : Service<IntakeInput, None>
{
    public const int DaysBack = 7;

    public override ServiceInfo Info => new(Op.Write, Perms.Write) { GoesOut = false };

    protected override async ValueTask<Result<None>> Run(Call<IntakeInput> c)
    {
        var today = Days.Today(zones.For(c.Caller), clock);
        var day = c.In.Day ?? today;
        var slot = Slots.Parse(c.In.Time);
        var v = new Validator();
        if (day > today || day < today.AddDays(-DaysBack)) v.Fail("day", Validator.OutOfRange);
        if (slot is null) v.Fail("time", Validator.NotValid);
        if (c.In.State is not (IntakeState.Taken or IntakeState.Skipped or IntakeState.Open)) v.Fail("state", Validator.NotValid);
        if (v.Error is { } problem) return problem;

        var rows = await c.Tx.QueryAsync($"""
            select {MedicineColumns.Schedule}, exists (select 1 from intakes i where i.medicine_id = m.id and i.user_id = $2 and i.day = $3::date and i.slot = $4)
            from medicines m where m.id = $1 and m.user_id = $2 and m.deleted_at is null for update
            """, static r => (Medicine: MedicineColumns.Scheduled(r), Said: r.GetBoolean(6)), c.Ct, c.In.Id, c.UserId, day, (short)slot!.Value);
        if (rows.Count != 1) return Error.NotFound();
        var (medicine, said) = rows[0];
        if (!said && !(medicine.PlannedOn(day) && medicine.Times.Contains(slot.Value)))
        {
            v.Fail("time", Validator.NotValid);
            return v.Error!;
        }

        if (c.In.State == IntakeState.Open)
            await c.Tx.ExecAsync("delete from intakes where medicine_id = $1 and user_id = $2 and day = $3::date and slot = $4", c.Ct, c.In.Id, c.UserId, day, (short)slot.Value);
        else
            await c.Tx.ExecAsync("""
                insert into intakes (medicine_id, user_id, day, slot, state, at, created_by, updated_by) values ($1, $2, $3::date, $4, $5, $6, $2, $2)
                on conflict (medicine_id, day, slot) do update set state = excluded.state, at = excluded.at, updated_at = now(), updated_by = excluded.updated_by where intakes.state <> excluded.state
                """, c.Ct, c.In.Id, c.UserId, day, (short)slot.Value, c.In.State, (clock ?? TimeProvider.System).GetUtcNow());
        return new None();
    }
}
