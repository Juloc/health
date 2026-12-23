using Base.Core;
using Base.Service;
using Health.Entries;

namespace Health.Sources;

/// <param name="Kinds">The kinds that are fetched from now on (<see cref="GoogleKinds.All"/>); may be empty.</param>
public sealed record GoogleChoice(IReadOnlyList<string> Kinds);

/// <summary>
/// Chooses what is fetched. Switching a kind off keeps what is there; switching one on reads the first year again, which adds only what is missing. Not a tool: it decides how much is read from the person's account.
/// </summary>
[NoTool("How much is read from the person's Google account is chosen by the person on the page, never widened by an AI.")]
public sealed class SetGoogleKinds(GoogleSignal signal, TimeProvider? clock = null) : Service<GoogleChoice, None>
{
    public override ServiceInfo Info => new(Op.Write, Perms.Write);

    protected override Error? Validate(GoogleChoice input) => input.Kinds.All(GoogleKinds.All.Contains) ? null : Error.Invalid("invalid", "This kind does not exist.");

    protected override async ValueTask<Result<None>> Run(Call<GoogleChoice> c)
    {
        var now = (clock ?? TimeProvider.System).GetUtcNow();
        var chosen = GoogleKinds.All.Where(c.In.Kinds.Contains).ToArray();
        await c.Tx.ExecAsync("insert into google_sync (user_id, next_run_at) values ($1, $2) on conflict (user_id) do nothing", c.Ct, c.UserId, now);
        var before = await c.Tx.QueryAsync("select kinds from google_sync where user_id = $1 for update", static r => r.GetFieldValue<string[]>(0), c.Ct, c.UserId);
        var more = chosen.Except(before[0]).Any();
        // a run at work reads the kinds again before each write, so it stops writing a kind that was switched off
        await c.Tx.ExecAsync("""
            update google_sync set kinds = $2, lease = case when $3 then null else lease end, lease_until = case when $3 then null else lease_until end,
              first_day = case when $3 then null else first_day end, back_to = case when $3 then null else back_to end, next_run_at = case when $3 then $4 else next_run_at end
            where user_id = $1
            """, c.Ct, c.UserId, chosen, more, now);
        if (more) signal.Wake();
        return new None();
    }
}
