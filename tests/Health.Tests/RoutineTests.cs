using System.Globalization;
using System.Net;
using Base.Accounts;
using Base.Core;
using Base.Service;
using Health.Routines;
using static Health.Tests.ToolHarness;

namespace Health.Tests;

/// <summary>
/// The routines: a person's routines and ticks are that person's only, through the pages AND the tools, an administrator included (DATA-03); a tick of a day counts once; the week is the ISO week of the person's own zone, over midnight and over New Year;
/// a routine that comes back from the bin has its ticks. Real requests against the app in memory.
/// </summary>
public class RoutineTests
{
    private const string Name = "routine-of-the-owner-xyzzy";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class At(string utc) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.Parse(utc, CultureInfo.InvariantCulture);
    }

    private static DateOnly Day(string day) => DateOnly.ParseExact(day, "yyyy-MM-dd", CultureInfo.InvariantCulture);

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

    private static async Task<Guid> Add(AppKit kit, Person person, string name, int[]? days = null, int? perWeek = null)
    {
        var added = await RunAsync(kit, person, Svc<AddRoutine>(kit), new RoutineInput(name, days, perWeek));
        Assert.True(added.Ok, added.Error?.Code);
        return added.Value;
    }

    private static async Task<RoutineToday> Today(AppKit kit, Person person, TimeProvider clock) =>
        Assert.Single((await RunAsync(kit, person, new ListRoutines(Svc<Zones>(kit), clock), default(None))).Value);

    private static async Task<IReadOnlyList<DateOnly>> Ticks(AppKit kit, Person person, Guid id, string from, string to) =>
        (await RunAsync(kit, person, Svc<ReadRoutineDays>(kit), new RoutineRange(id, Day(from), Day(to)))).Value.Days;

    [Theory]
    [InlineData("member")]
    [InlineData("admin")]
    public async Task Another_person_an_administrator_too_gets_nothing_of_a_routine_through_pages_or_tools(string role)
    {
        await using var kit = await AppKit.StartAsync();
        var owner = await AddAsync(kit, "Owner");
        var other = await AddAsync(kit, "Other", role);
        var id = await Add(kit, owner, Name, [1, 2, 3, 4, 5, 6, 7]);
        Assert.True((await RunAsync(kit, owner, Svc<TickRoutine>(kit), new RoutineDay(id))).Ok);

        Assert.Contains(Name, (await Send(kit, kit.Get("/", owner.Session))).Html);       // the check can see the name at all
        foreach (var path in new[] { "/", "/routines" })
        {
            var page = await Send(kit, kit.Get(path, other.Session));
            Assert.Equal(HttpStatusCode.OK, page.Status);
            Assert.DoesNotContain(Name, page.Html);
            Assert.DoesNotContain(id.ToString("D"), page.Html);
        }
        foreach (var path in new[] { $"/routines/{id:D}", $"/routines/{id:D}/edit" })
            Assert.Equal(HttpStatusCode.NotFound, (await Send(kit, kit.Get(path, other.Session))).Status);
        foreach (var step in new[] { "tick", "untick", "delete", "restore", "edit" })
            Assert.Equal(HttpStatusCode.NotFound, (await Send(kit, Post($"/routines/{id:D}/{step}", other.Session, ("name", "taken"), ("mode", "days"), ("days", "1")))).Status);

        var listed = await CallAsync(kit, other, "list_routines");
        Assert.False(listed.IsError);
        Assert.DoesNotContain(Name, listed.Body!.ToJsonString());
        Assert.True((await CallAsync(kit, other, "read_routine_days", new { id })).IsError);
        foreach (var error in new[]
        {
            (await RunAsync(kit, other, Svc<ReadRoutine>(kit), id)).Error,
            (await RunAsync(kit, other, Svc<TickRoutine>(kit), new RoutineDay(id))).Error,
            (await RunAsync(kit, other, Svc<UntickRoutine>(kit), new RoutineDay(id))).Error,
            (await RunAsync(kit, other, Svc<UpdateRoutine>(kit), new RoutineChange(id, "taken"))).Error,
            (await RunAsync(kit, other, Svc<DeleteRoutine>(kit), id)).Error,
            (await RunAsync(kit, other, Svc<RestoreRoutine>(kit), id)).Error,
        })
            Assert.Equal(ErrorKind.NotFound, error!.Kind);

        var still = (await RunAsync(kit, owner, Svc<ListRoutines>(kit), default(None))).Value;
        Assert.Equal((Name, true, 1), (still[0].Name, still[0].DoneToday, still[0].DoneThisWeek));
    }

    [Fact]
    public async Task A_tick_of_a_day_counts_once_and_one_untick_takes_it_back()
    {
        await using var kit = await AppKit.StartAsync();
        var owner = await AddAsync(kit, "Owner");
        var id = await Add(kit, owner, "Stretch", perWeek: 3);
        var today = DateTime.UtcNow.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        for (var i = 0; i < 2; i++)
            Assert.Equal(HttpStatusCode.SeeOther, (await Send(kit, Post($"/routines/{id:D}/tick", owner.Session, ("day", today)))).Status);
        Assert.True((await RunAsync(kit, owner, Svc<TickRoutine>(kit), new RoutineDay(id, Day(today)))).Ok);
        Assert.Single(await Ticks(kit, owner, id, today, today));
        var done = await Send(kit, kit.Get("/", owner.Session));
        Assert.Contains($"/routines/{id:D}/untick", done.Html);
        Assert.Contains("1 von 3 diese Woche", done.Html);

        Assert.Equal(HttpStatusCode.SeeOther, (await Send(kit, Post($"/routines/{id:D}/untick", owner.Session, ("day", today)))).Status);
        Assert.Empty(await Ticks(kit, owner, id, today, today));
        Assert.Contains($"/routines/{id:D}/tick", (await Send(kit, kit.Get("/", owner.Session))).Html);
        var tomorrow = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(2);
        Assert.False((await RunAsync(kit, owner, Svc<TickRoutine>(kit), new RoutineDay(id, tomorrow))).Ok);       // no tick ahead of the day
    }

    [Fact]
    public async Task The_week_is_the_ISO_week_of_the_persons_zone_over_midnight_and_over_New_Year()
    {
        await using var kit = await AppKit.StartAsync();
        Svc<Zones>(kit).Apply("\"Europe/Berlin\"");
        var owner = await AddAsync(kit, "Owner");
        var id = await Add(kit, owner, "Read", perWeek: 2);
        var sunday = new At("2027-01-03T22:30:00Z");       // 23:30 on Sunday 3 January in Berlin, the last evening of week 53 of 2026
        var monday = new At("2027-01-03T23:30:00Z");       // 00:30 on Monday 4 January in Berlin, still Sunday in UTC

        foreach (var day in new[] { "2026-12-27", "2026-12-31", "2027-01-01" })          // the Sunday of week 52, then two days of week 53
            Assert.True((await RunAsync(kit, owner, new TickRoutine(Svc<Zones>(kit), sunday), new RoutineDay(id, Day(day)))).Ok);

        var before = await Today(kit, owner, sunday);
        Assert.Equal((2, false, false), (before.DoneThisWeek, before.DoneToday, before.DueToday));       // two of two: not due any more
        var after = await Today(kit, owner, monday);
        Assert.Equal((0, false, true), (after.DoneThisWeek, after.DoneToday, after.DueToday));
        Assert.True((await RunAsync(kit, owner, new TickRoutine(Svc<Zones>(kit), monday), new RoutineDay(id))).Ok);       // "today" is the 4th
        Assert.Equal([Day("2027-01-04")], await Ticks(kit, owner, id, "2027-01-02", "2027-01-05"));
    }

    [Fact]
    public async Task A_routine_that_comes_back_from_the_bin_has_its_ticks()
    {
        await using var kit = await AppKit.StartAsync();
        var owner = await AddAsync(kit, "Owner");
        var id = await Add(kit, owner, Name, [1, 3, 5]);
        var yesterday = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-1);
        Assert.True((await RunAsync(kit, owner, Svc<TickRoutine>(kit), new RoutineDay(id, yesterday))).Ok);

        Assert.Equal(HttpStatusCode.SeeOther, (await Send(kit, Post($"/routines/{id:D}/delete", owner.Session))).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await Send(kit, kit.Get($"/routines/{id:D}", owner.Session))).Status);
        Assert.Empty((await RunAsync(kit, owner, Svc<ListRoutines>(kit), default(None))).Value);
        Assert.Equal(HttpStatusCode.SeeOther, (await Send(kit, Post($"/routines/{id:D}/restore", owner.Session))).Status);

        var page = await Send(kit, kit.Get($"/routines/{id:D}", owner.Session));
        Assert.Equal(HttpStatusCode.OK, page.Status);
        Assert.Contains(Name, page.Html);
        var days = await RunAsync(kit, owner, Svc<ReadRoutineDays>(kit), new RoutineRange(id, yesterday, yesterday));
        Assert.Equal([yesterday], days.Value.Days);
    }
}
