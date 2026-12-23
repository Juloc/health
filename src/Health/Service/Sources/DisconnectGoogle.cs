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
/// Takes the person's Google connection back. The fetched values stay or go to the bin, as asked; then the base forgets the tokens (and has Google revoke them, unless the client is the hub's, which other apps share). A running fetch loses its
/// lease first, so it writes nothing after this. Taking a right away is allowed for the AI; it asks every time.
/// </summary>
[Tool]
public sealed class DisconnectGoogle(OutsideConnect connect, OutsideRegistry registry, NpgsqlDataSource db, TimeProvider? clock = null) : Service<GoogleDisconnect, GoogleDisconnected>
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
        await using (var tx = await SqlTx.BeginAsync(db, c.Ct))
        {
            // not before an hour from now: between this and the disconnect below no new fetch starts
            await tx.ExecAsync("insert into google_sync (user_id, next_run_at) values ($1, $2) on conflict (user_id) do nothing", c.Ct, person, now);
            await tx.ExecAsync("""
                update google_sync set lease = null, lease_until = null, next_run_at = $2, last_error = null, fail_streak = 0, first_day = null, back_to = null, last_ok_at = null, told_reconnect = false,
                  binned_at = case when $3 then $4 else binned_at end
                where user_id = $1
                """, c.Ct, person, now.AddHours(1), bin, now);
            if (bin)
                foreach (var table in new[] { "entries", "workouts" })
                    binned += await tx.ExecAsync($"update {table} set deleted_at = $2, undone_at = $2, updated_by = $1 where user_id = $1 and source = 'google' and deleted_at is null and not edited", c.Ct, person, now);
            await tx.ExecAsync("delete from google_runs where user_id = $1", c.Ct, person);
            await tx.CommitAsync(c.Ct);
        }
        await connect.DisconnectAsync(c.Caller, registry.Find(GoogleState.Provider)!, c.Client, c.Ct);
        return new GoogleDisconnected(binned);
    }
}
