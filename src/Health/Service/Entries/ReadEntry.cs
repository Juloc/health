using Base.Core;
using Base.Service;

namespace Health.Entries;

/// <summary>One entry of the person, for the question before a delete. Another person's entry, and one that is not there, are the same answer: not found (DATA-03). The statement names the owner.</summary>
[NoTool("health's tools are a later slice")]
public sealed class ReadEntry : Service<Guid, EntryRow>
{
    public override ServiceInfo Info => new(Op.Read, Perms.Read);

    protected override async ValueTask<Result<EntryRow>> Run(Call<Guid> c)
    {
        var rows = await c.Sql.QueryAsync($"select {EntryColumns.List} from entries where id = $1 and user_id = $2", EntryColumns.Row, c.Ct, c.In, c.UserId);
        return rows.Count == 1 ? rows[0] : Error.NotFound();
    }
}
