using Health.Entries;

namespace Health.Import;

/// <summary>
/// "Is this item there already?", written once for the preview and for the taking. There is: a row of the person with the same identity (also in the bin); an identity the bin has removed after the person deleted it; and, for a
/// single value or a training, a row with the same kind (or type), minute and number, whatever its source. A row that only "undo the import" put in the bin, unchanged, does not count: the item brings it back.
/// The statements read <c>import_items i</c> and name the owner in <c>i.user_id</c> (DATA-03).
/// </summary>
internal static class Matching
{
    private static readonly string Counted = string.Join(", ", Kinds.All.Where(k => k.PerDay).Select(k => $"'{k.Key}'"));

    /// <summary>The row <paramref name="row"/> went to the bin by "undo the import" and nobody changed it.</summary>
    public static string Revivable(string row) => $"(coalesce({row}.deleted_at = {row}.undone_at, false) and not {row}.edited)";

    private const string Gone = "exists (select 1 from import_gone g where g.user_id = i.user_id and g.external_key = i.external_key)";

    public static readonly string Entry = $"""
        (exists (select 1 from entries e where e.user_id = i.user_id and e.external_key = i.external_key and not {Revivable("e")})
         or (i.kind not in ({Counted}) and exists (select 1 from entries e where e.user_id = i.user_id and e.kind = i.kind and e.at >= date_trunc('minute', i.at) and e.at < date_trunc('minute', i.at) + interval '1 minute'
             and e.value = i.value and e.value2 is not distinct from i.value2 and e.external_key is distinct from i.external_key and not {Revivable("e")}))
         or {Gone})
        """;

    public static readonly string Workout = $"""
        (exists (select 1 from workouts w where w.user_id = i.user_id and w.external_key = i.external_key and not {Revivable("w")})
         or exists (select 1 from workouts w where w.user_id = i.user_id and w.type = i.type and w.started_at >= date_trunc('minute', i.at) and w.started_at < date_trunc('minute', i.at) + interval '1 minute'
             and w.external_key is distinct from i.external_key and not {Revivable("w")})
         or {Gone})
        """;

    public static readonly string There = $"(case when i.kind = 'workout' then {Workout} else {Entry} end)";
}
