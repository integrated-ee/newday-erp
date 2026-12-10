using PluginSpike.Host;

namespace PluginSpike.Tests;

/// <summary>A plugin that traps, errors, returns garbage or meets a failing host function gives a typed error; the host keeps running.</summary>
public class FailureTests
{
    [Fact]
    public void A_trap_is_a_typed_error()
    {
        using var host = Hosts.Create(Hosts.Chaos);

        var call = host.Call("trap", "");

        Assert.Equal(PluginErrorCodes.Trap, call.Error?.Code);
        Assert.Equal("trap", call.Error?.Function);
        Assert.Null(call.Output);
    }

    [Fact]
    public void A_thousand_traps_do_not_disturb_the_host_or_other_plugins()
    {
        using var chaos = Hosts.Create(Hosts.Chaos, mode: InstanceMode.Reuse);
        using var validator = Hosts.Create(Hosts.Rust);
        var json = SampleData.ToJson(SampleData.Invoice());

        for (var i = 0; i < 1_000; i++)
        {
            Assert.Equal(PluginErrorCodes.Trap, chaos.Call("trap", "").Error?.Code);
        }

        Assert.True(validator.Validate(json).Ok);

        // The reused instance is replaced after a failure: a global counter starts again at 1.
        Assert.Equal("1", chaos.Call("counter", "").Output);
        Assert.Equal("2", chaos.Call("counter", "").Output);
        Assert.Equal(PluginErrorCodes.Trap, chaos.Call("trap", "").Error?.Code);
        Assert.Equal("1", chaos.Call("counter", "").Output);
    }

    [Fact]
    public void A_js_exception_is_a_typed_error_with_the_message()
    {
        using var host = Hosts.Create(Hosts.Js);

        var call = host.Call("trap", "");

        Assert.Equal(PluginErrorCodes.Failed, call.Error?.Code);
        Assert.Contains("boom", call.Error!.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void An_error_returned_through_the_pdk_keeps_its_message()
    {
        using var host = Hosts.Create(Hosts.Chaos);

        var call = host.Call("fail", "");

        Assert.Equal(PluginErrorCodes.Failed, call.Error?.Code);
        Assert.Contains("validator refused: missing config", call.Error!.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Output_that_is_not_the_contract_is_a_typed_error()
    {
        using var host = Hosts.Create(Hosts.Chaos);

        var result = host.CallJson<ValidationResult>("bad_output", "", r => r.Errors is not null);

        Assert.Equal(PluginErrorCodes.InvalidOutput, result.Error?.Code);
        Assert.Null(result.Value);
    }

    [Fact]
    public void Calling_an_export_that_does_not_exist_is_a_typed_error()
    {
        using var host = Hosts.Create(Hosts.Rust);

        var call = host.Call("no_such_export", "");

        Assert.Equal(PluginErrorCodes.Failed, call.Error?.Code);
        Assert.Contains("no_such_export", call.Error!.Message, StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(Hosts.Validators), MemberType = typeof(Hosts))]
    public void A_host_function_that_throws_fails_the_call_without_crashing_the_process(string file)
    {
        using var host = Hosts.Create(file, parties: new ThrowingPartyDirectory());

        var result = host.Validate(SampleData.ToJson(SampleData.Invoice()));

        Assert.Equal(PluginErrorCodes.HostFunctionFailed, result.Error?.Code);
        Assert.Contains("read model unavailable", result.Error!.Message, StringComparison.Ordinal);
        Assert.Null(result.Value);
    }

    [Fact]
    public void A_call_after_dispose_is_a_typed_error_not_an_exception()
    {
        var host = Hosts.Create(Hosts.Rust);
        host.Dispose();

        var call = host.Call("validate", SampleData.ToJson(SampleData.Invoice()));

        Assert.Equal(PluginErrorCodes.Failed, call.Error?.Code);
    }

    [Theory]
    [InlineData("""{"valid":true,"errors":[{"code":"X","field":"f","rule":"r","suggestion":null}]}""")]
    [InlineData("""{"valid":false,"errors":[]}""")]
    [InlineData("""{"valid":false,"errors":[{"code":null,"field":"f","rule":"r","suggestion":null}]}""")]
    [InlineData("""{"valid":false,"errors":[{"code":"X","field":"","rule":"r","suggestion":null}]}""")]
    public void An_inconsistent_validation_result_is_not_accepted(string json)
    {
        var result = System.Text.Json.JsonSerializer.Deserialize<ValidationResult>(json, PluginSpike.Host.Json.Options)!;

        Assert.False(PluginHost.IsConsistent(result));
    }

    [Fact]
    public void Known_gap_a_plugin_can_imitate_a_runtime_error_through_its_message()
    {
        // The .NET SDK reports a plugin's own error and the runtime's fuel error as the same
        // exception carrying only text. A plugin can therefore make its failure look like fuel
        // exhaustion. Recorded in the results; the fix needs structured errors from the SDK.
        using var host = Hosts.Create(Hosts.Chaos);

        var call = host.Call("spoof", "");

        Assert.Equal(PluginErrorCodes.FuelExhausted, call.Error?.Code);
    }

    [Fact]
    public void Known_gap_a_reused_instance_keeps_plugin_state_between_calls()
    {
        using var reused = Hosts.Create(Hosts.Chaos, mode: InstanceMode.Reuse);
        using var fresh = Hosts.Create(Hosts.Chaos, mode: InstanceMode.FreshPerCall);

        var reusedCounts = Enumerable.Range(0, 3).Select(_ => reused.Call("counter", "").Output).ToList();
        var freshCounts = Enumerable.Range(0, 3).Select(_ => fresh.Call("counter", "").Output).ToList();

        Assert.Equal(["1", "2", "3"], reusedCounts);
        Assert.Equal(["1", "1", "1"], freshCounts);
    }
}
