using Base.Core;
using Base.Service;
using Health.Entries;

namespace Health.Import;

/// <param name="Content">The bytes of the <c>export.zip</c>.</param>
public sealed record ImportUpload(Stream Content);

/// <summary>
/// Takes an Apple Health export file in: it is written to the data folder under a name made from the run's id, and the run waits for the worker (<c>Workers/ImportWorker.cs</c>). One run per person at a time (the index
/// <c>imports_one_run_idx</c>): a run that is being read or waits to be taken is cancelled first. The statement names the owner (DATA-03).
/// </summary>
[NoTool("a file comes from the person's device: a model has none to give")]
public sealed class StartImport(ImportFiles files, ImportLimits limits, Zones zones, TimeProvider? clock = null) : Service<ImportUpload, Guid>
{
    public override ServiceInfo Info => new(Op.Write, Perms.Write);

    protected override async ValueTask<Result<Guid>> Run(Call<ImportUpload> c)
    {
        var id = Ids.New();
        var made = await c.Tx.ExecAsync("""
            insert into imports (id, user_id, file_kind, state, zone, started_at, created_by, updated_by) values ($1, $2, 'apple', 'reading', $3, $4, $2, $2)
            on conflict (user_id) where state in ('reading', 'ready') do nothing
            """, c.Ct, id, c.UserId, zones.For(c.Caller).Id, (clock ?? TimeProvider.System).GetUtcNow());
        if (made != 1) return Error.Conflict("import.running", "An import is already open.");

        var keep = false;
        try
        {
            Directory.CreateDirectory(files.Folder);
            await using var file = new FileStream(files.PathOf(id), FileMode.CreateNew, FileAccess.Write);
            var buffer = new byte[128 * 1024];
            long total = 0;
            for (int n; (n = await c.In.Content.ReadAsync(buffer, c.Ct)) > 0;)
            {
                if ((total += n) > limits.MaxUpload) return Error.Invalid(ImportRefused.TooLarge, "The file is too large.");
                await file.WriteAsync(buffer.AsMemory(0, n), c.Ct);
            }
            keep = true;
            return id;
        }
        finally
        {
            if (!keep) files.Delete(id);
        }
    }
}
