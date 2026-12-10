using NewDay.Kernel.Testing;
using NewDay.Kernel.Tests.Toy;
using static NewDay.Kernel.Tests.Rules.RuleHarness;

namespace NewDay.Kernel.Tests.Rules;

/// <summary>
/// docs/specs/rule-bindings.md §4 <c>rule-binding.set</c> and §5's errors on the in-memory kernel: saving a binding
/// version (RB20, RB22–RB24, decision 5), the refusals (RB30–RB33, RB35), and the command's place in the catalog.
/// Every command is simulated before it executes. RB34 (scope over REST) is in NewDay.Host.Tests.
/// </summary>
public sealed class RuleBindingSetTests
{
    private static int VersionsOf(InMemoryKernel kernel, StreamId record) => kernel.RecordVersions.Count(v => v.Record == record);

    [Fact]
    public void RB20_P_binds_the_rule_and_the_record_gets_version_one_simulated_first()
    {
        // [SCENARIO] RB20
        var (kernel, spy) = GToy();
        var command = Bind("toy.flat-five");
        var before = State(kernel);

        var simulated = kernel.Simulate(P, CommandPlan.Of(command));
        Assert.Equal(before, State(kernel));
        var preview = Assert.Single(simulated.Records);

        var executed = Run(kernel, spy, P, command);

        Assert.True(executed.Committed, Errors(executed));
        var saved = Assert.Single(executed.Records);
        Assert.Equal((RuleToys.Binding(RuleToys.A), 1L), (saved.Record, saved.Version));
        Assert.Equal(new RuleBindingState("toy.discount", "toy.flat-five"), saved.State);
        Assert.Equal((preview.Record, preview.Version, preview.State), (saved.Record, saved.Version, saved.State));
        Assert.Empty(executed.Events);
        Assert.Equal(new RuleBindingState("toy.discount", "toy.flat-five"), kernel.State<RuleBindingState>(RuleToys.Binding(RuleToys.A)));
        Assert.Null(kernel.State<RuleBindingState>(RuleToys.Binding(RuleToys.B)));
    }

    [Fact]
    public void RB20_the_record_key_is_the_company_in_D_format_and_the_slot()
    {
        Assert.Equal("rule-binding/00000000-0000-0000-0000-0000000000c1:toy.discount", RuleToys.Binding(RuleToys.A).ToString());
        Assert.Equal(RuleBindings.Category, RuleToys.Binding(RuleToys.A).Category);
    }

    [Fact]
    public void RB22_setting_the_provider_already_bound_saves_nothing()
    {
        // [SCENARIO] RB22
        var (kernel, spy) = GToy();
        GivenBound(kernel, "toy.flat-five");

        var again = Run(kernel, spy, P, Bind("toy.flat-five"));

        Assert.True(again.Succeeded, Errors(again));
        Assert.Empty(again.Records);
        Assert.Equal(1, VersionsOf(kernel, RuleToys.Binding(RuleToys.A)));
    }

    [Fact]
    public void RB23_setting_built_in_where_no_record_exists_saves_nothing()
    {
        // [SCENARIO] RB23
        var (kernel, spy) = GToy();

        var result = Run(kernel, spy, P, Bind(RuleBindings.BuiltIn));

        Assert.True(result.Succeeded, Errors(result));
        Assert.Empty(result.Records);
        Assert.Null(kernel.State<RuleBindingState>(RuleToys.Binding(RuleToys.A)));
        Assert.Equal(0, VersionsOf(kernel, RuleToys.Binding(RuleToys.A)));
    }

    [Fact]
    public async Task RB24_setting_built_in_after_a_provider_saves_version_two_and_the_built_in_rule_answers_again()
    {
        // [SCENARIO] RB24
        var (kernel, spy) = GToy();
        var first = Bind("toy.flat-five");
        Given(kernel, P, first);

        var back = Run(kernel, spy, P, Bind(RuleBindings.BuiltIn));
        var saved = Assert.Single(back.Records);
        Assert.Equal(2L, saved.Version);
        Assert.Equal(new RuleBindingState("toy.discount", RuleBindings.BuiltIn), saved.State);

        var quote = Run(kernel, spy, P, Quote());
        Assert.Equal(0m, Percent(quote));
        Assert.Equal(0, spy.NamedCalls);
        Assert.Contains(BindingOfA + "@2", Reads(quote));

        var versions = await kernel.ReadRecordVersionsAsync(P.Tenant, RuleToys.Binding(RuleToys.A), TestContext.Current.CancellationToken);
        Assert.Equal([1L, 2L], versions.Select(v => v.Version));
        Assert.Equal(["toy.flat-five", RuleBindings.BuiltIn], versions.Select(v => ((RuleBindingState)v.State).Provider));
        foreach (var version in versions)
        {
            var audit = Assert.Single(kernel.Audit, a => a.CommandId == version.CommandId);
            Assert.Equal(P.Actor, audit.Actor);
            Assert.Equal("rule-binding.set", audit.CommandName);
        }
    }

    [Fact]
    public void RB24_a_third_change_to_another_provider_is_version_three()
    {
        var (kernel, spy) = GToy();
        GivenBound(kernel, "toy.flat-five");
        GivenBound(kernel, RuleBindings.BuiltIn);

        var result = Run(kernel, spy, P, Bind("toy.loyalty"));

        Assert.Equal(3L, Assert.Single(result.Records).Version);
    }

    // ---- 4. Refusals ----------------------------------------------------------------------------------------------

    public static TheoryData<string> NonPersons() => ["agent", "system", "plugin"];

    [Theory]
    [MemberData(nameof(NonPersons))]
    public void RB30_only_a_person_may_set_a_binding(string kind)
    {
        // [SCENARIO] RB30: an agent may only suggest a change (decision 9).
        var context = kind switch { "agent" => G, "system" => SystemActor, _ => Plugin };
        var (kernel, spy) = GToy();

        var result = Run(kernel, spy, context, Bind("toy.flat-five"));

        var error = Refusal(result, RuleBindingErrorCodes.NeedsPerson);
        Assert.Null(error.Field);
        Assert.Equal("person-required", error.Rule);
        Assert.Equal(0, VersionsOf(kernel, RuleToys.Binding(RuleToys.A)));
    }

    [Fact]
    public void RB30_an_agent_cannot_set_built_in_either()
    {
        var (kernel, spy) = GToy();
        GivenBound(kernel, "toy.flat-five");

        Refusal(Run(kernel, spy, G, Bind(RuleBindings.BuiltIn)), RuleBindingErrorCodes.NeedsPerson);
        Assert.Equal(1, VersionsOf(kernel, RuleToys.Binding(RuleToys.A)));
    }

    [Fact]
    public void RB31_an_unknown_slot_is_refused_on_the_slot()
    {
        // [SCENARIO] RB31
        var (kernel, spy) = GToy();

        var error = Refusal(Run(kernel, spy, P, Bind("toy.flat-five", slot: "toy.nothing")), RuleBindingErrorCodes.SlotUnknown);

        Assert.Equal(("slot", "rule-declared"), (error.Field, error.Rule));
    }

    [Fact]
    public void RB32_a_slot_that_is_not_a_rule_is_refused_as_not_bindable()
    {
        // [SCENARIO] RB32: toy.region is known through its unnamed provider.
        var (kernel, spy) = GToy();

        var error = Refusal(Run(kernel, spy, P, Bind(RuleBindings.BuiltIn, slot: "toy.region")), RuleBindingErrorCodes.SlotNotBindable);

        Assert.Equal(("slot", "rule-declared"), (error.Field, error.Rule));
    }

    [Fact]
    public void RB33_an_unknown_provider_is_refused_listing_the_known_ones_ordinally()
    {
        // [SCENARIO] RB33
        var (kernel, spy) = GToy();

        var error = Refusal(Run(kernel, spy, P, Bind("acme.other")), RuleBindingErrorCodes.ProviderUnknown);

        Assert.Equal(("provider", "provider-registered"), (error.Field, error.Rule));
        Assert.Equal("toy.discount", Arg(error, "slot"));
        Assert.Equal("acme.other", Arg(error, "provider"));
        Assert.Equal("built-in,toy.flat-five,toy.loyalty,toy.plus-five", Arg(error, "known"));
        Assert.Equal("rule-binding.set", error.Suggestion?.Command);
    }

    [Fact]
    public void RB33_a_provider_of_another_slot_is_unknown_on_this_one()
    {
        // The region provider is unnamed; a named provider of another rule is not a provider of toy.discount.
        var other = ProviderSlot.Chained<DiscountRequest, DiscountResult>("toy.other-rule", _ => new(0m));
        var spy = new RuleSpy();
        var kernel = new InMemoryKernel(RuleToys.Modules(spy, new Module("toy.second-rule", b => b
            .DecisionRule(other, RuleToys.T("Other", "Muu"), RuleToys.T("Other", "Muu"))
            .Rule(other, new RuleProviderDefinition("toy.only-other", RuleToys.T("O", "O"), RuleToys.T("O", "O")), new Previous()))));

        Refusal(Run(kernel, spy, P, Bind("toy.only-other")), RuleBindingErrorCodes.ProviderUnknown);
        Assert.True(Run(kernel, spy, P, Bind("toy.only-other", slot: "toy.other-rule")).Committed);
    }

    [Fact]
    public void RB35_the_generic_restore_of_a_binding_is_refused()
    {
        // [SCENARIO] RB35
        var (kernel, spy) = GToy();
        GivenBound(kernel, "toy.flat-five");
        GivenBound(kernel, RuleBindings.BuiltIn);

        var result = Run(kernel, spy, P, new RestoreRecordVersion(Id(), BindingOfA, 1));

        var error = Refusal(result, RuleBindingErrorCodes.RestoreNotSupported);
        Assert.Equal(("record", "binding-change-by-command"), (error.Field, error.Rule));
        Assert.Equal("rule-binding.set", error.Suggestion?.Command);
        Assert.Equal(RuleBindings.BuiltIn, kernel.State<RuleBindingState>(RuleToys.Binding(RuleToys.A))!.Provider);
        Assert.Equal(2, VersionsOf(kernel, RuleToys.Binding(RuleToys.A)));
    }

    // ---- The reason (erratum RBE15 ruling 2) ------------------------------------------------------------------------

    [Fact]
    public void RBE15_a_reason_of_200_characters_commits_and_is_kept_on_the_audit_record()
    {
        // §4: reason optional, at most 200 characters, stored on the audit record like any reason.
        var (kernel, spy) = GToy();
        var reason = new string('r', 200);
        var command = Bind("toy.flat-five") with { Reason = reason };

        var result = Run(kernel, spy, P, command);

        Assert.True(result.Committed, Errors(result));
        var audit = Assert.Single(kernel.Audit, a => a.CommandId == command.CommandId);
        Assert.Equal(reason, Assert.IsType<SetRuleBinding>(audit.Command).Reason);
        Assert.Equal("toy.flat-five", kernel.State<RuleBindingState>(RuleToys.Binding(RuleToys.A))!.Provider);
    }

    [Fact]
    public void RBE15_a_reason_of_201_characters_is_refused_as_too_long_and_nothing_is_saved()
    {
        var (kernel, spy) = GToy();
        var before = State(kernel);
        var auditBefore = kernel.Audit.Count;

        var error = Refusal(Run(kernel, spy, P, Bind("toy.flat-five") with { Reason = new string('r', 201) }), RuleBindingErrorCodes.ReasonTooLong);

        Assert.Equal(("reason", "max-length"), (error.Field, error.Rule));
        Assert.Equal("200", Arg(error, "max"));
        Assert.Equal(before, State(kernel));
        Assert.Equal(auditBefore, kernel.Audit.Count);
        Assert.Null(kernel.State<RuleBindingState>(RuleToys.Binding(RuleToys.A)));
    }

    [Fact]
    public void RBE15_the_reason_is_optional_so_the_command_does_not_require_one()
    {
        // Ruling 2: an optional member, not [RequiresReason]; a binding without a reason commits (RB20 relies on it).
        Assert.Null(Attribute.GetCustomAttribute(typeof(SetRuleBinding), typeof(RequiresReasonAttribute)));
        var (kernel, spy) = GToy();

        var command = Bind("toy.flat-five");

        var result = Run(kernel, spy, P, command);

        Assert.True(result.Committed, Errors(result));
        Assert.Null(Assert.IsType<SetRuleBinding>(Assert.Single(kernel.Audit, a => a.CommandId == command.CommandId).Command).Reason);
    }

    // ---- The command in the catalog -------------------------------------------------------------------------------

    [Fact]
    public void The_command_is_a_kernel_command_named_rule_binding_set()
    {
        var catalog = ModuleCatalog.Build(RuleToys.Modules(new RuleSpy()));

        Assert.Equal("rule-binding.set", ContractNameAttribute.Of(typeof(SetRuleBinding)));
        Assert.Equal("rule-binding.set", catalog.KernelCommands[typeof(SetRuleBinding)]);
        Assert.Equal(typeof(RuleBindingState), catalog.StateType(RuleBindings.Category));
        Assert.True(catalog.IsRecord(RuleBindings.Category));
    }

    private sealed class Previous : IChainedProvider<DiscountRequest, DiscountResult>
    {
        public DiscountResult Provide(DiscountRequest request, DiscountResult previous, IReadContext reads) => previous;
    }

    private sealed class Module(string name, Action<IModuleBuilder> register) : IModule
    {
        public string Name => name;

        public void Register(IModuleBuilder builder) => register(builder);
    }
}
