namespace Health.Import;

/// <summary>The states of an import run, as the table holds them.</summary>
public static class ImportStates
{
    public const string Reading = "reading", Ready = "ready", Taken = "taken", Failed = "failed", Cancelled = "cancelled", Undone = "undone";
}

/// <summary>A file that is not taken, with the stable code of the reason. The message is the code: nothing of the file goes into a log or an error.</summary>
public sealed class ImportRefused(string code) : Exception(code)
{
    public const string TooLarge = "import.too_large", Ratio = "import.ratio", Zip = "import.zip", NotHealth = "import.not_health", Broken = "import.broken", Restart = "import.restart", Failed = "import.failed", Timeout = "import.timeout";

    public string Code { get; } = code;
}

/// <summary>The limits of a file: the upload, what comes out of the ZIP, unpacked bytes for each byte of the ZIP, the size of the list of the ZIP , the records that are kept and the items the rules make of them (bounds the memory of a run, its preview and its taking).</summary>
public sealed record ImportLimits(long MaxUpload = 500L * 1024 * 1024, long MaxUnpacked = 6L * 1024 * 1024 * 1024, int MaxRatio = 200, int MaxDirectoryBytes = 8 * 1024 * 1024, int MaxRecords = 8_000_000,
    int MaxItems = 100_000)
{
    /// <summary>How long one run may take.</summary>
    public TimeSpan MaxRun { get; init; } = TimeSpan.FromMinutes(15);

    /// <summary>How often a run looks whether it is still wanted (cancelled, the account removed).</summary>
    public TimeSpan Watch { get; init; } = TimeSpan.FromSeconds(2);
}

/// <summary>A point of a line: a day, its value and, for blood pressure, the lower one.</summary>
public sealed record ImportPoint(DateOnly Day, decimal Value, decimal? Value2);

/// <summary>A point of the weight course: from the file (new), or a value the person has already.</summary>
public sealed record WeightPoint(DateOnly Day, decimal Value, bool FromFile);

/// <summary>A value the file would bring, to show what it looks like. <see cref="Value"/> of a training is its minutes.</summary>
public sealed record ImportExample(string Kind, string? Type, DateOnly Day, decimal Value, decimal? Value2, string? Source);

/// <summary>
/// What one import brings of one kind (<c>workout</c> is the training): the rows that are new, the rows that are there already, the days they span, the devices or apps they came from and a line of at most 30 points over the
/// whole span of the import. After taking, <see cref="New"/> is what was taken and the rest is empty.
/// </summary>
public sealed record ImportKind(string Kind, int New, int AlreadyThere, DateOnly? From, DateOnly? To, IReadOnlyList<string> Sources, IReadOnlyList<ImportPoint> Line);

/// <summary>
/// One import run. <see cref="Kinds"/> is the preview while the state is <c>ready</c>, with the devices, examples and weight course of all of it, and what was taken afterwards.
/// </summary>
public sealed record ImportView(Guid Id, string State, string? Error, DateTimeOffset StartedAt, DateTimeOffset? FinishedAt, DateTimeOffset? TakenAt, DateTimeOffset? UndoneAt, DateOnly? From, DateOnly? To,
    IReadOnlyList<ImportKind> Kinds, IReadOnlyList<string> Devices, IReadOnlyList<ImportExample> Examples, IReadOnlyList<WeightPoint> Weight)
{
    /// <summary>Staged values and the person's own weights that cannot be opened: the preview is without them.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public int LeftOut { get; init; }
}

/// <summary>
/// The folder <c>imports</c> of the data folder. A file that waits to be read is named by its run's id; an upload no run has claimed yet by the person and a random id (<c>.upload</c>, while it is written
/// <c>.upload.part</c>). No name comes from the person.
/// </summary>
public sealed record ImportFiles(string Folder)
{
    public string PathOf(Guid id) => Path.Combine(Folder, id.ToString("N") + ".zip");

    public string UploadPath(Guid person, Guid upload) => Path.Combine(Folder, $"up-{person:N}-{upload:N}.upload");

    public void Delete(Guid id) => Remove(PathOf(id));

    public static void Remove(string path)
    {
        try { File.Delete(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* a later round sweeps it */ }
    }

    public IReadOnlyList<string> All() => Directory.Exists(Folder) ? Directory.GetFiles(Folder) : [];
}
