using Base.Core;
using Base.Service;
using Health.Entries;

namespace Health.Goals;

/// <summary>Sets the person's goal for a kind, or changes it: one goal per person and kind. The input checks itself first (FORM-02); the row is the person's own (DATA-03: the key holds the owner). A change overwrites the old target and keeps none, so a tool call of it always asks.</summary>
[Tool]
public sealed class SetGoal : Service<GoalInput, None>
{
    public override ServiceInfo Info => new(Op.Write, Perms.Write) { Danger = Danger.Dangerous };

    protected override Error? Validate(GoalInput input) => input.Clean().Check.Error;

    protected override async ValueTask<Result<None>> Run(Call<GoalInput> c)
    {
        var goal = c.In.Clean().Goal;
        await c.Tx.ExecAsync("""
            insert into goals (user_id, kind, direction, target, target2, created_by, updated_by) values ($1, $2, $3, $4, $5, $1, $1)
            on conflict (user_id, kind) do update set direction = excluded.direction, target = excluded.target, target2 = excluded.target2, updated_at = now(), updated_by = $1
            """, c.Ct, c.UserId, goal.Kind, goal.Direction, goal.Target, goal.Target2);
        return new None();
    }
}
