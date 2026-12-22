using Base.Core;
using Base.Data;
using Base.Service;
using Health.Entries;

namespace Health.Import;

/// <summary>
/// Takes a whole import back within 30 days: exactly the rows this import brought go to the bin, but not those the person changed. A later import of the same file brings them again. Dangerous, so a tool call always asks.
/// Returns how many rows went. Every statement names the owner (DATA-03).
/// </summary>
[Tool]
public sealed class UndoImport(TimeProvider? clock = null) : Service<Guid, int>
{
    public override ServiceInfo Info => new(Op.Write, Perms.Write) { Danger = Danger.Dangerous, GoesOut = false };

    protected override async ValueTask<Result<int>> Run(Call<Guid> c)
    {
        var now = (clock ?? TimeProvider.System).GetUtcNow();
        if (await c.Tx.ExecAsync("update imports set state = 'undone', undone_at = $3, updated_at = now(), updated_by = $2 where id = $1 and user_id = $2 and state = 'taken' and taken_at > $4",
                c.Ct, c.In, c.UserId, now, now - Bin.Keep) != 1) return Error.NotFound();
        var moved = 0;
        foreach (var table in new[] { "entries", "workouts" })
            moved += await c.Tx.ExecAsync($"update {table} set deleted_at = $3, undone_at = $3, updated_by = $2 where import_id = $1 and user_id = $2 and deleted_at is null and not edited", c.Ct, c.In, c.UserId, now);
        return moved;
    }
}
