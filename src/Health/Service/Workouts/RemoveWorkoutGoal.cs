using Base.Core;
using Base.Service;
using Health.Entries;

namespace Health.Workouts;

/// <summary>Removes the person's weekly goal of training; there is no bin for it, so the page asks first and a tool call of it always asks. The statement names the owner (DATA-03).</summary>
[Tool]
public sealed class RemoveWorkoutGoal : Service<None, None>
{
    public override ServiceInfo Info => new(Op.Write, Perms.Write) { Danger = Danger.Dangerous, GoesOut = false };

    protected override async ValueTask<Result<None>> Run(Call<None> c) =>
        await c.Tx.ExecAsync("delete from goals where user_id = $1 and kind = $2", c.Ct, c.UserId, WorkoutGoalInput.Key) > 0 ? new None() : Error.NotFound();
}
