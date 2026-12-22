using Base.Service;
using Base.Ui;
using Health.Entries;
using Health.Routines;

namespace Health.Medicines;

/// <summary>A press on an intake of the page: the day and the time the row showed are posted (with the form token; the service names the owner, DATA-03), and it leads back to the page.</summary>
public abstract class IntakePage(RecordIntake record, string state) : Page
{
    public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;

    public override void Define(PageBody page) { }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var result = await c.Run(record, new IntakeInput(c.RouteGuid("id") ?? Guid.Empty, form.Get("time"), state, PostedDay.Of(form)));
        return result.Ok ? PageResult.Redirect("/medikamente") : PageResult.From(result.Error!);
    }
}

[Page("/medikamente/{id:guid}/taken", Perms.Write, PostOnly = true, MaxBody = 4096)]
public sealed class TakeIntakePage(RecordIntake record) : IntakePage(record, IntakeState.Taken);

[Page("/medikamente/{id:guid}/skipped", Perms.Write, PostOnly = true, MaxBody = 4096)]
public sealed class SkipIntakePage(RecordIntake record) : IntakePage(record, IntakeState.Skipped);

[Page("/medikamente/{id:guid}/open", Perms.Write, PostOnly = true, MaxBody = 4096)]
public sealed class OpenIntakePage(RecordIntake record) : IntakePage(record, IntakeState.Open);

/// <summary>A press on a time of Heute; it leads back to Heute, whose card the script swaps in place.</summary>
public abstract class SlotPage(RecordSlot record, bool done) : Page
{
    public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;

    public override void Define(PageBody page) { }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var result = await c.Run(record, new SlotInput(form.Get("time"), done, PostedDay.Of(form)));
        return result.Ok ? PageResult.Redirect("/") : PageResult.From(result.Error!);
    }
}

[Page("/medikamente/slot/taken", Perms.Write, PostOnly = true, MaxBody = 4096)]
public sealed class TakeSlotPage(RecordSlot record) : SlotPage(record, true);

[Page("/medikamente/slot/open", Perms.Write, PostOnly = true, MaxBody = 4096)]
public sealed class OpenSlotPage(RecordSlot record) : SlotPage(record, false);
