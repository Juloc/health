using System.Globalization;
using Base.Core;
using Base.Service;

namespace Health.Entries;

/// <param name="Id">The entry.</param>
/// <param name="Value">The new value; left out: it stays.</param>
/// <param name="Value2">The new lower value of blood pressure; left out: it stays.</param>
/// <param name="Date">The new local day (yyyy-MM-dd); left out: it stays.</param>
/// <param name="Time">The new local time (HH:mm); left out: it stays.</param>
/// <param name="Note">The new note; an empty text clears it, left out: it stays.</param>
public sealed record EntryChange(Guid Id, string? Value = null, string? Value2 = null, string? Date = null, string? Time = null, string? Note = null);

/// <summary>
/// Changes the value, the time or the note of one of the person's entries; what is not given stays. The kind never changes (a weight does not become a pulse): the person deletes and adds. The entry is read first (the statement names the owner and
/// leaves out the bin, DATA-03), so another person's entry and one that is gone are not found; the merged input then checks itself like a new one (FORM-02). It overwrites what was there and keeps no earlier state (the base's undo takes an id alone, which cannot hold the old values), so a tool call of it always asks.
/// </summary>
[Tool]
public sealed class UpdateEntry(Zones zones) : Service<EntryChange, None>
{
    public override ServiceInfo Info => new(Op.Write, Perms.Write) { Danger = Danger.Dangerous };

    protected override async ValueTask<Result<None>> Run(Call<EntryChange> c)
    {
        var rows = await c.Tx.QueryAsync($"select {EntryColumns.List} from entries where id = $1 and user_id = $2 and deleted_at is null for update", EntryColumns.Row, c.Ct, c.In.Id, c.UserId);
        if (rows.Count != 1) return Error.NotFound();
        var old = rows[0];
        var (date, time) = EntryInput.Local(old.At, zones.For(c.Caller).Id);
        var merged = new EntryInput(old.Kind, c.In.Value ?? Plain(old.Value), c.In.Value2 ?? (old.Value2 is { } second ? Plain(second) : null), c.In.Date ?? date, c.In.Time ?? time, c.In.Note ?? old.Note);
        var e = merged.Clean(zones.For(c.Caller).Id);
        if (e.Check.Error is { } problem) return problem;
        await c.Tx.ExecAsync("update entries set at = $3, day = $4, value = $5, value2 = $6, note = $7, edited = edited or external_key is not null, updated_at = now(), updated_by = $2 where id = $1 and user_id = $2 and deleted_at is null",
            c.Ct, c.In.Id, c.UserId, e.At, e.Day, e.Value, e.Value2, e.Note.Length == 0 ? null : e.Note);
        return new None();
    }

    private static string Plain(decimal v) => v.ToString(CultureInfo.InvariantCulture);
}
