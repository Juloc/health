using System.Globalization;
using Base.Data;
using Health.AppleHealth;
using Health.Entries;
using Npgsql;
using NpgsqlTypes;

namespace Health.Import;

/// <summary>
/// The file in the database while it is read: every record that is kept goes into a temporary table of the worker's transaction (never a list in memory), then what the file would bring is worked out from it into <c>import_items</c>.
/// The rules: one value for the same kind, minute and number; steps count one device per stretch of time (watch before phone before other apps), then one total a day; water is summed a day; sleep is one value on the day of waking,
/// segments less than three hours apart belonging together. The day the export was made is not complete, so its steps and water are left for a later file.
/// </summary>
internal static class Staging
{
    public static readonly TimeSpan NightGap = TimeSpan.FromHours(3);

    public static Task CreateAsync(SqlTx tx, CancellationToken ct) => tx.ExecAsync("""
        create temporary table import_raw (kind text not null, type text, at timestamptz not null, until timestamptz not null, day date not null, value numeric not null, value2 numeric, rank smallint not null, source text) on commit drop
        """, ct).AsTask();

    /// <summary>Reads the whole XML into the temporary table and returns the moment the export was made.</summary>
    public static async Task<DateTimeOffset?> CopyAsync(NpgsqlConnection connection, System.Xml.XmlReader xml, TimeZoneInfo zone, ImportLimits limits, CancellationToken ct)
    {
        await using var copy = await connection.BeginBinaryImportAsync("copy import_raw (kind, type, at, until, day, value, value2, rank, source) from stdin (format binary)", ct);
        var count = 0;
        var exported = ExportReader.Read(xml, r =>
        {
            if (++count > limits.MaxRecords) throw new ImportRefused(ImportRefused.TooLarge);
            // sleep counts on the day of waking
            var day = Day(r.Kind == Kinds.Sleep ? r.Until : r.At, zone);
            copy.StartRow();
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

    private static DateOnly Day(DateTimeOffset at, TimeZoneInfo zone) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(at, zone).DateTime);

    private const string Minute = "to_char(date_trunc('minute', at at time zone 'utc'), 'YYYYMMDDHH24MI')";

    private const string Into = "insert into import_items (import_id, user_id, kind, type, at, day, value, value2, minutes, distance_m, source_name, external_key)";

    public static async Task CollectAsync(SqlTx tx, NpgsqlConnection connection, Guid import, Guid person, TimeZoneInfo zone, DateTimeOffset? exported, CancellationToken ct)
    {
        await tx.ExecAsync($"""
            {Into}
            select distinct on (key) $1, $2, kind, null, at, day, value, null, null, null, source, key
            from (select *, 'apple:' || kind || ':' || {Minute} || ':' || value::text as key from import_raw where kind in ('{Kinds.Weight}', '{Kinds.Pulse}')) r
            order by key, rank, source
            """, ct, import, person);
        // the same two records stand inside the Correlation and at the top level: once
        await tx.ExecAsync($"""
            {Into}
            select distinct on (key) $1, $2, '{Kinds.BloodPressure}', null, at, day, value, value2, null, null, source, key
            from (select s.at, s.day, s.value, d.value as value2, s.source, s.rank, 'apple:{Kinds.BloodPressure}:' || to_char(date_trunc('minute', s.at at time zone 'utc'), 'YYYYMMDDHH24MI') || ':' || s.value::text || '/' || d.value::text as key
                  from (select distinct at, day, value, rank, source from import_raw where kind = 'sys') s
                  join (select distinct at, value, source from import_raw where kind = 'dia') d on d.at = s.at and d.source is not distinct from s.source) r
            order by key, rank, source
            """, ct, import, person);
        await tx.ExecAsync($"""
            {Into}
            select $1, $2, 'workout', type, at, day, null, null, value::int, value2::int, source, key
            from (select distinct on (key) * from (select *, 'apple:workout:' || type || ':' || {Minute} as key from import_raw where kind = 'workout') r order by key, rank, source) w
            """, ct, import, person);

        var last = exported is { } made ? Day(made, zone) : (DateOnly?)null;
        await tx.ExecAsync($"""
            {Into}
            select $1, $2, '{Kinds.Water}', null, max(at), day, round(sum(value), 1), null, null, null, (array_agg(source order by rank, source))[1], 'apple:{Kinds.Water}:' || to_char(day, 'YYYY-MM-DD')
            from (select distinct on (date_trunc('minute', at), value) * from import_raw where kind = '{Kinds.Water}' order by date_trunc('minute', at), value, rank, source) r
            where $3::date is null or day < $3::date
            group by day having round(sum(value), 1) between 0.1 and {Kinds.Find(Kinds.Water)!.Max.ToString(CultureInfo.InvariantCulture)}
            """, ct, import, person, last);

        await InsertAsync(tx, import, person, Kinds.Steps, await StepsAsync(connection, last, ct), ct);
        await InsertAsync(tx, import, person, Kinds.Sleep, await SleepAsync(connection, zone, ct), ct);
    }

    private sealed record Total(DateOnly Day, DateTimeOffset At, decimal Value, string? Source);

    // ordered by device, the best first: each counts only the share of its records that no better device covers
    private static async Task<List<Total>> StepsAsync(NpgsqlConnection connection, DateOnly? last, CancellationToken ct)
    {
        var days = new Dictionary<DateOnly, (decimal Value, DateTimeOffset At, string? Source)>();
        var covered = new Coverage();
        var mine = new List<(long, long)>();
        (short, string?) device = default;
        await using var command = new NpgsqlCommand($"select distinct rank, source, at, until, value, day from import_raw where kind = '{Kinds.Steps}' order by rank, source, at, until", connection);
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            var next = (reader.GetInt16(0), reader.IsDBNull(1) ? null : reader.GetString(1));
            if (next != device) { covered.Add(mine); mine = []; device = next; }
            var at = reader.GetFieldValue<DateTimeOffset>(2);
            var until = reader.GetFieldValue<DateTimeOffset>(3);
            var day = reader.GetFieldValue<DateOnly>(5);
            mine.Add((at.UtcTicks, until.UtcTicks));
            var share = reader.GetDecimal(4) * covered.Free(at.UtcTicks, until.UtcTicks);
            if (share <= 0 || (last is { } open && day >= open)) continue;
            // the source named is the best device that brought a part of the day
            days[day] = days.TryGetValue(day, out var sum) ? (sum.Value + share, sum.At > at ? sum.At : at, sum.Source) : (share, at, next.Item2);
        }
        var max = Kinds.Find(Kinds.Steps)!.Max;
        return [.. days.Select(d => new Total(d.Key, d.Value.At, Math.Round(d.Value.Value, 0, MidpointRounding.AwayFromZero), d.Value.Source)).Where(t => t.Value > 0 && t.Value <= max)];
    }

    // one night = the segments less than three hours apart; of the devices that saw it only the best counts. A second sleep that ends the same day adds to it.
    private static async Task<List<Total>> SleepAsync(NpgsqlConnection connection, TimeZoneInfo zone, CancellationToken ct)
    {
        var days = new Dictionary<DateOnly, (long Ticks, long Longest, DateTimeOffset At, string? Source)>();
        var night = new List<(short Rank, long From, long To, string? Source)>();
        long end = 0;

        void Close()
        {
            if (night.Count == 0) return;
            var best = night.Min(s => s.Rank);
            var seen = night.Where(s => s.Rank == best).ToList();
            var covered = new Coverage();
            covered.Add([.. seen.Select(s => (s.From, s.To))]);
            var wake = new DateTimeOffset(seen.Max(s => s.To), TimeSpan.Zero);
            var day = Day(wake, zone);
            var length = covered.Length;
            days[day] = !days.TryGetValue(day, out var sum) ? (length, length, wake, seen[0].Source)
                : length > sum.Longest ? (sum.Ticks + length, length, wake, seen[0].Source) : (sum.Ticks + length, sum.Longest, sum.At, sum.Source);
            night.Clear();
        }

        await using var command = new NpgsqlCommand($"select rank, at, until, source from import_raw where kind = '{Kinds.Sleep}' order by at, until, rank, source", connection);
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            var from = reader.GetFieldValue<DateTimeOffset>(1).UtcTicks;
            var to = reader.GetFieldValue<DateTimeOffset>(2).UtcTicks;
            if (night.Count > 0 && from - end >= NightGap.Ticks) Close();
            end = night.Count == 0 ? to : Math.Max(end, to);
            night.Add((reader.GetInt16(0), from, to, reader.IsDBNull(3) ? null : reader.GetString(3)));
        }
        Close();
        return [.. days.Select(d => new Total(d.Key, d.Value.At, Math.Round((decimal)d.Value.Ticks / TimeSpan.TicksPerHour, 2, MidpointRounding.AwayFromZero), d.Value.Source)).Where(t => t.Value is > 0 and <= 24)];
    }

    private static Task InsertAsync(SqlTx tx, Guid import, Guid person, string kind, List<Total> totals, CancellationToken ct) => tx.ExecAsync($"""
        {Into}
        select $1, $2, $3, null, t.at, t.day, t.value, null, null, null, t.source, 'apple:' || $3 || ':' || to_char(t.day, 'YYYY-MM-DD')
        from unnest($4::timestamptz[], $5::date[], $6::numeric[], $7::text[]) as t(at, day, value, source)
        """, ct, import, person, kind, totals.Select(t => t.At.ToUniversalTime()).ToArray(), totals.Select(t => t.Day).ToArray(), totals.Select(t => t.Value).ToArray(), totals.Select(t => t.Source).ToArray()).AsTask();
}
