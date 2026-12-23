using Base.Core;
using Base.Service;
using Base.Web;
using Health.Entries;
using Health.GoogleHealth;
using Npgsql;

namespace Health.Sources;

/// <summary>
/// Finishes a connect under the person's own session: the base exchanges the code that waits in their flow, asks which account it is and keeps the sealed tokens; then the first fetch is due. A person who never set up the app "Google Health"
/// is told so: nothing is connected. Connecting is never a tool.
/// </summary>
[NoTool("Connecting an account needs the person's own browser session; an AI never connects.")]
public sealed class FinishGoogle(OutsideConnect connect, OutsideRegistry registry, NpgsqlDataSource db, GoogleSignal signal, TimeProvider? clock = null) : Service<None, None>
{
    // Execute: a call to Google must not sit inside an open transaction
    public override ServiceInfo Info => new(Op.Execute, Perms.Write) { Secret = true };

    protected override async ValueTask<Result<None>> Run(Call<None> c)
    {
        var now = (clock ?? TimeProvider.System).GetUtcNow();
        var probe = LinkProbe.Start();
        var done = await connect.FinishAsync(c.Caller, registry.Find(GoogleState.Provider)!, c.Client, c.Ct);
        if (!done.Ok)
        {
            if (probe.Code != GoogleCodes.NotLinked) return done.Error!;
            await GoogleState.NoteAsync(db, c.UserId, GoogleCodes.NotLinked, now, c.Ct);
            return Error.Conflict(GoogleCodes.NotLinked, "Set up the app Google Health on your phone first.");
        }
        await GoogleState.ConnectedAsync(db, c.UserId, done.Value.Switched, now, c.Ct);
        signal.Wake();
        return new None();
    }
}
