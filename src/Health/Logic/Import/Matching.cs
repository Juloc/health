using Base.Data;
using Health.Entries;
using Health.Sealing;
using Npgsql;

namespace Health.Import;

/// <summary>What an item of a file is to what the person has: new, there already, or a row that "undo the import" put in the bin and that the item brings back (<see cref="Back"/>, with its id).</summary>
internal sealed record Match(Item Item, bool There, Guid? Back);

/// <summary>
/// "Is this item there already?", written once for the preview and for the taking, and in code so no statement compares values. There is: a row of the person with the same identity (also in the bin); an identity the bin has
/// removed after the person deleted it; and, for a single value or a training, a row with the same kind (or type), minute and number, whatever its source. A row that only "undo the import" put in the bin, unchanged, does not
/// count: the item brings it back. Every statement names the owner (DATA-03).
/// </summary>
internal static class Matching
{
    private sealed record Row(Guid Id, string Kind, DateTimeOffset At, string? Key, bool Revivable);

    private static long Minute(DateTimeOffset at) => at.UtcTicks / TimeSpan.TicksPerMinute;

    /// <summary>Whether two stretches of training share time. One without a length (its row cannot be opened) is only a moment.</summary>
    public static bool Shares(DateTimeOffset at, decimal minutes, DateTimeOffset other, decimal otherMinutes) => at < other.AddMinutes((double)otherMinutes) && other < at.AddMinutes((double)minutes);

    public static async Task<List<Match>> OfAsync(ISqlRead sql, RowSeal seal, Guid person, IReadOnlyList<Item> items, CancellationToken ct)
    {
        if (items.Count == 0) return [];
        var keys = items.Select(i => i.Key).ToArray();
        var from = items.Min(i => i.At).ToUniversalTime().AddMinutes(-1);
        var to = items.Max(i => i.At).ToUniversalTime().AddMinutes(1);

        // id, kind or type, moment, identity, and "only undo put it in the bin"
        static Row Read(NpgsqlDataReader r)
        {
            DateTimeOffset? Time(int i) => r.IsDBNull(i) ? null : r.GetFieldValue<DateTimeOffset>(i);
            var deleted = Time(4);
            return new Row(r.GetGuid(0), r.GetString(1), r.GetFieldValue<DateTimeOffset>(2), r.IsDBNull(3) ? null : r.GetString(3), deleted is not null && deleted == Time(5) && !r.GetBoolean(6));
        }

        object?[] args = [person, keys, from, to];
        var entries = await sql.QueryAsync("select id, kind, at, external_key, deleted_at, undone_at, edited from entries where user_id = $1 and (external_key = any($2) or at between $3 and $4)", Read, ct, args);
        var workouts = await sql.QueryAsync("select id, type, started_at, external_key, deleted_at, undone_at, edited from workouts where user_id = $1 and (external_key = any($2) or started_at between $3 and $4)", Read, ct, args);
        var gone = (await sql.QueryAsync("select external_key from import_gone where user_id = $1 and external_key = any($2)", static r => r.GetString(0), ct, person, keys)).ToHashSet(StringComparer.Ordinal);

        var byKey = entries.Concat(workouts).Where(r => r.Key is not null).ToDictionary(r => r.Key!, StringComparer.Ordinal);
        var values = entries.Where(r => !r.Revivable).ToLookup(r => (r.Kind, Minute(r.At)));
        var trainings = workouts.Where(r => !r.Revivable).ToLookup(r => (r.Kind, Minute(r.At)));

        // a single value is the same only when the number is too; the number is sealed, so it is fetched only for the rows whose kind and minute meet an item no identity has answered
        bool Compared(Item i) => !byKey.ContainsKey(i.Key) && !gone.Contains(i.Key) && i.Kind != Item.Workout && Kinds.Find(i.Kind)!.PerDay == false;
        var meet = items.Where(Compared).SelectMany(i => values[(i.Kind, Minute(i.At))]).Select(r => r.Id).Distinct().ToArray();
        var numbers = new Dictionary<Guid, EntryPart>();
        if (meet.Length > 0)
            foreach (var (id, part) in await sql.QueryAsync("select id, sealed, value, value2 from entries where user_id = $1 and id = any($2)",
                r => (r.GetGuid(0), seal.Read(r, 1, Bindings.Entry(person, r.GetGuid(0)), static r => new EntryPart(r.GetDecimal(2), r.IsDBNull(3) ? null : r.GetDecimal(3)))), ct, person, meet))
                if (part is not null) numbers[id] = part;       // one that cannot be opened is not "the same"

        return [.. items.Select(i =>
        {
            if (byKey.TryGetValue(i.Key, out var same)) return same.Revivable ? new Match(i, false, same.Id) : new Match(i, true, null);
            var there = gone.Contains(i.Key) || (i.Kind == Item.Workout
                ? trainings[(i.Type!, Minute(i.At))].Any()
                : Compared(i) && values[(i.Kind, Minute(i.At))].Any(r => numbers.TryGetValue(r.Id, out var p) && p.Value == i.Value && p.Value2 == i.Value2));
            return new Match(i, there, null);
        })];
    }
}
