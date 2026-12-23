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
/// an answer, and its result command id is derived from the event, so a redelivery changes nothing. When the lease is lost, it
/// submits nothing more until it holds the lease again (#906).
/// </summary>
internal sealed partial class TaxFilingService(IServiceProvider services, ILogger<TaxFilingService> logger) : BackgroundService
{
    /// <summary>The subscriber's name: its position in the event log is kept under it.</summary>
    public const string SubscriberName = "tax-returns.filing";

    private readonly TimeSpan _poll = PassInterval.Of(services.GetService<IConfiguration>(), TaxFilingHosting.PollIntervalKey, TimeSpan.FromSeconds(2));

    private readonly ConcurrentDictionary<TenantId, TaxFilingWorker> _workers = new();

    /// <summary>The lease this instance works under; the workers are made once and ask about whichever it is.</summary>
    private volatile SubscriberLease? _lease;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (services.GetService<IKernel>() is not PostgresKernel kernel)
        {
            return;
        }

        var channels = services.GetServices<ITaxFilingChannel>().ToArray();
        var dataSource = services.GetRequiredService<NpgsqlDataSource>();
        var subscriber = kernel.Subscriber(SubscriberName);
        var interval = _poll;
        var wait = new LongWait(SubscriberName, logger, IsLongWait);
        await SubscriberLease.RunWhileHeldAsync(
            dataSource,
            SubscriberName,
            interval,
            (lease, held) =>
            {
                _lease = lease;
                return lease.FollowAsync(subscriber, (recorded, ct) => HandleAsync(kernel, channels, recorded, ct), interval, Failed, held, wait);
            },
            failure => SubscriberLease.LogInterrupted(logger, SubscriberName, failure),
            stoppingToken).ConfigureAwait(false);

        TimeSpan Failed(int failures, Exception e)
        {
            if (e is TaxFilingDeferredException deferred)
            {
                // Deferred by design (spec durable-filing-answer): the filing stays pending and is delivered again.
                var s = deferred.Submission;
                LogDeferred(
                    logger,
                    s?.Tenant.ToString() ?? "?",
                    s?.Company.Value.ToString("D", CultureInfo.InvariantCulture) ?? "?",
                    s?.ReturnCode ?? "?",
                    s?.PeriodStart.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "?",
                    s?.FilingNo ?? 0,
                    deferred.Reason,
                    failures);
            }
            else
            {
                LogFailed(logger, failures, e);
            }

            return TaxFilingHosting.Backoff(interval, failures);
        }
    }

    /// <summary>
    /// Whether a wait for this failure must be seen when it lasts (<see cref="LongWait"/>, #1061): a failure of the moment, and an
    /// authority that cannot be asked or does not know the submission. One that says that it is still at work asks for the wait.
    /// </summary>
    internal static bool IsLongWait(Exception failure) =>
        failure is TaxFilingDeferredException deferred ? deferred.Reason != TaxFilingDeferral.InProgress : SubscriberFailures.Passes(failure);

    /// <summary>Throws when another instance may be submitting by now.</summary>
    private Task EnsureLeaseAsync(CancellationToken cancellationToken) =>
        (_lease ?? throw new InvalidOperationException("The tax filing worker works only under its lease.")).EnsureHeldAsync(cancellationToken);

    private async Task HandleAsync(PostgresKernel kernel, IReadOnlyList<ITaxFilingChannel> channels, RecordedEvent recorded, CancellationToken cancellationToken)
    {
        if (recorded.Event is not (TaxReturnFiled or TaxReturnAmended))
        {
            return;
        }

        if (await kernel.FindTenantAsync(recorded.CommandId, cancellationToken).ConfigureAwait(false) is not { } tenant)
        {
            LogNoAudit(logger, recorded.ContractName, recorded.Stream.ToString(), recorded.CommandId);
            return;
        }

        var worker = _workers.GetOrAdd(tenant, t => new TaxFilingWorker(kernel, kernel, channels, t) { BeforeStep = EnsureLeaseAsync });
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
