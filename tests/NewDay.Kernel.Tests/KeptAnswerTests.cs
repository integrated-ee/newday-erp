using NewDay.Kernel.Testing;
using NewDay.Kernel.Tests.Toy;

namespace NewDay.Kernel.Tests;

/// <summary>
/// Spec docs/specs/slice-4/period-close.md erratum #909, beside its scenarios (<c>CloseBlockersKeptScenarios</c>): how the answers
/// before and after a provider's step are compared, what a missing answer counts as, and that such a slot is no decision rule.
/// </summary>
public sealed class KeptAnswerTests
{
    private sealed record Report(string What, int Strength = 0);

    private static readonly ProviderSlot<string, IReadOnlyList<Report>?> Reports = ProviderSlot.Chained<string, IReadOnlyList<Report>?>(
        "test.reports", _ => [], keeps: reports => reports!.Select(r => new KeptAnswer(r.What, r.Strength)));

    private static readonly ProviderSlot<string, IReadOnlyList<Report>?> Replaceable =
        ProviderSlot.Chained<string, IReadOnlyList<Report>?>("test.replaceable", _ => []);

    /// <summary>Answers <paramref name="slot"/> with <paramref name="answer"/> of what it is given.</summary>
    private sealed class Answering(string name, ProviderSlot<string, IReadOnlyList<Report>?> slot, Func<IReadOnlyList<Report>?, IReadOnlyList<Report>?> answer)
        : IModule, IChainedProvider<string, IReadOnlyList<Report>?>
    {
        public string Name => name;

        public void Register(IModuleBuilder builder) => builder.Provide(slot, this);

        public IReadOnlyList<Report>? Provide(string request, IReadOnlyList<Report>? previous, IReadContext reads) => answer(previous);
    }

    private sealed class RuleOwner(ProviderSlot<DiscountRequest, DiscountResult> slot) : IModule
    {
        public string Name => "rules";

        public void Register(IModuleBuilder builder) => builder.DecisionRule(slot, RuleToys.T("Discount", "Allahindlus"), RuleToys.T("Discount.", "Allahindlus."));
    }

    private static Task<IReadOnlyList<Report>?> AskAsync(ProviderSlot<string, IReadOnlyList<Report>?> slot, params IModule[] modules) =>
        new InMemoryKernel(ModuleCatalog.Build(modules)).ReadCommittedAsync(TestContexts.Default, reads => reads.Provide(slot, "x"), TestContext.Current.CancellationToken);

    [Fact]
    public void Of_several_with_one_name_as_many_stay_and_each_as_strong()
    {
        // [SCENARIO] PC102: the strongest is compared with the strongest, so the order does not matter.
        Assert.Null(Reports.CheckKept([new("a", 1), new("a")], [new("a"), new("a", 1), new("b")]));
        Assert.Null(Reports.CheckKept([new("a")], [new("a", 1)]));
        Assert.Null(Reports.CheckKept([], [new("a")]));
        Assert.Equal("a is missing.", Reports.CheckKept([new("a"), new("a")], [new("a"), new("b")]));
        Assert.Equal("a is weaker.", Reports.CheckKept([new("a", 1), new("a", 1)], [new("a", 1), new("a")]));

        // Of a strong and a weak one the weak one alone does not stand in for the strong.
        Assert.Equal("a is weaker, a is missing.", Reports.CheckKept([new("a"), new("a", 1)], [new("a")]));
    }

    [Fact]
    public void A_refusal_names_the_first_few_and_counts_the_rest()
    {
        // The strongest first: they are what blocks.
        var reported = Enumerable.Range(1, 8).Select(i => new Report("r" + i, i == 8 ? 1 : 0)).ToArray();

        Assert.Equal("r8 is missing, r1 is missing, r2 is missing, r3 is missing, r4 is missing and 3 more.", Reports.CheckKept(reported, []));
        Assert.Equal("r1 is missing, r2 is missing, r3 is missing, r4 is missing, r5 is missing.", Reports.CheckKept(reported[..5], null));
    }

    [Fact]
    public void A_missing_answer_counts_as_the_empty_one()
    {
        // [SCENARIO] Erratum #909: as the answer a provider was given, and as the one it returned.
        Assert.Null(Reports.CheckKept(null, null));
        Assert.Null(Reports.CheckKept(null, [new("a")]));
        Assert.Equal("a is missing.", Reports.CheckKept([new("a")], null));
    }

    [Fact]
    public async Task No_answer_of_a_guarded_slot_reaches_neither_the_next_provider_nor_who_asked()
    {
        // [SCENARIO] Erratum #909: "a missing list (null) counts as an empty one".
        IReadOnlyList<Report>? given = [new("not asked")];

        Assert.Equal([], await AskAsync(Reports, new Answering("nothing", Reports, _ => null)));
        Assert.Equal([new("a")], await AskAsync(
            Reports,
            new Answering("nothing", Reports, _ => null),
            new Answering("something", Reports, previous =>
            {
                given = previous;
                return [new("a")];
            })));
        Assert.Equal([], given);
    }

    [Fact]
    public async Task The_module_whose_step_dropped_it_is_named()
    {
        // [SCENARIO] PC100, PC103: on the read side as well; "it holds wherever the slot is asked".
        var refused = await Assert.ThrowsAsync<HookRefusedException>(() => AskAsync(
            Reports,
            new Answering("first", Reports, _ => [new("a")]),
            new Answering("second", Reports, _ => null),
            new Answering("third", Reports, _ => [new("a")])));

        var error = refused.Error;
        Assert.Equal((KernelErrorCodes.ProviderDroppedAnswer, "earlier-answers-kept", null), (error.Code, error.Rule, error.Field));
        Assert.Equal(("test.reports", "second", "a is missing."), (error.Args?["slot"], error.Args?["provider"], error.Args?["problem"]));
        Assert.Equal("The module second removed or weakened what another module reported (test.reports): a is missing.", error.Message);
    }

    [Fact]
    public async Task An_answer_that_cannot_be_compared_is_refused_and_its_module_named()
    {
        // [SCENARIO] PC106: from the only provider, one before others and one after them.
        var broken = new Answering("broken", Reports, _ => [new("a"), null!]);
        var sound = new Answering("sound", Reports, previous => [.. previous!, new("b")]);
        foreach (var modules in new IModule[][] { [broken], [broken, sound], [sound, broken] })
        {
            var refused = await Assert.ThrowsAsync<HookRefusedException>(() => AskAsync(Reports, modules));

            var error = refused.Error;
            Assert.Equal(("kernel.provider-answer-invalid", "provider-answer-valid", null), (error.Code, error.Rule, error.Field));
            Assert.Equal(("test.reports", "broken"), (error.Args?["slot"], error.Args?["provider"]));
            Assert.Equal("The module broken gave an answer that cannot be used (test.reports).", error.Message);
        }
    }

    [Fact]
    public async Task In_any_other_chained_slot_a_provider_replaces_the_answer()
    {
        // [SCENARIO] Erratum #909: the control; null stays an answer there.
        Assert.False(Replaceable.KeepsEarlierAnswers);
        Assert.Null(Replaceable.CheckKept([new("a")], []));
        Assert.Null(await AskAsync(Replaceable, new Answering("first", Replaceable, _ => [new("a")]), new Answering("second", Replaceable, _ => null)));
    }

    [Fact]
    public void A_slot_that_keeps_the_earlier_answers_is_no_decision_rule()
    {
        // A rule's provider replaces the answer by design (docs/specs/rule-bindings.md), so a slot is one or the other.
        var keeping = ProviderSlot.Chained<DiscountRequest, DiscountResult>("test.keeping", _ => new(0m), keeps: _ => [new KeptAnswer("a discount")]);

        var error = Assert.Throws<ModuleCatalogException>(() => ModuleCatalog.Build([new RuleOwner(keeping)]));

        Assert.Contains("rules", error.Message, StringComparison.Ordinal);
        Assert.Contains("test.keeping", error.Message, StringComparison.Ordinal);
        Assert.NotNull(ModuleCatalog.Build([new RuleOwner(ProviderSlot.Chained<DiscountRequest, DiscountResult>("test.keeping", _ => new(0m)))]));
    }
}
