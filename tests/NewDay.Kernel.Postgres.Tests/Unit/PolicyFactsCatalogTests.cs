using NewDay.Kernel.Testing;
using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;
using static NewDay.Kernel.Postgres.Tests.PolicyFactsKit;
using static NewDay.Kernel.Postgres.Tests.PolicyKit;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>
/// Spec docs/specs/policy-order-totals.md (#566) decision 1 and POT5: the catalog refuses a facts declaration that is not
/// a sealed, named record of labelled scalars (strings as codes only), and a facts member name declared twice on one
/// command; it accepts every allowed kind of member, a fact named like a command member (review B1), and two declarations
/// on one command whose members differ, whose facts conditions then read side by side.
/// </summary>
public sealed class PolicyFactsCatalogTests
{
    private static ModuleCatalog Build(params IModule[] modules) => ModuleCatalog.Build([new PayTestModule(), new MemoTestModule(), .. modules]);

    private static void AssertRefused(params IModule[] modules)
    {
        var refused = Assert.Throws<ModuleCatalogException>(() => Build(modules));
        Assert.NotEmpty(refused.Message + string.Join("\n", refused.Problems));
    }

    private static FactsDeclaringModule<T> Declares<T>(string module, Func<Pay, T> derive)
        where T : class => new(module, derive);

    [Fact]
    public void POT5_a_facts_record_with_a_list_member_is_refused()
    {
        // [SCENARIO] POT5 (a List<decimal> member)
        AssertRefused(Declares("facts-bad", p => new ListFacts([p.Amount])));
    }

    [Fact]
    public void POT5_a_string_fact_without_reference_or_option_is_refused()
    {
        // [SCENARIO] POT5 (a string fact without [Reference] or [Option]: free text)
        AssertRefused(Declares("facts-bad", p => new FreeTextFacts(p.Account)));
    }

    [Fact]
    public void POT5_two_modules_declaring_a_fact_netTotal_on_the_same_command_are_refused()
    {
        // [SCENARIO] POT5 (a member name clash across facts declarations of one command)
        AssertRefused(Declares("facts-a", p => new FactsA(p.Amount)), Declares("facts-b", p => new FactsB(p.Amount)));
    }

    [Fact]
    public void POT5_a_fact_named_like_another_declarations_fact_is_refused_whichever_module_declares_it_first()
    {
        // [SCENARIO] Decision 1: "Member names are unique per command across every facts declaration on it".
        AssertRefused(Declares("facts-b", p => new FactsB(p.Amount)), Declares("facts-a", p => new FactsA(p.Amount)));
    }

    [Fact]
    public void POT5_a_double_member_is_refused()
    {
        // [SCENARIO] Decision 1: "No list, no nested object, no double."
        AssertRefused(Declares("facts-bad", p => new DoubleFacts((double)p.Amount)));
    }

    [Fact]
    public void POT5_a_nested_object_member_is_refused()
    {
        // [SCENARIO] Decision 1
        AssertRefused(Declares("facts-bad", p => new NestedFacts(new FactsPart(p.Amount))));
    }

    [Fact]
    public void POT5_a_member_without_labels_is_refused()
    {
        // [SCENARIO] Decision 1: "an en and et [Label] on every member"
        AssertRefused(Declares("facts-bad", p => new UnlabelledFacts(p.Amount)));
    }

    [Fact]
    public void POT5_a_facts_record_without_a_contract_name_is_refused()
    {
        // [SCENARIO] Decision 1: "TFacts is a sealed record with a [ContractName]"
        AssertRefused(Declares("facts-bad", p => new NamelessFacts(p.Amount)));
    }

    [Fact]
    public void POT5_every_allowed_kind_of_member_is_accepted_and_a_fact_may_share_a_name_with_a_command_member()
    {
        // [SCENARIO] Decision 1 (allowed members) and review B1 (amount is also a member of pay-test.pay).
        var catalog = Build(Declares("facts-ok", p => new AllowedFacts(p.Amount, "EUR", null, 1, null, false, null, new DateOnly(2026, 11, 12), null, null)));

        Assert.NotNull(catalog.CommandType("pay-test.pay"));
    }

    [Fact]
    public void POT5_the_shipped_test_declaration_and_a_second_one_with_other_names_are_accepted()
    {
        // [SCENARIO] Decision 1: "Any module may declare facts on any command".
        var catalog = ModuleCatalog.Build([.. FactsModules(), Declares("facts-a", p => new FactsA(p.Amount))]);

        Assert.NotNull(catalog.CommandType("pay-test.pay"));
    }

    [Fact]
    public void POT5_a_second_declaration_clashing_with_the_g_pay_facts_is_refused()
    {
        // [SCENARIO] Decision 1: a clash with pay-test.facts' total.
        Assert.Throws<ModuleCatalogException>(() => ModuleCatalog.Build([.. FactsModules(), new TotalAgain()]));
    }

    [Fact]
    public async Task POT2_facts_of_two_declarations_on_one_command_are_both_readable_in_one_condition()
    {
        // [SCENARIO] Decision 2: one CEL variable derived.<member> per fact, across every declaration on the command.
        var kernel = new InMemoryKernel(ModuleCatalog.Build([.. FactsModules(), Declares("facts-a", p => new FactsA(p.Amount * 2m))]));
        await kernel.GivenAsync(ReceiptSeries());
        var update = new UpdatePolicy(Id(), [Rule("both", ActorKind.Agent, PayName, AutonomyLevel.ApprovalRequired, "derived.total > 100.0 && derived.netTotal > 150.0")]);
        var saved = await kernel.ExecuteAsync(Ann with { SignedInAt = kernel.UtcNow }, CommandPlan.Of(update), Ct);
        Assert.True(saved.Committed, Canon.Json(saved.Errors));

        var small = await kernel.ExecuteAsync(Bot, CommandPlan.Of(PayA(70m)), Ct);
        var large = await kernel.ExecuteAsync(Bot, CommandPlan.Of(PayA(101m)), Ct);

        Assert.True(small.Committed, Canon.Json(small.Errors));
        Assert.Equal((AutonomyLevel.ApprovalRequired, "both"), (large.Policy?.Level, large.Policy?.Rule));
        var requested = (ApprovalRequested)Assert.Single(kernel.Log, e => e.Event is ApprovalRequested).Event;
        var facts = StoredFactsOf(requested);
        Assert.Equal(["facts-a.facts", PayFactsName], facts.Select(f => f.Facts).Order(StringComparer.Ordinal).ToArray());
        Assert.Equal(202m, Assert.Single(facts, f => f.Facts == "facts-a.facts").Number("netTotal"));
        Assert.Equal(101m, Assert.Single(facts, f => f.Facts == PayFactsName).Number("total"));
    }

    /// <summary>A module declaring a second fact <c>total</c> on <c>pay-test.pay</c>.</summary>
    private sealed class TotalAgain : IModule
    {
        public string Name => "facts-total";

        public void Register(IModuleBuilder builder) => builder.PolicyFacts(new Facts());

        private sealed class Facts : IPolicyFacts<Pay, TotalFacts>
        {
            public TotalFacts Derive(Pay decided, IReadContext reads) => new(decided.Amount);
        }
    }
}

/// <summary>A facts record with a member <c>total</c>, clashing with <see cref="PayTestFacts"/>.</summary>
[ContractName("facts-total.facts")]
[Label("en", "Total again")]
[Label("et", "Jälle kokku")]
public sealed record TotalFacts([Label("en", "Total"), Label("et", "Kokku")] decimal Total);
