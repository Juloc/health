using Base.Data;
using Health.Import;
using Health.Sealing;
using Npgsql;

namespace Health.Sources;

/// <summary>
/// What a disconnect moved to the bin and what of it may come back: not where the place has been filled since. A value: not on a day that has a value of its kind from another account. A training: not beside a live one of its type that
/// shares its time, unless that one is an untouched one of the same account (which recorded both). Every statement names the owner (DATA-03).
/// </summary>
internal static class GoogleBin
{
    // r is the row in the bin
    public const string FreeDay = "not exists (select 1 from entries o where o.user_id = $1 and o.source = 'google' and o.deleted_at is null and o.google_account <> r.google_account and o.kind = r.kind and o.day = r.day)";

    private sealed record Training(Guid Id, string Type, DateTimeOffset At, decimal Minutes, string Source, int? Account, bool Edited);

    /// <summary>The trainings of one moment of the bin that nothing stands beside.</summary>
    public static async Task<Guid[]> FreeTrainingsAsync(SqlTx tx, RowSeal seal, Guid person, DateTime moment, CancellationToken ct)
    {
        const string columns = "id, type, started_at, sealed, minutes, source, google_account, edited";
        var binned = await tx.QueryAsync($"select {columns} from workouts where user_id = $1 and source = 'google' and deleted_at = $2 and undone_at = deleted_at for update", Row(seal, person), ct, person, moment);
        if (binned.Count == 0) return [];
        var from = binned.Min(t => t.At).AddDays(-1);
        var to = binned.Max(t => t.At).AddDays(1);
        var live = await tx.QueryAsync($"select {columns} from workouts where user_id = $1 and deleted_at is null and started_at between $2 and $3", Row(seal, person), ct, person, from, to);
        return [.. binned.Where(t => !live.Any(o => Beside(t, o))).Select(t => t.Id)];
    }

    private static bool Beside(Training back, Training live) => live.Type == back.Type && !(live.Source == "google" && live.Account == back.Account && !live.Edited)
        && Matching.Shares(back.At, back.Minutes, live.At, live.Minutes);

    private static Func<NpgsqlDataReader, Training> Row(RowSeal seal, Guid person) => r =>
    {
        var id = r.GetGuid(0);
        var part = seal.Read(r, 3, Bindings.Workout(person, id), static r => new WorkoutPart(r.GetInt32(4)));
        return new Training(id, r.GetString(1), r.GetFieldValue<DateTimeOffset>(2).ToUniversalTime(), part?.Minutes ?? 0, r.GetString(5), r.IsDBNull(6) ? null : r.GetInt32(6), r.GetBoolean(7));
    };
}
