namespace Health.Import;

/// <summary>The states of an import run, as the table holds them.</summary>
public static class ImportStates
{
    public const string Reading = "reading", Ready = "ready", Taken = "taken", Failed = "failed", Cancelled = "cancelled", Undone = "undone";
}

/// <summary>A file that is not taken, with the stable code of the reason. The message is the code: nothing of the file goes into a log or an error.</summary>
public sealed class ImportRefused(string code) : Exception(code)
{
    public const string TooLarge = "import.too_large", Ratio = "import.ratio", Zip = "import.zip", NotHealth = "import.not_health", Broken = "import.broken", Restart = "import.restart", Failed = "import.failed";

    public string Code { get; } = code;
}

/// <summary>The limits of a file: the upload, what comes out of the ZIP, unpacked bytes for each byte of the ZIP, the size of the list of the ZIP and the records that are kept.</summary>
public sealed record ImportLimits(long MaxUpload = 500L * 1024 * 1024, long MaxUnpacked = 6L * 1024 * 1024 * 1024, int MaxRatio = 200, int MaxDirectoryBytes = 8 * 1024 * 1024, int MaxRecords = 8_000_000);

/// <summary>What one import brings of one kind (<c>workout</c> is the training): the rows that are new, the rows that are there already, the days they span and the devices or apps they came from.</summary>
public sealed record ImportKind(string Kind, int New, int AlreadyThere, DateOnly? From, DateOnly? To, IReadOnlyList<string> Sources);

/// <summary>One import run. <see cref="Kinds"/> is the preview while the state is <c>ready</c>, and what was taken afterwards.</summary>
public sealed record ImportView(Guid Id, string State, string? Error, DateTimeOffset StartedAt, DateTimeOffset? FinishedAt, DateTimeOffset? TakenAt, DateTimeOffset? UndoneAt, DateOnly? From, DateOnly? To, IReadOnlyList<ImportKind> Kinds);

/// <summary>Where the uploaded files wait to be read: the folder <c>imports</c> of the data folder. The name is made from the run's id alone.</summary>
public sealed record ImportFiles(string Folder)
{
    public string PathOf(Guid id) => Path.Combine(Folder, id.ToString("N") + ".zip");

    public void Delete(Guid id)
    {
        try { File.Delete(PathOf(id)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* swept at the next start */ }
    }

    public void DeleteAll()
    {
        if (!Directory.Exists(Folder)) return;
        foreach (var file in Directory.EnumerateFiles(Folder, "*.zip")) File.Delete(file);
    }
}
