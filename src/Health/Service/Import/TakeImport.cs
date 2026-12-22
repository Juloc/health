using System.Text.Json;
using Base.Core;
using Base.Service;
using Health.Entries;

namespace Health.Import;

/// <summary>
/// Takes over what a read file would bring: only what is new (<see cref="Matching"/>), so the same file a second time adds nothing. A row that "undo the import" had put in the bin comes back. Returns the rows taken per kind.
/// Every statement names the owner (DATA-03).
/// </summary>
[NoTool("the person says what of their file is taken, on the page that shows it")]
public sealed class TakeImport(TimeProvider? clock = null) : Service<Guid, IReadOnlyDictionary<string, int>>
{
    public override ServiceInfo Info => new(Op.Write, Perms.Write);

    protected override async ValueTask<Result<IReadOnlyDictionary<string, int>>> Run(Call<Guid> c)
    {
        var open = await c.Tx.QueryAsync("select id from imports where id = $1 and user_id = $2 and state = 'ready' for update", static r => r.GetGuid(0), c.Ct, c.In, c.UserId);
        if (open.Count != 1) return Error.NotFound();
        var now = (clock ?? TimeProvider.System).GetUtcNow();

        // first what comes back from the bin, then what is new: after the first step the returned rows are "there"
        var entriesBack = $"""
            update entries e set deleted_at = null, undone_at = null, import_id = $1, at = i.at, day = i.day, value = i.value, value2 = i.value2, source_name = i.source_name, updated_at = now(), updated_by = $2
            from import_items i where i.import_id = $1 and i.user_id = $2 and i.kind <> 'workout' and e.user_id = $2 and e.external_key = i.external_key and {Matching.Revivable("e")}
            returning e.kind, e.day
            """;
        var workoutsBack = $"""
            update workouts w set deleted_at = null, undone_at = null, import_id = $1, started_at = i.at, day = i.day, minutes = i.minutes, distance_m = i.distance_m, source_name = i.source_name, updated_at = now(), updated_by = $2
            from import_items i where i.import_id = $1 and i.user_id = $2 and i.kind = 'workout' and w.user_id = $2 and w.external_key = i.external_key and {Matching.Revivable("w")}
            returning 'workout'::text as kind, w.day
            """;
        var entriesNew = $"""
            insert into entries (id, user_id, kind, at, day, value, value2, source, source_name, external_key, import_id, created_by, updated_by)
            select gen_random_uuid(), $2, i.kind, i.at, i.day, i.value, i.value2, 'apple', i.source_name, i.external_key, $1, $2, $2
            from import_items i where i.import_id = $1 and i.user_id = $2 and i.kind <> 'workout' and not {Matching.Entry}
            on conflict (user_id, external_key) where external_key is not null do nothing
            returning kind, day
            """;
        var workoutsNew = $"""
            insert into workouts (id, user_id, type, started_at, day, minutes, distance_m, source, source_name, external_key, import_id, created_by, updated_by)
            select gen_random_uuid(), $2, i.type, i.at, i.day, i.minutes, i.distance_m, 'apple', i.source_name, i.external_key, $1, $2, $2
            from import_items i where i.import_id = $1 and i.user_id = $2 and i.kind = 'workout' and not {Matching.Workout}
            on conflict (user_id, external_key) where external_key is not null do nothing
            returning 'workout'::text as kind, day
            """;
        var counts = new SortedDictionary<string, int>(StringComparer.Ordinal);
        DateOnly? from = null, to = null;
        foreach (var statement in new[] { entriesBack, workoutsBack, entriesNew, workoutsNew })
        {
            var rows = await c.Tx.QueryAsync($"with done as ({statement}) select kind, count(*)::int, min(day), max(day) from done group by kind",
                static r => (Kind: r.GetString(0), Count: r.GetInt32(1), From: r.GetFieldValue<DateOnly>(2), To: r.GetFieldValue<DateOnly>(3)), c.Ct, c.In, c.UserId);
            foreach (var row in rows)
            {
                counts[row.Kind] = counts.GetValueOrDefault(row.Kind) + row.Count;
                if (from is null || row.From < from) from = row.From;
                if (to is null || row.To > to) to = row.To;
            }
        }
        await c.Tx.ExecAsync("delete from import_items where import_id = $1 and user_id = $2", c.Ct, c.In, c.UserId);
        await c.Tx.ExecAsync("update imports set state = 'taken', taken_at = $3, counts = $4::jsonb, from_day = $5, to_day = $6, updated_at = now(), updated_by = $2 where id = $1 and user_id = $2",
            c.Ct, c.In, c.UserId, now, JsonSerializer.Serialize(counts), from, to);
        return counts;
    }
}
