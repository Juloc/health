using Base.Web;
using Health.Entries;

namespace Health.GoogleHealth;

/// <summary>
/// Google as the base's outside provider for this app (GUIDE "Connect an outside account"): exactly the four scopes that only read, the Google Health API for the set-up guide, the page of the sources as the way back and the hook that tells which account a
/// grant is for. The account is told by Google's number of the person in the Health API (<c>users/me/identity</c>), which every one of the four scopes allows, so no further scope is asked for and no address is ever read.
/// </summary>
public static class GoogleProvider
{
    public const string Name = OutsideProviders.GoogleName;

    public const string ReturnPath = "/quellen";

    private const string Prefix = "https://www.googleapis.com/auth/googlehealth.";

    public static readonly IReadOnlyList<string> Scopes =
    [
        Prefix + "activity_and_fitness.readonly",
        Prefix + "health_metrics_and_measurements.readonly",
        Prefix + "sleep.readonly",
        Prefix + "nutrition.readonly",
    ];

    /// <summary>The provider with the hook that asks <paramref name="client"/> for the account. A person who never set up the app "Google Health" has no account here: nothing is kept, and <see cref="LinkProbe"/> says why.</summary>
    public static OutsideProvider Of(Func<GoogleHealthClient> client) => OutsideProviders.Google(Scopes, ReturnPath,
        async (request, ct) =>
        {
            try { return await client().IdentityAsync(request.AccessToken, ct) is { } id ? new OutsideIdentity(id) : null; }
            catch (GoogleHealthException e)
            {
                LinkProbe.Note(e.Code);
                return null;
            }
        },
        permission: Perms.Write, guideApis: [GoogleHealthClient.Host]);
}

/// <summary>
/// Why the account could not be told, for the one service that finishes a connect: the base's hook answers only "unknown". The service starts a probe before it finishes, and the hook, which runs inside that call, writes the code into it.
/// </summary>
public sealed class LinkProbe
{
    private static readonly AsyncLocal<LinkProbe?> Current = new();

    public string? Code { get; private set; }

    public static LinkProbe Start() => Current.Value = new LinkProbe();

    internal static void Note(string code)
    {
        if (Current.Value is { } probe) probe.Code = code;
    }
}
