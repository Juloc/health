using Base.Core;
using Base.Service;
using Health.Entries;

namespace Health.Routines;

/// <summary>Adds a routine of the person, after their others. The input checks itself first (FORM-02). The tool's undo is <see cref="DeleteRoutine"/> (it takes the id this answers with).</summary>
[Tool]
public sealed class AddRoutine : Service<RoutineInput, Guid>
{
    public override ServiceInfo Info => new(Op.Write, Perms.Write) { Undo = typeof(DeleteRoutine), GoesOut = false };

    protected override Error? Validate(RoutineInput input) => input.Clean().Check.Error;

    protected override async ValueTask<Result<Guid>> Run(Call<RoutineInput> c)
    {
        var r = c.In.Clean();
        var id = Ids.New();
        await c.Tx.ExecAsync("""
            insert into routines (id, user_id, name, weekdays, per_week, position, created_by, updated_by)
            select $1, $2, $3, $4, $5, coalesce(max(position), 0) + 1, $2, $2 from routines where user_id = $2
            """, c.Ct, id, c.UserId, r.Name, r.PerWeek is null ? Week.Mask(r.Days) : null, (short?)r.PerWeek);
        return id;
    }
}
