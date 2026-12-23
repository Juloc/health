using Base.Accounts;
using Base.Core;
using Base.Service;
using Base.Ui;
using Base.Web;
using Health.Entries;

namespace Health.Sources;

/// <summary>The buttons of the card: finish a connect, fetch now, bring back what a disconnect put into the bin. A failure leads back to the sources with a code the card says in words.</summary>
[Page(GoogleCard.Action, Perms.Write, PostOnly = true, MaxBody = 4096)]
public sealed class GoogleActionPage(FinishGoogle finish, FetchNow fetch, RestoreGoogleValues restore) : Page
{
    public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;

    public override void Define(PageBody page) { }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        // the toast's Undo posts without fields, so it says what to do in the address
        switch (form.Get("do") is { Length: > 0 } asked ? asked : c.Query("do"))
        {
            case "finish":
            {
                var result = await c.Run(finish, default);
                return result.Ok ? PageResult.Redirect("/quellen", "hint.google_connected") : Failed(result.Error!);
            }
            case "fetch":
            {
                var result = await c.Run(fetch, default);
                if (result.Ok) return PageResult.Redirect("/quellen", "hint.google_fetching");
                return result.Error!.Kind == ErrorKind.TooMany ? PageResult.Redirect("/quellen", "hint.google_wait", [("n", result.Error.RetryAfter)]) : Failed(result.Error);
            }
            case "restore":
            {
                var result = await c.Run(restore, default);
                return result.Ok ? PageResult.Redirect("/quellen", "hint.google_restored", [("n", result.Value)]) : Failed(result.Error!);
            }
            default: return PageResult.From(Error.NotFound());
        }
    }

    private static PageResult Failed(Error error) => PageResult.Redirect("/quellen?google_error=" + Uri.EscapeDataString(error.Code));
}

/// <summary>"Auswahl ändern": one switch per kind. Only for a connected account.</summary>
[Page(GoogleCard.Choice, Perms.Write)]
public sealed class GoogleChoicePage(ReadSources read, SetGoogleKinds set) : Page
{
    private IReadOnlyList<string> _kinds = [];

    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(read, default);
        if (!result.Ok) { c.Fail(result.Error!); return; }
        if (!result.Value.Connected) { c.Redirect("/quellen"); return; }          // nothing to choose without a connection
        _kinds = result.Value.Kinds;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var result = await c.Run(set, new GoogleChoice([.. GoogleKinds.All.Where(k => form.Get(k) == "1")]));
        return result.Ok ? PageResult.Redirect("/quellen", "hint.google_choice") : PageResult.From(result.Error!);
    }

    public override void Define(PageBody page) =>
        page.Title("google.choose").Place("/quellen").AddDialog(new FormDialog<IReadOnlyList<string>>("google.choose", GoogleCard.Choice, "/quellen", _kinds, chosen =>
        [
            new QuietLine(Ic.Info, new T("google.choose_text")),
            .. GoogleKinds.All.Select(k => (IComponent)new FormSwitch(k, GoogleKinds.NameKey(k), Form, chosen.Contains(k), k == Kinds.Sleep ? "google.sleep_hint" : null)),
        ])
        {
            FormId = "dialog-form",
        });
}

/// <summary>"Trennen": keep the fetched values or move them to the bin. With the hub's client it also says that only this app forgets.</summary>
[Page(GoogleCard.Disconnect, Perms.Write)]
public sealed class GoogleDisconnectPage(DisconnectGoogle disconnect, ReadOutsideAccount account) : Page
{
    private bool _hub;

    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(account, new OutsideProviderInput(GoogleState.Provider));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        if (!result.Value.Connected) { c.Redirect("/quellen"); return; }
        _hub = result.Value.HubClient;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var result = await c.Run(disconnect, new GoogleDisconnect(form.Get("values") ?? ""));
        if (!result.Ok) return PageResult.From(result.Error!);
        return form.Get("values") == DisconnectGoogle.ToBin
            ? PageResult.Redirect("/quellen", "hint.google_binned", [("n", result.Value.Binned)], new HintAction(GoogleCard.Action + "?do=restore", "common.undo", Post: true))
            : PageResult.Redirect("/quellen", "hint.google_disconnected");
    }

    public override void Define(PageBody page) =>
        page.Title("google.disconnect").Place("/quellen").AddDialog(new FormDialog<bool>("google.disconnect", GoogleCard.Disconnect, "/quellen", _hub, hub =>
        [
            .. hub ? [new El(Tag.P, new T("outside.disconnect_hub"))] : (IComponent[])[],
            new ChoiceTiles("values", "google.values_question", Form,
                [new(DisconnectGoogle.Keep, "google.keep", "google.keep_line"), new(DisconnectGoogle.ToBin, "google.bin", "google.bin_line")], DisconnectGoogle.Keep),
        ])
        {
            SubmitKey = "google.disconnect",
            SubmitIcon = Ic.X,
            FormId = "dialog-form",
        });
}
