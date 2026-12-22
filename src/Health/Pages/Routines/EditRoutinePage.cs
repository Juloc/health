using Base.Service;
using Base.Ui;
using Health.Entries;

namespace Health.Routines;

/// <summary>
/// "Change routine" as a form dialog on the routine's own address, with the pause (the routine is then never due) and Delete set apart at the bottom left (to the bin at once, the toast has Undo). The routine is read first, so another person's one is 404
/// before anything is shown (DATA-03); the change names the owner again.
/// </summary>
[Page("/routines/{id:guid}/edit", Perms.Write)]
public sealed class EditRoutinePage(ReadRoutine read, UpdateRoutine update) : Page
{
    private Routine _routine = new(Guid.Empty, "", [], null, true);

    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(read, c.RouteGuid("id") ?? Guid.Empty);
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _routine = result.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var found = await c.Run(read, c.RouteGuid("id") ?? Guid.Empty);
        if (!found.Ok) return PageResult.From(found.Error!);
        _routine = found.Value;
        var input = RoutineForm.Read(form);
        var result = await c.Run(update, new RoutineChange(_routine.Id, input.Name, input.Days, input.PerWeek, form.Get("active") == "1"));
        return result.Ok ? PageResult.Redirect("/routines/" + _routine.Id.ToString("D"), "hint.routine_saved") : PageResult.From(result.Error!);
    }

    public override void Define(PageBody page)
    {
        var here = "/routines/" + _routine.Id.ToString("D");
        page.Title("routine.edit").AddDialog(new FormDialog<Routine>("routine.edit", here + "/edit", here, _routine,
            r => [.. RoutineForm.Fields(Form, r), new FormCheck("active", "routine.field.active", Form, r.Active), new MadeLine(r.CreatedAt, r.UpdatedAt)])
        {
            SubmitKey = "entry.save",
            FormId = "dialog-form",
            Start = [new PostButton(here + "/delete", "entry.delete") { Kind = ButtonKind.QuietDanger, Mini = false, IconName = Ic.Trash }],
        });
    }
}
