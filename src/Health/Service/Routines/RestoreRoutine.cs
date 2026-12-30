using Base.Core;
using Base.Data;
using Base.Service;
using Health.Entries;

namespace Health.Routines;

/// <summary>Brings a routine of the person back from the bin with its ticks, within 30 days (the toast's Undo and the tool). Another person's, a live one and one that is too old are not found (DATA-03). The tool's undo is <see cref="DeleteRoutine"/>.</summary>
[Tool]
public sealed class RestoreRoutine(TimeProvider? clock = null) : Service<Guid, None>
{
    public override ServiceInfo Info => new(Op.Write, Perms.Write) { Undo = typeof(DeleteRoutine), GoesOut = false };

    protected override async ValueTask<Result<None>> Run(Call<Guid> c) =>
        await Bin.RestoreAsync(c.Tx, "routines", c.In, c.UserId, (clock ?? TimeProvider.System).GetUtcNow(), c.Ct) ? new None() : Error.NotFound();
}
