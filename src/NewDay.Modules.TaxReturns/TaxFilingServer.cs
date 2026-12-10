using System.Collections.Concurrent;
using System.Globalization;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NewDay.Host;
using NewDay.Host.TaxFiling;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using Npgsql;

namespace NewDay.Modules.TaxReturns;

/// <summary>
/// The tax returns module's server edge (spec slice-3/tax-returns §4; reached through <see cref="IHostedModule"/>):
/// runs <see cref="TaxFilingWorker"/> after commit. Electronic filings are submitted through the channel implementations
/// the composition root registers as <see cref="ITaxFilingChannel"/> services (NewDay.Server: only the local fake of the
/// tax authority's channel, and only where allowed). A filing whose channel has no implementation is recorded as failed,
/// never left pending. Handlers never do this I/O.
/// </summary>
public static class TaxFilingServer
{
    /// <summary>Registers the filing worker when the PostgreSQL kernel runs.</summary>
    /// <param name="services">The services.</param>
    /// <param name="context">The host context.</param>
    internal static void AddServices(IServiceCollection services, HostedModuleContext context)
    {
        if (context.HasDatabase)
        {
            services.AddHostedService<TaxFilingService>();
        }
    }
}

/// <summary>
/// Delivers committed events to <see cref="TaxFilingWorker"/> of the tenant whose command committed them (from its audit
/// record), one instance at a time (a lease), at least once: the worker submits nothing for a filing that already has
/// an answer, and its result command id is derived from the event, so a redelivery changes nothing.
/// </summary>
internal sealed partial class TaxFilingService(IServiceProvider services, ILogger<TaxFilingService> logger) : BackgroundService
{
    /// <summary>The subscriber's name: its position in the event log is kept under it.</summary>
    public const string SubscriberName = "tax-returns.filing";

    private readonly ConcurrentDictionary<TenantId, TaxFilingWorker> _workers = new();

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (services.GetService<IKernel>() is not PostgresKernel kernel)
        {
            return;
        }

        var channels = services.GetServices<ITaxFilingChannel>().ToArray();
        var configuration = services.GetService<IConfiguration>();
        var dataSource = services.GetRequiredService<NpgsqlDataSource>();
        var subscriber = kernel.Subscriber(SubscriberName);
        var interval = configuration?.GetValue<TimeSpan?>(TaxFilingHosting.PollIntervalKey) ?? TimeSpan.FromSeconds(2);
        try
        {
            await using var lease = await SubscriberLease.AcquireAsync(dataSource, SubscriberName, interval, stoppingToken).ConfigureAwait(false);
            var failures = 0;
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    await subscriber.RunAsync(
                        async (recorded, ct) =>
                        {
                            await HandleAsync(kernel, channels, recorded, ct).ConfigureAwait(false);
                            failures = 0;
                        },
                        interval,
                        stoppingToken).ConfigureAwait(false);
                }
                catch (TaxFilingDeferredException e) when (!stoppingToken.IsCancellationRequested)
                {
                    // Deferred by design (spec durable-filing-answer): the filing stays pending and is delivered again.
                    failures++;
                    var s = e.Submission;
                    LogDeferred(
                        logger,
                        s?.Tenant.ToString() ?? "?",
                        s?.Company.Value.ToString("D", CultureInfo.InvariantCulture) ?? "?",
                        s?.ReturnCode ?? "?",
                        s?.PeriodStart.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "?",
                        s?.FilingNo ?? 0,
                        e.Reason,
                        failures);
                    await Task.Delay(TaxFilingHosting.Backoff(interval, failures), stoppingToken).ConfigureAwait(false);
                }
                catch (Exception e) when (!stoppingToken.IsCancellationRequested)
                {
                    // A background service that lets an exception out stops the host: log, back off, deliver the event again.
                    failures++;
                    LogFailed(logger, failures, e);
                    await Task.Delay(TaxFilingHosting.Backoff(interval, failures), stoppingToken).ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Stopping.
        }
    }

    private async Task HandleAsync(PostgresKernel kernel, IReadOnlyList<ITaxFilingChannel> channels, RecordedEvent recorded, CancellationToken cancellationToken)
    {
        if (recorded.Event is not (TaxReturnFiled or TaxReturnAmended))
        {
            return;
        }

        var audit = await kernel.FindAuditAsync(default, [recorded.CommandId], cancellationToken).ConfigureAwait(false);
        if (audit.Count == 0)
        {
            LogNoAudit(logger, recorded.ContractName, recorded.Stream.ToString(), recorded.CommandId);
            return;
        }

        var tenant = audit[0].Tenant;
        var worker = _workers.GetOrAdd(tenant, t => new TaxFilingWorker(kernel, kernel, channels, t));
        var outcome = await worker.HandleAsync(recorded, cancellationToken).ConfigureAwait(false);
        if (outcome is { } recordedOutcome)
        {
            LogOutcome(logger, recordedOutcome, recorded.Stream);
        }
    }

    [LoggerMessage(EventId = 4901, Level = LogLevel.Information, Message = "Tax filing: {Outcome} for {Stream}")]
    private static partial void LogOutcome(ILogger logger, TaxFilingOutcome outcome, StreamId stream);

    [LoggerMessage(EventId = 4902, Level = LogLevel.Error, Message = "Tax filing: the worker failed ({Failures} in a row); the event is delivered again after a pause")]
    private static partial void LogFailed(ILogger logger, int failures, Exception exception);

    [LoggerMessage(EventId = 4904, Level = LogLevel.Warning, Message = "Tax filing deferred ({Reason}, {Deferrals} in a row): tenant {Tenant}, company {Company}, return {ReturnCode} period {PeriodStart} filing {FilingNo} stays pending and is delivered again after a pause")]
    private static partial void LogDeferred(ILogger logger, string tenant, string company, string returnCode, string periodStart, int filingNo, TaxFilingDeferral reason, int deferrals);

    [LoggerMessage(EventId = 4903, Level = LogLevel.Warning, Message = "Tax filing: no audit record for {ContractName} in {Stream} (command {CommandId}); its tenant is unknown, so it is not submitted")]
    private static partial void LogNoAudit(ILogger logger, string contractName, string stream, Guid commandId);
}
