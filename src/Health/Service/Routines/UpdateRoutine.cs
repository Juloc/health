using Base.Core;
using Base.Service;
using Health.Entries;

namespace Health.Routines;

/// <param name="Id">The routine.</param>
/// <param name="Name">The new name; left out: it stays.</param>
/// <param name="Days">The new weekdays (1 is Monday), instead of a number per week; left out: they stay.</param>
/// <param name="PerWeek">The new number per week, instead of weekdays; left out: it stays.</param>
/// <param name="Active">False pauses the routine, true takes it up again; left out: it stays.</param>
public sealed record RoutineChange(Guid Id, string? Name = null, int[]? Days = null, int? PerWeek = null, bool? Active = null);

/// <summary>
/// Changes a routine of the person; what is not given stays, and the ticks stay. The routine is read first (the statement names the owner and leaves out the bin, DATA-03); the merged input then checks itself like a new one (FORM-02).
/// It overwrites what was there and keeps no earlier state (the base's undo takes an id alone, which cannot hold the old values), so a tool call of it always asks.
/// </summary>
[Tool]
public sealed class UpdateRoutine : Service<RoutineChange, None>
{
    public override ServiceInfo Info => new(Op.Write, Perms.Write) { Danger = Danger.Dangerous, GoesOut = false };

    protected override async ValueTask<Result<None>> Run(Call<RoutineChange> c)
    {
        var rows = await c.Tx.QueryAsync($"select {RoutineColumns.List} from routines where id = $1 and user_id = $2 and deleted_at is null for update", RoutineColumns.Row, c.Ct, c.In.Id, c.UserId);
        if (rows.Count != 1) return Error.NotFound();
        var old = rows[0];
        var given = c.In.Days is not null || c.In.PerWeek is not null;
        var merged = new RoutineInput(c.In.Name ?? old.Name, given ? c.In.Days : old.Days, given ? c.In.PerWeek : old.PerWeek).Clean();
        if (merged.Check.Error is { } problem) return problem;
        await c.Tx.ExecAsync("update routines set name = $3, weekdays = $4, per_week = $5, active = $6, updated_at = now(), updated_by = $2 where id = $1 and user_id = $2 and deleted_at is null",
            c.Ct, c.In.Id, c.UserId, merged.Name, merged.PerWeek is null ? Week.Mask(merged.Days) : null, (short?)merged.PerWeek, c.In.Active ?? old.Active);
        return new None();
    }
}
