using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Base.Accounts;
using Base.Core;
using Base.Data;
using Base.Service;
using Microsoft.Extensions.DependencyInjection;

namespace Health.Tests;

/// <summary>One person of a test: the id, the session (a page's way in) and an access token (the tool door's way in).</summary>
internal sealed record Person(Guid Id, string Session, string Bearer);

/// <summary>The two ways into a tool for a test: a real <c>POST /api/mcp/v1</c> with the person's access token (the door with its gate), and the service run as the person without the gate in front (what the door runs once a call is approved).</summary>
internal static class ToolHarness
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static async Task<Person> AddAsync(AppKit kit, string name, string role = "member", bool readOnlyToken = false)
    {
        var (id, session) = await kit.AddPersonAsync(name, role);
        var data = kit.App.Services.GetRequiredService<DataSources>();
        await using var tx = await SqlTx.BeginAsync(data.Write, Ct);
        var made = (await new AccessTokenStore(data.Write).CreateAsync(tx, id, id, "test token", 30, readOnlyToken, DateTimeOffset.UtcNow, Ct))!;
        await tx.CommitAsync(Ct);
        return new Person(id, session, made.Token);
    }

    /// <summary>One call of a tool through the door: whether it failed and the answer (the first content's text as JSON, or the plain text when it is no JSON).</summary>
    public static async Task<(bool IsError, JsonNode? Body)> CallAsync(AppKit kit, Person person, string tool, object? arguments = null)
    {
        var rpc = JsonSerializer.Serialize(new Dictionary<string, object?> { ["jsonrpc"] = "2.0", ["id"] = 1, ["method"] = "tools/call", ["params"] = new { name = tool, arguments = arguments ?? new { } } });
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/mcp/v1") { Content = new StringContent(rpc, Encoding.UTF8, "application/json") };
        request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + person.Bearer);
        var response = await kit.Client.SendAsync(request, Ct);
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{(int)response.StatusCode}: {text}");
        var result = JsonNode.Parse(text)!["result"]!;
        var inner = result["content"]![0]!["text"]!.GetValue<string>();
        JsonNode? body;
        try { body = JsonNode.Parse(inner); } catch (JsonException) { body = JsonValue.Create(inner); }
        return (result["isError"]!.GetValue<bool>(), body);
    }

    /// <summary>A member of an object whatever its case (the door writes the names its own way).</summary>
    public static JsonNode? P(JsonNode? node, string name) =>
        node is JsonObject o ? o.FirstOrDefault(kv => string.Equals(kv.Key, name, StringComparison.OrdinalIgnoreCase)).Value : null;

    /// <summary>Runs a service as the person, the way a page runs it (their session, their permission, one transaction for a write).</summary>
    public static async Task<Result<TOut>> RunAsync<TIn, TOut>(AppKit kit, Person person, Service<TIn, TOut> service, TIn input)
    {
        await using var scope = kit.App.Services.CreateAsyncScope();
        var request = scope.ServiceProvider.GetRequiredService<RequestScope>();
        await request.ResolveCallerAsync(person.Session, Ct);
        return await request.Run(service, input, Ct);
    }

    public static T Svc<T>(AppKit kit) where T : class => kit.App.Services.GetRequiredService<T>();
}
