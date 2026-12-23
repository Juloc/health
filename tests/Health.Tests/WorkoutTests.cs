using System.Globalization;
using System.Net;
using Base.Accounts;
using Base.Core;
using Base.Service;
using Health.Workouts;
using static Health.Tests.ToolHarness;

namespace Health.Tests;

/// <summary>
/// Training: a person's training and goal are that person's only, through pages, services AND tools, an administrator included (DATA-03); the week is Monday to Sunday in the person's own zone; the bin keeps 30 days; the limits; a goal
/// reached exactly. Real requests against the app in memory.
/// </summary>
public class WorkoutTests
{
    private const string Note = "training-of-the-owner-xyzzy";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class At(DateTimeOffset now) : TimeProvider
    {
        public At(string utc) : this(DateTimeOffset.Parse(utc, CultureInfo.InvariantCulture)) { }

        public override DateTimeOffset GetUtcNow() => now;
    }

    private static HttpRequestMessage Post(string url, string token, params (string, string)[] fields)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = new FormUrlEncodedContent(fields.Select(f => new KeyValuePair<string, string>(f.Item1, f.Item2))) };
        request.Headers.Add("Cookie", Cookies.SessionName(new AppId(HealthHost.AppIdValue), https: false) + "=" + token);
        request.Headers.Add("Origin", "http://localhost");
        request.Headers.Add(RequestChecks.Header, "1");
        return request;
    }

    private static async Task<(HttpStatusCode Status, string Html)> Send(AppKit kit, HttpRequestMessage request)
    {
        var response = await kit.Client.SendAsync(request, Ct);
        return (response.StatusCode, await response.Content.ReadAsStringAsync(Ct));
    }

    private static async Task<Guid> Add(AppKit kit, Person person, WorkoutInput input)
    {
        var added = await RunAsync(kit, person, Svc<AddWorkout>(kit), input);
        Assert.True(added.Ok, added.Error?.Code);
        return added.Value;
    }

    private static async Task<WorkoutList> List(AppKit kit, Person person, WorkoutQuery? query = null, TimeProvider? clock = null)
    {
        var result = await RunAsync(kit, person, new ListWorkouts(Svc<Zones>(kit), Svc<Health.Sealing.RowSeal>(kit), clock), query ?? new WorkoutQuery());
        Assert.True(result.Ok, result.Error?.Code);
        return result.Value;
    }

    [Theory]
    [InlineData("member")]
    [InlineData("admin")]
    public async Task Another_person_an_administrator_too_gets_nothing_of_a_training_through_pages_services_or_tools(string role)
    {
        await using var kit = await AppKit.StartAsync();
        var owner = await AddAsync(kit, "Owner");
        var other = await AddAsync(kit, "Other", role);
        var id = await Add(kit, owner, new WorkoutInput("run", "37", "5,2", Note: Note));
        Assert.True((await RunAsync(kit, owner, Svc<SetWorkoutGoal>(kit), new WorkoutGoalInput("123"))).Ok);

        Assert.Contains(Note, (await Send(kit, kit.Get("/training", owner.Session))).Html);       // the check can see the training at all
        foreach (var path in new[] { "/", "/training", "/training/goal" })
        {
            var page = await Send(kit, kit.Get(path, other.Session));
            Assert.Equal(HttpStatusCode.OK, page.Status);
            Assert.DoesNotContain(Note, page.Html);
            Assert.DoesNotContain(id.ToString("D"), page.Html);
            Assert.DoesNotContain("123", page.Html.Replace(id.ToString("D"), "").Split("<main", 2)[^1]);       // not the goal either
        }
        Assert.Equal(HttpStatusCode.NotFound, (await Send(kit, kit.Get($"/training/{id:D}", other.Session))).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await Send(kit, Post($"/training/{id:D}", other.Session, ("type", "walk"), ("minutes", "1"), ("date", "2026-12-13"), ("time", "07:10")))).Status);
        foreach (var step in new[] { "delete", "restore" })
            Assert.Equal(HttpStatusCode.NotFound, (await Send(kit, Post($"/training/{id:D}/{step}", other.Session))).Status);

        var listed = await CallAsync(kit, other, "list_workouts");
        Assert.False(listed.IsError);
        Assert.DoesNotContain(Note, listed.Body!.ToJsonString());
        Assert.Empty(P(listed.Body, "items")!.AsArray());
        Assert.DoesNotContain(Note, (await CallAsync(kit, other, "read_today")).Body!.ToJsonString());
        foreach (var error in new[]
        {
            (await RunAsync(kit, other, Svc<ReadWorkout>(kit), id)).Error,
            (await RunAsync(kit, other, Svc<UpdateWorkout>(kit), new WorkoutChange(id, Minutes: "1"))).Error,
            (await RunAsync(kit, other, Svc<DeleteWorkout>(kit), id)).Error,
            (await RunAsync(kit, other, Svc<RestoreWorkout>(kit), id)).Error,
            (await RunAsync(kit, other, Svc<RemoveWorkoutGoal>(kit), default(None))).Error,
        })
            Assert.Equal(ErrorKind.NotFound, error!.Kind);

        var mine = await List(kit, owner);
        Assert.Equal((37, 5200, Note, 1, 123), (mine.Items[0].Minutes, mine.Items[0].Distance, mine.Items[0].Note, mine.Items[0].Version, mine.GoalMinutes));
    }

    [Fact]
    public async Task The_week_total_ends_on_Sunday_night_in_the_persons_zone()
    {
        await using var kit = await AppKit.StartAsync();
        Svc<Zones>(kit).Apply("\"Europe/Berlin\"");
        var owner = await AddAsync(kit, "Owner");
        var sunday = new At("2027-01-03T22:30:00Z");       // 23:30 on Sunday 3 January in Berlin
        var monday = new At("2027-01-03T23:30:00Z");       // 00:30 on Monday 4 January in Berlin, still Sunday in UTC

        await Add(kit, owner, new WorkoutInput("walk", "1", Date: "2026-12-27", Time: "23:59"));          // the Sunday of the week before
        await Add(kit, owner, new WorkoutInput("walk", "2", Date: "2026-12-28", Time: "00:00"));          // the Monday
        foreach (var (clock, minutes) in new[] { (sunday, "4"), (monday, "8") })                              // no day and no time: now, in the person's zone
            Assert.True((await RunAsync(kit, owner, new AddWorkout(Svc<Zones>(kit), Svc<Health.Sealing.RowSeal>(kit), clock), new WorkoutInput("run", minutes))).Ok);

        var before = await List(kit, owner, clock: sunday);
        Assert.Equal((new DateOnly(2026, 12, 28), 6), (before.WeekFrom, before.WeekMinutes));
        Assert.Equal([2, 0, 0, 0, 0, 0, 4], before.DayMinutes);
        var after = await List(kit, owner, clock: monday);
        Assert.Equal((new DateOnly(2027, 1, 4), 8), (after.WeekFrom, after.WeekMinutes));
        Assert.Equal(new DateOnly(2027, 1, 4), Assert.Single(after.Items).Day);

        var heute = (await RunAsync(kit, owner, new Entries.ReadToday(Svc<Zones>(kit), Svc<Health.Sealing.RowSeal>(kit), monday), default(None))).Value.Training;
        Assert.Equal((8, 8), (heute.WeekMinutes, Assert.Single(heute.Workouts).Minutes));
    }

    [Fact]
    public async Task Delete_has_Undo_and_the_bin_keeps_a_training_for_30_days()
    {
        await using var kit = await AppKit.StartAsync();
        var owner = await AddAsync(kit, "Owner");
        var id = await Add(kit, owner, new WorkoutInput("swim", "40", Note: Note));

        Assert.Equal(HttpStatusCode.SeeOther, (await Send(kit, Post($"/training/{id:D}/delete", owner.Session))).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await Send(kit, kit.Get($"/training/{id:D}", owner.Session))).Status);
        var gone = await List(kit, owner);
        Assert.Equal((0, 0), (gone.Items.Count, gone.WeekMinutes));
        Assert.Equal(HttpStatusCode.SeeOther, (await Send(kit, Post($"/training/{id:D}/restore", owner.Session))).Status);
        Assert.Contains(Note, (await Send(kit, kit.Get("/training", owner.Session))).Html);

        var deleted = DateTimeOffset.UtcNow;
        Assert.True((await RunAsync(kit, owner, new DeleteWorkout(new At(deleted)), id)).Ok);
        Assert.Equal(ErrorKind.NotFound, (await RunAsync(kit, owner, new RestoreWorkout(new At(deleted.AddDays(31))), id)).Error!.Kind);
        Assert.True((await RunAsync(kit, owner, new RestoreWorkout(new At(deleted.AddDays(29))), id)).Ok);
    }

    [Theory]
    [InlineData("0", null, "minutes")]
    [InlineData("1441", null, "minutes")]
    [InlineData("1.5", null, "minutes")]
    [InlineData("30", "-1", "km")]
    [InlineData("30", "0", "km")]
    public async Task A_training_outside_the_limits_is_refused(string minutes, string? km, string field)
    {
        await using var kit = await AppKit.StartAsync();
        var owner = await AddAsync(kit, "Owner");
        var refused = await RunAsync(kit, owner, Svc<AddWorkout>(kit), new WorkoutInput("run", minutes, km));
        Assert.Equal(ErrorKind.Invalid, refused.Error!.Kind);
        Assert.Contains(field, refused.Error.Fields!.Keys);
        foreach (var ok in new[] { "1", "1440" }) await Add(kit, owner, new WorkoutInput("run", ok));
        Assert.Equal(2, (await List(kit, owner)).Items.Count);
    }

    [Fact]
    public async Task A_change_keeps_what_is_not_given_and_counts_the_version()
    {
        await using var kit = await AppKit.StartAsync();
        var owner = await AddAsync(kit, "Owner");
        var id = await Add(kit, owner, new WorkoutInput("bike", "30", "12.5", Note: Note));
        Assert.True((await RunAsync(kit, owner, Svc<UpdateWorkout>(kit), new WorkoutChange(id, Minutes: "45"))).Ok);
        var row = (await RunAsync(kit, owner, Svc<ReadWorkout>(kit), id)).Value;
        Assert.Equal(("bike", 45, 12500, Note, 2), (row.Type, row.Minutes, row.Distance, row.Note, row.Version));
        Assert.True((await RunAsync(kit, owner, Svc<UpdateWorkout>(kit), new WorkoutChange(id, Km: ""))).Ok);
        Assert.Null((await RunAsync(kit, owner, Svc<ReadWorkout>(kit), id)).Value.Distance);
    }

    [Fact]
    public async Task The_ring_is_there_with_a_goal_only_and_is_done_when_the_goal_is_reached_exactly()
    {
        await using var kit = await AppKit.StartAsync();
        var owner = await AddAsync(kit, "Owner");
        await Add(kit, owner, new WorkoutInput("yoga", "29"));
        Assert.DoesNotContain("Training diese Woche", (await Send(kit, kit.Get("/", owner.Session))).Html);

        Assert.Equal(HttpStatusCode.SeeOther, (await Send(kit, Post("/training/goal", owner.Session, ("minutes", "30")))).Status);
        foreach (var path in new[] { "/", "/training" })
        {
            var html = (await Send(kit, kit.Get(path, owner.Session))).Html;
            Assert.Contains("Training diese Woche", html);
            Assert.DoesNotContain("dial ok", html);
        }
        await Add(kit, owner, new WorkoutInput("yoga", "1"));
        foreach (var path in new[] { "/", "/training" })
            Assert.Contains("dial ok", (await Send(kit, kit.Get(path, owner.Session))).Html);

        Assert.Equal(HttpStatusCode.SeeOther, (await Send(kit, Post("/training/goal/remove", owner.Session))).Status);
        Assert.Null((await List(kit, owner)).GoalMinutes);
        Assert.DoesNotContain("Training diese Woche", (await Send(kit, kit.Get("/", owner.Session))).Html);
    }
}
