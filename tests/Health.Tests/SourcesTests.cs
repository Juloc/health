using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using Base.Accounts;
using Base.Service;
using Base.Ui;
using Health.Import;
using Health.Sources;
using static Health.Tests.ToolHarness;

namespace Health.Tests;

/// <summary>"Quellen" and "Import ansehen" through the server: the pages without script, the form token, another person, the body limit of the upload and the sentences of the error codes. Every file here is made up.</summary>
public partial class SourcesTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [GeneratedRegex("name=\"_token\" value=\"([^\"]+)\"")]
    private static partial Regex Token();

    private static byte[] Export()
    {
        static string Rec(string type, string at, string value, string unit) =>
            $" <Record type=\"HKQuantityTypeIdentifier{type}\" sourceName=\"Made-up scale\" unit=\"{unit}\" startDate=\"{at}\" endDate=\"{at}\" value=\"{value}\"/>\n";
        var xml = "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<HealthData locale=\"de_DE\">\n <ExportDate value=\"2026-06-01 12:00:00 +0200\"/>\n"
            + Rec("BodyMass", "2026-05-02 07:00:00 +0200", "80", "kg") + Rec("BodyMass", "2026-05-03 07:00:00 +0200", "81", "kg")
            + Rec("RestingHeartRate", "2026-05-02 08:00:00 +0200", "58", "count/min") + "</HealthData>\n";
        var bytes = new MemoryStream();
        using (var zip = new ZipArchive(bytes, ZipArchiveMode.Create, leaveOpen: true))
        using (var writer = new StreamWriter(zip.CreateEntry("apple_health_export/export.xml").Open(), new UTF8Encoding(false)))
            writer.Write(xml);
        return bytes.ToArray();
    }

    private static HttpRequestMessage Request(HttpMethod method, string url, Person person, HttpContent? content = null)
    {
        var request = new HttpRequestMessage(method, url) { Content = content };
        request.Headers.Add("Cookie", Cookies.SessionName(new AppId(HealthHost.AppIdValue), https: false) + "=" + person.Session);
        request.Headers.Add("Accept-Language", "de");
        request.Headers.Add("Accept", "text/html");
        if (method == HttpMethod.Post) request.Headers.Add("Origin", "http://localhost");
        return request;
    }

    private static async Task<(HttpResponseMessage Response, string Body)> Send(AppKit kit, HttpRequestMessage request)
    {
        var response = await kit.Client.SendAsync(request, Ct);
        return (response, WebUtility.HtmlDecode(await response.Content.ReadAsStringAsync(Ct)));
    }

    private static Task<(HttpResponseMessage Response, string Body)> Get(AppKit kit, Person person, string url) => Send(kit, Request(HttpMethod.Get, url, person));

    /// <summary>A form as a browser without script posts it: the token field and no header of a script.</summary>
    private static Task<(HttpResponseMessage Response, string Body)> Post(AppKit kit, Person person, string url, string? token, params (string Name, string Value)[] fields) =>
        Send(kit, Request(HttpMethod.Post, url, person, new FormUrlEncodedContent(
            (token is null ? fields : [("_token", token), .. fields]).Select(f => new KeyValuePair<string, string>(f.Name, f.Value)))));

    private static HttpContent File(string? token, HttpContent content)
    {
        var form = new MultipartFormDataContent();
        if (token is not null) form.Add(new StringContent(token), "_token");
        content.Headers.ContentType = new MediaTypeHeaderValue("application/zip");
        form.Add(content, "file", "export.zip");
        return form;
    }

    private static async Task<string> FormToken(AppKit kit, Person person) => Token().Match((await Get(kit, person, "/quellen")).Body).Groups[1].Value;

    /// <summary>Uploads a file and reads it: the address of the run.</summary>
    private static async Task<string> Upload(AppKit kit, Person person, string token)
    {
        var (response, body) = await Send(kit, Request(HttpMethod.Post, "/quellen/upload", person, File(token, new ByteArrayContent(Export()))));
        Assert.True(response.StatusCode == HttpStatusCode.SeeOther, $"{(int)response.StatusCode}: {body}");
        return response.Headers.Location!.OriginalString;
    }

    private static Task Read(AppKit kit) => Svc<ImportRound>(kit).RunAsync(Ct);

    [Fact]
    public async Task Without_script_a_file_goes_up_is_read_taken_in_part_and_taken_back_with_a_toast()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var owner = await AddAsync(kit, "Owner");

        var (_, none) = await Get(kit, owner, "/quellen");
        Assert.Contains("action=\"/quellen/upload\"", none);
        Assert.Contains("type=\"file\"", none);
        Assert.Contains("drop-send", none);                 // the button that sends without script
        Assert.DoesNotContain("Google Health", none);       // no card until the app names the provider
        Assert.DoesNotContain("Zurücknehmen", none);

        var token = Token().Match(none).Groups[1].Value;
        var run = await Upload(kit, owner, token);
        Assert.Matches("^/quellen/import/[0-9a-f-]{36}$", run);

        var (_, reading) = await Get(kit, owner, run);
        Assert.Contains("wird gelesen", reading);
        Assert.Contains("http-equiv=\"refresh\"", reading);
        Assert.Contains("data-job=\"running\"", (await Send(kit, Fragment(run + "/reading", owner))).Body);

        await Read(kit);
        Assert.Contains("data-job=\"done\"", (await Send(kit, Fragment(run + "/reading", owner))).Body);
        var (_, ready) = await Get(kit, owner, run);
        Assert.Contains("Was soll dazu?", ready);
        Assert.Contains("value=\"weight\" checked", ready);
        Assert.Contains("value=\"pulse\" checked", ready);
        Assert.Contains("Übernehmen", ready);
        Assert.Contains("value=\"discard\"", ready);
        Assert.DoesNotContain("export.zip", ready);

        var (nothing, again) = await Post(kit, owner, run, token, ("do", "take"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, nothing.StatusCode);
        Assert.Contains("Was soll dazu?", again);

        var (taken, _) = await Post(kit, owner, run, token, ("do", "take"), ("kind", "weight"));
        Assert.Equal(HttpStatusCode.SeeOther, taken.StatusCode);
        Assert.Contains("Übernommen: 2.", await Follow(kit, owner, taken));
        var (_, after) = await Get(kit, owner, "/quellen");
        Assert.Contains("Apple-Datei", after);
        Assert.Contains("Made-up scale", after);
        Assert.Contains("Zurücknehmen", after);
        Assert.Contains("Apple-Datei · Made-up scale", (await Get(kit, owner, "/kind/weight")).Body);
        Assert.DoesNotContain("Made-up scale", (await Get(kit, owner, "/kind/pulse")).Body);       // not ticked, not taken

        var (undone, _) = await Post(kit, owner, run + "/undo", token);
        Assert.Equal(HttpStatusCode.SeeOther, undone.StatusCode);
        Assert.Equal("/quellen", undone.Headers.Location!.OriginalString);
        var toast = await Follow(kit, owner, undone);
        Assert.Contains("Zurückgenommen: 2.", toast);
        Assert.DoesNotContain("Made-up scale", toast);
        Assert.Contains("zurückgenommen", toast);

        static HttpRequestMessage Fragment(string url, Person person)
        {
            var request = Request(HttpMethod.Get, url, person);
            request.Headers.Add("X-Base-Part", "1");
            return request;
        }

        static async Task<string> Follow(AppKit kit, Person person, HttpResponseMessage redirect)
        {
            var request = Request(HttpMethod.Get, redirect.Headers.Location!.OriginalString, person);
            var hint = redirect.Headers.GetValues("Set-Cookie").Single(c => c.Contains("hint", StringComparison.OrdinalIgnoreCase)).Split(';')[0];
            var session = request.Headers.GetValues("Cookie").Single();
            request.Headers.Remove("Cookie");
            request.Headers.Add("Cookie", session + "; " + hint);
            return (await Send(kit, request)).Body;
        }
    }

    [Theory]
    [InlineData("member")]
    [InlineData("admin")]
    public async Task Another_person_gets_404_for_every_address_of_an_import(string role)
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var owner = await AddAsync(kit, "Owner");
        var other = await AddAsync(kit, "Other", role);
        var run = await Upload(kit, owner, await FormToken(kit, owner));
        var theirs = await FormToken(kit, other);

        async Task Nothing()
        {
            Assert.Equal(HttpStatusCode.NotFound, (await Get(kit, other, run)).Response.StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await Get(kit, other, run + "/reading")).Response.StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await Post(kit, other, run, theirs, ("do", "take"), ("kind", "weight"))).Response.StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await Post(kit, other, run, theirs, ("do", "take"))).Response.StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await Post(kit, other, run, theirs, ("do", "discard"))).Response.StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await Post(kit, other, run + "/undo", theirs)).Response.StatusCode);
        }

        await Nothing();                    // while it is read
        await Read(kit);
        await Nothing();                    // ready
        Assert.Equal(HttpStatusCode.SeeOther, (await Post(kit, owner, run, await FormToken(kit, owner), ("do", "take"), ("kind", "weight"))).Response.StatusCode);
        await Nothing();                    // taken
    }

    [Fact]
    public async Task A_post_without_the_form_token_is_refused()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var owner = await AddAsync(kit, "Owner");
        var (upload, _) = await Send(kit, Request(HttpMethod.Post, "/quellen/upload", owner, File(null, new ByteArrayContent(Export()))));
        Assert.Equal(HttpStatusCode.Forbidden, upload.StatusCode);

        var token = await FormToken(kit, owner);
        var run = await Upload(kit, owner, token);
        await Read(kit);
        foreach (var wrong in new[] { null, "not-the-token" })
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await Post(kit, owner, run, wrong, ("do", "take"), ("kind", "weight"))).Response.StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await Post(kit, owner, run, wrong, ("do", "discard"))).Response.StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await Post(kit, owner, run + "/undo", wrong)).Response.StatusCode);
        }
        Assert.Contains("Was soll dazu?", (await Get(kit, owner, run)).Body);       // nothing happened
        var (dropped, _) = await Post(kit, owner, run, token, ("do", "discard"));
        Assert.Equal(HttpStatusCode.SeeOther, dropped.StatusCode);
        Assert.Contains("verworfen", (await Get(kit, owner, run)).Body);
    }

    /// <summary>More than the 128 MB the form reader takes by itself goes up on the one address; every other post keeps the small limit of a form.</summary>
    [Fact]
    public async Task The_large_body_is_taken_on_the_upload_address_only()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var owner = await AddAsync(kit, "Owner");
        var token = await FormToken(kit, owner);
        const long large = 129L * 1024 * 1024;

        var (response, body) = await Send(kit, Request(HttpMethod.Post, "/quellen/upload", owner, File(token, new StreamContent(new Zeros(large)))));
        Assert.True(response.StatusCode == HttpStatusCode.SeeOther, $"{(int)response.StatusCode}: {body}");
        var run = response.Headers.Location!.OriginalString;

        var padding = new string('x', 100 * 1024);
        foreach (var url in new[] { run, run + "/undo" })
            Assert.Equal(HttpStatusCode.RequestEntityTooLarge, (await Post(kit, owner, url, token, ("do", "discard"), ("more", padding))).Response.StatusCode);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, (await Send(kit, Request(HttpMethod.Post, "/quellen/import/" + Guid.NewGuid().ToString("D"), owner, File(token, new ByteArrayContent(new byte[200 * 1024]))))).Response.StatusCode);

        var limits = typeof(HealthHost).Assembly.GetTypes().Select(t => t.GetCustomAttribute<PageAttribute>()).OfType<PageAttribute>().ToList();
        Assert.Equal([UploadPage.Address], limits.Where(p => p.MaxBody > PageAttribute.DefaultMaxBody).Select(p => p.Route));
        Assert.True(UploadPage.MaxForm > Svc<ImportLimits>(kit).MaxUpload);
    }

    [Fact]
    public async Task A_failed_import_and_every_error_code_have_a_plain_sentence()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var owner = await AddAsync(kit, "Owner");
        var token = await FormToken(kit, owner);
        var (empty, said) = await Send(kit, Request(HttpMethod.Post, "/quellen/upload", owner, File(token, new ByteArrayContent([]))));
        Assert.Equal(HttpStatusCode.BadRequest, empty.StatusCode);
        Assert.Contains("Es wurde keine Datei gewählt.", said);

        Assert.DoesNotContain("export.zip", said);
        var (made, _) = await Send(kit, Request(HttpMethod.Post, "/quellen/upload", owner, File(token, new ByteArrayContent("no zip"u8.ToArray()))));
        await Read(kit);
        Assert.Contains("keine lesbare ZIP-Datei", (await Get(kit, owner, made.Headers.Location!.OriginalString)).Body);
        Assert.Contains("keine lesbare ZIP-Datei", (await Get(kit, owner, "/quellen")).Body);
        // a second file while a run is open is refused with its sentence
        await Upload(kit, owner, token);
        var (busy, why) = await Send(kit, Request(HttpMethod.Post, "/quellen/upload", owner, File(token, new ByteArrayContent(Export()))));
        Assert.Equal(HttpStatusCode.Conflict, busy.StatusCode);
        Assert.Contains("Ein Import ist schon offen.", why);

        var codes = typeof(ImportRefused).GetFields(BindingFlags.Public | BindingFlags.Static).Where(f => f.IsLiteral).Select(f => (string)f.GetRawConstantValue()!)
            .Append("import.running").Append("import.no_file").ToList();
        foreach (var file in new[] { "de.txt", "en.txt" })
        {
            var lines = await System.IO.File.ReadAllLinesAsync(Path.Combine(Root(), "src", "Health", "Texts", file), Ct);
            Assert.All(codes, code => Assert.Contains(lines, l => l.StartsWith("err." + code + " = ", StringComparison.Ordinal)));
        }

        static string Root()
        {
            var at = new DirectoryInfo(AppContext.BaseDirectory);
            while (at is not null && !System.IO.File.Exists(Path.Combine(at.FullName, "Health.slnx"))) at = at.Parent;
            return at!.FullName;
        }
    }

    /// <summary>A file of zeros that is not held in memory.</summary>
    private sealed class Zeros(long length) : Stream
    {
        private long _at;

        public override int Read(byte[] buffer, int offset, int count)
        {
            var n = (int)Math.Min(count, length - _at);
            Array.Clear(buffer, offset, n);
            _at += n;
            return n;
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => length;
        public override long Position { get => _at; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
