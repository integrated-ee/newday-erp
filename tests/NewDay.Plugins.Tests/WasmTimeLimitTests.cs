using System.Diagnostics;
using System.Text.Json;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Plugins.Tests.PluginTestDomainModule;

namespace NewDay.Plugins.Tests;

/// <summary>
/// Spec docs/specs/wasm-plugin-host.md WPH49 to WPH52 (#1046): a plugin's time limit counts the time that the plugin runs, not
/// the time that the store takes for its reads, and no call ends because another one was stopped.
/// </summary>
public sealed class WasmTimeLimitTests
{
    private const string TheAccount = "{\"category\":\"toy.account\",\"key\":\"A1\",\"version\":1}";

    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(1);

    /// <summary>Longer than <see cref="Limit"/>.</summary>
    private static readonly TimeSpan Slow = TimeSpan.FromSeconds(1.5);

    /// <summary>How long a test waits for something that must happen, and far more than any call here needs.</summary>
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    private static readonly CommandContext OneTenant = TestContexts.Default;

    private static readonly CommandContext AnotherTenant = TestContexts.Default with
    {
        Tenant = new TenantId(new Guid("00000000-0000-0000-0000-0000000000b1")),
        Company = new CompanyId(new Guid("00000000-0000-0000-0000-0000000000c2")),
    };

    private static readonly ModuleCatalog Catalog = ModuleCatalog.Build([new PluginTestDomainModule(), new SlowToWriteModule()]);

    // ---- WPH49: the store's time is not the plugin's -------------------------------------------------------------------

    [Theory]
    [InlineData("call_read_stream")]
    [InlineData("call_read_stream_with_version")]
    [InlineData("call_read_record_version")]
    public void WPH49_a_read_that_takes_longer_than_the_plugins_limit_is_answered(string export)
    {
        // [SCENARIO] WPH49
        using var host = Host(PluginTestFixtures.TestHooksWasm);

        var call = host.Call(export, TheAccount, new Store(OneTenant, () => Thread.Sleep(Slow)), Catalog);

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

    // ---- WPH50: everything else is ---------------------------------------------------------------------------------------

    [Fact]
    public void WPH50_after_a_slow_read_a_plugin_that_never_ends_has_its_limit_and_no_more()
    {
        // [SCENARIO] WPH50
        using var host = Host(HandWrittenPlugin.Wasm);

        var call = host.Call(HandWrittenPlugin.ReadThenHang, TheAccount, new Store(OneTenant, () => Thread.Sleep(Slow)), Catalog);

        Assert.Equal(PluginErrorCodes.Timeout, call.Error?.Code);
        Assert.InRange(call.Elapsed, (Slow + Limit) * 0.95, Patience / 2);
    }

    [Fact]
    public void WPH50_a_plugin_that_reads_without_end_uses_up_its_own_time()
    {
        // [SCENARIO] WPH50: the store answers at once, so the time goes to the plugin's own work around each read.
        using var host = Host(HandWrittenPlugin.Wasm);
        var store = new Store(OneTenant);

        var call = host.Call(HandWrittenPlugin.ReadWithoutEnd, TheAccount, store, Catalog);

        Assert.Equal(PluginErrorCodes.Timeout, call.Error?.Code);
        Assert.InRange(call.Elapsed, Limit * 0.95, Patience / 2);
        Assert.True(store.Reads > 100, $"{store.Reads} reads");
    }

    [Fact]
    public void WPH50_the_hosts_other_work_for_a_read_is_the_plugins_time()
    {
        // [SCENARIO] WPH50: the store answers at once, but the answer takes longer than the limit to write down.
        using var host = Host(HandWrittenPlugin.Wasm);

        var call = host.Call(HandWrittenPlugin.Read, "{\"category\":\"test.slow-to-write\",\"key\":\"A1\"}", new Store(OneTenant), Catalog);

        Assert.Equal(PluginErrorCodes.Timeout, call.Error?.Code);
    }

    [Fact]
    public void WPH50_a_call_that_is_cancelled_while_it_waits_for_the_store_is_cancelled()
    {
        // [SCENARIO] WPH50: the runtime takes no answer for the plugin any more. That is no failed read.
        using var host = Host(HandWrittenPlugin.Wasm);
        using var cancel = new CancellationTokenSource();
        void Cancelled()
        {
            cancel.Cancel();
            Thread.Sleep(200);
        }

        var call = host.Call(HandWrittenPlugin.ReadThenHang, TheAccount, new Store(OneTenant, Cancelled), Catalog, cancel.Token);

        Assert.Equal(PluginErrorCodes.Cancelled, call.Error?.Code);
    }

    [Fact]
    public void WPH50_a_read_that_was_refused_before_the_time_was_over_stays_the_answer()
    {
        // [SCENARIO] WPH50: the first thing that went wrong is what a person has to know.
        using var host = Host(HandWrittenPlugin.Wasm);

        var call = host.Call(HandWrittenPlugin.ReadThenHang, "{\"category\":\"toy.settings\",\"key\":\"default\"}", new Store(OneTenant), Catalog);

        Assert.Equal(PluginErrorCodes.ReadNotPermitted, call.Error?.Code);
    }

    // ---- WPH51: the store has a limit too, and every call ends -----------------------------------------------------------

    [Fact]
    public void WPH51_a_store_that_is_too_slow_for_all_reads_together_is_the_platforms_fault()
    {
        // [SCENARIO] WPH51: the plugin reads without end, and each read takes 400 ms of the second that all of them may take.
        using var host = Host(HandWrittenPlugin.Wasm, storeTime: TimeSpan.FromSeconds(1));
        var store = new Store(OneTenant, () => Thread.Sleep(400));

        var fault = Assert.Throws<TimeoutException>(() => host.Call(HandWrittenPlugin.ReadWithoutEnd, TheAccount, store, Catalog));

        Assert.Contains("test.time", fault.Message, StringComparison.Ordinal);
        Assert.InRange(store.Reads, 1, 3); // The plugin asked on for a second. The store was left alone.
    }

    [Fact]
    public async Task WPH51_a_call_ends_even_if_the_runtime_missed_that_its_time_was_over()
    {
        // [SCENARIO] WPH51: the runtime makes an instance twice for each call, and until the second one is ready it does not hear
        // that the time is over. So the time has to be over between the two. A busy machine can miss that, then it is tried again.
        var storeTime = TimeSpan.FromSeconds(0.5);
        var missed = false;
        for (var i = 0; i < 10 && !missed; i++)
        {
            TimeSpan bothInstances;
            using (var patient = Host(HandWrittenPlugin.SlowToStart, limit: Patience))
            {
                bothInstances = patient.Call(HandWrittenPlugin.Read, TheAccount, new Store(OneTenant), Catalog).Elapsed;
            }

            var host = Host(HandWrittenPlugin.SlowToStart, limit: bothInstances * 0.75, storeTime);
            var call = await Alone(() => host.Call(HandWrittenPlugin.Hang, "{}", null, null)).WaitAsync(Patience, TestContext.Current.CancellationToken);
            host.Dispose(); // Not in a using: it would wait for ever for a call that does not end.

            Assert.Equal(PluginErrorCodes.Timeout, call.Error?.Code);
            missed = call.Elapsed > bothInstances + storeTime * 0.9;
        }

        Assert.True(missed, "The runtime heard each time that the time was over, so this showed nothing.");
    }

    // ---- WPH52: no call ends because another one was stopped -------------------------------------------------------------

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
            var ended = host.Call(HandWrittenPlugin.ReadThenHang, TheAccount, new Store(OneTenant, firstRuns.Set), Catalog);
            firstEnded.Set();
            return ended;
        });
        Assert.True(firstRuns.Wait(Patience, ct));
        await Task.Delay(Limit / 2, ct);
        var second = await Alone(() => host.Call(HandWrittenPlugin.Read, TheAccount, new Store(AnotherTenant, () => firstEnded.Wait(Patience, ct)), Catalog));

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

    [Fact]
    public async Task WPH52_a_call_is_answered_although_the_runtime_itself_ended_another_one()
    {
        // [SCENARIO] WPH52: the first call has been in the store for its limit of 1 s and the store's 4 s, and the runtime
        // stops it. The other one is in the store at that moment.
        var ct = TestContext.Current.CancellationToken;
        using var host = Host(HandWrittenPlugin.Wasm, limit: TimeSpan.FromSeconds(1), storeTime: TimeSpan.FromSeconds(4));

        var first = Alone(() => host.Call(HandWrittenPlugin.Read, TheAccount, new Store(OneTenant, () => Thread.Sleep(6500)), Catalog));
        await Task.Delay(4000, ct);
        var second = await Alone(() => host.Call(HandWrittenPlugin.Read, TheAccount, new Store(AnotherTenant, () => Thread.Sleep(2000), () => { }), Catalog));

        Assert.True(second.Succeeded, second.Error?.Message);
        await Assert.ThrowsAsync<TimeoutException>(() => first);
    }

    [Fact]
    public async Task WPH52_calls_that_are_being_set_up_are_answered_although_the_runtime_itself_ended_another_one()
    {
        // [SCENARIO] WPH52: the first call has been in the store for its limit of 5 s and the store's 2 s, and the runtime stops
        // it. The other calls are being set up at that moment, which takes this plugin long, and fail with some other error.
        var ct = TestContext.Current.CancellationToken;
        using var host = Host(HandWrittenPlugin.SlowToStart, limit: TimeSpan.FromSeconds(5), storeTime: TimeSpan.FromSeconds(2));
        using var inTheStore = new ManualResetEventSlim();
        void TooLong()
        {
            inTheStore.Set();
            Thread.Sleep(8000);
        }

        var first = Alone(() => host.Call(HandWrittenPlugin.Read, TheAccount, new Store(OneTenant, TooLong), Catalog));
        Assert.True(inTheStore.Wait(Patience, ct));
        var others = Enumerable.Range(0, 3).Select(_ => Alone(() =>
        {
            var errors = new List<string>();
            while (!first.IsCompleted)
            {
                var call = host.Call(HandWrittenPlugin.Read, TheAccount, new Store(AnotherTenant), Catalog);
                if (!call.Succeeded)
                {
                    errors.Add($"{call.Error?.Code} after {call.Elapsed.TotalMilliseconds:F0} ms: {call.Error?.Message}");
                }
            }

            return errors;
        })).ToArray();

        Assert.Empty((await Task.WhenAll(others)).SelectMany(errors => errors));
        await Assert.ThrowsAsync<TimeoutException>(() => first);
    }

    [Fact]
    public void WPH52_a_call_runs_again_once_and_nothing_stops_it_then()
    {
        // [SCENARIO] WPH52: each time the plugin reads, another call of it is stopped, also in the second run.
        using var host = Host(HandWrittenPlugin.Wasm);
        var store = new Store(AnotherTenant, () => StopAnotherCallOf(host));

        var call = host.Call(HandWrittenPlugin.Read, TheAccount, store, Catalog);

        Assert.True(call.Succeeded, call.Error?.Message);
        Assert.Equal(2, store.Reads);
    }

    [Fact]
    public void WPH52_both_runs_of_a_call_have_the_stores_time_once()
    {
        // [SCENARIO] WPH52: the store may take 2 s for the call, and it takes 1.2 s in each run.
        const int EachRun = 1200;
        using var host = Host(HandWrittenPlugin.Wasm, storeTime: TimeSpan.FromSeconds(2));
        void AnotherOneIsStopped()
        {
            var clock = Stopwatch.StartNew();
            StopAnotherCallOf(host);
            Thread.Sleep(Math.Max(0, EachRun - (int)clock.ElapsedMilliseconds));
        }

        var store = new Store(AnotherTenant, AnotherOneIsStopped, () => Thread.Sleep(EachRun));

        Assert.Throws<TimeoutException>(() => host.Call(HandWrittenPlugin.Read, TheAccount, store, Catalog));
        Assert.Equal(2, store.Reads);
    }

    [Fact]
    public void WPH52_a_plugin_that_never_ends_is_refused_although_its_call_ran_again()
    {
        // [SCENARIO] WPH52: what stopped it first was another call. Its second run uses up its own limit.
        using var host = Host(HandWrittenPlugin.Wasm);
        var store = new Store(AnotherTenant, () => StopAnotherCallOf(host));

        var call = host.Call(HandWrittenPlugin.ReadThenHang, TheAccount, store, Catalog);

        Assert.Equal(PluginErrorCodes.Timeout, call.Error?.Code);
        Assert.Equal(2, store.Reads);
        Assert.InRange(call.Elapsed, Limit * 0.95, Patience / 2);
    }

    [Fact]
    public void WPH52_a_plugin_that_fails_by_itself_fails_as_before()
    {
        // [SCENARIO] WPH52: it fails in both runs. The plugin's own words may sound like the runtime's.
        using var host = Host(HandWrittenPlugin.Wasm);

        Assert.Equal(PluginErrorCodes.Trap, host.Call(HandWrittenPlugin.Trap, "{}", null, null).Error?.Code);
        Assert.Contains("timeout", host.Call(HandWrittenPlugin.FailWithTheInput, "timeout", null, null).Error?.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Alice")]
    [InlineData("Fuel depot")]
    public void WPH52_of_a_plugin_that_fails_by_itself_only_the_second_run_counts(string name)
    {
        // [SCENARIO] WPH52: each run reads the account, uses more than half of the fuel that one run has, and fails with what it
        // read. The account has 1 when the first run reads it, and 2 the second time. An error that only contains the word "fuel"
        // does not say that the plugin used up its fuel, so this plugin runs again too.
        using var host = Host(HandWrittenPlugin.Wasm, limit: Patience, fuel: 800_000);
        var reads = new RecordingReadContext(OneTenant, new GrowingAccount(name), Catalog);

        var error = host.Call(HandWrittenPlugin.ReadCountAndFail, TheAccount, reads, Catalog).Error;

        Assert.Contains("\"balance\":\"2\"", error?.Message, StringComparison.Ordinal); // Used-up fuel would be the error if both runs shared it.
        Assert.Equal(Account("A1"), Assert.Single(reads.Reads).Stream); // The command has read it once.
    }

    [Theory]
    [InlineData(HandWrittenPlugin.ReadThenHang, PluginErrorCodes.FuelExhausted)]
    [InlineData(HandWrittenPlugin.ReadThenGrow, PluginErrorCodes.MemoryLimit)]
    public void WPH52_a_plugin_that_uses_up_its_fuel_or_its_memory_runs_once(string export, string code)
    {
        // [SCENARIO] WPH52: no other call can have caused that.
        using var host = Host(HandWrittenPlugin.Wasm, limit: Patience, fuel: 1_000_000);
        var store = new Store(OneTenant);

        var call = host.Call(export, TheAccount, store, Catalog);

        Assert.Equal(code, call.Error?.Code);
        Assert.Equal(1, store.Reads);
    }

    [Fact]
    public async Task WPH52_calls_are_answered_while_others_are_stopped_all_the_time()
    {
        // [SCENARIO] WPH52: wherever a stop meets a call, also while the runtime still sets it up.
        using var host = Host(HandWrittenPlugin.Wasm, limit: Patience);
        var clock = Stopwatch.StartNew();
        var callers = Enumerable.Range(0, 4).Select(_ => Alone(() =>
        {
            var (calls, reads, failed) = (0, 0, new List<string>());
            while (clock.Elapsed < TimeSpan.FromSeconds(2))
            {
                var store = new Store(AnotherTenant);
                var call = host.Call(HandWrittenPlugin.Read, TheAccount, store, Catalog);
                calls++;
                reads += store.Reads;
                if (call.Output?.Contains("Alice", StringComparison.Ordinal) != true)
                {
                    failed.Add(call.Error?.Message ?? "a wrong answer");
                }
            }

            return (Calls: calls, Reads: reads, Failed: failed);
        })).ToArray();

        while (!callers.All(c => c.IsCompleted))
        {
            StopAnotherCallOf(host);
        }

        var all = await Task.WhenAll(callers);
        Assert.Empty(all.SelectMany(c => c.Failed));
        Assert.True(all.Sum(c => c.Reads) > all.Sum(c => c.Calls), "No call had to run again, so this showed nothing.");
    }

    [Fact]
    public async Task WPH52_at_most_four_calls_run_again_at_the_same_time()
    {
        // [SCENARIO] WPH52: eight calls are in the store when another one is stopped.
        const int Calls = 8;
        var ct = TestContext.Current.CancellationToken;
        using var host = Host(HandWrittenPlugin.Wasm, limit: Patience);
        using var waiting = new CountdownEvent(Calls);
        using var stopped = new ManualResetEventSlim();
        var gate = new Lock();
        var (now, most) = (0, 0);

        void TheFirstTime()
        {
            waiting.Signal();
            stopped.Wait(Patience, ct);
        }

        void Again()
        {
            lock (gate)
            {
                most = Math.Max(most, ++now);
            }

            Thread.Sleep(100);
            lock (gate)
            {
                now--;
            }
        }

        var stores = Enumerable.Range(0, Calls).Select(_ => new Store(AnotherTenant, TheFirstTime, Again)).ToArray();
        var calls = stores.Select(store => Alone(() => host.Call(HandWrittenPlugin.Read, TheAccount, store, Catalog))).ToArray();
        Assert.True(waiting.Wait(Patience, ct));
        StopAnotherCallOf(host);
        stopped.Set();

        Assert.All(await Task.WhenAll(calls), call => Assert.True(call.Succeeded, call.Error?.Message));
        Assert.All(stores, store => Assert.Equal(2, store.Reads));
        Assert.InRange(most, 1, 4);
    }

    [Fact]
    public async Task WPH52_a_call_that_cannot_run_again_in_time_is_the_platforms_fault()
    {
        // [SCENARIO] WPH52: five calls that never end are stopped with another one. Four run again and use up their limit of
        // 6 s. The fifth waits for 2 s, which is all that the platform may take here.
        const int Calls = 5;
        const string ThePlatform = "the platform";
        var ct = TestContext.Current.CancellationToken;
        using var host = Host(HandWrittenPlugin.Wasm, limit: TimeSpan.FromSeconds(6), storeTime: TimeSpan.FromSeconds(2));
        using var running = new CountdownEvent(Calls);

        string? Outcome()
        {
            try
            {
                return host.Call(HandWrittenPlugin.ReadThenHang, TheAccount, new Store(AnotherTenant, () => running.Signal(), () => { }), Catalog).Error?.Code;
            }
            catch (TimeoutException)
            {
                return ThePlatform;
            }
        }

        var calls = Enumerable.Range(0, Calls).Select(_ => Alone(Outcome)).ToArray();
        Assert.True(running.Wait(Patience, ct));
        StopAnotherCallOf(host);

        var outcomes = await Task.WhenAll(calls);
        Assert.Equal(4, outcomes.Count(o => o == PluginErrorCodes.Timeout));
        Assert.Single(outcomes, o => o == ThePlatform);
    }

    // ---- helpers ---------------------------------------------------------------------------------------------------------

    private static WasmPluginHost Host(byte[] wasm, TimeSpan? limit = null, TimeSpan? storeTime = null, long? fuel = null) => new(
        "test.time",
        wasm,
        [AccountCategory, SlowToWriteModule.Category],
        new PluginLimits(fuel, limit ?? Limit, MaxMemoryPages: 1024),
        withWasi: false,
        storeTime ?? PluginLimits.StoreTime);

    /// <summary>Runs one tenant's call that would never end, stops it and waits for its end.</summary>
    private static void StopAnotherCallOf(WasmPluginHost host)
    {
        var ended = Alone(() =>
        {
            using var cancel = new CancellationTokenSource();
            return host.Call(HandWrittenPlugin.ReadThenHang, TheAccount, new Store(OneTenant, cancel.Cancel), Catalog, cancel.Token);
        }).GetAwaiter().GetResult();
        Assert.Equal(PluginErrorCodes.Cancelled, ended.Error?.Code);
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

    /// <summary>
    /// A store that has the account. Before its first answer it does the first of <paramref name="waits"/>, and so on; the last
    /// one counts for all answers after it.
    /// </summary>
    private sealed class Store(CommandContext context, params Action[] waits) : IReadContext
    {
        /// <summary>How often it was asked.</summary>
        public int Reads { get; private set; }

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
            Reads++;
            if (waits.Length > 0)
            {
                waits[Math.Min(Reads, waits.Length) - 1]();
            }

            return (typeof(TState) == typeof(SlowToWrite) ? (object)new SlowToWrite("written") : new ToyAccount("A1", "Alice", 5m)) as TState;
        }
    }

    /// <summary>A state that takes longer than <see cref="Limit"/> to write as JSON.</summary>
    private sealed record SlowToWrite(string Word)
    {
        public string Slowly
        {
            get
            {
                Thread.Sleep(Slow);
                return Word;
            }
        }
    }

    private sealed class SlowToWriteModule : IModule
    {
        public const string Category = "test.slow-to-write";

        public string Name => "test";

        public void Register(IModuleBuilder builder) => builder.Record<SlowToWrite>(Category);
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

    /// <summary>The committed state of a kernel: the account A1, whose balance is the number of times it was loaded.</summary>
    private sealed class GrowingAccount(string name) : IStateView
    {
        private int _loads;

        public StreamSnapshot Load(StreamId stream) => new(new ToyAccount("A1", name, ++_loads), 1);

        public StreamSnapshot LoadVersion(StreamId record, long version) => StreamSnapshot.Empty;
    }

    private sealed class NoSeries : INumberSeriesView
    {
        public NumberSeriesDefinition? Find(string code) => null;

        public long LastSequence(string code) => 0;
    }
}
