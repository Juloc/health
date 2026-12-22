using Base.Service;
using Base.Ui;
using Health.Entries;

namespace Health.Medicines;

/// <summary>"New medicine" as a form dialog (DIALOG-01). A wrong input shows the form again with every wrong field named (FORM-02); a good one saves and leads to the page.</summary>
[Page("/medikamente/new", Perms.Write)]
public sealed class NewMedicinePage(AddMedication add) : Page
{
    public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var result = await c.Run(add, MedicineForm.Read(form));
        return result.Ok ? PageResult.Redirect("/medikamente", "hint.medicine_saved") : PageResult.From(result.Error!);
    }

    public override void Define(PageBody page) =>
        page.Title("medicine.new").Place("/medikamente").AddDialog(new FormDialog<Medicine?>("medicine.new", "/medikamente/new", "/medikamente", null, m => MedicineForm.Fields(Form, m))
        {
            SubmitKey = "entry.save",
            FormId = "dialog-form",
        });
}
