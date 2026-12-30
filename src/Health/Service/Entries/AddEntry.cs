using Base.Core;
using Base.Service;
using Health.Sealing;

namespace Health.Entries;

/// <summary>
/// Records one body value of the person (one call, one transaction), from the form or as a tool. The input checks itself before anything is asked of the database (<see cref="EntryInput"/>), so every wrong field is named at once (FORM-02);
/// a day or a time that is left out is now, in the person's own time zone. The statement names the owner (DATA-03). The source is always <c>hand</c> here; an import or an account writes its own services later.
/// The tool's undo is <see cref="DeleteEntry"/> (it takes the id this answers with).
/// </summary>
[Tool(Main = true)]
public sealed class AddEntry(Zones zones, RowSeal seal, TimeProvider? clock = null) : Service<EntryInput, Guid>
{
    public override ServiceInfo Info => new(Op.Write, Perms.Write) { Undo = typeof(DeleteEntry), GoesOut = false };

    private DateTimeOffset Now => (clock ?? TimeProvider.System).GetUtcNow();

    protected override Error? Validate(EntryInput input) => input.Clean("UTC", Now).Check.Error;

    protected override async ValueTask<Result<Guid>> Run(Call<EntryInput> c)
    {
        var e = c.In.Clean(zones.For(c.Caller).Id, Now);
        var id = Ids.New();
        var part = new EntryPart(e.Value, e.Value2, e.Note.Length == 0 ? null : e.Note);
        await c.Tx.ExecAsync("insert into entries (id, user_id, kind, at, day, sealed, source, created_by, updated_by) values ($1, $2, $3, $4, $5, $6, 'hand', $2, $2)",
            c.Ct, id, c.UserId, e.Kind, e.At, e.Day, seal.Seal(Bindings.Entry(c.UserId, id), part));
        return id;
    }
}
