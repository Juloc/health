using Base.Data;
using Npgsql;

namespace Health.Sealing;

/// <summary>
/// Seals the rows that are still plain, at the start and before the server answers: in batches, each in one transaction that writes the sealed text and empties the plain columns together, so a stopped start loses nothing and the next one goes on.
/// An advisory lock lets only one process do it. It ends with a check that no plain value is left (else the start fails) and a vacuum, so the old versions of the rows leave the table files (not the write-ahead log, not older backups).
/// </summary>
public sealed class SealOldRows(DataSources data, RowSeal seal, ILogger<SealOldRows> log)
{
    public const int BatchSize = 500;

    private const long LockKey = 0x4845414C_5345414C; // "HEALSEAL"

    /// <summary>
    /// A table: the columns that name a row (with their types), of which the first <paramref name="Primary"/> are its primary key, the plain columns, and the sealed text of one row read as those names then the plain columns. A batch is written back
    /// by the primary key alone (the read has locked the rows): any other condition lets stale statistics of a new column pick a plan that looks at every row once for every row of the batch.
    /// </summary>
    private sealed record Table(string Name, (string Column, string Type)[] Keys, int Primary, string[] Plain, Func<RowSeal, NpgsqlDataReader, (object[] Keys, string Sealed)> Read);

    private static decimal? Number(NpgsqlDataReader r, int i) => r.IsDBNull(i) ? null : r.GetDecimal(i);

    private static int? Whole(NpgsqlDataReader r, int i) => r.IsDBNull(i) ? null : r.GetInt32(i);

    private static string? Words(NpgsqlDataReader r, int i) => r.IsDBNull(i) ? null : r.GetString(i);

    private static readonly Table[] Tables =
    [
        new("entries", [("id", "uuid"), ("user_id", "uuid")], 1, ["value", "value2", "note", "source_name"],
            static (seal, r) => ([r.GetGuid(0), r.GetGuid(1)], seal.Seal(Bindings.Entry(r.GetGuid(1), r.GetGuid(0)), new EntryPart(r.GetDecimal(2), Number(r, 3), Words(r, 4), Words(r, 5))))),
        new("workouts", [("id", "uuid"), ("user_id", "uuid")], 1, ["minutes", "distance_m", "note", "source_name"],
            static (seal, r) => ([r.GetGuid(0), r.GetGuid(1)], seal.Seal(Bindings.Workout(r.GetGuid(1), r.GetGuid(0)), new WorkoutPart(r.GetInt32(2), Whole(r, 3), Words(r, 4), Words(r, 5))))),
        new("goals", [("user_id", "uuid"), ("kind", "text")], 2, ["target", "target2"],
            static (seal, r) => ([r.GetGuid(0), r.GetString(1)], seal.Seal(Bindings.Goal(r.GetGuid(0), r.GetString(1)), new GoalPart(r.GetDecimal(2), Number(r, 3))))),
        new("medicines", [("id", "uuid"), ("user_id", "uuid")], 1, ["name", "dose", "note"],
            static (seal, r) => ([r.GetGuid(0), r.GetGuid(1)], seal.Seal(Bindings.Medicine(r.GetGuid(1), r.GetGuid(0)), new MedicinePart(r.GetString(2), Words(r, 3) ?? "", Words(r, 4) ?? "")))),
        // the minutes of a staged training are its value: the column "minutes" was never written
        new("import_items", [("import_id", "uuid"), ("external_key", "text"), ("user_id", "uuid")], 2, ["value", "value2", "minutes", "distance_m", "source_name"],
            static (seal, r) => ([r.GetGuid(0), r.GetString(1), r.GetGuid(2)], seal.Seal(Bindings.Item(r.GetGuid(2), r.GetGuid(0), r.GetString(1)), new ItemPart(r.GetDecimal(3), Number(r, 4), Whole(r, 6), Words(r, 7))))),
    ];

    /// <summary>Returns how many rows were sealed. <paramref name="afterBatch"/> is for a test that stops the run in the middle.</summary>
    public async Task<int> RunAsync(CancellationToken ct = default, int batch = BatchSize, Action? afterBatch = null)
    {
        await using var connection = await data.Write.OpenConnectionAsync(ct);
        // the role's limits are made for requests; waiting for another process and rewriting a table take longer (the pool resets this when the connection goes back)
        await RunOneAsync(connection, "set statement_timeout = 0; set lock_timeout = 0; set idle_in_transaction_session_timeout = 0", ct);
        await RunOneAsync(connection, "select pg_advisory_lock($1)", ct, LockKey);
        try
        {
            var total = 0;
            foreach (var table in Tables)
            {
                for (int n; (n = await BatchAsync(connection, table, batch, ct)) > 0;)
                {
                    total += n;
                    afterBatch?.Invoke();
                }
            }
            await CheckAsync(connection, ct);
            if (total > 0) log.LogInformation("{Count} row(s) were sealed.", total);
            await VacuumAsync(connection, ct);
            return total;
        }
        finally
        {
            await RunOneAsync(connection, "select pg_advisory_unlock($1)", CancellationToken.None, LockKey);
        }
    }

    private async Task<int> BatchAsync(NpgsqlConnection connection, Table table, int batch, CancellationToken ct)
    {
        await using var transaction = await connection.BeginTransactionAsync(ct);
        var names = table.Keys.Select(k => k.Column).ToArray();
        var rows = new List<(object[] Keys, string Sealed)>();
        await using (var read = connection.Cmd(transaction, $"select {string.Join(", ", names.Concat(table.Plain))} from {table.Name} where sealed is null limit $1 for update", batch))
        await using (var reader = await read.ExecuteReaderAsync(ct))
            while (await reader.ReadAsync(ct)) rows.Add(table.Read(seal, reader));
        if (rows.Count == 0) return 0;

        var keys = names.Take(table.Primary).ToArray();
        var arrays = string.Join(", ", table.Keys.Take(table.Primary).Select((k, i) => $"${i + 1}::{k.Type}[]"));
        await using (var write = connection.Cmd(transaction, $"""
            update {table.Name} t set sealed = s.sealed, {string.Join(", ", table.Plain.Select(c => c + " = null"))}
            from unnest({arrays}, ${keys.Length + 1}::text[]) as s({string.Join(", ", keys)}, sealed)
            where {string.Join(" and ", keys.Select(k => $"t.{k} = s.{k}"))}
            """))
        {
            for (var i = 0; i < keys.Length; i++)
                write.Parameters.Add(new NpgsqlParameter { Value = table.Keys[i].Type == "uuid" ? rows.Select(r => (Guid)r.Keys[i]).ToArray() : rows.Select(r => (string)r.Keys[i]).ToArray() });
            write.Parameters.Add(new NpgsqlParameter { Value = rows.Select(r => r.Sealed).ToArray() });
            // a row that is not written would be read again and again
            if (await write.ExecuteNonQueryAsync(ct) != rows.Count) throw new InvalidOperationException($"Rows of {table.Name} could not be sealed; the server does not start.");
        }
        await connection.ExecAsync(transaction, "update sealing set unclean = true", ct);
        await transaction.CommitAsync(ct);
        return rows.Count;
    }

    private static async Task CheckAsync(NpgsqlConnection connection, CancellationToken ct)
    {
        foreach (var table in Tables)
        {
            await using var command = connection.Cmd(null, $"select count(*) from {table.Name} where sealed is null or {string.Join(" or ", table.Plain.Select(c => c + " is not null"))}");
            command.CommandTimeout = 0;
            if ((long)(await command.ExecuteScalarAsync(ct))! is var left and > 0)
                throw new InvalidOperationException($"{left} row(s) of {table.Name} still hold plain values, so the server does not start. Start it again; while an older version of the app runs, stop it first.");
        }
    }

    // an update leaves the old version of a row in the table file: "full" writes the table anew (the app's role owns its tables), "analyze" replaces the planner's samples of the emptied columns
    private async Task VacuumAsync(NpgsqlConnection connection, CancellationToken ct)
    {
        await using (var ask = connection.Cmd(null, "select unclean from sealing"))
            if (await ask.ExecuteScalarAsync(ct) is not true) return;
        try
        {
            foreach (var table in Tables) await RunOneAsync(connection, "vacuum (full, analyze) " + table.Name, ct);
            await RunOneAsync(connection, "update sealing set unclean = false", ct);
        }
        catch (PostgresException e)
        {
            log.LogWarning("The tables could not be vacuumed ({Code}); old row versions stay until the database removes them. The next start tries again.", e.SqlState);
        }
    }

    private static async Task RunOneAsync(NpgsqlConnection connection, string sql, CancellationToken ct, params object?[] args)
    {
        await using var command = connection.Cmd(null, sql, args);
        command.CommandTimeout = 0;
        await command.ExecuteNonQueryAsync(ct);
    }
}
