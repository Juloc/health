using System.Net;
using System.Text;
using System.Text.Json;
using Base.Accounts;
using Base.Data;
using Base.Service;
using Base.Ui;
using Base.Web;
using Base.Web.Notifications;
using Health.GoogleHealth;
using Health.Sealing;
using Npgsql;

namespace Health.Sources;

/// <summary>Says that there is something to fetch now, so the worker does not wait for its next look.</summary>
public sealed class GoogleSignal
{
    private readonly SemaphoreSlim _asked = new(0, 1);

    public void Wake()
    {
        try { _asked.Release(); }
        catch (SemaphoreFullException) { /* it is awake already */ }
    }

    public Task WaitAsync(TimeSpan longest, CancellationToken ct) => _asked.WaitAsync(longest, ct);
}

/// <summary>
/// Fetches from Google for everybody whose time has come, one person after the other. A run holds a lease in the person's row, so two workers never fetch for one person at once, and every write of a run first looks that the lease is still its own:
/// a disconnect, a new connect or a change of the choice takes it away. A run reads the last 7 days again (and what was missed since the last good run), then, until a year back is read, pieces of 30 days, each saved, so a stopped server goes on
/// where it was. A kind that Google does not answer as it should fails for itself: the others go on, and it goes on where it was at a later run. A connection that ended, a rate limit and no answer at all end the whole run.
/// Google's total of a day, a changed value and a value that is gone come in by <see cref="GoogleApply"/>. A log line holds a code or the type of a fault, never a value, a name, an address or a token.
/// </summary>
public sealed class GoogleSyncRound(NpgsqlDataSource db, OutsideTokens tokens, OutsideRegistry registry, GoogleHealthClient client, RowSeal seal, Zones zones, Notifier notifier, TextCatalog texts, TimeProvider time, ILogger<GoogleSyncRound> log)
{
    public static readonly TimeSpan Every = TimeSpan.FromMinutes(30), Spread = TimeSpan.FromMinutes(3), Lease = TimeSpan.FromMinutes(10), Longest = TimeSpan.FromHours(6);

    public const int Window = 7, PieceDays = 30, FirstDays = 365, RunsKept = 10;

    public const string Kind = "google.reconnect", Link = GoogleProvider.ReturnPath, TitleKey = "google.notify_reconnect";

    private sealed record Row(string[] Kinds, DateOnly? FirstDay, Dictionary<string, DateOnly> Back, Dictionary<string, DateOnly> Fresh, int FailStreak, string? Zone, string? Device, int? AccountNo, string? Account);

    /// <summary>The lease of this run is gone: it writes nothing more.</summary>
    private sealed class Stopped : Exception;

    public async Task RunAsync(CancellationToken ct)
    {
        if (registry.Find(GoogleProvider.Name) is null) return;
        // every connection has its row, due at once
        await db.ExecAsync("insert into google_sync (user_id, next_run_at) select user_id, $1 from outside_accounts where provider = 'google' on conflict (user_id) do nothing", ct, time.GetUtcNow());
        await TellReconnectAsync(ct);
        await db.ExecAsync("update google_sync s set told_reconnect = false from outside_accounts a where a.user_id = s.user_id and a.provider = 'google' and a.state = 'connected' and s.told_reconnect", ct);
        while (await ClaimAsync(ct) is { } claimed) await RunPersonAsync(claimed.Person, claimed.Lease, ct);
        await TellReconnectAsync(ct);
    }

    private sealed record Claim(Guid Person, Guid Lease);

    private async Task<Claim?> ClaimAsync(CancellationToken ct)
    {
        var lease = Guid.NewGuid();
        var now = time.GetUtcNow();
        var person = await db.QueryAsync("""
            update google_sync s set lease = $1, lease_until = $3
            where s.user_id = (
              select g.user_id from google_sync g
              join outside_accounts a on a.user_id = g.user_id and a.provider = 'google' and a.state = 'connected'
              join users u on u.id = g.user_id and u.state = 'active'
              where g.next_run_at <= $2 and (g.lease_until is null or g.lease_until < $2)
              order by g.next_run_at, g.user_id limit 1 for update of g skip locked)
            returning s.user_id
            """, static r => r.GetGuid(0), ct, lease, now, now + Lease);
        return person.Count == 0 ? null : new Claim(person[0], lease);
    }

    private async Task RunPersonAsync(Guid person, Guid lease, CancellationToken ct)
    {
        var started = time.GetUtcNow();
        var rows = await db.QueryAsync("""
            select kinds, first_day, back::text, fresh::text, fail_streak,
              (select value::text from user_settings t where t.user_id = s.user_id and t.key = 'zone'),
              (select value::text from user_settings t where t.user_id = s.user_id and t.key = 'zone_device'),
              account_no,
              (select account_label from outside_accounts a where a.user_id = s.user_id and a.provider = 'google')
            from google_sync s where user_id = $1 and lease = $2
            """, static r => new Row(r.GetFieldValue<string[]>(0), r.IsDBNull(1) ? null : r.GetFieldValue<DateOnly>(1), GoogleState.Days(r.GetString(2)), GoogleState.Days(r.GetString(3)),
                r.GetInt32(4), Value(r, 5), Value(r, 6), r.IsDBNull(7) ? null : r.GetInt32(7), r.IsDBNull(8) ? null : r.GetString(8)), ct, person, lease);
        if (rows.Count == 0 || rows[0].Account is not { } connected) return;
        var row = rows[0];
        var account = await GoogleState.AccountAsync(db, person, connected, ct);
        if (row.AccountNo != account)
        {
            // another account than the reading so far was made with: it begins anew, and writes only its own rows
            await db.ExecAsync("update google_sync set account_no = $3, first_day = null, back = '{}', fresh = '{}', failed = '{}' where user_id = $1 and lease = $2", ct, person, lease, account);
            row = row with { FirstDay = null, Back = [], Fresh = [] };
        }
        var total = GoogleChanges.None;
        var brought = new HashSet<string>(StringComparer.Ordinal);
        var failed = new HashSet<string>(StringComparer.Ordinal);
        var wanted = GoogleKinds.All.Where(row.Kinds.Contains).ToList();
        string? error = null, kindError = null;
        try
        {
            var zone = zones.Of(row.Zone, row.Device);
            var today = Day(started, zone);
            var first = row.FirstDay ?? today.AddDays(-FirstDays);
            var session = new Session(person, tokens, client);
            var reader = new GoogleHealthReader(person, account, zone, started, client.Limits.MaxPages);
            var back = row.Back;
            var fresh = row.Fresh;

            async Task PieceAsync(string kind, DateOnly from, DateOnly to, DateOnly? removeFrom)
            {
                var reading = await reader.ReadAsync(session, kind, from, to, ct);
                (DateOnly, DateOnly)? remove = removeFrom is { } since && since <= to ? (since > from ? since : from, to) : null;
                var changes = await ApplyAsync(person, lease, (account, connected), kind, reading, remove, ct);
                if (changes.Added + changes.Changed + changes.Removed > 0) brought.Add(kind);
                total += changes;
            }

            // one kind fails for itself; the connection and a rate limit end the run
            async Task KindAsync(string kind, Func<Task> read)
            {
                try { await read(); }
                catch (GoogleHealthException e) when (!e.NoAnswer && e.Code is not (GoogleCodes.Reconnect or GoogleCodes.RateLimited or GoogleCodes.NotLinked))
                {
                    failed.Add(kind);
                    kindError = e.Code;
                }
                catch (Exception e) when (e is not (GoogleHealthException or OutsideException or Stopped or OperationCanceledException))
                {
                    log.LogWarning("A kind could not be fetched from Google ({Type}).", e.GetType().Name);
                    failed.Add(kind);
                    kindError = GoogleCodes.Failed;
                }
            }

            // the last days again, since Google changes them later; and the days missed since this kind was last read well
            var recent = today.AddDays(1 - Window);
            foreach (var kind in wanted)
                await KindAsync(kind, async () =>
                {
                    var from = recent;
                    if (fresh.TryGetValue(kind, out var ok) && ok.AddDays(-1) < from) from = ok.AddDays(-1);
                    if (from < first) from = first;
                    for (var to = today; to >= from; to = to.AddDays(-PieceDays))
                        await PieceAsync(kind, Later(from, to.AddDays(1 - PieceDays)), to, recent);
                    fresh[kind] = today;
                    if (!back.TryGetValue(kind, out var held) || held > from) back[kind] = from;
                    await ReachedAsync(person, lease, first, back, fresh, ct);
                });

            // then back, piece by piece and kind by kind, until the first year is in
            while (wanted.Where(k => !failed.Contains(k) && back.TryGetValue(k, out var reached) && reached > first).ToList() is { Count: > 0 } owing)
                foreach (var kind in owing)
                    await KindAsync(kind, async () =>
                    {
                        var pieceFrom = Later(first, back[kind].AddDays(-PieceDays));
                        await PieceAsync(kind, pieceFrom, back[kind].AddDays(-1), null);
                        back[kind] = pieceFrom;
                        await ReachedAsync(person, lease, first, back, fresh, ct);
                    });
        }
        catch (Stopped) { return; }
        catch (GoogleHealthException e) { error = e.Code; }
        catch (OutsideException) { error = GoogleCodes.Unreachable; }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // the server stops: the next start goes on at once
            await db.ExecAsync("update google_sync set lease = null, lease_until = null where user_id = $1 and lease = $2", CancellationToken.None, person, lease);
            throw;
        }
        catch (Exception e)
        {
            log.LogWarning("A fetch from Google failed ({Type}).", e.GetType().Name);
            error = GoogleCodes.Failed;
        }
        if ((error ?? kindError) is { } code) log.LogInformation("A fetch from Google did not get everything ({Code}).", code);
        seal.Report(total.Unreadable);
        // a run that ended early, or read nothing at all, waits longer before the next one
        var nothing = error is not null || (wanted.Count > 0 && failed.Count == wanted.Count);
        await FinishAsync(person, lease, started, row.FailStreak, total, brought, failed, error ?? kindError, nothing, ct);
    }

    private async Task<GoogleChanges> ApplyAsync(Guid person, Guid lease, (int No, string Label) account, string kind, GoogleReading reading, (DateOnly, DateOnly)? remove, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        await using var tx = await SqlTx.BeginAsync(db, ct);
        // the row stays locked to the end of the write: a disconnect waits, then takes what was written with it
        var mine = await tx.QueryAsync("update google_sync set lease_until = $3 where user_id = $1 and lease = $2 returning kinds", static r => r.GetFieldValue<string[]>(0), ct, person, lease, now + Lease);
        if (mine.Count == 0) throw new Stopped();
        if (!mine[0].Contains(kind)) return GoogleChanges.None;
        // what was read belongs to the account the run began with: after a connect of another one nothing of it is written
        if ((await tx.QueryAsync("select 1 from outside_accounts where user_id = $1 and provider = 'google' and account_label = $2 for share", static _ => 1, ct, person, account.Label)).Count == 0) throw new Stopped();
        var changes = await GoogleApply.RunAsync(tx, seal, person, account.No, kind, reading, remove, now, ct);
        await tx.CommitAsync(ct);
        return changes;
    }

    private async Task ReachedAsync(Guid person, Guid lease, DateOnly first, Dictionary<string, DateOnly> back, Dictionary<string, DateOnly> fresh, CancellationToken ct)
    {
        if (await db.ExecAsync("update google_sync set first_day = $3, back = $4::jsonb, fresh = $5::jsonb, lease_until = $6 where user_id = $1 and lease = $2", ct,
                person, lease, first, JsonSerializer.Serialize(back), JsonSerializer.Serialize(fresh), time.GetUtcNow() + Lease) == 0) throw new Stopped();
    }

    private async Task FinishAsync(Guid person, Guid lease, DateTimeOffset started, int streak, GoogleChanges total, HashSet<string> brought, HashSet<string> failed, string? error, bool backOff, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var fails = backOff ? Math.Min(streak + 1, 10) : 0;
        var wait = !backOff ? Every + Spread * Random.Shared.NextDouble() : TimeSpan.FromTicks(Math.Min(Longest.Ticks, Every.Ticks * (1L << (fails - 1))));
        await using var tx = await SqlTx.BeginAsync(db, ct);
        // "fetch now" pressed while this run was at work: once more, at once
        var mine = await tx.ExecAsync("""
            update google_sync set lease = null, lease_until = null, last_run_at = $3, last_error = $4, fail_streak = $5, next_run_at = case when asked_at > $6 then $3 else $7 end, failed = $8
            where user_id = $1 and lease = $2
            """, ct, person, lease, now, error, fails, started, now + wait, GoogleKinds.All.Where(failed.Contains).ToArray());
        if (mine == 1)
        {
            await tx.ExecAsync("insert into google_runs (id, user_id, at, added, changed, removed, kinds, error, failed) values ($1, $2, $3, $4, $5, $6, $7, $8, $9)", ct,
                Base.Core.Ids.New(), person, now, total.Added, total.Changed, total.Removed, GoogleKinds.All.Where(brought.Contains).ToArray(), error, GoogleKinds.All.Where(failed.Contains).ToArray());
            await tx.ExecAsync($"delete from google_runs where user_id = $1 and id not in (select id from google_runs where user_id = $1 order by at desc, id desc limit {RunsKept})", ct, person);
        }
        await tx.CommitAsync(ct);
    }

    // one neutral notification for a connection that ended: fixed words, no value, no account
    private async Task TellReconnectAsync(CancellationToken ct)
    {
        var people = await db.QueryAsync("""
            update google_sync s set told_reconnect = true, last_error = 'google.reconnect'
            from outside_accounts a, users u
            where a.user_id = s.user_id and a.provider = 'google' and a.state = 'needs_reconnect' and u.id = s.user_id and u.state = 'active' and not s.told_reconnect
            returning s.user_id, (select value::text from user_settings t where t.user_id = s.user_id and t.key = 'lang')
            """, static r => (Person: r.GetGuid(0), Language: Value(r, 1)), ct);
        foreach (var one in people)
        {
            try
            {
                var title = WebUtility.HtmlDecode(Encoding.UTF8.GetString(texts.For(texts.Offers(one.Language) ? one.Language! : texts.Fallback).Get(TitleKey)));
                await notifier.SendAsync(one.Person, new NotificationDraft(Kind, title, "", Link, Key: Kind), ct);
            }
            catch (Exception e) when (e is NpgsqlException or InvalidOperationException)
            {
                log.LogWarning("A notification about a connection failed ({Type}).", e.GetType().Name);
                await db.ExecAsync("update google_sync set told_reconnect = false where user_id = $1", CancellationToken.None, one.Person);
            }
        }
    }

    private static DateOnly Day(DateTimeOffset at, TimeZoneInfo zone) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(at, zone).DateTime);

    private static DateOnly Later(DateOnly a, DateOnly b) => a > b ? a : b;

    private static string? Value(NpgsqlDataReader r, int at)
    {
        if (r.IsDBNull(at)) return null;
        try { return JsonSerializer.Deserialize<string>(r.GetString(at)); }
        catch (JsonException) { return null; }
    }

    /// <summary>The requests of one run with the person's token: a fresh one when it runs out, and after a 401 once more with a new one (the base decides when the connection has ended).</summary>
    private sealed class Session(Guid person, OutsideTokens tokens, GoogleHealthClient client) : IGoogleCall
    {
        public Task<JsonDocument> GetAsync(string path, CancellationToken ct) => SendAsync(token => client.GetAsync(person, token, path, ct), ct);

        public Task<JsonDocument> PostAsync(string path, string json, CancellationToken ct) => SendAsync(token => client.PostAsync(person, token, path, json, ct), ct);

        private async Task<string> TokenAsync(CancellationToken ct) => await tokens.AccessTokenAsync(person, GoogleProvider.Name, ct) ?? throw new GoogleHealthException(GoogleCodes.Reconnect);

        private async Task<JsonDocument> SendAsync(Func<string, Task<JsonDocument>> send, CancellationToken ct)
        {
            var token = await TokenAsync(ct);
            try { return await send(token); }
            catch (GoogleHealthException e) when (e.Unauthorized)
            {
                if (await tokens.RejectedAsync(person, GoogleProvider.Name, token, ct) == OutsideRejection.Reconnect) throw new GoogleHealthException(GoogleCodes.Reconnect);
                token = await TokenAsync(ct);
                try { return await send(token); }
                catch (GoogleHealthException again) when (again.Unauthorized)
                {
                    var ended = await tokens.RejectedAsync(person, GoogleProvider.Name, token, ct) == OutsideRejection.Reconnect;
                    throw new GoogleHealthException(ended ? GoogleCodes.Reconnect : GoogleCodes.Unreachable);
                }
            }
        }
    }
}

/// <summary>Looks every 20 seconds, at once when somebody asked. The round is a class of its own so a test runs one itself.</summary>
public sealed class GoogleSyncWorker(GoogleSyncRound round, GoogleSignal signal, ILogger<GoogleSyncWorker> log) : BackgroundService
{
    public static readonly TimeSpan Tick = TimeSpan.FromSeconds(20);

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        try
        {
            while (!stop.IsCancellationRequested)
            {
                try { await round.RunAsync(stop); }
                catch (Exception e) when (e is not OperationCanceledException) { log.LogWarning("A round of fetching from Google failed ({Type}).", e.GetType().Name); }
                await signal.WaitAsync(Tick, stop);
            }
        }
        catch (OperationCanceledException) { /* the server stops */ }
    }
}
