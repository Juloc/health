using System.Security.Cryptography;
using System.Text.Json;
using Base.Accounts;
using Base.Core;
using Base.Data;
using Base.Service;
using Base.Ui;
using Base.Web;
using Base.Web.Settings;
using Health.Entries;
using Health.GoogleHealth;
using Health.Import;
using Health.Medicines;
using Health.Sealing;
using Health.Sources;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Health;

/// <summary>
/// The app's own part of an app on 1.0: its definition (id, name, roles with their permissions, migrations) and the four calls of the base. Everything else (the data sources,
/// the accounts, the door, the guard, the headers, the texts and files) is the base's.
/// </summary>
public static class HealthHost
{
    public const string AppIdValue = "health";

    public static MigrationSet Migrations => MigrationSet.FromAssembly(typeof(HealthHost).Assembly, "health");

    /// <summary>The app's definition. The roles and their permissions are the one table of SEC-03; the role "admin" holds every permission and names none.</summary>
    public static BaseAppOptions Options => Definition(() => throw new InvalidOperationException("The app is not built."));

    // google: the client that tells which account a connect is for; it exists once the app is built
    private static BaseAppOptions Definition(Func<GoogleHealthClient> google) => new(AppIdValue, "Gesundheit", typeof(HealthHost).Assembly)
    {
        Migrations = [Migrations],
        // the one outside account: Google Health, four scopes that only read (Integrations/GoogleHealth)
        Outside = new OutsideOptions([GoogleProvider.Of(google)]),
        Description = new Localized("Your own health record: body values, training, routines and medicines, private by default", "Deine eigene Gesundheitsakte: Körperwerte, Training, Routinen und Medikamente, standardmäßig privat"),
        Icon = "activity",
        AppIcon = "health",          // the designed icon set of the family for the browser and the installed app; the same id as BaseAppIcon in Directory.Build.props
        AccentColor = "#1f1f1f",          // neutral, the same as --accent-color in Assets/app.css: the colours of the app are those of the kinds
        // the menu: Heute (the start page), Verlauf (the weight first), Training and Medikamente, and the settings at the foot (and in the person menu)
        Places =
        [
            new("/", "nav.today", "activity", Perms.Read, Also: ["/routines"]),
            new("/history", "nav.history", "list", Perms.Read, Also: ["/kind"]),
            new("/training", "nav.training", "flame", Perms.Read),
            new("/medikamente", "nav.medicines", "pill", Perms.Read),
            new("/settings", "settings.title", "sliders", Permissions.Session, Foot: true),
            // where the values come from: an area of the settings, not a place of the bar
            new("/quellen", "sources.title", "upload", Perms.Read, SettingsGroup: "settings.group.person", SubKey: "sources.sub"),
        ],
        // the one table of SEC-03. The administrator holds every permission for the person they are, and the services name the owner of every row, so no role reads the rows of another person (docs/PLAN.md, "Privacy")
        // the person's own settings of this app (OPS-03): the kind chosen last on Verlauf
        Settings =
        [
            new(HistoryPage.Setting, SettingScope.Person, v => v.ValueKind == JsonValueKind.String && Kinds.Find(v.GetString()) is { } kind ? JsonSerializer.Serialize(kind.Key) : null),
        ],
        Roles =
        [
            new(Roles.Admin, new Localized("Administrator", "Administration")),
            new("member", new Localized("Member", "Mitglied"), [Perms.Read, Perms.Write]),
        ],
    };

    /// <summary>
    /// Makes the app. The connection string comes from the setting BASE_DB. <paramref name="configure"/> lets a test change the host (for example the test server); <paramref name="options"/> lets it
    /// change the app's definition (a place of the menu that only some roles may open).
    /// </summary>
    public static WebApplication Build(string[] args, Action<WebApplicationBuilder>? configure = null, Func<BaseAppOptions, BaseAppOptions>? options = null)
    {
        var builder = WebApplication.CreateSlimBuilder(args);
        configure?.Invoke(builder);
        // before anything is added or written: does the key of the data folder open what the database holds?
        var cfg = builder.Configuration;
        var found = KeyFit.Look(cfg["BASE_DB"] is { Length: > 0 } given ? given : BaseApp.DefaultConnection, cfg["BASE_DB_PASSWORD_FILE"],
            new SecretBox(KeyToLookWith(cfg["BASE_SECRET_KEY"], cfg["BASE_DATA"] ?? "data")));
        if (!found.Fits) return WrongKeyApp.Build(builder, found);
        WebApplication? built = null;
        var own = Definition(() => built!.Services.GetRequiredService<GoogleHealthClient>());
        var definition = options is null ? own : options(own);
        builder.AddBase(definition);
        builder.Services.AddSingleton<RowSeal>();          // values, notes, medicines and goals are sealed in the database (Data/Sealing)
        builder.Services.AddSingleton<SealOldRows>();
        builder.Services.AddBinPurge("entries");          // what stays in the bin for more than 30 days goes (decision 484)
        builder.Services.AddBinPurge("routines");         // a routine takes its ticks with it
        builder.Services.AddBinPurge("workouts");
        builder.Services.AddBinPurge("medicines");        // a medicine takes its intakes with it
        builder.Services.AddSingleton<IntakeReminderRound>();
        builder.Services.AddHostedService<IntakeReminderWorker>();
        builder.Services.AddSingleton(new ImportFiles(Path.Combine(builder.Configuration["BASE_DATA"] ?? "data", "imports")));
        builder.Services.AddSingleton(new ImportLimits());
        builder.Services.AddSingleton<ImportUploads>();
        builder.Services.AddSingleton<ImportRound>();
        builder.Services.AddHostedService<ImportWorker>();
        builder.Services.TryAddSingleton(_ => GoogleHealthTransport.Create());          // a test registers its own first
        builder.Services.TryAddSingleton(new GoogleHealthLimits());
        builder.Services.AddSingleton<GoogleHealthClient>();
        builder.Services.AddSingleton<GoogleSignal>();
        builder.Services.AddSingleton<GoogleSyncRound>();
        builder.Services.AddHostedService<GoogleSyncWorker>();
        var app = built = builder.Build();
        app.UseBase();
        // an export file is far larger than the form reader takes by itself: that limit is raised for the one address that takes it (its page's MaxBody still cuts the request off)
        app.Use(UploadPage.FormLimit);
        app.MapBase();
        return app;
    }

    /// <summary>
    /// The key the look at the start uses. The base makes a missing key file, which is right for a new installation and wrong for sealed data whose file is gone: a new file would stand where the lost one belongs, and the next
    /// backup would keep it. So a missing file is not made here: a throwaway key opens nothing, sealed data then does not fit, and without sealed data the base makes the file as always.
    /// </summary>
    private static string KeyToLookWith(string? given, string folder) =>
        string.IsNullOrWhiteSpace(given) && !File.Exists(Path.Combine(folder, SecretBox.KeyFileName))
            ? Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
            : SecretBox.ResolveKey(given, folder);

    /// <summary>
    /// Brings the schema up to date, writes the setup code to the log while there is no account, seals the rows that are still plain, then starts. With a key that does not fit the data it changes nothing and serves the one page that says so.
    /// </summary>
    public static async Task StartAsync(WebApplication app)
    {
        if (app.Services.GetService<KeyFit>() is { } wrong)
            app.Logger.LogError("The key of the data folder does not fit the database: {Unreadable} of {Sample} sealed rows looked at cannot be opened. Nothing is changed. Put the secret.key of this database into the data folder and start again.", wrong.Unreadable, wrong.Sample);
        else
        {
            await app.StartBaseAsync();
            await app.Services.GetRequiredService<SealOldRows>().RunAsync();
        }
        await app.StartAsync();
    }
}

public static class HealthProgram
{
    public static async Task Main(string[] args)
    {
        var app = HealthHost.Build(args);
        await HealthHost.StartAsync(app);
        await app.WaitForShutdownAsync();
    }
}
