using System.Text.Json;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Plugins.Tests.PluginTestDomainModule;

namespace NewDay.Plugins.Tests;

/// <summary>
/// Spec docs/specs/wasm-plugin-host.md WPH49 to WPH52 (#1046): a plugin's time limit counts the time that the plugin runs, not
/// the time that the store takes for its reads, and a call that runs out of time ends no other call.
/// </summary>
public sealed class WasmTimeLimitTests
{
    private const string TheAccount = "{\"category\":\"toy.account\",\"key\":\"A1\",\"version\":1}";

    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(1);

    /// <summary>Longer than <see cref="Limit"/>.</summary>
    private static readonly TimeSpan Slow = TimeSpan.FromSeconds(1.5);

    /// <summary>How long a test waits for something that must happen.</summary>
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    private static readonly CommandContext OneTenant = TestContexts.Default;

    private static readonly CommandContext AnotherTenant = TestContexts.Default with
    {
        Tenant = new TenantId(new Guid("00000000-0000-0000-0000-0000000000b1")),
        Company = new CompanyId(new Guid("00000000-0000-0000-0000-0000000000c2")),
    };

    private static WasmPluginHost Host(byte[] wasm) =>
        new("test.time", wasm, allowedReadCategories: [AccountCategory], new PluginLimits(Fuel: null, Limit, MaxMemoryPages: 256));

    private static ModuleCatalog Catalog() => ModuleCatalog.Build([new PluginTestDomainModule()]);

    [Theory]
    [InlineData("call_read_stream")]
    [InlineData("call_read_stream_with_version")]
    [InlineData("call_read_record_version")]
    public void WPH49_a_read_that_takes_longer_than_the_plugins_limit_is_answered(string export)
    {
        // [SCENARIO] WPH49
        using var host = Host(PluginTestFixtures.TestHooksWasm);

        var call = host.Call(export, TheAccount, new Store(OneTenant, () => Thread.Sleep(Slow)), Catalog());

        Assert.True(call.Succeeded, $"{call.Error?.Code} after {call.Elapsed.TotalMilliseconds:F0} ms");
        using var answer = JsonDocument.Parse(call.Output!);
        Assert.Equal("5", answer.RootElement.GetProperty("state").GetProperty("balance").GetString());
    }

    [Fact]
    public void WPH49_a_command_whose_plugin_waits_for_the_store_is_decided()
    {
        // [SCENARIO] WPH49, through the plan runner: the plugin's validator reads the account, and the store takes its time.
        using var plugin = DepositGuard();
        var catalog = ModuleCatalog.Build([new PluginTestDomainModule(), plugin]);

        var outcome = Decide(catalog, OneTenant, () => Thread.Sleep(Slow));

        Assert.True(outcome.Succeeded, Errors(outcome));
        Assert.Equal(new Deposited("A1", 5m), Assert.Single(outcome.Events).Event);
    }

    [Fact]
    public async Task WPH52_a_call_that_runs_out_of_time_does_not_end_another_tenants_call()
    {
        // [SCENARIO] WPH52: one tenant's call never ends. Another tenant's call starts half a limit later and is in the store
        // when the first one is stopped.
        var ct = TestContext.Current.CancellationToken;
        using var host = Host(HandWrittenPlugin.Wasm);
        using var firstRuns = new ManualResetEventSlim();
        using var firstEnded = new ManualResetEventSlim();

        var first = Alone(() =>
        {
            var ended = host.Call(HandWrittenPlugin.ReadThenHang, TheAccount, new Store(OneTenant, firstRuns.Set), Catalog());
            firstEnded.Set();
            return ended;
        });
        Assert.True(firstRuns.Wait(Patience, ct));
        await Task.Delay(Limit / 2, ct);
        var second = await Alone(() => host.Call(HandWrittenPlugin.Read, TheAccount, new Store(AnotherTenant, () => firstEnded.Wait(Patience, ct)), Catalog()));

        Assert.Equal(PluginErrorCodes.Timeout, (await first).Error?.Code);
        Assert.True(second.Succeeded, $"{second.Error?.Code} after {second.Elapsed.TotalMilliseconds:F0} ms of {Limit.TotalMilliseconds:F0}");
        Assert.Contains("Alice", second.Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task WPH52_a_command_is_decided_although_another_tenants_call_of_the_plugin_ran_out_of_time()
    {
        // [SCENARIO] WPH52, through the plan runner
        var ct = TestContext.Current.CancellationToken;
        using var plugin = DepositGuard();
        var catalog = ModuleCatalog.Build([new PluginTestDomainModule(), plugin]);
        using var firstEnded = new ManualResetEventSlim();

        var first = Alone(() =>
        {
            var ended = plugin.Host.Call("burn_fuel", "{\"iterations\":1000000000000}", null, null);
            firstEnded.Set();
            return ended;
        });
        await Task.Delay(Limit / 2, ct);
        var outcome = await Alone(() => Decide(catalog, AnotherTenant, () => firstEnded.Wait(Patience, ct)));

        Assert.Equal(PluginErrorCodes.Timeout, (await first).Error?.Code);
        Assert.True(outcome.Succeeded, Errors(outcome));
        Assert.Equal(new Deposited("A1", 5m), Assert.Single(outcome.Events).Event);
    }

    /// <summary>A plugin whose enforcing validator reads the account of a deposit.</summary>
    private static WasmPluginModule DepositGuard()
    {
        var (key, trust) = PluginTestFixtures.CreateTrust();
        var bundle = PluginTestFixtures.CreateSignedBundle(
            "acme.deposit-guard",
            PluginTestFixtures.TestHooksWasm,
            key,
            [new ExtensionHookDeclaration(ExtensionHookKind.Validator, "toy.deposit", "validate_deposit")],
            readCategories: [AccountCategory]);
        return new WasmPluginModule(bundle, trust, new PluginLimits(Fuel: null, Limit, MaxMemoryPages: 256));
    }

    private static PlanOutcome Decide(ModuleCatalog catalog, CommandContext context, Action wait) =>
        new PlanRunner(catalog).Run(context, CommandPlan.Of(new Deposit(Guid.NewGuid(), "A1", 5m)), new SlowView(wait), new NoSeries());

    private static string Errors(PlanOutcome outcome) => string.Join("; ", outcome.Steps.SelectMany(s => s.Errors).Select(e => $"{e.Code}: {e.Message}"));

    /// <summary>Runs on a thread of its own, because a call blocks its thread.</summary>
    private static Task<T> Alone<T>(Func<T> work) => Task.Factory.StartNew(work, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

    /// <summary>A store that has the account and does <paramref name="wait"/> before each answer.</summary>
    private sealed class Store(CommandContext context, Action wait) : IReadContext
    {
        public CommandContext Context => context;

        public TState? Get<TState>(StreamId stream)
            where TState : class => Answer<TState>();

        public (TState? State, long Version) GetWithVersion<TState>(StreamId stream)
            where TState : class => (Answer<TState>(), 1);

        public TState? GetVersion<TState>(StreamId record, long version)
            where TState : class => Answer<TState>();

        public TValue Use<TState, TValue>(StreamId stream, Func<TState?, TValue> select)
            where TState : class => throw new NotSupportedException();

        public TResult Provide<TRequest, TResult>(ProviderSlot<TRequest, TResult> slot, TRequest request) => throw new NotSupportedException();

        private TState? Answer<TState>()
            where TState : class
        {
            wait();
            return new ToyAccount("A1", "Alice", 5m) as TState;
        }
    }

    /// <summary>The committed state of a kernel: the account A1, which takes <paramref name="wait"/> to load the first time.</summary>
    private sealed class SlowView(Action wait) : IStateView
    {
        private bool _loaded;

        public StreamSnapshot Load(StreamId stream)
        {
            if (stream != Account("A1"))
            {
                return StreamSnapshot.Empty;
            }

            if (!_loaded)
            {
                wait();
                _loaded = true;
            }

            return new StreamSnapshot(new ToyAccount("A1", "Alice", 0m), 1);
        }

        public StreamSnapshot LoadVersion(StreamId record, long version) => StreamSnapshot.Empty;
    }

    private sealed class NoSeries : INumberSeriesView
    {
        public NumberSeriesDefinition? Find(string code) => null;

        public long LastSequence(string code) => 0;
    }
}
