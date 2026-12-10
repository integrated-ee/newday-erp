using NewDay.Kernel;
using static NewDay.Modules.Orders.Tests.NumberingRules.NumberingKit;
using static NewDay.Modules.Orders.Tests.OrdersTestData;

namespace NewDay.Modules.Orders.Tests.NumberingRules;

/// <summary>
/// docs/specs/reservation-due-date-numbering-rules.md §8 refusals in memory: RDN86 (as amended by 0b1849a3: a null result is
/// <c>kernel.rule-provider-failed</c>), RDN87, RDN88, and the re-simulation half of RDN212 for RDN81 and RDN84. Every
/// refusal is simulated too, writes nothing and draws nothing (<see cref="NumberingKit.Refuse"/>).
/// </summary>
public sealed class NumberingRefusalTests
{
    // ==== RDN86 ===============================================================================================================

    [Theory]
    [InlineData(NumberingToys.OtherKind)]
    [InlineData(NumberingToys.BadSuffix)]
    [InlineData(NumberingToys.Empty)]
    public void RDN86_an_answer_outside_the_family_is_refused_with_the_checks_text_and_draws_nothing(string provider)
    {
        // [SCENARIO] RDN86 (review m2: the empty series too, never an exception).
        var w = World();
        Bind(w, provider);

        var result = Refuse(w, V1Invoice());

        var error = RuleRefusal(result, KernelErrorCodes.RuleResultInvalid, provider);
        Assert.StartsWith(PendingNumbering.FamilyCheck, ArgOf(error, "problem"), StringComparison.Ordinal);
        Assert.Single(result.Errors);
        Assert.Equal((0L, 0L), (w.Kernel.LastSequence(Company, "SI"), w.Kernel.LastSequence(Company, "PM")));
    }

    [Fact]
    public void RDN86_a_null_result_is_provider_failed()
    {
        // [SCENARIO] RDN86 as amended (0b1849a3, rule-bindings RBE16).
        var w = World();
        Bind(w, NumberingToys.Null);

        var result = Refuse(w, V1Invoice());

        RuleRefusal(result, KernelErrorCodes.RuleProviderFailed, NumberingToys.Null);
        Assert.Single(result.Errors);
    }

    // ==== RDN87 ===============================================================================================================

    [Fact]
    public void RDN87_a_provider_that_throws_is_provider_failed_hides_its_text_and_draws_nothing()
    {
        // [SCENARIO] RDN87
        var w = World();
        Bind(w, NumberingToys.Throws);

        var result = Refuse(w, V1Invoice());

        RuleRefusal(result, KernelErrorCodes.RuleProviderFailed, NumberingToys.Throws);
        Assert.DoesNotContain(NumberingToys.ThrowSecret, Json(result.Errors), StringComparison.Ordinal);
        Assert.Equal(0L, w.Kernel.LastSequence(Company, "SI"));
    }

    // ==== RDN88 ===============================================================================================================

    [Fact]
    public void RDN88_with_the_toy_module_uninstalled_V1_is_refused_provider_missing_until_P_binds_built_in()
    {
        // [SCENARIO] RDN88
        var w = WithoutToys(Rdn81());

        var missing = Refuse(w, V1Invoice());
        RuleRefusal(missing, KernelErrorCodes.RuleProviderMissing, NumberingToys.Yearly);

        Bind(w, RuleBindings.BuiltIn);
        var result = Commit(w, V1Invoice());

        Assert.Equal(("SI", "SI-1"), (Drawn(result).Series, Drawn(result).Value));
        Assert.Equal(0L, w.Kernel.LastSequence(Company, "SI.2026"));
    }

    [Fact]
    public void RDN88_a_missing_provider_refuses_every_numbered_command_not_only_invoices()
    {
        // Decision 16: one slot for every site.
        var w = WithoutToys(Rdn81());

        RuleRefusal(Refuse(w, OrderAt(Main)), KernelErrorCodes.RuleProviderMissing, NumberingToys.Yearly);
        RuleRefusal(Refuse(w, NewCustomerC3()), KernelErrorCodes.RuleProviderMissing, NumberingToys.Yearly);
    }

    // ==== RDN212 (re-simulation) ==============================================================================================

    [Fact]
    public void RDN212_re_simulating_RDN81s_invoice_and_RDN84s_orders_at_their_read_versions_gives_the_same_numbers()
    {
        // [INVARIANT] RDN212, second half, on the scenarios: a twin world with the same givens is the state at the read
        // versions; the decided command (from the audit) draws the same series and sequence there.
        var w = Rdn81();
        var invoice = Commit(w, V1Invoice());
        var decided = Assert.Single(w.Kernel.Audit, a => a.CommandId == invoice.Steps[0].Command.CommandId).Command;
        var again = Rdn81().Kernel.Simulate(Person, CommandPlan.Of(decided));
        Assert.Equal(Outcome(invoice), Outcome(again));

        var shop = Rdn84();
        var order = Commit(shop, OrderAt(Shop));
        var decidedOrder = Assert.Single(shop.Kernel.Audit, a => a.CommandId == order.Steps[0].Command.CommandId).Command;
        var orderAgain = Rdn84().Kernel.Simulate(Person, CommandPlan.Of(decidedOrder));
        Assert.Equal(Outcome(order), Outcome(orderAgain));
    }
}
