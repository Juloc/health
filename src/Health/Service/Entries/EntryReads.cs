using Npgsql;

namespace Health.Entries;

/// <summary>The columns every read of an entry asks for, and how a row is made of them, so no service writes the list twice.</summary>
internal static class EntryColumns
{
    public const string List = "id, kind, at, day, value, value2, source, note";

    public static EntryRow Row(NpgsqlDataReader r) =>
        new(r.GetGuid(0), r.GetString(1), r.GetFieldValue<DateTimeOffset>(2), r.GetFieldValue<DateOnly>(3), r.GetDecimal(4), r.IsDBNull(5) ? null : r.GetDecimal(5), r.GetString(6), r.IsDBNull(7) ? "" : r.GetString(7));
}
