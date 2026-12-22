using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NewDay.Host.Identity;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Modules.Finance;

namespace NewDay.Modules.Inventory;

/// <content>The pass over the items and locations that are listed as pending (docs/specs/costing.md, erratum of 22 Dec 2026, #924).</content>
internal sealed partial class CostingService
{
    /// <summary>
    /// One pass: <see cref="CostingWorker.CostPendingAsync"/> for every company that has moved stock, of every tenant this server
    /// serves. The companies come from the store, so a restart forgets none. A failure names its item, location and company in
    /// the log and waits for the next pass.
    /// </summary>
    private async Task PendingPassAsync(PostgresKernel kernel, CancellationToken cancellationToken)
    {
        // None while the identity store holds more than one tenant outside Development and Testing (#449).
        var served = services.GetService<TenancyGuard>() is { } tenancy
            ? await tenancy.TenantsToServeAsync("The pass over pending costs", cancellationToken).ConfigureAwait(false)
            : null;
        var companies = new List<(TenantId Tenant, CompanyId Company)>();
        foreach (var company in await CompaniesAsync(kernel, default, CostCloseRows.PostedCategory, cancellationToken).ConfigureAwait(false))
        {
            if (await TenantOfAsync(kernel, company, cancellationToken).ConfigureAwait(false) is { } tenant && served?.Contains(tenant.Value) != false)
            {
                companies.Add((tenant, company));
            }
        }

        foreach (var ofTenant in companies.GroupBy(c => c.Tenant, c => c.Company))
        {
            var attempts = new List<CostBatchAttempt>();
            try
            {
                await WorkerOf(kernel, ofTenant.Key).CostPendingAsync([.. ofTenant], attempts, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception e) when (!cancellationToken.IsCancellationRequested)
            {
                foreach (var (item, cause) in FailuresOf(e))
                {
                    if (item is null)
                    {
                        LogPendingPassFailed(logger, cause);
                    }
                    else
                    {
                        LogPendingFailed(logger, item.ItemNo, item.LocationCode, item.Company.Value, cause);
                    }
                }
            }
            finally
            {
                LogAttempts(attempts);
                if (attempts.Count(a => a.Outcome == CostBatchOutcome.Committed) is > 0 and var batches)
                {
                    LogPendingCosted(logger, batches);
                }
            }
        }
    }

    /// <summary>
    /// The tenant of a company: the one whose command created it. In Development and Testing one database may hold several
    /// (#449), and each company's costs are to be committed in its own, as they are after an event.
    /// </summary>
    private async Task<TenantId?> TenantOfAsync(PostgresKernel kernel, CompanyId company, CancellationToken cancellationToken)
    {
        if (await kernel.ReadStreamAsync(default, FinanceStreams.Company(company), cancellationToken).ConfigureAwait(false) is [{ } created, ..]
            && await kernel.FindAuditAsync(default, [created.CommandId], cancellationToken).ConfigureAwait(false) is [{ } audit, ..])
        {
            return audit.Tenant;
        }

        LogNoTenant(logger, company.Value);
        return null;
    }

    [LoggerMessage(EventId = 5309, Level = LogLevel.Error, Message = "Costing: {Item} at {Location} of company {Company} failed in the pass over pending items; it stays cost pending until the next pass, its next movement or a period event")]
    private static partial void LogPendingFailed(ILogger logger, string item, string location, Guid company, Exception exception);

    [LoggerMessage(EventId = 5310, Level = LogLevel.Error, Message = "Costing: the pass over pending items failed; the next pass tries again")]
    private static partial void LogPendingPassFailed(ILogger logger, Exception exception);

    [LoggerMessage(EventId = 5311, Level = LogLevel.Information, Message = "Costing: the pass over pending items costed {Batches} batch(es)")]
    private static partial void LogPendingCosted(ILogger logger, int batches);

    [LoggerMessage(EventId = 5312, Level = LogLevel.Warning, Message = "Costing: nothing tells the tenant of company {Company}, so the pass over pending items leaves it out")]
    private static partial void LogNoTenant(ILogger logger, Guid company);
}
