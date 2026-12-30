using Base.Core;
using Base.Service;
using Health.Entries;

namespace Health.Routines;

/// <summary>Takes the tick of a day off a routine of the person; a day without a tick stays without one. Another person's routine and one in the bin are not found (DATA-03).</summary>
[Tool]
public sealed class UntickRoutine(Zones zones, TimeProvider? clock = null) : Service<RoutineDay, None>
{
    public override ServiceInfo Info => new(Op.Write, Perms.Write) { GoesOut = false };

    protected override async ValueTask<Result<None>> Run(Call<RoutineDay> c)
    {
        var found = await c.Tx.QueryAsync("select 1 from routines where id = $1 and user_id = $2 and deleted_at is null for update", static r => r.GetInt32(0), c.Ct, c.In.Id, c.UserId);
        if (found.Count != 1) return Error.NotFound();
        await c.Tx.ExecAsync("delete from routine_days where routine_id = $1 and user_id = $2 and day = $3::date", c.Ct, c.In.Id, c.UserId, c.In.Day ?? Days.Today(zones.For(c.Caller), clock));
        return new None();
    }
}
