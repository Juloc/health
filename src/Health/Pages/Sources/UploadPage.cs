using Base.Core;
using Base.Service;
using Base.Ui;
using Health.Entries;
using Health.Import;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;

namespace Health.Sources;

/// <summary>
/// Takes the export file of the drop: the one address of the app with a large body (500 MB and the form around it). Its bytes are taken in first, outside any transaction (<see cref="ImportUploads"/>), then <see cref="StartImport"/> makes the run; the person goes on to the page of the run, which follows the reading. Neither
/// the name of the file nor anything in it is part of an address or a log. A file that is not taken is answered with the sentence of its code on this address.
/// </summary>
[Page(Address, Perms.Write, PostOnly = true, MaxBody = MaxForm)]
public sealed class UploadPage(ImportUploads uploads, StartImport start) : Page
{
    public const string Address = "/quellen/upload", Field = "file";

    /// <summary>The file at most (<see cref="ImportLimits.MaxUpload"/>) and room for the other fields of the form.</summary>
    public const int MaxForm = 500 * 1024 * 1024 + 64 * 1024;

    private Error? _refused;

    public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;

    public override void Define(PageBody page)
    {
        page.Title("sources.title").Back("/quellen");
        if (_refused is { } why) page.Add(new Card(null, new El(Tag.P, new ProblemText(why)), new LinkButton("/quellen", "sources.title", ButtonKind.Primary)));
    }

    private PageResult Refuse(Error why)
    {
        _refused = why;
        return PageResult.Render(why.Status);
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        if (c.Request.Form.Files.GetFile(Field) is not { Length: > 0 } file) return Refuse(Error.Invalid("import.no_file", "No file was chosen."));
        await using var content = file.OpenReadStream();
        var upload = await uploads.ReceiveAsync(c.Caller!.UserId, content, c.Ct);
        if (!upload.Ok) return Refuse(upload.Error!);
        var made = await c.Run(start, new ImportUpload(upload.Value));
        return made.Ok ? PageResult.Redirect("/quellen/import/" + made.Value.ToString("D")) : Refuse(made.Error!);
    }

    /// <summary>The form reader takes 128 MB by itself: for this one address it takes the whole file (the page's <c>MaxBody</c> cuts the request off).</summary>
    public static Task FormLimit(HttpContext ctx, RequestDelegate next)
    {
        if (HttpMethods.IsPost(ctx.Request.Method) && ctx.Request.Path.Equals(Address, StringComparison.OrdinalIgnoreCase))
            ctx.Features.Set<IFormFeature>(new FormFeature(ctx.Request, new FormOptions { MultipartBodyLengthLimit = MaxForm }));
        return next(ctx);
    }
}
