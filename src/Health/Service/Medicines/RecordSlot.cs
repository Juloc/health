using Base.Core;
using Base.Service;
using Health.Entries;
using Health.Routines;

namespace Health.Medicines;

/// <param name="Time">The time of the slot as HH:mm.</param>
/// <param name="Done">True: every medicine still open at that time is taken (one that was skipped stays skipped). False: what was said about that time is taken back.</param>
/// <param name="Day">The day the card showed; left out: today.</param>
public sealed record SlotInput(string Time, bool Done, DateOnly? Day = null);

/// <summary>The press on a time of Heute: all the person's medicines of that time at once (owner and bin as everywhere, DATA-03). Today and the 7 days before it only.</summary>
[NoTool("record_intake says it per medicine")]
public sealed class RecordSlot(Zones zones, TimeProvider? clock = null) : Service<SlotInput, None>
{
    public override ServiceInfo Info => new(Op.Write, Perms.Write);

    protected override async ValueTask<Result<None>> Run(Call<SlotInput> c)
    {
        var today = Days.Today(zones.For(c.Caller), clock);
        var day = c.In.Day ?? today;
        var slot = Slots.Parse(c.In.Time);
        var v = new Validator();
        if (day > today || day < today.AddDays(-RecordIntake.DaysBack)) v.Fail("day", Validator.OutOfRange);
        if (slot is null) v.Fail("time", Validator.NotValid);
        if (v.Error is { } problem) return problem;

        if (!c.In.Done)
        {
            await c.Tx.ExecAsync("delete from intakes i using medicines m where m.id = i.medicine_id and m.user_id = $1 and m.deleted_at is null and i.user_id = $1 and i.day = $2::date and i.slot = $3",
                c.Ct, c.UserId, day, (short)slot!.Value);
            return new None();
        }
        await c.Tx.ExecAsync("""
            insert into intakes (medicine_id, user_id, day, slot, state, at, created_by, updated_by)
            select id, $1, $2::date, $3, 'taken', $4, $1, $1 from medicines
            where user_id = $1 and deleted_at is null and active and $3 = any(times) and (from_day is null or from_day <= $2::date) and (to_day is null or to_day >= $2::date) and (weekdays & $5) <> 0
            on conflict (medicine_id, day, slot) do nothing
            """, c.Ct, c.UserId, day, (short)slot!.Value, (clock ?? TimeProvider.System).GetUtcNow(), Week.Mask([Week.Weekday(day)]));
        return new None();
    }
}
