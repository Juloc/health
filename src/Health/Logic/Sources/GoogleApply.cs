using Base.Core;
using Base.Data;
using Health.Entries;
using Health.Import;
using Health.Sealing;
using Npgsql;

namespace Health.Sources;

/// <summary>What one reading made of a person's rows.</summary>
internal sealed record GoogleChanges(int Added, int Changed, int Removed, int Unreadable)
{
    public static GoogleChanges None { get; } = new(0, 0, 0, 0);

    public static GoogleChanges operator +(GoogleChanges a, GoogleChanges b) => new(a.Added + b.Added, a.Changed + b.Changed, a.Removed + b.Removed, a.Unreadable + b.Unreadable);
}

/// <summary>
/// Brings one reading of one kind into the person's rows, in the caller's transaction. Every statement names the owner (DATA-03).
/// <list type="bullet">
/// <item>A value the app holds under the same identity is updated when Google changed it, unless the person changed it.</item>
/// <item>A new one is added unless it is there already (<see cref="Matching"/>: the same minute and number, or a training of the same type and minute) or the person deleted it.</item>
/// <item>With <paramref name="remove"/> a fetched value of these days that Google no longer holds goes to the bin; only when every point was understood. It is marked as moved by the app, so it comes back when Google has it again.</item>
/// <item>A value the person deleted stays deleted. A row whose sealed part cannot be opened is never written over, never removed and counts as nothing.</item>
/// <item>Every row carries the number of the account it came from. Only rows of the account that is connected are changed or removed; where a former account has a value of the kind on that day, or a training of that time, this one adds nothing.</item>
/// <item>A training is not added beside one of the same time that the person typed or changed (the person's one wins), or beside one of the same type from the Apple file.</item>
/// </list>
/// </summary>
internal static class GoogleApply
{
    private sealed record Held(Guid Id, string? Type, DateTimeOffset At, DateOnly Day, decimal? Value, int? Distance, string? Source, string? Note, string Key, bool Deleted, bool ByApp, bool Edited, bool Unreadable);

    public static async Task<GoogleChanges> RunAsync(SqlTx tx, RowSeal seal, Guid person, int account, string kind, GoogleReading reading, (DateOnly From, DateOnly To)? remove, DateTimeOffset now, CancellationToken ct)
    {
        var training = kind == GoogleKinds.Workout;
        var removed = 0;
        var unreadable = 0;

        // first what is gone, so a value that only got a new identity can come in again
        if (remove is { } days && reading.Complete)
        {
            var sql = training
                ? "select id, type, started_at, day, sealed, minutes, distance_m, source_name, external_key, deleted_at, undone_at, edited from workouts where user_id = $1 and source = 'google' and google_account = $5 and day >= $2 and day <= $3 and deleted_at is null and not edited and not (external_key = any($4)) for update"
                : "select id, null::text, at, day, sealed, value, null::int, source_name, external_key, deleted_at, undone_at, edited from entries where user_id = $1 and source = 'google' and google_account = $5 and kind = $6 and day >= $2 and day <= $3 and deleted_at is null and not edited and not (external_key = any($4)) for update";
            object?[] args = training ? [person, days.From, days.To, reading.Seen.ToArray(), account] : [person, days.From, days.To, reading.Seen.ToArray(), account, kind];
            var gone = await tx.QueryAsync(sql, Row(seal, person, training), ct, args);
            unreadable += gone.Count(h => h.Unreadable);
            var ids = gone.Where(h => !h.Unreadable).Select(h => h.Id).ToArray();
            if (ids.Length > 0)
                removed = await tx.ExecAsync($"update {Table(training)} set deleted_at = $3, undone_at = $3, updated_by = $1 where user_id = $1 and id = any($2)", ct, person, ids, now);
        }

        if (reading.Items.Count == 0) return new(0, 0, removed, unreadable);
        var keys = reading.Items.Select(i => i.Key).ToArray();
        var held = (await tx.QueryAsync(training
                ? "select id, type, started_at, day, sealed, minutes, distance_m, source_name, external_key, deleted_at, undone_at, edited from workouts where user_id = $1 and external_key = any($2) for update"
                : "select id, null::text, at, day, sealed, value, null::int, source_name, external_key, deleted_at, undone_at, edited from entries where user_id = $1 and external_key = any($2) for update",
            Row(seal, person, training), ct, person, keys)).ToDictionary(h => h.Key, StringComparer.Ordinal);

        var beside = await BesideAsync(tx, seal, person, account, kind, reading.Items, ct);
        var changed = 0;
        var added = 0;
        // the values of a whole day have no moment of their own: it moves with every reading and is not a change
        var timed = training || kind is Kinds.Weight or Kinds.Sleep;
        var fresh = new List<GoogleItem>();
        foreach (var item in reading.Items)
        {
            if (!held.TryGetValue(item.Key, out var row)) { fresh.Add(item); continue; }
            if (row.Edited || (row.Deleted && !row.ByApp) || (row.Deleted && beside(item.Day, item.At, item.Value, item.Type))) continue;
            if (row.Unreadable) { unreadable++; continue; }
            var same = row.Value == item.Value && row.Distance == item.Distance && row.Source == item.Source && row.Day == item.Day && row.Type == item.Type && (!timed || row.At == item.At.ToUniversalTime());
            if (same && !row.Deleted) continue;
            var sealedPart = training
                ? seal.Seal(Bindings.Workout(person, row.Id), new WorkoutPart((int)item.Value, item.Distance, row.Note, item.Source))
                : seal.Seal(Bindings.Entry(person, row.Id), new EntryPart(item.Value, Note: row.Note, Source: item.Source));
            var at = !timed && !row.Deleted && row.Value == item.Value ? row.At : item.At;
            var set = training ? "type = $5, started_at = $3, minutes = null, distance_m = null" : "at = $3, value = null, value2 = null";
            var args = new List<object?> { row.Id, person, at.ToUniversalTime(), item.Day };
            if (training) args.Add(item.Type);
            args.Add(sealedPart);
            var count = await tx.ExecAsync($"update {Table(training)} set {set}, day = $4, sealed = ${args.Count}, note = null, source_name = null, deleted_at = null, undone_at = null, updated_at = now(), updated_by = $2 where id = $1 and user_id = $2 and not edited", ct, [.. args]);
            if (row.Deleted) added += count; else changed += count;
        }

        var matches = await Matching.OfAsync(tx, seal, person, [.. fresh.Select(i => new Item(i.Kind, i.Type, i.At, i.Day, i.Value, null, i.Distance, i.Source, i.Key))], ct);
        foreach (var match in matches.Where(m => !m.There && m.Back is null))
        {
            var item = match.Item;
            if (beside(item.Day, item.At, item.Value, item.Type)) continue;
            var id = Ids.New();
            added += training
                ? await tx.ExecAsync("""
                    insert into workouts (id, user_id, type, started_at, day, sealed, source, external_key, google_account, created_by, updated_by)
                    values ($1, $2, $3, $4, $5, $6, 'google', $7, $8, $2, $2) on conflict (user_id, external_key) where external_key is not null do nothing
                    """, ct, id, person, item.Type, item.At.ToUniversalTime(), item.Day, seal.Seal(Bindings.Workout(person, id), new WorkoutPart((int)item.Value, item.Distance, Source: item.Source)), item.Key, account)
                : await tx.ExecAsync("""
                    insert into entries (id, user_id, kind, at, day, sealed, source, external_key, google_account, created_by, updated_by)
                    values ($1, $2, $3, $4, $5, $6, 'google', $7, $8, $2, $2) on conflict (user_id, external_key) where external_key is not null do nothing
                    """, ct, id, person, item.Kind, item.At.ToUniversalTime(), item.Day, seal.Seal(Bindings.Entry(person, id), new EntryPart(item.Value, Source: item.Source)), item.Key, account);
        }
        return new(added, changed, removed, unreadable);
    }

    // whether an item would stand beside what is there for good: a value of the kind on its day from a former account; a training of its time from a former account, one the person typed or changed, or one of its type from the Apple file
    private static async Task<Func<DateOnly, DateTimeOffset, decimal, string?, bool>> BesideAsync(SqlTx tx, RowSeal seal, Guid person, int account, string kind, IReadOnlyList<GoogleItem> items, CancellationToken ct)
    {
        DateOnly from = items.Min(i => i.Day), to = items.Max(i => i.Day);
        if (kind != GoogleKinds.Workout)
        {
            var days = (await tx.QueryAsync("select day from entries where user_id = $1 and source = 'google' and google_account <> $2 and kind = $3 and deleted_at is null and day >= $4 and day <= $5",
                static r => r.GetFieldValue<DateOnly>(0), ct, person, account, kind, from, to)).ToHashSet();
            return (day, _, _, _) => days.Contains(day);
        }
        var row = Row(seal, person, training: true);
        var trainings = await tx.QueryAsync("""
            select id, type, started_at, day, sealed, minutes, distance_m, source_name, external_key, deleted_at, undone_at, edited, source, google_account
            from workouts where user_id = $1 and deleted_at is null and day >= $2 and day <= $3
            """, r => (Held: row(r), Source: r.GetString(12), Account: r.IsDBNull(13) ? (int?)null : r.GetInt32(13)), ct, person, from.AddDays(-1), to.AddDays(1));
        var others = trainings.Where(t => !(t.Source == "google" && t.Account == account && !t.Held.Edited)).ToList();
        return (_, at, minutes, type) => others.Any(t => (t.Source != "apple" || t.Held.Edited || t.Held.Type == type) && Beside(at, minutes, t.Held));
    }

    // whether the two stretches share time; a row that cannot be opened has no length
    private static bool Beside(DateTimeOffset at, decimal minutes, Held row) => at < row.At.AddMinutes((double)(row.Value ?? 0m)) && row.At < at.AddMinutes((double)minutes);

    private static string Table(bool training) => training ? "workouts" : "entries";

    // id, type, moment, day, sealed, number, distance, source, identity, deleted, moved by the app, edited
    private static Func<NpgsqlDataReader, Held> Row(RowSeal seal, Guid person, bool training) => r =>
    {
        var id = r.GetGuid(0);
        decimal? value = null;
        int? distance = null;
        string? source = null, note = null;
        bool unreadable;
        if (training)
        {
            var part = seal.Read(r, 4, Bindings.Workout(person, id), static r => new WorkoutPart(r.GetInt32(5), r.IsDBNull(6) ? null : r.GetInt32(6), Source: r.IsDBNull(7) ? null : r.GetString(7)));
            (value, distance, source, note, unreadable) = (part?.Minutes, part?.Distance, part?.Source, part?.Note, part is null);
        }
        else
        {
            var part = seal.Read(r, 4, Bindings.Entry(person, id), static r => new EntryPart(r.GetDecimal(5), Source: r.IsDBNull(7) ? null : r.GetString(7)));
            (value, source, note, unreadable) = (part?.Value, part?.Source, part?.Note, part is null);
        }
        DateTimeOffset? deleted = r.IsDBNull(9) ? null : r.GetFieldValue<DateTimeOffset>(9), undone = r.IsDBNull(10) ? null : r.GetFieldValue<DateTimeOffset>(10);
        // a row typed by hand has no identity
        return new Held(id, r.IsDBNull(1) ? null : r.GetString(1), r.GetFieldValue<DateTimeOffset>(2).ToUniversalTime(), r.GetFieldValue<DateOnly>(3), value, distance, source, note, r.IsDBNull(8) ? "" : r.GetString(8),
            deleted is not null, deleted is not null && deleted == undone, r.GetBoolean(11), unreadable);
    };
}
