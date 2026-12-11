using System.Text;
using System.Text.Json;
using NewDay.Kernel;
using NewDay.Kernel.Testing;

namespace NewDay.Plugins.Tests;

/// <summary>
/// Spec <c>docs/specs/wasm-plugin-host.md</c> WPH1–WPH10 and WPH32: Extism runtime sandbox limits, fresh instance
/// isolation, trap isolation, host-function exception isolation, binary import checks (WASI off) and reproducible
/// Wasm fixtures without host path leakage (#655).
/// </summary>
public sealed class WasmSandboxTests
{
    [Fact]
    public void WPH1_fresh_instance_per_call_prevents_state_leakage()
    {
        using var host = new WasmPluginHost("test.hooks", PluginTestFixtures.TestHooksWasm);

        var counts = Enumerable.Range(0, 3)
            .Select(_ =>
            {
                var call = host.Call("increment_counter", "{}", null, null);
                Assert.True(call.Succeeded, call.Error?.Message);
                using var doc = JsonDocument.Parse(call.Output!);
                return doc.RootElement.GetProperty("count").GetInt64();
            })
            .ToArray();

        Assert.Equal([1L, 1L, 1L], counts);
    }

    [Fact]
    public void WPH2_fuel_limit_stops_runaway_loop_deterministically_at_identical_progress()
    {
        var limits = new PluginLimits(Fuel: 1_000_000, Timeout: TimeSpan.FromSeconds(5), MaxMemoryPages: 256);
        using var host = new WasmPluginHost("test.hooks", PluginTestFixtures.TestHooksWasm, limits: limits);

        var checkpoints = new List<long>();
        for (var run = 0; run < 5; run++)
        {
            var call = host.Call("burn_fuel", "{\"iterations\":50000000}", null, null);
            Assert.False(call.Succeeded);
            Assert.Equal(PluginErrorCodes.FuelExhausted, call.Error!.Code);
            Assert.NotEmpty(call.Progress);
            checkpoints.Add(call.Progress[^1]);
        }

        Assert.All(checkpoints, p => Assert.Equal(checkpoints[0], p));
    }

    [Fact]
    public void WPH3_memory_page_limit_refuses_excessive_allocation_and_host_stays_healthy()
    {
        // 64 pages = 4 MiB; asking for 8 MiB must hit memory limit.
        var limits = new PluginLimits(Fuel: 200_000_000, Timeout: TimeSpan.FromSeconds(5), MaxMemoryPages: 64);
        using var host = new WasmPluginHost("test.hooks", PluginTestFixtures.TestHooksWasm, limits: limits);

        var failed = host.Call("allocate_memory", "{\"megabytes\":8}", null, null);
        Assert.False(failed.Succeeded);
        Assert.Equal(PluginErrorCodes.MemoryLimit, failed.Error!.Code);

        // Subsequent small call succeeds cleanly.
        var healthy = host.Call("increment_counter", "{}", null, null);
        Assert.True(healthy.Succeeded, healthy.Error?.Message);
    }

    [Fact]
    public void WPH4_wall_clock_timeout_stops_loop_when_fuel_is_unbounded()
    {
        var limits = new PluginLimits(Fuel: null, Timeout: TimeSpan.FromMilliseconds(150), MaxMemoryPages: 256);
        using var host = new WasmPluginHost("test.hooks", PluginTestFixtures.TestHooksWasm, limits: limits);

        var call = host.Call("burn_fuel", "{\"iterations\":1000000000}", null, null);
        Assert.False(call.Succeeded);
        Assert.Equal(PluginErrorCodes.Timeout, call.Error!.Code);
    }

    [Fact]
    public void WPH5_cancellation_stops_running_plugin_with_cancelled_error()
    {
        var limits = new PluginLimits(Fuel: null, Timeout: TimeSpan.FromSeconds(10), MaxMemoryPages: 256);
        using var host = new WasmPluginHost("test.hooks", PluginTestFixtures.TestHooksWasm, limits: limits);
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));

        var call = host.Call("burn_fuel", "{\"iterations\":1000000000}", null, null, cts.Token);
        Assert.False(call.Succeeded);
        Assert.Equal(PluginErrorCodes.Cancelled, call.Error!.Code);
    }

    [Fact]
    public void WPH6_a_hundred_traps_in_a_row_return_typed_errors_and_never_stop_host()
    {
        using var host = new WasmPluginHost("test.hooks", PluginTestFixtures.TestHooksWasm);

        for (var i = 0; i < 100; i++)
        {
            var trapped = host.Call("trap_unreachable", "{}", null, null);
            Assert.False(trapped.Succeeded);
            Assert.Equal(PluginErrorCodes.Trap, trapped.Error!.Code);
        }

        var healthy = host.Call("increment_counter", "{}", null, null);
        Assert.True(healthy.Succeeded, healthy.Error?.Message);
    }

    [Fact]
    public void WPH7_host_function_exception_never_crosses_ffi_and_returns_typed_error()
    {
        using var host = new WasmPluginHost("test.hooks", PluginTestFixtures.TestHooksWasm, allowedReadCategories: ["toy.account"]);
        var catalog = ModuleCatalog.Build([new PluginTestDomainModule()]);
        var throwingReads = new ThrowingReadContext();

        var call = host.Call("call_read_stream", "{\"category\":\"toy.account\",\"key\":\"A1\"}", throwingReads, catalog);

        Assert.False(call.Succeeded);
        Assert.Equal(PluginErrorCodes.HostFunctionFailed, call.Error!.Code);
        Assert.Contains("Simulated store outage", call.Error.Message, StringComparison.Ordinal);

        // Host remains operational afterwards.
        Assert.True(host.Call("increment_counter", "{}", null, null).Succeeded);
    }

    [Fact]
    public void WPH8_malformed_or_inconsistent_validator_output_refuses_with_invalid_output()
    {
        var (key, trust) = PluginTestFixtures.CreateTrust();

        var malformedBundle = PluginTestFixtures.CreateSignedBundle(
            "acme.bad-json",
            PluginTestFixtures.TestHooksWasm,
            key,
            [new ExtensionHookDeclaration(ExtensionHookKind.Validator, "toy.deposit", "invalid_json_output")]);

        using var malformedPlugin = new WasmPluginModule(malformedBundle, trust);
        Scenario.For(new PluginTestDomainModule(), malformedPlugin)
            .Given(PluginTestDomainModule.Account("A1"), new AccountOpened("A1", "Alice"))
            .When(new Deposit(Guid.NewGuid(), "A1", 10m))
            .ThenRefused(PluginErrorCodes.InvalidOutput);

        var inconsistentBundle = PluginTestFixtures.CreateSignedBundle(
            "acme.inconsistent-json",
            PluginTestFixtures.TestHooksWasm,
            key,
            [new ExtensionHookDeclaration(ExtensionHookKind.Validator, "toy.deposit", "inconsistent_validation_output")]);

        using var inconsistentPlugin = new WasmPluginModule(inconsistentBundle, trust);
        Scenario.For(new PluginTestDomainModule(), inconsistentPlugin)
            .Given(PluginTestDomainModule.Account("A1"), new AccountOpened("A1", "Alice"))
            .When(new Deposit(Guid.NewGuid(), "A1", 10m))
            .ThenRefused(PluginErrorCodes.InvalidOutput);
    }

    [Fact]
    public void WPH9_wasi_importing_binary_is_refused_with_wasi_not_allowed()
    {
        var (key, trust) = PluginTestFixtures.CreateTrust();
        var wasiWasm = PluginTestFixtures.BuildSyntheticImportWasm("wasi_snapshot_preview1", "clock_time_get");
        var bundle = PluginTestFixtures.CreateSignedBundle("acme.wasi-plugin", wasiWasm, key, []);

        var verification = ExtensionPackageVerifier.Verify(bundle, trust);

        Assert.False(verification.Succeeded);
        Assert.Contains(verification.Errors, e => e.Code == PluginErrorCodes.WasiNotAllowed);
    }

    [Fact]
    public void WPH10_unknown_host_import_is_refused_with_unknown_import()
    {
        var (key, trust) = PluginTestFixtures.CreateTrust();
        var badImportWasm = PluginTestFixtures.BuildSyntheticImportWasm("extism:host/user", "execute_sql");
        var bundle = PluginTestFixtures.CreateSignedBundle("acme.bad-import", badImportWasm, key, []);

        var verification = ExtensionPackageVerifier.Verify(bundle, trust);

        Assert.False(verification.Succeeded);
        Assert.Contains(verification.Errors, e => e.Code == PluginErrorCodes.UnknownImport);
    }

    [Fact]
    public void WPH32_committed_wasm_fixtures_contain_no_local_host_paths()
    {
        foreach (var fileName in new[] { "test_hooks.wasm", "invoice_guard.wasm", "quality_inspection.wasm", "wasi_probe_shimmed.wasm" })
        {
            var raw = Encoding.Latin1.GetString(File.ReadAllBytes(PluginTestFixtures.WasmPath(fileName)));
            Assert.DoesNotContain(@"C:\Users\", raw, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(@"/Users/", raw, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotMatch(@"/home/(?!builder\b)[a-zA-Z0-9._-]+", raw);
        }

        var shimRaw = Encoding.Latin1.GetString(DeterministicWasiLayer.ShimWasmBytes());
        Assert.DoesNotContain(@"C:\Users\", shimRaw, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(@"/Users/", shimRaw, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotMatch(@"/home/(?!builder\b)[a-zA-Z0-9._-]+", shimRaw);

        // extism-js upstream ships prebuilt QuickJS compiled on GitHub Actions (/home/runner/); verify zero personal paths.
        var jsRaw = Encoding.Latin1.GetString(PluginTestFixtures.JsValidatorShimmedWasm);
        Assert.DoesNotContain(@"C:\Users\", jsRaw, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(@"/Users/", jsRaw, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotMatch(@"/home/(?!(?:builder|runner)\b)[a-zA-Z0-9._-]+", jsRaw);
    }

    [Fact]
    public void Calling_disposed_host_throws_ObjectDisposedException()
    {
        var host = new WasmPluginHost("test.hooks", PluginTestFixtures.TestHooksWasm);
        host.Dispose();

        Assert.Throws<ObjectDisposedException>(() => host.Call("increment_counter", "{}", null, null));
    }

    [Fact]
    public void PluginJson_refuses_comma_thousands_separators_in_decimal_strings()
    {
        // "1,005" (decimal comma) must NOT be silently scaled 1000x to 1005m.
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<decimal>("\"1,005\"", PluginJson.Options));
        Assert.Equal(1.005m, JsonSerializer.Deserialize<decimal>("\"1.005\"", PluginJson.Options));
    }

    [Fact]
    public void ExtensionTrustStore_empty_singleton_is_immutable()
    {
        var pair = ExtensionKeyPair.Generate("rogue");
        Assert.Throws<InvalidOperationException>(() => ExtensionTrustStore.Empty.Add(pair));
        Assert.Empty(ExtensionTrustStore.Empty.KeyIds);
    }

    private sealed class ThrowingReadContext : IReadContext
    {
        public CommandContext Context => TestContexts.Default;

        public TState? Get<TState>(StreamId stream)
            where TState : class => throw new InvalidOperationException("Simulated store outage.");

        public TState? GetVersion<TState>(StreamId record, long version)
            where TState : class => throw new InvalidOperationException("Simulated store outage.");

        public TValue Use<TState, TValue>(StreamId stream, Func<TState?, TValue> select)
            where TState : class => throw new InvalidOperationException("Simulated store outage.");

        public TResult Provide<TRequest, TResult>(ProviderSlot<TRequest, TResult> slot, TRequest request) =>
            throw new InvalidOperationException("Simulated store outage.");
    }
}
