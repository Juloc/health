using Npgsql;

namespace Health.Workouts;

/// <summary>The columns every read of a training asks for, written once. Every read also says <c>deleted_at is null</c>: what is in the bin is not read (decision 484).</summary>
internal static class WorkoutColumns
{
    public const string List = "id, type, started_at, day, minutes, distance_m, note, version, created_at, updated_at, source, source_name";

    public static Workout Row(NpgsqlDataReader r) => Row(r, 0);

    public static Workout Row(NpgsqlDataReader r, int from) =>
        new(r.GetGuid(from), r.GetString(from + 1), r.GetFieldValue<DateTimeOffset>(from + 2), r.GetFieldValue<DateOnly>(from + 3), r.GetInt32(from + 4), r.IsDBNull(from + 5) ? null : r.GetInt32(from + 5),
            r.IsDBNull(from + 6) ? "" : r.GetString(from + 6), r.GetInt32(from + 7), r.GetFieldValue<DateTimeOffset>(from + 8), r.GetFieldValue<DateTimeOffset>(from + 9)) { Source = r.GetString(from + 10), SourceName = r.IsDBNull(from + 11) ? null : r.GetString(from + 11) };
}
