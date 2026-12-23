using Health.Sealing;
using Npgsql;

namespace Health.Workouts;

/// <summary>The columns every read of a training asks for, written once. Every read also says <c>deleted_at is null</c>: what is in the bin is not read (decision 484).</summary>
internal static class WorkoutColumns
{
    /// <summary>How much training of one week is opened and added up at most: far more than anybody does, so a strange import never makes a page slow.</summary>
    public const int WeekMost = 500;

    public const string List = "id, type, started_at, day, minutes, distance_m, note, version, created_at, updated_at, source, source_name, sealed";

    public static Func<NpgsqlDataReader, Workout> Row(RowSeal seal, Guid person) => r => Row(r, seal, person, 0);

    public static Workout Row(NpgsqlDataReader r, RowSeal seal, Guid person, int from)
    {
        var id = r.GetGuid(from);
        var part = seal.Read(r, from + 12, Bindings.Workout(person, id), r => new WorkoutPart(r.GetInt32(from + 4), r.IsDBNull(from + 5) ? null : r.GetInt32(from + 5),
            r.IsDBNull(from + 6) ? null : r.GetString(from + 6), r.IsDBNull(from + 11) ? null : r.GetString(from + 11)));
        return new(id, r.GetString(from + 1), r.GetFieldValue<DateTimeOffset>(from + 2), r.GetFieldValue<DateOnly>(from + 3), part?.Minutes ?? 0, part?.Distance, part?.Note ?? "",
            r.GetInt32(from + 7), r.GetFieldValue<DateTimeOffset>(from + 8), r.GetFieldValue<DateTimeOffset>(from + 9)) { Source = r.GetString(from + 10), SourceName = part?.Source, Unreadable = part is null };
    }

    /// <summary>The weekly goal in minutes, from a row whose first two columns are <c>sealed, target</c> of its goal row (both null without a goal).</summary>
    public static (int? Minutes, bool Unreadable) Goal(NpgsqlDataReader r, RowSeal seal, Guid person)
    {
        if (r.IsDBNull(0) && r.IsDBNull(1)) return (null, false);
        var part = seal.Read(r, 0, Bindings.Goal(person, WorkoutGoalInput.Key), static r => new GoalPart(r.GetDecimal(1)));
        return (part is null ? null : (int)part.Target, part is null);
    }
}
