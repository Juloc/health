using Base.Core;
using Base.Service;

namespace Health.Entries;

/// <summary>
/// Writes one body value of the person (one call, one transaction). The input checks itself before anything is asked of the database (<see cref="EntryInput"/>), so every wrong field is named at once (FORM-02). The statement names the owner (DATA-03).
/// The source is always <c>hand</c> here; an import or an account writes its own services later.
/// </summary>
[NoTool("health's tools are a later slice (read tools only, off by default; docs/PLAN.md, slice 7)")]
public sealed class CreateEntry : Service<EntryInput, Guid>
{
    public override ServiceInfo Info => new(Op.Write, Perms.Write);

    protected override Error? Validate(EntryInput input) => input.Clean().Check.Error;

    protected override async ValueTask<Result<Guid>> Run(Call<EntryInput> c)
    {
        var e = c.In.Clean();
        var id = Ids.New();
        await c.Tx.ExecAsync("insert into entries (id, user_id, kind, at, day, value, value2, source, note) values ($1, $2, $3, $4, $5, $6, $7, 'hand', $8)",
            c.Ct, id, c.UserId, e.Kind, e.At, e.Day, e.Value, e.Value2, e.Note.Length == 0 ? null : e.Note);
        return id;
    }
}
