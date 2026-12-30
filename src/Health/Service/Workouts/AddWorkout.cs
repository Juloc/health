using Base.Core;
using Base.Service;
using Health.Entries;
using Health.Sealing;

namespace Health.Workouts;

/// <summary>
/// Records one training of the person, from the form or as a tool. The input checks itself first (FORM-02); a day or a time that is left out is now, in the person's own time zone. The statement names the owner (DATA-03).
/// The tool's undo is <see cref="DeleteWorkout"/>.
/// </summary>
[Tool(Main = true)]
public sealed class AddWorkout(Zones zones, RowSeal seal, TimeProvider? clock = null) : Service<WorkoutInput, Guid>
{
    public override ServiceInfo Info => new(Op.Write, Perms.Write) { Undo = typeof(DeleteWorkout), GoesOut = false };

    private DateTimeOffset Now => (clock ?? TimeProvider.System).GetUtcNow();

    protected override Error? Validate(WorkoutInput input) => input.Clean("UTC", Now).Check.Error;

    protected override async ValueTask<Result<Guid>> Run(Call<WorkoutInput> c)
    {
        var w = c.In.Clean(zones.For(c.Caller).Id, Now);
        var id = Ids.New();
        var part = new WorkoutPart(w.Minutes, w.Distance, w.Note.Length == 0 ? null : w.Note);
        await c.Tx.ExecAsync("insert into workouts (id, user_id, type, started_at, day, sealed, created_by, updated_by) values ($1, $2, $3, $4, $5, $6, $2, $2)",
            c.Ct, id, c.UserId, w.Type, w.At, w.Day, seal.Seal(Bindings.Workout(c.UserId, id), part));
        return id;
    }
}
