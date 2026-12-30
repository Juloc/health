using Base.Core;
using Base.Data;
using Base.Service;
using Health.Entries;

namespace Health.Routines;

/// <summary>
/// Moves a routine of the person to the bin (decision 484); its ticks stay with it for the 30 days. Another person's routine, and one that is in the bin already, are not found (DATA-03). Dangerous, so a tool call of it always asks.
/// </summary>
[Tool]
public sealed class DeleteRoutine(TimeProvider? clock = null) : Service<Guid, None>
{
    public override ServiceInfo Info => new(Op.Write, Perms.Write) { Danger = Danger.Dangerous, GoesOut = false };

    protected override async ValueTask<Result<None>> Run(Call<Guid> c) =>
        await Bin.DeleteAsync(c.Tx, "routines", c.In, c.UserId, (clock ?? TimeProvider.System).GetUtcNow(), c.Ct) ? new None() : Error.NotFound();
}
