using NewDay.Kernel.Testing;
using NewDay.Kernel.Tests.Toy;
using static NewDay.Kernel.Tests.Rules.RuleHarness;

namespace NewDay.Kernel.Tests.Rules;

/// <summary>
/// docs/specs/rule-bindings.md §2 on the command side (in memory): the built-in rule when unbound (RB10–RB14), the bound
/// provider and the evaluation order built-in → ordinary refinements → bound provider → statutory refinements
/// (RB21, RB25–RB27, decision 6), the answer-time refusals and the exceptions that pass through (RB40–RB45, decisions 7
/// and 11), and simulation (RB52). Every command is simulated before it executes (<see cref="RuleHarness.Run"/>).
/// </summary>
public sealed class RuleResolutionTests
{
    // ---- 2. Unbound: the built-in rule --------------------------------------------------------------------------

    [Fact]
    public void RB10_unbound_the_quote_gets_the_built_in_zero_and_reads_the_absent_binding_at_version_zero()
    {
        // [SCENARIO] RB10
        var (kernel, spy) = GToy();

        var result = Run(kernel, spy, P, Quote());

        Assert.Equal(0m, Percent(result));
        Assert.Contains(BindingOfA + "@0", Reads(result));
        Assert.Equal(0, spy.NamedCalls);
    }

    [Fact]
    public void RB11_an_unnamed_refinement_runs_for_every_company_and_no_named_provider_runs()
    {
        // [SCENARIO] RB11
        var (kernel, spy) = GToy(s => new RoundToyModule(s));

        var result = Run(kernel, spy, P, Quote());

        Assert.Equal(1m, Percent(result));
        Assert.Equal(1, spy["toy.round"]);
        Assert.Equal(0, spy.NamedCalls);
    }

    [Fact]
    public void RB12_a_chained_slot_that_is_not_a_rule_reads_no_binding_and_answers_as_today()
    {
        // [SCENARIO] RB12
        var (kernel, spy) = GToy();

        var result = Run(kernel, spy, P, new QuoteDiscount(Id(), "C1", AskRegion: true));

        Assert.Equal(RegionToyModule.Answer, Percent(result));
        Assert.DoesNotContain(Reads(result), r => r.StartsWith(RuleBindings.Category + "/", StringComparison.Ordinal));
        Assert.Equal(1, spy["toy.region"]);
    }

    [Fact]
    public void RB13_asking_for_another_company_is_refused_and_reads_no_binding_of_it()
    {
        // [SCENARIO] RB13
        var (kernel, spy) = GToy();
        GivenBound(kernel, "toy.flat-five", PInB);

        var result = Run(kernel, spy, P, new QuoteDiscount(Id(), "C1", AskCompany: RuleToys.B.Value));

        var error = Refusal(result, KernelErrorCodes.RuleCompanyMismatch);
        Assert.Null(error.Field);
        Assert.Equal("rule-own-company", error.Rule);
        Assert.Equal("toy.discount", Arg(error, "slot"));
        Assert.Equal(RuleToys.B.Value.ToString("D"), Arg(error, "company"));
        Assert.DoesNotContain(Reads(result), r => r.StartsWith(BindingOfB, StringComparison.Ordinal));
        Assert.Equal(0, spy["toy.flat-five"]);
    }

    [Fact]
    public void RB14_a_tenant_wide_command_gets_built_in_plus_refinements_and_reads_no_binding()
    {
        // [SCENARIO] RB14
        var (kernel, spy) = GToy(s => new RoundToyModule(s));
        GivenBound(kernel, "toy.flat-five");

        var result = Run(kernel, spy, TenantWide, Quote());

        Assert.Equal(1m, Percent(result)); // built-in 0 plus the ordinary refinement; the binding of A is not read
        Assert.DoesNotContain(Reads(result), r => r.StartsWith(RuleBindings.Category + "/", StringComparison.Ordinal));
        Assert.Equal(0, spy.NamedCalls);
    }

    // ---- 3. Bound -------------------------------------------------------------------------------------------------

    [Fact]
    public void RB21_the_bound_provider_answers_in_A_once_and_B_keeps_the_built_in_rule()
    {
        // [SCENARIO] RB21
        var (kernel, spy) = GToy();
        GivenBound(kernel, "toy.flat-five");

        var inA = Run(kernel, spy, P, Quote());
        Assert.Equal(5m, Percent(inA));
        Assert.Equal(1, spy["toy.flat-five"]);
        Assert.Equal(0, spy["toy.loyalty"] + spy["toy.plus-five"]);
        Assert.Contains(BindingOfA + "@1", Reads(inA));

        var inB = Run(kernel, spy, PInB, Quote());
        Assert.Equal(0m, Percent(inB));
        Assert.Equal(0, spy.NamedCalls);
        Assert.Contains(BindingOfB + "@0", Reads(inB));
        Assert.DoesNotContain(Reads(inB), r => r.StartsWith(BindingOfA, StringComparison.Ordinal));
    }

    [Fact]
    public void RB21_the_audit_record_shows_the_binding_version_that_decided()
    {
        // §2: "The audit record of a committed command therefore shows which binding version ... decided it."
        var (kernel, spy) = GToy();
        GivenBound(kernel, "toy.flat-five");

        var result = Run(kernel, spy, P, Quote());

        var audit = Assert.Single(kernel.Audit, a => a.CommandId == Assert.Single(result.Steps).Command.CommandId);
        Assert.Contains(audit.Reads, r => r.Stream == RuleToys.Binding(RuleToys.A) && r.Version == 1);
    }

    [Fact]
    public void RB25_built_in_then_the_ordinary_refinement_then_the_bound_provider()
    {
        // [SCENARIO] RB25: 0, refinement 1, bound plus-five 1 + 5.
        var (kernel, spy) = GToy(s => new RoundToyModule(s));
        GivenBound(kernel, "toy.plus-five");

        var result = Run(kernel, spy, P, Quote());

        Assert.Equal(6m, Percent(result));
        Assert.Equal((1, 1), (spy["toy.round"], spy["toy.plus-five"]));
    }

    [Fact]
    public void RB25_the_ordinary_refinement_runs_before_the_bound_provider_not_after()
    {
        // Decision 6, step order: with flat-five bound the refinement's +1 is overwritten (5); were it run after the
        // bound provider the answer would be 6.
        var (kernel, spy) = GToy(s => new RoundToyModule(s));
        GivenBound(kernel, "toy.flat-five");

        Assert.Equal(5m, Percent(Run(kernel, spy, P, Quote())));
    }

    [Fact]
    public void RB26_the_loyalty_provider_reads_its_record_and_falls_back_to_previous()
    {
        // [SCENARIO] RB26
        var (kernel, spy) = GToy();
        GivenBound(kernel, "toy.loyalty");
        Given(kernel, P, new SetLoyalty(Id(), "C1", 12m));

        var c1 = Run(kernel, spy, P, Quote("C1"));
        Assert.Equal(12m, Percent(c1));
        Assert.Contains(BindingOfA + "@1", Reads(c1));
        Assert.Contains(RuleToys.Loyalty(RuleToys.A, "C1") + "@1", Reads(c1));

        var c2 = Run(kernel, spy, P, Quote("C2"));
        Assert.Equal(0m, Percent(c2));
        Assert.Contains(BindingOfA + "@1", Reads(c2));
        Assert.Contains(RuleToys.Loyalty(RuleToys.A, "C2") + "@0", Reads(c2));
    }

    [Fact]
    public void RB27_the_statutory_refinement_runs_after_the_bound_provider()
    {
        // [SCENARIO] RB27: loyalty answers 12, the legal cap makes it 10.
        var (kernel, spy) = GToy(s => new LawToyModule(s));
        GivenBound(kernel, "toy.loyalty");
        Given(kernel, P, new SetLoyalty(Id(), "C1", 12m));

        var bound = Run(kernel, spy, P, Quote("C1"));
        Assert.Equal(10m, Percent(bound));
        Assert.Equal((1, 1), (spy["toy.loyalty"], spy["toy.cap"]));

        // Unbound (company B, where C1 also has 12): built-in 0, capped 0, loyalty never runs.
        Given(kernel, PInB, new SetLoyalty(Id(), "C1", 12m));
        var unbound = Run(kernel, spy, PInB, Quote("C1"));
        Assert.Equal(0m, Percent(unbound));
        Assert.Equal((0, 1), (spy["toy.loyalty"], spy["toy.cap"]));
    }

    [Fact]
    public void RB27_a_statutory_refinement_registered_before_the_rule_providers_still_runs_last()
    {
        // Decision 6 is by class, not registration order: toy.law registers before toy.loyalty here.
        var spy = new RuleSpy();
        var kernel = new InMemoryKernel(new PricingToyModule(spy), new LawToyModule(spy), new LoyaltyToyModule(spy), new FlatToyModule(spy), new RegionToyModule(spy));
        GivenBound(kernel, "toy.loyalty");
        Given(kernel, P, new SetLoyalty(Id(), "C1", 12m));

        Assert.Equal(10m, Percent(Run(kernel, spy, P, Quote("C1"))));
    }

    // ---- 5. Answer-time errors ------------------------------------------------------------------------------------

    [Fact]
    public void RB40_a_binding_to_an_uninstalled_provider_refuses_and_never_falls_back()
    {
        // [SCENARIO] RB40
        var (full, _) = GToy();
        GivenBound(full, "toy.flat-five");
        var spy = new RuleSpy();
        var kernel = full.Replay(ModuleCatalog.Build([new PricingToyModule(spy), new LoyaltyToyModule(spy), new RegionToyModule(spy)]));
        var before = State(kernel);

        var result = Run(kernel, spy, P, Quote());

        var error = Refusal(result, KernelErrorCodes.RuleProviderMissing);
        Assert.Equal("bound-provider-installed", error.Rule);
        Assert.Equal(("toy.discount", "toy.flat-five"), (Arg(error, "slot"), Arg(error, "provider")));
        Assert.Equal("rule-binding.set", error.Suggestion?.Command);
        Assert.Equal(before, State(kernel));
        Assert.Equal(0m, Percent(Run(kernel, spy, PInB, Quote())));
    }

    [Fact]
    public void RB41_setting_the_built_in_rule_needs_no_missing_provider_and_quotes_work_again()
    {
        // [SCENARIO] RB41
        var (full, _) = GToy();
        GivenBound(full, "toy.flat-five");
        var spy = new RuleSpy();
        var kernel = full.Replay(ModuleCatalog.Build([new PricingToyModule(spy), new LoyaltyToyModule(spy), new RegionToyModule(spy)]));

        var reset = Run(kernel, spy, P, Bind(RuleBindings.BuiltIn));

        Assert.True(reset.Committed, Errors(reset));
        var saved = Assert.Single(reset.Records);
        Assert.Equal((RuleToys.Binding(RuleToys.A), 2L), (saved.Record, saved.Version));
        Assert.Equal(new RuleBindingState("toy.discount", RuleBindings.BuiltIn), saved.State);
        Assert.Equal(0m, Percent(Run(kernel, spy, P, Quote())));
    }

    [Fact]
    public void RB42_a_bound_result_that_fails_the_check_is_refused_naming_the_provider_and_problem()
    {
        // [SCENARIO] RB42
        var (kernel, spy) = GToy(s => new BadToyModule(s));
        GivenBound(kernel, "toy.over");

        var error = Refusal(Run(kernel, spy, P, Quote()), KernelErrorCodes.RuleResultInvalid);

        Assert.Null(error.Field);
        Assert.Equal("rule-result-valid", error.Rule);
        Assert.Equal(("toy.discount", "toy.over", RuleToys.Problem), (Arg(error, "slot"), Arg(error, "provider"), Arg(error, "problem")));
        Assert.Equal("rule-binding.set", error.Suggestion?.Command);
        Assert.DoesNotContain(kernel.Log, e => e.Event is DiscountQuoted);
    }

    [Fact]
    public void RB43_a_throwing_provider_is_refused_without_returning_the_exception()
    {
        // [SCENARIO] RB43
        var (kernel, spy) = GToy(s => new BadToyModule(s));
        GivenBound(kernel, "toy.throws");

        var error = Refusal(Run(kernel, spy, P, Quote()), KernelErrorCodes.RuleProviderFailed);

        Assert.Equal("provider-total", error.Rule);
        Assert.Equal(("toy.discount", "toy.throws"), (Arg(error, "slot"), Arg(error, "provider")));
        Assert.Equal("rule-binding.set", error.Suggestion?.Command);
        Assert.DoesNotContain(BadToyModule.Secret, KernelJson.Canonical(error), StringComparison.Ordinal);
    }

    [Fact]
    public void RB44_a_refinement_result_failing_the_check_names_the_refinements_module()
    {
        // [SCENARIO] RB44
        var (kernel, spy) = GToy(s => new NegativeToyModule(s));

        var error = Refusal(Run(kernel, spy, P, Quote()), KernelErrorCodes.RuleResultInvalid);

        Assert.Equal(("toy.discount", "toy.negative", RuleToys.Problem), (Arg(error, "slot"), Arg(error, "provider"), Arg(error, "problem")));
    }

    [Fact]
    public void RB44_a_throwing_refinement_is_refused_naming_its_module()
    {
        var throwing = new Module("toy.broken", b => b.Provide(RuleToys.Discount, new Throwing()));
        var spy = new RuleSpy();
        var kernel = new InMemoryKernel(RuleToys.Modules(spy, throwing));

        var error = Refusal(Run(kernel, spy, P, Quote()), KernelErrorCodes.RuleProviderFailed);

        Assert.Equal(("toy.discount", "toy.broken"), (Arg(error, "slot"), Arg(error, "provider")));
    }

    [Fact]
    public void RB44_a_failing_statutory_refinement_is_refused_naming_its_module_even_after_a_good_bound_answer()
    {
        var overCap = new Module("toy.strict-law", b => b.Provide(RuleToys.Discount, new Fixed(101m), Refinement.Statutory));
        var spy = new RuleSpy();
        var kernel = new InMemoryKernel(RuleToys.Modules(spy, overCap));
        GivenBound(kernel, "toy.flat-five");

        var error = Refusal(Run(kernel, spy, P, Quote()), KernelErrorCodes.RuleResultInvalid);

        Assert.Equal("toy.strict-law", Arg(error, "provider"));
    }

    [Fact]
    public async Task D7_the_check_never_runs_on_the_initial_value()
    {
        // Decision 7: "never on the initial value" — a built-in 200 with a 0..100 check, no providers, is the answer.
        var lenient = ProviderSlot.Chained<DiscountRequest, DiscountResult>("toy.lenient", _ => new(200m), (_, r) => r.Percent > 100m ? "too much" : null);
        var kernel = new InMemoryKernel(new Module("toy.lenient-owner", b => b.DecisionRule(lenient, RuleToys.T("L", "L"), RuleToys.T("L", "L"))));

        var answer = await kernel.ReadCommittedAsync(P, reads => reads.Provide(lenient, new DiscountRequest(RuleToys.A, "C1")), TestContext.Current.CancellationToken);

        Assert.Equal(200m, answer.Percent);
    }

    [Fact]
    public void RBE15_operation_canceled_in_a_bound_provider_propagates_from_execute_and_nothing_is_committed()
    {
        // Erratum RBE15 ruling 5 (decision 11): on the command side the cancellation propagates as a cancelled request,
        // as cancellation behaves today. No outcome is recorded (no audit record, no refusal) and nothing commits.
        var (kernel, spy) = GToy(s => new BadToyModule(s));
        GivenBound(kernel, "toy.cancels");
        var before = State(kernel);
        spy.Reset();

        Assert.ThrowsAny<OperationCanceledException>(() => kernel.Execute(P, CommandPlan.Of(Quote())));

        Assert.Equal(1, spy["toy.cancels"]);
        Assert.Equal(before, State(kernel));
        Assert.DoesNotContain(kernel.Log, e => e.Event is DiscountQuoted);
    }

    [Fact]
    public void RBE15_operation_canceled_in_a_bound_provider_propagates_from_simulate_too()
    {
        // Simulate and commit run the same code path (CLAUDE.md rule 3), so a simulation is cancelled the same way.
        var (kernel, spy) = GToy(s => new BadToyModule(s));
        GivenBound(kernel, "toy.cancels");
        var before = State(kernel);

        Assert.ThrowsAny<OperationCanceledException>(() => kernel.Simulate(P, CommandPlan.Of(Quote())));

        Assert.Equal(before, State(kernel));
    }

    [Fact]
    public void RB45_an_exclusive_slot_without_provider_inside_a_rule_provider_stays_no_provider()
    {
        // [SCENARIO] RB45 (first)
        var (kernel, spy) = GToy(s => new BadToyModule(s));
        GivenBound(kernel, "toy.asks-none");

        var result = Run(kernel, spy, P, Quote());

        Assert.False(result.Committed);
        Assert.Contains(result.Errors, e => e.Code == KernelErrorCodes.NoProvider);
        Assert.DoesNotContain(result.Errors, e => e.Code == KernelErrorCodes.RuleProviderFailed);
    }

    [Fact]
    public void RB45_a_nested_company_mismatch_is_raised_once_and_not_wrapped()
    {
        // [SCENARIO] RB45 (second)
        var (kernel, spy) = GToy(s => new BadToyModule(s));
        GivenBound(kernel, "toy.asks-other");

        var error = Refusal(Run(kernel, spy, P, Quote()), KernelErrorCodes.RuleCompanyMismatch);

        Assert.Equal(RuleToys.B.Value.ToString("D"), Arg(error, "company"));
        Assert.Equal(1, spy["toy.asks-other"]);
    }

    // ---- 6. Simulation --------------------------------------------------------------------------------------------

    [Fact]
    public void RB52_simulating_the_bound_quote_returns_the_answer_and_read_set_and_writes_nothing()
    {
        // [SCENARIO] RB52
        var (kernel, spy) = GToy();
        GivenBound(kernel, "toy.loyalty");
        Given(kernel, P, new SetLoyalty(Id(), "C1", 12m));
        var before = State(kernel);
        var quote = Quote("C1");

        var simulated = kernel.Simulate(P, CommandPlan.Of(quote));

        Assert.Equal(before, State(kernel));
        Assert.False(simulated.Committed);
        Assert.Equal(12m, Assert.IsType<DiscountQuoted>(Assert.Single(simulated.Events).Event).Percent);
        var reads = Reads(simulated);
        Assert.Contains(BindingOfA + "@1", reads);
        Assert.Contains(RuleToys.Loyalty(RuleToys.A, "C1") + "@1", reads);
        Assert.Equal(Describe(simulated), Describe(kernel.Execute(P, CommandPlan.Of(quote))));
    }

    private sealed class Throwing : IChainedProvider<DiscountRequest, DiscountResult>
    {
        public DiscountResult Provide(DiscountRequest request, DiscountResult previous, IReadContext reads) => throw new InvalidOperationException("boom");
    }

    private sealed class Fixed(decimal percent) : IChainedProvider<DiscountRequest, DiscountResult>
    {
        public DiscountResult Provide(DiscountRequest request, DiscountResult previous, IReadContext reads) => new(percent);
    }

    private sealed class Module(string name, Action<IModuleBuilder> register) : IModule
    {
        public string Name => name;

        public void Register(IModuleBuilder builder) => register(builder);
    }
}
