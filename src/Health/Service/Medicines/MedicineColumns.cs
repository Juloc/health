using Health.Routines;
using Health.Sealing;
using Npgsql;

namespace Health.Medicines;

/// <summary>The columns every read of a medicine asks for, written once.</summary>
internal static class MedicineColumns
{
    /// <summary>When it is due, all of it open in the database.</summary>
    public const string Schedule = "id, weekdays, times, from_day, to_day, active";

    /// <summary>The whole medicine: the schedule and the sealed name, dose and note.</summary>
    public const string List = Schedule + ", name, dose, note, sealed";

    /// <summary>A row of <see cref="Schedule"/> (or of <see cref="List"/>): the name, dose and note are left empty.</summary>
    public static Medicine Scheduled(NpgsqlDataReader r) => new(r.GetGuid(0), "", "", Week.Days(r.GetInt16(1)),
        [.. r.GetFieldValue<short[]>(2).Select(t => (int)t)], r.IsDBNull(3) ? null : r.GetFieldValue<DateOnly>(3), r.IsDBNull(4) ? null : r.GetFieldValue<DateOnly>(4), r.GetBoolean(5), "");

    public static Func<NpgsqlDataReader, Medicine> Row(RowSeal seal, Guid person) => r =>
    {
        var medicine = Scheduled(r);
        var part = seal.Read(r, 9, Bindings.Medicine(person, medicine.Id), static r => new MedicinePart(r.GetString(6), r.IsDBNull(7) ? "" : r.GetString(7), r.IsDBNull(8) ? "" : r.GetString(8)));
        return part is null ? medicine with { Unreadable = true } : medicine with { Name = part.Name, Dose = part.Dose, Note = part.Note };
    };

    public static short[] Times(int[] times) => [.. times.Select(t => (short)t)];
}
