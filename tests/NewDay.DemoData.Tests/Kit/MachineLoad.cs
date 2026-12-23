using System.Globalization;
using System.Runtime.InteropServices;

namespace NewDay.DemoData.Tests;

/// <summary>
/// The machine's load while a timed run works (#916, after #902): the 1-minute load average, read when the run starts,
/// every 15 seconds and when it ends, with the number of cores. A run that is slow on a loaded machine can then be told
/// from a run that is slow on a quiet one. Windows has no load average; there the summary says so.
/// </summary>
internal sealed class MachineLoad : IAsyncDisposable
{
    private readonly List<double> _readings = [];
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _reading;

    private MachineLoad(TimeSpan every)
    {
        Read();
        _reading = ReadEveryAsync(every);
    }

    /// <summary>Starts reading the load.</summary>
    public static MachineLoad Watch() => new(TimeSpan.FromSeconds(15));

    /// <summary>The 1-minute load average now; null where the system has none (Windows).</summary>
    public static double? OneMinute()
    {
        if (OperatingSystem.IsWindows())
        {
            return null;
        }

        var loads = new double[3];
        try
        {
            return GetLoadAverage(loads, loads.Length) >= 1 ? loads[0] : null;
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
        {
            return null;
        }
    }

    /// <summary>Stops reading and says what the load was, e.g. <c>machine load during the run (1-minute average): 3.2 at the start, ...</c>.</summary>
    public async Task<string> StopAsync()
    {
        await StopReadingAsync();
        Read();
        double[] readings;
        lock (_readings)
        {
            readings = [.. _readings];
        }

        var cores = Environment.ProcessorCount;
        return readings.Length == 0
            ? string.Create(CultureInfo.InvariantCulture, $"machine load: this system gives no load average; {cores} cores")
            : string.Create(
                CultureInfo.InvariantCulture,
                $"machine load during the run (1-minute average): {readings[0]:0.0} at the start, {readings.Average():0.0} mean, {readings.Max():0.0} highest, {readings[^1]:0.0} at the end ({readings.Length} readings); {cores} cores");
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        await StopReadingAsync();
        _stop.Dispose();
    }

    private async Task StopReadingAsync()
    {
        if (!_stop.IsCancellationRequested)
        {
            await _stop.CancelAsync();
        }

        await _reading;
    }

    private async Task ReadEveryAsync(TimeSpan every)
    {
        using var timer = new PeriodicTimer(every);
        try
        {
            while (await timer.WaitForNextTickAsync(_stop.Token))
            {
                Read();
            }
        }
        catch (OperationCanceledException)
        {
            // Stopped.
        }
    }

    private void Read()
    {
        if (OneMinute() is { } load)
        {
            lock (_readings)
            {
                _readings.Add(load);
            }
        }
    }

    [DllImport("libc", EntryPoint = "getloadavg")]
    // Search paths matter only on Windows, which never calls this; the attribute satisfies CA5392.
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static extern int GetLoadAverage([Out] double[] loads, int count);
}
