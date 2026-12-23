using Base.Data;
using Health.AppleHealth;
using Npgsql;

namespace Health.Import;

/// <summary>
/// Reads the files that wait, one after the other (one file at a time keeps the memory flat). All of a run happens in one transaction: it is <c>ready</c> with everything or it is <c>failed</c> with nothing. The file is deleted
/// afterwards, also after a failure. A log line holds the code or the type of a fault, never a value, a name or a message.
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
        try
        {
            var zone = TimeZoneInfo.TryFindSystemTimeZoneById(zoneId, out var found) ? found : TimeZoneInfo.Utc;
            await using var connection = await db.OpenConnectionAsync(ct);
            await using var transaction = await connection.BeginTransactionAsync(ct);
            var tx = SqlTx.Over(connection, transaction);
            await Staging.CreateAsync(tx, ct);
            DateTimeOffset? exported;
            using (var zip = ExportZip.Open(files.PathOf(id), limits))
            using (var xml = zip.OpenMain())
            using (var reader = xml.Reader())
                exported = await Staging.CopyAsync(connection, reader, zone, limits, ct);
            await Staging.WriteAsync(tx, id, person, await Rules.CollectAsync(connection, person, zone, exported, ct), ct);
            // cancelled in the meantime: nothing is kept
            if (await tx.ExecAsync("update imports set state = 'ready', finished_at = $2, updated_at = now() where id = $1 and state = 'reading'", ct, id, time.GetUtcNow()) == 1) await transaction.CommitAsync(ct);
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            var code = e switch
            {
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
            // a stop of the server leaves the run "reading": the next start marks it failed
            files.Delete(id);
        }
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
