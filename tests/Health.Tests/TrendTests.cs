using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using Base.Accounts;
using Base.Core;
using Base.Service;
using Health.Entries;
using Health.Goals;
using Microsoft.Extensions.Logging;
using static Health.Tests.ToolHarness;

namespace Health.Tests;

/// <summary>
/// The course of a kind and the goals: a person's own only (DATA-03, the admin rule), one value per day in the person's time zone (the last; steps and water: the sum) across midnight and the spring clock change, weeks for a long span, and no value in a
/// title, an address or a log line. Made-up values that no other text holds by accident.
/// </summary>
public class TrendTests
{
    private const string Value = "87.3", Aim = "77.7";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class At(string utc) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.Parse(utc, CultureInfo.InvariantCulture);
    }

    private static async Task<(HttpStatusCode Status, string Html)> Page(AppKit kit, Person person, string path)
    {
        var response = await kit.Client.SendAsync(kit.Get(path, person.Session), Ct);
        return (response.StatusCode, await response.Content.ReadAsStringAsync(Ct));
    }

    private static HttpRequestMessage Post(string url, Person person, params (string Name, string Value)[] fields)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = new FormUrlEncodedContent(fields.Select(f => new KeyValuePair<string, string>(f.Name, f.Value))) };
        request.Headers.Add("Cookie", Cookies.SessionName(new AppId(HealthHost.AppIdValue), https: false) + "=" + person.Session);
        request.Headers.Add("Origin", "http://localhost");
        request.Headers.Add(RequestChecks.Header, "1");
        return request;
    }

    private static async Task<Trend> Course(AppKit kit, Person person, string kind, string span, TimeProvider clock)
    {
        var result = await RunAsync(kit, person, new ReadTrend(Svc<Zones>(kit), Svc<Health.Sealing.RowSeal>(kit), clock), new TrendQuery(kind, span));
        Assert.True(result.Ok, result.Error?.Code);
        return result.Value;
    }

    private static async Task Add(AppKit kit, Person person, string kind, string value, string date, string time, string? value2 = null)
    {
        var added = await RunAsync(kit, person, Svc<AddEntry>(kit), new EntryInput(kind, value, value2, date, time));
        Assert.True(added.Ok, added.Error?.Code);
    }

    [Fact]
    public async Task Another_person_and_an_administrator_get_nothing_of_the_course_and_the_goals()
    {
        await using var kit = await AppKit.StartAsync();
        var owner = await AddAsync(kit, "Owner");
        var other = await AddAsync(kit, "Other");
        var admin = await AddAsync(kit, "Admin", "admin");
        await kit.SeedAsync("entries-seed.sql", owner.Id);
        Assert.True((await RunAsync(kit, owner, Svc<SetGoal>(kit), new GoalInput("weight", "at_most", Aim))).Ok);

        var own = await Page(kit, owner, "/kind/weight?span=all");                                                     // the check can see both at all
        Assert.Contains("87,3", own.Html);
        Assert.Contains("77,7", own.Html);

        foreach (var person in new[] { other, admin })
        {
            foreach (var path in new[] { "/", "/kind/weight?span=all", "/kind/weight/goal", "/kind/weight/goal/remove", "/parts/entries/weight" })
            {
                var (status, html) = await Page(kit, person, path);
                Assert.Equal(HttpStatusCode.OK, status);
                foreach (var secret in new[] { "87.3", "87,3", "77.7", "77,7", "note-of-the-owner" }) Assert.DoesNotContain(secret, html);
            }
            var trend = await CallAsync(kit, person, "read_trend", new { kind = "weight", span = "all" });
            Assert.False(trend.IsError);
            Assert.Empty(P(trend.Body, "points")!.AsArray());
            Assert.Null(P(trend.Body, "goal"));
            var goals = await CallAsync(kit, person, "list_goals");
            Assert.DoesNotContain(Aim, goals.Body!.ToJsonString());
            Assert.Equal(ErrorKind.NotFound, (await RunAsync(kit, person, Svc<RemoveGoal>(kit), new GoalKind("weight"))).Error!.Kind);
            Assert.True((await CallAsync(kit, person, "remove_goal", new { kind = "weight" })).IsError);
            Assert.True((await RunAsync(kit, person, Svc<SetGoal>(kit), new GoalInput("weight", "around", "99"))).Ok);       // their own goal, not the owner's
        }
        var still = await Course(kit, owner, "weight", "all", TimeProvider.System);
        Assert.Equal(("at_most", 77.7m), (still.Goal!.Direction, still.Goal.Target));
    }

    [Fact]
    public async Task One_value_per_day_of_the_persons_zone_across_midnight_and_the_spring_clock_change()
    {
        await using var kit = await AppKit.StartAsync();
        Svc<Zones>(kit).Apply("\"Europe/Berlin\"");
        var owner = await AddAsync(kit, "Owner");
        // 29 March 2026 is the night the clock skips from 02:00 to 03:00 in Berlin
        foreach (var (steps, date, time) in new[] { ("100", "2026-03-28", "23:59"), ("200", "2026-03-29", "00:00"), ("300", "2026-03-29", "02:30"), ("400", "2026-03-29", "23:59") })
            await Add(kit, owner, "steps", steps, date, time);
        foreach (var (weight, date, time) in new[] { ("80", "2026-03-28", "23:59"), ("81", "2026-03-29", "00:00"), ("82", "2026-03-29", "02:30") })
            await Add(kit, owner, "weight", weight, date, time);
        var clock = new At("2026-03-28T23:30:00Z");      // 00:30 on the 29th in Berlin, still the 28th in UTC

        var steps7 = await Course(kit, owner, "steps", "7d", clock);
        Assert.Equal("day", steps7.Step);
        Assert.Equal([(new DateOnly(2026, 3, 28), 100m), (new DateOnly(2026, 3, 29), 900m)], steps7.Points.Select(p => (p.Day, p.Value)));
        Assert.Equal((900m, 800m, 500m), (steps7.Latest, steps7.Change, steps7.Average));
        Assert.Equal((900m, 900m), (steps7.Today, steps7.Highest));          // today is the 29th in Berlin
        var later = await Course(kit, owner, "steps", "7d", new At("2026-03-30T10:00:00Z"));
        Assert.Equal((0m, 900m), (later.Today, later.Highest));               // nothing yet today
        var weight7 = await Course(kit, owner, "weight", "7d", clock);
        Assert.Equal([80m, 82m], weight7.Points.Select(p => p.Value));          // the last of the day, not the first and not the sum
        Assert.Equal(2m, weight7.Change);
        Assert.Null(weight7.Highest);

        Assert.True((await RunAsync(kit, owner, Svc<SetGoal>(kit), new GoalInput("steps", "at_least", "8000"))).Ok);
        var goals = await RunAsync(kit, owner, new ListGoals(Svc<Zones>(kit), Svc<Health.Sealing.RowSeal>(kit), clock), default(None));
        Assert.Equal(900m, Assert.Single(goals.Value).Today);
    }

    [Fact]
    public async Task A_span_longer_than_a_year_is_drawn_by_week_from_monday()
    {
        await using var kit = await AppKit.StartAsync();
        Svc<Zones>(kit).Apply("\"Europe/Berlin\"");
        var owner = await AddAsync(kit, "Owner");
        await Add(kit, owner, "weight", "70", "2025-01-05", "23:59");      // a Sunday: the week of 30 December
        await Add(kit, owner, "weight", "80", "2025-01-06", "00:00");      // the Monday after it
        await Add(kit, owner, "weight", "90", "2025-01-08", "08:00");
        await Add(kit, owner, "weight", "100", "2026-03-29", "03:00");     // the night of the clock change
        var clock = new At("2026-03-30T10:00:00Z");

        var all = await Course(kit, owner, "weight", "all", clock);
        Assert.Equal("week", all.Step);
        Assert.Equal([(new DateOnly(2024, 12, 30), 70m), (new DateOnly(2025, 1, 6), 85m), (new DateOnly(2026, 3, 23), 100m)], all.Points.Select(p => (p.Day, p.Value)));
        Assert.Equal((100m, 30m, 85m), (all.Latest, all.Change, all.Average));
        var year = await Course(kit, owner, "weight", "1y", clock);
        Assert.Equal("day", year.Step);
        Assert.Single(year.Points);
    }

    [Fact]
    public async Task No_value_stands_in_a_title_an_address_or_a_log_line()
    {
        var log = new Lines();
        await using var kit = await AppKit.StartAsync(log: log);
        var owner = await AddAsync(kit, "Owner");
        await kit.SeedAsync("entries-seed.sql", owner.Id);

        var saved = await kit.Client.SendAsync(Post("/kind/weight/goal", owner, ("direction", "at_most"), ("target", Aim)), Ct);
        Assert.True((int)saved.StatusCode is >= 300 and < 400, saved.StatusCode.ToString());
        Assert.DoesNotContain("77", saved.Headers.Location!.ToString());
        Assert.True((await RunAsync(kit, owner, Svc<SetGoal>(kit), new GoalInput("steps", "at_least", "7777"))).Ok);
        Assert.False((await CallAsync(kit, owner, "read_trend", new { kind = "weight" })).IsError);
        foreach (var path in new[] { "/", "/kind/weight", "/kind/weight?span=all", "/kind/weight/goal" })
        {
            var (_, html) = await Page(kit, owner, path);
            Assert.DoesNotContain("87", Regex.Match(html, "<title>.*?</title>", RegexOptions.Singleline).Value);
            foreach (Match address in Regex.Matches(html, "(?:href|action|data-part)=\"[^\"]*\""))
                foreach (var secret in new[] { Value, "87,3", "87%2C3", Aim, "77,7", "7777" }) Assert.DoesNotContain(secret, address.Value);
        }
        Assert.NotEmpty(log.All);
        foreach (var secret in new[] { Value, "87,3", Aim, "77,7", "7777", "note-of-the-owner" }) Assert.DoesNotContain(log.All, line => line.Contains(secret));
    }

    [Fact]
    public async Task Verlauf_opens_the_kind_the_person_chose_last_and_keeps_the_span()
    {
        await using var kit = await AppKit.StartAsync();
        var owner = await AddAsync(kit, "Owner");
        var other = await AddAsync(kit, "Other");

        async Task<string> Leads(Person person) => (await kit.Client.SendAsync(kit.Get("/history", person.Session), Ct)).Headers.Location!.ToString();

        Assert.Equal("/kind/weight", await Leads(owner));
        var chosen = await kit.Client.SendAsync(Post("/history", owner, ("kind", "bp"), ("span", "90d")), Ct);
        Assert.Equal("/kind/bp?span=90d", chosen.Headers.Location?.ToString());
        Assert.Equal("/kind/bp", await Leads(owner));
        Assert.Equal("/kind/weight", await Leads(other));
        Assert.Equal(HttpStatusCode.NotFound, (await kit.Client.SendAsync(Post("/history", owner, ("kind", "nothing")), Ct)).StatusCode);
    }

    private sealed class Lines : ILoggerProvider, ILogger
    {
        public readonly ConcurrentQueue<string> All = new();

        public ILogger CreateLogger(string categoryName) => this;

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) => All.Enqueue(formatter(state, exception) + exception);

        public void Dispose() { }
    }
}
