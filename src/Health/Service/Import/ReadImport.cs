using System.Text.Json;
using Base.Core;
using Base.Service;
using Health.Entries;

namespace Health.Import;

/// <param name="Id">The import; left out: the newest one.</param>
public sealed record ImportQuery(Guid? Id = null);

/// <summary>
/// One import of the person: its state and, per kind, what is new and what is there already (while it waits to be taken), or what was taken. The names of devices and apps come from the file, so the answer holds foreign text.
/// Every statement names the owner (DATA-03): another person's import is not found.
/// </summary>
[Tool]
public sealed class ReadImport : Service<ImportQuery, ImportView>
{
    public const int SourcesShown = 10;

    public override ServiceInfo Info => new(Op.Read, Perms.Read) { ForeignText = true };

    protected override async ValueTask<Result<ImportView>> Run(Call<ImportQuery> c)
    {
        var rows = await c.Sql.QueryAsync("""
            select id, state, error, started_at, finished_at, taken_at, undone_at, from_day, to_day, counts::text
            from imports where user_id = $1 and ($2::uuid is null or id = $2::uuid) order by started_at desc, id desc limit 1
            """, static r => (View: new ImportView(r.GetGuid(0), r.GetString(1), r.IsDBNull(2) ? null : r.GetString(2), r.GetFieldValue<DateTimeOffset>(3), Time(r, 4), Time(r, 5), Time(r, 6),
                r.IsDBNull(7) ? null : r.GetFieldValue<DateOnly>(7), r.IsDBNull(8) ? null : r.GetFieldValue<DateOnly>(8), []), Counts: r.IsDBNull(9) ? null : r.GetString(9)),
            c.Ct, c.UserId, c.In.Id);
        if (rows.Count != 1) return Error.NotFound();
        var (view, counts) = rows[0];
        if (view.State == ImportStates.Ready)
        {
            var kinds = await c.Sql.QueryAsync($"""
                select i.kind, count(*) filter (where not {Matching.There})::int, count(*) filter (where {Matching.There})::int, min(i.day), max(i.day),
                  coalesce((array_agg(distinct i.source_name) filter (where i.source_name is not null))[1:{SourcesShown}], array[]::text[])
                from import_items i where i.import_id = $1 and i.user_id = $2 group by i.kind order by i.kind
                """, static r => new ImportKind(r.GetString(0), r.GetInt32(1), r.GetInt32(2), r.GetFieldValue<DateOnly>(3), r.GetFieldValue<DateOnly>(4), r.GetFieldValue<string[]>(5)), c.Ct, view.Id, c.UserId);
            return view with { Kinds = kinds, From = kinds.Count > 0 ? kinds.Min(k => k.From) : null, To = kinds.Count > 0 ? kinds.Max(k => k.To) : null };
        }
        return counts is null ? view : view with { Kinds = [.. JsonSerializer.Deserialize<Dictionary<string, int>>(counts)!.OrderBy(k => k.Key, StringComparer.Ordinal).Select(k => new ImportKind(k.Key, k.Value, 0, null, null, []))] };

        static DateTimeOffset? Time(Npgsql.NpgsqlDataReader r, int i) => r.IsDBNull(i) ? null : r.GetFieldValue<DateTimeOffset>(i);
    }
}
