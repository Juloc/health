using Base.Core;
using Base.Service;
using Health.Entries;
using Health.Sealing;

namespace Health.Medicines;

/// <summary>One medicine of the person. Another person's, one in the bin and one that is not there are the same answer: not found (DATA-03).</summary>
[NoTool("list_medications gives the same")]
public sealed class ReadMedication(RowSeal seal) : Service<Guid, Medicine>
{
    public override ServiceInfo Info => new(Op.Read, Perms.Read);

    protected override async ValueTask<Result<Medicine>> Run(Call<Guid> c)
    {
        var row = MedicineColumns.Row(seal, c.UserId);
        var rows = await c.Sql.QueryAsync($"select {MedicineColumns.List}, created_at, updated_at from medicines where id = $1 and user_id = $2 and deleted_at is null",
            r => row(r) with { CreatedAt = r.GetFieldValue<DateTimeOffset>(10), UpdatedAt = r.GetFieldValue<DateTimeOffset>(11) }, c.Ct, c.In, c.UserId);
        seal.Report(rows.Count(m => m.Unreadable));
        return rows.Count == 1 ? rows[0] : Error.NotFound();
    }
}
