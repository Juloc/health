using Base.Core;
using Base.Service;
using Health.Sealing;

namespace Health.Entries;

/// <summary>One entry of the person, with when and by whom it was made and changed. Another person's entry, one in the bin, and one that is not there are the same answer: not found (DATA-03). The statement names the owner.</summary>
[Tool]
public sealed class ReadEntry(RowSeal seal) : Service<Guid, EntryRow>
{
    public override ServiceInfo Info => new(Op.Read, Perms.Read);

    protected override async ValueTask<Result<EntryRow>> Run(Call<Guid> c)
    {
        var rows = await c.Sql.QueryAsync($"select {EntryColumns.List} from entries where id = $1 and user_id = $2 and deleted_at is null", EntryColumns.Row(seal, c.UserId), c.Ct, c.In, c.UserId);
        seal.Report(rows.Count(r => r.Unreadable));
        return rows.Count == 1 ? rows[0] : Error.NotFound();
    }
}
