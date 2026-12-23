namespace NewDay.DemoData.Tests;

/// <summary>
/// #916: the timed runs (DD60, DD99, DD114) print the machine's load during the run, read by <see cref="MachineLoad"/>.
/// These check that it reads on the machines the tests run on (macOS, Linux) and says so where it cannot (Windows).
/// </summary>
public sealed class MachineLoadTests
{
    [Fact]
    public void The_1_minute_load_average_is_read_where_the_system_has_one()
    {
        var load = MachineLoad.OneMinute();

        if (OperatingSystem.IsWindows())
        {
            Assert.Null(load);
        }
        else
        {
            Assert.NotNull(load);
            Assert.InRange(load.Value, 0, 100_000);
        }
    }

    [Fact]
    public async Task Watching_says_the_load_at_the_start_and_the_end_with_the_cores()
    {
        await using var load = MachineLoad.Watch();

        var said = await load.StopAsync();

        Assert.EndsWith($"; {Environment.ProcessorCount} cores", said, StringComparison.Ordinal);
        Assert.StartsWith(
            OperatingSystem.IsWindows() ? "machine load: this system gives no load average" : "machine load during the run (1-minute average): ",
            said,
            StringComparison.Ordinal);
        if (!OperatingSystem.IsWindows())
        {
            // One reading when it starts, one when it stops, and one every 15 seconds between.
            var readings = System.Text.RegularExpressions.Regex.Match(said, @"\((\d+) readings\)");
            Assert.True(readings.Success, said);
            Assert.True(int.Parse(readings.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) >= 2, said);
        }
    }
}
