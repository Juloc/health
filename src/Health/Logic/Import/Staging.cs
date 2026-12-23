using System.Globalization;
using Base.Data;
using Health.AppleHealth;
using Health.Entries;
using Npgsql;
using NpgsqlTypes;

namespace Health.Import;

/// <summary>
/// The file in the database while it is read: every record that is kept goes into a temporary table of the worker's transaction (never a list in memory). <see cref="Rules"/> reads it back, ordered, and works out what the file
/// would bring; that goes into <c>import_items</c>. The statements here only store and order; no rule about values stands in SQL.
/// </summary>
internal static class Staging
{
    public static Task CreateAsync(SqlTx tx, CancellationToken ct) => tx.ExecAsync("""
        create temporary table import_raw (seq bigint not null, kind text not null, type text, at timestamptz not null, until timestamptz not null, day date not null, value numeric not null, value2 numeric, rank smallint not null, source text) on commit drop
        """, ct).AsTask();

    /// <summary>Reads the whole XML into the temporary table and returns the moment the export was made.</summary>
    public static async Task<DateTimeOffset?> CopyAsync(NpgsqlConnection connection, System.Xml.XmlReader xml, TimeZoneInfo zone, ImportLimits limits, CancellationToken ct)
    {
        await using var copy = await connection.BeginBinaryImportAsync("copy import_raw (seq, kind, type, at, until, day, value, value2, rank, source) from stdin (format binary)", ct);
        long count = 0;
        var exported = ExportReader.Read(xml, r =>
        {
            if (++count > limits.MaxRecords) throw new ImportRefused(ImportRefused.TooLarge);
            // sleep counts on the day of waking
            var day = Rules.Day(r.Kind == Kinds.Sleep ? r.Until : r.At, zone);
            copy.StartRow();
            copy.Write(count, NpgsqlDbType.Bigint);
            copy.Write(r.Kind, NpgsqlDbType.Text);
            if (r.Type is null) copy.WriteNull(); else copy.Write(r.Type, NpgsqlDbType.Text);
            copy.Write(r.At.ToUniversalTime(), NpgsqlDbType.TimestampTz);
            copy.Write(r.Until.ToUniversalTime(), NpgsqlDbType.TimestampTz);
            copy.Write(day, NpgsqlDbType.Date);
            copy.Write(r.Value, NpgsqlDbType.Numeric);
            if (r.Value2 is { } second) copy.Write(second, NpgsqlDbType.Numeric); else copy.WriteNull();
            copy.Write((short)r.Rank, NpgsqlDbType.Smallint);
            if (r.Source is null) copy.WriteNull(); else copy.Write(r.Source, NpgsqlDbType.Text);
        }, ct);
        await copy.CompleteAsync(ct);
        return exported;
    }

    /// <summary>One record as it is read back.</summary>
    internal sealed record Raw(string? Type, DateTimeOffset At, DateTimeOffset Until, DateOnly Day, decimal Value, decimal? Value2, int Rank, string? Source);

    /// <summary>
    /// The records of one kind, best device first (<paramref name="byTime"/>: earliest first). Records of one source with the same start and end are one: the later one in the file wins.
    /// </summary>
    public static async IAsyncEnumerable<Raw> ReadAsync(NpgsqlConnection connection, string kind, bool byTime, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        var order = byTime ? "at, until, source, seq" : "rank, source, at, until, seq";
        await using var command = new NpgsqlCommand($"select type, at, until, day, value, value2, rank, source from import_raw where kind = $1 order by {order}", connection);
        command.Parameters.Add(new NpgsqlParameter { Value = kind });
        // the driver's own 30 s would end the sort of a large file; the run's time limit and the transaction's bound it
        command.CommandTimeout = 0;
        await using var reader = await command.ExecuteReaderAsync(ct);
        Raw? held = null;
        while (await reader.ReadAsync(ct))
        {
            // rows that are buffered are given without a look at the token
            ct.ThrowIfCancellationRequested();
            var next = new Raw(reader.IsDBNull(0) ? null : reader.GetString(0), reader.GetFieldValue<DateTimeOffset>(1), reader.GetFieldValue<DateTimeOffset>(2), reader.GetFieldValue<DateOnly>(3),
                reader.GetDecimal(4), reader.IsDBNull(5) ? null : reader.GetDecimal(5), reader.GetInt16(6), reader.IsDBNull(7) ? null : reader.GetString(7));
            if (held is not null && (held.At != next.At || held.Until != next.Until || held.Source != next.Source)) yield return held;
            held = next;
        }
        if (held is not null) yield return held;
    }

    public static Task WriteAsync(SqlTx tx, Guid import, Guid person, IReadOnlyList<Item> items, CancellationToken ct) => tx.ExecAsync("""
        insert into import_items (import_id, user_id, kind, type, at, day, value, value2, distance_m, source_name, external_key)
        select $1, $2, t.* from unnest($3::text[], $4::text[], $5::timestamptz[], $6::date[], $7::numeric[], $8::numeric[], $9::int[], $10::text[], $11::text[]) as t
        on conflict do nothing
        """, ct, import, person,
        items.Select(i => i.Kind).ToArray(), items.Select(i => i.Type).ToArray(), items.Select(i => i.At.ToUniversalTime()).ToArray(), items.Select(i => i.Day).ToArray(),
        items.Select(i => i.Value).ToArray(), items.Select(i => i.Value2).ToArray(), items.Select(i => i.Distance).ToArray(), items.Select(i => i.Source).ToArray(), items.Select(i => i.Key).ToArray()).AsTask();

    public const string ItemColumns = "kind, type, at, day, value, value2, distance_m, source_name, external_key";

    public static Item Row(NpgsqlDataReader r) => new(r.GetString(0), r.IsDBNull(1) ? null : r.GetString(1), r.GetFieldValue<DateTimeOffset>(2), r.GetFieldValue<DateOnly>(3), r.GetDecimal(4),
        r.IsDBNull(5) ? null : r.GetDecimal(5), r.IsDBNull(6) ? null : r.GetInt32(6), r.IsDBNull(7) ? null : r.GetString(7), r.GetString(8));
}
