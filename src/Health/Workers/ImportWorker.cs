using System.Globalization;
using Base.Data;
using Health.AppleHealth;
using Npgsql;

namespace Health.Import;

/// <summary>
/// Reads the files that wait, one after the other (one file at a time keeps the memory flat). All of a run happens in one transaction: it is <c>ready</c> with everything or it is <c>failed</c> with nothing. That
/// transaction sets its own time limits (a shared server may end a statement after 30 s), and a run ends after <see cref="ImportLimits.MaxRun"/> or when its row is no longer <c>reading</c> (cancelled, the account
/// removed). The file is deleted afterwards, also after a failure. A log line holds the code or the type of a fault, never a value, a name or a message.
/// </summary>
public sealed class ImportRound(NpgsqlDataSource db, ImportFiles files, ImportLimits limits, TimeProvider time, ILogger<ImportRound> log)
{
    /// <summary>At the start of the server: a run that was being read is over, and no file stays.</summary>
    public async Task RecoverAsync(CancellationToken ct)
    {
        await db.ExecAsync("update imports set state = 'failed', error = $1, finished_at = $2, updated_at = now() where state = 'reading'", ct, ImportRefused.Restart, time.GetUtcNow());
        files.DeleteAll();
    }

    /// <summary>Reads every run that waits.</summary>
    public async Task RunAsync(CancellationToken ct)
    {
        while (true)
        {
            var next = await db.QueryAsync("select id, user_id, zone from imports where state = 'reading' order by started_at limit 1", static r => (Id: r.GetGuid(0), Person: r.GetGuid(1), Zone: r.GetString(2)), ct);
            if (next.Count == 0) return;
            await ReadAsync(next[0].Id, next[0].Person, next[0].Zone, ct);
        }
    }

    private async Task ReadAsync(Guid id, Guid person, string zoneId, CancellationToken ct)
    {
        using var deadline = new CancellationTokenSource(limits.MaxRun);
        using var unwanted = new CancellationTokenSource();
        using var run = CancellationTokenSource.CreateLinkedTokenSource(ct, deadline.Token, unwanted.Token);
        using var over = new CancellationTokenSource();
        var watching = WatchAsync(id, unwanted, over.Token);
        try
        {
            var zone = TimeZoneInfo.TryFindSystemTimeZoneById(zoneId, out var found) ? found : TimeZoneInfo.Utc;
            await using var connection = await db.OpenConnectionAsync(run.Token);
            await using var transaction = await connection.BeginTransactionAsync(run.Token);
            var tx = SqlTx.Over(connection, transaction);
            // the role's own limits are made for requests: a large file is copied and sorted for longer (set_config with true is "set local")
            await tx.ExecAsync("select set_config('statement_timeout', $1, true), set_config('idle_in_transaction_session_timeout', $1, true)", run.Token,
                Math.Max(1, (long)limits.MaxRun.TotalMilliseconds).ToString(CultureInfo.InvariantCulture));
            await Staging.CreateAsync(tx, run.Token);
            DateTimeOffset? exported;
            using (var zip = ExportZip.Open(files.PathOf(id), limits, run.Token))
            using (var xml = zip.OpenMain())
            using (var reader = xml.Reader())
                exported = await Staging.CopyAsync(connection, reader, zone, limits, run.Token);
            await Staging.WriteAsync(tx, id, person, await Rules.CollectAsync(connection, person, zone, exported, limits, run.Token), run.Token);
            // cancelled in the meantime: nothing is kept
            if (await tx.ExecAsync("update imports set state = 'ready', finished_at = $2, updated_at = now() where id = $1 and state = 'reading'", run.Token, id, time.GetUtcNow()) == 1) await transaction.CommitAsync(run.Token);
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            if (unwanted.IsCancellationRequested)
            {
                log.LogInformation("An import was stopped: its run is no longer open.");
                return;
            }
            var code = e switch
            {
                _ when deadline.IsCancellationRequested => ImportRefused.Timeout,
                ImportRefused refused => refused.Code,
                System.Xml.XmlException => ImportRefused.Broken,
                InvalidDataException => ImportRefused.Zip,
                _ => ImportRefused.Failed,
            };
            log.LogWarning("An import failed ({Code}, {Type}).", code, e.GetType().Name);
            await db.ExecAsync("update imports set state = 'failed', error = $2, finished_at = $3, updated_at = now() where id = $1 and state = 'reading'", CancellationToken.None, id, code, time.GetUtcNow());
        }
        finally
        {
            await over.CancelAsync();
            await watching;
            // a stop of the server leaves the run "reading": the next start marks it failed
            files.Delete(id);
        }
    }

    // beside the reading: a run that was cancelled, or removed with its account, stops
    private async Task WatchAsync(Guid id, CancellationTokenSource unwanted, CancellationToken over)
    {
        using var timer = new PeriodicTimer(limits.Watch);
        try
        {
            while (await timer.WaitForNextTickAsync(over))
            {
                try
                {
                    if ((await db.QueryAsync("select 1 from imports where id = $1 and state = 'reading'", static _ => 1, over, id)).Count > 0) continue;
                    await unwanted.CancelAsync();
                    return;
                }
                catch (Exception e) when (e is not OperationCanceledException) { log.LogWarning("An import could not be looked at ({Type}).", e.GetType().Name); }
            }
        }
        catch (OperationCanceledException) { /* the run is over */ }
    }
}

/// <summary>Looks every few seconds. The round is a class of its own so a test runs one itself.</summary>
public sealed class ImportWorker(ImportRound round, ILogger<ImportWorker> log) : BackgroundService
{
    public static readonly TimeSpan Tick = TimeSpan.FromSeconds(3);

    public override async Task StartAsync(CancellationToken cancellationToken)
    {
        // before the server answers, so a new upload is not taken for a left one
        await round.RecoverAsync(cancellationToken);
        await base.StartAsync(cancellationToken);
    }

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        using var timer = new PeriodicTimer(Tick);
        try
        {
            do
            {
                try { await Task.Run(() => round.RunAsync(stop), stop); }
                catch (Exception e) when (e is not OperationCanceledException) { log.LogWarning("A round of imports failed ({Type}).", e.GetType().Name); }
            } while (await timer.WaitForNextTickAsync(stop));
        }
        catch (OperationCanceledException) { /* the server stops */ }
    }
}
