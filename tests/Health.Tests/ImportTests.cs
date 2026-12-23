using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using Base.Core;
using Base.Data;
using Base.Service;
using Health.Entries;
using Health.Goals;
using Health.Import;
using Health.Workouts;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using static Health.Tests.ToolHarness;

namespace Health.Tests;

/// <summary>
/// The import of an Apple Health export: what is read and how, nothing twice, one source per day, the bin and "undo", only the person's own, and files that are not taken. Every file here is made up.
/// </summary>
public class ImportTests
{
    private const string Watch = "Made-up Watch", Phone = "Made-up iPhone";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // Apple's export writes its own DTD in front of the records
    private const string Dtd = """
        <!DOCTYPE HealthData [
        <!-- HealthKit Export Version: 14 -->
        <!ELEMENT HealthData (ExportDate,(Record|Correlation|Workout)*)>
        <!ATTLIST HealthData locale CDATA #REQUIRED>
        ]>
        """;

    private static string Xml(string body, string dtd = Dtd, string exported = "2026-06-01 12:00:00 +0200") =>
        $"<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n{dtd}\n<HealthData locale=\"de_DE\">\n <ExportDate value=\"{exported}\"/>\n{body}\n</HealthData>\n";

    private static string Rec(string type, string start, string? value, string unit = "", string source = Phone, string? end = null) =>
        $" <Record type=\"HK{(type == "SleepAnalysis" ? "Category" : "Quantity")}TypeIdentifier{type}\" sourceName=\"{source}\" unit=\"{unit}\" startDate=\"{start}\" endDate=\"{end ?? start}\" value=\"{value}\"/>\n";

    private static string Asleep(string start, string end, string value = "AsleepCore", string source = Watch) => Rec("SleepAnalysis", start, "HKCategoryValueSleepAnalysis" + value, "", source, end);

    private static byte[] Zip(string xml, string name = "apple_health_export/Exportieren.xml")
    {
        var bytes = new MemoryStream();
        using (var zip = new ZipArchive(bytes, ZipArchiveMode.Create, leaveOpen: true))
        {
            Entry(zip, "apple_health_export/export_cda.xml", "<?xml version=\"1.0\"?><ClinicalDocument/>");
            Entry(zip, "apple_health_export/workout-routes/route.gpx", "<gpx/>");
            Entry(zip, name, xml);
        }
        return bytes.ToArray();

        static void Entry(ZipArchive zip, string name, string text)
        {
            // the smallest form, as whoever builds a bomb would: ordinary compression of a repeated text can stay under the ratio
            using var writer = new StreamWriter(zip.CreateEntry(name, CompressionLevel.SmallestSize).Open(), new UTF8Encoding(false));
            writer.Write(text);
        }
    }

    private static async Task<AppKit> Start()
    {
        var kit = await AppKit.StartAsync(background: false);
        Svc<Zones>(kit).Apply("\"Europe/Berlin\"");
        return kit;
    }

    private static async Task<T> Run<TIn, T>(AppKit kit, Person person, Service<TIn, T> service, TIn input)
    {
        var result = await RunAsync(kit, person, service, input);
        Assert.True(result.Ok, result.Error?.Code);
        return result.Value;
    }

    private static async Task<Guid> Upload(AppKit kit, Person person, Stream file)
    {
        var upload = await Svc<ImportUploads>(kit).ReceiveAsync(person.Id, file, Ct);
        Assert.True(upload.Ok, upload.Error?.Code);
        return upload.Value;
    }

    private static async Task<Guid> Start(AppKit kit, Person person, byte[] file) =>
        await Run(kit, person, Svc<StartImport>(kit), new ImportUpload(await Upload(kit, person, new MemoryStream(file))));

    private static async Task<ImportView> ReadFile(AppKit kit, Person person, byte[] file)
    {
        var id = await Start(kit, person, file);
        await Svc<ImportRound>(kit).RunAsync(Ct);
        Assert.False(File.Exists(Svc<ImportFiles>(kit).PathOf(id)), "the file stays");
        return await Run(kit, person, Svc<ReadImport>(kit), new ImportQuery(id));
    }

    private static async Task<(Guid Id, IReadOnlyDictionary<string, int> Counts)> Take(AppKit kit, Person person, string body)
    {
        var view = await ReadFile(kit, person, Zip(Xml(body)));
        Assert.Equal((ImportStates.Ready, (string?)null), (view.State, view.Error));
        return (view.Id, await Run(kit, person, Svc<TakeImport>(kit), new TakeRequest(view.Id)));
    }

    private static async Task<IReadOnlyList<EntryRow>> Entries(AppKit kit, Person person, string kind) =>
        (await Run(kit, person, Svc<ListEntries>(kit), new EntryQuery(kind, Limit: 100))).Items;

    private static async Task<List<(DateOnly, decimal, decimal?)>> Values(AppKit kit, Person person, string kind) =>
        [.. (await Entries(kit, person, kind)).Select(e => (e.Day, e.Value, e.Value2)).Order()];

    private static DateOnly D(int month, int day) => new(2026, month, day);

    private const string Body = " <Record type=\"HKQuantityTypeIdentifierBodyMass\" sourceName=\"Made-up scale\" unit=\"lb\" startDate=\"2026-05-02 07:00:00 +0200\" endDate=\"2026-05-02 07:00:00 +0200\" value=\"176.37\"/>\n";

    [Fact]
    public async Task The_kinds_are_read_with_their_units_and_the_same_file_twice_adds_nothing()
    {
        await using var kit = await Start();
        var owner = await AddAsync(kit, "Owner");
        const string at = "2026-05-02 08:00:00 +0200";
        var pair = Rec("BloodPressureSystolic", at, "121", "mmHg") + Rec("BloodPressureDiastolic", at, "79", "mmHg");
        var body = Body
            + Rec("RestingHeartRate", at, "57.6", "count/min")
            + $" <Correlation type=\"HKCorrelationTypeIdentifierBloodPressure\" sourceName=\"{Phone}\" startDate=\"{at}\" endDate=\"{at}\">\n{pair} </Correlation>\n" + pair
            + Rec("DietaryWater", at, "500", "mL") + Rec("DietaryWater", "2026-05-02 10:00:00 +0200", "0.25", "L") + Rec("DietaryWater", "2026-05-02 11:00:00 +0200", "8", "fl_oz_us")
            + Rec("HeartRate", at, "88", "count/min") + Rec("BodyMass", "2026-05-03 07:00:00 +0200", "12", "stone")
            + " <Workout workoutActivityType=\"HKWorkoutActivityTypeCycling\" duration=\"42.4\" durationUnit=\"min\" sourceName=\"Made-up Watch\" startDate=\"2026-05-02 17:00:00 +0200\" endDate=\"2026-05-02 17:43:00 +0200\">\n"
            + "  <WorkoutStatistics type=\"HKQuantityTypeIdentifierDistanceCycling\" sum=\"12.5\" unit=\"km\"/>\n </Workout>\n"
            + " <Workout workoutActivityType=\"HKWorkoutActivityTypeFencing\" duration=\"30\" durationUnit=\"min\" totalDistance=\"1\" totalDistanceUnit=\"mi\" startDate=\"2026-05-03 17:00:00 +0200\" endDate=\"2026-05-03 17:30:00 +0200\"/>\n";

        var view = await ReadFile(kit, owner, Zip(Xml(body)));
        Assert.Equal(ImportStates.Ready, view.State);
        Assert.Equal([("bp", 1, 0), ("pulse", 1, 0), ("water", 1, 0), ("weight", 1, 0), ("workout", 2, 0)], view.Kinds.Select(k => (k.Kind, k.New, k.AlreadyThere)));
        Assert.Equal(["Made-up scale"], view.Kinds.Single(k => k.Kind == "weight").Sources);
        Assert.Equal((D(5, 2), D(5, 3)), (view.From, view.To));
        await Run(kit, owner, Svc<TakeImport>(kit), new TakeRequest(view.Id));

        Assert.Equal([(D(5, 2), 80.0m, (decimal?)null)], await Values(kit, owner, "weight"));
        Assert.Equal([(D(5, 2), 58m, (decimal?)null)], await Values(kit, owner, "pulse"));
        Assert.Equal([(D(5, 2), 121m, (decimal?)79m)], await Values(kit, owner, "bp"));
        Assert.Equal([(D(5, 2), 1.0m, (decimal?)null)], await Values(kit, owner, "water"));
        var training = await Run(kit, owner, Svc<ListWorkouts>(kit), new WorkoutQuery("2026-05-01", "2026-05-31"));
        Assert.Equal([("other", 30, 1609), ("bike", 42, 12500)], training.Items.Select(w => (w.Type, w.Minutes, w.Distance!.Value)));
        Assert.Equal("apple", (await Entries(kit, owner, "weight"))[0].Source);

        var again = await ReadFile(kit, owner, Zip(Xml(body)));
        Assert.All(again.Kinds, k => Assert.Equal(0, k.New));
        Assert.Empty(await Run(kit, owner, Svc<TakeImport>(kit), new TakeRequest(again.Id)));
        Assert.Single(await Entries(kit, owner, "weight"));
    }

    [Fact]
    public async Task The_preview_shows_lines_examples_and_the_weight_course_and_only_the_chosen_kinds_are_taken()
    {
        await using var kit = await Start();
        var owner = await AddAsync(kit, "Owner");
        await Run(kit, owner, Svc<AddEntry>(kit), new EntryInput("weight", "70", Date: "2026-01-01", Time: "07:00"));
        var body = new StringBuilder();
        for (var i = 0; i < 100; i++)
        {
            var at = new DateTime(2026, 1, 1).AddDays(i).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + " 07:00:00 +0100";
            body.Append(Rec("BodyMass", at, i == 0 ? "70" : "71", "kg", "Made-up scale")).Append(Rec("RestingHeartRate", at, "60", "count/min"));
        }
        var view = await ReadFile(kit, owner, Zip(Xml(body.ToString())));

        var weight = view.Kinds.Single(k => k.Kind == "weight");
        Assert.Equal((99, 1), (weight.New, weight.AlreadyThere));
        Assert.InRange(weight.Line.Count, 2, 30);
        Assert.InRange(view.Weight.Count, 2, 120);
        Assert.Equal((70m, false), (view.Weight[0].Value, view.Weight[0].FromFile));
        Assert.All(view.Weight.Skip(1), p => Assert.True(p.FromFile));
        Assert.Equal(10, view.Examples.Count);
        Assert.Equal(["pulse", "weight"], view.Examples.Select(e => e.Kind).Distinct().Order());
        Assert.Equal(["Made-up iPhone", "Made-up scale"], view.Devices);
        Assert.Equal((new DateOnly(2026, 1, 1), new DateOnly(2026, 4, 10)), (view.From, view.To));

        Assert.Equal("invalid", (await RunAsync(kit, owner, Svc<TakeImport>(kit), new TakeRequest(view.Id, ["mood", "steps", "nothing"]))).Error!.Code);
        var counts = await Run(kit, owner, Svc<TakeImport>(kit), new TakeRequest(view.Id, ["pulse"]));
        Assert.Equal([("pulse", 100)], counts.Select(c => (c.Key, c.Value)));
        Assert.Single(await Entries(kit, owner, "weight"));
    }

    [Fact]
    public async Task The_identity_holds_no_value_and_of_two_records_of_one_moment_the_later_wins()
    {
        await using var kit = await Start();
        var owner = await AddAsync(kit, "Owner");
        const string at = "2026-05-02 07:00:00 +0200";
        await Take(kit, owner, Rec("BodyMass", at, "80", "kg") + Rec("BodyMass", at, "81", "kg"));
        Assert.Equal(81m, Assert.Single(await Entries(kit, owner, "weight")).Value);
        // the same source, start and end with another number is the same record
        Assert.Empty((await Take(kit, owner, Rec("BodyMass", at, "82", "kg"))).Counts);
        var keys = await Svc<NpgsqlDataSource>(kit).QueryAsync("select external_key from entries where user_id = $1", static r => r.GetString(0), Ct, owner.Id);
        Assert.Matches("^[0-9a-f]{64}$", Assert.Single(keys));
    }

    [Fact]
    public async Task Overlapping_devices_count_once_and_the_day_of_the_export_waits()
    {
        await using var kit = await Start();
        var owner = await AddAsync(kit, "Owner");
        var body = Rec("StepCount", "2026-05-02 10:00:00 +0200", "1000", "count", Watch, "2026-05-02 10:10:00 +0200")
            + Rec("StepCount", "2026-05-02 10:00:00 +0200", "900", "count", Phone, "2026-05-02 10:10:00 +0200")
            // half of it under the watch, half of it the phone's alone
            + Rec("StepCount", "2026-05-02 10:05:00 +0200", "400", "count", Phone, "2026-05-02 10:15:00 +0200")
            + Rec("StepCount", "2026-05-02 10:12:00 +0200", "300", "count", "Made-up app", "2026-05-02 10:14:00 +0200")
            + Rec("StepCount", "2026-05-02 18:00:00 +0200", "50", "count", "Made-up app", "2026-05-02 18:01:00 +0200")
            + Rec("StepCount", "2026-06-01 09:00:00 +0200", "7000", "count", Watch, "2026-06-01 09:30:00 +0200");
        await Take(kit, owner, body);
        Assert.Equal([(D(5, 2), 1250m, (decimal?)null)], await Values(kit, owner, "steps"));
    }

    [Fact]
    public async Task A_night_is_one_value_on_the_day_of_waking_without_time_in_bed()
    {
        await using var kit = await Start();
        var owner = await AddAsync(kit, "Owner");
        var body = Asleep("2026-05-01 22:00:00 +0200", "2026-05-02 07:30:00 +0200", "InBed", Phone)
            + Asleep("2026-05-01 23:00:00 +0200", "2026-05-02 01:00:00 +0200")
            + Asleep("2026-05-02 01:00:00 +0200", "2026-05-02 02:00:00 +0200", "Awake")
            + Asleep("2026-05-02 02:00:00 +0200", "2026-05-02 06:30:00 +0200", "AsleepREM")
            + Asleep("2026-05-01 23:30:00 +0200", "2026-05-02 05:00:00 +0200", "AsleepUnspecified", Phone)
            // the night the clocks spring forward: 23:00 to 07:00 are seven hours
            + Asleep("2026-03-28 23:00:00 +0100", "2026-03-29 07:00:00 +0200")
            // a short moment before midnight in Berlin is a day of its own, though the file writes it in another zone
            + Rec("BodyMass", "2026-05-09 22:30:00 +0000", "70", "kg");
        await Take(kit, owner, body);
        Assert.Equal([(D(3, 29), 7m, (decimal?)null), (D(5, 2), 6.5m, (decimal?)null)], await Values(kit, owner, "sleep"));
        Assert.Equal(D(5, 10), Assert.Single(await Entries(kit, owner, "weight")).Day);
    }

    [Fact]
    public async Task Hand_beats_the_file_for_a_day_in_every_read()
    {
        await using var kit = await Start();
        var owner = await AddAsync(kit, "Owner");
        var clock = new Fixed(new DateTimeOffset(2026, 5, 3, 12, 0, 0, TimeSpan.Zero));
        await Take(kit, owner, Rec("StepCount", "2026-05-02 10:00:00 +0200", "4000", "count") + Rec("StepCount", "2026-05-03 10:00:00 +0200", "5000", "count"));
        await Run(kit, owner, Svc<AddEntry>(kit), new EntryInput("steps", "300", Date: "2026-05-03", Time: "09:00"));
        await Run(kit, owner, Svc<AddEntry>(kit), new EntryInput("steps", "200", Date: "2026-05-03", Time: "11:00"));
        await Run(kit, owner, Svc<SetGoal>(kit), new GoalInput("steps", "at_least", "1000"));

        Assert.Equal([(D(5, 2), 4000m, (decimal?)null), (D(5, 3), 200m, null), (D(5, 3), 300m, null)], await Values(kit, owner, "steps"));
        var today = (await Run(kit, owner, new ReadToday(Svc<Zones>(kit), Svc<Health.Sealing.RowSeal>(kit), clock), default(None))).Values.Single(v => v.Kind.Key == "steps");
        Assert.Equal([4000d, 300d, 200d], today.Recent);
        var trend = await Run(kit, owner, new ReadTrend(Svc<Zones>(kit), Svc<Health.Sealing.RowSeal>(kit), clock), new TrendQuery("steps", "7d"));
        Assert.Equal((500m, 4000m), (trend.Today, trend.Highest));
        Assert.Equal(500m, Assert.Single(await Run(kit, owner, new ListGoals(Svc<Zones>(kit), Svc<Health.Sealing.RowSeal>(kit), clock), default(None))).Today);
    }

    private sealed class Fixed(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    [Fact]
    public async Task A_deleted_value_does_not_come_back_and_a_changed_one_is_not_overwritten()
    {
        await using var kit = await Start();
        var owner = await AddAsync(kit, "Owner");
        var body = Body + Rec("RestingHeartRate", "2026-05-02 08:00:00 +0200", "57", "count/min");
        await Take(kit, owner, body);
        var weight = Assert.Single(await Entries(kit, owner, "weight"));
        var pulse = Assert.Single(await Entries(kit, owner, "pulse"));
        await Run(kit, owner, Svc<DeleteEntry>(kit), weight.Id);
        await Run(kit, owner, Svc<UpdateEntry>(kit), new EntryChange(pulse.Id, Value: "60"));

        Assert.Empty((await Take(kit, owner, body)).Counts);
        // and also not after the bin has removed it for good
        Assert.Equal(1, await Bin.PurgeAsync(Svc<NpgsqlDataSource>(kit), "entries", DateTimeOffset.UtcNow.AddDays(31), Ct));
        Assert.Empty((await Take(kit, owner, body)).Counts);
        Assert.Empty(await Entries(kit, owner, "weight"));
        Assert.Equal(60m, Assert.Single(await Entries(kit, owner, "pulse")).Value);

        // removing the account takes everything with it, a fetched value in the bin included
        await Run(kit, owner, Svc<DeleteEntry>(kit), pulse.Id);
        await Svc<NpgsqlDataSource>(kit).ExecAsync("delete from users where id = $1", Ct, owner.Id);
    }

    [Fact]
    public async Task Undo_moves_exactly_what_the_import_brought_and_a_later_import_brings_it_again()
    {
        await using var kit = await Start();
        var owner = await AddAsync(kit, "Owner");
        const string run = " <Workout workoutActivityType=\"HKWorkoutActivityTypeRunning\" duration=\"30\" durationUnit=\"min\" startDate=\"2026-05-02 17:00:00 +0200\" endDate=\"2026-05-02 17:30:00 +0200\"/>\n";
        await Run(kit, owner, Svc<AddEntry>(kit), new EntryInput("weight", "70", Date: "2026-05-01", Time: "07:00"));
        var first = await Take(kit, owner, Body);
        var second = await Take(kit, owner, Body + Rec("BodyMass", "2026-05-04 07:00:00 +0200", "81", "kg") + Rec("BodyMass", "2026-05-05 07:00:00 +0200", "82", "kg") + run);
        var changed = (await Entries(kit, owner, "weight")).Single(e => e.Value == 82m);
        await Run(kit, owner, Svc<UpdateEntry>(kit), new EntryChange(changed.Id, Note: "kept"));

        Assert.Equal(2, await Run(kit, owner, Svc<UndoImport>(kit), second.Id));
        Assert.Equal([70m, 80m, 82m], (await Entries(kit, owner, "weight")).Select(e => e.Value).Order());
        Assert.Empty((await Run(kit, owner, Svc<ListWorkouts>(kit), new WorkoutQuery("2026-05-01", "2026-05-31"))).Items);
        Assert.Equal(ImportStates.Undone, (await Run(kit, owner, Svc<ReadImport>(kit), new ImportQuery(second.Id))).State);
        Assert.Equal("not_found", (await RunAsync(kit, owner, Svc<UndoImport>(kit), second.Id)).Error!.Code);
        // too late after 30 days
        var late = new UndoImport(new Fixed(DateTimeOffset.UtcNow.AddDays(31)));
        Assert.Equal("not_found", (await RunAsync(kit, owner, late, first.Id)).Error!.Code);

        var third = await Take(kit, owner, Body + Rec("BodyMass", "2026-05-04 07:00:00 +0200", "81", "kg") + run);
        Assert.Equal([("weight", 1), ("workout", 1)], third.Counts.Select(c => (c.Key, c.Value)));
        Assert.Equal([70m, 80m, 81m, 82m], (await Entries(kit, owner, "weight")).Select(e => e.Value).Order());
    }

    [Theory]
    [InlineData("member")]
    [InlineData("admin")]
    public async Task Another_person_an_administrator_too_sees_nothing_of_an_import(string role)
    {
        await using var kit = await Start();
        var owner = await AddAsync(kit, "Owner");
        var other = await AddAsync(kit, "Other", role);
        var view = await ReadFile(kit, owner, Zip(Xml(Body)));

        foreach (var error in new[]
        {
            (await RunAsync(kit, other, Svc<ReadImport>(kit), new ImportQuery(view.Id))).Error,
            (await RunAsync(kit, other, Svc<ReadImport>(kit), new ImportQuery())).Error,
            (await RunAsync(kit, other, Svc<TakeImport>(kit), new TakeRequest(view.Id))).Error,
            (await RunAsync(kit, other, Svc<CancelImport>(kit), view.Id)).Error,
            (await RunAsync(kit, other, Svc<UndoImport>(kit), view.Id)).Error,
        })
            Assert.Equal(ErrorKind.NotFound, error!.Kind);
        var told = await CallAsync(kit, other, "read_import", new { id = view.Id });
        Assert.True(told.IsError);
        Assert.DoesNotContain("Made-up scale", told.Body!.ToJsonString());

        await Run(kit, owner, Svc<TakeImport>(kit), new TakeRequest(view.Id));
        Assert.Equal(ErrorKind.NotFound, (await RunAsync(kit, other, Svc<UndoImport>(kit), view.Id)).Error!.Kind);
        Assert.Empty(await Entries(kit, other, "weight"));
        Assert.Single(await Entries(kit, owner, "weight"));
        Assert.False((await CallAsync(kit, owner, "read_import")).IsError);
    }

    [Fact]
    public async Task One_run_per_person_cancel_and_a_restart_leave_no_file()
    {
        await using var kit = await Start();
        var owner = await AddAsync(kit, "Owner");
        var files = Svc<ImportFiles>(kit);
        var first = await Start(kit, owner, Zip(Xml(Body)));
        var second = await Upload(kit, owner, new MemoryStream([1]));
        Assert.Equal("import.running", (await RunAsync(kit, owner, Svc<StartImport>(kit), new ImportUpload(second))).Error!.Code);
        await Run(kit, owner, Svc<CancelImport>(kit), first);
        Assert.Empty(Directory.GetFiles(files.Folder));

        var third = await Start(kit, owner, Zip(Xml(Body)));
        await Svc<ImportRound>(kit).RecoverAsync(Ct);
        Assert.Empty(Directory.GetFiles(files.Folder));
        var view = await Run(kit, owner, Svc<ReadImport>(kit), new ImportQuery(third));
        Assert.Equal((ImportStates.Failed, ImportRefused.Restart), (view.State, view.Error));
    }

    [Fact]
    public async Task An_upload_is_the_persons_own_and_leaves_nothing_when_it_is_too_large_or_breaks_off()
    {
        await using var kit = await Start();
        var owner = await AddAsync(kit, "Owner");
        var other = await AddAsync(kit, "Other", "admin");
        var files = Svc<ImportFiles>(kit);

        var small = new ImportUploads(files, new ImportLimits(MaxUpload: 10));
        Assert.Equal(ImportRefused.TooLarge, (await small.ReceiveAsync(owner.Id, new MemoryStream(new byte[100]), Ct)).Error!.Code);
        await Assert.ThrowsAsync<IOException>(() => Svc<ImportUploads>(kit).ReceiveAsync(owner.Id, new Broken(), Ct));
        Assert.Empty(Directory.GetFiles(files.Folder));

        var upload = await Upload(kit, owner, new MemoryStream(Zip(Xml(Body))));
        Assert.Equal(ErrorKind.NotFound, (await RunAsync(kit, other, Svc<StartImport>(kit), new ImportUpload(upload))).Error!.Kind);
        await Run(kit, owner, Svc<StartImport>(kit), new ImportUpload(upload));
        Assert.Equal(ErrorKind.NotFound, (await RunAsync(kit, owner, Svc<StartImport>(kit), new ImportUpload(upload))).Error!.Kind);
    }

    // a connection that breaks off after some bytes
    private sealed class Broken : MemoryStream
    {
        private bool _sent;

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            if (_sent) throw new IOException("made up");
            _sent = true;
            return ValueTask.FromResult(10);
        }
    }

    [Fact]
    public async Task A_round_sweeps_what_belongs_to_no_waiting_run_but_not_a_fresh_upload()
    {
        await using var kit = await Start();
        var owner = await AddAsync(kit, "Owner");
        var gone = await AddAsync(kit, "Gone");
        var files = Svc<ImportFiles>(kit);
        var waiting = await Start(kit, gone, Zip(Xml(Body)));
        await Svc<NpgsqlDataSource>(kit).ExecAsync("delete from users where id = $1", Ct, gone.Id);
        var unclaimed = files.UploadPath(owner.Id, await Upload(kit, owner, new MemoryStream([1])));
        var writing = files.UploadPath(owner.Id, Guid.NewGuid()) + ".part";
        var fresh = files.PathOf(Guid.NewGuid());
        await File.WriteAllBytesAsync(writing, [1], Ct);
        await File.WriteAllBytesAsync(fresh, [1], Ct);
        File.SetLastWriteTimeUtc(files.PathOf(waiting), DateTime.UtcNow.AddMinutes(-10));

        await Svc<ImportRound>(kit).RunAsync(Ct);
        // the removed account's file is gone; what was just written may still be claimed
        Assert.Equal(new[] { fresh, unclaimed, writing }.Order(), Directory.GetFiles(files.Folder).Order());

        foreach (var path in new[] { unclaimed, writing, fresh }) File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(-59));
        await Svc<ImportRound>(kit).RunAsync(Ct);
        Assert.Equal(new[] { unclaimed, writing }.Order(), Directory.GetFiles(files.Folder).Order());
        foreach (var path in new[] { unclaimed, writing }) File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(-61));
        await Svc<ImportRound>(kit).RunAsync(Ct);
        Assert.Empty(Directory.GetFiles(files.Folder));
    }

    [Fact]
    public async Task A_read_file_nobody_takes_is_dropped_after_a_day()
    {
        await using var kit = await Start();
        var owner = await AddAsync(kit, "Owner");
        var view = await ReadFile(kit, owner, Zip(Xml(Body)));
        var db = Svc<NpgsqlDataSource>(kit);

        await Round(kit, new ImportLimits(), new Fixed(DateTimeOffset.UtcNow.AddHours(23))).RunAsync(Ct);
        Assert.Equal(ImportStates.Ready, (await Run(kit, owner, Svc<ReadImport>(kit), new ImportQuery(view.Id))).State);
        await Round(kit, new ImportLimits(), new Fixed(DateTimeOffset.UtcNow.AddHours(25))).RunAsync(Ct);
        Assert.Equal(ImportStates.Cancelled, (await Run(kit, owner, Svc<ReadImport>(kit), new ImportQuery(view.Id))).State);
        Assert.Equal([0L], await db.QueryAsync("select count(*) from import_items", static r => r.GetInt64(0), Ct));
        Assert.Equal(ErrorKind.NotFound, (await RunAsync(kit, owner, Svc<TakeImport>(kit), new TakeRequest(view.Id))).Error!.Kind);
    }

    private static ImportRound Round(AppKit kit, ImportLimits limits, TimeProvider? clock = null, NpgsqlDataSource? db = null, ILogger<ImportRound>? log = null) =>
        new(db ?? Svc<NpgsqlDataSource>(kit), Svc<ImportFiles>(kit), limits, Svc<Health.Sealing.RowSeal>(kit), clock ?? TimeProvider.System, log ?? NullLogger<ImportRound>.Instance);

    private static async Task<(string State, string? Error)> ReadWith(AppKit kit, Person person, ImportRound round, byte[] file)
    {
        var id = await Start(kit, person, file);
        await round.RunAsync(Ct);
        var view = await Run(kit, person, Svc<ReadImport>(kit), new ImportQuery(id));
        return (view.State, view.Error);
    }

    [Fact]
    public async Task More_items_than_a_person_has_are_refused()
    {
        await using var kit = await Start();
        var owner = await AddAsync(kit, "Owner");
        var body = string.Concat(Enumerable.Range(1, 4).Select(i => Rec("BodyMass", $"2026-05-0{i} 07:00:00 +0200", "80", "kg")));
        Assert.Equal((ImportStates.Failed, ImportRefused.TooLarge), await ReadWith(kit, owner, Round(kit, new ImportLimits(MaxItems: 3)), Zip(Xml(body))));
        Assert.Equal((ImportStates.Ready, (string?)null), await ReadWith(kit, owner, Round(kit, new ImportLimits(MaxItems: 4)), Zip(Xml(body))));
    }

    [Fact]
    public async Task A_run_ends_after_its_time()
    {
        await using var kit = await Start();
        var owner = await AddAsync(kit, "Owner");
        var round = Round(kit, new ImportLimits { MaxRun = TimeSpan.Zero });
        Assert.Equal((ImportStates.Failed, ImportRefused.Timeout), await ReadWith(kit, owner, round, Zip(Xml(Body))));
        Assert.Empty(Directory.GetFiles(Svc<ImportFiles>(kit).Folder));
    }

    private static async Task<Guid> StartBig(AppKit kit, Person person, int days)
    {
        var path = Path.Combine(kit.DataFolder, Guid.NewGuid().ToString("N") + ".zip");
        BigExport.Write(path, days);
        await using var file = File.OpenRead(path);
        return await Run(kit, person, Svc<StartImport>(kit), new ImportUpload(await Upload(kit, person, file)));
    }

    private sealed class Lines : ILogger<ImportRound>
    {
        public List<string> All { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel level) => true;
        public void Log<TState>(LogLevel level, EventId id, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            lock (All) All.Add(formatter(state, exception));
        }
    }

    [Fact]
    public async Task Cancelling_and_a_stop_of_the_server_are_seen_while_the_file_is_read()
    {
        await using var kit = await Start();
        var owner = await AddAsync(kit, "Owner");
        var log = new Lines();
        var round = Round(kit, new ImportLimits { Watch = TimeSpan.FromMilliseconds(100) }, log: log);

        var id = await StartBig(kit, owner, 900);
        var running = Task.Run(() => round.RunAsync(Ct), Ct);
        await Task.Delay(500, Ct);
        await Run(kit, owner, Svc<CancelImport>(kit), id);
        await running;
        // said only when the run was broken off, not when it came to its end
        Assert.Equal(["An import was stopped: its run is no longer open."], log.All);

        var second = await StartBig(kit, owner, 900);
        using var stop = new CancellationTokenSource();
        var stopped = Task.Run(() => round.RunAsync(stop.Token), Ct);
        await Task.Delay(500, Ct);
        Assert.False(stopped.IsCompleted);
        await stop.CancelAsync();
        var clock = Stopwatch.StartNew();
        await Assert.ThrowsAnyAsync<Exception>(() => stopped);
        Assert.InRange(clock.Elapsed.TotalSeconds, 0, 3);
        Assert.Equal(ImportStates.Reading, (await Run(kit, owner, Svc<ReadImport>(kit), new ImportQuery(second))).State);
    }

    [Fact]
    public async Task The_worker_sets_its_own_limits_over_those_of_the_database_role()
    {
        await using var kit = await Start();
        var owner = await AddAsync(kit, "Owner");
        // every session of this source ends a statement and an idle transaction after a second, as a role's limits would
        var connection = new NpgsqlConnectionStringBuilder(kit.App.Configuration["BASE_DB"]) { Options = "-c statement_timeout=1000 -c idle_in_transaction_session_timeout=1000" };
        await using var limited = NpgsqlDataSource.Create(connection.ConnectionString);
        var refused = await Assert.ThrowsAsync<PostgresException>(() => limited.ExecAsync("select pg_sleep(2)", Ct));
        Assert.Equal("57014", refused.SqlState);

        var id = await StartBig(kit, owner, 900);
        var clock = Stopwatch.StartNew();
        await Round(kit, new ImportLimits(), db: limited).RunAsync(Ct);
        // the copy of the file is one statement and took longer than the limit
        Assert.True(clock.Elapsed > TimeSpan.FromSeconds(2), $"read in {clock.Elapsed}");
        var view = await Run(kit, owner, Svc<ReadImport>(kit), new ImportQuery(id));
        Assert.Equal((ImportStates.Ready, (string?)null), (view.State, view.Error));
    }

    [Fact]
    public async Task Only_five_files_of_the_zip_are_looked_at_and_each_only_at_its_start()
    {
        await using var kit = await Start();
        var owner = await AddAsync(kit, "Owner");
        var round = Svc<ImportRound>(kit);
        byte[] After(int others) => Archive([.. Enumerable.Range(0, others).Select(i => ($"a/{i}.xml", "<Other/>")), ("a/export.xml", Xml(Body))]);

        Assert.Equal((ImportStates.Ready, (string?)null), await ReadWith(kit, owner, round, After(4)));
        await Svc<NpgsqlDataSource>(kit).ExecAsync("delete from imports", Ct);
        Assert.Equal((ImportStates.Failed, ImportRefused.NotHealth), await ReadWith(kit, owner, round, After(5)));
        // the root behind more than 1 MiB of small comments
        var late = "<?xml version=\"1.0\"?>\n" + string.Concat(Enumerable.Range(0, 100_000).Select(i => $"<!--{i:x8}-->\n")) + "<HealthData locale=\"de_DE\"></HealthData>";
        Assert.Equal((ImportStates.Failed, ImportRefused.NotHealth), await ReadWith(kit, owner, round, Zip(late)));
    }

    private static byte[] Archive(IReadOnlyList<(string Name, string Text)> entries)
    {
        var bytes = new MemoryStream();
        using (var zip = new ZipArchive(bytes, ZipArchiveMode.Create, leaveOpen: true))
            foreach (var (name, text) in entries)
            {
                using var writer = new StreamWriter(zip.CreateEntry(name).Open(), new UTF8Encoding(false));
                writer.Write(text);
            }
        return bytes.ToArray();
    }

    [Theory]
    [InlineData("disk number is the ZIP64 marker")]
    [InlineData("disk of the list is the ZIP64 marker")]
    [InlineData("another count on this disk")]
    [InlineData("count too high")]
    [InlineData("list too short")]
    [InlineData("list elsewhere")]
    [InlineData("comment that is not there")]
    [InlineData("bytes behind the end")]
    [InlineData("two entries, one data")]
    public async Task A_zip_whose_end_record_or_list_does_not_hold_is_refused(string what)
    {
        await using var kit = await Start();
        var owner = await AddAsync(kit, "Owner");
        var zip = Archive([("a/other.xml", "<Other/>"), ("a/export.xml", Xml(Body))]);
        var end = zip.Length - 22;
        var list = BinaryPrimitives.ReadInt32LittleEndian(zip.AsSpan(end + 16));
        void Set16(int at, int value) => BinaryPrimitives.WriteUInt16LittleEndian(zip.AsSpan(at), (ushort)value);
        void Set32(int at, int value) => BinaryPrimitives.WriteInt32LittleEndian(zip.AsSpan(at), value);
        switch (what)
        {
            case "disk number is the ZIP64 marker": Set16(end + 4, 0xFFFF); break;
            case "disk of the list is the ZIP64 marker": Set16(end + 6, 0xFFFF); break;
            case "another count on this disk": Set16(end + 8, 1); break;
            case "count too high": Set16(end + 8, 3); Set16(end + 10, 3); break;
            case "list too short": Set32(end + 12, end - list - 1); break;
            case "list elsewhere": Set32(end + 16, list - 1); break;
            case "comment that is not there": Set16(end + 20, 5); break;
            case "bytes behind the end": zip = [.. zip, 0]; break;
            case "two entries, one data":
                var second = list + 46 + BinaryPrimitives.ReadUInt16LittleEndian(zip.AsSpan(list + 28)) + BinaryPrimitives.ReadUInt16LittleEndian(zip.AsSpan(list + 30));
                Set32(second + 42, BinaryPrimitives.ReadInt32LittleEndian(zip.AsSpan(list + 42)));
                break;
        }
        Assert.Equal((ImportStates.Failed, ImportRefused.Zip), await ReadWith(kit, owner, Svc<ImportRound>(kit), zip));
    }

    [Theory]
    [InlineData("CDATA")]
    [InlineData("long comment full of <")]
    [InlineData("long instruction full of <")]
    public async Task CDATA_and_endless_comments_are_refused_as_broken(string what)
    {
        await using var kit = await Start();
        var owner = await AddAsync(kit, "Owner");
        // nothing that repeats, so the ratio is not what refuses it
        var many = string.Concat(Enumerable.Range(0, 200_000).Select(i => "<" + i.ToString("x8", CultureInfo.InvariantCulture)));
        var file = what switch
        {
            "CDATA" => Zip(Xml(Body + "<![CDATA[x]]>")),
            "long comment full of <" => Zip(Xml(Body + "<!--" + many + "-->")),
            _ => Zip(Xml(Body + "<?made-up " + many + "?>")),
        };
        Assert.Equal((ImportStates.Failed, ImportRefused.Broken), await ReadWith(kit, owner, Svc<ImportRound>(kit), file));
    }

    [Fact]
    public async Task Another_encoding_than_UTF_8_is_not_read()
    {
        await using var kit = await Start();
        var owner = await AddAsync(kit, "Owner");
        var bytes = new MemoryStream();
        using (var zip = new ZipArchive(bytes, ZipArchiveMode.Create, leaveOpen: true))
        {
            using var writer = new StreamWriter(zip.CreateEntry("export.xml").Open(), Encoding.Unicode);
            writer.Write(Xml(Body).Replace("UTF-8", "UTF-16"));
        }
        // the look for the root does not read it either
        Assert.Equal((ImportStates.Failed, ImportRefused.NotHealth), await ReadWith(kit, owner, Svc<ImportRound>(kit), bytes.ToArray()));
    }

    [Fact]
    public async Task Short_comments_and_instructions_are_read_over()
    {
        await using var kit = await Start();
        var owner = await AddAsync(kit, "Owner");
        var view = await ReadFile(kit, owner, Zip(Xml("<!-- <![CDATA[ a - b -> < ? --><?made-up a ? <![ < ??>" + Body)));
        Assert.Equal((ImportStates.Ready, 1), (view.State, view.Kinds.Single().New));
    }

    public static TheoryData<string, string> Refused => new() { { "not a zip", ImportRefused.Zip }, { "no health file", ImportRefused.NotHealth }, { "cut XML", ImportRefused.Broken }, { "DTD without end", ImportRefused.NotHealth }, { "bomb", ImportRefused.Ratio }, { "endless token", ImportRefused.Broken } };

    [Theory]
    [MemberData(nameof(Refused))]
    public async Task A_wrong_or_broken_file_is_refused_with_a_code_and_brings_nothing(string what, string code)
    {
        await using var kit = await Start();
        var owner = await AddAsync(kit, "Owner");
        var file = what switch
        {
            "not a zip" => Encoding.UTF8.GetBytes(Xml(Body)),
            "no health file" => Zip("<?xml version=\"1.0\"?><Other/>"),
            "cut XML" => Zip(Xml(Body)[..^20]),
            "DTD without end" => Zip("<?xml version=\"1.0\"?>\n<!DOCTYPE HealthData [\n<!ATTLIST x\n<HealthData></HealthData>"),
            "bomb" => Zip(Xml(Body + new string(' ', 40 * 1024 * 1024).Replace("    ", "<a/>"))),
            _ => Zip(Xml(" <Record type=\"" + string.Concat(Enumerable.Range(0, 300_000).Select(i => i.ToString("x8", CultureInfo.InvariantCulture))) + "\"/>")),
        };
        var view = await ReadFile(kit, owner, file);
        Assert.Equal((ImportStates.Failed, code), (view.State, view.Error));
        Assert.Empty(view.Kinds);
        Assert.Empty(await Entries(kit, owner, "weight"));
        Assert.Empty(Directory.GetFiles(Svc<ImportFiles>(kit).Folder));
    }

    [Theory]
    [InlineData("<!DOCTYPE HealthData [\n<!ELEMENT HealthData ANY>\n<!ATTLIST Record type CDATA #REQUIRED\n startDate CDATA #REQUIRED\n<!ELEMENT broken\n]>")]
    [InlineData("<!DOCTYPE HealthData>")]
    public async Task A_broken_or_bare_DTD_is_skipped(string dtd)
    {
        await using var kit = await Start();
        var owner = await AddAsync(kit, "Owner");
        var view = await ReadFile(kit, owner, Zip(Xml(Body, dtd)));
        Assert.Equal((ImportStates.Ready, 1), (view.State, view.Kinds.Single().New));
    }

    /// <summary>
    /// A file is read as a stream. In the normal run it is two months (<see cref="BigExport"/>). HEALTH_BIG_IMPORT=1 makes it six years, about a million records and 400 MB: run that alone with DOTNET_GCHeapHardLimit=0xC000000, the ceiling of the image, so a reader that
    /// kept the file would end with OutOfMemoryException.
    /// </summary>
    [Fact]
    public async Task A_large_file_is_read_without_holding_it_in_memory()
    {
        var big = Environment.GetEnvironmentVariable("HEALTH_BIG_IMPORT") == "1";
        await using var kit = await Start();
        var owner = await AddAsync(kit, "Owner");
        var path = Path.Combine(kit.DataFolder, "made-up.zip");
        var made = BigExport.Write(path, big ? 2190 : 60);
        await using var file = File.OpenRead(path);
        var id = await Run(kit, owner, Svc<StartImport>(kit), new ImportUpload(await Upload(kit, owner, file)));
        // the memory of the whole test process, watched while each step runs
        long heap = 0, resident = 0;
        using var process = Process.GetCurrentProcess();
        async Task<double> Watched(Func<Task> step)
        {
            var clock = Stopwatch.StartNew();
            var running = Task.Run(step, Ct);
            do
            {
                heap = Math.Max(heap, GC.GetTotalMemory(false));
                process.Refresh();
                resident = Math.Max(resident, process.WorkingSet64);
                await Task.WhenAny(running, Task.Delay(20, Ct));
            }
            while (!running.IsCompleted);
            await running;
            return clock.Elapsed.TotalSeconds;
        }

        ImportView view = null!;
        IReadOnlyDictionary<string, int> counts = null!;
        var readSeconds = await Watched(() => Svc<ImportRound>(kit).RunAsync(Ct));
        var previewSeconds = await Watched(async () => view = await Run(kit, owner, Svc<ReadImport>(kit), new ImportQuery(id)));
        Assert.Equal((ImportStates.Ready, (string?)null), (view.State, view.Error));
        Assert.Equal(["bp", "pulse", "sleep", "steps", "water", "weight", "workout"], view.Kinds.Select(k => k.Kind));
        var takeSeconds = await Watched(async () => counts = await Run(kit, owner, Svc<TakeImport>(kit), new TakeRequest(id)));
        Assert.Equal(view.Kinds.Sum(k => k.New), counts.Values.Sum());
        TestContext.Current.TestOutputHelper?.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"records {made.Records}, XML {made.Bytes / 1048576} MB, ZIP {new FileInfo(path).Length / 1048576} MB; read {readSeconds:0.0} s, preview {previewSeconds:0.0} s, take {takeSeconds:0.0} s; managed heap at most {heap / 1048576} MB, working set of the test process at most {resident / 1048576} MB; rows {string.Join(", ", counts.Select(c => c.Key + " " + c.Value))}"));
    }
}
