using System.Security.Cryptography;
using System.Text;

namespace Health.Import;

/// <summary>One thing a file would bring: a body value (a day's total for steps, water and sleep) or, with the kind <c>workout</c>, a training (the minutes are its value).</summary>
internal sealed record Item(string Kind, string? Type, DateTimeOffset At, DateOnly Day, decimal Value, decimal? Value2, int? Distance, string? Source, string Key)
{
    public const string Workout = "workout";

    /// <summary>
    /// The identity of a fetched value: a hash of the person, the kind, the source and the start and end, never the value (a hash over a few possible values can be guessed back). A day's total has no one source; its start
    /// and end are the day.
    /// </summary>
    public static string Identity(Guid person, string kind, string? source, string start, string end) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', person.ToString("N"), kind, source ?? "", start, end))));
}
