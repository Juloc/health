using Base.Accounts;
using Base.Core;
using Base.Data;
using Base.Service;
using Base.Web;
using Health.Entries;
using Npgsql;

namespace Health.Sources;

/// <param name="Values"><c>keep</c>: the fetched values stay. <c>bin</c>: they go to the bin and can be brought back for 30 days; what the person changed stays.</param>
public sealed record GoogleDisconnect(string Values);

/// <summary>How many values a disconnect put into the bin.</summary>
public sealed record GoogleDisconnected(int Binned);

/// <summary>
/// Takes the person's Google connection back. In ONE transaction the fetched values stay or go to the bin, as asked, a running fetch loses its lease and the base forgets the tokens: the person is disconnected with all of it or with none.
/// Only after that Google is told to revoke the token (never with the hub's client, which other apps share); when Google does not answer, the base tries again and the connection stays gone. Taking a right away is allowed for the AI; it asks every time.
/// </summary>
[Tool]
public sealed class DisconnectGoogle(OutsideStore store, OutsideClientResolver clients, OutsideRevoker revoker, AuditStore audit, NpgsqlDataSource db, ILogger<DisconnectGoogle> log, TimeProvider? clock = null) : Service<GoogleDisconnect, GoogleDisconnected>
{
    public const string Keep = "keep", ToBin = "bin";

    // Execute: a call to Google must not sit inside an open transaction
    public override ServiceInfo Info => new(Op.Execute, Perms.Write) { Danger = Danger.Dangerous, GoesOut = false };

    protected override Error? Validate(GoogleDisconnect input) => input.Values is Keep or ToBin ? null : Error.Invalid("invalid", "Say keep or bin.");

    protected override async ValueTask<Result<GoogleDisconnected>> Run(Call<GoogleDisconnect> c)
    {
        var person = c.UserId;
        var now = (clock ?? TimeProvider.System).GetUtcNow();
        if ((await db.QueryAsync("select 1 from outside_accounts where user_id = $1 and provider = 'google'", static _ => 1, c.Ct, person)).Count == 0)
            return Error.Conflict("google.not_connected", "Google Health is not connected.");
        var bin = c.In.Values == ToBin;
        var binned = 0;
        // whose client the connection is on, before it is forgotten: the hub's is not revoked from here
        await clients.LearnHubClientAsync(GoogleState.Provider, c.Ct);
        await using (var tx = await SqlTx.BeginAsync(db, c.Ct))
        {
            await tx.ExecAsync("insert into google_sync (user_id, next_run_at) values ($1, $2) on conflict (user_id) do nothing", c.Ct, person, now);
            // first the row of the sync, as a fetch at work locks it first too
            await tx.ExecAsync("""
                update google_sync set lease = null, lease_until = null, next_run_at = $2, last_error = null, fail_streak = 0, first_day = null, back = '{}', fresh = '{}', failed = '{}', told_reconnect = false
                where user_id = $1
                """, c.Ct, person, now);
            if (bin)
                foreach (var table in new[] { "entries", "workouts" })
                    binned += await tx.ExecAsync($"update {table} set deleted_at = $2, undone_at = $2, updated_by = $1 where user_id = $1 and source = 'google' and deleted_at is null and not edited", c.Ct, person, now);
            // a disconnect that moved nothing leaves what an earlier one moved where it can be found
            if (binned > 0)
                await tx.ExecAsync("update google_sync set binned = array_append(array(select b from unnest(binned) as b where b > $3), $2) where user_id = $1", c.Ct, person, now, now - GoogleState.Restorable);
            await tx.ExecAsync("delete from google_runs where user_id = $1", c.Ct, person);
            if (await store.ForgetAsync(tx, person, GoogleState.Provider, c.Ct))
                await audit.AddAsync(tx, c.Caller.Name, "outside.disconnect", c.Client.Address, $"provider={GoogleState.Provider}", c.Ct);
            await tx.CommitAsync(c.Ct);
        }
        try { await revoker.TryRunDueAsync(person, c.Ct); }
        catch (Exception e) when (e is not OperationCanceledException) { log.LogWarning("Google could not be told to revoke a token yet ({Type}).", e.GetType().Name); }          // the base's queue tries again
        return new GoogleDisconnected(binned);
    }
}
