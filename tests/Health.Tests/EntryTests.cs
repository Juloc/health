using System.Net;
using Base.Accounts;
using Base.Service;

namespace Health.Tests;

/// <summary>DATA-03 and the admin rule of docs/PLAN.md ("Privacy"): a person's entries are read and deleted by that person only, an administrator of the app included. Real requests against the app in memory.</summary>
public class EntryTests
{
    private const string EntryId = "00000000-0000-7000-8000-000000000e01";
    private const string Note = "note-of-the-owner-xyzzy";

    private static async Task<string> Body(HttpResponseMessage r) => await r.Content.ReadAsStringAsync();

    private static HttpRequestMessage Post(string url, string token)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = new FormUrlEncodedContent([new KeyValuePair<string, string>("next", "/")]) };
        request.Headers.Add("Cookie", Cookies.SessionName(new AppId(HealthHost.AppIdValue), https: false) + "=" + token);
        request.Headers.Add("Origin", "http://localhost");
        request.Headers.Add(RequestChecks.Header, "1");
        return request;
    }

    [Fact]
    public async Task Another_person_gets_404_on_read_and_on_delete_and_the_row_stays()
    {
        await using var kit = await AppKit.StartAsync();
        var owner = await kit.AddPersonAsync("Owner", "member");
        var other = await kit.AddPersonAsync("Other", "member");
        await kit.SeedAsync("entries-seed.sql", owner.Id);

        // read: the question before a delete reads the entry; for another person it is not there
        Assert.Equal(HttpStatusCode.NotFound, (await kit.Client.SendAsync(kit.Get($"/entries/{EntryId}/delete", other.Token))).StatusCode);
        // delete: the post is not found and deletes nothing
        Assert.Equal(HttpStatusCode.NotFound, (await kit.Client.SendAsync(Post($"/entries/{EntryId}/delete", other.Token))).StatusCode);
        // the row stays: its owner still reads it, in the list and in the question
        Assert.Equal(HttpStatusCode.OK, (await kit.Client.SendAsync(kit.Get($"/entries/{EntryId}/delete", owner.Token))).StatusCode);
        Assert.Contains(Note, await Body(await kit.Client.SendAsync(kit.Get("/kind/weight", owner.Token))));
        // and the owner may delete it; then it is gone for the owner too
        var deleted = await kit.Client.SendAsync(Post($"/entries/{EntryId}/delete", owner.Token));
        Assert.True((int)deleted.StatusCode is >= 300 and < 400, $"the owner's delete answered {(int)deleted.StatusCode}");
        Assert.Equal(HttpStatusCode.NotFound, (await kit.Client.SendAsync(kit.Get($"/entries/{EntryId}/delete", owner.Token))).StatusCode);
    }

    [Fact]
    public async Task An_administrator_of_the_app_cannot_read_the_entries_of_another_person()
    {
        await using var kit = await AppKit.StartAsync();
        var owner = await kit.AddPersonAsync("Owner", "member");
        var admin = await kit.AddPersonAsync("Admin", "admin");
        await kit.SeedAsync("entries-seed.sql", owner.Id);

        Assert.Contains(Note, await Body(await kit.Client.SendAsync(kit.Get("/kind/weight", owner.Token))));       // the check can see the note at all
        foreach (var path in new[] { "/", "/kind/weight" })
        {
            var response = await kit.Client.SendAsync(kit.Get(path, admin.Token));
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var html = await Body(response);
            Assert.DoesNotContain(Note, html);
            Assert.DoesNotContain("87,3", html);       // not the value either, in either number format
            Assert.DoesNotContain("87.3", html);
        }
        Assert.Equal(HttpStatusCode.NotFound, (await kit.Client.SendAsync(kit.Get($"/entries/{EntryId}/delete", admin.Token))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await kit.Client.SendAsync(Post($"/entries/{EntryId}/delete", admin.Token))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await kit.Client.SendAsync(kit.Get($"/entries/{EntryId}/delete", owner.Token))).StatusCode);      // still there
    }
}
