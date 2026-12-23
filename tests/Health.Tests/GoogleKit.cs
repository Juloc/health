using System.Net;
using System.Text.RegularExpressions;
using Base.Accounts;
using Base.Core;
using Base.Service;
using Base.Web;
using Health.GoogleHealth;
using Health.Sources;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;
using static Health.Tests.ToolHarness;

namespace Health.Tests;

/// <summary>Every line the app logs during a test, for the check that no token, value or account is in one.</summary>
internal sealed class KeptLog : ILoggerProvider, ILogger
{
    private readonly List<string> _lines = [];

    public string All { get { lock (_lines) return string.Join('\n', _lines); } }

    public ILogger CreateLogger(string categoryName) => this;

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        lock (_lines) _lines.Add(formatter(state, exception) + " " + exception);
    }

    public void Dispose() { }
}

/// <summary>
/// The app with the base's stand-in for outside accounts on (Development, BASE_OUTSIDE_STANDIN) and the stand-in of the Google Health API (<see cref="FakeHealth"/>) behind the app's own client, and what the Google tests need: a connect through the
/// base's doors, a round of the worker, the rows. Every account and value is made up.
/// </summary>
internal sealed class GoogleWorld : IAsyncDisposable
{
    private const string FlowCookie = "health_oflow_google";

    private sealed class ToApp : HttpMessageHandler
    {
        public HttpMessageHandler? App;
        public List<string> Hosts { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            lock (Hosts) Hosts.Add(request.RequestUri!.Host);
            return new HttpMessageInvoker(App!).SendAsync(request, ct);
        }
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public AppKit Kit { get; private set; } = null!;
    public FakeHealth Google { get; } = new();
    public KeptLog Log { get; } = new();
    public Person Anna { get; private set; } = null!;          // a member
    public HttpClient Http { get; private set; } = null!;
    private readonly ToApp _oauth = new();

    public IReadOnlyList<string> OauthHosts { get { lock (_oauth.Hosts) return [.. _oauth.Hosts]; } }

    public OutsideStandInState OAuth => Svc<OutsideStandInState>(Kit);
    public GoogleSyncRound Round => Svc<GoogleSyncRound>(Kit);
    public NpgsqlDataSource Db => Svc<NpgsqlDataSource>(Kit);

    /// <param name="clock">A clock that only moves when told to; without one the system's.</param>
    /// <param name="limits">The client's limits; without any: no wait between requests and short waits before a retry.</param>
    public static async Task<GoogleWorld> StartAsync(TimeProvider? clock = null, GoogleHealthLimits? limits = null)
    {
        var w = new GoogleWorld();
        w.Kit = await AppKit.StartAsync(background: false, log: w.Log, more: b =>
        {
            b.Environment.EnvironmentName = "Development";
            b.Configuration[OutsideStandInGuard.Variable] = "http://localhost";
            if (clock is not null) b.Services.AddSingleton(clock);
            b.Services.AddSingleton(new OutsideHttp(new HttpClient(w._oauth)));
            b.Services.AddSingleton(new GoogleHealthTransport(w.Google));
            b.Services.AddSingleton(limits ?? new GoogleHealthLimits { Between = TimeSpan.Zero, Retries = [TimeSpan.FromMilliseconds(5), TimeSpan.FromMilliseconds(5)] });
        });
        w._oauth.App = w.Kit.App.GetTestServer().CreateHandler();
        w.Http = new HttpClient(w.Kit.App.GetTestServer().CreateHandler()) { BaseAddress = new Uri("http://localhost") };
        w.Google.AccountOf = w.OAuth.AccountOf;
        w.Anna = await AddAsync(w.Kit, "Anna");
        await Svc<OutsideStore>(w.Kit).SetClientAsync(GoogleProvider.Name, "standin-client", OutsideStandInGuard.Secret);
        return w;
    }

    public async ValueTask DisposeAsync()
    {
        Http.Dispose();
        await Kit.DisposeAsync();
    }

    // ---- the connect, through the base's doors ----

    public async Task<Caller> CallerOfAsync(Person person)
    {
        await using var scope = Kit.App.Services.CreateAsyncScope();
        return (await scope.ServiceProvider.GetRequiredService<RequestScope>().ResolveCallerAsync(person.Session, Ct))!;
    }

    private static string Session(Person person) => Cookies.SessionName(new AppId(HealthHost.AppIdValue), https: false) + "=" + person.Session;

    /// <summary>The whole way: the button of the card, the consent at the stand-in, the way back, the finishing step under the person's own session.</summary>
    public async Task<Result<None>> ConnectAsync(Person person, string account)
    {
        await ComeBackAsync(person, account);
        return await ToolHarness.RunAsync(Kit, person, Svc<FinishGoogle>(Kit), new None());
    }

    /// <summary>The way to Google and back, without the finishing step.</summary>
    public async Task ComeBackAsync(Person person, string account)
    {
        OAuth.Account = account;
        var connect = new HttpRequestMessage(HttpMethod.Post, OutsidePaths.Connect(GoogleProvider.Name))
        {
            Content = new FormUrlEncodedContent([new("_token", (await CallerOfAsync(person)).FormToken)]),
        };
        connect.Headers.Add("Cookie", Session(person));
        connect.Headers.Add("Origin", "http://localhost");
        var begun = await Http.SendAsync(connect, Ct);
        Assert.Equal(HttpStatusCode.OK, begun.StatusCode);
        var address = WebUtility.HtmlDecode(Regex.Match(await begun.Content.ReadAsStringAsync(Ct), "href=\"(http://localhost/standin[^\"]+)\"").Groups[1].Value);
        var cookie = begun.Headers.GetValues("Set-Cookie").Select(c => c.Split(';')[0]).First(c => c.StartsWith(FlowCookie + "=", StringComparison.Ordinal));
        var consent = await Http.GetAsync(address, Ct);
        Assert.Equal(HttpStatusCode.Redirect, consent.StatusCode);
        var back = new HttpRequestMessage(HttpMethod.Get, new Uri(new Uri("http://localhost"), consent.Headers.Location!.ToString()));
        back.Headers.Add("Cookie", cookie);
        Assert.Equal(HttpStatusCode.OK, (await Http.SendAsync(back, Ct)).StatusCode);
    }

    // ---- the worker and the rows ----

    public Task RunAsync() => Round.RunAsync(Ct);

    /// <summary>Makes the person due again and runs a round.</summary>
    public async Task AgainAsync(Person person)
    {
        await ExecAsync("update google_sync set next_run_at = $2 where user_id = $1", person.Id, DateTimeOffset.UnixEpoch);
        await RunAsync();
    }

    public async Task ExecAsync(string sql, params object?[] args)
    {
        await using var command = Db.CreateCommand(sql);
        foreach (var a in args) command.Parameters.Add(new NpgsqlParameter { Value = a ?? DBNull.Value });
        await command.ExecuteNonQueryAsync(Ct);
    }

    public async Task<T?> ScalarAsync<T>(string sql, params object?[] args)
    {
        await using var command = Db.CreateCommand(sql);
        foreach (var a in args) command.Parameters.Add(new NpgsqlParameter { Value = a ?? DBNull.Value });
        return await command.ExecuteScalarAsync(Ct) is { } v and not DBNull ? (T)v : default;
    }

    public Task<long> CountAsync(string sql, params object?[] args) => ScalarAsync<long>(sql, args);

    /// <summary>The person's values of a kind as a tool lists them: day (of the moment), value, source; newest first.</summary>
    public async Task<List<(DateOnly Day, decimal Value, string Source)>> ValuesAsync(Person person, string kind)
    {
        var (error, body) = await CallAsync(Kit, person, "list_entries", new { kind });
        Assert.False(error, body?.ToJsonString());
        var items = P(body, "items") ?? body;
        return [.. items!.AsArray().Select(i => (DateOnly.FromDateTime(P(i, "at")!.GetValue<DateTimeOffset>().UtcDateTime), P(i, "value")!.GetValue<decimal>(), P(i, "source")!.GetValue<string>()))];
    }

    public async Task<string> PageAsync(Person person, string url)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Add("Cookie", Session(person));
        request.Headers.Add("Accept-Language", "de");
        request.Headers.Add("Accept", "text/html");
        var response = await Kit.Client.SendAsync(request, Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{url}: {(int)response.StatusCode}");
        return WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync(Ct));
    }

    /// <summary>A form as a browser without script posts it.</summary>
    public async Task<HttpResponseMessage> PostAsync(Person person, string url, params (string Name, string Value)[] fields)
    {
        var token = (await CallerOfAsync(person)).FormToken;
        var request = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new FormUrlEncodedContent(new[] { ("_token", token) }.Concat(fields).Select(f => new KeyValuePair<string, string>(f.Item1, f.Item2))),
        };
        request.Headers.Add("Cookie", Session(person));
        request.Headers.Add("Origin", "http://localhost");
        request.Headers.Add("Accept-Language", "de");
        request.Headers.Add("Accept", "text/html");
        return await Kit.Client.SendAsync(request, Ct);
    }
}
