using System.Collections.Concurrent;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NewDay.Host;
using NewDay.Host.Identity;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Modules.Inventory;
using Npgsql;

namespace NewDay.Modules.Manufacturing;

/// <summary>
/// The manufacturing module's server edge (docs/specs/manufacturing.md, "The production costing worker"; reached through
/// <see cref="IHostedModule"/>): runs <see cref="ProductionCostingWorker"/> after commit when the PostgreSQL kernel runs,
/// the way <c>InventoryServer</c> runs the inventory costing worker.
/// </summary>
public static class ManufacturingServer
{
    /// <summary>Configuration key of the production costing worker's wait between empty polls (a <see cref="TimeSpan"/>; default 100 ms).</summary>
    public const string PollIntervalKey = "ProductionCosting:PollInterval";

    /// <summary>The default wait between empty polls.</summary>
    public static readonly TimeSpan DefaultPollInterval = TimeSpan.FromMilliseconds(100);

    /// <summary>
    /// Configuration key of the period-end variance pass's interval (a <see cref="TimeSpan"/> from 100 ms to one day; default
    /// <see cref="DefaultPeriodEndPassInterval"/>; zero: no pass at all, also not at startup). docs/specs/manufacturing.md,
    /// "Amendment: month-end settlement and the WIP row", A1 (#597).
    /// </summary>
    public const string PeriodEndPassIntervalKey = "ProductionCosting:PeriodEndPassInterval";

    /// <summary>The default interval of the period-end variance pass.</summary>
    public static readonly TimeSpan DefaultPeriodEndPassInterval = TimeSpan.FromMinutes(15);

    /// <summary>Registers the production costing service when the PostgreSQL kernel runs.</summary>
    /// <param name="services">The services.</param>
    /// <param name="context">The host context.</param>
    internal static void AddServices(IServiceCollection services, HostedModuleContext context)
    {
        if (context.HasDatabase)
        {
            services.AddHostedService<ProductionCostingService>();
        }
    }
}

/// <summary>
/// Delivers committed events to the <see cref="ProductionCostingWorker"/> of the tenant whose command committed them (from
/// its audit record), through the event subscriber <c>manufacturing.costing</c>, which keeps its position, one instance at a
/// time under the lease of the same name, at least once: the worker's commands are idempotent (derived ids) and guarded by
/// version and notice number. The worker gets the kernel's explain service, so a changed actual fixed overhead settles again.
/// While it holds the lease it also runs the period-end variance pass (#597) at startup and every
/// <see cref="ManufacturingServer.PeriodEndPassIntervalKey"/>: for every tenant it serves and every company with a
/// <c>production-variance-pending</c> entry, <see cref="ProductionCostingWorker.SettleEndedPeriodsAsync(DateTimeOffset, IReadOnlyCollection{CompanyId}, List{ProductionCostBatchAttempt}, CancellationToken)"/>
/// with each company's today in its time zone. The settlements' ids are derived, so a repeated pass is a duplicate.
/// When the lease is lost, both stop before their next command and start again once it is held again (#906).
/// </summary>
internal sealed partial class ProductionCostingService(IServiceProvider services, ILogger<ProductionCostingService> logger) : BackgroundService
{
    /// <summary>The subscriber's and the lease's name.</summary>
    public const string SubscriberName = "manufacturing.costing";

    /// <summary>Attempts per event for a transient failure (a kernel conflict, a database error) before it is skipped.</summary>
    public const int TransientAttempts = 3;

    /// <summary>The waits between the polls and between the period-end passes. They are read when the host makes this service, so a wrong one keeps the server from starting.</summary>
    private readonly TimeSpan _poll = PassInterval.Of(services.GetService<IConfiguration>(), ManufacturingServer.PollIntervalKey, ManufacturingServer.DefaultPollInterval);
    private readonly TimeSpan _periodEndPass = PassInterval.OrOff(services.GetService<IConfiguration>(), ManufacturingServer.PeriodEndPassIntervalKey, ManufacturingServer.DefaultPeriodEndPassInterval);

    private readonly ConcurrentDictionary<TenantId, ProductionCostingWorker> _workers = new();

    /// <summary>Failed attempts per event (its stream and version), in memory: after a restart an event gets its attempts again.</summary>
    private readonly ConcurrentDictionary<(StreamId Stream, long Version), int> _failures = new();

    /// <summary>The lease this instance works under; the workers are made once and ask about whichever it is.</summary>
    private volatile SubscriberLease? _lease;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (services.GetService<IKernel>() is not PostgresKernel kernel)
        {
            return;
        }

        var dataSource = services.GetRequiredService<NpgsqlDataSource>();
        var catalog = services.GetRequiredService<ModuleCatalog>();
        var explain = services.GetService<IExplainService>() ?? new ExplainService(catalog, kernel);
        var subscriber = kernel.Subscriber(SubscriberName);
        var interval = _poll;
        await SubscriberLease.RunWhileHeldAsync(
            dataSource,
            SubscriberName,
            interval,
            async (lease, held) =>
            {
                _lease = lease;

                // Both have ended before the lease is taken again.
                await Task.WhenAll(
                    lease.FollowAsync(subscriber, (recorded, ct) => HandleAsync(kernel, explain, recorded, ct), interval, Failed, held),
                    _periodEndPass > TimeSpan.Zero ? PeriodEndLoopAsync(kernel, explain, _periodEndPass, held) : Task.CompletedTask).ConfigureAwait(false);
            },
            failure => SubscriberLease.LogInterrupted(logger, SubscriberName, failure),
            stoppingToken).ConfigureAwait(false);

        TimeSpan Failed(int failures, Exception e)
        {
            LogFailed(logger, failures, e);
            return Backoff(interval, failures);
        }
    }

    /// <summary>Throws, and stops both loops, when another instance may be costing by now.</summary>
    private Task EnsureLeaseAsync(CancellationToken cancellationToken) =>
        (_lease ?? throw new InvalidOperationException("The production costing worker works only under its lease.")).EnsureHeldAsync(cancellationToken);

    private ProductionCostingWorker WorkerOf(PostgresKernel kernel, IExplainService explain, TenantId tenant) =>
        _workers.GetOrAdd(tenant, t => new ProductionCostingWorker(kernel, kernel, t) { Explain = explain, BeforeStep = EnsureLeaseAsync });

    /// <summary>
    /// The period-end pass at once, then every <paramref name="every"/>, until the lease is lost or the server stops; a failed
    /// pass is logged and the next tick tries again.
    /// </summary>
    private async Task PeriodEndLoopAsync(PostgresKernel kernel, IExplainService explain, TimeSpan every, CancellationToken held)
    {
        var time = services.GetService<TimeProvider>() ?? TimeProvider.System;
        try
        {
            await Task.Yield();
            using var timer = new PeriodicTimer(every, time);
            do
            {
                try
                {
                    await PeriodEndPassAsync(kernel, explain, time.GetUtcNow(), held).ConfigureAwait(false);
                }
                catch (Exception e) when (!held.IsCancellationRequested)
                {
                    // A background service that lets an exception out stops the host; the settlements' ids are derived.
                    LogPeriodEndFailed(logger, e);
                }
            }
            while (await timer.WaitForNextTickAsync(held).ConfigureAwait(false));
        }
        catch (OperationCanceledException) when (held.IsCancellationRequested)
        {
            // The lease is lost, or the server stops.
        }
    }

    /// <summary>One pass: every tenant served (and every tenant seen), every company with a variance pending entry.</summary>
    private async Task PeriodEndPassAsync(PostgresKernel kernel, IExplainService explain, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var tenants = new HashSet<TenantId>(_workers.Keys);
        if (services.GetService<TenancyGuard>() is { } tenancy)
        {
            // None while the identity store holds more than one tenant outside Development and Testing (#449).
            tenants.UnionWith((await tenancy.TenantsToServeAsync("The production period-end pass", cancellationToken).ConfigureAwait(false)).Select(t => new TenantId(t)));
        }

        foreach (var tenant in tenants)
        {
            var worker = WorkerOf(kernel, explain, tenant);
            var attempts = new List<ProductionCostBatchAttempt>();
            try
            {
                var companies = await VarianceCompaniesAsync(kernel, tenant, cancellationToken).ConfigureAwait(false);
                await worker.SettleEndedPeriodsAsync(now, companies, attempts, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception e) when (!cancellationToken.IsCancellationRequested)
            {
                // One tenant's failure must not hold the others until the next tick; its settlements' ids are derived. Within a
                // tenant one order's failure does not hold the others either (#879): what they did is in the attempts.
                LogPeriodEndFailed(logger, e);
            }

            foreach (var attempt in attempts)
            {
                if (attempt.Outcome == CostBatchOutcome.Refused)
                {
                    LogRefused(logger, attempt.OrderNo, attempt.Error?.Code ?? "?", attempt.Error?.Message ?? "");
                }
                else if (attempt.Outcome == CostBatchOutcome.Committed)
                {
                    LogSettledCommitted(logger, attempt.OrderNo);
                }
                else
                {
                    LogSettled(logger, attempt.Outcome, attempt.OrderNo);
                }
            }
        }
    }

    /// <summary>The companies with a <c>production-unsettled</c> row or a fixed overhead hours directory, paged; the keys start with the company id.</summary>
    private static async Task<IReadOnlyCollection<CompanyId>> VarianceCompaniesAsync(PostgresKernel kernel, TenantId tenant, CancellationToken cancellationToken)
    {
        // The companies that had a standard order with variances pending, and those with fixed overhead hours (#601), from the
        // store so that a restart forgets none.
        var companies = new List<CompanyId>();
        await ListCompaniesAsync(kernel, tenant, ProductionCloseRows.UnsettledCategory, companies, cancellationToken).ConfigureAwait(false);
        await ListCompaniesAsync(kernel, tenant, ProductionStreamsM2.FixedOverheadHoursDirectoryCategory, companies, cancellationToken).ConfigureAwait(false);
        return companies;
    }

    private static async Task ListCompaniesAsync(PostgresKernel kernel, TenantId tenant, string category, List<CompanyId> companies, CancellationToken cancellationToken)
    {
        string? after = null;
        while (true)
        {
            var page = await kernel.ListStatesAsync(tenant, category, "", after, 100, cancellationToken).ConfigureAwait(false);
            if (page.Count == 0)
            {
                return;
            }

            foreach (var state in page)
            {
                if (ProductionStreamsM2.CompanyOf(state.Stream) is { } company && !companies.Contains(company))
                {
                    companies.Add(company);
                }
            }

            after = page[^1].Stream.Key;
        }
    }

    private static TimeSpan Backoff(TimeSpan interval, int failures) =>
        TimeSpan.FromTicks(Math.Min(Math.Max(interval.Ticks, 1) * Math.Clamp(failures, 1, 1000), TimeSpan.FromMinutes(1).Ticks));

    private async Task HandleAsync(PostgresKernel kernel, IExplainService explain, RecordedEvent recorded, CancellationToken cancellationToken)
    {
        // The worker looks at every event of a company, whatever its kind: any posting may change a month's fixed overhead.
        if (ProductionStreamsM2.CompanyOf(recorded.Stream) is null)
        {
            return;
        }

        if (await kernel.FindTenantAsync(recorded.CommandId, cancellationToken).ConfigureAwait(false) is not { } tenant)
        {
            // Every committed command has an audit record; without one the tenant is unknown.
            LogNoAudit(logger, recorded.ContractName, recorded.Stream.ToString(), recorded.CommandId);
            return;
        }

        var worker = WorkerOf(kernel, explain, tenant);
        var attempts = new List<ProductionCostBatchAttempt>();
        try
        {
            await worker.HandleAsync(recorded, attempts, cancellationToken).ConfigureAwait(false);
            _failures.TryRemove((recorded.Stream, recorded.Version), out _);
        }
        catch (Exception e) when (!(e is OperationCanceledException && cancellationToken.IsCancellationRequested))
        {
            // An order that failed just as the server stops or the lease is lost ended the work at once, so others had no turn.
            // The event is not skipped then: it counts as not delivered, and whoever has the lease next gets it again.
            cancellationToken.ThrowIfCancellationRequested();

            // A poison event must not hold the subscriber: a transient failure is delivered again up to TransientAttempts
            // times, any other failure is skipped at once. The order stays pending; its next event tries it again.
            var failures = _failures.AddOrUpdate((recorded.Stream, recorded.Version), 1, (_, n) => n + 1);
            if (IsTransient(e) && failures < TransientAttempts)
            {
                throw;
            }

            _failures.TryRemove((recorded.Stream, recorded.Version), out _);
            LogSkipped(logger, recorded.ContractName, recorded.Position, failures, e);
        }
        finally
        {
            // Also when an order failed: the others had their turn, and nothing else tells which of them was refused (#879).
            foreach (var attempt in attempts)
            {
                if (attempt.Outcome == CostBatchOutcome.Refused)
                {
                    LogRefused(logger, attempt.OrderNo, attempt.Error?.Code ?? "?", attempt.Error?.Message ?? "");
                }
                else
                {
                    LogOutcome(logger, attempt.Outcome, attempt.OrderNo, attempt.FromVersion, attempt.ToVersion);
                }
            }
        }
    }

    /// <summary>A kernel conflict or a database error, also when wrapped or one of several: it may pass on the next delivery.</summary>
    internal static bool IsTransient(Exception exception) => exception switch
    {
        KernelConflictException or TransientResultException or NpgsqlException => true,
        AggregateException several => several.InnerExceptions.Any(IsTransient),
        { InnerException: { } inner } when !ReferenceEquals(inner, exception) => IsTransient(inner),
        _ => false,
    };

    [LoggerMessage(EventId = 5405, Level = LogLevel.Error, Message = "Production costing failed on {ContractName} at log position {Position} ({Attempts} attempt(s)); the event is skipped and the order stays pending until its next event")]
    private static partial void LogSkipped(ILogger logger, string contractName, long position, int attempts, Exception exception);

    [LoggerMessage(EventId = 5401, Level = LogLevel.Debug, Message = "Production costing: {Outcome} for order {Order}, versions {From}–{To}")]
    private static partial void LogOutcome(ILogger logger, CostBatchOutcome outcome, string order, long from, long to);

    [LoggerMessage(EventId = 5402, Level = LogLevel.Warning, Message = "Production costing: a command for order {Order} was refused {Code} ({Message}); it stays pending until its next event")]
    private static partial void LogRefused(ILogger logger, string order, string code, string message);

    [LoggerMessage(EventId = 5406, Level = LogLevel.Error, Message = "Production costing: the period-end variance pass failed; the next tick tries again")]
    private static partial void LogPeriodEndFailed(ILogger logger, Exception exception);

    [LoggerMessage(EventId = 5408, Level = LogLevel.Information, Message = "Production costing: the period-end pass settled the variances of order {Order}")]
    private static partial void LogSettledCommitted(ILogger logger, string order);

    [LoggerMessage(EventId = 5407, Level = LogLevel.Debug, Message = "Production costing: period-end settlement {Outcome} for order {Order}")]
    private static partial void LogSettled(ILogger logger, CostBatchOutcome outcome, string order);

    [LoggerMessage(EventId = 5403, Level = LogLevel.Error, Message = "Production costing: the worker failed ({Failures} in a row); the event is delivered again after a pause")]
    private static partial void LogFailed(ILogger logger, int failures, Exception exception);

    [LoggerMessage(EventId = 5409, Level = LogLevel.Warning, Message = "Production costing: no audit record for {ContractName} in {Stream} (command {CommandId}); its tenant is unknown, so it is not costed")]
    private static partial void LogNoAudit(ILogger logger, string contractName, string stream, Guid commandId);
}
