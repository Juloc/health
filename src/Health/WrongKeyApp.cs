using System.Text;
using System.Text.Encodings.Web;
using Health.Sealing;

namespace Health;

/// <summary>
/// The app when the key does not fit the data: every address answers one plain page (503, so the health check says it too). Nothing of the base is added: no migration, no worker, no sign-in, no statement. The data stays as it is until the right
/// key file is back and the server starts again.
/// </summary>
internal static class WrongKeyApp
{
    public static WebApplication Build(WebApplicationBuilder builder, KeyFit found)
    {
        builder.Services.AddSingleton(found);
        var app = builder.Build();
        var pages = new[] { "de", "en" }.ToDictionary(language => language, Page);
        app.Run(async context =>
        {
            var english = context.Request.Headers.AcceptLanguage.ToString().TrimStart().StartsWith("en", StringComparison.OrdinalIgnoreCase);
            context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
            context.Response.ContentType = "text/html; charset=utf-8";
            context.Response.Headers.CacheControl = "no-store";
            context.Response.Headers.ContentSecurityPolicy = "default-src 'none'; frame-ancestors 'none'";
            context.Response.Headers.XContentTypeOptions = "nosniff";
            await context.Response.WriteAsync(pages[english ? "en" : "de"]);
        });
        return app;
    }

    // the texts of the app, read without the base (its catalogue is not made here)
    private static string Page(string language)
    {
        using var stream = typeof(WrongKeyApp).Assembly.GetManifestResourceStream($"texts/{language}.txt")!;
        using var reader = new StreamReader(stream, Encoding.UTF8);
        var texts = reader.ReadToEnd().Split('\n').Select(line => line.Split('=', 2)).Where(p => p.Length == 2).ToDictionary(p => p[0].Trim(), p => p[1].Trim(), StringComparer.Ordinal);
        string T(string key) => HtmlEncoder.Default.Encode(texts[key]);
        return $"<!doctype html><html lang=\"{language}\"><head><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width, initial-scale=1\"><title>{T("wrongkey.title")}</title></head>"
            + $"<body><main><h1>{T("wrongkey.title")}</h1><p>{T("wrongkey.text")}</p><p>{T("wrongkey.safe")}</p></main></body></html>";
    }
}
