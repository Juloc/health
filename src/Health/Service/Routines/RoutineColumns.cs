using Npgsql;

namespace Health.Routines;

/// <summary>The columns every read of a routine asks for, written once.</summary>
internal static class RoutineColumns
{
    public const string List = "id, name, weekdays, per_week, active";

    public static Routine Row(NpgsqlDataReader r) => new(r.GetGuid(0), r.GetString(1), r.IsDBNull(2) ? [] : Week.Days(r.GetInt16(2)), r.IsDBNull(3) ? null : r.GetInt16(3), r.GetBoolean(4));
}
