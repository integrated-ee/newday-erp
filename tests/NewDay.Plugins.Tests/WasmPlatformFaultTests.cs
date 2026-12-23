using System.Data.Common;
using System.Text.Json;
using System.Text.RegularExpressions;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Plugins.Tests.PluginTestDomainModule;

namespace NewDay.Plugins.Tests;

/// <summary>
/// Spec docs/specs/wasm-plugin-host.md WPH46 to WPH48 (#1026): a fault of the platform inside a plugin's read comes out of the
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

        var alive = host.Call("increment_counter", "{}", null, null);
        Assert.True(alive.Succeeded, alive.Error?.Message);
        using var counted = JsonDocument.Parse(alive.Output!);
        Assert.Equal(1, counted.RootElement.GetProperty("count").GetInt32());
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

    [Fact]
    public void WPH47_a_pattern_that_takes_too_long_is_not_a_fault_of_the_platform()
    {
        // [SCENARIO] WPH47: RegexMatchTimeoutException is a TimeoutException, but it speaks of a text and its pattern.
        using var host = Host();

        var call = host.Call("call_read_stream", Read, new FaultyReads(new RegexMatchTimeoutException()), ModuleCatalog.Build([new PluginTestDomainModule()]));

        Assert.Equal(PluginErrorCodes.HostFunctionFailed, call.Error?.Code);
    }

    [Fact]
    public void WPH46_after_a_fault_the_same_call_reads_nothing_more_from_the_store()
    {
        // [SCENARIO] WPH46: the plugin reads the account twice; the second read is answered without the store.
        using var host = Host();
        var fault = new DatabaseGoneException();
        var reads = new FaultyReads(fault);
        const string Input = "{\"command\":\"toy-version.read-account\",\"input\":{\"accountNo\":\"A1\"}}";

        Assert.Same(fault, Assert.ThrowsAny<Exception>(() => host.Call("validate_read_both_ways", Input, reads, ModuleCatalog.Build([new PluginTestDomainModule()]))));

        Assert.Equal(1, reads.Count);
    }

    [Theory]
    [InlineData(ValidatorMode.Enforcing)]
    [InlineData(ValidatorMode.Advisory)]
    public async Task WPH48_a_fault_in_a_validators_read_leaves_the_kernel_and_nothing_is_written(ValidatorMode mode)
    {
        // [SCENARIO] WPH48
        var ct = TestContext.Current.CancellationToken;
        var (key, trust) = PluginTestFixtures.CreateTrust();
        var bundle = PluginTestFixtures.CreateSignedBundle(
            "acme.deposit-guard",
            PluginTestFixtures.TestHooksWasm,
            key,
            [new ExtensionHookDeclaration(ExtensionHookKind.Validator, "toy.deposit", "validate_deposit") { ValidatorMode = mode }],
            readCategories: [AccountCategory]);
        using var plugin = new WasmPluginModule(bundle, trust);
        var kernel = new InMemoryKernel(new FaultyAccountsModule(), plugin);
        kernel.Seed(Account("A1"), new AccountOpened("A1", "Alice"));
        var plan = CommandPlan.Of(new Deposit(Guid.NewGuid(), "A1", 5m));
        var (log, audit) = (kernel.Log.Count, kernel.Audit.Count);

        var fault = new DatabaseGoneException();
        FaultyAccount.Fault.Value = fault;
        Assert.Same(fault, await Assert.ThrowsAnyAsync<Exception>(() => kernel.SimulateAsync(TestContexts.Default, plan, ct)));
        Assert.Same(fault, await Assert.ThrowsAnyAsync<Exception>(() => kernel.ExecuteAsync(TestContexts.Default, plan, ct)));
        FaultyAccount.Fault.Value = null;
        Assert.Equal((log, audit), (kernel.Log.Count, kernel.Audit.Count));

        // The same plan, sent again when the database answers, commits without a warning.
        var again = await kernel.ExecuteAsync(TestContexts.Default, plan, ct);
        Assert.True(again.Committed, string.Join("; ", again.Errors.Select(e => e.Code + ": " + e.Message)));
        Assert.False(again.Duplicate);
        Assert.Empty(again.Steps[0].Warnings);
    }

    [Fact]
    public void RB46_a_fault_in_the_read_of_a_plugins_rule_leaves_the_kernel()
    {
        // [SCENARIO] docs/specs/rule-bindings.md RB46 (#1044). No compiled test plugin has a rule that reads, so the rule
        // calls the plugin host itself, as WasmPluginModule does for a rule provider.
        using var host = Host();
        var kernel = new InMemoryKernel(new FaultyAccountsModule(), new ReadingRuleModule(host));
        kernel.Seed(Account("A1"), new AccountOpened("A1", "Alice"));
        var bound = kernel.Execute(TestContexts.Default, CommandPlan.Of(new SetRuleBinding(Guid.NewGuid(), "rule-test.pricing", "acme.reading")));
        Assert.True(bound.Committed, string.Join("; ", bound.Errors.Select(e => e.Code + ": " + e.Message)));
        var plan = CommandPlan.Of(new ApplyRuleQuote(Guid.NewGuid(), 200m));

        var fault = new DatabaseGoneException();
        FaultyAccount.Fault.Value = fault;
        Assert.Same(fault, Assert.ThrowsAny<Exception>(() => kernel.Simulate(TestContexts.Default, plan)));
        Assert.Same(fault, Assert.ThrowsAny<Exception>(() => kernel.Execute(TestContexts.Default, plan)));
        FaultyAccount.Fault.Value = null;

        var again = kernel.Execute(TestContexts.Default, plan);
        Assert.True(again.Committed, string.Join("; ", again.Errors.Select(e => e.Code + ": " + e.Message)));
        Assert.Equal([new RuleQuoteApplied(3m, "read")], again.Events.Select(e => e.Event));
    }

    /// <summary>A rule provider <c>acme.reading</c> that reads the account through the plugin host and answers 3.</summary>
    private sealed class ReadingRuleModule(WasmPluginHost host) : IModule, IChainedProvider<FeeRuleRequest, FeeRuleResult>
    {
        public string Name => "acme";

        public void Register(IModuleBuilder builder) => builder.Rule(
            PricingRuleSlot,
            new RuleProviderDefinition("acme.reading", ModuleTexts.Of("Reading", "Lugev"), ModuleTexts.Of("Reads an account.", "Loeb kontot.")),
            this);

        public FeeRuleResult Provide(FeeRuleRequest request, FeeRuleResult previous, IReadContext reads)
        {
            var call = host.Call("call_read_stream", Read, reads, ModuleCatalog.Build([new FaultyAccountsModule()]));
            return call.Succeeded ? new FeeRuleResult(3m, "read") : throw new HookRefusedException(call.Error!);
        }
    }

    /// <summary>An account whose balance cannot be read while <see cref="Fault"/> is set.</summary>
    private sealed record FaultyAccount(string AccountNo, decimal Balance)
    {
        /// <summary>What reading the balance meets, in this test only.</summary>
        public static readonly AsyncLocal<Exception?> Fault = new();

        private readonly decimal _balance = Balance;

        public decimal Balance
        {
            get => Fault.Value is { } fault ? throw fault : _balance;
            init => _balance = value;
        }
    }

    /// <summary>The accounts of <see cref="PluginTestDomainModule"/>, kept as <see cref="FaultyAccount"/>.</summary>
    private sealed class FaultyAccountsModule : IModule
    {
        public string Name => "toy";

        public void Register(IModuleBuilder builder) => builder
            .Event<AccountOpened>()
            .Event<Deposited>()
            .Event<RuleQuoteApplied>()
            .Projection<RuleQuoteApplied>(QuoteCategory, (_, e) => e as RuleQuoteApplied)
            .DecisionRule(PricingRuleSlot, ModuleTexts.Of("Pricing rule", "Hinnareegel"), ModuleTexts.Of("Computes quote fee.", "Arvutab pakkumise tasu."))
            .Handle<ApplyRuleQuote>((c, reads) =>
            {
                var result = reads.Provide(PricingRuleSlot, new FeeRuleRequest(reads.Context.Company, c.Amount));
                return Decision.Emit(QuoteLog(c.CommandId.ToString("N")), new RuleQuoteApplied(result.Fee, result.Note));
            })
            .Projection<FaultyAccount>(AccountCategory, (s, e) => e switch
            {
                AccountOpened o => new FaultyAccount(o.AccountNo, 0m),
                Deposited d => s is null ? null : s with { Balance = s.Balance + d.Amount },
                _ => s,
            })
            .Handle<Deposit>((c, _) => Decision.Emit(Account(c.AccountNo), new Deposited(c.AccountNo, c.Amount)));
    }

    private sealed class DatabaseGoneException() : DbException("the connection is gone");

    /// <summary>Reads whose store fails with the given exception.</summary>
    private sealed class FaultyReads(Exception fault) : IReadContext
    {
        /// <summary>How often the store was asked.</summary>
        public int Count { get; private set; }

        public CommandContext Context => TestContexts.Default;

        public TState? Get<TState>(StreamId stream)
            where TState : class => throw Met();

        public (TState? State, long Version) GetWithVersion<TState>(StreamId stream)
            where TState : class => throw Met();

        public TState? GetVersion<TState>(StreamId record, long version)
            where TState : class => throw Met();

        public TValue Use<TState, TValue>(StreamId stream, Func<TState?, TValue> select)
            where TState : class => throw Met();

        public TResult Provide<TRequest, TResult>(ProviderSlot<TRequest, TResult> slot, TRequest request) => throw Met();

        private Exception Met()
        {
            Count++;
            return fault;
        }
    }
}
