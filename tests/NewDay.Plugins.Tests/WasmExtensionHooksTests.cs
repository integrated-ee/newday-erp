using System.Text.Json;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Plugins.Tests.PluginTestDomainModule;

namespace NewDay.Plugins.Tests;

/// <summary>
/// Spec <c>docs/specs/wasm-plugin-host.md</c> WPH23–WPH27 (and #34 hook conflict checks):
/// all 5 synchronous hook kinds bridged from WebAssembly into <see cref="ModuleCatalog"/> and <see cref="PlanRunner"/>
/// with simulate = execute parity.
/// </summary>
public sealed class WasmExtensionHooksTests
{
    private static Guid Id() => Guid.NewGuid();

    [Fact]
    public void WPH23_enforcing_and_advisory_wasm_validators_behave_per_mode()
    {
        var (key, trust) = PluginTestFixtures.CreateTrust();

        // Enforcing validator refuses negative amount before handler runs; simulate == execute.
        var enforcingBundle = PluginTestFixtures.CreateSignedBundle(
            "acme.enforcing",
            PluginTestFixtures.TestHooksWasm,
            key,
            [new ExtensionHookDeclaration(ExtensionHookKind.Validator, "toy.deposit", "validate_deposit")],
            readCategories: [AccountCategory]);

        using (var plugin = new WasmPluginModule(enforcingBundle, trust))
        {
            Scenario.For(new PluginTestDomainModule(), plugin)
                .Given(Account("A1"), new AccountOpened("A1", "Alice"))
                .When(new Deposit(Id(), "A1", -5m))
                .ThenRefused("wasm-guard.amount-not-positive", field: "amount");
        }

        // Enforcing validator that traps refuses the command with plugin.trap.
        var trappingBundle = PluginTestFixtures.CreateSignedBundle(
            "acme.trapping",
            PluginTestFixtures.TestHooksWasm,
            key,
            [new ExtensionHookDeclaration(ExtensionHookKind.Validator, "toy.deposit", "trap_unreachable")]);

        using (var plugin = new WasmPluginModule(trappingBundle, trust))
        {
            Scenario.For(new PluginTestDomainModule(), plugin)
                .Given(Account("A1"), new AccountOpened("A1", "Alice"))
                .When(new Deposit(Id(), "A1", 10m))
                .ThenRefused(PluginErrorCodes.Trap);
        }

        // Advisory validator warns on large deposit without refusing the command.
        var advisoryBundle = PluginTestFixtures.CreateSignedBundle(
            "acme.advisory",
            PluginTestFixtures.TestHooksWasm,
            key,
            [new ExtensionHookDeclaration(ExtensionHookKind.Validator, "toy.deposit", "validate_deposit_advisory") { ValidatorMode = ValidatorMode.Advisory }]);

        using (var plugin = new WasmPluginModule(advisoryBundle, trust))
        {
            var result = Scenario.For(new PluginTestDomainModule(), plugin)
                .Given(Account("A1"), new AccountOpened("A1", "Alice"))
                .When(new Deposit(Id(), "A1", 5_000m))
                .ThenEvents(new Deposited("A1", 5_000m));

            var warning = Assert.Single(result.Executed.Steps[0].Warnings);
            Assert.Equal("wasm-guard.large-deposit-warning", warning.Code);
            Assert.Equal(warning, Assert.Single(result.Simulated.Steps[0].Warnings));
        }

        // Advisory validator that traps still commits and attaches plugin.trap as a warning.
        var advisoryTrapBundle = PluginTestFixtures.CreateSignedBundle(
            "acme.advisory-trap",
            PluginTestFixtures.TestHooksWasm,
            key,
            [new ExtensionHookDeclaration(ExtensionHookKind.Validator, "toy.deposit", "trap_unreachable") { ValidatorMode = ValidatorMode.Advisory }]);

        using (var plugin = new WasmPluginModule(advisoryTrapBundle, trust))
        {
            var result = Scenario.For(new PluginTestDomainModule(), plugin)
                .Given(Account("A1"), new AccountOpened("A1", "Alice"))
                .When(new Deposit(Id(), "A1", 10m))
                .ThenEvents(new Deposited("A1", 10m));

            var warning = Assert.Single(result.Executed.Steps[0].Warnings);
            Assert.Equal(PluginErrorCodes.Trap, warning.Code);
        }
    }

    [Fact]
    public void WPH24_wasm_defaulter_fills_fields_blocks_command_id_mutation_and_detects_field_conflicts()
    {
        var (key, trust) = PluginTestFixtures.CreateTrust();

        var defaulterBundle = PluginTestFixtures.CreateSignedBundle(
            "acme.defaulter",
            PluginTestFixtures.TestHooksWasm,
            key,
            [new ExtensionHookDeclaration(ExtensionHookKind.Defaulter, "toy.open-account", "default_open_account") { Fields = ["name"] }]);

        using (var plugin = new WasmPluginModule(defaulterBundle, trust))
        {
            var result = Scenario.For(new PluginTestDomainModule(), plugin)
                .When(new OpenAccount(Id(), "A1", ""))
                .ThenEvents(new AccountOpened("A1", "Wasm Account A1"));

            Assert.Equal("Wasm Account A1", ((OpenAccount)result.Executed.Steps[0].Command).Name);
        }

        // Defaulter attempting to mutate CommandId is refused with plugin.invalid-output.
        var badIdBundle = PluginTestFixtures.CreateSignedBundle(
            "acme.bad-defaulter",
            PluginTestFixtures.TestHooksWasm,
            key,
            [new ExtensionHookDeclaration(ExtensionHookKind.Defaulter, "toy.open-account", "default_change_command_id")]);

        using (var plugin = new WasmPluginModule(badIdBundle, trust))
        {
            Scenario.For(new PluginTestDomainModule(), plugin)
                .When(new OpenAccount(Id(), "A1", "Alice"))
                .ThenRefused(PluginErrorCodes.InvalidOutput);
        }

        // Two modules claiming the same (command, field) fail ModuleCatalog.Build (#34 + #35).
        var secondBundle = PluginTestFixtures.CreateSignedBundle(
            "acme.defaulter-two",
            PluginTestFixtures.TestHooksWasm,
            key,
            [new ExtensionHookDeclaration(ExtensionHookKind.Defaulter, "toy.open-account", "default_open_account") { Fields = ["name"] }]);

        using var first = new WasmPluginModule(defaulterBundle, trust);
        using var second = new WasmPluginModule(secondBundle, trust);
        var ex = Assert.Throws<ModuleCatalogException>(() => ModuleCatalog.Build([new PluginTestDomainModule(), first, second]));
        Assert.Contains("Defaulter field conflict on 'toy.open-account.name'", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void WPH25_wasm_contributor_appends_events_without_altering_handler_events()
    {
        var (key, trust) = PluginTestFixtures.CreateTrust();

        // The event is one the package declares, in the package's own stream of the command's company (#1012).
        var log = StreamId.For(AnsweringPlugin.Log, $"{TestContexts.Default.Company.Value:D}:deposits");
        var payload = JsonElement.Parse("""{"accountNo":"A1","amount":"20000"}""");
        using var plugin = AnsweringPlugin.Module(
            ["acme.answers.large-deposit"],
            (new ExtensionHookDeclaration(ExtensionHookKind.Contributor, "toy.deposit", "contribute"),
                $$"""{"events":[{"stream":{"category":"{{log.Category}}","key":"{{log.Key}}"},"eventType":"acme.answers.large-deposit","payload":{{payload}}}],"errors":[]}"""));

        Scenario.For(new PluginTestDomainModule(), plugin)
            .Given(Account("A1"), new AccountOpened("A1", "Alice"))
            .When(new Deposit(Id(), "A1", 20_000m))
            .ThenEvents(new Deposited("A1", 20_000m), new PartnerEvent("acme.answers.large-deposit", 1, payload))
            .ThenEventsIn(log, new PartnerEvent("acme.answers.large-deposit", 1, payload))
            .ThenState(log, new PartnerRecordState(log.Category, 1, payload));

        // Contributor returning an error refuses the command cleanly.
        var refuseBundle = PluginTestFixtures.CreateSignedBundle(
            "acme.contrib-refuse",
            PluginTestFixtures.TestHooksWasm,
            key,
            [new ExtensionHookDeclaration(ExtensionHookKind.Contributor, "toy.deposit", "contribute_refuse")]);
        using (var refusePlugin = new WasmPluginModule(refuseBundle, trust))
        {
            Scenario.For(new PluginTestDomainModule(), refusePlugin)
                .Given(Account("A1"), new AccountOpened("A1", "Alice"))
                .When(new Deposit(Id(), "A1", 10m))
                .ThenRefused("wasm-contrib.blocked");
        }

        // Malformed contributor omitting stream refuses with plugin.invalid-output instead of crashing PlanRunner.
        var badBundle = PluginTestFixtures.CreateSignedBundle(
            "acme.contrib-bad",
            PluginTestFixtures.TestHooksWasm,
            key,
            [new ExtensionHookDeclaration(ExtensionHookKind.Contributor, "toy.deposit", "contribute_missing_stream")]);
        using (var badPlugin = new WasmPluginModule(badBundle, trust))
        {
            Scenario.For(new PluginTestDomainModule(), badPlugin)
                .Given(Account("A1"), new AccountOpened("A1", "Alice"))
                .When(new Deposit(Id(), "A1", 10m))
                .ThenRefused(PluginErrorCodes.InvalidOutput);
        }
    }

    [Fact]
    public void WPH26_wasm_exclusive_chained_and_decision_rule_providers_work_through_catalog()
    {
        var (key, trust) = PluginTestFixtures.CreateTrust();
        var bundle = PluginTestFixtures.CreateSignedBundle(
            "acme.providers",
            PluginTestFixtures.TestHooksWasm,
            key,
            [
                new ExtensionHookDeclaration(ExtensionHookKind.Provider, "quote.fee", "provide_exclusive_fee") { SlotMode = SlotMode.Exclusive },
                new ExtensionHookDeclaration(ExtensionHookKind.Provider, "quote.label", "provide_chained_label") { SlotMode = SlotMode.Chained },
                new ExtensionHookDeclaration(ExtensionHookKind.RuleProvider, "rule-test.pricing", "provide_decision_rule")
                {
                    ProviderName = "acme.five-percent",
                    Title = new Dictionary<string, string>(StringComparer.Ordinal) { ["en"] = "Acme 5%", ["et"] = "Acme 5%" },
                    Description = new Dictionary<string, string>(StringComparer.Ordinal) { ["en"] = "Charges 5%.", ["et"] = "Võtab 5%." },
                },
            ]);

        using var plugin = new WasmPluginModule(bundle, trust);
        var kernel = new InMemoryKernel(new PluginTestDomainModule(), plugin);

        // Exclusive (2% of 250 = 5.00) + Chained ("base+wasm")
        var quoteResult = kernel.Execute(TestContexts.Default, CommandPlan.Of(new MakeQuote(Id(), 250m)));
        Assert.True(quoteResult.Committed, string.Join("; ", quoteResult.Errors.Select(e => e.Message)));
        Assert.Equal([new QuoteMade(250m, 5.00m, "base+wasm")], quoteResult.Events.Select(e => e.Event));

        // Decision rule unbound -> built-in (1% of 200 = 2.00)
        var builtIn = kernel.Execute(TestContexts.Default, CommandPlan.Of(new ApplyRuleQuote(Id(), 200m)));
        Assert.Equal([new RuleQuoteApplied(2.00m, "built-in")], builtIn.Events.Select(e => e.Event));

        // Bind decision rule to Wasm rule provider -> 5% of 200 = 10.00, note "wasm-rule"
        var bind = kernel.Execute(TestContexts.Default, CommandPlan.Of(new SetRuleBinding(Id(), "rule-test.pricing", "acme.five-percent")));
        Assert.True(bind.Committed, string.Join("; ", bind.Errors.Select(e => e.Message)));

        var bound = kernel.Execute(TestContexts.Default, CommandPlan.Of(new ApplyRuleQuote(Id(), 200m)));
        Assert.Equal([new RuleQuoteApplied(10.00m, "wasm-rule")], bound.Events.Select(e => e.Event));

        // Second exclusive provider on quote.fee fails ModuleCatalog.Build.
        var duplicateBundle = PluginTestFixtures.CreateSignedBundle(
            "acme.providers-two",
            PluginTestFixtures.TestHooksWasm,
            key,
            [new ExtensionHookDeclaration(ExtensionHookKind.Provider, "quote.fee", "provide_exclusive_fee") { SlotMode = SlotMode.Exclusive }]);
        using var duplicate = new WasmPluginModule(duplicateBundle, trust);
        Assert.Throws<ModuleCatalogException>(() => ModuleCatalog.Build([new PluginTestDomainModule(), plugin, duplicate]));
    }

    [Fact]
    public void WPH27_wasm_sync_reactor_emits_deterministic_follow_up_commands_in_same_atomic_plan()
    {
        var (key, trust) = PluginTestFixtures.CreateTrust();
        var bundle = PluginTestFixtures.CreateSignedBundle(
            "acme.welcome-bonus",
            PluginTestFixtures.TestHooksWasm,
            key,
            [new ExtensionHookDeclaration(ExtensionHookKind.SyncReactor, "toy.account-opened", "react_account_opened")]);

        using var plugin = new WasmPluginModule(bundle, trust);

        var result = Scenario.For(new PluginTestDomainModule(), plugin)
            .When(new OpenAccount(Id(), "A1", "Alice"))
            .ThenEvents(new AccountOpened("A1", "Alice"), new Deposited("A1", 25.00m))
            .ThenState(Account("A1"), new ToyAccount("A1", "Alice", 25.00m));

        Assert.Equal(2, result.Simulated.Steps.Count);
        Assert.Equal(result.Simulated.Steps[1].Command.CommandId, result.Executed.Steps[1].Command.CommandId);

        // Malformed sync reactor omitting input refuses the atomic plan with plugin.invalid-output.
        var badReactorBundle = PluginTestFixtures.CreateSignedBundle(
            "acme.bad-reactor",
            PluginTestFixtures.TestHooksWasm,
            key,
            [new ExtensionHookDeclaration(ExtensionHookKind.SyncReactor, "toy.account-opened", "react_missing_input")]);
        using var badReactor = new WasmPluginModule(badReactorBundle, trust);
        Scenario.For(new PluginTestDomainModule(), badReactor)
            .When(new OpenAccount(Id(), "A1", "Alice"))
            .ThenRefused(PluginErrorCodes.InvalidOutput);
    }

    [Fact]
    public async Task WPH26_read_side_rule_session_invokes_wasm_rule_provider_and_wraps_traps_as_RuleRefusedException()
    {
        var (key, trust) = PluginTestFixtures.CreateTrust();
        var bundle = PluginTestFixtures.CreateSignedBundle(
            "acme.read-side-rules",
            PluginTestFixtures.TestHooksWasm,
            key,
            [
                new ExtensionHookDeclaration(ExtensionHookKind.RuleProvider, "rule-test.pricing", "provide_decision_rule")
                {
                    ProviderName = "acme.five-percent",
                    Title = new Dictionary<string, string>(StringComparer.Ordinal) { ["en"] = "Acme 5%" },
                },
                new ExtensionHookDeclaration(ExtensionHookKind.RuleProvider, "rule-test.pricing", "trap_unreachable")
                {
                    ProviderName = "acme.trapping-rule",
                    Title = new Dictionary<string, string>(StringComparer.Ordinal) { ["en"] = "Acme Trap" },
                },
            ]);

        using var plugin = new WasmPluginModule(bundle, trust);
        var kernel = new InMemoryKernel(new PluginTestDomainModule(), plugin);
        var catalog = ModuleCatalog.Build([new PluginTestDomainModule(), plugin]);

        Assert.True(kernel.Execute(TestContexts.Default, CommandPlan.Of(new SetRuleBinding(Id(), "rule-test.pricing", "acme.five-percent"))).Committed);
        var rules = ReadSideRules.For(catalog, kernel, TestContexts.Default);
        var session = await rules.OpenAsync(["rule-test.pricing"], 0, TestContext.Current.CancellationToken);
        session.BeginPass(discovery: false);
        var answer = session.Provide(PricingRuleSlot, new FeeRuleRequest(TestContexts.Default.Company, 200m));
        Assert.Equal(new FeeRuleResult(10.00m, "wasm-rule"), answer);

        // When the bound Wasm rule provider traps on the read side:
        // - discovery pass suppresses the refusal (returns built-in so discovery finishes),
        // - real pass converts HookRefusedException to RuleRefusedException preserving plugin.trap.
        Assert.True(kernel.Execute(TestContexts.Default, CommandPlan.Of(new SetRuleBinding(Id(), "rule-test.pricing", "acme.trapping-rule"))).Committed);
        var trapSession = await ReadSideRules.For(catalog, kernel, TestContexts.Default).OpenAsync(["rule-test.pricing"], 0, TestContext.Current.CancellationToken);
        trapSession.BeginPass(discovery: true);
        var discoveryAnswer = trapSession.Provide(PricingRuleSlot, new FeeRuleRequest(TestContexts.Default.Company, 200m));
        Assert.Equal("built-in", discoveryAnswer.Note);

        trapSession.BeginPass(discovery: false);
        var refused = Assert.Throws<RuleRefusedException>(() =>
            trapSession.Provide(PricingRuleSlot, new FeeRuleRequest(TestContexts.Default.Company, 200m)));
        Assert.Equal(PluginErrorCodes.Trap, refused.Error.Code);
    }
}
