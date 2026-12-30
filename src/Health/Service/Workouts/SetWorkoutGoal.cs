using Base.Core;
using Base.Service;
using Health.Entries;
using Health.Goals;
using Health.Sealing;

namespace Health.Workouts;

/// <summary>Sets the person's weekly goal of minutes of training, or changes it ("at least"). One row of the table of goals, the person's own (DATA-03: the key holds the owner). A change overwrites the old target and keeps none, so a tool call of it always asks.</summary>
[Tool]
public sealed class SetWorkoutGoal(RowSeal seal) : Service<WorkoutGoalInput, None>
{
    public override ServiceInfo Info => new(Op.Write, Perms.Write) { Danger = Danger.Dangerous, GoesOut = false };

    protected override Error? Validate(WorkoutGoalInput input) => input.Clean().Check.Error;

    protected override async ValueTask<Result<None>> Run(Call<WorkoutGoalInput> c)
    {
        if (await GoalColumns.UnreadableAsync(c.Tx, seal, c.UserId, WorkoutGoalInput.Key, c.Ct)) return Error.Conflict("value.unreadable", "This goal cannot be read, so it is not changed.");
        await c.Tx.ExecAsync("""
            insert into goals (user_id, kind, direction, sealed, created_by, updated_by) values ($1, $2, 'at_least', $3, $1, $1)
            on conflict (user_id, kind) do update set sealed = excluded.sealed, target = null, target2 = null, updated_at = now(), updated_by = $1
            """, c.Ct, c.UserId, WorkoutGoalInput.Key, seal.Seal(Bindings.Goal(c.UserId, WorkoutGoalInput.Key), new GoalPart(c.In.Clean().Minutes)));
        return new None();
    }
}
