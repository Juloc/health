using System.Globalization;
using Base.Service;
using Base.Ui;
using Health.Entries;

namespace Health.Routines;

/// <summary>The press on an open ring of Heute: the day the card showed is set done (a post with the form token; the service names the owner, DATA-03). It leads back to Heute, whose card the script swaps in place.</summary>
[Page("/routines/{id:guid}/tick", Perms.Write, PostOnly = true, MaxBody = 4096)]
public sealed class TickRoutinePage(TickRoutine tick) : Page
{
    public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;

    public override void Define(PageBody page) { }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var result = await c.Run(tick, new RoutineDay(c.RouteGuid("id") ?? Guid.Empty, PostedDay.Of(form)));
        return result.Ok ? PageResult.Redirect("/") : PageResult.From(result.Error!);
    }
}

/// <summary>The press on a done ring: the tick of the day the card showed is taken off.</summary>
[Page("/routines/{id:guid}/untick", Perms.Write, PostOnly = true, MaxBody = 4096)]
public sealed class UntickRoutinePage(UntickRoutine untick) : Page
{
    public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;

    public override void Define(PageBody page) { }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var result = await c.Run(untick, new RoutineDay(c.RouteGuid("id") ?? Guid.Empty, PostedDay.Of(form)));
        return result.Ok ? PageResult.Redirect("/") : PageResult.From(result.Error!);
    }
}

internal static class PostedDay
{
    /// <summary>The day of the hidden field (the one the card showed, so a press after midnight does not tick the next day); null when there is none: today.</summary>
    public static DateOnly? Of(FormData form) => DateOnly.TryParseExact(form.Get("day"), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) ? day : null;
}
