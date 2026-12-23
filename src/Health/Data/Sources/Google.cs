using Health.Entries;

namespace Health.Sources;

/// <summary>What can come from Google Health: the body values of these kinds and the training. Blood pressure and mood are not in Google's API.</summary>
public static class GoogleKinds
{
    public const string Workout = "workout";

    public static readonly IReadOnlyList<string> All = [Kinds.Steps, Kinds.Sleep, Kinds.Weight, Kinds.Pulse, Kinds.Water, Workout];

    public static string NameKey(string kind) => Kinds.Find(kind)?.NameKey ?? "nav.training";
}

/// <summary>Why a fetch did not work, as a stable code; each has a text <c>err.&lt;code&gt;</c>.</summary>
public static class GoogleCodes
{
    /// <summary>The person never set up the app "Google Health" (Google's ACCOUNT_NOT_LINKED).</summary>
    public const string NotLinked = "google.not_linked";

    /// <summary>The connection ended: connect again.</summary>
    public const string Reconnect = "google.reconnect";

    public const string Forbidden = "google.forbidden", RateLimited = "google.rate_limited", Unreachable = "google.unreachable", Answer = "google.answer", Failed = "google.failed";
}

/// <summary>One thing Google would bring: a body value (a day's total for steps and water, a night for sleep) or, with the kind <c>workout</c>, a training (the minutes are its value).</summary>
internal sealed record GoogleItem(string Kind, string? Type, DateOnly Day, DateTimeOffset At, decimal Value, int? Distance, string? Source, string Key);

/// <summary>
/// What was read of one kind for some days. <see cref="Seen"/>: the identities Google still holds, also of a value outside the range (so it is not taken for gone). <see cref="Complete"/>: every point of the answer was understood;
/// only then does a value that is missing count as gone.
/// </summary>
internal sealed record GoogleReading(IReadOnlyList<GoogleItem> Items, IReadOnlySet<string> Seen, bool Complete);

/// <summary>One fetch as the card lists it: how many rows were new, changed and gone, which kinds brought something, the code when something failed and the kinds that could not be read.</summary>
public sealed record GoogleRunLine(DateTimeOffset At, int Added, int Changed, int Removed, IReadOnlyList<string> Kinds, string? Error, IReadOnlyList<string> Failed);

/// <summary>
/// What a person sees of their own Google connection. <see cref="State"/>: <c>none</c>, <c>connected</c>, <c>needs_reconnect</c>. <see cref="AccountEnd"/> is the end of Google's number for the account (never an address: the app does not ask for one).
/// <see cref="Waiting"/>: the person came back from Google and has to finish. <see cref="BackTo"/> is the day every kind that can be read is in back to; while it is after <see cref="FirstDay"/> the first year is still being read. <see cref="CanRestore"/>: what a disconnect
/// put into the bin can still be brought back.
/// </summary>
public sealed record GoogleStatus(string State, string? AccountEnd, bool HubClient, bool Waiting, IReadOnlyList<string> Kinds, DateOnly? FirstDay, DateOnly? BackTo, DateTimeOffset? LastRunAt, string? LastError,
    DateTimeOffset? NextRunAt, IReadOnlyList<GoogleRunLine> Runs, bool CanRestore, IReadOnlyList<string> Failed)
{
    public const string None = "none", Connected = "connected", NeedsReconnect = "needs_reconnect";

    public bool ReadingFirstYear => BackTo is { } back && FirstDay is { } first && back > first;
}
