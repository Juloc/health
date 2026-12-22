using Base.Core;
using Base.Service;
using Health.Entries;

namespace Health.Routines;

/// <summary>One routine of the person. Another person's, one in the bin and one that is not there are the same answer: not found (DATA-03).</summary>
[NoTool("list_routines gives the same")]
public sealed class ReadRoutine : Service<Guid, Routine>
{
    public override ServiceInfo Info => new(Op.Read, Perms.Read);

    protected override async ValueTask<Result<Routine>> Run(Call<Guid> c)
    {
        var rows = await c.Sql.QueryAsync($"select {RoutineColumns.List}, created_at, updated_at from routines where id = $1 and user_id = $2 and deleted_at is null",
            static r => RoutineColumns.Row(r) with { CreatedAt = r.GetFieldValue<DateTimeOffset>(5), UpdatedAt = r.GetFieldValue<DateTimeOffset>(6) }, c.Ct, c.In, c.UserId);
        return rows.Count == 1 ? rows[0] : Error.NotFound();
    }
}
