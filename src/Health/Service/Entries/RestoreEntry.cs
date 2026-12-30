using Base.Core;
using Base.Data;
using Base.Service;

namespace Health.Entries;

/// <summary>Brings an entry of the person back from the bin, within 30 days (the toast's Undo and the tool). Another person's entry, one that is live, and one that is too old are not found (DATA-03). The tool's undo is <see cref="DeleteEntry"/>.</summary>
[Tool]
public sealed class RestoreEntry(TimeProvider? clock = null) : Service<Guid, None>
{
    public override ServiceInfo Info => new(Op.Write, Perms.Write) { Undo = typeof(DeleteEntry), GoesOut = false };

    protected override async ValueTask<Result<None>> Run(Call<Guid> c) =>
        await Bin.RestoreAsync(c.Tx, "entries", c.In, c.UserId, (clock ?? TimeProvider.System).GetUtcNow(), c.Ct) ? new None() : Error.NotFound();
}
