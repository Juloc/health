namespace Health.Entries;

/// <summary>The two permissions of the app (SEC-03), written once; the roles of <c>HealthHost</c> hold them.</summary>
public static class Perms
{
    public const string Read = "health.read", Write = "health.write";
}
