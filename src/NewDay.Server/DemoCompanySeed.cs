using NewDay.Host;
using NewDay.Host.Identity;
using NewDay.Kernel;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;

namespace NewDay.Server;

/// <summary>
/// Seeds the Estonian demo company of the dev tenant, so <c>accountant@dev</c> can work in it: the
/// company, its current fiscal year and the Estonian pack, then three customers and a USD rate (R1), two vendors (P59)
/// and their VAT treatments (vat-from-item open question 13), through the kernel like any other plan. The party plans run
/// as admin@dev, a person, because only a person puts a VAT treatment in effect (vat-treatment-person-only decision 11).
/// Runs where <see cref="Enabled"/> says (Development and
/// Testing; Staging only with <c>Seed:DemoData=true</c>) and the kernel is configured. On a later start in the same year the plan is a
/// duplicate; in a later year the company exists, and the seed opens the fiscal years since, so the
/// demo company can post on today's date.
/// </summary>
internal sealed partial class DemoCompanySeed(
    IServiceProvider services,
    IConfiguration configuration,
    IHostEnvironment environment,
    TimeProvider time,
    ILogger<DemoCompanySeed> logger) : BackgroundService
{
    /// <summary>How many years back the seed looks for the last open fiscal year.</summary>
    private const int MaxYearsBack = 10;

    private const int Attempts = 5;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!(services.GetService<DemoDataAllowance>()?.Allowed ?? Enabled(environment, configuration)) || services.GetService<IKernel>() is not { } kernel)
        {
            return;
        }

        var context = SeedContext();
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await SeedAsync(kernel, context, time.GetUtcNow().Year, stoppingToken).ConfigureAwait(false);
                return;
            }
            catch (Exception e) when (e is not OperationCanceledException && attempt < Attempts)
            {
                // The database may still be starting (plain dotnet run without Aspire); try again shortly.
                LogRetry(logger, attempt, e);
                await Task.Delay(TimeSpan.FromSeconds(2 * attempt), time, stoppingToken).ConfigureAwait(false);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                // A dev convenience must not stop the server; the log says why it did not seed.
                LogFailed(logger, e);
                return;
            }
        }
    }

    /// <summary>
    /// Whether to seed the demo company: in Development and Testing while the dev tenant is seeded
    /// (<c>Identity:SeedDevTenant</c>, on by default there); in Staging (dev Azure) only with
    /// <c>Seed:DemoData=true</c>; never in Production or any other environment (ADR 0008 item 9).
    /// </summary>
    internal static bool Enabled(IHostEnvironment environment, IConfiguration configuration) => DemoData.Allowed(environment, configuration);

    /// <summary>Whether to add the demo customers and USD rate as well: wherever the company is seeded, unless <c>Seed:DemoData</c> is false.</summary>
    internal static bool DemoDataEnabled(IHostEnvironment environment, IConfiguration configuration) =>
        Enabled(environment, configuration) && configuration.GetValue<bool?>("Seed:DemoData") != false;

    private async Task SeedAsync(IKernel kernel, CommandContext context, int year, CancellationToken cancellationToken)
    {
        // An archived demo company is left alone (spec company-archive CA44): no year, pack, e-invoicing or demo data,
        // and no refusal in the log.
        if ((services.GetService<IStateStore>() ?? kernel as IStateStore) is { } states
            && await CompanyArchive.IsArchivedAsync(states, context.Tenant, context.Company, cancellationToken).ConfigureAwait(false))
        {
            LogArchived(logger, DevTenant.DemoCompanyId);
            return;
        }

        await SeedCompanyAsync(kernel, context, year, cancellationToken).ConfigureAwait(false);
        await UpgradePackAsync(kernel, context, cancellationToken).ConfigureAwait(false);
        await SeedEuPackAsync(kernel, context, cancellationToken).ConfigureAwait(false);
        await SeedEInvoicingAsync(kernel, context, cancellationToken).ConfigureAwait(false);
        if (!DemoDataEnabled(environment, configuration))
        {
            return;
        }

        // The demo parties are created and caught up by a person (vat-treatment-person-only decision 11): as the system
        // they would get their VAT treatments only as proposals, and the catch-up below would be refused.
        var admin = Admin(context);

        // The demo customers and the USD rate (R1). Their ids depend on the company only, so a restart
        // is a duplicate and changes made since are kept.
        var data = await kernel.ExecuteAsync(admin, EstonianDemoCompany.DemoDataPlan(context.Tenant, DevTenant.DemoCompanyId), cancellationToken).ConfigureAwait(false);
        if (data.Succeeded)
        {
            LogDemoData(logger, DevTenant.DemoCompanyId, data.Duplicate);
        }
        else if (EstonianDemoCompany.SeededByAnEarlierVersion(data))
        {
            LogEarlierVersion(logger, "demo data", DevTenant.DemoCompanyId);
        }
        else
        {
            LogRefused(logger, Codes(data));
        }

        // The demo vendors (spec purchases P59), after the pack is current so their posting groups exist.
        var vendors = await kernel.ExecuteAsync(admin, EstonianDemoCompany.DemoVendorsPlan(context.Tenant, DevTenant.DemoCompanyId), cancellationToken).ConfigureAwait(false);
        if (vendors.Succeeded)
        {
            LogDemoVendors(logger, DevTenant.DemoCompanyId, vendors.Duplicate);
        }
        else if (EstonianDemoCompany.SeededByAnEarlierVersion(vendors))
        {
            LogEarlierVersion(logger, "demo vendors", DevTenant.DemoCompanyId);
        }
        else
        {
            LogRefused(logger, Codes(vendors));
        }

        // The demo parties' VAT treatments (spec vat-from-item open question 13): a database seeded before treatments
        // existed gets them once, through commands, one plan per party; a new one is seeded with them and this saves nothing.
        var duplicates = 0;
        foreach (var plan in EstonianDemoCompany.DemoTreatmentsPlans(context.Tenant, DevTenant.DemoCompanyId))
        {
            var treatment = await kernel.ExecuteAsync(admin, plan, cancellationToken).ConfigureAwait(false);
            if (!treatment.Succeeded)
            {
                LogRefused(logger, Codes(treatment));
            }
            else if (treatment.Duplicate)
            {
                duplicates++;
            }
        }

        LogDemoTreatments(logger, DevTenant.DemoCompanyId, duplicates);

        // The demo projects (spec services J68): calendar, resources, WIP accounts and setup, a project for the first
        // demo customer. Ids derived from the tenant and the company, so a restart is a duplicate.
        var projects = await kernel.ExecuteAsync(context, EstonianDemoCompany.DemoProjectsPlan(context.Tenant, DevTenant.DemoCompanyId), cancellationToken).ConfigureAwait(false);
        if (projects.Succeeded)
        {
            LogDemoProjects(logger, DevTenant.DemoCompanyId, projects.Duplicate);
        }
        else
        {
            LogRefused(logger, Codes(projects));
        }
    }

    /// <summary>
    /// Brings a demo company seeded with an older Estonian pack up to the current one (spec purchases P60): only
    /// what is new runs. A company already on the current version refuses with <c>countrypack.already-applied</c>,
    /// which means it is up to date.
    /// </summary>
    private async Task UpgradePackAsync(IKernel kernel, CommandContext context, CancellationToken cancellationToken)
    {
        var result = await kernel.ExecuteAsync(context, EstonianDemoCompany.CurrentPackPlan(context.Tenant, DevTenant.DemoCompanyId), cancellationToken).ConfigureAwait(false);
        if (result.Succeeded)
        {
            LogPackCurrent(logger, DevTenant.DemoCompanyId, EstonianSetup.Version, result.Duplicate);
        }
        else if (result.Errors.Any(e => e.Code == FinanceErrors.SetupPackAlreadyApplied))
        {
            LogPackCurrent(logger, DevTenant.DemoCompanyId, EstonianSetup.Version, true);
        }
        else
        {
            LogRefused(logger, Codes(result));
        }
    }

    /// <summary>
    /// The EU pack and its daily <c>ecb-rates</c> schedule (currencies spec X66), in a plan of its own so dev databases
    /// seeded before it get it once. Applied as admin@dev with the scope <c>setup.admin</c>: the schedule runs as the
    /// principal who saved it, within the scopes it stored, and the seed's own actor has no membership to run as.
    /// </summary>
    private async Task SeedEuPackAsync(IKernel kernel, CommandContext context, CancellationToken cancellationToken)
    {
        var admin = Admin(context) with { Scopes = [NewDayScopes.SetupAdmin] };
        var result = await kernel.ExecuteAsync(admin, EstonianDemoCompany.EuPackPlan(context.Tenant, DevTenant.DemoCompanyId), cancellationToken).ConfigureAwait(false);
        if (!result.Succeeded && !result.Errors.Any(e => e.Code == FinanceErrors.SetupPackAlreadyApplied))
        {
            LogRefused(logger, Codes(result));
        }
    }

    /// <summary>E-invoicing through the local Estonian operator in e-arve 1.2 (spec e-invoicing, open question 15), as admin@dev.</summary>
    private async Task SeedEInvoicingAsync(IKernel kernel, CommandContext context, CancellationToken cancellationToken)
    {
        var admin = Admin(context) with { Scopes = [NewDayScopes.SetupAdmin] };
        var result = await kernel.ExecuteAsync(admin, EstonianDemoCompany.EInvoicingPlan(context.Tenant, DevTenant.DemoCompanyId), cancellationToken).ConfigureAwait(false);
        if (!result.Succeeded)
        {
            LogRefused(logger, Codes(result));
        }
    }

    private async Task SeedCompanyAsync(IKernel kernel, CommandContext context, int year, CancellationToken cancellationToken)
    {
        var result = await kernel.ExecuteAsync(context, EstonianDemoCompany.Plan(context.Tenant, DevTenant.DemoCompanyId, year), cancellationToken).ConfigureAwait(false);
        if (result.Succeeded)
        {
            LogSeeded(logger, DevTenant.DemoCompanyId, result.Duplicate);
            return;
        }

        if (!result.Errors.Any(e => e.Code == FinanceErrors.CompanyExists))
        {
            LogRefused(logger, Codes(result));
            return;
        }

        // Seeded in an earlier year: find the first year still to open (a year that would leave a gap
        // means an earlier one is missing too), then open the years up to this one in order.
        var first = year;
        while (first > year - MaxYearsBack)
        {
            var probe = await kernel.SimulateAsync(context, EstonianDemoCompany.OpenYearPlan(context.Tenant, DevTenant.DemoCompanyId, first), cancellationToken).ConfigureAwait(false);
            if (!probe.Errors.Any(e => e.Code == FinanceErrors.CompanyFiscalYearGap))
            {
                break;
            }

            first--;
        }

        for (var y = first; y <= year; y++)
        {
            var opened = await kernel.ExecuteAsync(context, EstonianDemoCompany.OpenYearPlan(context.Tenant, DevTenant.DemoCompanyId, y), cancellationToken).ConfigureAwait(false);
            if (opened.Succeeded)
            {
                LogYearOpened(logger, DevTenant.DemoCompanyId, y);
            }
            else if (!opened.Errors.Any(e => e.Code == FinanceErrors.CompanyFiscalYearOverlaps))
            {
                LogRefused(logger, Codes(opened));
                return;
            }
        }

        LogUpToDate(logger, DevTenant.DemoCompanyId);
    }

    /// <summary>The seed's own context: the dev tenant's demo company, run by the system (company, years and packs).</summary>
    internal static CommandContext SeedContext() =>
        new(new TenantId(DevTenant.TenantId), new CompanyId(DevTenant.DemoCompanyId), new Actor("seed", ActorKind.System));

    /// <summary>
    /// The seed's context acting as admin@dev, the dev tenant's administrator (a person): the demo parties' plans run so,
    /// since only a person puts a VAT treatment in effect (vat-treatment-person-only decision 11). It carries the seed's
    /// reason, as a person's settings need one.
    /// </summary>
    internal static CommandContext Admin(CommandContext context) =>
        context with { Actor = new Actor(DevTenant.AdminPersonId.ToString("D"), ActorKind.Person), Provenance = SeedReason };

    /// <summary>
    /// Why the seed's plans run as admin@dev: settings and corrections need a reason from a person (spec
    /// provenance-and-activity-log section 3), and the activity log shows it.
    /// </summary>
    internal static Provenance SeedReason { get; } = new("Development seed of the demo company.");

    private static string Codes(ExecutionResult result) => string.Join(", ", result.Errors.Select(e => e.Code));

    [LoggerMessage(EventId = 5713, Level = LogLevel.Information, Message = "The demo company {Company} is archived; the seed leaves it alone")]
    private static partial void LogArchived(ILogger logger, Guid company);

    [LoggerMessage(EventId = 5701, Level = LogLevel.Information, Message = "Seeded the demo company {Company} (already seeded: {Duplicate})")]
    private static partial void LogSeeded(ILogger logger, Guid company, bool duplicate);

    [LoggerMessage(EventId = 5702, Level = LogLevel.Warning, Message = "The demo company seed was refused: {Codes}")]
    private static partial void LogRefused(ILogger logger, string codes);

    [LoggerMessage(EventId = 5703, Level = LogLevel.Warning, Message = "The demo company seed failed")]
    private static partial void LogFailed(ILogger logger, Exception exception);

    [LoggerMessage(EventId = 5704, Level = LogLevel.Information, Message = "The demo company seed will retry (attempt {Attempt})")]
    private static partial void LogRetry(ILogger logger, int attempt, Exception exception);

    [LoggerMessage(EventId = 5705, Level = LogLevel.Information, Message = "Opened fiscal year {Year} of the demo company {Company}")]
    private static partial void LogYearOpened(ILogger logger, Guid company, int year);

    [LoggerMessage(EventId = 5707, Level = LogLevel.Information, Message = "Seeded the demo data of company {Company} (already seeded: {Duplicate})")]
    private static partial void LogDemoData(ILogger logger, Guid company, bool duplicate);

    [LoggerMessage(EventId = 5708, Level = LogLevel.Information, Message = "The demo company {Company} is on Estonian pack version {Version} (already: {Duplicate})")]
    private static partial void LogPackCurrent(ILogger logger, Guid company, int version, bool duplicate);

    [LoggerMessage(EventId = 5709, Level = LogLevel.Information, Message = "Seeded the demo vendors of company {Company} (already seeded: {Duplicate})")]
    private static partial void LogDemoVendors(ILogger logger, Guid company, bool duplicate);

    [LoggerMessage(EventId = 5710, Level = LogLevel.Information, Message = "Set the VAT treatments of the demo parties of company {Company} ({Duplicates} already set before)")]
    private static partial void LogDemoTreatments(ILogger logger, Guid company, int duplicates);

    [LoggerMessage(EventId = 5711, Level = LogLevel.Warning, Message = "The {Plan} of company {Company} were seeded by an earlier version of the seed; changes to them since are not applied")]
    private static partial void LogEarlierVersion(ILogger logger, string plan, Guid company);

    [LoggerMessage(EventId = 5712, Level = LogLevel.Information, Message = "Seeded the demo projects of company {Company} (already seeded: {Duplicate})")]
    private static partial void LogDemoProjects(ILogger logger, Guid company, bool duplicate);

    [LoggerMessage(EventId = 5706, Level = LogLevel.Information, Message = "The demo company {Company} exists and its fiscal years are open up to this year")]
    private static partial void LogUpToDate(ILogger logger, Guid company);
}
