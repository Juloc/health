using System.Text.Json;
using Base.Core;
using Base.Service;
using Health.Entries;
using Health.Sealing;

namespace Health.Import;

/// <param name="Id">The import; left out: the newest one.</param>
public sealed record ImportQuery(Guid? Id = null);

/// <summary>
/// One import of the person: its state and, while it waits to be taken, per kind what is new and what is there already with a short line, the devices, some examples and the weight course; afterwards what was taken. The names of devices and apps come from the file, so the answer holds foreign text.
/// Every statement names the owner (DATA-03): another person's import is not found.
/// </summary>
[Tool]
public sealed class ReadImport(RowSeal seal) : Service<ImportQuery, ImportView>
{
    public override ServiceInfo Info => new(Op.Read, Perms.Read) { ForeignText = true };

    protected override async ValueTask<Result<ImportView>> Run(Call<ImportQuery> c)
    {
        var rows = await c.Sql.QueryAsync("""
            select id, state, error, started_at, finished_at, taken_at, undone_at, from_day, to_day, counts::text
            from imports where user_id = $1 and ($2::uuid is null or id = $2::uuid) order by started_at desc, id desc limit 1
            """, static r => (View: new ImportView(r.GetGuid(0), r.GetString(1), r.IsDBNull(2) ? null : r.GetString(2), r.GetFieldValue<DateTimeOffset>(3), Time(r, 4), Time(r, 5), Time(r, 6),
                r.IsDBNull(7) ? null : r.GetFieldValue<DateOnly>(7), r.IsDBNull(8) ? null : r.GetFieldValue<DateOnly>(8), [], [], [], []), Counts: r.IsDBNull(9) ? null : r.GetString(9)),
            c.Ct, c.UserId, c.In.Id);
        if (rows.Count != 1) return Error.NotFound();
        var (view, counts) = rows[0];
        if (view.State == ImportStates.Ready)
        {
            var staged = await c.Sql.QueryAsync($"select {Staging.ItemColumns} from import_items where import_id = $1 and user_id = $2", Staging.Row(seal, c.UserId, view.Id), c.Ct, view.Id, c.UserId);
            var items = staged.OfType<Item>().ToList();
            var matches = await Matching.OfAsync(c.Sql, seal, c.UserId, items, c.Ct);
            var kinds = Preview.KindsOf(matches);
            var from = kinds.Count > 0 ? kinds.Min(k => k.From) : null;
            var to = kinds.Count > 0 ? kinds.Max(k => k.To) : null;
            // the weight the person has, for the course beside the file's
            var person = c.UserId;
            var weights = await c.Sql.QueryAsync("select day, value, sealed, id from entries e where user_id = $1 and kind = $2 and deleted_at is null and day >= $3::date and day <= $4::date",
                r => (Day: r.GetFieldValue<DateOnly>(0), Part: seal.Read(r, 2, Bindings.Entry(person, r.GetGuid(3)), static r => new EntryPart(r.GetDecimal(1)))),
                c.Ct, c.UserId, Health.Entries.Kinds.Weight, from, to);
            var have = weights.Where(w => w.Part is not null).Select(w => (w.Day, w.Part!.Value)).ToList();
            var leftOut = staged.Count - items.Count + weights.Count - have.Count;
            seal.Report(leftOut);
            return view with
            {
                Kinds = kinds, From = from, To = to, LeftOut = leftOut,
                Devices = [.. items.Select(i => i.Source).OfType<string>().Distinct().Order(StringComparer.Ordinal).Take(Preview.DevicesShown)],
                Examples = Preview.Examples(matches), Weight = Preview.Weight(matches, have),
            };
        }
        return counts is null ? view : view with { Kinds = [.. JsonSerializer.Deserialize<Dictionary<string, int>>(counts)!.OrderBy(k => k.Key, StringComparer.Ordinal).Select(k => new ImportKind(k.Key, k.Value, 0, null, null, [], []))] };

        static DateTimeOffset? Time(Npgsql.NpgsqlDataReader r, int i) => r.IsDBNull(i) ? null : r.GetFieldValue<DateTimeOffset>(i);
    }
}
