using Base.Core;
using Base.Service;
using Health.Entries;

namespace Health.Workouts;

/// <summary>One training of the person. Another person's, one in the bin and one that is not there are the same answer: not found (DATA-03).</summary>
[NoTool("list_workouts gives the same")]
public sealed class ReadWorkout : Service<Guid, Workout>
{
    public override ServiceInfo Info => new(Op.Read, Perms.Read);

    protected override async ValueTask<Result<Workout>> Run(Call<Guid> c)
    {
        var rows = await c.Sql.QueryAsync($"select {WorkoutColumns.List} from workouts where id = $1 and user_id = $2 and deleted_at is null", WorkoutColumns.Row, c.Ct, c.In, c.UserId);
        return rows.Count == 1 ? rows[0] : Error.NotFound();
    }
}
