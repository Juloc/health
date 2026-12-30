using Base.Core;
using Base.Service;
using Health.Entries;

namespace Health.Goals;

/// <param name="Kind">The id of the kind whose goal goes.</param>
public sealed record GoalKind(string Kind);

/// <summary>Removes the person's goal for a kind; there is no bin for it, so the page asks first and a tool call of it always asks. The statement names the owner (DATA-03): another person has nothing to remove here.</summary>
[Tool]
public sealed class RemoveGoal : Service<GoalKind, None>
{
    public override ServiceInfo Info => new(Op.Write, Perms.Write) { Danger = Danger.Dangerous, GoesOut = false };

    protected override async ValueTask<Result<None>> Run(Call<GoalKind> c) =>
        await c.Tx.ExecAsync("delete from goals where user_id = $1 and kind = $2", c.Ct, c.UserId, c.In.Kind) > 0 ? new None() : Error.NotFound();
}
