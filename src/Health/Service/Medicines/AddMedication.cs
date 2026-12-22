using Base.Core;
using Base.Service;
using Health.Entries;
using Health.Routines;

namespace Health.Medicines;

/// <summary>Adds a medicine of the person, after their others. The input checks itself first (FORM-02). The tool's undo is <see cref="DeleteMedication"/> (it takes the id this answers with).</summary>
[Tool]
public sealed class AddMedication : Service<MedicineInput, Guid>
{
    public override ServiceInfo Info => new(Op.Write, Perms.Write) { Undo = typeof(DeleteMedication) };

    protected override Error? Validate(MedicineInput input) => input.Clean().Check.Error;

    protected override async ValueTask<Result<Guid>> Run(Call<MedicineInput> c)
    {
        var m = c.In.Clean();
        var id = Ids.New();
        await c.Tx.ExecAsync("""
            insert into medicines (id, user_id, name, dose, weekdays, times, from_day, to_day, note, position, created_by, updated_by)
            select $1, $2, $3, $4, $5, $6, $7::date, $8::date, $9, coalesce(max(position), 0) + 1, $2, $2 from medicines where user_id = $2
            """, c.Ct, id, c.UserId, m.Name, m.Dose, Week.Mask(m.Days), MedicineColumns.Times(m.Times), m.From, m.To, m.Note);
        return id;
    }
}
