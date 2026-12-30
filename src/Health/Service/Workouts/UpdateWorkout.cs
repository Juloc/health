using System.Globalization;
using Base.Core;
using Base.Service;
using Health.Entries;
using Health.Sealing;

namespace Health.Workouts;

/// <param name="Id">The training.</param>
/// <param name="Type">The new type; left out: it stays.</param>
/// <param name="Minutes">The new minutes; left out: they stay.</param>
/// <param name="Km">The new distance in kilometres; an empty text clears it, left out: it stays.</param>
/// <param name="Date">The new local day (yyyy-MM-dd); left out: it stays.</param>
/// <param name="Time">The new local time (HH:mm); left out: it stays.</param>
/// <param name="Note">The new note; an empty text clears it, left out: it stays.</param>
public sealed record WorkoutChange(Guid Id, string? Type = null, string? Minutes = null, string? Km = null, string? Date = null, string? Time = null, string? Note = null);

/// <summary>
/// Changes one of the person's training; what is not given stays. It is read first (the statement names the owner and leaves out the bin, DATA-03), the merged input then checks itself like a new one (FORM-02). Each change counts the version up.
/// It overwrites what was there and keeps no earlier state (the base's undo takes an id alone, which cannot hold the old values), so a tool call of it always asks.
/// </summary>
[Tool]
public sealed class UpdateWorkout(Zones zones, RowSeal seal) : Service<WorkoutChange, None>
{
    public override ServiceInfo Info => new(Op.Write, Perms.Write) { Danger = Danger.Dangerous, GoesOut = false };

    protected override async ValueTask<Result<None>> Run(Call<WorkoutChange> c)
    {
        var rows = await c.Tx.QueryAsync($"select {WorkoutColumns.List} from workouts where id = $1 and user_id = $2 and deleted_at is null for update", WorkoutColumns.Row(seal, c.UserId), c.Ct, c.In.Id, c.UserId);
        if (rows.Count != 1) return Error.NotFound();
        var old = rows[0];
        // what cannot be opened is never written over: with the right key it is still there
        if (old.Unreadable) return Error.Conflict("value.unreadable", "This training cannot be read, so it is not changed.");
        var zone = zones.For(c.Caller).Id;
        var (date, time) = EntryInput.Local(old.At, zone);
        var w = new WorkoutInput(c.In.Type ?? old.Type, c.In.Minutes ?? old.Minutes.ToString(CultureInfo.InvariantCulture), c.In.Km ?? Km(old.Distance),
            c.In.Date ?? date, c.In.Time ?? time, c.In.Note ?? old.Note).Clean(zone);
        if (w.Check.Error is { } problem) return problem;
        var part = new WorkoutPart(w.Minutes, w.Distance, w.Note.Length == 0 ? null : w.Note, old.SourceName);
        await c.Tx.ExecAsync("update workouts set type = $3, started_at = $4, day = $5, sealed = $6, minutes = null, distance_m = null, note = null, source_name = null, edited = edited or external_key is not null, version = version + 1, updated_at = now(), updated_by = $2 where id = $1 and user_id = $2 and deleted_at is null",
            c.Ct, c.In.Id, c.UserId, w.Type, w.At, w.Day, seal.Seal(Bindings.Workout(c.UserId, c.In.Id), part));
        return new None();
    }

    /// <summary>A stored distance as the form takes it back: kilometres with a point (<c>5.2</c>), empty for none.</summary>
    internal static string Km(int? metres) => metres is { } m ? (m / 1000m).ToString("0.###", CultureInfo.InvariantCulture) : "";
}
