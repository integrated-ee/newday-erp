using System.Text.Json;
using NewDay.Kernel;
using NewDay.Kernel.Testing;

namespace NewDay.Plugins.Tests;

/// <summary>
/// Spec <c>docs/specs/deterministic-wasi.md</c> DW1–DW5 (#179): deterministic WASI layer enabling TypeScript /
/// JavaScript (<c>extism-js</c>) partner plugins to run with <c>WithWasi = false</c>, command-supplied clock and
/// deterministic randomness, identical results and identical fuel on replay, and install-time merging.
/// </summary>
public sealed class DeterministicWasiTests
{
    private static Guid Id() => Guid.NewGuid();

    private static StreamId Account(string no) => StreamId.For(PluginTestDomainModule.AccountCategory, no);

    [Fact]
    public void DW1_DW2_embedded_shim_and_merged_js_plugin_have_zero_wasi_imports()
    {
        var shimBytes = DeterministicWasiLayer.ShimWasmBytes();
        Assert.True(shimBytes.Length > 100);
        Assert.True(WasmBinaryInspector.TryInspect(shimBytes, out var shimInfo, out _));
        Assert.False(shimInfo!.ImportsWasi);
        Assert.Contains(shimInfo.Imports, i => i.Module == "extism:host/user" && i.Name == WasmHostFunctions.WasiClockTimeNs);
        Assert.Contains(shimInfo.Imports, i => i.Module == "extism:host/user" && i.Name == WasmHostFunctions.WasiRandomSeed);

        Assert.True(WasmBinaryInspector.TryInspect(PluginTestFixtures.JsValidatorShimmedWasm, out var jsInfo, out _));
        Assert.False(jsInfo!.ImportsWasi);
        Assert.True(jsInfo.ExportsFunction("validate_deposit"));
        Assert.True(jsInfo.ExportsFunction("probe_determinism"));
        Assert.True(jsInfo.ExportsFunction("spin"));
    }

    [Fact]
    public void DW4_DW5_js_plugin_clock_and_random_return_command_supplied_deterministic_values_across_replays()
    {
        using var host = new WasmPluginHost(
            "acme.js-guard",
            PluginTestFixtures.JsValidatorShimmedWasm,
            [PluginTestDomainModule.AccountCategory],
            limits: new PluginLimits(Fuel: 500_000_000L, MaxMemoryPages: 512, Timeout: TimeSpan.FromSeconds(10)),
            withWasi: false);

        var fixedTimeA = new DateTimeOffset(2026, 6, 15, 10, 30, 0, TimeSpan.Zero);
        var cmdIdA = Guid.Parse("11111111-2222-3333-4444-555555555555");
        var detA = WasmCallDeterminism.FromTimestamp(fixedTimeA, cmdIdA);

        var run1 = host.Call("probe_determinism", "{}", reads: null, catalog: null, determinism: detA);
        Assert.True(run1.Succeeded, run1.Error?.Message);
        var run2 = host.Call("probe_determinism", "{}", reads: null, catalog: null, determinism: detA);
        Assert.True(run2.Succeeded, run2.Error?.Message);

        // Identical bit-for-bit JSON output across runs & replays
        Assert.Equal(run1.Output, run2.Output);

        using var docA = JsonDocument.Parse(run1.Output!);
        Assert.Equal(fixedTimeA.ToUnixTimeMilliseconds(), docA.RootElement.GetProperty("nowMs").GetInt64());
        Assert.Equal("2026-06-15T10:30:00.000Z", docA.RootElement.GetProperty("iso").GetString());
        var r1A = docA.RootElement.GetProperty("r1").GetDouble();
        var r2A = docA.RootElement.GetProperty("r2").GetDouble();
        Assert.InRange(r1A, 0.0, 1.0);
        Assert.InRange(r2A, 0.0, 1.0);
        Assert.NotEqual(r1A, r2A);

        // Different command timestamp -> exact new timestamp (never host wall clock)
        var fixedTimeB = new DateTimeOffset(2027, 1, 2, 0, 0, 0, TimeSpan.Zero);
        var cmdIdB = Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");
        var detB = WasmCallDeterminism.FromTimestamp(fixedTimeB, cmdIdB);
        var runB = host.Call("probe_determinism", "{}", reads: null, catalog: null, determinism: detB);
        Assert.True(runB.Succeeded, runB.Error?.Message);
        using var docB = JsonDocument.Parse(runB.Output!);
        Assert.Equal(fixedTimeB.ToUnixTimeMilliseconds(), docB.RootElement.GetProperty("nowMs").GetInt64());
        Assert.Equal("2027-01-02T00:00:00.000Z", docB.RootElement.GetProperty("iso").GetString());

        // Direct WASI preview1 syscall verification (clock_time_get, random_get, environ_sizes_get, fd_prestat_get, fd_read, proc_exit)
        using var probeHost = new WasmPluginHost("acme.wasi-probe", PluginTestFixtures.WasiProbeShimmedWasm, withWasi: false);
        var pA1 = probeHost.Call("probe_syscalls", "", reads: null, catalog: null, determinism: detA);
        var pA2 = probeHost.Call("probe_syscalls", "", reads: null, catalog: null, determinism: detA);
        var pB = probeHost.Call("probe_syscalls", "", reads: null, catalog: null, determinism: detB);
        Assert.True(pA1.Succeeded, pA1.Error?.Message);
        Assert.Equal(pA1.Output, pA2.Output); // exact replay match for same CommandId & timestamp
        Assert.Equal(80, pA1.Output!.Length);

        var clockA = Convert.ToInt64(pA1.Output[..16], 16);
        var rng1A = pA1.Output[16..32];
        var rng2A = pA1.Output[32..48];
        var envWord = Convert.ToUInt64(pA1.Output[48..64], 16);
        var fsErrWord = Convert.ToUInt64(pA1.Output[64..80], 16);
        Assert.Equal(detA.ClockTimeNs, clockA);
        Assert.NotEqual(rng1A, rng2A); // SplitMix64 advances across words
        Assert.Equal(0UL, envWord); // environ_sizes_get -> count=0, buf_size=0
        Assert.Equal((8UL << 32) | 8UL, fsErrWord); // fd_prestat_get & fd_read -> EBADF (8)

        // Different CommandId produces different deterministic random_get bytes & exact new clock_time_get
        Assert.Equal(detB.ClockTimeNs, Convert.ToInt64(pB.Output![..16], 16));
        Assert.NotEqual(rng1A, pB.Output[16..32]);

        // proc_exit traps cleanly as plugin.trap (never exits host process)
        var exitCall = probeHost.Call("trigger_exit", "", reads: null, catalog: null, determinism: detA);
        Assert.False(exitCall.Succeeded);
        Assert.Equal(PluginErrorCodes.Trap, exitCall.Error!.Code);
    }

    [Fact]
    public void DW5_js_validator_runs_in_kernel_with_identical_results_and_fuel_determinism_on_replay()
    {
        var (key, trust) = PluginTestFixtures.CreateTrust();
        var limits = new PluginLimits(Fuel: 500_000_000L, MaxMemoryPages: 512, Timeout: TimeSpan.FromSeconds(10));
        var bundle = PluginTestFixtures.CreateSignedBundle(
            "acme.js-guard",
            PluginTestFixtures.JsValidatorShimmedWasm,
            key,
            [new ExtensionHookDeclaration(ExtensionHookKind.Validator, "toy.deposit", "validate_deposit")],
            readCategories: [PluginTestDomainModule.AccountCategory],
            limits: limits);

        Assert.True(ExtensionPackageVerifier.Verify(bundle, trust).Succeeded);

        using var plugin = new WasmPluginModule(bundle, trust);

        // Run through InMemoryKernel: valid deposit commits, > 50,000 refused with deterministic date, missing account refused
        var kernel = new InMemoryKernel(new PluginTestDomainModule(), plugin);
        Assert.True(kernel.Execute(TestContexts.Default, CommandPlan.Of(new OpenAccount(Id(), "A1", "Alice"))).Committed);

        var okCmd = new Deposit(Id(), "A1", 1_000m);
        var sim = kernel.Simulate(TestContexts.Default, CommandPlan.Of(okCmd));
        var exec = kernel.Execute(TestContexts.Default, CommandPlan.Of(okCmd));
        Assert.True(sim.Succeeded);
        Assert.True(exec.Committed);

        var overLimit = kernel.Execute(TestContexts.Default, CommandPlan.Of(new Deposit(Id(), "A1", 60_000m)));
        Assert.False(overLimit.Succeeded);
        var limitErr = Assert.Single(overLimit.Errors);
        Assert.Equal("js-guard.amount-limit", limitErr.Code);
        Assert.Equal("2000-01-01", limitErr.Args!["date"]);

        var missingRes = kernel.Execute(TestContexts.Default, CommandPlan.Of(new Deposit(Id(), "MISSING", 10m)));
        Assert.False(missingRes.Succeeded);
        Assert.Equal("js-guard.account-missing", Assert.Single(missingRes.Errors).Code);

        // Fuel determinism on JS runaway loop: two fresh calls with the exact same FuelLimit stop at the exact same progress counter!
        using var fuelHost = new WasmPluginHost(
            "acme.js-fuel",
            PluginTestFixtures.JsValidatorShimmedWasm,
            limits: new PluginLimits(Fuel: 25_000_000L, MaxMemoryPages: 512, Timeout: TimeSpan.FromSeconds(10)),
            withWasi: false);
        var f1 = fuelHost.Call("spin", "{}", reads: null, catalog: null);
        var f2 = fuelHost.Call("spin", "{}", reads: null, catalog: null);
        Assert.False(f1.Succeeded);
        Assert.False(f2.Succeeded);
        Assert.Equal(PluginErrorCodes.FuelExhausted, f1.Error!.Code);
        Assert.Equal(PluginErrorCodes.FuelExhausted, f2.Error!.Code);
        Assert.NotEmpty(f1.Progress);
        Assert.Equal(f1.Progress, f2.Progress);
    }

    [Fact]
    public void DW3_raw_wasi_is_refused_without_merger_and_disallowed_wasi_imports_are_rejected_even_with_merger()
    {
        var (key, trust) = PluginTestFixtures.CreateTrust();

        // Synthetic Wasm importing allowed wasi_snapshot_preview1.clock_time_get + exporting validate_deposit
        var allowedWasiBytes = PluginTestFixtures.BuildSyntheticImportExportWasm(
            "wasi_snapshot_preview1", "clock_time_get", "validate_deposit");
        var allowedWasiBundle = PluginTestFixtures.CreateSignedBundle(
            "acme.js-raw",
            allowedWasiBytes,
            key,
            [new ExtensionHookDeclaration(ExtensionHookKind.Validator, "toy.deposit", "validate_deposit")],
            readCategories: [PluginTestDomainModule.AccountCategory],
            requiresWasi: true);

        // 1. Default verifier (allowWasi=false) refuses raw WASI
        var rawCheck = ExtensionPackageVerifier.Verify(allowedWasiBundle, trust);
        Assert.False(rawCheck.Succeeded);
        Assert.Contains(rawCheck.Errors, e => e.Code == PluginErrorCodes.WasiNotAllowed);

        // 2. Disallowed WASI import (path_open / sock_accept) is refused EVEN when allowWasi=true!
        var evilWasiBytes = PluginTestFixtures.BuildSyntheticImportExportWasm(
            "wasi_snapshot_preview1", "path_open", "validate_deposit");
        var evilWasiBundle = PluginTestFixtures.CreateSignedBundle(
            "acme.js-evil",
            evilWasiBytes,
            key,
            [new ExtensionHookDeclaration(ExtensionHookKind.Validator, "toy.deposit", "validate_deposit")],
            requiresWasi: true);
        var evilCheck = ExtensionPackageVerifier.Verify(evilWasiBundle, trust, allowWasi: true);
        Assert.False(evilCheck.Succeeded);
        Assert.Contains(evilCheck.Errors, e => e.Code == PluginErrorCodes.WasiNotAllowed);

        // Extreme / out-of-range dates fall back safely to DefaultClockTimeNs without throwing or overflowing
        Assert.Equal(WasmCallDeterminism.DefaultClockTimeNs, WasmCallDeterminism.FromTimestamp(DateTimeOffset.MinValue, commandId: Id()).ClockTimeNs);
        Assert.Equal(WasmCallDeterminism.DefaultClockTimeNs, WasmCallDeterminism.FromTimestamp(DateTimeOffset.MaxValue, commandId: Id()).ClockTimeNs);
        Assert.Equal(WasmCallDeterminism.DefaultClockTimeNs, WasmCallDeterminism.FromCommand(TestContexts.Default, null, default(DateOnly)).ClockTimeNs);

        // 3. ExtensionsModule WITHOUT merger refuses requiresWasi=true
        var r1Kernel = new InMemoryKernel(new PluginTestDomainModule(), new ExtensionsModule(trust));
        var installCmd = new InstallExtension(
            Id(),
            allowedWasiBundle.ManifestJson,
            Convert.ToBase64String(allowedWasiBundle.WasmBytes),
            allowedWasiBundle.Signature.Value,
            allowedWasiBundle.Signature.KeyId);
        var r1Res = r1Kernel.Execute(TestContexts.Default, CommandPlan.Of(installCmd));
        Assert.False(r1Res.Succeeded);
        Assert.Contains(r1Res.Errors, e => e.Code == PluginErrorCodes.WasiNotAllowed);

        // 4. ExtensionsModule WITH IDeterministicWasiMerger merges at install time, verifies ZERO WASI imports,
        //    compile-probes with WithWasi=false, and stores the merged deterministic binary!
        var fakeMerger = new StubDeterministicWasiMerger(PluginTestFixtures.JsValidatorShimmedWasm);
        var r2Kernel = new InMemoryKernel(new PluginTestDomainModule(), new ExtensionsModule(trust, allowWasi: false, wasiMerger: fakeMerger));
        var r2Sim = r2Kernel.Simulate(TestContexts.Default, CommandPlan.Of(installCmd));
        Assert.True(r2Sim.Succeeded, string.Join("; ", r2Sim.Errors.Select(e => e.Message)));
        var r2Exec = r2Kernel.Execute(TestContexts.Default, CommandPlan.Of(installCmd));
        Assert.True(r2Exec.Committed, string.Join("; ", r2Exec.Errors.Select(e => e.Message)));
        Assert.True(fakeMerger.CallCount >= 2); // called during simulate and execute

        var installed = r2Kernel.State<InstalledExtensionState>(ExtensionStreams.Package(TestContexts.Default.Tenant, "acme.js-raw"));
        Assert.NotNull(installed);
        Assert.NotNull(installed.MergedWasmDigest);
        Assert.Equal(ExtensionSigner.ComputeDigest(PluginTestFixtures.JsValidatorShimmedWasm), installed.MergedWasmDigest);
        Assert.True(WasmBinaryInspector.TryInspect(Convert.FromBase64String(installed.WasmBase64), out var storedInfo, out _));
        Assert.False(storedInfo!.ImportsWasi);
    }

    private sealed class StubDeterministicWasiMerger(byte[] mergedBytes) : IDeterministicWasiMerger
    {
        public int CallCount { get; private set; }

        public byte[] Merge(byte[] pluginWasmBytes)
        {
            CallCount++;
            return [.. mergedBytes];
        }
    }
}
