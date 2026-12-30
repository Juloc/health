using Base.Core;
using Base.Service;
using Health.Entries;
using Health.Sealing;

namespace Health.Goals;

/// <summary>Sets the person's goal for a kind, or changes it: one goal per person and kind. The input checks itself first (FORM-02); the row is the person's own (DATA-03: the key holds the owner). A change overwrites the old target and keeps none, so a tool call of it always asks.</summary>
[Tool]
public sealed class SetGoal(RowSeal seal) : Service<GoalInput, None>
{
    public override ServiceInfo Info => new(Op.Write, Perms.Write) { Danger = Danger.Dangerous, GoesOut = false };

    protected override Error? Validate(GoalInput input) => input.Clean().Check.Error;

    protected override async ValueTask<Result<None>> Run(Call<GoalInput> c)
    {
        var goal = c.In.Clean().Goal;
        if (await GoalColumns.UnreadableAsync(c.Tx, seal, c.UserId, goal.Kind, c.Ct)) return Error.Conflict("value.unreadable", "This goal cannot be read, so it is not changed.");
        await c.Tx.ExecAsync("""
            insert into goals (user_id, kind, direction, sealed, created_by, updated_by) values ($1, $2, $3, $4, $1, $1)
            on conflict (user_id, kind) do update set direction = excluded.direction, sealed = excluded.sealed, target = null, target2 = null, updated_at = now(), updated_by = $1
            """, c.Ct, c.UserId, goal.Kind, goal.Direction, seal.Seal(Bindings.Goal(c.UserId, goal.Kind), new GoalPart(goal.Target, goal.Target2)));
        return new None();
    }
}
