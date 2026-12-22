using Base.Service;
using Base.Ui;
using Health.Entries;

namespace Health.Routines;

/// <summary>"New routine" as a form dialog (DIALOG-01). A wrong input shows the form again with every wrong field named (FORM-02); a good one saves and leads to Heute.</summary>
[Page("/routines/new", Perms.Write)]
public sealed class NewRoutinePage(AddRoutine add) : Page
{
    public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var result = await c.Run(add, RoutineForm.Read(form));
        return result.Ok ? PageResult.Redirect("/", "hint.routine_saved") : PageResult.From(result.Error!);
    }

    public override void Define(PageBody page) =>
        page.Title("routine.new").AddDialog(new FormDialog<Routine?>("routine.new", "/routines/new", "/", null, r => RoutineForm.Fields(Form, r))
        {
            SubmitKey = "entry.save",
            FormId = "dialog-form",
        });
}
