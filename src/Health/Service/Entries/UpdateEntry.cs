using System.Globalization;
using Base.Core;
using Base.Service;
using Health.Sealing;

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
public sealed class UpdateEntry(Zones zones, RowSeal seal) : Service<EntryChange, None>
{
    public override ServiceInfo Info => new(Op.Write, Perms.Write) { Danger = Danger.Dangerous, GoesOut = false };

    protected override async ValueTask<Result<None>> Run(Call<EntryChange> c)
    {
        var rows = await c.Tx.QueryAsync($"select {EntryColumns.List} from entries where id = $1 and user_id = $2 and deleted_at is null for update", EntryColumns.Row(seal, c.UserId), c.Ct, c.In.Id, c.UserId);
        if (rows.Count != 1) return Error.NotFound();
        var old = rows[0];
        // what cannot be opened is never written over: with the right key it is still there
        if (old.Unreadable) return Error.Conflict("value.unreadable", "This value cannot be read, so it is not changed.");
        var (date, time) = EntryInput.Local(old.At, zones.For(c.Caller).Id);
        var merged = new EntryInput(old.Kind, c.In.Value ?? Plain(old.Value), c.In.Value2 ?? (old.Value2 is { } second ? Plain(second) : null), c.In.Date ?? date, c.In.Time ?? time, c.In.Note ?? old.Note);
        var e = merged.Clean(zones.For(c.Caller).Id);
        if (e.Check.Error is { } problem) return problem;
        var part = new EntryPart(e.Value, e.Value2, e.Note.Length == 0 ? null : e.Note, old.SourceName);
        await c.Tx.ExecAsync("update entries set at = $3, day = $4, sealed = $5, value = null, value2 = null, note = null, source_name = null, edited = edited or external_key is not null, updated_at = now(), updated_by = $2 where id = $1 and user_id = $2 and deleted_at is null",
            c.Ct, c.In.Id, c.UserId, e.At, e.Day, seal.Seal(Bindings.Entry(c.UserId, c.In.Id), part));
        return new None();
    }

    private static string Plain(decimal v) => v.ToString(CultureInfo.InvariantCulture);
}
