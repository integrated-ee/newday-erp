using Microsoft.Extensions.DependencyInjection.Extensions;
using NewDay.Host;
using NewDay.Host.Identity;
using NewDay.Kernel;
using NewDay.Localization.EE;
using NewDay.Localization.EU;
using NewDay.Modules.Contracts;
using NewDay.Modules.EInvoicing;
using NewDay.Modules.Finance;
using NewDay.Modules.Ledger;
using NewDay.Modules.Planning;
using NewDay.Modules.SalesAssistant;
using Npgsql;

namespace NewDay.Server;

/// <summary>
/// The server as Program.cs runs it: the shipped modules (<see cref="Distribution"/>), the demo company
/// seed and the mapped surfaces. Public so the end-to-end host (tools/NewDay.E2EHost) runs exactly the
/// server that ships, on a throwaway database.
/// </summary>
public static partial class ServerApp
{
    /// <summary>Builds the server.</summary>
    /// <param name="args">Command-line arguments (configuration overrides such as <c>--urls</c>).</param>
    /// <param name="timeProvider">
    /// The clock the kernel commits with; null for <see cref="TimeProvider.System"/>. Only code can pass one (the demo data
    /// generator's embedded host, docs/specs/demo-data.md 2.3); no configuration key changes it (DD27).
    /// </param>
    /// <param name="additional">Trusted modules built into the program besides the shipped ones, after them in hook order; null for none.</param>
    /// <exception cref="InvalidOperationException">A setting is wrong, or a channel of <see cref="EInvoiceRequiredChannels.Key"/> has no connection that counts.</exception>
    public static WebApplication Build(string[] args, TimeProvider? timeProvider = null, IReadOnlyList<IModule>? additional = null)
    {
        var builder = NewDayHost.CreateBuilder(args, Modules(additional));
        if (timeProvider is not null)
        {
            builder.Services.RemoveAll<TimeProvider>();
            builder.Services.AddSingleton(timeProvider);
        }

        builder.Services.AddHostedService<DemoCompanySeed>();

        // The Estonian e-invoice operator's local stand-in (decision: in Development unless EInvoicing:UseLocalOperator=false,
        // elsewhere only with EInvoicing:UseLocalOperator=true, which aspire run sets): no network, no credentials. Elsewhere no channel is
        // registered until the real operator connection exists, and the e-invoicing worker says so in the log.
        if (UsesLocalOperator(builder.Environment, builder.Configuration))
        {
            builder.Services.AddSingleton<IEInvoiceChannel>(_ => LocalOperator());
        }

        // The scheduled rate import fetches from the configured sources (spec X57): the real ECB feed with
        // ExchangeRates:Ecb:Url, fixed local rates only in Development or with ExchangeRates:UseFixed. Checked now, so a
        // missing or malformed setting stops startup instead of failing every night.
        _ = Distribution.ExchangeRateSources(builder.Configuration, () => new HttpClient(), builder.Environment);
        builder.Services.AddHttpClient(nameof(ExchangeRateImportInput), http =>
        {
            http.Timeout = TimeSpan.FromSeconds(30);
            http.MaxResponseContentBufferSize = EcbExchangeRateSource.MaxDocumentBytes;
        });
        builder.Services.AddSingleton<IScheduledInput>(services =>
        {
            var factory = services.GetRequiredService<IHttpClientFactory>();
            return new ExchangeRateImportInput(Distribution.ExchangeRateSources(
                services.GetRequiredService<IConfiguration>(),
                () => factory.CreateClient(nameof(ExchangeRateImportInput)),
                services.GetRequiredService<IHostEnvironment>()));
        });
        // The filing worker submits electronic tax filings through these (spec slice-3/tax-returns K56): only the local
        // fake of the tax authority's channel, in Development and Testing or with TaxFiling:UseLocalAuthority.
        foreach (var channel in Distribution.TaxFilingChannels(builder.Configuration, builder.Environment))
        {
            builder.Services.AddSingleton(channel);
        }

        builder.Services.AddSingleton<IScheduledInput, RecurringJournalInput>();
        // Scheduled contract billing (spec contracts C32, §9): the billing date is the occurrence's date; a run over all
        // contracts is pre-checked by simulation through the kernel, so a refused contract is left out and recorded.
        builder.Services.AddSingleton<IScheduledInput>(services => new ContractBillingInput(() => services.GetRequiredService<IKernel>()));
        // Scheduled proposal sets (spec planning P3, erratum PE40): the plan of the step's scope read on the occurrence's
        // date over committed state, with the company's decision rules; no I/O beyond the kernel.
        builder.Services.AddSingleton<IScheduledInput>(services => new PlanningProposalsInput(request => PlanningReadScope(services, request)));
        // The daily follow-up list (spec sales-assistant decision 12): the signals of the occurrence's date over committed
        // state and read models, with the company's binding of follow-up.signals; the same read scope as the plan's.
        builder.Services.AddSingleton<IScheduledInput>(services => new FollowUpRecordInput(request => PlanningReadScope(services, request)));

        var app = builder.Build();
        try
        {
            // Mapping first: it proves that the log is redacted before the check writes to it. It starts nothing.
            app.MapNewDay();
            CheckRequiredChannels(app);
            return app;
        }
        catch
        {
            DisposeRefused(app);
            throw;
        }
    }

    /// <summary>
    /// Disposes a server that is not going to start, which also writes out what the console logger still holds: the line with
    /// the connected channels. A failure here is dropped, so that the reason of the refusal is what the caller sees.
    /// </summary>
    private static void DisposeRefused(WebApplication app)
    {
        try
        {
            ((IDisposable)app).Dispose();
        }
        catch (Exception)
        {
            // The caller rethrows why the server does not start.
        }
    }

    /// <summary>
    /// Logs the required and the connected e-invoice channels, and throws when a required one has no connection that counts
    /// (docs/specs/e-invoice-channel-seams.md, decision 37). Here and not in a hosted service: nothing of the server has
    /// started, whatever a module registers and in which order. Calls no channel.
    /// </summary>
    private static void CheckRequiredChannels(WebApplication app)
    {
        var required = EInvoiceRequiredChannels.From(app.Configuration);
        IEInvoiceChannel[] channels = [.. app.Services.GetServices<IEInvoiceChannel>()];
        var requiredText = required.Count == 0 ? "none" : string.Join(", ", required);
        var connectedText = channels.Length == 0 ? "none" : string.Join(", ", channels.Select(c => $"{c.Code} ({c.Environment})"));
        var logger = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(ServerApp));
        LogChannels(logger, EInvoiceRequiredChannels.Key, requiredText, connectedText);
        EInvoiceRequiredChannels.CheckStart(required, channels, app.Configuration.GetValue<bool?>(EInvoiceLiveGuard.AllowLiveKey) ?? false);
    }

    [LoggerMessage(EventId = 5714, Level = LogLevel.Information, Message = "Required e-invoice channels ({Setting}): {Required}. Connected: {Connected}.")]
    private static partial void LogChannels(ILogger logger, string setting, string required, string connected);

    /// <summary>
    /// Everything the server's program does, for this program and for a hoster's own with additional modules
    /// (docs/specs/e-invoice-channel-seams.md, decisions 35 and 36): <c>migrate</c>, <c>check-new-projections</c>,
    /// <c>rebuild-projections</c>, and otherwise the server until it is stopped.
    /// </summary>
    /// <param name="args">Command-line arguments; the first may name one of the modes.</param>
    /// <param name="additional">Trusted modules built into the program besides the shipped ones, after them in hook order; null for none.</param>
    public static async Task RunAsync(string[] args, IReadOnlyList<IModule>? additional = null)
    {
        ArgumentNullException.ThrowIfNull(args);
        if (args is ["migrate", ..])
        {
            await MigrateAsync(args[1..], Modules(additional)).ConfigureAwait(false);
            return;
        }

        // `check-new-projections` and `rebuild-projections` (#826, see ProjectionModes): whether starting this version would
        // build a projection the old server does not keep, which a release asks before it lets the two run side by side, and
        // the rebuild an operator runs by hand. Both sign in as the server's role (ConnectionStrings:newday).
        if (args is [ProjectionModes.Check or ProjectionModes.Rebuild, ..])
        {
            var configuration = new ConfigurationBuilder().AddEnvironmentVariables().AddCommandLine(args[1..]).Build();
            Environment.ExitCode = await ProjectionModes.RunAsync(args[0], configuration, Modules(additional), Console.Out, Console.Error).ConfigureAwait(false);
            return;
        }

        var app = Build(args, additional: additional);
        await app.RunAsync().ConfigureAwait(false);
    }

    /// <summary>
    /// <c>migrate</c>: the deployment step that runs as the database owner before the server starts (the dev environment's
    /// <c>migrate</c> job). It needs ConnectionStrings:newday (the owner) and, to create or update the role the server runs as,
    /// Database:AppRole and Secrets:db-app-password. The personal-data key store is migrated too: Migrate:KeysConnectionString
    /// is the owner's connection to the key database (the job's own key, never the server's PersonalData:KeysConnectionString,
    /// which signs in as the app role); empty means {database}_keys on the owner's server (docs/specs/migration-off.md decision
    /// 7). Database:MaxTransactionCatchUp limits how far the kernel's migration moves the database server's transaction counter
    /// after a restore onto another server (#430). No module is asked for its services: the job has none of their settings.
    /// It refuses first of all when no module of this build connects a channel of EInvoicing:RequiredChannels
    /// (docs/specs/e-invoice-channel-seams.md decision 37), so a wrong image never changes the schema.
    /// </summary>
    private static async Task MigrateAsync(string[] args, IReadOnlyList<IModule> modules)
    {
        var configuration = new ConfigurationBuilder()
            .AddEnvironmentVariables()
            .AddCommandLine(args)
            .Build();
        EInvoiceRequiredChannels.CheckBuild(EInvoiceRequiredChannels.From(configuration), modules);
        var connectionString = configuration.GetConnectionString(NewDayHost.DatabaseName)
            ?? throw new InvalidOperationException($"migrate needs ConnectionStrings:{NewDayHost.DatabaseName} (the owner role).");
        DatabaseAppRole? appRole = configuration["Database:AppRole"] is { Length: > 0 } role
            ? new DatabaseAppRole(role, configuration["Secrets:db-app-password"]
                ?? throw new InvalidOperationException("migrate needs Secrets:db-app-password for Database:AppRole."))
            : null;
        var keysConnectionString = configuration["Migrate:KeysConnectionString"] is { Length: > 0 } keys ? keys : null;
        if (keysConnectionString is not null && string.IsNullOrEmpty(new NpgsqlConnectionStringBuilder(keysConnectionString).Username))
        {
            throw new InvalidOperationException("migrate refuses: Migrate:KeysConnectionString names no user; name the owner role explicitly.");
        }

        if (keysConnectionString is not null
            && configuration["Database:AppRole"] is { Length: > 0 } appRoleName
            && string.Equals(new NpgsqlConnectionStringBuilder(keysConnectionString).Username, appRoleName, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                "migrate refuses: Migrate:KeysConnectionString signs in as Database:AppRole. It must be the owner's connection to the key database (the server's PersonalData:KeysConnectionString is the app role's).");
        }

        var maxTransactionCatchUp = NewDayHost.MaxTransactionCatchUp(configuration);
        await using var owner = NpgsqlDataSource.Create(connectionString);

        await NewDayDatabase.WaitUntilReachableAsync(owner, Console.Out).ConfigureAwait(false);
        await NewDayDatabase.MigrateAsync(owner, appRole, keysConnectionString, maxTransactionCatchUp).ConfigureAwait(false);
        Console.WriteLine(appRole is null ? "Migrated." : $"Migrated; role {appRole.Name} is up to date.");
    }

    /// <summary>The shipped modules, then the additional ones.</summary>
    private static IReadOnlyList<IModule> Modules(IReadOnlyList<IModule>? additional) => [.. Distribution.Modules(), .. additional ?? []];

    /// <summary>
    /// The read scope of a scheduled occurrence's company for <see cref="PlanningProposalsInput"/> and
    /// <see cref="FollowUpRecordInput"/>: the kernel's committed
    /// state, its read models and history, the company's decision rules, and the occurrence's date as today.
    /// </summary>
    private static ReadScope PlanningReadScope(IServiceProvider services, ScheduledInputRequest request)
    {
        var kernel = services.GetRequiredService<IKernel>();
        var catalog = services.GetRequiredService<ModuleCatalog>();
        var state = services.GetService<IStateStore>() ?? (IStateStore)kernel;
        var readModels = services.GetService<IReadModelStore>() ?? (IReadModelStore)kernel;
        var history = services.GetService<IKernelHistory>() ?? (IKernelHistory)kernel;
        return new ReadScope(request.Context.Tenant, request.Context.Company, state, readModels, new ExplainService(catalog, history))
        {
            Today = request.OccurrenceDate,
            Reader = request.Context.Actor,
            Services = services,
            Committed = kernel as ICommittedReads ?? state as ICommittedReads,
            Rules = ReadSideRules.For(catalog, state, request.Context),
        };
    }

    /// <summary>Configuration key that turns the local e-invoice operator on outside Development, or off in it.</summary>
    public const string UseLocalOperatorKey = "EInvoicing:UseLocalOperator";

    /// <summary>
    /// Whether the local e-invoice operator stands in for the real one: what <see cref="UseLocalOperatorKey"/> says, and
    /// without it only in Development. A developer turns it off to talk to an operator's test service (spec
    /// e-invoice-channel-seams, decision 4).
    /// </summary>
    /// <param name="environment">The host environment.</param>
    /// <param name="configuration">The configuration.</param>
    public static bool UsesLocalOperator(IHostEnvironment environment, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(environment);
        ArgumentNullException.ThrowIfNull(configuration);
        return configuration.GetValue<bool?>(UseLocalOperatorKey) ?? environment.IsDevelopment();
    }

    /// <summary>The local operator with the demo company and its demo customers in the receiver register, so a posted demo invoice goes out.</summary>
    private static LocalOperatorChannel LocalOperator()
    {
        var channel = new LocalOperatorChannel();
        channel.RegisterReceiver("12345678");
        foreach (var customer in EstonianDemoCompany.Customers(DevTenant.DemoCompanyId))
        {
            channel.RegisterReceiver(customer.RegistrationNumber);
        }

        return channel;
    }
}
