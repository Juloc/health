using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Base.Web.Net;
using Health.Sources;

namespace Health.GoogleHealth;

/// <summary>The limits of the talk with Google: how long one answer may take, how large it may be, how far apart the requests of one person are (2 a second), and how long the client waits before it asks again after a 429 or a 5xx.</summary>
public sealed record GoogleHealthLimits
{
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(20);
    public int MaxBody { get; init; } = 4 * 1024 * 1024;
    public TimeSpan Between { get; init; } = TimeSpan.FromMilliseconds(500);

    /// <summary>The waits before each further try; their number is the number of further tries.</summary>
    public IReadOnlyList<TimeSpan> Retries { get; init; } = [TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(8)];

    /// <summary>A longer <c>Retry-After</c> of Google ends the run instead: it is tried again later.</summary>
    public TimeSpan MaxRetryAfter { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>Far more pages than a window of a month can hold; an answer that never ends stops here.</summary>
    public int MaxPages { get; init; } = 100;
}

/// <summary>How the requests leave the server: the base's guarded handler (public addresses only, port 443, no redirect, no proxy, no cookie). A test registers its own before the app does.</summary>
public sealed class GoogleHealthTransport(HttpMessageHandler handler)
{
    public HttpMessageHandler Handler => handler;

    public static GoogleHealthTransport Create() => new(Outbound.CreateHandler(new OutboundRules(Ports: new HashSet<int> { 443 })));
}

/// <summary>A request that did not work, as a stable code of <see cref="GoogleCodes"/>. It carries no word of Google, no address, no token and no value.</summary>
public sealed class GoogleHealthException(string code, bool unauthorized = false, bool noAnswer = false) : Exception(code)
{
    public string Code { get; } = code;

    /// <summary>Google could not be reached at all (no answer, not an answer about one kind).</summary>
    public bool NoAnswer { get; } = noAnswer;

    /// <summary>Google refused the token (401).</summary>
    public bool Unauthorized { get; } = unauthorized;
}

/// <summary>
/// The Google Health API (v4), read only. The host is fixed; the token goes in the header, never in an address; an address holds only the data type and days. Unknown fields of an answer are ignored. Nothing is logged here.
/// </summary>
public sealed class GoogleHealthClient(GoogleHealthTransport transport, GoogleHealthLimits limits, TimeProvider clock) : IDisposable
{
    public const string Host = "health.googleapis.com";

    private const string Root = "https://" + Host + "/v4/";

    private readonly HttpClient _http = new(transport.Handler, disposeHandler: false) { Timeout = System.Threading.Timeout.InfiniteTimeSpan };
    private readonly ConcurrentDictionary<Guid, Pace> _paces = new();

    public GoogleHealthLimits Limits => limits;

    private sealed class Pace
    {
        public readonly SemaphoreSlim Gate = new(1, 1);
        public DateTimeOffset Next;
    }

    /// <summary>Google's number of the person the token is for, the same every time; null when the answer holds none.</summary>
    public async Task<string?> IdentityAsync(string token, CancellationToken ct)
    {
        using var answer = await GetAsync(Guid.Empty, token, "users/me/identity", ct);
        return answer.RootElement.TryGetProperty("healthUserId", out var id) && id.ValueKind == JsonValueKind.String && id.GetString() is { Length: > 0 and <= 200 } text ? text : null;
    }

    /// <param name="path">What follows <c>/v4/</c>, with its query.</param>
    public Task<JsonDocument> GetAsync(Guid person, string token, string path, CancellationToken ct) => SendAsync(person, token, () => new HttpRequestMessage(HttpMethod.Get, Root + path), ct);

    public Task<JsonDocument> PostAsync(Guid person, string token, string path, string json, CancellationToken ct) =>
        SendAsync(person, token, () => new HttpRequestMessage(HttpMethod.Post, Root + path) { Content = new StringContent(json, Encoding.UTF8, "application/json") }, ct);

    private async Task<JsonDocument> SendAsync(Guid person, string token, Func<HttpRequestMessage> make, CancellationToken ct)
    {
        for (var attempt = 0; ; attempt++)
        {
            await WaitTurnAsync(person, ct);
            var (status, retryAfter, body) = await OnceAsync(token, make, ct);
            if (status == HttpStatusCode.OK) return Parse(body);
            if (status == HttpStatusCode.Unauthorized) throw new GoogleHealthException(GoogleCodes.Reconnect, unauthorized: true);
            if (status == HttpStatusCode.TooManyRequests || (int)status >= 500)
            {
                var code = status == HttpStatusCode.TooManyRequests ? GoogleCodes.RateLimited : GoogleCodes.Unreachable;
                if (attempt >= limits.Retries.Count || retryAfter > limits.MaxRetryAfter) throw new GoogleHealthException(code);
                var wait = retryAfter is { } asked && asked > limits.Retries[attempt] ? asked : limits.Retries[attempt];
                await Task.Delay(wait, ct);
                continue;
            }
            if (Reason(body) == "ACCOUNT_NOT_LINKED") throw new GoogleHealthException(GoogleCodes.NotLinked);
            throw new GoogleHealthException(status == HttpStatusCode.Forbidden ? GoogleCodes.Forbidden : GoogleCodes.Answer);
        }
    }

    private async Task WaitTurnAsync(Guid person, CancellationToken ct)
    {
        var pace = _paces.GetOrAdd(person, _ => new Pace());
        await pace.Gate.WaitAsync(ct);
        try
        {
            var wait = pace.Next - clock.GetUtcNow();
            if (wait > TimeSpan.Zero) await Task.Delay(wait < limits.Between ? wait : limits.Between, ct);
            pace.Next = clock.GetUtcNow() + limits.Between;
        }
        finally { pace.Gate.Release(); }
    }

    // one request within the time limit, its body read up to the size limit
    private async Task<(HttpStatusCode Status, TimeSpan? RetryAfter, byte[] Body)> OnceAsync(string token, Func<HttpRequestMessage> make, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(limits.Timeout);
        try
        {
            using var request = make();
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit.Token);
            if (response.Content.Headers.ContentLength > limits.MaxBody) throw new GoogleHealthException(GoogleCodes.Answer);
            await using var stream = await response.Content.ReadAsStreamAsync(limit.Token);
            using var kept = new MemoryStream();
            var block = new byte[16 * 1024];
            int read;
            while ((read = await stream.ReadAsync(block, limit.Token)) > 0)
            {
                if (kept.Length + read > limits.MaxBody) throw new GoogleHealthException(GoogleCodes.Answer);
                kept.Write(block, 0, read);
            }
            return (response.StatusCode, response.Headers.RetryAfter?.Delta, kept.ToArray());
        }
        catch (Exception e) when (e is HttpRequestException or IOException or OperationCanceledException && !ct.IsCancellationRequested)
        {
            throw new GoogleHealthException(GoogleCodes.Unreachable, noAnswer: true);
        }
    }

    private static JsonDocument Parse(byte[] body)
    {
        try
        {
            var document = JsonDocument.Parse(body, new JsonDocumentOptions { MaxDepth = 32 });
            if (document.RootElement.ValueKind == JsonValueKind.Object) return document;
            document.Dispose();
        }
        catch (JsonException) { /* not JSON: the answer is broken */ }
        throw new GoogleHealthException(GoogleCodes.Answer);
    }

    // the reason of Google's error answer: error.details[].reason
    private static string? Reason(byte[] body)
    {
        try
        {
            using var document = JsonDocument.Parse(body, new JsonDocumentOptions { MaxDepth = 32 });
            if (document.RootElement.ValueKind != JsonValueKind.Object || !document.RootElement.TryGetProperty("error", out var error) || error.ValueKind != JsonValueKind.Object
                || !error.TryGetProperty("details", out var details) || details.ValueKind != JsonValueKind.Array) return null;
            foreach (var detail in details.EnumerateArray())
                if (detail.ValueKind == JsonValueKind.Object && detail.TryGetProperty("reason", out var reason) && reason.ValueKind == JsonValueKind.String) return reason.GetString();
            return null;
        }
        catch (JsonException) { return null; }
    }

    public void Dispose() => _http.Dispose();
}
