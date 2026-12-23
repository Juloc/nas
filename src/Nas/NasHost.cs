using Base.Accounts;
using Base.Core;
using Base.Data;
using Base.Service;
using Base.Ui;
using Base.Web;
using Base.Web.Settings;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Nas.Backup;
using Nas.Wake;

namespace Nas;

/// <summary>
/// The start app's own part of an app on 1.0: its definition (id, name, roles with their permissions, migrations) and the four calls of the base. Everything else (the data sources,
/// the accounts, the door, the guard, the headers, the texts and files) is the base's.
/// </summary>
public static class NasHost
{
    public const string AppIdValue = "nas";

    public static MigrationSet Migrations => MigrationSet.FromAssembly(typeof(NasHost).Assembly, "nas");

    /// <summary>
    /// The app's definition. The roles and their permissions are the one table of SEC-03; the role "admin" holds every permission and names none.
    /// The app has no page of its own besides the base's standard settings forms (the areas "NAS" and "Zugang"); the pages Übersicht, Zeitfenster, Weckregeln and Verlauf wait for the owner's yes.
    /// </summary>
    public static BaseAppOptions Options => new(AppIdValue, "NAS", typeof(NasHost).Assembly)
    {
        Migrations = [Migrations],
        Description = new Localized("Keeps the NAS asleep until someone needs it, and wakes it on request.", "Hält das NAS im Schlaf, bis jemand es braucht, und weckt es auf Anfrage."),
        Icon = "database",
        Start = "/settings",
        Places =
        [
            new("/settings", "settings.title", "sliders", Permissions.Session, Foot: true) { NotInSettingsMenu = true },
            // the two settings areas of the app (decision 422): where the NAS is, and the account the app uses on it; an administrator only
            new(NasPlacePage.Address, "settings.nas", "database", BasePermissions.Settings, SettingsGroup: "settings.group.app", SubKey: "settings.nas_sub"),
            new(NasAccessPage.Address, "settings.nas_access", "key", BasePermissions.Settings, SettingsGroup: "settings.group.app", SubKey: "settings.nas_access_sub"),
            new(NasWindowsPage.Address, "settings.nas_windows", "clock", BasePermissions.Settings, SettingsGroup: "settings.group.app", SubKey: "settings.nas_windows_sub"),
            new(NasRulesPage.Address, "settings.nas_rules", "shield", BasePermissions.Settings, SettingsGroup: "settings.group.app", SubKey: "settings.nas_rules_sub"),
            new(NasHistoryPage.Address, "settings.nas_history", "list", BasePermissions.Settings, SettingsGroup: "settings.group.app", SubKey: "settings.nas_history_sub"),
        ],
        Roles = [new(Roles.Admin, new Localized("Administrator", "Administration"))],
        // other apps connect to this one (CONTRACT-03): Files, Paper and Jularr ask for the status and for leases, the hub's AI for the tool door; the door checks the key and its scope (SEC-07)
        Connect = new ConnectOptions
        {
            Scopes = [new(NasDoor.StatusScope, "connect.scope.nas_status"), new(NasDoor.WakeScope, "connect.scope.nas_wake"), new(NasDoor.BackupScope, "connect.scope.nas_backup"), ConnectScope.Tools],
        },
        Doors = [NasDoor.Door],
        // this app asks the hub for the right to send requests to the host agent (the waker, PLAN 5) and to read the machines it can ask
        HubScopes = [HubRights.Agent, HubRights.Hosts],
        // the widget "NAS" for the desk and a phone's home (SHELL-04): Pages/Widgets/NasWidget.cs
        Widgets = [new("nas", new Localized("NAS", "NAS"), [WidgetSize.Small, WidgetSize.Wide], NasWidget.Address, BasePermissions.Settings)],
        Embeddable = true,                // JulOS shows NAS as a window of its desktop (SHELL-04): frame-ancestors only the linked hub
    };

    /// <summary>
    /// Makes the app. The connection string comes from the setting BASE_DB. <paramref name="configure"/> lets a test change the host (for example the test server); <paramref name="options"/> lets it
    /// change the app's definition.
    /// </summary>
    public static WebApplication Build(string[] args, Action<WebApplicationBuilder>? configure = null, Func<BaseAppOptions, BaseAppOptions>? options = null)
    {
        var builder = WebApplication.CreateSlimBuilder(args);
        configure?.Invoke(builder);
        var definition = options is null ? Options : options(Options);
        builder.Services.AddSingleton<NasStore>();
        builder.Services.TryAddSingleton<NasAdapters>();          // TryAdd: a test registers its own before (a fake DSM, a fake probe)
        builder.Services.AddSingleton<ICycleStore, PgCycleStore>();
        builder.Services.TryAddSingleton<IHubLinkSource, HubLinkSource>();
        builder.Services.TryAddSingleton(_ => JulosHttp.Create());
        builder.Services.TryAddSingleton<IJulosHosts, JulosHosts>();          // TryAdd: a test registers its own before
        builder.Services.TryAddSingleton<IWaker, JulosAgentWaker>();      // asks the JulOS host agent through the hub; without the hub, the machine, the person or the target it wakes nothing and says "kein Wecker eingerichtet"
        builder.Services.AddSingleton<INoticeStore, PgNoticeStore>();
        builder.Services.TryAddSingleton<INoticeSender, BellNoticeSender>();          // TryAdd: a test registers its own before
        builder.Services.AddSingleton<NasNotices>();
        builder.Services.AddSingleton(sp => new NasCycle(sp.GetRequiredService<ICycleStore>(), sp.GetRequiredService<NasAdapters>(), sp.GetRequiredService<TimeProvider>(), () => sp.GetRequiredService<Zones>().Default, sp.GetRequiredService<NasNotices>()));
        builder.Services.AddSingleton<WakeSignal>();
        builder.Services.AddSingleton(sp => new LeaseDesk(sp.GetRequiredService<Npgsql.NpgsqlDataSource>(), sp.GetRequiredService<NasAdapters>(), sp.GetRequiredService<IWaker>(), sp.GetRequiredService<WakeSignal>(), sp.GetRequiredService<TimeProvider>(), () => sp.GetRequiredService<Zones>().Default, sp.GetRequiredService<NasNotices>()));
        builder.Services.TryAddSingleton<IHostKeyReader, SshNetHostKeyReader>();          // reads the NAS's SSH host key for the backup target (decision 27); a test registers a fake before
        builder.Services.AddSingleton<BackupDesk>();
        builder.Services.AddHostedService<NasLoop>();
        builder.AddBase(definition);
        var app = builder.Build();
        app.UseBase();
        app.MapBase();
        app.MapNasDoor();
        return app;
    }

    /// <summary>Brings the schema up to date, writes the setup code to the log while there is no account, then starts.</summary>
    public static async Task StartAsync(WebApplication app)
    {
        await app.StartBaseAsync();
        await app.StartAsync();
    }
}

public static class NasProgram
{
    public static async Task Main(string[] args)
    {
        // two helpers for scripts/measure.sh, throwaway data only: a person with a real password hash and known one-time codes, and the code of the moment for a made-up secret
        if (args is ["seed-person", var name, var password, var secret, var recoveryPrefix, var count]) { await NasTools.SeedPersonAsync(name, password, secret, recoveryPrefix, int.Parse(count)); return; }
        if (args is ["code", var key]) { Console.WriteLine(NasTools.CodeNow(key)); return; }

        var app = NasHost.Build(args);
        await NasHost.StartAsync(app);
        await app.WaitForShutdownAsync();
    }
}

/// <summary>
/// What scripts/measure.sh needs to sign in for real: a person whose password is hashed by the base's own hasher, a made-up authenticator secret, and many one-time recovery
/// codes (a code of the app works once per 30 seconds, so a measurement of twenty sign-ins could not use it). Never a real person: the values come from the script.
/// </summary>
internal static class NasTools
{
    public static async Task SeedPersonAsync(string name, string password, string secret, string recoveryPrefix, int count)
    {
        var app = NasHost.Build([]);
        await app.StartBaseAsync();
        var users = app.Services.GetRequiredService<UserStore>();
        var hasher = app.Services.GetRequiredService<PasswordHasher>();
        var codes = Enumerable.Range(1, count).Select(i => RecoveryCodes.Hash($"{recoveryPrefix}-{i:0000}"));
        await users.CreateAsync(name, await hasher.HashAsync(password), secret, confirmed: true, codes, [Roles.Admin], replacePending: false);
    }

    public static string CodeNow(string secret) => Totp.Hotp(Base32.Decode(secret), TimeProvider.System.GetUtcNow().ToUnixTimeSeconds() / Totp.StepSeconds);
}
