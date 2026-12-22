using System.Collections.Concurrent;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NewDay.Host;
using NewDay.Host.Identity;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using Npgsql;

namespace NewDay.Modules.Inventory;

/// <summary>
/// The inventory module's server edge (docs/specs/costing.md, "The worker"; reached through <see cref="IHostedModule"/>):
/// runs <see cref="CostingWorker"/> after commit when the PostgreSQL kernel runs.
/// </summary>
public static class InventoryServer
{
    /// <summary>Configuration key of the costing worker's wait between empty polls (a <see cref="TimeSpan"/>; default 100 ms).</summary>
    public const string PollIntervalKey = "Costing:PollInterval";

    /// <summary>The default wait between empty polls.</summary>
    public static readonly TimeSpan DefaultPollInterval = TimeSpan.FromMilliseconds(100);

    /// <summary>
    /// Configuration key of the wait between the costing service's cycle settlement passes (a <see cref="TimeSpan"/> from 100 ms
    /// to one day; default <see cref="DefaultCyclePassInterval"/>; zero turns the pass off).
    /// </summary>
    public const string CyclePassIntervalKey = "Costing:CyclePassInterval";

    /// <summary>The default wait between cycle settlement passes.</summary>
    public static readonly TimeSpan DefaultCyclePassInterval = TimeSpan.FromMinutes(15);

    /// <summary>
    /// Configuration key of the wait between the costing service's passes over the items listed as pending (a
    /// <see cref="TimeSpan"/> from 100 ms to one day; default <see cref="DefaultPendingPassInterval"/>; zero: no pass at all,
    /// also not at the start).
    /// </summary>
    public const string PendingPassIntervalKey = "Costing:PendingPassInterval";

    /// <summary>The default wait between passes over the pending items.</summary>
    public static readonly TimeSpan DefaultPendingPassInterval = TimeSpan.FromMinutes(15);

    /// <summary>
    /// The wait between passes that <paramref name="key"/> sets: zero for no pass, or from 100 ms to one day. A longer or
    /// shorter one would end the passes, or keep them from starting, without a word: no timer takes 60 days, and that is
    /// what <c>60</c> means.
    /// </summary>
    /// <param name="configuration">The host's configuration.</param>
    /// <param name="key">The setting.</param>
    /// <param name="notSet">The wait when it is not set.</param>
    /// <exception cref="InvalidOperationException">The setting has another value; the message names it.</exception>
    internal static TimeSpan PassInterval(IConfiguration? configuration, string key, TimeSpan notSet)
    {
        if (configuration?[key] is not { Length: > 0 } text)
        {
            return notSet;
        }

        return TimeSpan.TryParse(text, System.Globalization.CultureInfo.InvariantCulture, out var interval)
            && (interval == TimeSpan.Zero || (interval >= TimeSpan.FromMilliseconds(100) && interval <= TimeSpan.FromDays(1)))
            ? interval
            : throw new InvalidOperationException(
                $"{key} must be 0 for no pass, or a time from 00:00:00.100 to 1.00:00:00, for example 00:15:00 for 15 minutes, not '{text}'. A number alone counts days.");
    }

    /// <summary>Registers the costing service when the PostgreSQL kernel runs.</summary>
    /// <param name="services">The services.</param>
    /// <param name="context">The host context.</param>
    internal static void AddServices(IServiceCollection services, HostedModuleContext context)
    {
        if (context.HasDatabase)
        {
            services.AddHostedService<CostingService>();
        }
    }
}

/// <summary>
/// Delivers committed events to the <see cref="CostingWorker"/> of the tenant whose command committed them (from its audit
/// record), through the event subscriber <c>inventory.costing</c>, which keeps its position, one instance at a time under
/// the lease of the same name, at least once: the worker's batches are idempotent and guarded by version. While it holds
/// the lease it also runs the period-end cycle settlement pass (docs/specs/manufacturing.md, "Cyclic production (M3b)",
/// erratum E61) at startup and every <see cref="InventoryServer.CyclePassIntervalKey"/>: for every tenant it serves and
/// every company with cycle activity, <see cref="CostingWorker.SettleCyclesAsync(DateTimeOffset, IReadOnlyCollection{CompanyId}, CancellationToken)"/>
/// with each company's today in its time zone. The settlements' ids are derived, so a repeated pass is a duplicate.
/// A third loop, at startup and every <see cref="InventoryServer.PendingPassIntervalKey"/>, tries what no event will come for
/// (<see cref="PendingPassAsync"/>).
/// </summary>
internal sealed partial class CostingService(IServiceProvider services, ILogger<CostingService> logger) : BackgroundService
{
    /// <summary>The subscriber's and the lease's name.</summary>
    public const string SubscriberName = "inventory.costing";

    /// <summary>Attempts per event for a transient failure (a kernel conflict, a database error) before it is skipped.</summary>
    public const int TransientAttempts = 3;

    /// <summary>The waits between the passes. They are read when the host makes this service, so a wrong one keeps the server from starting.</summary>
    private readonly TimeSpan _cyclePass = InventoryServer.PassInterval(services.GetService<IConfiguration>(), InventoryServer.CyclePassIntervalKey, InventoryServer.DefaultCyclePassInterval);
    private readonly TimeSpan _pendingPass = InventoryServer.PassInterval(services.GetService<IConfiguration>(), InventoryServer.PendingPassIntervalKey, InventoryServer.DefaultPendingPassInterval);

    private readonly ConcurrentDictionary<TenantId, CostingWorker> _workers = new();

    /// <summary>Failed attempts per event (its stream and version), in memory: after a restart an event gets its attempts again.</summary>
    private readonly ConcurrentDictionary<(StreamId Stream, long Version), int> _failures = new();

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (services.GetService<IKernel>() is not PostgresKernel kernel)
        {
            return;
        }

        var dataSource = services.GetRequiredService<NpgsqlDataSource>();
        var subscriber = kernel.Subscriber(SubscriberName);
        var interval = services.GetService<IConfiguration>()?.GetValue<TimeSpan?>(InventoryServer.PollIntervalKey) ?? InventoryServer.DefaultPollInterval;
        try
        {
            await using var lease = await SubscriberLease.AcquireAsync(dataSource, SubscriberName, interval, stoppingToken).ConfigureAwait(false);
            var cycles = PassLoopAsync(_cyclePass, (now, ct) => CyclePassAsync(kernel, now, ct), LogCyclePassFailed, stoppingToken);
            var pending = PassLoopAsync(_pendingPass, (_, ct) => PendingPassAsync(kernel, ct), LogPendingPassFailed, stoppingToken);
            var failures = 0;
            try
            {
                while (!stoppingToken.IsCancellationRequested)
                {
                    try
                    {
                        await subscriber.RunAsync(
                            async (recorded, ct) =>
                            {
                                await HandleAsync(kernel, recorded, ct).ConfigureAwait(false);
                                failures = 0;
                            },
                            interval,
                            stoppingToken).ConfigureAwait(false);
                    }
                    catch (Exception e) when (!stoppingToken.IsCancellationRequested)
                    {
                        // A background service that lets an exception out stops the host: log, back off, deliver the event again.
                        failures++;
                        LogFailed(logger, failures, e);
                        await Task.Delay(Backoff(interval, failures), stoppingToken).ConfigureAwait(false);
                    }
                }
            }
            finally
            {
                // However the loop ends, also by a stop in the middle of its pause: the lease goes after the last work under it.
                await Task.WhenAll(cycles, pending).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Stopping.
        }
    }

    /// <summary>The one worker of a tenant: its events and both passes share it.</summary>
    private CostingWorker WorkerOf(PostgresKernel kernel, TenantId tenant) =>
        _workers.GetOrAdd(tenant, t => new CostingWorker(kernel, kernel, t));

    /// <summary>
    /// A pass at once, then every <paramref name="every"/>, until stopping; none at all when that is zero. A failed pass is
    /// logged and the next tick tries again.
    /// </summary>
    private async Task PassLoopAsync(TimeSpan every, Func<DateTimeOffset, CancellationToken, Task> pass, Action<ILogger, Exception> logFailed, CancellationToken stoppingToken)
    {
        if (every == TimeSpan.Zero)
        {
            return;
        }

        var time = services.GetService<TimeProvider>() ?? TimeProvider.System;
        try
        {
            await Task.Yield();
            using var timer = new PeriodicTimer(every, time);
            do
            {
                try
                {
                    await pass(time.GetUtcNow(), stoppingToken).ConfigureAwait(false);
                }
                catch (Exception e) when (!stoppingToken.IsCancellationRequested)
                {
                    // A background service that lets an exception out stops the host; the ids of what a pass sends are derived.
                    logFailed(logger, e);
                }
            }
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
        }
        catch (Exception) when (stoppingToken.IsCancellationRequested)
        {
            // Stopping: whatever a pass fails with then is its end. What it left is found again at the next start.
        }
    }

    /// <summary>One pass: every tenant served (and every tenant seen), every company with cycle activity.</summary>
    private async Task CyclePassAsync(PostgresKernel kernel, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var tenants = new HashSet<TenantId>(_workers.Keys);
        if (services.GetService<TenancyGuard>() is { } tenancy)
        {
            // None while the identity store holds more than one tenant outside Development and Testing (#449).
            tenants.UnionWith((await tenancy.TenantsToServeAsync("The cycle settlement pass", cancellationToken).ConfigureAwait(false)).Select(t => new TenantId(t)));
        }

        foreach (var tenant in tenants)
        {
            var companies = await CompaniesAsync(kernel, tenant, InventoryM3bStreams.CostCycleOrderCategory, cancellationToken).ConfigureAwait(false);
            foreach (var attempt in await WorkerOf(kernel, tenant).SettleCyclesAsync(now, companies, cancellationToken).ConfigureAwait(false))
            {
                if (attempt.Outcome == CostBatchOutcome.Refused)
                {
                    LogCycleRefused(logger, attempt.CycleKey, attempt.Period, attempt.Error?.Code ?? "?", attempt.Error?.Message ?? "");
                }
                else
                {
                    LogCycleOutcome(logger, attempt.Outcome, attempt.CycleKey, attempt.Period);
                }
            }
        }
    }

    /// <summary>
    /// The companies with a row in <paramref name="category"/>, whose keys are <c>{company}:...</c>: one read per company,
    /// skipping to the next company's keys.
    /// </summary>
    private static async Task<IReadOnlyCollection<CompanyId>> CompaniesAsync(PostgresKernel kernel, TenantId tenant, string category, CancellationToken cancellationToken)
    {
        var companies = new List<CompanyId>();
        string? after = null;
        while (true)
        {
            var page = await kernel.ListStatesAsync(tenant, category, "", after, 1, cancellationToken).ConfigureAwait(false);
            if (page.Count == 0)
            {
                return companies;
            }

            var prefix = page[0].Stream.Key.Split(':')[0];
            if (Guid.TryParse(prefix, System.Globalization.CultureInfo.InvariantCulture, out var id))
            {
                companies.Add(new CompanyId(id));
            }

            // ';' follows ':' in ordinal order: the next key after every "{company}:..." key.
            after = prefix + ";";
        }
    }

    private static TimeSpan Backoff(TimeSpan interval, int failures) =>
        TimeSpan.FromTicks(Math.Min(Math.Max(interval.Ticks, 1) * Math.Clamp(failures, 1, 1000), TimeSpan.FromMinutes(1).Ticks));

    private async Task HandleAsync(PostgresKernel kernel, RecordedEvent recorded, CancellationToken cancellationToken)
    {
        if (recorded.Event is not (StockMovementPosted or CostApplied or ICostDependants or PeriodOpened or PeriodSoftClosed or PeriodReopened))
        {
            return;
        }

        var audit = await kernel.FindAuditAsync(default, [recorded.CommandId], cancellationToken).ConfigureAwait(false);
        if (audit.Count == 0)
        {
            LogNoAudit(logger, recorded.ContractName, recorded.Stream.ToString(), recorded.CommandId);
            return;
        }

        var attempts = new List<CostBatchAttempt>();
        try
        {
            await WorkerOf(kernel, audit[0].Tenant).HandleAsync(recorded, attempts, cancellationToken).ConfigureAwait(false);
            _failures.TryRemove((recorded.Stream, recorded.Version), out _);
        }
        catch (Exception e) when (!(e is OperationCanceledException && cancellationToken.IsCancellationRequested))
        {
            // An item that failed just as the server stops ended the work at once, so others had no turn. The event is not
            // skipped then: it counts as not delivered, and the next server gets it again.
            cancellationToken.ThrowIfCancellationRequested();

            // A poison event must not hold the subscriber (every item and tenant behind it): a transient failure is
            // delivered again (the caller backs off) up to TransientAttempts times, any other failure is skipped at once.
            // A skipped item and location stays cost pending, so the close still shows it; the next pass, its next movement or
            // a period event tries it again.
            var failures = _failures.AddOrUpdate((recorded.Stream, recorded.Version), 1, (_, n) => n + 1);
            if (IsTransient(e) && failures < TransientAttempts)
            {
                throw;
            }

            _failures.TryRemove((recorded.Stream, recorded.Version), out _);
            foreach (var (item, cause) in FailuresOf(e))
            {
                var company = item?.Company.Value.ToString() ?? InventoryStreams.CompanyOf(recorded.Stream);
                LogSkipped(logger, item?.ItemNo ?? "?", item?.LocationCode ?? "?", company, recorded.ContractName, recorded.Position, failures, cause);
            }
        }
        finally
        {
            // Also when an item failed: the others had their turn, and nothing else tells which of them was refused (#927).
            LogAttempts(attempts);
        }
    }

    /// <summary>What the worker threw, one failure or several: each with the item it names, null when it names none, and its cause.</summary>
    private static IEnumerable<(CostingFailedException? Item, Exception Cause)> FailuresOf(Exception thrown) =>
        from failure in thrown is AggregateException several ? (IEnumerable<Exception>)several.InnerExceptions : [thrown]
        let item = failure as CostingFailedException
        select (item, item?.InnerException ?? failure);

    private void LogAttempts(List<CostBatchAttempt> attempts)
    {
        foreach (var attempt in attempts)
        {
            if (attempt.Outcome == CostBatchOutcome.Refused)
            {
                LogRefused(logger, attempt.ItemNo, attempt.LocationCode, attempt.Company.Value, attempt.FromVersion, attempt.ToVersion, attempt.Error?.Code ?? "?", attempt.Error?.Message ?? "");
            }
            else
            {
                LogOutcome(logger, attempt.Outcome, attempt.ItemNo, attempt.LocationCode, attempt.FromVersion, attempt.ToVersion);
            }
        }
    }

    /// <summary>A kernel conflict or a database error, also when wrapped or one of several: it may pass on the next delivery.</summary>
    private static bool IsTransient(Exception exception) => exception switch
    {
        KernelConflictException or TransientResultException or NpgsqlException => true,
        AggregateException several => several.InnerExceptions.Any(IsTransient),
        { InnerException: { } inner } when !ReferenceEquals(inner, exception) => IsTransient(inner),
        _ => false,
    };

    [LoggerMessage(EventId = 5305, Level = LogLevel.Error, Message = "Costing: {Item} at {Location} of company {Company} failed on {ContractName} at log position {Position} ({Attempts} attempt(s)); the event is skipped and the item stays cost pending until the next pass, its next movement or a period event")]
    private static partial void LogSkipped(ILogger logger, string item, string location, string company, string contractName, long position, int attempts, Exception exception);

    [LoggerMessage(EventId = 5301, Level = LogLevel.Debug, Message = "Costing: {Outcome} for {Item} at {Location}, versions {From}–{To}")]
    private static partial void LogOutcome(ILogger logger, CostBatchOutcome outcome, string item, string location, long from, long to);

    [LoggerMessage(EventId = 5302, Level = LogLevel.Warning, Message = "Costing: cost.adjust for {Item} at {Location} of company {Company}, versions {From}–{To}, was refused {Code} ({Message}); it stays pending until the next pass, movement or period event")]
    private static partial void LogRefused(ILogger logger, string item, string location, Guid company, long from, long to, string code, string message);

    [LoggerMessage(EventId = 5303, Level = LogLevel.Error, Message = "Costing: the worker failed ({Failures} in a row); the event is delivered again after a pause")]
    private static partial void LogFailed(ILogger logger, int failures, Exception exception);

    [LoggerMessage(EventId = 5306, Level = LogLevel.Information, Message = "Costing: cost.settle-cycle {Outcome} for cycle {Cycle}, period {Period}")]
    private static partial void LogCycleOutcome(ILogger logger, CostBatchOutcome outcome, string cycle, string period);

    [LoggerMessage(EventId = 5307, Level = LogLevel.Warning, Message = "Costing: cost.settle-cycle for cycle {Cycle}, period {Period}, was refused {Code} ({Message}); the close stays blocked until it settles")]
    private static partial void LogCycleRefused(ILogger logger, string cycle, string period, string code, string message);

    [LoggerMessage(EventId = 5308, Level = LogLevel.Error, Message = "Costing: the cycle settlement pass failed; the next tick tries again")]
    private static partial void LogCyclePassFailed(ILogger logger, Exception exception);

    [LoggerMessage(EventId = 5304, Level = LogLevel.Warning, Message = "Costing: no audit record for {ContractName} in {Stream} (command {CommandId}); its tenant is unknown, so it is not costed")]
    private static partial void LogNoAudit(ILogger logger, string contractName, string stream, Guid commandId);
}
