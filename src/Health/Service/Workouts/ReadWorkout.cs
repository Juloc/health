using Base.Core;
using Base.Service;
using Health.Entries;
using Health.Sealing;

namespace Health.Workouts;

/// <summary>One training of the person. Another person's, one in the bin and one that is not there are the same answer: not found (DATA-03).</summary>
[NoTool("list_workouts gives the same")]
public sealed class ReadWorkout(RowSeal seal) : Service<Guid, Workout>
{
    public override ServiceInfo Info => new(Op.Read, Perms.Read);

    protected override async ValueTask<Result<Workout>> Run(Call<Guid> c)
    {
        var rows = await c.Sql.QueryAsync($"select {WorkoutColumns.List} from workouts where id = $1 and user_id = $2 and deleted_at is null", WorkoutColumns.Row(seal, c.UserId), c.Ct, c.In, c.UserId);
        seal.Report(rows.Count(r => r.Unreadable));
        return rows.Count == 1 ? rows[0] : Error.NotFound();
    }
}
