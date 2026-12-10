using System.Text.Json;
using PluginSpike.Host;

namespace PluginSpike.Tests;

/// <summary>
/// The design doc says WASI is off. That holds for Rust plugins; plugins built with extism-js
/// import WASI and cannot load without it, and WASI gives them the real clock.
/// </summary>
public class WasiTests
{
    [Fact]
    public void Rust_plugin_runs_with_wasi_off()
    {
        using var host = PluginHost.FromFile(Hosts.Rust, SampleData.Parties(), withWasi: false);

        Assert.True(host.Validate(SampleData.ToJson(SampleData.Invoice())).Ok);
    }

    [Fact]
    public void Js_plugin_does_not_load_with_wasi_off()
    {
        using var host = PluginHost.FromFile(Hosts.Js, SampleData.Parties(), withWasi: false);

        var result = host.Validate(SampleData.ToJson(SampleData.Invoice()));

        Assert.Equal(PluginErrorCodes.LoadFailed, result.Error?.Code);
        Assert.Contains("wasi_snapshot_preview1", result.Error!.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Js_plugin_with_wasi_on_sees_the_real_clock()
    {
        using var host = Hosts.Create(Hosts.Js);

        var output = host.Call("entropy", "").Output!;
        var now = JsonElement.Parse(output).GetProperty("now").GetInt64();

        // Not deterministic: the plugin read the host's wall clock.
        Assert.InRange(DateTimeOffset.FromUnixTimeMilliseconds(now), DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddMinutes(5));
    }
}
