using Base.Data;
using Health.Sealing;
using Npgsql;

namespace Health.Goals;

/// <summary>The columns every read of a goal asks for, written once.</summary>
internal static class GoalColumns
{
    /// <summary>Whether the person has a goal for this kind that cannot be opened: it is never written over (with the right key it is still there), only removed. Locks the row.</summary>
    public static async Task<bool> UnreadableAsync(SqlTx tx, RowSeal seal, Guid person, string kind, CancellationToken ct) =>
        (await tx.QueryAsync($"select {List} from goals where user_id = $1 and kind = $2 for update", Row(seal, person), ct, person, kind)).Any(g => g.Unreadable);

    public const string List = "kind, direction, target, target2, sealed";

    public static Func<NpgsqlDataReader, Goal> Row(RowSeal seal, Guid person) => r =>
    {
        var kind = r.GetString(0);
        var part = seal.Read(r, 4, Bindings.Goal(person, kind), static r => new GoalPart(r.GetDecimal(2), r.IsDBNull(3) ? null : r.GetDecimal(3)));
        return new Goal(kind, r.GetString(1), part?.Target ?? 0m, part?.Target2) { Unreadable = part is null };
    };
}
