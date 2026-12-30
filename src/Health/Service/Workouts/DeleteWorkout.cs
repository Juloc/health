using Base.Core;
using Base.Data;
using Base.Service;
using Health.Entries;

namespace Health.Workouts;

/// <summary>
/// Moves a training of the person to the bin (decision 484): the toast has Undo and the row stays for 30 days. The statement names the owner (DATA-03). Dangerous, so a tool call of it always asks; <see cref="RestoreWorkout"/> takes it back.
/// </summary>
[Tool]
public sealed class DeleteWorkout(TimeProvider? clock = null) : Service<Guid, None>
{
    public override ServiceInfo Info => new(Op.Write, Perms.Write) { Danger = Danger.Dangerous, GoesOut = false };

    protected override async ValueTask<Result<None>> Run(Call<Guid> c) =>
        await Bin.DeleteAsync(c.Tx, "workouts", c.In, c.UserId, (clock ?? TimeProvider.System).GetUtcNow(), c.Ct) ? new None() : Error.NotFound();
}
