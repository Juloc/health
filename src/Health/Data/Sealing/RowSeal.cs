using System.Text.Json;
using System.Text.Json.Serialization;
using Base.Accounts;
using Npgsql;

namespace Health.Sealing;

/// <summary>What a sealed text is bound to: the table (with the person and whatever else names the row) and the row's id. A text moved to another row or person does not open.</summary>
public readonly record struct Binding(string Table, Guid Row);

/// <summary>The bindings of the app's tables, each written in this one place. A row's binding never changes, or its text no longer opens.</summary>
public static class Bindings
{
    public static Binding Entry(Guid person, Guid id) => new("entries." + person.ToString("N"), id);

    public static Binding Workout(Guid person, Guid id) => new("workouts." + person.ToString("N"), id);

    public static Binding Medicine(Guid person, Guid id) => new("medicines." + person.ToString("N"), id);

    /// <summary>A goal has no id: it is the one of its person and kind.</summary>
    public static Binding Goal(Guid person, string kind) => new("goals." + kind, person);

    /// <summary>A staged item of an import: the run and the identity of the value.</summary>
    public static Binding Item(Guid person, Guid import, string externalKey) => new("import_items." + person.ToString("N") + "." + externalKey, import);

    /// <summary>A record of the raw staging of a run that is being read.</summary>
    public static Binding Raw(Guid person, Guid import, long seq) => new("import_raw." + person.ToString("N") + "." + seq.ToString(System.Globalization.CultureInfo.InvariantCulture), import);
}

/// <summary>The private part of an entry.</summary>
public sealed record EntryPart(decimal Value, decimal? Value2 = null, string? Note = null, string? Source = null);

/// <summary>The private part of a training.</summary>
public sealed record WorkoutPart(int Minutes, int? Distance = null, string? Note = null, string? Source = null);

/// <summary>The private part of a goal.</summary>
public sealed record GoalPart(decimal Target, decimal? Target2 = null);

/// <summary>The private part of a medicine.</summary>
public sealed record MedicinePart(string Name, string Dose = "", string Note = "");

/// <summary>The private part of a staged item of an import.</summary>
public sealed record ItemPart(decimal Value, decimal? Value2 = null, int? Distance = null, string? Source = null);

/// <summary>The private part of a raw record of a file that is being read.</summary>
public sealed record RawPart(decimal Value, decimal? Value2 = null);

/// <summary>
/// Seals and opens the private part of a row as one JSON text, with the base's <see cref="RowSecret"/> and nothing of its own: the key lies in the data folder, never in the database. What cannot be opened (another key, another row, damaged) is null,
/// never a zero; <see cref="Report"/> writes how many to the log, without an id or a value.
/// </summary>
public sealed class RowSeal(RowSecret secret, ILogger<RowSeal> log)
{
    private static readonly JsonSerializerOptions Json = new() { RespectRequiredConstructorParameters = true, RespectNullableAnnotations = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    public string Seal<T>(Binding to, T part) where T : class => secret.Seal(to.Table, to.Row, JsonSerializer.Serialize(part, Json));

    public T? Open<T>(Binding of, string? text) where T : class
    {
        if (secret.Open(of.Table, of.Row, text) is not { } plain) return null;
        try { return JsonSerializer.Deserialize<T>(plain, Json); }
        catch (JsonException) { return null; }
    }

    /// <summary>
    /// The private part of a row that is read: from the column <paramref name="sealedColumn"/>, or, while that is empty, from the plain columns (<paramref name="plain"/>). A row is one or the other; the start seals what is plain,
    /// and the plain columns go with a later migration.
    /// </summary>
    public T? Read<T>(NpgsqlDataReader r, int sealedColumn, Binding of, Func<NpgsqlDataReader, T> plain) where T : class =>
        r.IsDBNull(sealedColumn) ? plain(r) : Open<T>(of, r.GetString(sealedColumn));

    public void Report(int unreadable)
    {
        if (unreadable > 0) log.LogWarning("{Count} row(s) cannot be opened with the key of this server.", unreadable);
    }
}
