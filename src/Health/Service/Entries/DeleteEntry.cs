using Base.Core;
using Base.Service;

namespace Health.Entries;

/// <summary>
/// Deletes an entry of the person. The statement names the owner (DATA-03): another person's entry is not found and stays. The page asks first (a plain question; base's bin and its undo toast need a column the table does not have, and a value of
/// the body is not something a "bin" should keep for 30 days against the person's wish).
/// </summary>
[NoTool("health's tools are a later slice")]
public sealed class DeleteEntry : Service<Guid, None>
{
    public override ServiceInfo Info => new(Op.Write, Perms.Write);

    protected override async ValueTask<Result<None>> Run(Call<Guid> c)
    {
        var n = await c.Tx.ExecAsync("delete from entries where id = $1 and user_id = $2", c.Ct, c.In, c.UserId);
        return n == 1 ? new None() : Error.NotFound();
    }
}
