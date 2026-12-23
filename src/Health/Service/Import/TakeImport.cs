using System.Text.Json;
using Base.Core;
using Base.Service;
using Health.Entries;

namespace Health.Import;

/// <param name="Id">The import that waits.</param>
/// <param name="Kinds">The kinds to take (<c>workout</c> is the training); left out: all of them. What is not taken is dropped with the run.</param>
public sealed record TakeRequest(Guid Id, IReadOnlyList<string>? Kinds = null);

/// <summary>
/// Takes over what a read file would bring of the chosen kinds: only what is new (<see cref="Matching"/>), so the same file a second time adds nothing. A row that "undo the import" had put in the bin comes back. Returns the rows
/// taken per kind. Every statement names the owner (DATA-03).
/// </summary>
[NoTool("the person says what of their file is taken, on the page that shows it")]
public sealed class TakeImport(TimeProvider? clock = null) : Service<TakeRequest, IReadOnlyDictionary<string, int>>
{
    public override ServiceInfo Info => new(Op.Write, Perms.Write);

    protected override Error? Validate(TakeRequest input) =>
        input.Kinds is { } chosen && (chosen.Count == 0 || chosen.Any(k => k != Item.Workout && Health.Entries.Kinds.Find(k) is null)) ? Error.Invalid("invalid", "This kind does not exist.") : null;

    protected override async ValueTask<Result<IReadOnlyDictionary<string, int>>> Run(Call<TakeRequest> c)
    {
        var (id, chosen) = (c.In.Id, c.In.Kinds);
        var open = await c.Tx.QueryAsync("select id from imports where id = $1 and user_id = $2 and state = 'ready' for update", static r => r.GetGuid(0), c.Ct, id, c.UserId);
        if (open.Count != 1) return Error.NotFound();

        var items = await c.Tx.QueryAsync($"select {Staging.ItemColumns} from import_items where import_id = $1 and user_id = $2", Staging.Row, c.Ct, id, c.UserId);
        var matches = await Matching.OfAsync(c.Tx, c.UserId, [.. items.Where(i => chosen is null || chosen.Contains(i.Kind))], c.Ct);
        var taken = matches.Where(m => !m.There).ToList();

        foreach (var training in new[] { false, true })
        {
            var mine = taken.Where(m => (m.Item.Kind == Item.Workout) == training).ToList();
            var back = mine.Where(m => m.Back is not null).ToList();
            var added = mine.Where(m => m.Back is null).ToList();
            if (back.Count > 0)
            {
                var (table, set) = training ? ("workouts", "started_at = t.at, day = t.day, minutes = t.value::int, distance_m = t.distance") : ("entries", "at = t.at, day = t.day, value = t.value, value2 = t.value2");
                await c.Tx.ExecAsync($"""
                    update {table} r set deleted_at = null, undone_at = null, import_id = $1, source_name = t.source, {set}, updated_at = now(), updated_by = $2
                    from unnest($3::uuid[], $4::timestamptz[], $5::date[], $6::numeric[], $7::numeric[], $8::int[], $9::text[]) as t(id, at, day, value, value2, distance, source)
                    where r.id = t.id and r.user_id = $2
                    """, c.Ct, id, c.UserId, back.Select(m => m.Back!.Value).ToArray(), back.Select(m => m.Item.At.ToUniversalTime()).ToArray(), back.Select(m => m.Item.Day).ToArray(),
                    back.Select(m => m.Item.Value).ToArray(), back.Select(m => m.Item.Value2).ToArray(), back.Select(m => m.Item.Distance).ToArray(), back.Select(m => m.Item.Source).ToArray());
            }
            if (added.Count == 0) continue;
            var insert = training
                ? """
                  insert into workouts (id, user_id, type, started_at, day, minutes, distance_m, source, source_name, external_key, import_id, created_by, updated_by)
                  select t.id, $2, t.type, t.at, t.day, t.value::int, t.distance, 'apple', t.source, t.key, $1, $2, $2
                  """
                : """
                  insert into entries (id, user_id, kind, at, day, value, value2, source, source_name, external_key, import_id, created_by, updated_by)
                  select t.id, $2, t.kind, t.at, t.day, t.value, t.value2, 'apple', t.source, t.key, $1, $2, $2
                  """;
            await c.Tx.ExecAsync($"""
                {insert}
                from unnest($3::uuid[], $4::text[], $5::text[], $6::timestamptz[], $7::date[], $8::numeric[], $9::numeric[], $10::int[], $11::text[], $12::text[]) as t(id, kind, type, at, day, value, value2, distance, source, key)
                """, c.Ct, id, c.UserId, added.Select(_ => Ids.New()).ToArray(), added.Select(m => m.Item.Kind).ToArray(), added.Select(m => m.Item.Type).ToArray(),
                added.Select(m => m.Item.At.ToUniversalTime()).ToArray(), added.Select(m => m.Item.Day).ToArray(), added.Select(m => m.Item.Value).ToArray(), added.Select(m => m.Item.Value2).ToArray(),
                added.Select(m => m.Item.Distance).ToArray(), added.Select(m => m.Item.Source).ToArray(), added.Select(m => m.Item.Key).ToArray());
        }

        var counts = new SortedDictionary<string, int>(taken.GroupBy(m => m.Item.Kind).ToDictionary(g => g.Key, g => g.Count()), StringComparer.Ordinal);
        DateOnly? from = taken.Count > 0 ? taken.Min(m => m.Item.Day) : null, to = taken.Count > 0 ? taken.Max(m => m.Item.Day) : null;
        await c.Tx.ExecAsync("delete from import_items where import_id = $1 and user_id = $2", c.Ct, id, c.UserId);
        await c.Tx.ExecAsync("update imports set state = 'taken', taken_at = $3, counts = $4::jsonb, from_day = $5, to_day = $6, updated_at = now(), updated_by = $2 where id = $1 and user_id = $2",
            c.Ct, id, c.UserId, (clock ?? TimeProvider.System).GetUtcNow(), JsonSerializer.Serialize(counts), from, to);
        return counts;
    }
}
