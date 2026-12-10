using PluginSpike.Host;

namespace PluginSpike.Tests;

/// <summary>Fuel, memory and time limits, enforced from .NET, each ending in a typed error.</summary>
public class LimitTests
{
    private static long LastProgress(PluginCall call) => call.Progress.Count > 0 ? call.Progress[^1] : 0;

    [Theory]
    [InlineData(Hosts.Chaos, 1_000_000L, 52_000L)]
    [InlineData(Hosts.Js, 5_000_000L, 8_000L)]
    public void Fuel_stops_a_runaway_loop_at_the_same_point_every_time(string file, long fuel, long expectedStop)
    {
        var stops = new List<long>();
        for (var i = 0; i < 5; i++)
        {
            // A new host (new compiled module, new instance) each time: nothing is shared between runs.
            using var host = Hosts.Create(file, limits: new PluginLimits(fuel, TimeSpan.FromSeconds(10), null));
            var call = host.Call("spin", "");

            Assert.Equal(PluginErrorCodes.FuelExhausted, call.Error?.Code);
            stops.Add(LastProgress(call));
        }

        // The loop reports every 1,000 iterations; the same last report on every run and platform.
        Assert.All(stops, s => Assert.Equal(expectedStop, s));
    }

    [Fact]
    public void More_fuel_lets_the_loop_run_proportionally_further()
    {
        using var small = Hosts.Create(Hosts.Chaos, limits: new PluginLimits(1_000_000, null, null));
        using var large = Hosts.Create(Hosts.Chaos, limits: new PluginLimits(2_000_000, null, null));

        var a = LastProgress(small.Call("spin", ""));
        var b = LastProgress(large.Call("spin", ""));

        Assert.InRange(b, a * 19 / 10, a * 21 / 10);
    }

    /// <summary>The smallest fuel budget with which one validate call on a fresh instance succeeds.</summary>
    private static long MinimumFuel(string file, string json)
    {
        long lo = 1, hi = 100_000_000;
        while (lo < hi)
        {
            var mid = (lo + hi) / 2;
            using var host = Hosts.Create(file, limits: new PluginLimits(mid, null, null));
            if (host.Validate(json).Ok)
            {
                hi = mid;
            }
            else
            {
                lo = mid + 1;
            }
        }

        return lo;
    }

    // Measured on Windows 11 and on Linux (Docker, the .NET SDK image CI also uses): the same
    // instruction count on both. The numbers belong to the committed .wasm artifacts; rebuilding
    // a plugin changes them.
    [Theory]
    [InlineData(Hosts.Rust, RustValidateFuel)]
    [InlineData(Hosts.Js, JsValidateFuel)]
    public void A_validator_needs_a_fixed_amount_of_fuel_on_every_platform(string file, long expected)
    {
        var json = SampleData.ToJson(SampleData.Invoice());

        var first = MinimumFuel(file, json);
        Assert.Equal(expected, first);
        Assert.Equal(first, MinimumFuel(file, json));

        using var tooLittle = Hosts.Create(file, limits: new PluginLimits(first - 1, null, null));
        Assert.Equal(PluginErrorCodes.FuelExhausted, tooLittle.Validate(json).Error?.Code);
    }

    public const long RustValidateFuel = 98_569;
    public const long JsValidateFuel = 815_628;

    [Fact]
    public void Fuel_is_enforced_on_a_reused_instance()
    {
        var json = SampleData.ToJson(SampleData.Invoice());
        using var host = Hosts.Create(Hosts.Rust, limits: new PluginLimits(RustValidateFuel - 1, null, null), mode: InstanceMode.Reuse);

        Assert.Equal(PluginErrorCodes.FuelExhausted, host.Validate(json).Error?.Code);
    }

    [Fact]
    public void Fuel_is_refilled_for_each_call_on_a_reused_instance()
    {
        var json = SampleData.ToJson(SampleData.Invoice());

        // Two calls' worth of fuel. If the budget were per instance, the third call would fail.
        using var host = Hosts.Create(Hosts.Rust, limits: new PluginLimits(RustValidateFuel * 2, null, null), mode: InstanceMode.Reuse);

        for (var i = 0; i < 50; i++)
        {
            Assert.True(host.Validate(json).Ok, $"call {i}");
        }
    }

    [Fact]
    public void Known_gap_on_a_reused_instance_the_fuel_a_call_needs_depends_on_earlier_calls()
    {
        // The exact budget that is enough for the first call on an instance is not enough for the
        // second: the plugin's allocator state carries over. Fuel is reproducible per fresh instance.
        var json = SampleData.ToJson(SampleData.Invoice());
        using var host = Hosts.Create(Hosts.Rust, limits: new PluginLimits(RustValidateFuel, null, null), mode: InstanceMode.Reuse);

        Assert.True(host.Validate(json).Ok);
        Assert.Equal(PluginErrorCodes.FuelExhausted, host.Validate(json).Error?.Code);
    }

    [Fact]
    public void Timeout_stops_a_loop_that_burns_no_fuel_budget()
    {
        using var host = Hosts.Create(Hosts.Chaos, limits: new PluginLimits(null, TimeSpan.FromMilliseconds(200), null));

        var call = host.Call("spin_silent", "");

        Assert.Equal(PluginErrorCodes.Timeout, call.Error?.Code);
        Assert.InRange(call.Elapsed, TimeSpan.FromMilliseconds(150), TimeSpan.FromSeconds(5));
    }

    [Fact]
    public void Cancellation_stops_a_running_plugin()
    {
        using var host = Hosts.Create(Hosts.Chaos, limits: PluginLimits.None);
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));

        var call = host.Call("spin_silent", "", cts.Token);

        Assert.Equal(PluginErrorCodes.Cancelled, call.Error?.Code);
        Assert.InRange(call.Elapsed, TimeSpan.FromMilliseconds(150), TimeSpan.FromSeconds(5));
    }

    [Fact]
    public void Memory_limit_refuses_an_allocation_beyond_the_page_cap()
    {
        // 64 pages = 4 MiB.
        using var host = Hosts.Create(Hosts.Chaos, limits: new PluginLimits(null, TimeSpan.FromSeconds(5), 64));

        var within = host.Call("grow", "1");
        var beyond = host.Call("grow", "8");

        Assert.True(within.Ok, within.Error?.ToString());
        Assert.Equal(PluginErrorCodes.MemoryLimit, beyond.Error?.Code);
    }

    [Fact]
    public void Memory_limit_applies_to_the_js_runtime_too()
    {
        // QuickJS needs more than 20 pages (1.25 MiB) to start.
        using var host = Hosts.Create(Hosts.Js, limits: new PluginLimits(null, TimeSpan.FromSeconds(5), 20));

        var result = host.Validate(SampleData.ToJson(SampleData.Invoice()));

        Assert.Equal(PluginErrorCodes.MemoryLimit, result.Error?.Code);
    }
}
