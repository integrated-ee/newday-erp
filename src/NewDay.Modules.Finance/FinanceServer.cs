using System.Globalization;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NewDay.Host;
using NewDay.Host.Identity;
using NewDay.Kernel;

namespace NewDay.Modules.Finance;

/// <summary>
/// The finance module's server edge (docs/specs/auto-pack-updates.md section 4; reached through <see cref="IHostedModule"/>):
/// the pack update worker, which applies the additive steps of newer country pack versions shortly after startup and then
/// every <see cref="CheckIntervalKey"/>; and the number series index (<see cref="NumberSeriesIndexService"/>, #549).
/// </summary>
public static partial class FinanceServer
{
    /// <summary>
    /// Configuration key of the pack update worker's interval (a <see cref="TimeSpan"/> from 100 ms to one day; default
    /// <see cref="DefaultCheckInterval"/>). <see cref="TimeSpan.Zero"/> turns the worker off entirely, the startup run too.
    /// </summary>
    public const string CheckIntervalKey = "CountryPacks:CheckInterval";

    /// <summary>The default interval: one hour.</summary>
    public static readonly TimeSpan DefaultCheckInterval = TimeSpan.FromHours(1);

    /// <summary>Registers the pack update worker when the host has a database (and so the kernel).</summary>
    /// <param name="services">The services.</param>
    /// <param name="context">The host context.</param>
    internal static void AddServices(IServiceCollection services, HostedModuleContext context)
    {
        if (context.HasDatabase)
        {
            services.AddSingleton<PackUpdateFailures>();
            services.AddHostedService<PackUpdateService>();

            // number-series.prefixes/{company} is built once per company (#549): at start-up and after company.create.
            services.AddHostedService<NumberSeriesIndexService>();
        }
    }

    /// <summary>
    /// The configured interval; the default when unset, negative or not a <see cref="TimeSpan"/> (such a value is logged,
    /// and the worker still runs). One that is too long or too short keeps the server from starting (<see cref="PassInterval"/>).
    /// </summary>
    /// <param name="configuration">The configuration, or null.</param>
    /// <param name="logger">Logs a value that is negative or no time.</param>
    internal static TimeSpan CheckInterval(IConfiguration? configuration, ILogger logger)
    {
        if (configuration?[CheckIntervalKey] is { } text && !string.IsNullOrWhiteSpace(text)
            && (!TimeSpan.TryParse(text, CultureInfo.InvariantCulture, out var interval) || interval < TimeSpan.Zero))
        {
            LogInvalidInterval(logger, CheckIntervalKey, text, DefaultCheckInterval);
            return DefaultCheckInterval;
        }

        return PassInterval.OrOff(configuration, CheckIntervalKey, DefaultCheckInterval);
    }

    [LoggerMessage(EventId = 2613, Level = LogLevel.Warning, Message = "{Key} is '{Value}', which is not a non-negative time span; using {Default}")]
    private static partial void LogInvalidInterval(ILogger logger, string key, string value, TimeSpan @default);
}

/// <summary>
/// Runs <see cref="PackUpdateRunner"/> for every tenant the tenancy guard serves: once shortly after startup (a release is a
/// restart), retrying while the database starts, then every <see cref="FinanceServer.CheckIntervalKey"/>. Never inside a
/// person's command or request (spec auto-pack-updates decision 3). Correctness never depends on the interval: the plan ids
/// derive from tenant, company, pack and version, so several servers and ticks commit one run per version.
/// </summary>
internal sealed partial class PackUpdateService(IServiceProvider services, PackUpdateFailures failures, TimeProvider time, ILogger<PackUpdateService> logger) : BackgroundService
{
    /// <summary>Startup attempts while the database may still be starting (as the demo seed).</summary>
    private const int StartupAttempts = 5;

    private readonly TimeProvider _time = time;
    private readonly TimeSpan _every = FinanceServer.CheckInterval(services.GetService<IConfiguration>(), logger);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (_every == TimeSpan.Zero
            || services.GetService<IKernel>() is not { } kernel
            || (services.GetService<IStateStore>() ?? kernel as IStateStore) is not { } states
            || services.GetService<TenancyGuard>() is not { } tenancy)
        {
            return;
        }

        var runner = new PackUpdateRunner(kernel, states, services.GetRequiredService<ModuleCatalog>(), _time, failures, logger);
        try
        {
            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    await TickAsync(runner, tenancy, stoppingToken).ConfigureAwait(false);
                    break;
                }
                catch (Exception e) when (!stoppingToken.IsCancellationRequested && attempt < StartupAttempts)
                {
                    // The database may still be starting (plain dotnet run without Aspire); try again shortly.
                    LogRetry(logger, attempt, e);
                    await Task.Delay(TimeSpan.FromSeconds(2 * attempt), _time, stoppingToken).ConfigureAwait(false);
                }
                catch (Exception e) when (!stoppingToken.IsCancellationRequested)
                {
                    // The next tick tries again; a background service that lets an exception out stops the host.
                    LogTickFailed(logger, e);
                    break;
                }
            }

            using var timer = new PeriodicTimer(_every, _time);
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
            {
                try
                {
                    await TickAsync(runner, tenancy, stoppingToken).ConfigureAwait(false);
                }
                catch (Exception e) when (!stoppingToken.IsCancellationRequested)
                {
                    LogTickFailed(logger, e);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Stopping.
        }
    }

    private static async Task TickAsync(PackUpdateRunner runner, TenancyGuard tenancy, CancellationToken cancellationToken)
    {
        // None while the identity store holds more than one tenant outside Development and Testing (#449).
        foreach (var tenant in await tenancy.TenantsToServeAsync("The pack update worker", cancellationToken).ConfigureAwait(false))
        {
            await runner.RunAsync(new TenantId(tenant), cancellationToken).ConfigureAwait(false);
        }
    }

    [LoggerMessage(EventId = 2611, Level = LogLevel.Warning, Message = "Country packs: the startup run failed (attempt {Attempt}); trying again shortly")]
    private static partial void LogRetry(ILogger logger, int attempt, Exception exception);

    [LoggerMessage(EventId = 2612, Level = LogLevel.Error, Message = "Country packs: the pack update run failed; the next tick tries again")]
    private static partial void LogTickFailed(ILogger logger, Exception exception);
}
