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

    private static async Task<ImportView> ReadFile(AppKit kit, Person person, byte[] file)
    {
        var id = await Run(kit, person, Svc<StartImport>(kit), new ImportUpload(new MemoryStream(file)));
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
        var today = (await Run(kit, owner, new ReadToday(Svc<Zones>(kit), clock), default(None))).Values.Single(v => v.Kind.Key == "steps");
        Assert.Equal([4000d, 300d, 200d], today.Recent);
        var trend = await Run(kit, owner, new ReadTrend(Svc<Zones>(kit), clock), new TrendQuery("steps", "7d"));
        Assert.Equal((500m, 4000m), (trend.Today, trend.Highest));
        Assert.Equal(500m, Assert.Single(await Run(kit, owner, new ListGoals(Svc<Zones>(kit), clock), default(None))).Today);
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
        var first = await Run(kit, owner, Svc<StartImport>(kit), new ImportUpload(new MemoryStream(Zip(Xml(Body)))));
        Assert.Equal("import.running", (await RunAsync(kit, owner, Svc<StartImport>(kit), new ImportUpload(new MemoryStream([1])))).Error!.Code);
        await Run(kit, owner, Svc<CancelImport>(kit), first);
        Assert.False(File.Exists(files.PathOf(first)));

        var second = await Run(kit, owner, Svc<StartImport>(kit), new ImportUpload(new MemoryStream(Zip(Xml(Body)))));
        await Svc<ImportRound>(kit).RecoverAsync(Ct);
        Assert.False(File.Exists(files.PathOf(second)));
        var view = await Run(kit, owner, Svc<ReadImport>(kit), new ImportQuery(second));
        Assert.Equal((ImportStates.Failed, ImportRefused.Restart), (view.State, view.Error));

        var small = new StartImport(files, new ImportLimits(MaxUpload: 10), Svc<Zones>(kit));
        Assert.Equal(ImportRefused.TooLarge, (await RunAsync(kit, owner, small, new ImportUpload(new MemoryStream(new byte[100])))).Error!.Code);
        Assert.Empty(Directory.GetFiles(files.Folder));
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
        var id = await Run(kit, owner, Svc<StartImport>(kit), new ImportUpload(file));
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
