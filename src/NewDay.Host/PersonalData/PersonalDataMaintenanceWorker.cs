using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NewDay.Kernel;

namespace NewDay.Host.PersonalData;

/// <summary>
/// Runs the kernel's personal-data maintenance (spec personal-data decision 5, PD27) once a day: shreds the document key
/// of every subject erased during retention whose retention has ended. The kernel also runs it at every start. Idempotent,
/// so a restart or a second server repeats nothing. The interval is <c>PersonalData:MaintenanceHours</c> (default 24).
/// </summary>
/// <param name="services">The host's services (the kernel).</param>
/// <param name="time">The clock.</param>
public sealed partial class PersonalDataMaintenanceWorker(IServiceProvider services, TimeProvider time) : BackgroundService
{
    /// <summary>Configuration key of the interval in hours, at most 24.</summary>
    public const string IntervalHoursKey = "PersonalData:MaintenanceHours";

    private readonly TimeSpan _every = PassInterval.Of(services.GetService<IConfiguration>(), IntervalHoursKey, 24, TimeSpan.FromHours(1));

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var logger = services.GetService<ILogger<PersonalDataMaintenanceWorker>>() ?? Microsoft.Extensions.Logging.Abstractions.NullLogger<PersonalDataMaintenanceWorker>.Instance;
        using var timer = new PeriodicTimer(_every, time);
        try
        {
            do
            {
                try
                {
                    if (services.GetService<IKernel>() is IPersonalDataMaintenance maintenance)
                    {
                        var shredded = await maintenance.RunPersonalDataMaintenanceAsync(stoppingToken).ConfigureAwait(false);
                        LogRan(logger, shredded);
                    }
                }
                catch (Exception e) when (!stoppingToken.IsCancellationRequested)
                {
                    // A background service that lets an exception out stops the host: log and try again on the next tick.
                    LogFailed(logger, e);
                }
            }
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Stopping.
        }
    }

    [LoggerMessage(EventId = 5101, Level = LogLevel.Information, Message = "Personal data maintenance shredded {Count} document keys.")]
    private static partial void LogRan(ILogger logger, int count);

    [LoggerMessage(EventId = 5102, Level = LogLevel.Error, Message = "Personal data maintenance failed; it runs again on the next tick.")]
    private static partial void LogFailed(ILogger logger, Exception exception);
}
