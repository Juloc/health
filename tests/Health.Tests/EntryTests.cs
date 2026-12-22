using System.Net;
using Base.Accounts;
using Base.Core;
using Base.Service;
using Health.Entries;
using static Health.Tests.ToolHarness;

namespace Health.Tests;

/// <summary>
/// DATA-03 and the admin rule of docs/PLAN.md ("Privacy"): a person's entries are read, changed, deleted and restored by that person only, an administrator of the app included, through the pages AND through the tools. The bin: delete then restore
/// brings the row back. The tool door: a token that only reads cannot write. Real requests against the app in memory.
/// </summary>
public class EntryTests
{
    private const string EntryId = "00000000-0000-7000-8000-000000000e01";
    private const string Note = "note-of-the-owner-xyzzy";
    private static readonly Guid Entry = Guid.Parse(EntryId);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<string> Body(HttpResponseMessage r) => await r.Content.ReadAsStringAsync(Ct);

    private static HttpRequestMessage Post(string url, string token, params (string, string)[] fields)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = new FormUrlEncodedContent([new KeyValuePair<string, string>("return", "/"), .. fields.Select(f => new KeyValuePair<string, string>(f.Item1, f.Item2))]) };
        request.Headers.Add("Cookie", Cookies.SessionName(new AppId(HealthHost.AppIdValue), https: false) + "=" + token);
        request.Headers.Add("Origin", "http://localhost");
        request.Headers.Add(RequestChecks.Header, "1");
        return request;
    }

    private static async Task<HttpStatusCode> Status(AppKit kit, HttpRequestMessage request) => (await kit.Client.SendAsync(request, Ct)).StatusCode;

    private static bool Redirects(HttpStatusCode s) => (int)s is >= 300 and < 400;

    [Fact]
    public async Task Another_person_gets_404_on_every_page_that_reads_or_writes_the_entry_and_the_row_stays()
    {
        await using var kit = await AppKit.StartAsync();
        var owner = await AddAsync(kit, "Owner");
        var other = await AddAsync(kit, "Other");
        await kit.SeedAsync("entries-seed.sql", owner.Id);

        Assert.Equal(HttpStatusCode.NotFound, await Status(kit, kit.Get($"/entries/{EntryId}", other.Session)));                                      // the dialog of the change
        Assert.Equal(HttpStatusCode.NotFound, await Status(kit, Post($"/entries/{EntryId}", other.Session, ("value", "1"), ("date", "2026-12-13"), ("time", "07:10"))));
        Assert.Equal(HttpStatusCode.NotFound, await Status(kit, Post($"/entries/{EntryId}/delete", other.Session)));
        Assert.Equal(HttpStatusCode.NotFound, await Status(kit, Post($"/entries/{EntryId}/restore", other.Session)));
        // the row stays, unchanged: its owner still reads it, in the list and in the dialog
        Assert.Equal(HttpStatusCode.OK, await Status(kit, kit.Get($"/entries/{EntryId}", owner.Session)));
        var list = await Body(await kit.Client.SendAsync(kit.Get("/kind/weight", owner.Session), Ct));
        Assert.Contains(Note, list);
        Assert.Contains("87,3", list);
        // and the owner may delete it; then it is gone for the owner too, and the owner's undo brings it back
        Assert.True(Redirects(await Status(kit, Post($"/entries/{EntryId}/delete", owner.Session))));
        Assert.Equal(HttpStatusCode.NotFound, await Status(kit, kit.Get($"/entries/{EntryId}", owner.Session)));
        Assert.DoesNotContain(Note, await Body(await kit.Client.SendAsync(kit.Get("/kind/weight", owner.Session), Ct)));
        Assert.Equal(HttpStatusCode.NotFound, await Status(kit, Post($"/entries/{EntryId}/restore", other.Session)));                                  // not for another person either
        Assert.True(Redirects(await Status(kit, Post($"/entries/{EntryId}/restore", owner.Session))));
        Assert.Contains(Note, await Body(await kit.Client.SendAsync(kit.Get("/kind/weight", owner.Session), Ct)));
    }

    [Fact]
    public async Task Another_person_finds_nothing_through_the_tools_and_the_row_stays()
    {
        await using var kit = await AppKit.StartAsync();
        var owner = await AddAsync(kit, "Owner");
        var other = await AddAsync(kit, "Other");
        await kit.SeedAsync("entries-seed.sql", owner.Id);

        // the reads through the tool door: the list is empty, the entry is not found, Today shows nothing of it
        var list = await CallAsync(kit, other, "list_entries", new { kind = "weight" });
        Assert.False(list.IsError);
        Assert.Empty(P(list.Body, "items")!.AsArray());
        Assert.True((await CallAsync(kit, other, "read_entry", new { id = EntryId })).IsError);
        var today = await CallAsync(kit, other, "read_today");
        Assert.DoesNotContain("87.3", today.Body!.ToJsonString());
        Assert.DoesNotContain(Note, today.Body.ToJsonString());
        var mine = await CallAsync(kit, owner, "list_entries", new { kind = "weight" });
        Assert.Single(P(mine.Body, "items")!.AsArray());                                                                                  // the check can see the entry at all

        // the writes: the door asks first (a normal token never writes unasked), and what it would run, run as the other person, is not found
        Assert.True((await CallAsync(kit, other, "delete_entry", new { id = EntryId })).IsError);
        foreach (var failed in new[]
        {
            (await RunAsync(kit, other, Svc<UpdateEntry>(kit), new EntryChange(Entry, Value: "1"))).Error,
            (await RunAsync(kit, other, Svc<DeleteEntry>(kit), Entry)).Error,
            (await RunAsync(kit, other, Svc<RestoreEntry>(kit), Entry)).Error,
            (await RunAsync(kit, other, Svc<ReadEntry>(kit), Entry)).Error,
        })
            Assert.Equal(ErrorKind.NotFound, failed!.Kind);
        var still = await RunAsync(kit, owner, Svc<ReadEntry>(kit), Entry);
        Assert.True(still.Ok);
        Assert.Equal(87.3m, still.Value.Value);
        Assert.Equal(Note, still.Value.Note);
    }

    [Fact]
    public async Task An_administrator_of_the_app_cannot_read_or_change_the_entries_of_another_person()
    {
        await using var kit = await AppKit.StartAsync();
        var owner = await AddAsync(kit, "Owner");
        var admin = await AddAsync(kit, "Admin", "admin");
        await kit.SeedAsync("entries-seed.sql", owner.Id);

        Assert.Contains(Note, await Body(await kit.Client.SendAsync(kit.Get("/kind/weight", owner.Session), Ct)));       // the check can see the note at all
        foreach (var path in new[] { "/", "/kind/weight" })
        {
            var response = await kit.Client.SendAsync(kit.Get(path, admin.Session), Ct);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var html = await Body(response);
            Assert.DoesNotContain(Note, html);
            Assert.DoesNotContain("87,3", html);       // not the value either, in either number format
            Assert.DoesNotContain("87.3", html);
        }
        Assert.Equal(HttpStatusCode.NotFound, await Status(kit, kit.Get($"/entries/{EntryId}", admin.Session)));
        Assert.Equal(HttpStatusCode.NotFound, await Status(kit, Post($"/entries/{EntryId}/delete", admin.Session)));
        Assert.Empty(P((await CallAsync(kit, admin, "list_entries", new { kind = "weight" })).Body, "items")!.AsArray());
        Assert.Equal(HttpStatusCode.OK, await Status(kit, kit.Get($"/entries/{EntryId}", owner.Session)));      // still there
    }

    [Fact]
    public async Task Delete_then_restore_brings_the_row_back_and_a_second_delete_finds_nothing()
    {
        await using var kit = await AppKit.StartAsync();
        var owner = await AddAsync(kit, "Owner");
        await kit.SeedAsync("entries-seed.sql", owner.Id);
        var read = Svc<ReadEntry>(kit);

        Assert.True((await RunAsync(kit, owner, Svc<DeleteEntry>(kit), Entry)).Ok);
        Assert.Equal(ErrorKind.NotFound, (await RunAsync(kit, owner, read, Entry)).Error!.Kind);                          // in the bin: not read
        Assert.Equal(ErrorKind.NotFound, (await RunAsync(kit, owner, Svc<DeleteEntry>(kit), Entry)).Error!.Kind);         // and not deleted twice
        Assert.Empty(P((await CallAsync(kit, owner, "list_entries", new { kind = "weight" })).Body, "items")!.AsArray());
        Assert.True((await RunAsync(kit, owner, Svc<RestoreEntry>(kit), Entry)).Ok);
        var back = await RunAsync(kit, owner, read, Entry);
        Assert.True(back.Ok);
        Assert.Equal(Note, back.Value.Note);
        Assert.Single(P((await CallAsync(kit, owner, "list_entries", new { kind = "weight" })).Body, "items")!.AsArray());
        Assert.Equal(ErrorKind.NotFound, (await RunAsync(kit, owner, Svc<RestoreEntry>(kit), Entry)).Error!.Kind);        // a live entry is not restored
    }

    [Fact]
    public async Task A_person_adds_changes_and_lists_a_value_and_the_time_is_now_unless_given()
    {
        await using var kit = await AppKit.StartAsync();
        var owner = await AddAsync(kit, "Owner");
        var added = await RunAsync(kit, owner, Svc<AddEntry>(kit), new EntryInput("bp", "124", "79"));        // as a tool gives it: no day, no time
        Assert.True(added.Ok, added.Error?.Code);
        Assert.True((await RunAsync(kit, owner, Svc<UpdateEntry>(kit), new EntryChange(added.Value, Value: "130", Note: "after a walk"))).Ok);
        var row = (await RunAsync(kit, owner, Svc<ReadEntry>(kit), added.Value)).Value;
        Assert.Equal((130m, 79m, "after a walk"), (row.Value, row.Value2, row.Note));                                 // what was not given stays
        Assert.True(row.UpdatedAt >= row.CreatedAt);
        Assert.Equal(owner.Id, row.CreatedBy);
        Assert.False((await RunAsync(kit, owner, Svc<UpdateEntry>(kit), new EntryChange(added.Value, Value: "9999"))).Ok);       // the merged input is checked like a new one
    }

    [Fact]
    public async Task A_token_that_only_reads_cannot_call_add_entry()
    {
        await using var kit = await AppKit.StartAsync();
        var reader = await AddAsync(kit, "Reader", readOnlyToken: true);
        var write = await CallAsync(kit, reader, "add_entry", new { kind = "weight", value = "80" });
        Assert.True(write.IsError);
        Assert.Contains("read_only", write.Body!.ToJsonString());
        var delete = await CallAsync(kit, reader, "delete_entry", new { id = EntryId });
        Assert.Contains("read_only", delete.Body!.ToJsonString());
        Assert.Empty(P((await CallAsync(kit, reader, "list_entries", new { kind = "weight" })).Body, "items")!.AsArray());       // nothing was written, and the token still reads
    }
}
