using System.Text.Json;
using Base.Accounts;
using Base.Core;
using Base.Data;
using Base.Service;
using Base.Ui;
using Base.Web;
using Base.Web.Settings;
using Health.Entries;
using Health.Import;
using Health.Medicines;
using Health.Sources;
using Microsoft.AspNetCore.Http.Features;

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
    public static BaseAppOptions Options => new(AppIdValue, "Gesundheit", typeof(HealthHost).Assembly)
    {
        Migrations = [Migrations],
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

    /// <summary>The one demo right the start app may grant to a connected app (CONTRACT-03), behind the flag <see cref="ConnectDemoFlag"/>: it shows how an app declares its scopes; nothing in the start app reads what it allows.</summary>
    public static ConnectOptions ConnectDemo => new() { Scopes = [new("demo.read", "connect.scope.demo")] };

    /// <summary>The command-line flag that makes the start app offer connect with <see cref="ConnectDemo"/>. Off by default: without it <c>/connect</c> and <c>/api/connect/…</c> are not there.</summary>
    public const string ConnectDemoFlag = "--connect-demo";

    /// <summary>
    /// Makes the app. The connection string comes from the setting BASE_DB. <paramref name="configure"/> lets a test change the host (for example the test server); <paramref name="options"/> lets it
    /// change the app's definition (a place of the menu that only some roles may open).
    /// </summary>
    public static WebApplication Build(string[] args, Action<WebApplicationBuilder>? configure = null, Func<BaseAppOptions, BaseAppOptions>? options = null)
    {
        var builder = WebApplication.CreateSlimBuilder(args);
        configure?.Invoke(builder);
        var definition = options is null ? Options : options(Options);
        if (args.Contains(ConnectDemoFlag)) definition = definition with { Connect = ConnectDemo };
        builder.AddBase(definition);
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
        var app = builder.Build();
        app.UseBase();
        // an export file is far larger than the form reader takes by itself: that limit is raised for the one address that takes it (its page's MaxBody still cuts the request off)
        app.Use(UploadPage.FormLimit);
        app.MapBase();
        return app;
    }

    /// <summary>Brings the schema up to date, writes the setup code to the log while there is no account, then starts.</summary>
    public static async Task StartAsync(WebApplication app)
    {
        await app.StartBaseAsync();
        await app.StartAsync();
    }
}

public static class HealthProgram
{
    public static async Task Main(string[] args)
    {
        // two helpers for scripts/measure.sh, throwaway data only: a person with a real password hash and known one-time codes, and the code of the moment for a made-up secret
        if (args is ["seed-person", var name, var password, var secret, var recoveryPrefix, var count]) { await HealthTools.SeedPersonAsync(name, password, secret, recoveryPrefix, int.Parse(count)); return; }
        if (args is ["code", var key]) { Console.WriteLine(HealthTools.CodeNow(key)); return; }

        var app = HealthHost.Build(args);
        await HealthHost.StartAsync(app);
        await app.WaitForShutdownAsync();
    }
}

/// <summary>
/// What scripts/measure.sh needs to sign in for real: a person whose password is hashed by the base's own hasher, a made-up authenticator secret, and many one-time recovery
/// codes (a code of the app works once per 30 seconds, so a measurement of twenty sign-ins could not use it). Never a real person: the values come from the script.
/// </summary>
internal static class HealthTools
{
    public static async Task SeedPersonAsync(string name, string password, string secret, string recoveryPrefix, int count)
    {
        var app = HealthHost.Build([]);
        await app.StartBaseAsync();
        var users = app.Services.GetRequiredService<UserStore>();
        var hasher = app.Services.GetRequiredService<PasswordHasher>();
        var codes = Enumerable.Range(1, count).Select(i => RecoveryCodes.Hash($"{recoveryPrefix}-{i:0000}"));
        await users.CreateAsync(name, await hasher.HashAsync(password), secret, confirmed: true, codes, [Roles.Admin], replacePending: false);
    }

    public static string CodeNow(string secret) => Totp.Hotp(Base32.Decode(secret), TimeProvider.System.GetUtcNow().ToUnixTimeSeconds() / Totp.StepSeconds);
}
