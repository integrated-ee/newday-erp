using NewDay.Kernel;
using NewDay.Kernel.Testing;

namespace NewDay.Plugins.Tests;

/// <summary>
/// Spec docs/specs/slice-4/period-close.md erratum #909, PC106, for a plugin: an answer the slot does not take refuses what asked for it
/// and names the plugin, wherever in the chain it stands. A decision rule answers in a slot too.
/// </summary>
public sealed class PluginProviderAnswerTests
{
    private static readonly DateOnly Nov1 = new(2026, 11, 1);

    private static readonly DateOnly Nov30 = new(2026, 11, 30);

    private static readonly ProviderSlot<string, Nested> NestedSlot = ProviderSlot.Chained<string, Nested>("answers.nested", _ => new Nested([new Part("first")]));

    /// <summary>Closes November; the plugin answers after the modules given.</summary>
    private static ScenarioResult Close(string answer, params IModule[] before)
    {
        using var plugin = AnsweringPlugin.Module((
            new ExtensionHookDeclaration(ExtensionHookKind.Provider, PeriodSlots.CloseBlockers.Name, "answer") { SlotMode = SlotMode.Chained }, answer));
        return Scenario.For([new Slots(), .. before, plugin]).GivenExecuted(new OpenPeriod(Guid.NewGuid(), Nov1, Nov30)).When(new ClosePeriod(Guid.NewGuid(), Nov1));
    }

    [Theory]
    [InlineData("""{"result":[null]}""")]
    [InlineData("""{"result":[{"severity":"hard","subject":"X"}]}""")]
    [InlineData("""{"result":[{"severity":"hard","subject":"X","error":null}]}""")]
    [InlineData("""{"result":[{"severity":"hard","subject":null,"error":{"code":"acme.open","message":"Open."}}]}""")]
    [InlineData("""[null]""")]
    public void PC106_an_answer_of_a_plugin_that_the_slot_does_not_take_refuses_the_close(string answer)
    {
        // [SCENARIO] PC106: after a module that reported a blocker, and as the only provider, where nothing is compared.
        foreach (var result in new[] { Close(answer, new Reporting()), Close(answer) })
        {
            result.ThenRefused(PluginErrorCodes.InvalidOutput);
            var error = Assert.Single(result.Executed.Errors);
            Assert.Equal((null, "plugin-output-valid"), (error.Field, error.Rule));
            Assert.Equal((AnsweringPlugin.Id, "answer"), (error.Args?["plugin"], error.Args?["function"]));
            Assert.Equal(PeriodStatus.Open, Assert.Single(result.Kernel.State<PeriodCalendar>(Periods.Calendar(TestContexts.Default.Company))!.Periods).Status);
        }
    }

    [Fact]
    public void PC106_an_answer_the_slot_takes_counts()
    {
        // [SCENARIO] PC106, the control: a member the answer may leave out is left out.
        var result = Close("""{"result":[{"severity":"hard","subject":"X","error":{"code":"acme.open","message":"Open."}}]}""")
            .ThenRefused(PeriodErrorCodes.CloseBlocked);

        Assert.Equal(["period.close-blocked", "acme.open"], result.Executed.Errors.Select(e => e.Code));
    }

    [Theory]
    [InlineData("""{"result":{"parts":[{"name":"a"},null]}}""")]
    [InlineData("""{"result":{"Parts":[null]}}""")]
    [InlineData("""{"result":{"parts":null}}""")]
    [InlineData("""{"result":{}}""")]
    public async Task PC106_what_is_inside_an_answer_is_read_the_same(string answer)
    {
        // [SCENARIO] PC106: a list inside the answer, its name in any case, in a slot that keeps nothing.
        using var plugin = AnsweringPlugin.Module((new ExtensionHookDeclaration(ExtensionHookKind.Provider, NestedSlot.Name, "answer") { SlotMode = SlotMode.Chained }, answer));

        var refused = await Assert.ThrowsAsync<HookRefusedException>(() => new InMemoryKernel(new Slots(), plugin).ReadCommittedAsync(
            TestContexts.Default, reads => reads.Provide(NestedSlot, "asked"), TestContext.Current.CancellationToken));

        Assert.Equal((PluginErrorCodes.InvalidOutput, "plugin-output-valid"), (refused.Error.Code, refused.Error.Rule));
    }

    [Theory]
    [InlineData("""{"result":{"fee":"1.00"}}""")]
    [InlineData("""{"result":{"fee":"1.00","note":null}}""")]
    public void A_decision_rules_answer_is_read_the_same(string answer)
    {
        // Spec docs/specs/wasm-plugin-host.md erratum #854: in every slot, one a company binds to a plugin's rule included.
        var slot = PluginTestDomainModule.PricingRuleSlot.Name;
        var hook = new ExtensionHookDeclaration(ExtensionHookKind.RuleProvider, slot, "answer")
        {
            ProviderName = "acme.rule",
            Title = new Dictionary<string, string>(StringComparer.Ordinal) { ["en"] = "Acme's rule" },
        };
        using var plugin = AnsweringPlugin.Module((hook, answer));

        var result = Scenario.For(new PluginTestDomainModule(), plugin)
            .GivenExecuted(new SetRuleBinding(Guid.NewGuid(), slot, "acme.rule"))
            .When(new ApplyRuleQuote(Guid.NewGuid(), 200m))
            .ThenRefused(PluginErrorCodes.InvalidOutput);

        var error = Assert.Single(result.Executed.Errors);
        Assert.Equal(("plugin-output-valid", AnsweringPlugin.Id, "answer"), (error.Rule, error.Args?["plugin"], error.Args?["function"]));
    }

    /// <summary>Declares the slots, so that the plugin can be their only provider.</summary>
    private sealed class Slots : IModule
    {
        public string Name => "slots";

        public void Register(IModuleBuilder builder) => builder.DeclareSlot(PeriodSlots.CloseBlockers).DeclareSlot(NestedSlot);
    }

    private sealed record Nested(IReadOnlyList<Part> Parts);

    private sealed record Part(string Name);

    private sealed class Reporting : IModule, IChainedProvider<CloseBlockersRequest, IReadOnlyList<CloseBlocker>>
    {
        public string Name => "reporting";

        public void Register(IModuleBuilder builder) => builder.Provide(PeriodSlots.CloseBlockers, this);

        public IReadOnlyList<CloseBlocker> Provide(CloseBlockersRequest request, IReadOnlyList<CloseBlocker> previous, IReadContext reads) =>
            [.. previous, new CloseBlocker(CloseBlockerSeverity.Hard, "ITEM-1", new TypedError("reporting.pending", "Not done.", "start", "step-done"))];
    }
}
