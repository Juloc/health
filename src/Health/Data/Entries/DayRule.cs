namespace Health.Entries;

/// <summary>
/// The one rule for the kinds with one value a day (the counted kinds steps and water, the night's sleep and the resting pulse): several sources may be stored for a day, ONE of them counts, hand before google before apple, so no sum
/// is ever doubled and no night stands twice. Every read that lists or sums entries says <see cref="Counts"/>. The text is made from the catalogue alone; nothing a person typed is in it.
/// </summary>
public static class DayRule
{
    private static readonly string Counted = string.Join(", ", Kinds.All.Where(k => k.PerDay || k.Key is Kinds.Sleep or Kinds.Pulse).Select(k => $"'{k.Key}'"));

    private static string Rank(string column) => $"case {column} when 'hand' then 0 when 'google' then 1 else 2 end";

    /// <summary>The SQL condition "this row of <c>entries</c> counts", for the table's alias <paramref name="row"/>.</summary>
    public static string Counts(string row) =>
        $"({row}.kind not in ({Counted}) or not exists (select 1 from entries other where other.user_id = {row}.user_id and other.kind = {row}.kind and other.day = {row}.day and other.deleted_at is null and {Rank("other.source")} < {Rank(row + ".source")}))";
}
