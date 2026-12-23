using Base.Core;
using Base.Service;
using Health.Entries;

namespace Health.Workouts;

/// <summary>Sets the person's weekly goal of minutes of training, or changes it ("at least"). One row of the table of goals, the person's own (DATA-03: the key holds the owner). A change overwrites the old target and keeps none, so a tool call of it always asks.</summary>
[Tool]
public sealed class SetWorkoutGoal : Service<WorkoutGoalInput, None>
{
    public override ServiceInfo Info => new(Op.Write, Perms.Write) { Danger = Danger.Dangerous };

    protected override Error? Validate(WorkoutGoalInput input) => input.Clean().Check.Error;

    protected override async ValueTask<Result<None>> Run(Call<WorkoutGoalInput> c)
    {
        await c.Tx.ExecAsync("""
            insert into goals (user_id, kind, direction, target, created_by, updated_by) values ($1, $2, 'at_least', $3, $1, $1)
            on conflict (user_id, kind) do update set target = excluded.target, updated_at = now(), updated_by = $1
            """, c.Ct, c.UserId, WorkoutGoalInput.Key, c.In.Clean().Minutes);
        return new None();
    }
}
