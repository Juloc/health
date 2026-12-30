using Base.Core;
using Base.Service;
using Health.Entries;

namespace Health.Routines;

/// <param name="Id">The routine.</param>
/// <param name="Day">The day of the person's own calendar; left out: today.</param>
public sealed record RoutineDay(Guid Id, DateOnly? Day = null);

/// <summary>
/// Ticks a routine of the person done for a day. It sets the state and never toggles: a second tick of the same day changes nothing. A day after today is refused. The routine is looked up with its owner and outside the bin first (DATA-03).
/// </summary>
[Tool(Main = true)]
public sealed class TickRoutine(Zones zones, TimeProvider? clock = null) : Service<RoutineDay, None>
{
    public override ServiceInfo Info => new(Op.Write, Perms.Write) { GoesOut = false };

    protected override async ValueTask<Result<None>> Run(Call<RoutineDay> c)
    {
        var today = Days.Today(zones.For(c.Caller), clock);
        var day = c.In.Day ?? today;
        var v = new Validator();
        if (day > today) v.Fail("day", Validator.OutOfRange);
        if (v.Error is { } problem) return problem;
        var found = await c.Tx.QueryAsync("select 1 from routines where id = $1 and user_id = $2 and deleted_at is null for update", static r => r.GetInt32(0), c.Ct, c.In.Id, c.UserId);
        if (found.Count != 1) return Error.NotFound();
        await c.Tx.ExecAsync("insert into routine_days (routine_id, user_id, day, created_by, updated_by) values ($1, $2, $3::date, $2, $2) on conflict (routine_id, day) do nothing", c.Ct, c.In.Id, c.UserId, day);
        return new None();
    }
}
