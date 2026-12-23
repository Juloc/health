using Base.Core;
using Base.Data;
using Base.Service;
using Health.Entries;
using Npgsql;

namespace Health.Sources;

/// <summary>Fetches the person's values from Google now instead of at the next round, at most once a minute. It only asks the worker: the values arrive in a moment.</summary>
[Tool]
public sealed class FetchNow(NpgsqlDataSource db, GoogleSignal signal, TimeProvider? clock = null) : Service<None, None>
{
    public static readonly TimeSpan Apart = TimeSpan.FromMinutes(1);

    // Execute: the worker is woken after the row is written, not before
    public override ServiceInfo Info => new(Op.Execute, Perms.Write);

    protected override async ValueTask<Result<None>> Run(Call<None> c)
    {
        var now = (clock ?? TimeProvider.System).GetUtcNow();
        var connected = await db.QueryAsync("select 1 from outside_accounts where user_id = $1 and provider = 'google' and state = 'connected'", static _ => 1, c.Ct, c.UserId);
        if (connected.Count == 0) return Error.Conflict("google.not_connected", "Google Health is not connected.");
        await db.ExecAsync("insert into google_sync (user_id, next_run_at) values ($1, $2) on conflict (user_id) do nothing", c.Ct, c.UserId, now);
        if (await db.ExecAsync("update google_sync set next_run_at = $2, asked_at = $2 where user_id = $1 and (asked_at is null or asked_at <= $3)", c.Ct, c.UserId, now, now - Apart) == 0)
        {
            var last = await db.QueryAsync("select asked_at from google_sync where user_id = $1 and asked_at is not null", static r => r.GetFieldValue<DateTimeOffset>(0), c.Ct, c.UserId);
            return Error.TooMany(last.Count == 0 ? 60 : Math.Clamp((int)Math.Ceiling((last[0] + Apart - now).TotalSeconds), 1, 60));
        }
        signal.Wake();
        return new None();
    }
}
