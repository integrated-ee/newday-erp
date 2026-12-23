using System.Data.Common;
using NewDay.Kernel;
using NewDay.Kernel.Testing;

namespace NewDay.Plugins.Tests;

/// <summary>
/// Spec docs/specs/wasm-plugin-host.md WPH46 and WPH47 (#1026): a fault of the platform inside a plugin's read comes out of the
/// call as it is, so it is retried and reported like the same fault in one of our own modules, never as the plugin's error.
/// </summary>
public sealed class WasmPlatformFaultTests
{
    private const string Read = "{\"category\":\"toy.account\",\"key\":\"A1\",\"version\":1}";

    public static TheoryData<string, string> ReadsAndFaults()
    {
        var data = new TheoryData<string, string>();
        foreach (var export in new[] { "call_read_stream", "call_read_stream_with_version", "call_read_record_version" })
        {
            foreach (var fault in new[] { "database", "timeout", "lost key", "cancellation" })
            {
                data.Add(export, fault);
            }
        }

        return data;
    }

    private static WasmPluginHost Host() => new("test.hooks", PluginTestFixtures.TestHooksWasm, allowedReadCategories: ["toy.account"]);

    [Theory]
    [MemberData(nameof(ReadsAndFaults))]
    public void WPH46_a_fault_of_the_platform_in_a_read_comes_out_as_it_is_and_the_host_stays_alive(string export, string kind)
    {
        // [SCENARIO] WPH46
        Exception fault = kind switch
        {
            "database" => new DatabaseGoneException(),
            "timeout" => new TimeoutException("the database did not answer in time"),
            "lost key" => new PersonalDataKeyMissingException("the key is gone"),
            _ => new OperationCanceledException("stopped"),
        };
        using var host = Host();
        var catalog = ModuleCatalog.Build([new PluginTestDomainModule()]);

        Assert.Same(fault, Assert.ThrowsAny<Exception>(() => host.Call(export, Read, new FaultyReads(fault), catalog)));

        Assert.True(host.Call("increment_counter", "{}", null, null).Succeeded);
    }

    [Fact]
    public void WPH47_a_read_the_plugin_itself_asks_wrongly_stays_the_plugins_error()
    {
        // [SCENARIO] WPH47: the store would fail, but the plugin never reaches it.
        using var host = Host();
        var catalog = ModuleCatalog.Build([new PluginTestDomainModule()]);
        var reads = new FaultyReads(new DatabaseGoneException());

        var forbidden = host.Call("call_read_stream", "{\"category\":\"toy.other\",\"key\":\"A1\"}", reads, catalog);
        var malformed = host.Call("call_read_stream", "{\"category\":\"toy.account\",\"key\":\"\"}", reads, catalog);

        Assert.Equal(PluginErrorCodes.ReadNotPermitted, forbidden.Error?.Code);
        Assert.Equal(PluginErrorCodes.HostFunctionFailed, malformed.Error?.Code);
    }

    private sealed class DatabaseGoneException() : DbException("the connection is gone");

    /// <summary>Reads whose store fails with the given exception.</summary>
    private sealed class FaultyReads(Exception fault) : IReadContext
    {
        public CommandContext Context => TestContexts.Default;

        public TState? Get<TState>(StreamId stream)
            where TState : class => throw fault;

        public (TState? State, long Version) GetWithVersion<TState>(StreamId stream)
            where TState : class => throw fault;

        public TState? GetVersion<TState>(StreamId record, long version)
            where TState : class => throw fault;

        public TValue Use<TState, TValue>(StreamId stream, Func<TState?, TValue> select)
            where TState : class => throw fault;

        public TResult Provide<TRequest, TResult>(ProviderSlot<TRequest, TResult> slot, TRequest request) => throw fault;
    }
}
