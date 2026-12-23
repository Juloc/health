using Base.Core;
using Base.Service;
using Health.Entries;
using Health.Sealing;

namespace Health.Sources;

/// <summary>
/// Brings back what a disconnect moved to the bin, within 30 days: those rows, except where the day or the time of a training is filled by now (<see cref="GoogleBin"/>), so nothing stands twice. Another person's rows are never touched (DATA-03). Returns how many came back.
/// </summary>
[Tool]
public sealed class RestoreGoogleValues(RowSeal seal, TimeProvider? clock = null) : Service<None, int>
{
    public override ServiceInfo Info => new(Op.Write, Perms.Write);

    protected override async ValueTask<Result<int>> Run(Call<None> c)
    {
        var now = (clock ?? TimeProvider.System).GetUtcNow();
        var rows = await c.Tx.QueryAsync("select array(select b from unnest(binned) as b where b > $2 order by b desc) from google_sync where user_id = $1 for update", static r => r.GetFieldValue<DateTime[]>(0), c.Ct, c.UserId, now - GoogleState.Restorable);
        if (rows.Count == 0 || rows[0].Length == 0) return Error.NotFound();
        var back = 0;
        // one disconnect after the other, the newest first, so each sees what the ones before it brought back
        foreach (var moment in rows[0])
        {
            back += await c.Tx.ExecAsync($"""
                update entries r set deleted_at = null, undone_at = null, updated_by = $1, updated_at = now()
                where r.user_id = $1 and r.source = 'google' and r.deleted_at = $2 and r.undone_at = r.deleted_at and {GoogleBin.FreeDay}
                """, c.Ct, c.UserId, moment);
            var trainings = await GoogleBin.FreeTrainingsAsync(c.Tx, seal, c.UserId, moment, c.Ct);
            back += await c.Tx.ExecAsync("update workouts set deleted_at = null, undone_at = null, updated_by = $1, updated_at = now() where user_id = $1 and id = any($2)", c.Ct, c.UserId, trainings);
        }
        await c.Tx.ExecAsync("update google_sync set binned = '{}' where user_id = $1", c.Ct, c.UserId);
        return back;
    }
}
