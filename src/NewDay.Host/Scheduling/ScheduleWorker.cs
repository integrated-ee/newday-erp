using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NewDay.Host.Identity;
using NewDay.Kernel;

namespace NewDay.Host.Scheduling;

/// <summary>
/// The host's scheduler worker (spec docs/specs/slice-2/currencies.md X23): a hosted service that calls
/// <see cref="ScheduleRunner.RunDueAsync"/> for every tenant on a regular tick. It holds no state of its
/// own: what is due comes from the run streams, so a restart or a second server repeats nothing (X70).
/// The tick is <c>Scheduler:TickSeconds</c> (default 60); correctness never depends on it. Without a
/// kernel (no database) it does nothing.
/// </summary>
public sealed partial class ScheduleWorker : BackgroundService
{
    /// <summary>Configuration key of the tick interval in seconds, at most a day.</summary>
    public const string TickSecondsKey = "Scheduler:TickSeconds";

    private readonly IServiceProvider _services;
    private readonly TimeProvider _time;
    private readonly ILogger<ScheduleWorker> _logger;
    private readonly TimeSpan _tick;

    /// <summary>Creates the worker.</summary>
    /// <param name="services">The host's services (the kernel, the catalog, the principal check, the inputs).</param>
    /// <param name="time">The clock.</param>
    public ScheduleWorker(IServiceProvider services, TimeProvider time)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _logger = services.GetService<ILogger<ScheduleWorker>>() ?? Microsoft.Extensions.Logging.Abstractions.NullLogger<ScheduleWorker>.Instance;
        _tick = PassInterval.Of(services.GetService<IConfiguration>(), TickSecondsKey, 60, TimeSpan.FromSeconds(1));
    }

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (_services.GetService<ModuleCatalog>() is { } catalog)
        {
            foreach (var command in MissingScheduledInputs(catalog, _services.GetServices<IScheduledInput>()))
            {
                LogInputMissing(_logger, command);
            }
        }

        using var timer = new PeriodicTimer(_tick, _time);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
            {
                try
                {
                    await TickAsync(stoppingToken).ConfigureAwait(false);
                }
                catch (Exception e) when (!stoppingToken.IsCancellationRequested)
                {
                    // A background service that lets an exception out stops the host (spec X26): log and tick again.
                    LogFailed(_logger, "-", e);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Stopping.
        }
    }

    /// <summary>One tick: every tenant's due occurrences. Failures are logged; the next tick tries again.</summary>
    /// <param name="cancellationToken">Cancels the tick.</param>
    public async Task TickAsync(CancellationToken cancellationToken)
    {
        if (_services.GetService<IKernel>() is not { } kernel || kernel is not IStateStore states || kernel is not IKernelHistory history)
        {
            return;
        }

        var runner = new ScheduleRunner(
            kernel,
            _services.GetRequiredService<ModuleCatalog>(),
            states,
            history,
            _services.GetRequiredService<ISchedulePrincipals>(),
            _time,
            _services.GetServices<IScheduledInput>(),
            _services.GetService<ICommandAccess>());
        IReadOnlyList<Guid> tenants;
        try
        {
            // None while the identity store holds more than one tenant outside Development and Testing (#449).
            tenants = await _services.GetRequiredService<TenancyGuard>().TenantsToServeAsync("The scheduler", cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e) when (!cancellationToken.IsCancellationRequested)
        {
            LogFailed(_logger, "-", e);
            return;
        }

        foreach (var tenant in tenants)
        {
            IReadOnlyList<ScheduleRunReport> reports;
            try
            {
                reports = await runner.RunDueAsync(new TenantId(tenant), cancellationToken).ConfigureAwait(false);
            }
            catch (ScheduleRunException e)
            {
                // Some schedules failed (their occurrences stay due); the others' reports are still logged.
                reports = e.Reports;
                LogFailed(_logger, tenant.ToString("D"), e);
            }
            catch (Exception e) when (!cancellationToken.IsCancellationRequested)
            {
                reports = [];
                LogFailed(_logger, tenant.ToString("D"), e);
            }

            foreach (var report in reports)
            {
                LogRecorded(_logger, report.Code, report.Company, report.Occurrence, report.Outcome);
            }
        }
    }

    /// <summary>
    /// The commands whose module declares a scheduled input (<see cref="ModuleCatalog.ScheduledInputCommands"/>) but for
    /// which no <see cref="IScheduledInput"/> is registered: their schedules save but every run is refused.
    /// </summary>
    /// <param name="catalog">The catalog.</param>
    /// <param name="inputs">The registered inputs.</param>
    public static IReadOnlyList<string> MissingScheduledInputs(ModuleCatalog catalog, IEnumerable<IScheduledInput> inputs)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(inputs);
        var registered = inputs.Select(i => i.Command).ToHashSet(StringComparer.Ordinal);
        return [.. catalog.ScheduledInputCommands
            .Select(t => catalog.CommandName(t))
            .OfType<string>()
            .Where(name => !registered.Contains(name))
            .Order(StringComparer.Ordinal)];
    }

    [LoggerMessage(EventId = 4703, Level = LogLevel.Error, Message = "No scheduled input is registered for {Command}: its module declares one, so its scheduled runs cannot be prepared")]
    private static partial void LogInputMissing(ILogger logger, string command);

    [LoggerMessage(EventId = 4701, Level = LogLevel.Information, Message = "Schedule {Code} in company {Company}: occurrence {Occurrence} {Outcome}")]
    private static partial void LogRecorded(ILogger logger, string code, CompanyId company, DateTimeOffset occurrence, ScheduleRunOutcome outcome);

    [LoggerMessage(EventId = 4702, Level = LogLevel.Error, Message = "Scheduler tick failed for tenant {Tenant}")]
    private static partial void LogFailed(ILogger logger, string tenant, Exception exception);
}
