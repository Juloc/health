using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Health.Tests;

/// <summary>What one account holds at the stand-in of the Google Health API. All of it made up.</summary>
internal sealed class FakeAccount
{
    public Dictionary<DateOnly, int> Steps { get; } = [];
    public Dictionary<DateOnly, decimal> Water { get; } = [];       // millilitres
    public List<JsonObject> Weight { get; } = [];
    public List<JsonObject> Pulse { get; } = [];
    public List<JsonObject> Sleep { get; } = [];
    public List<JsonObject> Exercise { get; } = [];
    public bool NotLinked { get; set; }
}

/// <summary>A request the stand-in got.</summary>
internal sealed record FakeRequest(string Method, string Host, string PathAndQuery, string Body, string? Token, DateTimeOffset At);

/// <summary>
/// A stand-in of the Google Health API (v4) for the tests alone, behind the app's own client: identity, the daily roll-up and the list with its filter and pages, in the shapes of Google's reference. It asks <see cref="AccountOf"/> whose token
/// it is (the base's stand-in hands them out). It answers only the host of the API and keeps every request.
/// </summary>
internal sealed class FakeHealth : HttpMessageHandler
{
    public Func<string, string?> AccountOf { get; set; } = _ => null;
    public Dictionary<string, FakeAccount> Accounts { get; } = [];
    public List<FakeRequest> Requests { get; } = [];
    public int PageSize { get; set; } = 1000;

    /// <summary>Answers for the next requests, before the data: a status with a body; -1 as status means "answer as always".</summary>
    public Queue<(int Status, string Body)> Next { get; } = new();

    /// <summary>Answers every request whose address holds this with that status.</summary>
    public (string Part, int Status, string Body)? Always { get; set; }

    /// <summary>Called with every request, before it is answered (a test changes the world in the middle of a run).</summary>
    public Func<FakeRequest, Task>? OnRequest { get; set; }

    public FakeAccount Account(string name)
    {
        lock (Accounts)
        {
            if (!Accounts.TryGetValue(name, out var a)) Accounts[name] = a = new FakeAccount();
            return a;
        }
    }

    // ---- the data, in the shapes of the reference ----

    private static JsonObject Date(DateOnly d) => new() { ["year"] = d.Year, ["month"] = d.Month, ["day"] = d.Day };

    private static string Stamp(DateTimeOffset t) => t.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);

    private static JsonObject Civil(DateTimeOffset local) => new() { ["date"] = Date(DateOnly.FromDateTime(local.DateTime)), ["time"] = new JsonObject { ["hours"] = local.Hour, ["minutes"] = local.Minute } };

    private static string Offset(DateTimeOffset local) => ((int)local.Offset.TotalSeconds).ToString(CultureInfo.InvariantCulture) + "s";

    public static JsonObject Source(string device, string form = "WATCH") => new() { ["platform"] = "HEALTH_KIT", ["device"] = new JsonObject { ["displayName"] = device, ["formFactor"] = form } };

    public static JsonObject WeightPoint(DateTimeOffset local, decimal kg, string device = "Made-up scale", string? name = null)
    {
        var point = new JsonObject
        {
            ["dataSource"] = Source(device, "SCALE"),
            ["weight"] = new JsonObject { ["sampleTime"] = new JsonObject { ["physicalTime"] = Stamp(local), ["utcOffset"] = Offset(local), ["civilTime"] = Civil(local) }, ["weightGrams"] = kg * 1000, ["someNewField"] = "ignored" },
        };
        if (name is not null) point["name"] = "users/me/dataTypes/weight/dataPoints/" + name;
        return point;
    }

    public static JsonObject PulsePoint(DateOnly day, int beats, string device = "Made-up watch") =>
        new() { ["dataSource"] = Source(device), ["dailyRestingHeartRate"] = new JsonObject { ["date"] = Date(day), ["beatsPerMinute"] = beats.ToString(CultureInfo.InvariantCulture) } };

    public static JsonObject SleepPoint(DateTimeOffset start, DateTimeOffset end, int asleep, string device = "Made-up watch", bool nap = false, string form = "WATCH") => new()
    {
        ["dataSource"] = Source(device, form),
        ["sleep"] = new JsonObject
        {
            ["interval"] = new JsonObject { ["startTime"] = Stamp(start), ["startUtcOffset"] = Offset(start), ["endTime"] = Stamp(end), ["endUtcOffset"] = Offset(end), ["civilStartTime"] = Civil(start), ["civilEndTime"] = Civil(end) },
            ["type"] = "STAGES",
            ["metadata"] = new JsonObject { ["nap"] = nap },
            ["summary"] = new JsonObject { ["minutesAsleep"] = asleep.ToString(CultureInfo.InvariantCulture), ["minutesAwake"] = "20" },
        },
    };

    public static JsonObject ExercisePoint(DateTimeOffset start, int minutes, string type = "RUNNING", int? metres = null, string device = "Made-up watch", string? name = null)
    {
        var end = start.AddMinutes(minutes + 3);
        var exercise = new JsonObject
        {
            ["interval"] = new JsonObject { ["startTime"] = Stamp(start), ["startUtcOffset"] = Offset(start), ["endTime"] = Stamp(end), ["endUtcOffset"] = Offset(end), ["civilStartTime"] = Civil(start) },
            ["exerciseType"] = type,
            ["activeDuration"] = (minutes * 60).ToString(CultureInfo.InvariantCulture) + "s",
        };
        if (metres is { } m) exercise["metricsSummary"] = new JsonObject { ["distanceMillimeters"] = m * 1000 };
        var point = new JsonObject { ["dataSource"] = Source(device), ["exercise"] = exercise };
        if (name is not null) point["name"] = "users/me/dataTypes/exercise/dataPoints/" + name;
        return point;
    }

    // ---- the answers ----

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var uri = request.RequestUri!;
        var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct);
        var token = request.Headers.Authorization?.Parameter;
        var got = new FakeRequest(request.Method.Method, uri.Host, uri.PathAndQuery, body, token, DateTimeOffset.UtcNow);
        lock (Requests) Requests.Add(got);
        if (OnRequest is { } on) await on(got);
        if (uri.Scheme != "https" || uri.Host != "health.googleapis.com") return Answer(599, "another host");
        lock (Next)
            if (Next.Count > 0 && Next.Dequeue() is var (status, text) && status >= 0) return Answer(status, text);
        if (Always is { } always && uri.PathAndQuery.Contains(always.Part, StringComparison.Ordinal)) return Answer(always.Status, always.Body);
        if (token is null || AccountOf(token) is not { } name) return Answer(401, """{"error":{"code":401,"status":"UNAUTHENTICATED"}}""");
        var account = Account(name);
        if (account.NotLinked)
            return Answer(400, """{"error":{"code":400,"status":"FAILED_PRECONDITION","message":"The account is not linked to Google Health.","details":[{"@type":"type.googleapis.com/google.rpc.ErrorInfo","reason":"ACCOUNT_NOT_LINKED","domain":"health.googleapis.com"}]}}""");
        var path = uri.AbsolutePath;
        if (path == "/v4/users/me/identity") return Ok(new JsonObject { ["name"] = "users/me/identity", ["healthUserId"] = "made-up-user-" + name });
        var type = path.Split('/')[5];
        return path.EndsWith(":dailyRollUp", StringComparison.Ordinal) ? Rollup(account, type, JsonNode.Parse(body)!) : List(account, type, uri);
    }

    private HttpResponseMessage Rollup(FakeAccount account, string type, JsonNode asked)
    {
        static DateOnly Read(JsonNode d) => new(d["year"]!.GetValue<int>(), d["month"]!.GetValue<int>(), d["day"]!.GetValue<int>());
        DateOnly from = Read(asked["range"]!["start"]!["date"]!), to = Read(asked["range"]!["end"]!["date"]!);
        Assert.InRange(to.DayNumber - from.DayNumber, 1, 90);
        var points = new List<JsonObject>();
        foreach (var day in (type == "steps" ? (IEnumerable<DateOnly>)account.Steps.Keys : account.Water.Keys).Where(d => d >= from && d < to).Order())
        {
            var point = new JsonObject { ["civilStartTime"] = new JsonObject { ["date"] = Date(day) }, ["civilEndTime"] = new JsonObject { ["date"] = Date(day.AddDays(1)) } };
            if (type == "steps") point["steps"] = new JsonObject { ["countSum"] = account.Steps[day].ToString(CultureInfo.InvariantCulture) };
            else point["hydrationLog"] = new JsonObject { ["amountConsumed"] = new JsonObject { ["millilitersSum"] = account.Water[day] } };
            points.Add(point);
        }
        return Page("rollupDataPoints", points, asked["pageToken"]?.GetValue<string>());
    }

    private HttpResponseMessage List(FakeAccount account, string type, Uri uri)
    {
        var query = System.Web.HttpUtility.ParseQueryString(uri.Query);
        var filter = query["filter"]!;
        // field >= "from" AND field < "to"
        var parts = filter.Split('"');
        DateOnly from = DateOnly.ParseExact(parts[1], "yyyy-MM-dd", CultureInfo.InvariantCulture), to = DateOnly.ParseExact(parts[3], "yyyy-MM-dd", CultureInfo.InvariantCulture);
        Assert.StartsWith(type switch
        {
            "weight" => "weight.sample_time.civil_time",
            "daily-resting-heart-rate" => "daily_resting_heart_rate.date",
            "sleep" => "sleep.interval.civil_end_time",
            _ => "exercise.interval.civil_start_time",
        }, filter);
        if (type is "sleep" or "exercise") Assert.True(int.Parse(query["pageSize"]!, CultureInfo.InvariantCulture) <= 25);
        static DateOnly Of(JsonNode? civil) => new(civil!["year"]!.GetValue<int>(), civil["month"]!.GetValue<int>(), civil["day"]!.GetValue<int>());
        var (all, day) = type switch
        {
            "weight" => (account.Weight, (Func<JsonObject, DateOnly>)(p => Of(p["weight"]!["sampleTime"]!["civilTime"]!["date"]))),
            "daily-resting-heart-rate" => (account.Pulse, p => Of(p["dailyRestingHeartRate"]!["date"])),
            "sleep" => (account.Sleep, p => Of(p["sleep"]!["interval"]!["civilEndTime"]!["date"])),
            _ => (account.Exercise, p => Of(p["exercise"]!["interval"]!["civilStartTime"]!["date"])),
        };
        var points = all.Where(p => p is not null && day(p) >= from && day(p) < to).ToList();
        return Page("dataPoints", points, query["pageToken"]);
    }

    private HttpResponseMessage Page(string name, List<JsonObject> points, string? token)
    {
        var start = token is null ? 0 : int.Parse(token, CultureInfo.InvariantCulture);
        var body = new JsonObject();
        if (points.Count > start) body[name] = new JsonArray([.. points.Skip(start).Take(PageSize).Select(p => p.DeepClone())]);
        if (points.Count > start + PageSize) body["nextPageToken"] = (start + PageSize).ToString(CultureInfo.InvariantCulture);
        return Ok(body);
    }

    private static HttpResponseMessage Ok(JsonObject body) => Answer(200, body.ToJsonString());

    private static HttpResponseMessage Answer(int status, string body) => new((HttpStatusCode)status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
}
