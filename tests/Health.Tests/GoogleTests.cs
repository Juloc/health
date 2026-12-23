using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.RegularExpressions;
using Base.Accounts;
using Base.Core;
using Base.Service;
using Base.Web.Notifications;
using Health.Entries;
using Health.GoogleHealth;
using Health.Import;
using Health.Sources;
using Health.Workouts;
using static Health.Tests.ToolHarness;

namespace Health.Tests;

/// <summary>The sync with Google Health against the stand-ins: what comes in and what never comes twice, what goes wrong, who sees it and what it never writes down. Every account and value is made up.</summary>
public class GoogleTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static DateOnly Today => DateOnly.FromDateTime(DateTime.UtcNow);

    private static DateOnly Ago(int days) => Today.AddDays(-days);

    private static DateTimeOffset At(DateOnly day, int hour, int minute = 0, int offsetHours = 0) => new(day.ToDateTime(new TimeOnly(hour, minute)), TimeSpan.FromHours(offsetHours));

    /// <summary>A few days of everything in the account.</summary>
    private static FakeAccount Fill(GoogleWorld w, string account)
    {
        var a = w.Google.Account(account);
        a.Steps[Ago(2)] = 8765;
        a.Steps[Ago(40)] = 4321;
        a.Water[Ago(2)] = 1500m;
        a.Weight.Add(FakeHealth.WeightPoint(At(Ago(2), 7), 81.4m, name: "w1"));
        a.Pulse.Add(FakeHealth.PulsePoint(Ago(2), 57));
        a.Sleep.Add(FakeHealth.SleepPoint(At(Ago(3), 23), At(Ago(2), 7), 430));
        a.Sleep.Add(FakeHealth.SleepPoint(At(Ago(2), 13), At(Ago(2), 14), 40, nap: true));
        a.Exercise.Add(FakeHealth.ExercisePoint(At(Ago(2), 17), 32, "RUNNING", 5200, name: "x1"));
        return a;
    }

    private static async Task<GoogleWorld> ConnectedAsync(string account = "account-a", Action<GoogleWorld>? fill = null, GoogleHealthLimits? limits = null, TimeProvider? clock = null)
    {
        var w = await GoogleWorld.StartAsync(clock, limits);
        if (fill is null) Fill(w, account); else fill(w);
        var connected = await w.ConnectAsync(w.Anna, account);
        Assert.True(connected.Ok, connected.Error?.Code);
        return w;
    }

    private static Task<long> LiveAsync(GoogleWorld w, string kind) => w.CountAsync("select count(*) from entries where user_id = $1 and kind = $2 and deleted_at is null", w.Anna.Id, kind);

    private static Task<DateOnly> BackAsync(GoogleWorld w, string kind = "steps") => w.ScalarAsync<DateOnly>($"select (back ->> '{kind}')::date from google_sync where user_id = $1", w.Anna.Id);

    private static Task<string?> ErrorAsync(GoogleWorld w) => w.ScalarAsync<string>("select last_error from google_sync where user_id = $1", w.Anna.Id);

    [Fact]
    public async Task Connecting_says_first_what_is_read_and_then_the_first_year_comes_in_by_itself()
    {
        await using var w = await GoogleWorld.StartAsync();
        Fill(w, "account-a");

        var before = await w.PageAsync(w.Anna, "/quellen");
        Assert.Contains("Google Health", before);
        Assert.Contains("Schritte, Schlaf, Gewicht, Ruhepuls, Wasser und Training", before);
        Assert.Contains("verschlüsselt", before);
        Assert.Contains("an den Anbieter der KI", before);
        Assert.Contains("Einverstanden, mit Google verbinden", before);
        Assert.Contains("/quellen/datenschutz", before);
        Assert.Contains("Limited Use", await w.PageAsync(w.Anna, "/quellen/datenschutz"));
        Assert.Empty(w.Google.Requests);

        await w.ComeBackAsync(w.Anna, "account-a");
        Assert.Contains("Verbindung abschließen", await w.PageAsync(w.Anna, "/quellen?outside=google&result=ready"));
        var finished = await w.PostAsync(w.Anna, "/quellen/google", ("do", "finish"));
        Assert.Equal(HttpStatusCode.SeeOther, finished.StatusCode);
        // the account is Google's number of the person, asked with no scope beyond the four that read
        Assert.Equal("made-up-user-account-a", await w.ScalarAsync<string>("select account_label from outside_accounts where user_id = $1", w.Anna.Id));
        Assert.Equal(4, (await w.ScalarAsync<string>("select scopes from outside_accounts where user_id = $1", w.Anna.Id))!.Split(' ').Length);
        Assert.All((await w.ScalarAsync<string>("select scopes from outside_accounts where user_id = $1", w.Anna.Id))!.Split(' '), s => Assert.EndsWith(".readonly", s));

        await w.RunAsync();

        Assert.Equal([(Ago(2), 8765m, "google"), (Ago(40), 4321m, "google")], await w.ValuesAsync(w.Anna, "steps"));
        Assert.Equal([(Ago(2), 1.5m, "google")], await w.ValuesAsync(w.Anna, "water"));
        Assert.Equal([(Ago(2), 81.4m, "google")], await w.ValuesAsync(w.Anna, "weight"));
        Assert.Equal([(Ago(2), 57m, "google")], await w.ValuesAsync(w.Anna, "pulse"));
        Assert.Equal([(Ago(2), 7.17m, "google")], await w.ValuesAsync(w.Anna, "sleep"));       // 430 minutes; the nap of the afternoon belongs to no night
        var (_, workouts) = await CallAsync(w.Kit, w.Anna, "list_workouts");
        Assert.Contains("\"run\"", workouts!.ToJsonString());
        Assert.Contains("5200", workouts.ToJsonString());

        // a year back, in pieces, and every request only to the API
        Assert.Equal(Ago(365), await BackAsync(w));
        Assert.All(w.Google.Requests, r => Assert.Equal("health.googleapis.com", r.Host));
        Assert.All(w.OauthHosts, h => Assert.Equal("localhost", h));
        Assert.All(w.Google.Requests, r => Assert.DoesNotContain("standin-access", r.PathAndQuery + r.Body));

        var page = await w.PageAsync(w.Anna, "/quellen");
        Assert.Contains("verbunden", page);
        Assert.Contains("Google-Konto …nt-a", page);
        Assert.Contains("Letzte Abrufe", page);
        Assert.Contains("Zurück bis", page);
        Assert.Contains("7 neue Werte", page);
        Assert.Contains("Jetzt holen", page);
        Assert.DoesNotContain("made-up-user", page);

        // the same again adds nothing
        await w.AgainAsync(w.Anna);
        Assert.Contains("Nichts Neues", await w.PageAsync(w.Anna, "/quellen"));
        Assert.Equal(2, await LiveAsync(w, "steps"));
        Assert.Equal(1, await LiveAsync(w, "weight"));
    }

    [Fact]
    public async Task A_changed_value_is_updated_a_value_gone_goes_to_the_bin_and_comes_back_and_a_deleted_or_edited_one_is_left_alone()
    {
        await using var w = await ConnectedAsync();
        await w.RunAsync();
        var a = w.Google.Account("account-a");

        a.Steps[Ago(2)] = 9999;
        a.Weight[0] = FakeHealth.WeightPoint(At(Ago(2), 7), 80.9m, name: "w1");
        a.Exercise[0] = FakeHealth.ExercisePoint(At(Ago(2), 17), 45, "RUNNING", 7000, name: "x1");
        await w.AgainAsync(w.Anna);
        Assert.Equal(9999m, (await w.ValuesAsync(w.Anna, "steps"))[0].Value);
        Assert.Equal([(Ago(2), 80.9m, "google")], await w.ValuesAsync(w.Anna, "weight"));
        Assert.Equal(1, await w.CountAsync("select count(*) from workouts where user_id = $1 and deleted_at is null", w.Anna.Id));

        // gone at Google: to the bin, and back when Google has it again
        a.Weight.Clear();
        a.Sleep.Clear();
        await w.AgainAsync(w.Anna);
        Assert.Equal(0, await LiveAsync(w, "weight"));
        Assert.Equal(0, await LiveAsync(w, "sleep"));
        a.Weight.Add(FakeHealth.WeightPoint(At(Ago(2), 7), 80.9m, name: "w1"));
        await w.AgainAsync(w.Anna);
        Assert.Equal(1, await LiveAsync(w, "weight"));
        Assert.Equal(1, await w.CountAsync("select count(*) from entries where user_id = $1 and kind = 'weight'", w.Anna.Id));

        // what the person changed is not written over; what the person deleted does not come back, also not after the bin has removed it
        var steps = await w.ScalarAsync<Guid>("select id from entries where user_id = $1 and kind = 'steps' and day = $2", w.Anna.Id, Ago(2));
        var (changed, answer) = await CallAsync(w.Kit, w.Anna, "list_entries", new { kind = "steps" });
        Assert.False(changed, answer?.ToJsonString());
        Assert.True((await RunAsync(w.Kit, w.Anna, Svc<UpdateEntry>(w.Kit), new EntryChange(steps, "100"))).Ok);
        var weight = await w.ScalarAsync<Guid>("select id from entries where user_id = $1 and kind = 'weight'", w.Anna.Id);
        Assert.True((await RunAsync(w.Kit, w.Anna, Svc<DeleteEntry>(w.Kit), weight)).Ok);
        a.Steps[Ago(2)] = 12000;
        await w.AgainAsync(w.Anna);
        Assert.Equal(100m, (await w.ValuesAsync(w.Anna, "steps"))[0].Value);
        Assert.Equal(0, await LiveAsync(w, "weight"));
        await w.ExecAsync("delete from entries where id = $1", weight);       // what the bin does after 30 days
        await w.AgainAsync(w.Anna);
        Assert.Equal(0, await w.CountAsync("select count(*) from entries where user_id = $1 and kind = 'weight'", w.Anna.Id));
    }

    [Fact]
    public async Task A_training_two_devices_recorded_is_one_also_when_the_better_one_arrives_later()
    {
        await using var w = await ConnectedAsync(fill: w => w.Google.Account("account-a").Exercise.Add(FakeHealth.ExercisePoint(At(Ago(2), 17), 30, device: "Made-up phone", name: "p1")));
        await w.RunAsync();
        var watch = FakeHealth.ExercisePoint(At(Ago(2), 17, 2), 31, "RUNNING", 5000, name: "w1");
        watch["dataSource"] = FakeHealth.Source("Made-up watch");
        var phone = w.Google.Account("account-a").Exercise[0];
        phone["dataSource"] = FakeHealth.Source("Made-up phone", "PHONE");
        w.Google.Account("account-a").Exercise.Add(watch);
        await w.AgainAsync(w.Anna);
        Assert.Equal(1, await w.CountAsync("select count(*) from workouts where user_id = $1 and deleted_at is null", w.Anna.Id));
        await w.AgainAsync(w.Anna);
        Assert.Equal(1, await w.CountAsync("select count(*) from workouts where user_id = $1 and deleted_at is null", w.Anna.Id));
        var (_, workouts) = await CallAsync(w.Kit, w.Anna, "list_workouts");
        Assert.Contains("5000", workouts!.ToJsonString());
    }

    [Fact]
    public async Task A_row_that_cannot_be_opened_is_never_written_over_and_counts_as_nothing()
    {
        await using var w = await ConnectedAsync();
        await w.RunAsync();
        var a = w.Google.Account("account-a");
        await w.ExecAsync("update entries set sealed = 'cannot-be-opened' where user_id = $1 and kind in ('steps', 'weight')", w.Anna.Id);

        a.Steps[Ago(2)] = 9999;
        a.Weight.Clear();
        await w.AgainAsync(w.Anna);

        Assert.Equal(3, await w.CountAsync("select count(*) from entries where user_id = $1 and sealed = 'cannot-be-opened' and deleted_at is null", w.Anna.Id));
        Assert.Contains("cannot be opened", w.Log.All);
    }

    private static HttpContent Export(string records)
    {
        var xml = "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<HealthData locale=\"de_DE\">\n <ExportDate value=\"" + Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + " 12:00:00 +0000\"/>\n" + records + "</HealthData>\n";
        var bytes = new MemoryStream();
        using (var zip = new ZipArchive(bytes, ZipArchiveMode.Create, leaveOpen: true))
        using (var writer = new StreamWriter(zip.CreateEntry("apple_health_export/export.xml").Open(), new UTF8Encoding(false)))
            writer.Write(xml);
        var content = new ByteArrayContent(bytes.ToArray());
        content.Headers.ContentType = new MediaTypeHeaderValue("application/zip");
        return content;
    }

    private static string Record(string type, DateTimeOffset from, DateTimeOffset to, string value, string unit) =>
        $" <Record type=\"{type}\" sourceName=\"Made-up watch\" unit=\"{unit}\" startDate=\"{from:yyyy-MM-dd HH:mm:ss} +0000\" endDate=\"{to:yyyy-MM-dd HH:mm:ss} +0000\" value=\"{value}\"/>\n";

    private static async Task ImportAsync(GoogleWorld w, string records)
    {
        var form = new MultipartFormDataContent { { new StringContent((await w.CallerOfAsync(w.Anna)).FormToken), "_token" }, { Export(records), "file", "export.zip" } };
        var request = new HttpRequestMessage(HttpMethod.Post, "/quellen/upload") { Content = form };
        request.Headers.Add("Cookie", Cookies.SessionName(new AppId(HealthHost.AppIdValue), https: false) + "=" + w.Anna.Session);
        request.Headers.Add("Origin", "http://localhost");
        var uploaded = await w.Kit.Client.SendAsync(request, Ct);
        Assert.Equal(HttpStatusCode.SeeOther, uploaded.StatusCode);
        await Svc<ImportRound>(w.Kit).RunAsync(Ct);
        var id = Guid.Parse(uploaded.Headers.Location!.OriginalString.Split('/')[^1]);
        var taken = await RunAsync(w.Kit, w.Anna, Svc<TakeImport>(w.Kit), new TakeRequest(id));
        Assert.True(taken.Ok, taken.Error?.Code);
    }

    private static string AppleDay() =>
        Record("HKQuantityTypeIdentifierBodyMass", At(Ago(2), 7), At(Ago(2), 7), "81.4", "kg")
        + Record("HKQuantityTypeIdentifierStepCount", At(Ago(2), 9), At(Ago(2), 10), "3000", "count")
        + Record("HKQuantityTypeIdentifierRestingHeartRate", At(Ago(2), 8), At(Ago(2), 8), "60", "count/min")
        + Record("HKCategoryTypeIdentifierSleepAnalysis", At(Ago(3), 23), At(Ago(2), 6), "HKCategoryValueSleepAnalysisAsleepCore", "");

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Beside_the_apple_file_and_the_persons_own_values_nothing_stands_twice(bool appleFirst)
    {
        await using var w = await GoogleWorld.StartAsync();
        Fill(w, "account-a");
        Assert.True((await w.ConnectAsync(w.Anna, "account-a")).Ok);
        if (appleFirst) await ImportAsync(w, AppleDay());
        await w.RunAsync();
        if (!appleFirst) await ImportAsync(w, AppleDay());

        // the same weighing is one value; one source counts for a day of steps, the night and the resting pulse: Google before the file
        Assert.Equal(1, await LiveAsync(w, "weight"));
        Assert.Equal((Ago(2), 8765m, "google"), (await w.ValuesAsync(w.Anna, "steps"))[0]);
        Assert.Equal([(Ago(2), 7.17m, "google")], await w.ValuesAsync(w.Anna, "sleep"));
        Assert.Equal([(Ago(2), 57m, "google")], await w.ValuesAsync(w.Anna, "pulse"));

        // and what the person typed before both
        Assert.True((await RunAsync(w.Kit, w.Anna, Svc<AddEntry>(w.Kit), new EntryInput(Kinds.Steps, "500", Date: Ago(2).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), Time: "12:00"))).Ok);
        await w.AgainAsync(w.Anna);
        Assert.Equal((Ago(2), 500m, "hand"), (await w.ValuesAsync(w.Anna, "steps"))[0]);
        Assert.DoesNotContain(await w.ValuesAsync(w.Anna, "steps"), v => v.Day == Ago(2) && v.Source != "hand");
    }

    [Fact]
    public async Task Pages_of_google_are_followed_to_the_end()
    {
        await using var w = await ConnectedAsync(fill: w =>
        {
            var a = w.Google.Account("account-a");
            for (var i = 0; i < 9; i++)
            {
                a.Steps[Ago(i + 1)] = 1000 + i;
                a.Weight.Add(FakeHealth.WeightPoint(At(Ago(i + 1), 7), 80m + i / 10m, name: "w" + i));
            }
        });
        w.Google.PageSize = 2;
        await w.RunAsync();
        Assert.Equal(9, await LiveAsync(w, "steps"));
        Assert.Equal(9, await LiveAsync(w, "weight"));
        Assert.Contains(w.Google.Requests, r => r.PathAndQuery.Contains("pageToken=", StringComparison.Ordinal));
        Assert.Contains(w.Google.Requests, r => r.Body.Contains("pageToken", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(429, "{}", GoogleCodes.RateLimited, 3)]
    [InlineData(503, "{}", GoogleCodes.Unreachable, 3)]
    [InlineData(403, "{}", GoogleCodes.Forbidden, 1)]
    [InlineData(200, "{not json", GoogleCodes.Answer, 1)]
    [InlineData(200, "[1,2]", GoogleCodes.Answer, 1)]
    [InlineData(200, "{\"something\":\"else\"}", GoogleCodes.Answer, 1)]
    public async Task A_wrong_answer_takes_nothing_away_and_is_tried_again_later(int status, string body, string code, int tries)
    {
        await using var w = await ConnectedAsync();
        await w.RunAsync();
        var before = w.Google.Requests.Count;
        w.Google.Always = ("/steps/", status, body);
        await w.AgainAsync(w.Anna);

        Assert.Equal(code, await ErrorAsync(w));
        Assert.Equal(tries, w.Google.Requests.Skip(before).Count(r => r.PathAndQuery.Contains("/steps/", StringComparison.Ordinal)));
        Assert.Equal(2, await LiveAsync(w, "steps"));
        Assert.Equal(1, await LiveAsync(w, "weight"));
        Assert.True(await w.ScalarAsync<DateTime>("select next_run_at from google_sync where user_id = $1", w.Anna.Id) > DateTime.UtcNow.AddMinutes(25));
        // a rate limit ends the run; anything else fails for its kind alone
        Assert.Contains(code == GoogleCodes.RateLimited ? "Hat nicht geklappt" : "Nicht gelesen werden konnte: Schritte", await w.PageAsync(w.Anna, "/quellen"));

        w.Google.Always = null;
        await w.AgainAsync(w.Anna);
        Assert.Null(await ErrorAsync(w));
    }

    [Fact]
    public async Task A_429_that_passes_is_waited_out_and_an_answer_that_is_too_large_is_refused()
    {
        await using var w = await ConnectedAsync();
        w.Google.Next.Enqueue((429, "{}"));
        await w.RunAsync();
        Assert.Null(await ErrorAsync(w));
        Assert.Equal(2, await LiveAsync(w, "steps"));

        w.Google.Next.Enqueue((200, "{\"rollupDataPoints\":[],\"pad\":\"" + new string('x', 5 * 1024 * 1024) + "\"}"));
        await w.AgainAsync(w.Anna);
        Assert.Equal(GoogleCodes.Answer, await ErrorAsync(w));
        Assert.Equal(2, await LiveAsync(w, "steps"));
    }

    [Fact]
    public async Task A_point_that_cannot_be_understood_is_left_out_and_nothing_is_taken_for_gone()
    {
        await using var w = await ConnectedAsync();
        await w.RunAsync();
        var a = w.Google.Account("account-a");
        var broken = FakeHealth.WeightPoint(At(Ago(1), 7), 82m, name: "w2");
        broken["weight"]!.AsObject().Remove("weightGrams");
        a.Weight[0] = broken;
        // out of the range of the kind: not taken, and the value that is there is not taken for gone
        a.Pulse[0] = FakeHealth.PulsePoint(Ago(2), 900);
        await w.AgainAsync(w.Anna);
        Assert.Null(await ErrorAsync(w));
        Assert.Equal([(Ago(2), 81.4m, "google")], await w.ValuesAsync(w.Anna, "weight"));
        Assert.Equal([(Ago(2), 57m, "google")], await w.ValuesAsync(w.Anna, "pulse"));
    }

    [Fact]
    public async Task After_a_401_a_fresh_token_is_tried_once_and_a_second_401_ends_the_connection_with_one_notification()
    {
        await using var w = await ConnectedAsync();
        w.Google.Next.Enqueue((401, "{}"));
        await w.RunAsync();
        Assert.Null(await ErrorAsync(w));
        Assert.Equal(2, await LiveAsync(w, "steps"));
        Assert.Contains(w.OAuth.Exchanges, e => e["grant_type"] == "refresh_token");

        w.Google.Always = ("/v4/", 401, "{}");
        await w.AgainAsync(w.Anna);
        await w.AgainAsync(w.Anna);
        await w.RunAsync();
        Assert.Equal("needs_reconnect", await w.ScalarAsync<string>("select state from outside_accounts where user_id = $1", w.Anna.Id));
        Assert.Equal(GoogleCodes.Reconnect, await ErrorAsync(w));
        Assert.Equal(1, await w.CountAsync("select count(*) from notifications where user_id = $1", w.Anna.Id));
        Assert.Contains("Google Health", await w.ScalarAsync<string>("select title from notifications where user_id = $1", w.Anna.Id));
        Assert.Equal("", await w.ScalarAsync<string>("select body from notifications where user_id = $1", w.Anna.Id));
        Assert.Equal(2, await LiveAsync(w, "steps"));
        var page = await w.PageAsync(w.Anna, "/quellen");
        Assert.Contains("neu verbinden", page);
        Assert.Contains("Google hat die Verbindung beendet", page);

        // connecting again goes on where it was, and a later end is told again
        w.Google.Always = null;
        Assert.True((await w.ConnectAsync(w.Anna, "account-a")).Ok);
        await w.RunAsync();
        Assert.Null(await ErrorAsync(w));
        Assert.Equal(2, await LiveAsync(w, "steps"));
    }

    [Fact]
    public async Task Without_the_app_google_health_nothing_is_connected_and_the_card_says_what_to_do()
    {
        await using var w = await GoogleWorld.StartAsync();
        w.Google.Account("account-a").NotLinked = true;
        await w.ComeBackAsync(w.Anna, "account-a");
        var posted = await w.PostAsync(w.Anna, "/quellen/google", ("do", "finish"));
        Assert.Equal("/quellen?google_error=google.not_linked", posted.Headers.Location!.OriginalString);
        Assert.Equal(0, await w.CountAsync("select count(*) from outside_accounts"));
        Assert.Contains("Richte zuerst die App Google Health auf deinem Handy ein", await w.PageAsync(w.Anna, "/quellen?google_error=google.not_linked"));
        Assert.Contains("Richte zuerst die App Google Health", await w.PageAsync(w.Anna, "/quellen"));

        w.Google.Account("account-a").NotLinked = false;
        Assert.True((await w.ConnectAsync(w.Anna, "account-a")).Ok);
        Assert.DoesNotContain("Richte zuerst", await w.PageAsync(w.Anna, "/quellen"));
        w.Google.Account("account-a").NotLinked = true;
        await w.RunAsync();
        Assert.Equal(GoogleCodes.NotLinked, await ErrorAsync(w));
        Assert.Contains("Richte zuerst die App Google Health", await w.PageAsync(w.Anna, "/quellen"));
    }

    [Fact]
    public async Task A_stop_in_the_middle_of_the_first_year_goes_on_where_it_was()
    {
        await using var w = await ConnectedAsync(fill: w =>
        {
            var a = w.Google.Account("account-a");
            for (var i = 1; i < 360; i += 7) a.Steps[Ago(i)] = 1000 + i;
        });
        using var stop = new CancellationTokenSource();
        var steps = 0;
        w.Google.OnRequest = r =>
        {
            if (r.PathAndQuery.Contains("/steps/", StringComparison.Ordinal) && ++steps == 5) stop.Cancel();
            return Task.CompletedTask;
        };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => w.Round.RunAsync(stop.Token));
        var reached = await BackAsync(w);
        Assert.True(reached > Ago(365) && reached < Ago(30), reached.ToString("O"));
        Assert.Contains("Das erste Jahr wird gerade gelesen", await w.PageAsync(w.Anna, "/quellen"));
        var held = await LiveAsync(w, "steps");
        Assert.InRange(held, 1, 51);

        w.Google.OnRequest = null;
        var before = w.Google.Requests.Count;
        await w.RunAsync();
        Assert.Equal(52, await LiveAsync(w, "steps"));
        Assert.Equal(Ago(365), await BackAsync(w));
        // the last days and then only what is older than the point it had reached
        var ranges = w.Google.Requests.Skip(before).Where(r => r.PathAndQuery.Contains("/steps/", StringComparison.Ordinal)).Select(r => Regex.Matches(r.Body, "\"year\":(\\d+),\"month\":(\\d+),\"day\":(\\d+)")
            .Select(m => new DateOnly(int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value), int.Parse(m.Groups[3].Value))).ToList()).ToList();
        Assert.All(ranges.Skip(1), range => Assert.True(range[1] <= reached, $"{range[0]} to {range[1]} after {reached}"));
    }

    [Fact]
    public async Task Two_workers_at_once_fetch_a_person_once()
    {
        await using var w = await ConnectedAsync();
        w.Google.OnRequest = _ => Task.Delay(5, Ct);
        await Task.WhenAll(w.Round.RunAsync(Ct), w.Round.RunAsync(Ct), w.Round.RunAsync(Ct));
        Assert.Equal(1, await w.CountAsync("select count(*) from google_runs where user_id = $1", w.Anna.Id));
        Assert.Equal(2, await LiveAsync(w, "steps"));
        Assert.Equal(1, await LiveAsync(w, "weight"));
        // the last 7 days and twelve pieces back, once each
        Assert.Equal(13, w.Google.Requests.Count(r => r.PathAndQuery.Contains("/steps/", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task Across_the_change_to_summer_time_a_day_stays_a_day_and_a_night_a_night()
    {
        var clock = new ManualTime(new DateTimeOffset(2026, 3, 30, 10, 0, 0, TimeSpan.Zero));
        var spring = new DateOnly(2026, 3, 29);       // the hour from 2 to 3 does not exist that night in Europe/Berlin
        await using var w = await GoogleWorld.StartAsync(clock);
        var a = w.Google.Account("account-a");
        foreach (var day in new[] { spring.AddDays(-1), spring, spring.AddDays(1), spring.AddDays(-5) }) a.Steps[day] = 1000 + day.Day;
        a.Sleep.Add(FakeHealth.SleepPoint(At(spring.AddDays(-1), 23, 0, 1), At(spring, 7, 0, 2), 400));
        a.Weight.Add(FakeHealth.WeightPoint(At(spring, 0, 30, 1), 80m, name: "w1"));
        await w.ExecAsync("insert into user_settings (user_id, key, value) values ($1, 'zone', to_jsonb('Europe/Berlin'::text))", w.Anna.Id);
        Assert.True((await w.ConnectAsync(w.Anna, "account-a")).Ok);
        await w.RunAsync();

        Assert.Equal(4, await LiveAsync(w, "steps"));
        Assert.Equal(spring, await w.ScalarAsync<DateOnly>("select day from entries where user_id = $1 and kind = 'sleep'", w.Anna.Id));
        Assert.Equal(spring, await w.ScalarAsync<DateOnly>("select day from entries where user_id = $1 and kind = 'weight'", w.Anna.Id));
        Assert.Equal(new DateOnly(2025, 3, 30), await BackAsync(w));
        // the last seven days are exactly seven: from the 24th to the 30th
        Assert.Contains(w.Google.Requests, r => r.Body.Contains("\"start\":{\"date\":{\"year\":2026,\"month\":3,\"day\":24}},\"end\":{\"date\":{\"year\":2026,\"month\":3,\"day\":31}}", StringComparison.Ordinal));
        await w.AgainAsync(w.Anna);
        Assert.Equal(4, await LiveAsync(w, "steps"));
    }

    [Fact]
    public async Task Another_person_and_the_administrator_see_nothing_of_it_and_cannot_take_the_account()
    {
        await using var w = await ConnectedAsync();
        await w.RunAsync();
        var admin = await AddAsync(w.Kit, "Boss", "admin");
        var other = await AddAsync(w.Kit, "Ben");
        var entry = await w.ScalarAsync<Guid>("select id from entries where user_id = $1 and kind = 'steps' limit 1", w.Anna.Id);

        foreach (var person in new[] { admin, other })
        {
            var (error, sources) = await CallAsync(w.Kit, person, "read_sources");
            Assert.False(error);
            Assert.False(P(sources, "connected")!.GetValue<bool>());
            Assert.Empty(await w.ValuesAsync(person, "steps"));
            Assert.True((await CallAsync(w.Kit, person, "read_entry", new { id = entry })).IsError);
            var page = await w.PageAsync(person, "/quellen");
            Assert.DoesNotContain("8765", page);
            Assert.DoesNotContain("nt-a", page);
            Assert.False((await RunAsync(w.Kit, person, Svc<FetchNow>(w.Kit), new None())).Ok);
            Assert.False((await RunAsync(w.Kit, person, Svc<RestoreGoogleValues>(w.Kit), new None())).Ok);
            Assert.False((await RunAsync(w.Kit, person, Svc<DisconnectGoogle>(w.Kit), new GoogleDisconnect("bin"))).Ok);
        }
        Assert.Equal(2, await LiveAsync(w, "steps"));

        var taken = await w.ConnectAsync(other, "account-a");
        Assert.Equal("outside.account_in_use", taken.Error?.Code);
        Assert.Equal(1, await w.CountAsync("select count(*) from outside_accounts"));
    }

    [Fact]
    public async Task No_token_value_or_account_is_in_a_log_an_error_a_title_or_an_address()
    {
        await using var w = await ConnectedAsync();
        await w.RunAsync();
        w.Google.Always = ("/v4/", 200, "{\"secret-word\": 8765");
        await w.AgainAsync(w.Anna);
        w.Google.Always = ("/v4/", 500, "made-up-user-account-a 8765");
        await w.AgainAsync(w.Anna);
        w.Google.Always = ("/v4/", 401, "{}");
        await w.AgainAsync(w.Anna);
        await w.AgainAsync(w.Anna);

        var log = w.Log.All;
        foreach (var secret in new[] { "standin-access", "standin-refresh", "made-up-user", "8765", "81.4", "81,4", "Made-up watch", "Made-up scale" }) Assert.DoesNotContain(secret, log, StringComparison.Ordinal);
        Assert.All(w.Google.Requests, r => Assert.DoesNotContain("standin-", r.PathAndQuery));
        var page = await w.PageAsync(w.Anna, "/quellen");
        var title = Regex.Match(page, "<title>([^<]*)</title>").Groups[1].Value;
        Assert.DoesNotContain("nt-a", title);
        Assert.Empty(Regex.Matches(page, "(href|action)=\"[^\"]*(8765|made-up-user|81\\.4)"));
        Assert.Equal(0, await w.CountAsync("select count(*) from google_runs where error like '%made-up%'"));
        Assert.Equal(0, await w.CountAsync("select count(*) from account_audit where detail like '%made-up-user%'"));
    }

    [Theory]
    [InlineData("keep")]
    [InlineData("bin")]
    public async Task Disconnecting_keeps_the_values_or_moves_them_to_the_bin_from_where_they_come_back(string values)
    {
        await using var w = await ConnectedAsync();
        await w.RunAsync();
        var steps = await w.ScalarAsync<Guid>("select id from entries where user_id = $1 and kind = 'steps' and day = $2", w.Anna.Id, Ago(40));
        Assert.True((await RunAsync(w.Kit, w.Anna, Svc<UpdateEntry>(w.Kit), new EntryChange(steps, "100"))).Ok);

        Assert.Contains("Werte behalten", await w.PageAsync(w.Anna, "/quellen/google/trennen"));
        var posted = await w.PostAsync(w.Anna, "/quellen/google/trennen", ("values", values));
        Assert.Equal(HttpStatusCode.SeeOther, posted.StatusCode);
        Assert.Equal(0, await w.CountAsync("select count(*) from outside_accounts"));
        Assert.Equal(values == "keep" ? 2 : 1, await LiveAsync(w, "steps"));       // what the person changed stays either way
        Assert.Equal(values == "keep" ? 1 : 0, await LiveAsync(w, "weight"));
        var requests = w.Google.Requests.Count;
        await w.RunAsync();
        Assert.Equal(requests, w.Google.Requests.Count);
        var page = await w.PageAsync(w.Anna, "/quellen");
        Assert.Contains("nicht verbunden", page);
        Assert.Equal(values == "bin", page.Contains("Werte zurückholen", StringComparison.Ordinal));

        if (values == "bin")
        {
            var back = await w.PostAsync(w.Anna, "/quellen/google?do=restore");
            Assert.Equal(HttpStatusCode.SeeOther, back.StatusCode);
            Assert.Equal(2, await LiveAsync(w, "steps"));
            Assert.Equal(1, await LiveAsync(w, "weight"));
        }
        // connecting again brings nothing a second time
        Assert.True((await w.ConnectAsync(w.Anna, "account-a")).Ok);
        await w.RunAsync();
        Assert.Equal(2, await LiveAsync(w, "steps"));
        Assert.Equal(1, await LiveAsync(w, "weight"));
    }

    [Fact]
    public async Task Binned_by_a_disconnect_and_connected_again_the_values_come_back_once()
    {
        await using var w = await ConnectedAsync();
        await w.RunAsync();
        Assert.True((await RunAsync(w.Kit, w.Anna, Svc<DisconnectGoogle>(w.Kit), new GoogleDisconnect("bin"))).Ok);
        Assert.True((await w.ConnectAsync(w.Anna, "account-a")).Ok);
        await w.RunAsync();
        Assert.Equal(2, await LiveAsync(w, "steps"));
        Assert.Equal(2, await w.CountAsync("select count(*) from entries where user_id = $1 and kind = 'steps'", w.Anna.Id));
    }

    [Fact]
    public async Task A_disconnect_while_a_run_is_at_work_ends_its_writing()
    {
        await using var w = await ConnectedAsync();
        var done = false;
        w.Google.OnRequest = async r =>
        {
            if (done || !r.PathAndQuery.Contains("/exercise/", StringComparison.Ordinal)) return;
            done = true;
            Assert.True((await RunAsync(w.Kit, w.Anna, Svc<DisconnectGoogle>(w.Kit), new GoogleDisconnect("bin"))).Ok);
        };
        await w.RunAsync();
        Assert.True(done);
        Assert.Equal(0, await w.CountAsync("select count(*) from entries where user_id = $1 and deleted_at is null", w.Anna.Id));
        Assert.Equal(0, await w.CountAsync("select count(*) from workouts where user_id = $1 and deleted_at is null", w.Anna.Id));
        Assert.Equal(0, await w.CountAsync("select count(*) from google_runs where user_id = $1", w.Anna.Id));
    }

    [Fact]
    public async Task A_kind_that_is_switched_off_is_not_fetched_and_keeps_what_is_there()
    {
        await using var w = await ConnectedAsync();
        await w.RunAsync();
        Assert.Contains("Nickerchen zählen nicht", await w.PageAsync(w.Anna, "/quellen/google/auswahl"));
        var posted = await w.PostAsync(w.Anna, "/quellen/google/auswahl", ("steps", "1"), ("weight", "1"));
        Assert.Equal(HttpStatusCode.SeeOther, posted.StatusCode);
        var a = w.Google.Account("account-a");
        a.Water[Ago(2)] = 3000m;
        a.Sleep.Clear();
        var before = w.Google.Requests.Count;
        await w.AgainAsync(w.Anna);
        Assert.All(w.Google.Requests.Skip(before), r => Assert.Matches("/(steps|weight)/", r.PathAndQuery));
        Assert.Equal([(Ago(2), 1.5m, "google")], await w.ValuesAsync(w.Anna, "water"));
        Assert.Equal(1, await LiveAsync(w, "sleep"));

        // switched on again: the first year is read again and only what is missing or changed comes in
        Assert.True((await RunAsync(w.Kit, w.Anna, Svc<SetGoogleKinds>(w.Kit), new GoogleChoice([.. GoogleKinds.All]))).Ok);
        Assert.Null(await w.ScalarAsync<string>("select back ->> 'water' from google_sync where user_id = $1", w.Anna.Id));
        Assert.NotNull(await w.ScalarAsync<string>("select back ->> 'steps' from google_sync where user_id = $1", w.Anna.Id));
        await w.RunAsync();
        Assert.Equal([(Ago(2), 3m, "google")], await w.ValuesAsync(w.Anna, "water"));
        Assert.Equal(2, await LiveAsync(w, "steps"));
    }

    [Fact]
    public async Task Fetch_now_runs_at_once_and_at_most_once_a_minute_and_the_tools_never_connect_or_name_the_account()
    {
        await using var w = await ConnectedAsync();
        await w.RunAsync();
        w.Google.Account("account-a").Steps[Ago(1)] = 1234;
        await w.RunAsync();                                    // not due
        Assert.Equal(2, await LiveAsync(w, "steps"));

        // through the tool door a write waits for the person's yes; the service is what the door runs after it
        Assert.Equal("approval_needed", P((await CallAsync(w.Kit, w.Anna, "fetch_now")).Body, "error")?.GetValue<string>());
        Assert.True((await RunAsync(w.Kit, w.Anna, Svc<FetchNow>(w.Kit), new None())).Ok);
        await w.RunAsync();
        Assert.Equal(3, await LiveAsync(w, "steps"));
        var again = await RunAsync(w.Kit, w.Anna, Svc<FetchNow>(w.Kit), new None());
        Assert.Equal(ErrorKind.TooMany, again.Error!.Kind);
        Assert.InRange(again.Error.RetryAfter, 1, 60);

        var (error, body) = await CallAsync(w.Kit, w.Anna, "read_sources");
        Assert.False(error);
        Assert.True(P(body, "connected")!.GetValue<bool>());
        Assert.DoesNotContain("made-up-user", body!.ToJsonString());
        Assert.DoesNotContain("nt-a", body.ToJsonString());
        Assert.Equal(Danger.Routine, Svc<FetchNow>(w.Kit).Info.Danger);
        Assert.Equal(Danger.Dangerous, Svc<DisconnectGoogle>(w.Kit).Info.Danger);
        foreach (var never in new[] { typeof(FinishGoogle), typeof(Base.Web.FinishOutsideConnect), typeof(Base.Web.DisconnectOutside), typeof(SetGoogleKinds) }) Assert.False(ToolMarks.IsTool(never), never.Name);
        foreach (var tool in new[] { typeof(ReadSources), typeof(FetchNow), typeof(DisconnectGoogle), typeof(RestoreGoogleValues) }) Assert.True(ToolMarks.IsTool(tool), tool.Name);
    }

    [Fact]
    public async Task A_disconnect_happens_whole_or_not_at_all()
    {
        await using var w = await ConnectedAsync();
        await w.RunAsync();
        await w.ExecAsync("create function no_forget() returns trigger language plpgsql as $$ begin raise exception 'made-up failure'; end $$");
        await w.ExecAsync("create trigger no_forget before delete on outside_accounts for each row execute function no_forget()");

        await Assert.ThrowsAnyAsync<Exception>(() => RunAsync(w.Kit, w.Anna, Svc<DisconnectGoogle>(w.Kit), new GoogleDisconnect("bin")));
        Assert.Equal(1, await w.CountAsync("select count(*) from outside_accounts"));
        Assert.Equal(2, await LiveAsync(w, "steps"));        // nothing went to the bin while the connection stays

        await w.ExecAsync("drop trigger no_forget on outside_accounts");
        w.OAuth.FailRevoke = 500;                            // Google not answering does not bring the connection back
        Assert.True((await RunAsync(w.Kit, w.Anna, Svc<DisconnectGoogle>(w.Kit), new GoogleDisconnect("bin"))).Ok);
        Assert.Equal(0, await w.CountAsync("select count(*) from outside_accounts"));
        Assert.Equal(0, await LiveAsync(w, "steps"));
    }

    [Fact]
    public async Task A_second_disconnect_with_nothing_to_bin_keeps_the_first_restorable()
    {
        await using var w = await ConnectedAsync();
        await w.RunAsync();
        Assert.Equal(7, (await RunAsync(w.Kit, w.Anna, Svc<DisconnectGoogle>(w.Kit), new GoogleDisconnect("bin"))).Value.Binned);
        Assert.True((await w.ConnectAsync(w.Anna, "account-a")).Ok);
        Assert.Equal(0, (await RunAsync(w.Kit, w.Anna, Svc<DisconnectGoogle>(w.Kit), new GoogleDisconnect("bin"))).Value.Binned);

        Assert.Contains("Werte zurückholen", await w.PageAsync(w.Anna, "/quellen"));
        Assert.Equal(7, (await RunAsync(w.Kit, w.Anna, Svc<RestoreGoogleValues>(w.Kit), new None())).Value);
        Assert.Equal(2, await LiveAsync(w, "steps"));
    }

    private static Task<long> TrainingsAsync(GoogleWorld w) => w.CountAsync("select count(*) from workouts where user_id = $1 and deleted_at is null", w.Anna.Id);

    /// <summary>Two accounts, one after the other, each disconnected to the bin; both hold the day two days back and a run at that time.</summary>
    private static async Task<GoogleWorld> TwoAccountsBinnedAsync()
    {
        var w = await ConnectedAsync();
        await w.RunAsync();
        Assert.True((await RunAsync(w.Kit, w.Anna, Svc<DisconnectGoogle>(w.Kit), new GoogleDisconnect("bin"))).Ok);
        var b = w.Google.Account("account-b");
        b.Steps[Ago(2)] = 111;
        b.Steps[Ago(1)] = 222;
        b.Exercise.Add(FakeHealth.ExercisePoint(At(Ago(2), 17, 10), 30, "RUNNING", name: "b1"));
        Assert.True((await w.ConnectAsync(w.Anna, "account-b")).Ok);
        await w.RunAsync();
        Assert.True((await RunAsync(w.Kit, w.Anna, Svc<DisconnectGoogle>(w.Kit), new GoogleDisconnect("bin"))).Ok);
        return w;
    }

    [Fact]
    public async Task Restoring_after_two_accounts_brings_every_day_and_training_back_once()
    {
        await using var w = await TwoAccountsBinnedAsync();
        Assert.True((await RunAsync(w.Kit, w.Anna, Svc<RestoreGoogleValues>(w.Kit), new None())).Ok);

        // the later account first; the former one fills only what is still empty
        Assert.Equal([(Ago(1), 222m, "google"), (Ago(2), 111m, "google"), (Ago(40), 4321m, "google")], await w.ValuesAsync(w.Anna, "steps"));
        Assert.Equal([(Ago(2), 81.4m, "google")], await w.ValuesAsync(w.Anna, "weight"));
        Assert.Equal(1, await TrainingsAsync(w));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Another_account_never_overwrites_or_bins_what_the_former_one_brought(bool disconnectFirst)
    {
        await using var w = await ConnectedAsync();
        await w.RunAsync();
        var b = w.Google.Account("account-b");
        b.Steps[Ago(2)] = 111;          // a day the former account has a value for
        b.Steps[Ago(1)] = 222;          // a day it has none for
        b.Exercise.Add(FakeHealth.ExercisePoint(At(Ago(2), 17, 10), 20, "BIKING", name: "b1"));       // beside the former account's run
        if (disconnectFirst) Assert.True((await RunAsync(w.Kit, w.Anna, Svc<DisconnectGoogle>(w.Kit), new GoogleDisconnect("keep"))).Ok);
        Assert.True((await w.ConnectAsync(w.Anna, "account-b")).Ok);
        await w.RunAsync();

        Assert.Equal([(Ago(1), 222m, "google"), (Ago(2), 8765m, "google"), (Ago(40), 4321m, "google")], await w.ValuesAsync(w.Anna, "steps"));
        Assert.Equal([(Ago(2), 81.4m, "google")], await w.ValuesAsync(w.Anna, "weight"));
        Assert.Equal(1, await LiveAsync(w, "sleep"));
        Assert.Equal(1, await TrainingsAsync(w));

        // the account connected now changes and loses its own
        b.Steps[Ago(1)] = 333;
        await w.AgainAsync(w.Anna);
        Assert.Equal((Ago(1), 333m, "google"), (await w.ValuesAsync(w.Anna, "steps"))[0]);
        b.Steps.Remove(Ago(1));
        await w.AgainAsync(w.Anna);
        Assert.Equal([(Ago(2), 8765m, "google"), (Ago(40), 4321m, "google")], await w.ValuesAsync(w.Anna, "steps"));

        // back to the first account: its own values are changed and removed as before
        var a = w.Google.Account("account-a");
        a.Steps[Ago(2)] = 9000;
        a.Weight.Clear();
        if (disconnectFirst) Assert.True((await RunAsync(w.Kit, w.Anna, Svc<DisconnectGoogle>(w.Kit), new GoogleDisconnect("keep"))).Ok);
        Assert.True((await w.ConnectAsync(w.Anna, "account-a")).Ok);
        await w.RunAsync();
        Assert.Equal((Ago(2), 9000m, "google"), (await w.ValuesAsync(w.Anna, "steps"))[0]);
        Assert.Equal(0, await LiveAsync(w, "weight"));
    }

    [Fact]
    public async Task A_kind_that_keeps_failing_stops_only_itself_and_the_card_names_it()
    {
        await using var w = await ConnectedAsync(fill: w => Fill(w, "account-a").Weight.Add(FakeHealth.WeightPoint(At(Ago(200), 7), 90m, name: "w-old")));
        w.Google.Always = ("/steps/", 400, "{\"error\":{\"code\":400,\"status\":\"INVALID_ARGUMENT\"}}");
        await w.RunAsync();

        Assert.Equal(0, await LiveAsync(w, "steps"));
        Assert.Equal(2, await LiveAsync(w, "weight"));       // the later kinds, also a year back
        Assert.Equal(1, await LiveAsync(w, "sleep"));
        Assert.Equal(1, await TrainingsAsync(w));
        Assert.Contains("Nicht gelesen werden konnte: Schritte", await w.PageAsync(w.Anna, "/quellen"));

        w.Google.Always = null;
        await w.AgainAsync(w.Anna);
        Assert.Equal(2, await LiveAsync(w, "steps"));        // also the day 40 back: the steps go on where they stopped
        Assert.Null(await ErrorAsync(w));
        Assert.DoesNotContain("Nicht gelesen werden konnte", await w.PageAsync(w.Anna, "/quellen"));
    }

    [Fact]
    public async Task A_training_is_not_added_beside_one_the_person_typed_or_changed()
    {
        await using var w = await ConnectedAsync(fill: w => w.Google.Account("account-a").Exercise.Add(FakeHealth.ExercisePoint(At(Ago(3), 17), 30, device: "Made-up phone", name: "p1")));
        await w.RunAsync();
        var fetched = await w.ScalarAsync<Guid>("select id from workouts where user_id = $1", w.Anna.Id);
        Assert.True((await RunAsync(w.Kit, w.Anna, Svc<UpdateWorkout>(w.Kit), new WorkoutChange(fetched, Minutes: "33"))).Ok);
        Assert.True((await RunAsync(w.Kit, w.Anna, Svc<AddWorkout>(w.Kit), new WorkoutInput("strength", "45", Date: Ago(2).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), Time: "17:00"))).Ok);

        var a = w.Google.Account("account-a");
        a.Exercise.Add(FakeHealth.ExercisePoint(At(Ago(3), 17, 2), 31, name: "watch"));      // the watch's recording of the changed one
        a.Exercise[0]["dataSource"] = FakeHealth.Source("Made-up phone", "PHONE");
        a.Exercise.Add(FakeHealth.ExercisePoint(At(Ago(2), 17, 10), 30, name: "beside"));    // beside the typed one
        a.Exercise.Add(FakeHealth.ExercisePoint(At(Ago(1), 8), 30, name: "other"));          // on its own: it comes
        await w.AgainAsync(w.Anna);

        Assert.Null(await ErrorAsync(w));
        Assert.Equal(3, await TrainingsAsync(w));
    }

    [Fact]
    public async Task One_hike_from_the_apple_file_and_from_google_stands_once()
    {
        await using var w = await GoogleWorld.StartAsync();
        var a = w.Google.Account("account-a");
        a.Exercise.Add(FakeHealth.ExercisePoint(At(Ago(2), 10, 3), 58, "HIKING", name: "h1"));
        Assert.True((await w.ConnectAsync(w.Anna, "account-a")).Ok);
        await ImportAsync(w, $" <Workout workoutActivityType=\"HKWorkoutActivityTypeHiking\" duration=\"60\" durationUnit=\"min\" sourceName=\"Made-up watch\" startDate=\"{At(Ago(2), 10):yyyy-MM-dd HH:mm:ss} +0000\" endDate=\"{At(Ago(2), 11):yyyy-MM-dd HH:mm:ss} +0000\"/>\n");
        await w.RunAsync();

        Assert.Equal(1, await TrainingsAsync(w));
        Assert.Equal("walk", await w.ScalarAsync<string>("select type from workouts where user_id = $1", w.Anna.Id));
    }

    [Fact]
    public async Task The_requests_of_a_person_are_at_most_two_a_second()
    {
        var limits = new GoogleHealthLimits();
        Assert.Equal(TimeSpan.FromMilliseconds(500), limits.Between);
        await using var w = await ConnectedAsync(limits: limits with { Between = TimeSpan.FromMilliseconds(60) });
        var before = w.Google.Requests.Count;
        await w.RunAsync();
        var times = w.Google.Requests.Skip(before).Select(r => r.At).ToList();
        Assert.True(times.Count > 20);
        Assert.True(times[^1] - times[0] >= TimeSpan.FromMilliseconds(55 * (times.Count - 1)), $"{times.Count} requests in {(times[^1] - times[0]).TotalMilliseconds} ms");
    }
}
