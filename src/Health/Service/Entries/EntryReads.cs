using Health.Sealing;
using Npgsql;

namespace Health.Entries;

/// <summary>The columns every read of an entry asks for, and how a row is made of them, so no service writes the list twice. Every read also says <c>deleted_at is null</c>: what is in the bin is not read (decision 484).</summary>
internal static class EntryColumns
{
    public const string List = "id, kind, at, day, value, value2, source, note, created_at, updated_at, created_by, updated_by, source_name, sealed";

    private static EntryPart Plain(NpgsqlDataReader r) =>
        new(r.GetDecimal(4), r.IsDBNull(5) ? null : r.GetDecimal(5), r.IsDBNull(7) ? null : r.GetString(7), r.IsDBNull(12) ? null : r.GetString(12));

    /// <summary>How a row of the person is read and opened.</summary>
    public static Func<NpgsqlDataReader, EntryRow> Row(RowSeal seal, Guid person) => r =>
    {
        var id = r.GetGuid(0);
        var part = seal.Read(r, 13, Bindings.Entry(person, id), Plain);
        return new EntryRow(id, r.GetString(1), r.GetFieldValue<DateTimeOffset>(2), r.GetFieldValue<DateOnly>(3), part?.Value ?? 0m, part?.Value2, r.GetString(6), part?.Note ?? "",
            r.GetFieldValue<DateTimeOffset>(8), r.GetFieldValue<DateTimeOffset>(9), r.IsDBNull(10) ? null : r.GetGuid(10), r.IsDBNull(11) ? null : r.GetGuid(11)) { SourceName = part?.Source, Unreadable = part is null };
    };
}
