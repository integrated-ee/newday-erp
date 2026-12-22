using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Net.Http.Headers;
using NewDay.Contracts;
using NewDay.Host.Documents;
using NewDay.Host.Identity;
using NewDay.Host.Scheduling;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Platform;
using NewDay.ServiceDefaults;
using Npgsql;

namespace NewDay.Host;

/// <summary>
/// Builds the New Day web host. The host is country-neutral: the caller passes the modules,
/// including country packs, so only the composition root (NewDay.Server) names a country.
/// Nothing here needs Azure: storage, secrets and telemetry have local implementations, and the
/// database is optional: with a <c>newday</c> connection string the host registers the PostgreSQL
/// kernel as <see cref="IKernel"/>.
/// </summary>
public static partial class NewDayHost
{
    /// <summary>Connection string name of the tenant database (Aspire injects <c>ConnectionStrings__newday</c>).</summary>
    public const string DatabaseName = "newday";

    /// <summary>Creates a builder with service defaults, the module catalog and local platform services.</summary>
    /// <param name="args">Command-line arguments.</param>
    /// <param name="modules">
    /// The modules to install, in hook order; with a database, the identity module is added when the list has none. Each
    /// <see cref="IHostedModule"/> adds its services here, after the host's own.
    /// </param>
    /// <exception cref="ModuleCatalogException">The modules' registrations are inconsistent.</exception>
    /// <exception cref="InvalidOperationException">The token service is not configured for this environment (see <see cref="NewDayIdentity.AddNewDayIdentity"/>).</exception>
    public static WebApplicationBuilder CreateBuilder(string[] args, IEnumerable<IModule> modules)
    {
        var builder = WebApplication.CreateBuilder(args);
        builder.AddServiceDefaults();

        // Invite link keys never reach a log, ASP.NET Core's request logs included (#264, Q17).
        builder.Services.AddLogRedaction();

        // Identity comes with its store (#196): with a database, memberships, roles and permission sets change only
        // through the identity module's commands. Without one there is no token service, so no identity module either.
        // The demo source kind is declared only where the server takes demo data (docs/specs/demo-data.md 1.3).
        var demoData = DemoData.Allowed(builder.Environment, builder.Configuration);
        var installed = InstalledModules(modules, builder.Configuration.GetConnectionString(DatabaseName) is { Length: > 0 }, demoData);
        var catalog = ModuleCatalog.Build(installed);
        builder.Services.AddSingleton(catalog);
        builder.Services.AddNewDayContracts(catalog);
        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddSingleton(new DemoDataAllowance(demoData));
        builder.Services.AddSingleton<IDemoDataGate>(services => services.GetRequiredService<DemoDataAllowance>());

        // Storage:Provider chooses the blob store (Local by default); an unknown provider stops start-up here.
        builder.Services.AddSingleton(DocumentsHosting.BlobStore(builder.Configuration, builder.Environment.ContentRootPath));
        builder.Services.AddSingleton<ISecretStore, ConfigurationSecretStore>();

        var withDatabase = builder.Configuration.GetConnectionString(DatabaseName) is { Length: > 0 };
        if (builder.Configuration.GetConnectionString(DatabaseName) is { Length: > 0 } connectionString)
        {
            builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(connectionString));
            builder.Services.AddHealthChecks().AddCheck<PostgresHealthCheck>("postgres");

            // Locally the kernel migrates its tables on first use; a deployment migrates beforehand as the owner
            // role (NewDayDatabase.MigrateAsync) and runs with Database:MigrateOnStartup off.
            var migrate = MigratesOnStartup(builder.Configuration);
            // Read now, so a bad value stops the start here rather than at the kernel's first use (#430).
            var maxTransactionCatchUp = MaxTransactionCatchUp(builder.Configuration);
            // Personal data (#51): the subjects' keys live outside the tenant database (PersonalData:KeysConnectionString, by
            // default the database {tenant}_keys on the same server); erasure needs an erasure log, a folder backed up apart
            // from the database (PersonalData:ErasureLogDirectory); without one the kernel refuses to erase.
            // With migration off the key store is the migration job's: the server only checks it (spec migration-off decision 7).
            var keysConnectionString = KeysConnectionString(builder.Configuration, connectionString);
            var keys = PostgresPersonalDataKeyStore.Open(keysConnectionString, createOnFirstUse: migrate);
            if (!migrate)
            {
                // Before any hosted service starts, the database must be migrated (spec migration-off decisions 5 and 6).
                builder.Services.AddSingleton<IHostedService>(services => new DatabaseStartCheck(
                    services.GetRequiredService<NpgsqlDataSource>(),
                    keysConnectionString,
                    services.GetRequiredService<IHostEnvironment>(),
                    services.GetRequiredService<IConfiguration>(),
                    services.GetRequiredService<ILogger<DatabaseStartCheck>>()));
            }

            var erasureLog = ErasureLog(builder.Configuration);
            builder.Services.AddSingleton<IKernel>(services => new PostgresKernel(
                services.GetRequiredService<NpgsqlDataSource>(),
                catalog,
                new PostgresKernelOptions
                {
                    Time = services.GetRequiredService<TimeProvider>(),
                    MigrateOnFirstUse = migrate,
                    MaxTransactionCatchUp = maxTransactionCatchUp,
                    RecordSinks = [.. services.GetServices<IRecordCommitSink>()],
                    PersonalDataKeys = keys,
                    ErasureLog = erasureLog,
                    MaxSteps = builder.Configuration.GetValue(KernelMaxStepsKey, CommandPlan.DefaultMaxSteps),
                    MaxPlanFootprint = builder.Configuration.GetValue(KernelMaxPlanFootprintKey, CommandPlan.DefaultMaxPlanFootprint),
                    Logger = services.GetRequiredService<ILoggerFactory>().CreateLogger<PostgresKernel>(),
                }));
            builder.Services.AddHostedService<NewDay.Host.PersonalData.PersonalDataMaintenanceWorker>();

            // Reads of asynchronous read models catch up to the last commit first (ADR 0008 item 4).
            builder.Services.AddSingleton<IReadModelStore>(services => services.GetRequiredService<IKernel>() switch
            {
                PostgresKernel postgres => new CatchUpReadModelStore(postgres.ReadModels),
                IReadModelStore store => store,
                var other => throw new InvalidOperationException($"The registered kernel {other.GetType().Name} has no read models."),
            });

            // Runs due schedule occurrences as their principals (#38); stateless, so every replica may run one.
            builder.Services.AddHostedService<ScheduleWorker>();

            // A schedule whose latest occurrence was refused is a queue item (spec currencies §8 decision 8, #740), on hosts
            // where SchedulerModule is installed: it declares the list index the source pages (§8.9).
            if (catalog.ListIndexes.ContainsKey(ScheduleReadNames.OpenRefusals))
            {
                builder.Services.AddSingleton<IQueueSource>(_ => new ScheduleQueueSource(ErrorTexts.For(catalog)));
            }
        }

        // Browsers may call the API and the token service from the listed web app origins (bearer tokens, no cookies).
        var origins = builder.Configuration.GetSection(CorsOriginsKey).Get<string[]>() ?? [];
        if (origins.Length > 0)
        {
            builder.Services.AddCors(o => o.AddPolicy(CorsPolicy, p => p
                .WithOrigins(origins)
                .AllowAnyMethod()
                .AllowAnyHeader()
                .WithExposedHeaders(HeaderNames.WWWAuthenticate, HeaderNames.Location, HeaderNames.RetryAfter, ReadPaths.NextPageHeader, ReadPaths.QuerySummaryHeader)
                .SetPreflightMaxAge(TimeSpan.FromHours(1))));
        }

        builder.AddNewDayIdentity();

        // The slots of the large /mcp request gate (spec mcp-parity decision 5).
        McpLargeRequestGate.AddServices(builder.Services);

        // Modules bring their own services, workers and routes (#263): after the host's, before the caller's.
        HostedModules.AddServices(builder, installed, withDatabase);
        return builder;
    }

    /// <summary>
    /// The modules a server with these installs: with a database, the identity module is added when the list has none; it
    /// declares the demo source kind only where the server takes demo data. <see cref="ProjectionModes"/> builds its catalog
    /// from the same list.
    /// </summary>
    internal static List<IModule> InstalledModules(IEnumerable<IModule> modules, bool withDatabase, bool demoData)
    {
        var installed = modules?.Select(m => m is IdentityModule identity && identity.DemoData != demoData ? new IdentityModule(demoData) : m).ToList()
            ?? throw new ArgumentNullException(nameof(modules));
        if (withDatabase && !installed.Any(m => m is IdentityModule))
        {
            installed.Add(new IdentityModule(demoData));
        }

        return installed;
    }

    /// <summary>The subjects' key store: <see cref="KeysConnectionStringKey"/>, or the database <c>{tenant}_keys</c> on the same server.</summary>
    internal static string KeysConnectionString(IConfiguration configuration, string connectionString) =>
        configuration[KeysConnectionStringKey] is { Length: > 0 } configured ? configured : PostgresPersonalDataKeyStore.DefaultConnectionString(connectionString);

    /// <summary>The erasure log in <see cref="ErasureLogDirectoryKey"/>; null without one.</summary>
    internal static FilePersonalDataErasureLog? ErasureLog(IConfiguration configuration) =>
        configuration[ErasureLogDirectoryKey] is { Length: > 0 } directory ? new FilePersonalDataErasureLog(directory) : null;

    /// <summary>
    /// Configuration key of how long a server with <c>Database:MigrateOnStartup</c> off waits for an unreachable database
    /// before it fails to start outside Development and Testing, in seconds (default
    /// <see cref="DefaultStartWaitSeconds"/>; 0 checks once). A database that is reachable but not migrated fails at once
    /// (docs/specs/migration-off.md decision 5).
    /// </summary>
    public const string StartWaitSecondsKey = "Database:StartWaitSeconds";

    /// <summary>The default of <see cref="StartWaitSecondsKey"/>: the migration job's own wait.</summary>
    internal const int DefaultStartWaitSeconds = 180;

    /// <summary>Configuration key of the subjects' key store (spec personal-data decision 4); the database <c>{tenant}_keys</c> when empty.</summary>
    public const string KeysConnectionStringKey = "PersonalData:KeysConnectionString";

    /// <summary>
    /// Configuration key of the kernel's plan limit (most steps one plan may take, reactor follow-ups included); the UI
    /// metadata shows it as <c>limits.planMaxSteps</c> (docs/specs/operations-web.md OW59). Default
    /// <see cref="CommandPlan.DefaultMaxSteps"/>.
    /// </summary>
    public const string KernelMaxStepsKey = "Kernel:MaxSteps";

    /// <summary>
    /// Configuration key of the kernel's plan footprint limit (docs/specs/slice-4/period-close.md decision 17, #318): the
    /// most distinct names one plan may touch. Default <see cref="CommandPlan.DefaultMaxPlanFootprint"/>.
    /// </summary>
    public const string KernelMaxPlanFootprintKey = "Kernel:MaxPlanFootprint";

    /// <summary>Configuration key of the erasure log folder (spec personal-data decision 7); without one erasure is refused.</summary>
    public const string ErasureLogDirectoryKey = "PersonalData:ErasureLogDirectory";

    /// <summary>Configuration key of the web app origins allowed to call the server from a browser (a list).</summary>
    public const string CorsOriginsKey = "Cors:AllowedOrigins";

    // Not "newday-web": that is identity's own policy (origins of the web client's redirect URIs, ADR 0008
    // item 11). This one adds explicitly configured origins, for the API too, and works without identity.
    private const string CorsPolicy = "newday-configured-origins";

    /// <summary>
    /// Configuration key of the most empty transactions the kernel's migration (<c>NewDay.Server migrate</c>, and the
    /// server's own on startup) may run to move the database server's transaction counter past the transaction ids
    /// stored in the kernel's tables, as after a restore onto another server (#430). Default
    /// <see cref="KernelSchema.DefaultMaxTransactionCatchUp"/>; 0 never moves the counter; at most
    /// <see cref="KernelSchema.MaxTransactionCatchUpCeiling"/>.
    /// </summary>
    public const string MaxTransactionCatchUpKey = "Database:MaxTransactionCatchUp";

    /// <summary>The value of <see cref="MaxTransactionCatchUpKey"/>, or <see cref="KernelSchema.DefaultMaxTransactionCatchUp"/> when it is not set.</summary>
    /// <param name="configuration">The host's or the migration job's configuration.</param>
    /// <exception cref="InvalidOperationException">The setting is not a whole number from 0 to <see cref="KernelSchema.MaxTransactionCatchUpCeiling"/>.</exception>
    public static long MaxTransactionCatchUp(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        if (configuration[MaxTransactionCatchUpKey] is not { Length: > 0 } text)
        {
            return KernelSchema.DefaultMaxTransactionCatchUp;
        }

        return long.TryParse(text, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var value)
            && value <= KernelSchema.MaxTransactionCatchUpCeiling
            ? value
            : throw new InvalidOperationException(
                $"{MaxTransactionCatchUpKey} must be a whole number of empty transactions from 0 to {KernelSchema.MaxTransactionCatchUpCeiling.ToString(System.Globalization.CultureInfo.InvariantCulture)}, not '{text}'.");
    }

    /// <summary>
    /// <c>Database:MigrateOnStartup</c>: whether the server creates or upgrades tables itself (default true). Modules with
    /// tables of their own create them on startup when this is on (e.g. the e-invoicing poll leases).
    /// </summary>
    /// <param name="configuration">The host's configuration.</param>
    public static bool MigratesOnStartup(IConfiguration configuration) =>
        configuration.GetValue<bool?>("Database:MigrateOnStartup") ?? true;

    /// <summary>
    /// Adds authentication to the pipeline and maps the token service, the health endpoints, the generated REST and MCP
    /// surfaces, the service description at <c>/</c>, and then the routes of every <see cref="IHostedModule"/>.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// A module maps a route (method and template) the host or another module maps, or something replaced the host's
    /// redacting logger factory.
    /// </exception>
    /// <param name="app">The application.</param>
    public static WebApplication MapNewDay(this WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);
        LogRedaction.EnsureActive(app.Services);
        if (app.Configuration.GetSection(CorsOriginsKey).Get<string[]>() is { Length: > 0 })
        {
            // Before authentication and the token service, so preflights and token responses carry the headers.
            app.UseCors(CorsPolicy);
        }

        foreach (var notice in app.Services.GetRequiredService<ModuleCatalog>().Notices)
        {
            LogCatalogNotice(app.Logger, notice);
        }

        app.UseNewDayIdentity();
        app.MapDefaultEndpoints();
        app.MapNewDayContracts(McpLargeRequestGate.Configure).RequireNewDayAuthentication(app);
        app.MapGet("/", (ModuleCatalog catalog) => new ServiceDescription(
            "newday",
            catalog.Modules,
            catalog.CountryPacks.Select(p => p.Code).ToArray()));
        HostedModules.MapRoutes(app);
        return app;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Module catalog: {Notice}")]
    private static partial void LogCatalogNotice(ILogger logger, string notice);
}

/// <summary>What <c>GET /</c> returns.</summary>
/// <param name="Service">The service name.</param>
/// <param name="Modules">Installed module names.</param>
/// <param name="CountryPacks">Installed country pack codes.</param>
public sealed record ServiceDescription(string Service, IReadOnlyList<string> Modules, IReadOnlyList<string> CountryPacks);
