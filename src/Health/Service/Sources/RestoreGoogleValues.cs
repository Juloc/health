using Base.Core;
using Base.Service;
using Health.Entries;

namespace Health.Sources;

/// <summary>
/// Brings back what a disconnect moved to the bin, within 30 days: exactly those rows. Another person's rows are never touched (DATA-03). Returns how many came back.
/// </summary>
[Tool]
public sealed class RestoreGoogleValues(TimeProvider? clock = null) : Service<None, int>
{
    public override ServiceInfo Info => new(Op.Write, Perms.Write);

    protected override async ValueTask<Result<int>> Run(Call<None> c)
    {
        var now = (clock ?? TimeProvider.System).GetUtcNow();
        var rows = await c.Tx.QueryAsync("select array(select b from unnest(binned) as b where b > $2) from google_sync where user_id = $1 for update", static r => r.GetFieldValue<DateTime[]>(0), c.Ct, c.UserId, now - GoogleState.Restorable);
        if (rows.Count == 0 || rows[0].Length == 0) return Error.NotFound();
        var back = 0;
        // not where another account has filled the place since: a value of that kind on that day, or a training begun within half an hour
        foreach (var (table, same) in new[] { ("entries", "o.kind = r.kind and o.day = r.day"), ("workouts", "abs(extract(epoch from o.started_at - r.started_at)) < 1800") })
            back += await c.Tx.ExecAsync($"""
                update {table} r set deleted_at = null, undone_at = null, updated_by = $1, updated_at = now()
                where r.user_id = $1 and r.source = 'google' and r.deleted_at = any($2) and r.undone_at = r.deleted_at
                  and not exists (select 1 from {table} o where o.user_id = $1 and o.source = 'google' and o.deleted_at is null and o.google_account <> r.google_account and {same})
                """, c.Ct, c.UserId, rows[0]);
        await c.Tx.ExecAsync("update google_sync set binned = '{}' where user_id = $1", c.Ct, c.UserId);
        return back;
    }
}
