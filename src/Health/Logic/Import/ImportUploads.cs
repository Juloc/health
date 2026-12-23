using System.Collections.Concurrent;
using Base.Core;

namespace Health.Import;

/// <summary>
/// Takes the bytes of an upload into the temporary folder, outside any transaction (a slow upload would end one that waits for it): the page calls <see cref="ReceiveAsync"/> with the signed-in person and then
/// <c>StartImport</c> with the id it returns. Nothing stays of an upload that fails, is too large or is broken off; one that nobody claims goes after an hour (<c>Workers/ImportWorker.cs</c>). One upload per person at a time.
/// </summary>
public sealed class ImportUploads(ImportFiles files, ImportLimits limits)
{
    private readonly ConcurrentDictionary<Guid, bool> _writing = new();

    public async Task<Result<Guid>> ReceiveAsync(Guid person, Stream content, CancellationToken ct)
    {
        if (!_writing.TryAdd(person, true)) return Error.Conflict("import.running", "An upload is already running.");
        var id = Guid.NewGuid();
        var path = files.UploadPath(person, id);
        var part = path + ".part";
        try
        {
            Directory.CreateDirectory(files.Folder);
            // an earlier upload of the person that was never claimed
            foreach (var old in Directory.GetFiles(files.Folder, $"up-{person:N}-*")) ImportFiles.Remove(old);
            await using (var file = new FileStream(part, FileMode.CreateNew, FileAccess.Write))
            {
                var buffer = new byte[128 * 1024];
                long total = 0;
                for (int n; (n = await content.ReadAsync(buffer, ct)) > 0;)
                {
                    if ((total += n) > limits.MaxUpload) return Error.Invalid(ImportRefused.TooLarge, "The file is too large.");
                    await file.WriteAsync(buffer.AsMemory(0, n), ct);
                }
            }
            File.Move(part, path);
            return id;
        }
        finally
        {
            ImportFiles.Remove(part);
            _writing.TryRemove(person, out _);
        }
    }
}
