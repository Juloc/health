using System.Globalization;
using System.Net;
using Base.Accounts;
using Base.Core;
using Base.Data;
using Base.Service;
using Base.Ui;
using Base.Web.Notifications;
using Health.Medicines;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using static Health.Tests.ToolHarness;

namespace Health.Tests;

/// <summary>
/// The medicines: a person's medicines and intakes are that person's only, through pages and tools, an administrator included (DATA-03); a reminder names no medicine, dose or time, is sent once per time, only for what is open and not late, also on the
/// days the clocks change. The reminder worker is left out of the app here; a test runs a round itself.
/// </summary>
public class MedicineTests
{
    private const string Name = "medicine-of-the-owner-xyzzy", Dose = "dose-of-the-owner-plugh";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class At(string utc) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => Utc(utc);
    }

    private static DateTimeOffset Utc(string utc) => DateTimeOffset.Parse(utc, CultureInfo.InvariantCulture);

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

    private static async Task<(AppKit Kit, Person Owner)> Start(string zone = "Europe/Berlin")
    {
        var kit = await AppKit.StartAsync(background: false);
        Svc<Zones>(kit).Apply("\"" + zone + "\"");
        return (kit, await AddAsync(kit, "Owner"));
    }

    private static async Task<Guid> Add(AppKit kit, Person person, params string[] times)
    {
        var added = await RunAsync(kit, person, Svc<AddMedication>(kit), new MedicineInput(Name, times, Dose));
        Assert.True(added.Ok, added.Error?.Code);
        return added.Value;
    }

    private static async Task<IReadOnlyList<Intake>> Intakes(AppKit kit, Person person, TimeProvider clock) =>
        Assert.Single((await RunAsync(kit, person, new ListMedications(Svc<Zones>(kit), Svc<Health.Sealing.RowSeal>(kit), clock), default(None))).Value).Today;

    private static async Task<bool> Record(AppKit kit, Person person, TimeProvider clock, Guid id, string time, string state, string? day = null) =>
        (await RunAsync(kit, person, new RecordIntake(Svc<Zones>(kit), clock), new IntakeInput(id, time, state, day is null ? null : Day(day)))).Ok;

    /// <summary>A round of its own, as a second worker or a restarted server has it.</summary>
    private static Task Round(AppKit kit, string utc) =>
        new IntakeReminderRound(Svc<NpgsqlDataSource>(kit), Svc<Notifier>(kit), Svc<Zones>(kit), Svc<TextCatalog>(kit), NullLogger<IntakeReminderRound>.Instance).RunAsync(Utc(utc), Ct);

    private static async Task<int> Claims(AppKit kit) => (int)await Svc<NpgsqlDataSource>(kit).ScalarAsync<long>("select count(*) from intake_reminders", Ct);

    private static async Task<IReadOnlyList<(string Title, string Body, string Link)>> Told(AppKit kit, Person person) =>
        [.. await Svc<NpgsqlDataSource>(kit).QueryAsync("select title, body, coalesce(link, '') from notifications where user_id = $1", r => (r.GetString(0), r.GetString(1), r.GetString(2)), Ct, person.Id)];

    [Fact]
    public async Task Nobody_is_reminded_whose_access_has_ended()
    {
        var (kit, owner) = await Start();
        await using var _ = kit;
        await Add(kit, owner, "08:00");
        await Svc<NpgsqlDataSource>(kit).ExecAsync("update users set hub_ended_at = now() where id = $1", Ct, owner.Id);
        await Round(kit, "2027-01-11T07:05:00Z");       // 08:05 in Berlin
        Assert.Equal(0, await Claims(kit));
        Assert.Empty(await Told(kit, owner));
    }

    [Theory]
    [InlineData("member")]
    [InlineData("admin")]
    public async Task Another_person_an_administrator_too_sees_and_changes_nothing(string role)
    {
        var (kit, owner) = await Start();
        await using var _ = kit;
        var other = await AddAsync(kit, "Other", role);
        var id = await Add(kit, owner, "00:00");

        Assert.Contains(Name, (await Send(kit, kit.Get("/medikamente", owner.Session))).Html);       // the check can see the name at all
        foreach (var path in new[] { "/", "/medikamente" })
        {
            var page = await Send(kit, kit.Get(path, other.Session));
            Assert.Equal(HttpStatusCode.OK, page.Status);
            Assert.DoesNotContain(Name, page.Html);
            Assert.DoesNotContain(id.ToString("D"), page.Html);
        }
        Assert.Equal(HttpStatusCode.NotFound, (await Send(kit, kit.Get($"/medikamente/{id:D}", other.Session))).Status);
        foreach (var step in new[] { "taken", "skipped", "open", "delete", "restore" })
            Assert.Equal(HttpStatusCode.NotFound, (await Send(kit, Post($"/medikamente/{id:D}/{step}", other.Session, ("time", "00:00")))).Status);
        await Send(kit, Post("/medikamente/slot/taken", other.Session, ("time", "00:00")));

        var listed = await CallAsync(kit, other, "list_medications");
        Assert.False(listed.IsError);
        Assert.DoesNotContain(Name, listed.Body!.ToJsonString());
        foreach (var error in new[]
        {
            (await RunAsync(kit, other, Svc<ReadMedication>(kit), id)).Error,
            (await RunAsync(kit, other, Svc<RecordIntake>(kit), new IntakeInput(id, "00:00", "taken"))).Error,
            (await RunAsync(kit, other, Svc<UpdateMedication>(kit), new MedicationChange(id, "taken"))).Error,
            (await RunAsync(kit, other, Svc<DeleteMedication>(kit), id)).Error,
            (await RunAsync(kit, other, Svc<RestoreMedication>(kit), id)).Error,
        })
            Assert.Equal(ErrorKind.NotFound, error!.Kind);

        var still = Assert.Single((await RunAsync(kit, owner, Svc<ListMedications>(kit), default(None))).Value);
        Assert.Equal((Name, IntakeState.Due), (still.Name, still.Today[0].State));
    }

    [Fact]
    public async Task The_notification_names_no_medicine_dose_or_time()
    {
        var (kit, owner) = await Start();
        await using var _ = kit;
        await Add(kit, owner, "08:00");
        await Round(kit, "2027-01-11T07:05:00Z");       // 08:05 in Berlin

        var (title, body, link) = Assert.Single(await Told(kit, owner));
        Assert.Equal(("Zeit für deine Einnahme", "", "/medikamente"), (title, body, link));
    }

    [Fact]
    public async Task A_time_is_told_once_with_two_rounds_at_once_and_after_a_restart()
    {
        var (kit, owner) = await Start();
        await using var _ = kit;
        await Add(kit, owner, "08:00");
        await Add(kit, owner, "08:00", "20:00");       // two medicines at one time are one notification

        await Task.WhenAll(Round(kit, "2027-01-11T07:00:00Z"), Round(kit, "2027-01-11T07:00:00Z"));
        await Round(kit, "2027-01-11T07:30:00Z");
        Assert.Equal(1, await Claims(kit));
        Assert.Single(await Told(kit, owner));
        await Round(kit, "2027-01-11T19:00:00Z");       // the next time of the day is its own
        Assert.Equal(2, await Claims(kit));
    }

    [Fact]
    public async Task Nothing_for_paused_ended_taken_skipped_or_late()
    {
        var (kit, owner) = await Start();
        await using var _ = kit;
        var clock = new At("2027-01-11T06:00:00Z");
        var paused = await Add(kit, owner, "08:00");
        Assert.True((await RunAsync(kit, owner, Svc<UpdateMedication>(kit), new MedicationChange(paused, Active: false))).Ok);
        var ended = await Add(kit, owner, "08:00");
        Assert.True((await RunAsync(kit, owner, Svc<UpdateMedication>(kit), new MedicationChange(ended, To: "2027-01-10"))).Ok);
        var taken = await Add(kit, owner, "08:00");
        Assert.True(await Record(kit, owner, clock, taken, "08:00", IntakeState.Taken));
        var skipped = await Add(kit, owner, "08:00");
        Assert.True(await Record(kit, owner, clock, skipped, "08:00", IntakeState.Skipped));

        await Round(kit, "2027-01-11T07:05:00Z");
        Assert.Equal(0, await Claims(kit));
        Assert.Empty(await Told(kit, owner));

        await Add(kit, owner, "08:00");
        await Round(kit, "2027-01-11T06:59:00Z");       // not yet
        await Round(kit, "2027-01-11T08:01:00Z");       // 61 minutes late: a server that was off sends nothing old
        Assert.Equal(0, await Claims(kit));
        await Round(kit, "2027-01-11T08:00:00Z");
        Assert.Equal(1, await Claims(kit));
    }

    [Fact]
    public async Task A_time_just_before_midnight_is_still_told_just_after_it()
    {
        var (kit, owner) = await Start();
        await using var _ = kit;
        await Add(kit, owner, "23:50");
        await Round(kit, "2027-01-11T23:10:00Z");       // 00:10 of the 12th in Berlin
        Assert.Equal(1, await Claims(kit));
    }

    [Fact]
    public async Task The_days_the_clocks_change()
    {
        Assert.True(Zones.TryFind("Europe/Berlin", out var berlin));
        Assert.Equal(Utc("2027-03-28T01:30:00Z"), Slots.Moment(Day("2027-03-28"), 150, berlin));       // 02:30 does not exist: it is 03:30
        Assert.Equal(Utc("2027-10-31T00:30:00Z"), Slots.Moment(Day("2027-10-31"), 150, berlin));       // 02:30 happens twice: the first one

        var (kit, owner) = await Start();
        await using var _ = kit;
        await Add(kit, owner, "02:30");
        await Round(kit, "2027-03-28T01:10:00Z");
        Assert.Equal(0, await Claims(kit));
        await Round(kit, "2027-03-28T01:35:00Z");
        Assert.Equal(1, await Claims(kit));
        await Round(kit, "2027-10-31T00:35:00Z");
        Assert.Equal(1, await Claims(kit));       // the autumn one; the claim of spring is older than 30 days and gone
        await Round(kit, "2027-10-31T01:30:00Z");       // the second 02:30
        Assert.Equal(1, await Claims(kit));
    }

    [Fact]
    public async Task Times_changed_during_the_day_keep_what_was_said()
    {
        var (kit, owner) = await Start();
        await using var _ = kit;
        var clock = new At("2027-01-11T11:00:00Z");       // 12:00 in Berlin
        var id = await Add(kit, owner, "08:00", "20:00");
        Assert.True(await Record(kit, owner, clock, id, "08:00", IntakeState.Taken));
        Assert.True((await RunAsync(kit, owner, Svc<UpdateMedication>(kit), new MedicationChange(id, Times: ["11:30", "21:00"]))).Ok);

        Assert.Equal([new("08:00", IntakeState.Taken), new("11:30", IntakeState.Due), new("21:00", IntakeState.Open)], await Intakes(kit, owner, clock));
        await Round(kit, "2027-01-11T11:00:00Z");
        Assert.Equal(1, await Claims(kit));
        await Round(kit, "2027-01-11T19:00:00Z");       // the old 20:00 is gone
        Assert.Equal(1, await Claims(kit));
        Assert.True(await Record(kit, owner, clock, id, "08:00", IntakeState.Skipped));       // said once, the slot can still be corrected
        Assert.False(await Record(kit, owner, clock, id, "20:00", IntakeState.Taken));
    }

    [Fact]
    public async Task A_state_said_twice_changes_nothing_and_the_past_is_seven_days()
    {
        var (kit, owner) = await Start();
        await using var _ = kit;
        var id = await Add(kit, owner, "08:00");
        var first = new At("2027-01-11T08:00:00Z");
        Assert.True(await Record(kit, owner, first, id, "08:00", IntakeState.Taken));
        var db = Svc<NpgsqlDataSource>(kit);
        var at = await db.ScalarAsync<DateTime>("select at from intakes", Ct);
        Assert.True(await Record(kit, owner, new At("2027-01-11T09:00:00Z"), id, "08:00", IntakeState.Taken));
        Assert.Equal(at, await db.ScalarAsync<DateTime>("select at from intakes", Ct));

        Assert.True(await Record(kit, owner, first, id, "08:00", IntakeState.Taken, "2027-01-04"));
        Assert.False(await Record(kit, owner, first, id, "08:00", IntakeState.Taken, "2027-01-03"));
        Assert.False(await Record(kit, owner, first, id, "08:00", IntakeState.Taken, "2027-01-12"));
        Assert.False(await Record(kit, owner, first, id, "09:00", IntakeState.Taken));
        Assert.True(await Record(kit, owner, first, id, "08:00", IntakeState.Open));
        Assert.Equal(IntakeState.Due, Assert.Single(await Intakes(kit, owner, first)).State);
    }

    [Fact]
    public async Task Delete_and_undo_keep_the_intakes_and_a_deleted_one_is_not_told()
    {
        var (kit, owner) = await Start();
        await using var _ = kit;
        var id = await Add(kit, owner, "08:00");
        var clock = new At("2027-01-11T06:00:00Z");
        Assert.True(await Record(kit, owner, clock, id, "08:00", IntakeState.Skipped));

        Assert.Equal(HttpStatusCode.SeeOther, (await Send(kit, Post($"/medikamente/{id:D}/delete", owner.Session))).Status);
        Assert.Empty((await RunAsync(kit, owner, Svc<ListMedications>(kit), default(None))).Value);
        await Round(kit, "2027-01-12T07:05:00Z");
        Assert.Equal(0, await Claims(kit));
        Assert.Equal(HttpStatusCode.SeeOther, (await Send(kit, Post($"/medikamente/{id:D}/restore", owner.Session))).Status);
        Assert.Equal(IntakeState.Skipped, Assert.Single(await Intakes(kit, owner, clock)).State);
    }

    [Fact]
    public async Task The_dialog_saves_Heute_shows_the_card_only_with_a_medicine_and_its_tick_takes_the_time()
    {
        var (kit, owner) = await Start("UTC");
        await using var _ = kit;
        Assert.DoesNotContain("Einnahme", (await Send(kit, kit.Get("/", owner.Session))).Html);

        var wrong = await Send(kit, Post("/medikamente/new", owner.Session, ("name", ""), ("mode", "days"), ("count", "2"), ("time1", "00:00")));
        Assert.Contains("f-time2", wrong.Html);
        var saved = await Send(kit, Post("/medikamente/new", owner.Session, ("name", Name), ("mode", "daily"), ("count", "1"), ("time1", "00:00")));
        Assert.Equal(HttpStatusCode.SeeOther, saved.Status);

        var today = DateTime.UtcNow.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var heute = (await Send(kit, kit.Get("/", owner.Session))).Html;
        Assert.Contains("Einnahme 00:00", heute);
        Assert.Contains("1 Medikament · noch offen", heute);
        Assert.DoesNotContain(Name, heute);
        Assert.Equal(HttpStatusCode.SeeOther, (await Send(kit, Post("/medikamente/slot/taken", owner.Session, ("day", today), ("time", "00:00")))).Status);
        Assert.Contains("1 Medikament · genommen", (await Send(kit, kit.Get("/", owner.Session))).Html);
        Assert.Equal(HttpStatusCode.SeeOther, (await Send(kit, Post("/medikamente/slot/open", owner.Session, ("day", today), ("time", "00:00")))).Status);
        Assert.Contains("1 Medikament · noch offen", (await Send(kit, kit.Get("/", owner.Session))).Html);
    }
}
