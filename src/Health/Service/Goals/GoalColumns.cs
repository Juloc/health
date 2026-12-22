using Npgsql;

namespace Health.Goals;

/// <summary>The columns every read of a goal asks for, written once.</summary>
internal static class GoalColumns
{
    public const string List = "kind, direction, target, target2";

    public static Goal Row(NpgsqlDataReader r) => new(r.GetString(0), r.GetString(1), r.GetDecimal(2), r.IsDBNull(3) ? null : r.GetDecimal(3));
}
