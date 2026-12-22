using Health.Routines;
using Npgsql;

namespace Health.Medicines;

/// <summary>The columns every read of a medicine asks for, written once.</summary>
internal static class MedicineColumns
{
    public const string List = "id, name, dose, weekdays, times, from_day, to_day, active, note";

    public static Medicine Row(NpgsqlDataReader r) => new(r.GetGuid(0), r.GetString(1), r.GetString(2), Week.Days(r.GetInt16(3)),
        [.. r.GetFieldValue<short[]>(4).Select(t => (int)t)], r.IsDBNull(5) ? null : r.GetFieldValue<DateOnly>(5), r.IsDBNull(6) ? null : r.GetFieldValue<DateOnly>(6), r.GetBoolean(7), r.GetString(8));

    public static short[] Times(int[] times) => [.. times.Select(t => (short)t)];
}
