using System.Globalization;
using Base.Data;
using Health.AppleHealth;
using Health.Entries;
using Health.Sealing;
using Npgsql;
using NpgsqlTypes;

namespace Health.Import;

/// <summary>
/// The file in the database while it is read: every record that is kept goes into a temporary table of the worker's transaction (never a list in memory). <see cref="Rules"/> reads it back, ordered, and works out what the file
/// would bring; that goes into <c>import_items</c>. The statements here only store and order; no rule about values stands in SQL.
/// <para>
/// A temporary table can reach the disk of the database, so the values of a record are sealed there too, and the name of a device never goes in: the database holds a number for it, and the names stay in the memory of the run.
/// </para>
/// </summary>
internal sealed class Staging(RowSeal seal, Guid person, Guid import)
{
    // far more devices and apps than a file of one person names; the names are held in memory
    private const int MaxSources = 10_000;

    private readonly Dictionary<string, int> _numbers = new(StringComparer.Ordinal);
    private readonly List<string> _names = [];       // the name of the number n is at n - 1

    public Task CreateAsync(SqlTx tx, CancellationToken ct) => tx.ExecAsync("""
        create temporary table import_raw (seq bigint not null, kind text not null, type text, at timestamptz not null, until timestamptz not null, day date not null, sealed text not null, rank smallint not null, source_no int) on commit drop
        """, ct).AsTask();

    /// <summary>Reads the whole XML into the temporary table and returns the moment the export was made.</summary>
    public async Task<DateTimeOffset?> CopyAsync(NpgsqlConnection connection, System.Xml.XmlReader xml, TimeZoneInfo zone, ImportLimits limits, CancellationToken ct)
    {
        await using var copy = await connection.BeginBinaryImportAsync("copy import_raw (seq, kind, type, at, until, day, sealed, rank, source_no) from stdin (format binary)", ct);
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
            copy.Write(seal.Seal(Bindings.Raw(person, import, count), new RawPart(r.Value, r.Value2)), NpgsqlDbType.Text);
            copy.Write((short)r.Rank, NpgsqlDbType.Smallint);
            if (r.Source is null) copy.WriteNull(); else copy.Write(Number(r.Source), NpgsqlDbType.Integer);
        }, ct);
        await copy.CompleteAsync(ct);
        return exported;
    }

    private int Number(string source)
    {
        if (_numbers.TryGetValue(source, out var number)) return number;
        if (_names.Count >= MaxSources) throw new ImportRefused(ImportRefused.TooLarge);
        _names.Add(source);
        return _numbers[source] = _names.Count;
    }

    /// <summary>One record as it is read back.</summary>
    internal sealed record Raw(string? Type, DateTimeOffset At, DateTimeOffset Until, DateOnly Day, decimal Value, decimal? Value2, int Rank, string? Source);

    /// <summary>
    /// The records of one kind, best device first (<paramref name="byTime"/>: earliest first). Records of one source with the same start and end are one: the later one in the file wins.
    /// </summary>
    public async IAsyncEnumerable<Raw> ReadAsync(NpgsqlConnection connection, string kind, bool byTime, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        // the order by the names of the devices, without the names: the place of each number
        var places = new int[_names.Count];
        var sorted = Enumerable.Range(1, _names.Count).OrderBy(n => _names[n - 1], StringComparer.Ordinal).ToList();
        for (var i = 0; i < sorted.Count; i++) places[sorted[i] - 1] = i;
        var order = byTime ? "at, until, ($2::int[])[source_no], seq" : "rank, ($2::int[])[source_no], at, until, seq";
        await using var command = new NpgsqlCommand($"select type, at, until, day, sealed, seq, rank, source_no from import_raw where kind = $1 order by {order}", connection);
        command.Parameters.Add(new NpgsqlParameter { Value = kind });
        command.Parameters.Add(new NpgsqlParameter { Value = places });
        // the driver's own 30 s would end the sort of a large file; the run's time limit and the transaction's bound it
        command.CommandTimeout = 0;
        await using var reader = await command.ExecuteReaderAsync(ct);
        Raw? held = null;
        while (await reader.ReadAsync(ct))
        {
            // rows that are buffered are given without a look at the token
            ct.ThrowIfCancellationRequested();
            var part = seal.Open<RawPart>(Bindings.Raw(person, import, reader.GetInt64(5)), reader.GetString(4)) ?? throw new ImportRefused(ImportRefused.Failed);
            var next = new Raw(reader.IsDBNull(0) ? null : reader.GetString(0), reader.GetFieldValue<DateTimeOffset>(1), reader.GetFieldValue<DateTimeOffset>(2), reader.GetFieldValue<DateOnly>(3),
                part.Value, part.Value2, reader.GetInt16(6), reader.IsDBNull(7) ? null : _names[reader.GetInt32(7) - 1]);
            if (held is not null && (held.At != next.At || held.Until != next.Until || held.Source != next.Source)) yield return held;
            held = next;
        }
        if (held is not null) yield return held;
    }

    // the sealed texts of a whole large file at once would be most of the memory the server has
    public const int WriteBatch = 5000;

    public async Task WriteAsync(SqlTx tx, IReadOnlyList<Item> items, CancellationToken ct)
    {
        foreach (var part in items.Chunk(WriteBatch))
            await tx.ExecAsync("""
                insert into import_items (import_id, user_id, kind, type, at, day, external_key, sealed)
                select $1, $2, t.* from unnest($3::text[], $4::text[], $5::timestamptz[], $6::date[], $7::text[], $8::text[]) as t
                on conflict do nothing
                """, ct, import, person,
                part.Select(i => i.Kind).ToArray(), part.Select(i => i.Type).ToArray(), part.Select(i => i.At.ToUniversalTime()).ToArray(), part.Select(i => i.Day).ToArray(),
                part.Select(i => i.Key).ToArray(), part.Select(i => seal.Seal(Bindings.Item(person, import, i.Key), new ItemPart(i.Value, i.Value2, i.Distance, i.Source))).ToArray());
    }

    public const string ItemColumns = "kind, type, at, day, value, value2, distance_m, source_name, external_key, sealed";

    /// <summary>How a staged item of the run is read and opened; null when it cannot be.</summary>
    public static Func<NpgsqlDataReader, Item?> Row(RowSeal seal, Guid person, Guid import) => r =>
    {
        var key = r.GetString(8);
        var part = seal.Read(r, 9, Bindings.Item(person, import, key), static r => new ItemPart(r.GetDecimal(4),
            r.IsDBNull(5) ? null : r.GetDecimal(5), r.IsDBNull(6) ? null : r.GetInt32(6), r.IsDBNull(7) ? null : r.GetString(7)));
        return part is null ? null : new Item(r.GetString(0), r.IsDBNull(1) ? null : r.GetString(1), r.GetFieldValue<DateTimeOffset>(2), r.GetFieldValue<DateOnly>(3), part.Value, part.Value2, part.Distance, part.Source, key);
    };
}
