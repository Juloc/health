using Base.Service;
using Base.Ui;
using Health.Entries;

namespace Health.Medicines;

/// <summary>
/// "Change medicine" as a form dialog on the medicine's own address, with the pause and Delete set apart at the bottom left (to the bin at once, the toast has Undo). It is read first, so another person's one is 404 before anything is shown
/// (DATA-03); the change names the owner again.
/// </summary>
[Page("/medikamente/{id:guid}", Perms.Write)]
public sealed class EditMedicinePage(ReadMedication read, UpdateMedication update) : Page
{
    private Medicine _medicine = new(Guid.Empty, "", "", [], [], null, null, true, "");

    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(read, c.RouteGuid("id") ?? Guid.Empty);
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _medicine = result.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var found = await c.Run(read, c.RouteGuid("id") ?? Guid.Empty);
        if (!found.Ok) return PageResult.From(found.Error!);
        _medicine = found.Value;
        var input = MedicineForm.Read(form);
        var result = await c.Run(update, new MedicationChange(_medicine.Id, input.Name, input.Times, input.Dose ?? "", input.Days ?? [1, 2, 3, 4, 5, 6, 7], input.From ?? "", input.To ?? "", input.Note ?? "", form.Get("active") == "1"));
        return result.Ok ? PageResult.Redirect("/medikamente", "hint.medicine_saved") : PageResult.From(result.Error!);
    }

    public override void Define(PageBody page)
    {
        var here = "/medikamente/" + _medicine.Id.ToString("D");
        page.Title("medicine.edit").Place("/medikamente").AddDialog(new FormDialog<Medicine>("medicine.edit", here, "/medikamente", _medicine,
            m => [.. m.Unreadable ? [new El(Tag.P, new T(Readings.Unreadable))] : (IComponent[])[], .. MedicineForm.Fields(Form, m), new FormCheck("active", "medicine.field.active", Form, m.Active), new MadeLine(m.CreatedAt, m.UpdatedAt)])
        {
            SubmitKey = "entry.save",
            FormId = "dialog-form",
            Start = [new PostButton(here + "/delete", "entry.delete") { Kind = ButtonKind.QuietDanger, Mini = false, IconName = Ic.Trash }],
        });
    }
}
