using System.Net.Sockets;
using Base.Accounts;
using Base.Data;
using Npgsql;

namespace Health.Sealing;

/// <summary>What a look at a sample of sealed rows found.</summary>
public sealed record KeyFit(int Sample, int Unreadable)
{
    /// <summary>More than half of the sample cannot be opened: this is not the key of this data (a restore of the database without its data folder).</summary>
    public bool Fits => Unreadable * 2 <= Sample;

    private const int PerTable = 50;

    /// <summary>
    /// Reads, and only reads, a sample before anything else happens at the start. Rows the app sealed; while there are none, the authenticator secrets the base sealed with the same key, so an update never seals plain values with a key the
    /// data does not know. Waits for a database that is not up yet, as the base does.
    /// </summary>
    public static KeyFit Look(string connectionString, string? passwordFile, SecretBox box)
    {
        for (var attempt = 1; ; attempt++)
        {
            try { return Once(connectionString, passwordFile, box); }
            catch (Exception e) when (attempt < 30 && e is NpgsqlException or SocketException or TimeoutException) { Thread.Sleep(TimeSpan.FromSeconds(2)); }
        }
    }

    private static KeyFit Once(string connectionString, string? passwordFile, SecretBox box)
    {
        var builder = new NpgsqlConnectionStringBuilder(connectionString) { Pooling = false, Options = "-c default_transaction_read_only=on" };
        using var db = Database.Create(builder.ConnectionString, passwordFile);
        using var connection = db.OpenConnection();
        var secret = new RowSecret(box);
        int sample = 0, unreadable = 0;

        bool Has(string table, string column)
        {
            using var command = connection.Cmd(null, "select exists (select 1 from pg_attribute where attrelid = to_regclass($1) and attname = $2 and not attisdropped)", table, column);
            return (bool)command.ExecuteScalar()!;
        }

        void Take(string table, string column, string columns, Func<NpgsqlDataReader, bool> opens)
        {
            if (!Has(table, column)) return;
            using var command = connection.Cmd(null, $"select {columns}, {column} from {table} where {column} <> '' limit {PerTable}");
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                sample++;
                if (!opens(reader)) unreadable++;
            }
        }

        bool Opens(Binding of, string text) => secret.Open(of.Table, of.Row, text) is not null;

        Take("entries", "sealed", "id, user_id", r => Opens(Bindings.Entry(r.GetGuid(1), r.GetGuid(0)), r.GetString(2)));
        Take("workouts", "sealed", "id, user_id", r => Opens(Bindings.Workout(r.GetGuid(1), r.GetGuid(0)), r.GetString(2)));
        Take("medicines", "sealed", "id, user_id", r => Opens(Bindings.Medicine(r.GetGuid(1), r.GetGuid(0)), r.GetString(2)));
        Take("goals", "sealed", "user_id, kind", r => Opens(Bindings.Goal(r.GetGuid(0), r.GetString(1)), r.GetString(2)));
        Take("import_items", "sealed", "import_id, user_id, external_key", r => Opens(Bindings.Item(r.GetGuid(1), r.GetGuid(0), r.GetString(2)), r.GetString(3)));
        if (sample == 0) Take("users", "totp_secret", "id", r => box.OpenText(r.GetString(1), r.GetGuid(0)) is not null);
        return new KeyFit(sample, unreadable);
    }
}
