using Base.Core;
using Base.Service;
using Health.Entries;

namespace Health.Import;

/// <summary>Drops an import that is being read or waits to be taken, with its file and what was read. The statements name the owner (DATA-03).</summary>
[NoTool("the person started the run with a file of their device and ends it there")]
public sealed class CancelImport(ImportFiles files) : Service<Guid, None>
{
    public override ServiceInfo Info => new(Op.Write, Perms.Write);

    protected override async ValueTask<Result<None>> Run(Call<Guid> c)
    {
        if (await c.Tx.ExecAsync("update imports set state = 'cancelled', updated_at = now(), updated_by = $2 where id = $1 and user_id = $2 and state in ('reading', 'ready')", c.Ct, c.In, c.UserId) != 1) return Error.NotFound();
        await c.Tx.ExecAsync("delete from import_items where import_id = $1 and user_id = $2", c.Ct, c.In, c.UserId);
        files.Delete(c.In);
        return new None();
    }
}
