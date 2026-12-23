using Base.Core;
using Base.Service;
using Health.Entries;

namespace Health.Import;

/// <param name="Id">The upload <see cref="ImportUploads.ReceiveAsync"/> took in for this person.</param>
public sealed record ImportUpload(Guid Id);

/// <summary>
/// Makes a run of an uploaded Apple Health export file, which then waits for the worker (<c>Workers/ImportWorker.cs</c>); returns the run's id. Only an upload of the person who asks is found. One run per person at a
/// time (the index <c>imports_one_run_idx</c>): while one is being read or waits to be taken the upload is dropped. The statement names the owner (DATA-03).
/// </summary>
[NoTool("a file comes from the person's device: a model has none to give")]
public sealed class StartImport(ImportFiles files, Zones zones, TimeProvider? clock = null) : Service<ImportUpload, Guid>
{
    public override ServiceInfo Info => new(Op.Write, Perms.Write);

    protected override async ValueTask<Result<Guid>> Run(Call<ImportUpload> c)
    {
        var upload = files.UploadPath(c.UserId, c.In.Id);
        if (!File.Exists(upload)) return Error.NotFound();
        var id = Ids.New();
        var now = (clock ?? TimeProvider.System).GetUtcNow();
        var made = await c.Tx.ExecAsync("""
            insert into imports (id, user_id, file_kind, state, zone, started_at, created_by, updated_by) values ($1, $2, 'apple', 'reading', $3, $4, $2, $2)
            on conflict (user_id) where state in ('reading', 'ready') do nothing
            """, c.Ct, id, c.UserId, zones.For(c.Caller).Id, now);
        if (made != 1)
        {
            ImportFiles.Remove(upload);
            return Error.Conflict("import.running", "An import is already open.");
        }
        // the worker sweeps files of no run only when they are a few minutes old, so the new name is safe until the row is committed
        File.SetLastWriteTimeUtc(upload, now.UtcDateTime);
        File.Move(upload, files.PathOf(id));
        return id;
    }
}
