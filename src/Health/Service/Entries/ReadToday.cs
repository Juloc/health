using Base.Core;
using Base.Service;

namespace Health.Entries;

/// <summary>
/// What Heute shows: for each kind the person has, its newest entry and the values of its last seven entries for the spark, in the order of the catalogue. ONE statement: a lateral read along the index (user, kind, at desc), seven rows per kind at most,
/// so the page stays at one trip however many entries there are. The statement names the owner (DATA-03); a kind with no entry of the person is not in the answer.
/// </summary>
[Tool(Main = true)]
public sealed class ReadToday : Service<None, IReadOnlyList<KindToday>>
{
    public const int SparkValues = 7;

    public override ServiceInfo Info => new(Op.Read, Perms.Read);

    protected override async ValueTask<Result<IReadOnlyList<KindToday>>> Run(Call<None> c)
    {
        var rows = await c.Sql.QueryAsync($"""
            select e.id, e.kind, e.at, e.day, e.value, e.value2, e.source, e.note, e.created_at, e.updated_at, e.created_by, e.updated_by
            from unnest($2::text[]) with ordinality as k(kind, ord)
            cross join lateral (select {EntryColumns.List} from entries where user_id = $1 and kind = k.kind and deleted_at is null order by at desc limit {SparkValues}) e
            order by k.ord, e.at desc
            """, EntryColumns.Row, c.Ct, c.UserId, Kinds.Keys.ToArray());
        var result = new List<KindToday>();
        foreach (var kind in Kinds.All)
        {
            var mine = rows.Where(r => r.Kind == kind.Key).ToList();       // newest first
            if (mine.Count == 0) continue;
            result.Add(new KindToday(kind, mine[0], [.. mine.AsEnumerable().Reverse().Select(r => (double)r.Value)]));
        }
        return result;
    }
}
