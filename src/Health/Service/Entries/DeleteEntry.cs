using Base.Core;
using Base.Data;
using Base.Service;

namespace Health.Entries;

/// <summary>
/// Moves an entry of the person to the bin (decision 484): no question, the toast says "Entry deleted" with Undo, and the row stays for 30 days (<see cref="Bin.Keep"/>). The statement names the owner (DATA-03): another person's entry, and one that
/// is in the bin already, are not found. Dangerous, so a tool call of it always asks; <see cref="RestoreEntry"/> takes it back (the base allows no undo on a dangerous tool, so the pair is a tool and its own undo tool).
/// </summary>
[Tool]
public sealed class DeleteEntry(TimeProvider? clock = null) : Service<Guid, None>
{
    public override ServiceInfo Info => new(Op.Write, Perms.Write) { Danger = Danger.Dangerous, GoesOut = false };

    protected override async ValueTask<Result<None>> Run(Call<Guid> c) =>
        await Bin.DeleteAsync(c.Tx, "entries", c.In, c.UserId, (clock ?? TimeProvider.System).GetUtcNow(), c.Ct) ? new None() : Error.NotFound();
}
