using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Base.Accounts;
using Base.Core;
using Base.Service;
using Health.Entries;
using Health.Goals;
using Health.Import;
using Health.Medicines;
using Health.Routines;
using Health.Sealing;
using Health.Workouts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;
using static Health.Tests.ToolHarness;

namespace Health.Tests;

/// <summary>
/// Values, notes, medicines and goals are sealed in the database: nothing of them stands plain in any table, a moved or damaged text opens nowhere and counts nowhere, old plain rows are sealed at the start, and a copy of the database is readable
/// only with the data folder that belongs to it. All made up.
/// </summary>
public class SealedTests
{
    private const string Watch = "Sealed Marker Watch", Scale = "Sealed Marker Scale";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // ---- a server of its own, for a second start on the same data, a copy of it and a key file as a real installation has it ----

    private sealed class ClientFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use((ctx, n) => { ctx.Connection.RemoteIpAddress ??= IPAddress.Parse("192.0.2.7"); return n(ctx); });
            next(app);
        };
    }

    private sealed class Server(WebApplication app) : IAsyncDisposable
    {
        public WebApplication App => app;
        public HttpClient Client { get; } = app.GetTestClient();

        /// <param name="key">The key given to the app; null: it keeps its own in the data folder, as a real one does.</param>
        public static async Task<Server> StartAsync(string connection, string dataFolder, string? key = null)
        {
            var app = HealthHost.Build([], b =>
            {
                b.Configuration["BASE_DB"] = connection;
                b.Configuration["BASE_DATA"] = dataFolder;
                if (key is not null) b.Configuration["BASE_SECRET_KEY"] = key;
                b.Configuration["BASE_SETUP_CODE"] = "TEST-CODE-0000";
                b.WebHost.UseTestServer();
                b.Services.AddTransient<IStartupFilter, ClientFilter>();
            });
            await HealthHost.StartAsync(app);
            return new Server(app);
        }

        public T Svc<T>() where T : class => app.Services.GetRequiredService<T>();

        public async Task<string> SessionAsync(string name)
        {
            var user = await Svc<UserStore>().CreateAsync(name, "!no-password-matches-this", "made-up-secret", confirmed: true, [], ["member"], replacePending: false);
            return await Svc<SessionStore>().CreateAsync(user.Id, "192.0.2.7", "test agent");
        }

        public async Task<TOut> RunAsync<TIn, TOut>(string session, Service<TIn, TOut> service, TIn input)
        {
            await using var scope = app.Services.CreateAsyncScope();
            var request = scope.ServiceProvider.GetRequiredService<RequestScope>();
            await request.ResolveCallerAsync(session, Ct);
            var result = await request.Run(service, input, Ct);
            Assert.True(result.Ok, result.Error?.Code);
            return result.Value;
        }

        public async Task<(HttpStatusCode Status, string Html)> GetAsync(string url, string? session = null)
        {
            var request = new HttpRequestMessage(HttpMethod.Get, url);
            if (session is not null) request.Headers.Add("Cookie", Cookies.SessionName(new AppId(HealthHost.AppIdValue), https: false) + "=" + session);
            request.Headers.Add("Accept-Language", "de");
            var response = await Client.SendAsync(request, Ct);
            return (response.StatusCode, WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync(Ct)));
        }

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await app.DisposeAsync();
        }
    }

    /// <summary>The key <see cref="AppKit"/> gives its app.</summary>
    private static readonly string KitKey = Convert.ToBase64String(Enumerable.Repeat((byte)7, 32).ToArray());

    private sealed class Folder : IDisposable
    {
        public string Path { get; } = Directory.CreateTempSubdirectory("health-sealed-").FullName;

        public void Dispose() => Directory.Delete(Path, recursive: true);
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

    // ---- helpers ----

    private static async Task<AppKit> Start(ILoggerProvider? log = null)
    {
        var kit = await AppKit.StartAsync(background: false, log: log);
        Svc<Zones>(kit).Apply("\"Europe/Berlin\"");
        return kit;
    }

    private static async Task<T> Run<TIn, T>(AppKit kit, Person person, Service<TIn, T> service, TIn input)
    {
        var result = await RunAsync(kit, person, service, input);
        Assert.True(result.Ok, result.Error?.Code);
        return result.Value;
    }

    private static Task<int> Sql(NpgsqlDataSource db, string sql, params object?[] args) => Base.Data.Db.ExecAsync(db, sql, Ct, args);

    private static async Task<long> Count(NpgsqlDataSource db, string sql) => await Base.Data.Db.ScalarAsync<long>(db, sql, Ct);

    private static Task<List<string>> Texts(NpgsqlDataSource db, string sql, params object?[] args) => Base.Data.Db.QueryAsync(db, sql, static r => r.GetString(0), Ct, args);

    private static async Task<(HttpStatusCode Status, string Html)> Page(AppKit kit, Person person, string path)
    {
        var request = kit.Get(path, person.Session);
        request.Headers.Add("Accept-Language", "de");
        var response = await kit.Client.SendAsync(request, Ct);
        return (response.StatusCode, WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync(Ct)));
    }

    /// <summary>Every row of every table of the schema, as text.</summary>
    private static async Task<List<(string Table, string Row)>> Dump(NpgsqlDataSource db)
    {
        var all = new List<(string, string)>();
        foreach (var table in await Texts(db, "select table_name::text from information_schema.tables where table_schema = current_schema() and table_type = 'BASE TABLE' order by 1"))
            all.AddRange((await Texts(db, $"select to_jsonb(t)::text from \"{table}\" t order by 1")).Select(row => (table, row)));
        return all;
    }

    private static readonly string[] Words = ["sealed-note-xyzzy", "sealed-medicine-plugh", "sealed-dose-frob", "sealed-mednote-quux", "sealed-second-note", Watch, Scale];

    private static readonly decimal[] Numbers = [137.3m, 213m, 117m, 17771m, 131.9m, 1337m, 77.777m, 77777m, 1777m, 139.7m, 1331m];

    // every leaf of a row as JSON; a text that holds JSON (the copy of the raw staging) is looked into as well
    private static IEnumerable<JsonNode> Leaves(JsonNode? node)
    {
        switch (node)
        {
            case JsonObject o:
                return o.Where(p => p.Key is not ("sealed" or "external_key" or "checksum" or "hash")).SelectMany(p => Leaves(p.Value));
            case JsonArray a:
                return a.SelectMany(Leaves);
            case JsonValue v when v.TryGetValue<string>(out var text) && text.StartsWith('{'):
                return Leaves(JsonNode.Parse(text));
            case null:
                return [];
            default:
                return [node];
        }
    }

    private static List<string> PlainIn(IReadOnlyList<(string Table, string Row)> dump)
    {
        var found = new List<string>();
        foreach (var (table, row) in dump)
        {
            found.AddRange(Words.Where(w => row.Contains(w, StringComparison.Ordinal)).Select(w => table + ": " + w));
            foreach (var leaf in Leaves(JsonNode.Parse(row)))
            {
                var value = leaf.AsValue();
                var number = value.TryGetValue<decimal>(out var n) ? n : value.TryGetValue<string>(out var s) && decimal.TryParse(s, NumberStyles.Number, CultureInfo.InvariantCulture, out var parsed) ? parsed : (decimal?)null;
                if (number is { } x && Numbers.Contains(x)) found.Add(table + ": " + x.ToString(CultureInfo.InvariantCulture));
            }
        }
        return [.. found.Distinct()];
    }

    private static byte[] Zip(string body)
    {
        var bytes = new MemoryStream();
        using (var zip = new ZipArchive(bytes, ZipArchiveMode.Create, leaveOpen: true))
        using (var writer = new StreamWriter(zip.CreateEntry("apple_health_export/export.xml").Open(), new UTF8Encoding(false)))
            writer.Write($"<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<HealthData locale=\"de_DE\">\n <ExportDate value=\"2026-06-01 12:00:00 +0200\"/>\n{body}\n</HealthData>\n");
        return bytes.ToArray();
    }

    private static string Record(string type, string at, string value, string unit, string source) =>
        $" <Record type=\"HKQuantityTypeIdentifier{type}\" sourceName=\"{source}\" unit=\"{unit}\" startDate=\"{at}\" endDate=\"{at}\" value=\"{value}\"/>\n";

    private static async Task<Guid> Read(AppKit kit, Person person, byte[] file)
    {
        var upload = await Svc<ImportUploads>(kit).ReceiveAsync(person.Id, new MemoryStream(file), Ct);
        Assert.True(upload.Ok, upload.Error?.Code);
        var id = await Run(kit, person, Svc<StartImport>(kit), new ImportUpload(upload.Value));
        await Svc<ImportRound>(kit).RunAsync(Ct);
        return id;
    }

    // ---- nothing plain ----

    [Fact]
    public async Task No_value_note_medicine_or_dose_stands_plain_in_any_table_after_every_service_and_an_import()
    {
        await using var kit = await Start();
        var owner = await AddAsync(kit, "Owner");
        var db = Svc<NpgsqlDataSource>(kit);
        // the raw staging of a run is a temporary table of the worker's own transaction: a trigger of that very session copies it at the end of the reading, so the test sees what the database held
        await Sql(db, "create table seen_raw (row_text text)");
        await Sql(db, "create function keep_raw() returns trigger language plpgsql as $$ begin insert into seen_raw select to_jsonb(r)::text from import_raw r; return new; end $$");
        await Sql(db, "create trigger keep_raw after update on imports for each row when (new.state = 'ready') execute function keep_raw()");

        var weight = await Run(kit, owner, Svc<AddEntry>(kit), new EntryInput("weight", "137.3", Date: "2026-05-01", Time: "07:00", Note: "sealed-note-xyzzy"));
        await Run(kit, owner, Svc<AddEntry>(kit), new EntryInput("bp", "213", "117", "2026-05-01", "07:00"));
        await Run(kit, owner, Svc<AddEntry>(kit), new EntryInput("steps", "17771"));
        await Run(kit, owner, Svc<UpdateEntry>(kit), new EntryChange(weight, Note: "sealed-second-note"));
        await Run(kit, owner, Svc<DeleteEntry>(kit), weight);
        await Run(kit, owner, Svc<RestoreEntry>(kit), weight);
        await Run(kit, owner, Svc<SetGoal>(kit), new GoalInput("weight", "at_most", "131.9"));
        await Run(kit, owner, Svc<SetGoal>(kit), new GoalInput("bp", "around", "213", "117"));
        await Run(kit, owner, Svc<SetGoal>(kit), new GoalInput("steps", "at_least", "17771"));
        await Run(kit, owner, Svc<SetWorkoutGoal>(kit), new WorkoutGoalInput("1777"));
        var run = await Run(kit, owner, Svc<AddWorkout>(kit), new WorkoutInput("run", "1337", "77.777", Note: "sealed-note-xyzzy"));
        await Run(kit, owner, Svc<UpdateWorkout>(kit), new WorkoutChange(run, Note: "sealed-second-note"));
        var medicine = await Run(kit, owner, Svc<AddMedication>(kit), new MedicineInput("sealed-medicine-plugh", ["08:00"], "sealed-dose-frob", Note: "sealed-mednote-quux"));
        await Run(kit, owner, Svc<UpdateMedication>(kit), new MedicationChange(medicine, Times: ["09:00"]));
        await Run(kit, owner, Svc<RecordIntake>(kit), new IntakeInput(medicine, "09:00", "taken"));
        await Run(kit, owner, Svc<RecordSlot>(kit), new SlotInput("09:00", false));
        // the scan can see what is open: a routine's name is not sealed
        await Run(kit, owner, Svc<AddRoutine>(kit), new RoutineInput("routine-that-stays-open", [1, 2]));
        Assert.Contains(await Dump(db), r => r.Table == "routines" && r.Row.Contains("routine-that-stays-open", StringComparison.Ordinal));

        const string at = "2026-05-02 08:00:00 +0200";
        var file = Zip(Record("BodyMass", at, "139.7", "kg", Scale) + Record("StepCount", at, "17771", "count", Watch)
            + $" <Workout workoutActivityType=\"HKWorkoutActivityTypeRunning\" duration=\"1331\" durationUnit=\"min\" sourceName=\"{Watch}\" startDate=\"2026-05-02 09:00:00 +0200\" endDate=\"2026-05-02 10:00:00 +0200\"/>\n");
        var import = await Read(kit, owner, file);
        Assert.True(await Count(db, "select count(*) from seen_raw") >= 3, "the raw staging was not seen");
        Assert.Equal(3, await Count(db, "select count(*) from import_items"));
        Assert.Empty(PlainIn(await Dump(db)));
        var view = await Run(kit, owner, Svc<ReadImport>(kit), new ImportQuery(import));
        Assert.Contains(Scale, view.Devices);                                   // and the app reads it all

        await Run(kit, owner, Svc<TakeImport>(kit), new TakeRequest(import));
        Assert.Empty(PlainIn(await Dump(db)));
        await Run(kit, owner, Svc<UndoImport>(kit), import);
        var again = await Read(kit, owner, file);
        await Run(kit, owner, Svc<TakeImport>(kit), new TakeRequest(again));      // the rows come back from the bin
        Assert.Empty(PlainIn(await Dump(db)));

        var entries = (await Run(kit, owner, Svc<ListEntries>(kit), new EntryQuery("weight"))).Items;
        Assert.Equal([137.3m, 139.7m], entries.Select(e => e.Value).Order());
        Assert.Equal(Scale, entries.Single(e => e.Value == 139.7m).SourceName);
        Assert.Contains("sealed-medicine-plugh", (await Page(kit, owner, "/medikamente")).Html);
    }

    // ---- what cannot be opened ----

    private static int Times(string text, string part) => Regex.Matches(text, Regex.Escape(part)).Count;

    private const string NotReadable = "nicht lesbar", Note = "Manche Werte sind nicht lesbar.";

    [Fact]
    public async Task A_sealed_text_moved_to_another_row_or_person_does_not_open_and_counts_nowhere()
    {
        var log = new Lines();
        await using var kit = await Start(log);
        var owner = await AddAsync(kit, "Owner");
        var other = await AddAsync(kit, "Other");
        var db = Svc<NpgsqlDataSource>(kit);
        async Task<Guid> Weigh(Person person, string value, int day) => await Run(kit, person, Svc<AddEntry>(kit), new EntryInput("weight", value, Date: $"2026-05-0{day}", Time: "07:00"));
        var first = await Weigh(owner, "80", 1);
        await Weigh(owner, "81", 2);
        var last = await Weigh(owner, "82", 3);
        var foreign = await Weigh(other, "90", 1);
        const string Move = "update entries set sealed = (select sealed from entries where id = $2) where id = $1";
        await Sql(db, Move, last, first);       // another row of the same person
        await Sql(db, Move, foreign, first);    // another person's row

        var list = (await Run(kit, owner, Svc<ListEntries>(kit), new EntryQuery("weight"))).Items;
        Assert.Equal([(true, 0m), (false, 81m), (false, 80m)], list.Select(e => (e.Unreadable, e.Value)));
        Assert.True(Assert.Single((await Run(kit, other, Svc<ListEntries>(kit), new EntryQuery("weight"))).Items).Unreadable);
        var trend = await Run(kit, owner, Svc<ReadTrend>(kit), new TrendQuery("weight", "all"));
        Assert.Equal((81m, 1m, 80.5m, 1), (trend.Latest!.Value, trend.Change!.Value, trend.Average!.Value, trend.LeftOut));       // never a 0 in a sum
        var tool = await CallAsync(kit, owner, "list_entries", new { kind = "weight" });
        var row = P(tool.Body, "items")!.AsArray()[0]!;
        Assert.Null(P(row, "value"));
        Assert.True(P(row, "unreadable")!.GetValue<bool>());

        var kindPage = await Page(kit, owner, "/kind/weight?span=all");
        Assert.Equal(HttpStatusCode.OK, kindPage.Status);
        Assert.Contains(NotReadable, kindPage.Html);
        Assert.Equal(1, Times(kindPage.Html, Note));
        var today = await Page(kit, owner, "/");
        Assert.Contains(NotReadable, today.Html);
        Assert.Equal(1, Times(today.Html, Note));
        var dialog = await Page(kit, owner, $"/entries/{last:D}");
        Assert.Equal(HttpStatusCode.OK, dialog.Status);
        Assert.Contains(NotReadable, dialog.Html);
        var sealedBefore = await Texts(db, "select sealed from entries where id = $1", last);
        var change = await RunAsync(kit, owner, Svc<UpdateEntry>(kit), new EntryChange(last, Value: "83"));
        Assert.Equal("value.unreadable", change.Error?.Code);
        Assert.Equal(sealedBefore, await Texts(db, "select sealed from entries where id = $1", last));       // not written over

        // a goal moved to another kind, a medicine's and a training's text moved to another row
        await Run(kit, owner, Svc<SetGoal>(kit), new GoalInput("weight", "at_most", "70"));
        await Run(kit, owner, Svc<SetGoal>(kit), new GoalInput("steps", "at_least", "8000"));
        await Sql(db, "update goals set sealed = (select sealed from goals where user_id = $1 and kind = 'weight') where user_id = $1 and kind = 'steps'", owner.Id);
        var one = await Run(kit, owner, Svc<AddMedication>(kit), new MedicineInput("first-medicine", ["08:00"]));
        var two = await Run(kit, owner, Svc<AddMedication>(kit), new MedicineInput("second-medicine", ["08:00"]));
        await Sql(db, "update medicines set sealed = (select sealed from medicines where id = $2) where id = $1", two, one);
        await Run(kit, owner, Svc<AddWorkout>(kit), new WorkoutInput("run", "30"));
        var moved = await Run(kit, owner, Svc<AddWorkout>(kit), new WorkoutInput("walk", "40"));
        await Sql(db, "update workouts set sealed = 'no sealed text at all' where id = $1", moved);

        var goals = await Run(kit, owner, Svc<ListGoals>(kit), default(None));
        Assert.True(Assert.Single(goals, g => g.Kind == "steps").Unreadable);
        Assert.False(Assert.Single(goals, g => g.Kind == "weight").Unreadable);
        // a goal that cannot be opened is not written over by a new one, but it can be removed and set again
        var kept = await Texts(db, "select sealed from goals where user_id = $1 and kind = 'steps'", owner.Id);
        Assert.Equal("value.unreadable", (await RunAsync(kit, owner, Svc<SetGoal>(kit), new GoalInput("steps", "at_least", "9000"))).Error?.Code);
        Assert.Equal(kept, await Texts(db, "select sealed from goals where user_id = $1 and kind = 'steps'", owner.Id));
        var medicines = await Run(kit, owner, Svc<ListMedications>(kit), default(None));
        Assert.Equal([("first-medicine", false), ("", true)], medicines.Select(m => (m.Name, m.Unreadable)));
        var week = await Run(kit, owner, Svc<ListWorkouts>(kit), new WorkoutQuery());
        Assert.Equal((30, 1), (week.WeekMinutes, week.LeftOut));
        var home = await Run(kit, owner, Svc<ReadToday>(kit), default(None));
        Assert.Equal((30, 1), (home.Training.WeekMinutes, home.Training.LeftOut));

        foreach (var path in new[] { "/", "/training", "/medikamente", "/quellen", "/kind/steps?span=all", "/kind/steps/goal", $"/medikamente/{two:D}", $"/training/{moved:D}", "/training/goal" })
        {
            var page = await Page(kit, owner, path);
            Assert.True(page.Status == HttpStatusCode.OK, $"{path} answered {(int)page.Status}");
            Assert.True(Times(page.Html, Note) <= 1, path);
        }
        Assert.Contains(NotReadable, (await Page(kit, owner, "/medikamente")).Html);
        Assert.Contains(NotReadable, (await Page(kit, owner, "/training")).Html);
        Assert.True((await RunAsync(kit, owner, Svc<DeleteEntry>(kit), last)).Ok);        // it can still be thrown away

        var said = log.All.Where(l => l.Contains("cannot be opened", StringComparison.Ordinal)).ToList();
        Assert.NotEmpty(said);
        foreach (var line in said)
            foreach (var secret in new[] { last.ToString(), last.ToString("N"), "first-medicine", "80.5" }) Assert.DoesNotContain(secret, line);
    }

    // ---- old rows ----

    /// <summary>Plain rows as an older version wrote them, in every table that is sealed now.</summary>
    private static async Task PlainRows(NpgsqlDataSource db, Guid person, int entries = 600)
    {
        await Sql(db, """
            insert into entries (id, user_id, kind, at, day, value, value2, source, source_name, note)
            select gen_random_uuid(), $1, k.kind, t.at, t.at::date, case k.kind when 'bp' then 118 + g % 7 when 'steps' then 4000 + g else 60 + (g % 30) + 0.5 end, case when k.kind = 'bp' then 76 end,
                   case when g % 6 = 5 then 'apple' else 'hand' end, case when g % 6 = 5 then 'Old Watch' end, case when g % 9 = 0 then 'an old note ' || g end
            from generate_series(1, $2) g
            cross join lateral (select (array['weight', 'bp', 'steps'])[1 + g % 3] as kind) k
            cross join lateral (select now() - g * interval '7 hours' as at) t
            """, person, entries);
        await Sql(db, """
            insert into workouts (id, user_id, type, started_at, day, minutes, distance_m, note)
            select gen_random_uuid(), $1, 'run', now() - g * interval '5 hours', (now() - g * interval '5 hours')::date, 10 + g, case when g % 2 = 0 then 1000 + g end, case when g % 4 = 0 then 'an old run ' || g end
            from generate_series(1, 40) g
            """, person);
        await Sql(db, "insert into goals (user_id, kind, direction, target, target2) values ($1, 'weight', 'at_most', 75.5, null), ($1, 'bp', 'around', 120, 80), ($1, 'steps', 'at_least', 8000, null), ($1, 'workout', 'at_least', 150, null)", person);
        // an older version wrote an empty dose and note, not null
        await Sql(db, "insert into medicines (id, user_id, name, dose, weekdays, times, note, position) select gen_random_uuid(), $1, 'old medicine ' || g, '', 127, array[480]::smallint[], '', g from generate_series(1, 5) g", person);
        await Sql(db, """
            with run as (insert into imports (id, user_id, file_kind, state, zone, started_at, finished_at) values (gen_random_uuid(), $1, 'apple', 'ready', 'Europe/Berlin', now(), now()) returning id)
            insert into import_items (import_id, user_id, kind, at, day, value, source_name, external_key)
            select run.id, $1, 'weight', now() - g * interval '1 day', (now() - g * interval '1 day')::date, 70 + g / 10.0, 'Old Scale', 'old-' || g from run, generate_series(1, 30) g
            """, person);
    }

    private const string PlainLeft = """
        select (select count(*) from entries where sealed is null or value is not null or value2 is not null or note is not null or source_name is not null)
             + (select count(*) from workouts where sealed is null or minutes is not null or distance_m is not null or note is not null or source_name is not null)
             + (select count(*) from goals where sealed is null or target is not null or target2 is not null)
             + (select count(*) from medicines where sealed is null or name is not null or dose is not null or note is not null)
             + (select count(*) from import_items where sealed is null or value is not null or source_name is not null)
        """;

    private const string Rows = "select (select count(*) from entries) + (select count(*) from workouts) + (select count(*) from goals) + (select count(*) from medicines) + (select count(*) from import_items)";

    /// <summary>What the services answer, as text: the same before, in the middle and after.</summary>
    private static async Task<string> Answers(AppKit kit, Person person)
    {
        var weights = (await Run(kit, person, Svc<ListEntries>(kit), new EntryQuery("weight", Limit: 100))).Items;
        var parts = new object[]
        {
            weights, weights.Select(e => e.SourceName),
            await Run(kit, person, Svc<ReadTrend>(kit), new TrendQuery("weight", "all")),
            await Run(kit, person, Svc<ReadTrend>(kit), new TrendQuery("steps", "90d")),
            await Run(kit, person, Svc<ReadTrend>(kit), new TrendQuery("bp", "1y")),
            await Run(kit, person, Svc<ReadToday>(kit), default(None)),
            await Run(kit, person, Svc<ListGoals>(kit), default(None)),
            await Run(kit, person, Svc<ListWorkouts>(kit), new WorkoutQuery(Limit: 100)),
            await Run(kit, person, Svc<ListMedications>(kit), default(None)),
            await Run(kit, person, Svc<ReadImport>(kit), new ImportQuery()),
        };
        return JsonSerializer.Serialize(parts);
    }

    [Fact]
    public async Task Old_plain_rows_are_sealed_at_the_start_also_when_it_is_stopped_in_the_middle()
    {
        await using var kit = await Start();
        var owner = await AddAsync(kit, "Owner");
        var db = Svc<NpgsqlDataSource>(kit);
        await PlainRows(db, owner.Id);
        var rows = await Count(db, Rows);
        var before = await Answers(kit, owner);
        Assert.Contains("an old note 9", before);

        var batches = 0;
        await Assert.ThrowsAsync<InvalidOperationException>(() => Svc<SealOldRows>(kit).RunAsync(Ct, batch: 100, afterBatch: () => { if (++batches == 3) throw new InvalidOperationException("stopped here"); }));
        Assert.Equal(300, await Count(db, "select count(*) from entries where sealed is not null"));
        Assert.Equal(rows - 300, await Count(db, PlainLeft));
        Assert.Equal(rows, await Count(db, Rows));
        Assert.Equal(before, await Answers(kit, owner));          // half sealed reads like before

        using var folder = new Folder();
        await using (await Server.StartAsync(kit.App.Configuration["BASE_DB"]!, folder.Path, KitKey))
        {
            Assert.Equal(0, await Count(db, PlainLeft));
            Assert.Equal(rows, await Count(db, Rows));
            Assert.Equal(0, await Count(db, "select count(*) from sealing where unclean"));       // the old row versions were vacuumed
        }
        Assert.Equal(before, await Answers(kit, owner));
        Assert.Equal(0, await Svc<SealOldRows>(kit).RunAsync(Ct));     // and nothing is left to do
    }

    [Fact]
    public async Task Two_processes_at_the_start_at_once_seal_every_row_once()
    {
        await using var kit = await Start();
        var owner = await AddAsync(kit, "Owner");
        var db = Svc<NpgsqlDataSource>(kit);
        await PlainRows(db, owner.Id, entries: 3000);
        var rows = await Count(db, Rows);
        var before = await Answers(kit, owner);

        using var one = new Folder();
        using var two = new Folder();
        var connection = kit.App.Configuration["BASE_DB"]!;
        var servers = await Task.WhenAll(Task.Run(() => Server.StartAsync(connection, one.Path, KitKey), Ct), Task.Run(() => Server.StartAsync(connection, two.Path, KitKey), Ct));
        await using var first = servers[0];
        await using var second = servers[1];

        Assert.Equal(0, await Count(db, PlainLeft));
        Assert.Equal(rows, await Count(db, Rows));
        Assert.Equal(before, await Answers(kit, owner));
    }

    // ---- backup and restore ----

    /// <summary>Databases of their own, made and dropped by the test (the test role may create them).</summary>
    private sealed class Databases : IAsyncDisposable
    {
        private readonly List<string> _made = [];
        private readonly NpgsqlDataSource _admin = NpgsqlDataSource.Create(AppKit.Database());

        /// <summary>A new empty database, or a copy of <paramref name="of"/> as it stands (no server may be connected to it): what a dump and its restore give.</summary>
        public async Task<string> MakeAsync(string? of = null)
        {
            var name = "seal_" + Guid.NewGuid().ToString("N");
            var template = of is null ? "" : $" template \"{new NpgsqlConnectionStringBuilder(of).Database}\"";
            for (var attempt = 1; ; attempt++)
            {
                try { await Base.Data.Db.ExecAsync(_admin, $"create database \"{name}\"{template}", Ct); break; }
                catch (PostgresException e) when (e.SqlState == "55006" && attempt < 50) { await Task.Delay(200, Ct); }      // a session of a closed server is still ending
            }
            _made.Add(name);
            return new NpgsqlConnectionStringBuilder(AppKit.Database()) { Database = name, MaxPoolSize = 10, Pooling = false }.ConnectionString;
        }

        public async ValueTask DisposeAsync()
        {
            foreach (var name in _made) await Base.Data.Db.ExecAsync(_admin, $"drop database \"{name}\" with (force)", CancellationToken.None);
            await _admin.DisposeAsync();
        }
    }

    private static void Copy(string from, string to)
    {
        foreach (var folder in Directory.GetDirectories(from, "*", SearchOption.AllDirectories)) Directory.CreateDirectory(Path.Combine(to, Path.GetRelativePath(from, folder)));
        foreach (var file in Directory.GetFiles(from, "*", SearchOption.AllDirectories)) File.Copy(file, Path.Combine(to, Path.GetRelativePath(from, file)), overwrite: true);
    }

    private static async Task<List<(string, string)>> DumpOf(string connection)
    {
        await using var db = NpgsqlDataSource.Create(connection);
        return await Dump(db);
    }

    private static async Task Fill(Server server, string session)
    {
        await server.RunAsync(session, server.Svc<AddEntry>(), new EntryInput("weight", "137.3", Note: "sealed-note-xyzzy"));
        await server.RunAsync(session, server.Svc<SetGoal>(), new GoalInput("weight", "at_most", "131.9"));
        await server.RunAsync(session, server.Svc<AddWorkout>(), new WorkoutInput("run", "1337"));
        await server.RunAsync(session, server.Svc<AddMedication>(), new MedicineInput("sealed-medicine-plugh", ["08:00"], "sealed-dose-frob"));
    }

    private static async Task Readable(Server server, string session)
    {
        var entry = Assert.Single((await server.RunAsync(session, server.Svc<ListEntries>(), new EntryQuery("weight"))).Items);
        Assert.Equal((137.3m, "sealed-note-xyzzy", false), (entry.Value, entry.Note, entry.Unreadable));
        Assert.Equal(131.9m, Assert.Single(await server.RunAsync(session, server.Svc<ListGoals>(), default(None))).Target);
        Assert.Equal(1337, (await server.RunAsync(session, server.Svc<ListWorkouts>(), new WorkoutQuery())).WeekMinutes);
        var medicine = Assert.Single(await server.RunAsync(session, server.Svc<ListMedications>(), default(None)));
        Assert.Equal(("sealed-medicine-plugh", "sealed-dose-frob"), (medicine.Name, medicine.Dose));
        var page = await server.GetAsync("/kind/weight", session);
        Assert.Equal(HttpStatusCode.OK, page.Status);
        Assert.Contains("137,3", page.Html);
        Assert.DoesNotContain(NotReadable, page.Html);
    }

    [Fact]
    public async Task A_copy_of_database_and_data_folder_reads_all_the_database_alone_reads_nothing_and_loses_nothing()
    {
        await using var databases = new Databases();
        using var data = new Folder();
        using var copy = new Folder();
        using var empty = new Folder();
        var original = await databases.MakeAsync();
        string session;
        await using (var server = await Server.StartAsync(original, data.Path))
        {
            session = await server.SessionAsync("Owner");
            await Fill(server, session);
            await Readable(server, session);
        }
        var key = Path.Combine(data.Path, SecretBox.KeyFileName);
        Assert.True(File.Exists(key));

        // the dump of the database and the copy of the data folder, taken from the same moment
        var withFolder = await databases.MakeAsync(original);
        var alone = await databases.MakeAsync(original);
        Copy(data.Path, copy.Path);
        Assert.DoesNotContain(await DumpOf(alone), r => r.Item2.Contains("sealed-note-xyzzy", StringComparison.Ordinal) || r.Item2.Contains("sealed-medicine-plugh", StringComparison.Ordinal));
        await using (var restored = await Server.StartAsync(withFolder, copy.Path)) await Readable(restored, session);

        // the database alone, in front of an empty data folder
        var held = await DumpOf(alone);
        await using (var wrong = await Server.StartAsync(alone, empty.Path))
        {
            foreach (var path in new[] { "/", "/kind/weight", "/signin", "/settings" })
            {
                var page = await wrong.GetAsync(path, session);
                Assert.Equal(HttpStatusCode.ServiceUnavailable, page.Status);
                Assert.Contains("Der Schlüssel passt nicht zu den Daten", page.Html);
                Assert.DoesNotContain("137", page.Html);
            }
            Assert.Equal(HttpStatusCode.ServiceUnavailable, (await wrong.GetAsync("/api/health")).Status);
            var posted = await wrong.Client.PostAsync("/entries/new", new FormUrlEncodedContent([new("kind", "weight"), new("value", "70")]), Ct);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, posted.StatusCode);
        }
        Assert.Equal(held, await DumpOf(alone));       // nothing was written, nothing changed
        Assert.False(File.Exists(Path.Combine(empty.Path, SecretBox.KeyFileName)));       // no new key stands where the lost one belongs

        // the right key file back into the folder
        File.Copy(key, Path.Combine(empty.Path, SecretBox.KeyFileName));
        await using var again = await Server.StartAsync(alone, empty.Path);
        await Readable(again, session);
    }

    [Fact]
    public async Task An_update_with_the_wrong_key_seals_nothing()
    {
        await using var databases = new Databases();
        using var data = new Folder();
        using var empty = new Folder();
        var database = await databases.MakeAsync();
        string session;
        await using (var server = await Server.StartAsync(database, data.Path))
        {
            session = await server.SessionAsync("Owner");        // the base seals the authenticator secret with the same key
            await using var db = NpgsqlDataSource.Create(database);
            var person = (await Base.Data.Db.QueryAsync(db, "select id from users", static r => r.GetGuid(0), Ct))[0];
            await PlainRows(db, person, entries: 30);
        }
        var held = await DumpOf(database);
        await using (var wrong = await Server.StartAsync(database, empty.Path))
            Assert.Equal(HttpStatusCode.ServiceUnavailable, (await wrong.GetAsync("/", session)).Status);
        Assert.Equal(held, await DumpOf(database));
        Assert.False(File.Exists(Path.Combine(empty.Path, SecretBox.KeyFileName)));

        await using var right = await Server.StartAsync(database, data.Path);
        await using var after = NpgsqlDataSource.Create(database);
        Assert.Equal(0, await Count(after, PlainLeft));
        Assert.Contains("an old note", JsonSerializer.Serialize((await right.RunAsync(session, right.Svc<ListEntries>(), new EntryQuery("weight", Limit: 100))).Items));
    }

    // ---- measured ----

    /// <summary>
    /// Times with six made-up years, only when HEALTH_BIG_IMPORT=1 (run alone, Release, with DOTNET_GCHeapHardLimit=0xC000000, the image's ceiling); the line goes to the test output and, with HEALTH_BIG_REPORT, into that file.
    /// </summary>
    [Fact]
    public async Task Measured_with_six_years()
    {
        if (Environment.GetEnvironmentVariable("HEALTH_BIG_IMPORT") != "1") return;
        var days = int.TryParse(Environment.GetEnvironmentVariable("HEALTH_BIG_DAYS"), out var given) ? given : 2190;
        await using var kit = await Start();
        var owner = await AddAsync(kit, "Owner");
        var db = Svc<NpgsqlDataSource>(kit);
        var report = new List<string>();
        long heap = 0;
        using var sampling = new CancellationTokenSource();
        var sampler = Task.Run(async () =>
        {
            while (!sampling.IsCancellationRequested)
            {
                heap = Math.Max(heap, GC.GetTotalMemory(false));
                await Task.Delay(50);
            }
        }, Ct);
        T Ms<T>(string name, Stopwatch clock, T result)
        {
            report.Add($"{name} {clock.Elapsed.TotalMilliseconds:0} ms, heap at most {Interlocked.Exchange(ref heap, 0) / 1048576} MB");
            return result;
        }

        var path = Path.Combine(kit.DataFolder, "made-up.zip");
        var made = BigExport.Write(path, days);
        await using var file = File.OpenRead(path);
        var upload = await Svc<ImportUploads>(kit).ReceiveAsync(owner.Id, file, Ct);
        var id = await Run(kit, owner, Svc<StartImport>(kit), new ImportUpload(upload.Value));
        var clock = Stopwatch.StartNew();
        // the made-up days hold far more separate stretches of steps than a file of one person, so the bound on those is raised here: what is measured is the preview and the take near the bound of the items
        var round = new ImportRound(Svc<NpgsqlDataSource>(kit), Svc<ImportFiles>(kit), new ImportLimits(MaxItems: days > 2190 ? 500_000 : 100_000), Svc<RowSeal>(kit), TimeProvider.System, Svc<ILogger<ImportRound>>(kit));
        await round.RunAsync(Ct);
        Ms("read", clock, 0);
        clock.Restart();
        var view = Ms("preview", clock, await Run(kit, owner, Svc<ReadImport>(kit), new ImportQuery(id)));
        Assert.True(view.State == ImportStates.Ready, $"{view.State} {view.Error}");
        clock.Restart();
        var taken = Ms("take", clock, await Run(kit, owner, Svc<TakeImport>(kit), new TakeRequest(id)));
        report.Add($"records {made.Records}, rows taken {taken.Values.Sum()}");

        // the same file a second time: every item meets a row the person has
        await using (var second = File.OpenRead(path))
        {
            var next = await Run(kit, owner, Svc<StartImport>(kit), new ImportUpload((await Svc<ImportUploads>(kit).ReceiveAsync(owner.Id, second, Ct)).Value));
            await round.RunAsync(Ct);
            clock.Restart();
            var already = Ms("preview again", clock, await Run(kit, owner, Svc<ReadImport>(kit), new ImportQuery(next)));
            Assert.Equal(0, already.Kinds.Sum(k => k.New));
            clock.Restart();
            Ms("take again", clock, await Run(kit, owner, Svc<TakeImport>(kit), new TakeRequest(next)));
        }

        await Run(kit, owner, Svc<SetGoal>(kit), new GoalInput("steps", "at_least", "8000"));
        await Run(kit, owner, Svc<SetGoal>(kit), new GoalInput("weight", "at_most", "72"));
        await Run(kit, owner, Svc<SetWorkoutGoal>(kit), new WorkoutGoalInput("150"));
        for (var i = 0; i < 5; i++) await Run(kit, owner, Svc<AddMedication>(kit), new MedicineInput("made up " + i, ["08:00", "20:00"], "1"));
        // the file ends years ago: a week of values up to today, so Heute and the short spans have rows
        for (var i = 0; i < 7; i++)
        {
            var date = DateTime.UtcNow.AddDays(-i).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            foreach (var (kind, value) in new[] { ("weight", "71.2"), ("steps", "7000"), ("water", "1.5"), ("mood", "3") })
                await Run(kit, owner, Svc<AddEntry>(kit), new EntryInput(kind, value, Date: date, Time: "00:01"));
        }
        await Sql(db, "analyze");

        foreach (var url in new[] { "/", "/kind/weight?span=30d", "/kind/weight?span=1y", "/kind/weight?span=all", "/kind/steps?span=1y", "/kind/steps?span=all", "/kind/sleep?span=all", "/kind/bp?span=all", "/training", "/quellen" })
        {
            var times = new List<double>();
            for (var i = 0; i < 23; i++)
            {
                clock.Restart();
                var response = await kit.Client.SendAsync(kit.Get(url, owner.Session), Ct);
                await response.Content.ReadAsByteArrayAsync(Ct);
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                if (i >= 3) times.Add(clock.Elapsed.TotalMilliseconds);       // the first ones warm up
            }
            times.Sort();
            report.Add($"page {url}: median {times[10]:0.0} ms, 19th of 20 {times[18]:0.0} ms");
        }

        // 15,000 rows as an older version wrote them, sealed at a start
        await Sql(db, """
            insert into entries (id, user_id, kind, at, day, value, source, note)
            select gen_random_uuid(), $1, 'pulse', now() - g * interval '3 hours', (now() - g * interval '3 hours')::date, 50 + g % 30, 'hand', case when g % 9 = 0 then 'A note ' || g end
            from generate_series(1, 15000) g
            """, owner.Id);
        clock.Restart();
        var sealedRows = await Svc<SealOldRows>(kit).RunAsync(Ct);
        Ms($"seal {sealedRows} rows with vacuum", clock, 0);
        await sampling.CancelAsync();
        await sampler;
        report.Add($"working set of the test process {Process.GetCurrentProcess().PeakWorkingSet64 / 1048576} MB at most");

        var text = string.Join('\n', report);
        TestContext.Current.TestOutputHelper?.WriteLine(text);
        if (Environment.GetEnvironmentVariable("HEALTH_BIG_REPORT") is { Length: > 0 } to) File.WriteAllText(to, text + "\n");
    }
}
