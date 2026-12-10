using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Sales;
using static NewDay.Modules.Projects.Tests.DueDateRules.DueDateKit;
using static NewDay.Modules.Projects.Tests.ProjectsTestData;

namespace NewDay.Modules.Projects.Tests.DueDateRules;

/// <summary>
/// docs/specs/reservation-due-date-numbering-rules.md §6 "Due dates: refusals, missing provider, simulation" in memory:
/// RDN60–RDN64, RDN66 and RDN67. RDN65 is on PostgreSQL (<see cref="DueDatePostgresTests"/>).
/// </summary>
public sealed class DueDateRefusalTests
{
    // ==== RDN60 ===============================================================================================================

    [Fact]
    public void RDN60_a_date_before_the_document_date_is_refused_and_no_number_is_drawn()
    {
        // [SCENARIO] RDN60
        var w = World();
        Bind(w, DueDateToys.Before);

        var result = Refuse(w, V1());

        var error = RuleRefusal(result, KernelErrorCodes.RuleResultInvalid, DueDateToys.Before);
        Assert.Equal(CheckText[1], ArgOf(error, "problem"));
        Bind(w, RuleBindings.BuiltIn);
        Assert.Equal("SI-1", SalesPosted(Commit(w, V1())).No);
    }

    // ==== RDN61 ===============================================================================================================

    [Fact]
    public void RDN61_a_date_more_than_999_days_after_the_document_date_is_refused()
    {
        // [SCENARIO] RDN61
        var w = World();
        Bind(w, DueDateToys.TooFar);

        var result = Refuse(w, P21());

        var error = RuleRefusal(result, KernelErrorCodes.RuleResultInvalid, DueDateToys.TooFar);
        Assert.Equal(CheckText[2], ArgOf(error, "problem"));
        Assert.Equal(0L, w.Kernel.LastSequence(Company, "PI"));
    }

    // ==== RDN62 ===============================================================================================================

    [Theory]
    [InlineData(DueDateToys.Throws, KernelErrorCodes.RuleProviderFailed)]
    [InlineData(DueDateToys.Null, KernelErrorCodes.RuleProviderFailed)]
    [InlineData(DueDateToys.DefaultDate, KernelErrorCodes.RuleResultInvalid)]
    public void RDN62_a_throwing_provider_a_null_result_and_default_DateOnly_are_refusals_never_exceptions(string provider, string code)
    {
        // [SCENARIO] RDN62 as amended (0b1849a3), review m2: a throw and a null result (RBE16) are provider-failed;
        // default(DateOnly) fails check 1.
        var w = World();
        Bind(w, provider);

        var result = Refuse(w, V1());

        var error = RuleRefusal(result, code, provider);
        Assert.Single(result.Errors);
        if (code == KernelErrorCodes.RuleResultInvalid)
        {
            Assert.Equal(CheckText[1], ArgOf(error, "problem"));
        }
        else
        {
            Assert.DoesNotContain(DueDateToys.ThrowSecret, Json(result.Errors), StringComparison.Ordinal);
        }
    }

    // ==== RDN63 ===============================================================================================================

    [Fact]
    public void RDN63_with_the_toy_module_uninstalled_V1_is_refused_provider_missing_and_with_a_due_date_it_commits()
    {
        // [SCENARIO] RDN63
        var w = WithoutToys(Rdn50());

        var missing = Refuse(w, V1());
        RuleRefusal(missing, KernelErrorCodes.RuleProviderMissing, DueDateToys.MonthEnd);
        Assert.Equal(0L, w.Kernel.LastSequence(Company, "SI"));

        var posted = SalesPosted(Commit(w, V1(new DateOnly(2026, 11, 20))));
        Assert.Equal(("SI-1", new DateOnly(2026, 11, 20)), (posted.No, posted.DueDate));
    }

    // ==== RDN64 ===============================================================================================================

    [Fact]
    public void RDN64_the_simulation_shows_SI_1_due_30_Nov_with_the_marker_and_the_same_read_set_and_writes_nothing()
    {
        // [SCENARIO] RDN64 (Commit compares the simulation with the execution, read set included, and checks the footprint).
        var w = Rdn50();
        var command = V1();

        var simulated = w.Kernel.Simulate(P, CommandPlan.Of(command));
        var invoice = Assert.Single(simulated.Events.Select(e => e.Event).OfType<SalesInvoicePosted>());
        Assert.Equal(("SI-1", Nov30, (string?)DueDateToys.MonthEnd), (invoice.No, invoice.DueDate, PendingDueDate.DueDateRuleOf(invoice)));
        Assert.Equal("SI-1", Assert.Single(simulated.Numbers).Value);
        Assert.Equal(0L, w.Kernel.LastSequence(Company, "SI"));

        var executed = Commit(w, command);

        Assert.Equal(Json(simulated.Events.Select(e => e.Event)), Json(executed.Events.Select(e => e.Event)));
        Assert.Equal(Reads(simulated).Order(StringComparer.Ordinal), Reads(executed).Order(StringComparer.Ordinal));
    }

    // ==== RDN66 ===============================================================================================================

    /// <summary>Re-simulates the decided command of <paramref name="committed"/> (from the audit of <paramref name="w"/>) on <paramref name="at"/>.</summary>
    private static ExecutionResult Resimulate(DueWorld w, DueWorld at, ExecutionResult committed)
    {
        var decided = Assert.Single(w.Kernel.Audit, a => a.CommandId == committed.Steps[0].Command.CommandId).Command;
        Assert.Null(((PostSalesInvoice)decided).DueDate);
        var again = at.Kernel.Simulate(P, CommandPlan.Of(decided));
        Assert.True(again.Succeeded, Json(again.Errors));
        return again;
    }

    [Theory]
    [InlineData(null)]
    [InlineData(DueDateToys.MonthEnd)]
    [InlineData(DueDateToys.FixedDay)]
    public void RDN66_re_simulating_V1_at_its_read_versions_gives_the_same_due_date_and_marker(string? provider)
    {
        // [SCENARIO] RDN66 for RDN41 (unbound), RDN50 and RDN51. The decided command still has no due date, so the rule is
        // asked again with the same reads; a twin world with the same givens is the state at those read versions.
        DueWorld Build()
        {
            var w = World();
            if (provider is not null)
            {
                Bind(w, provider);
            }

            if (provider == DueDateToys.FixedDay)
            {
                SetDueDay(w, C, 25);
            }

            return w;
        }

        var full = Build();
        var committed = Commit(full, V1());
        var again = Resimulate(full, Build(), committed);

        var first = SalesPosted(committed);
        var second = SalesPosted(again);
        Assert.Equal((first.DueDate, PendingDueDate.DueDateRuleOf(first)), (second.DueDate, PendingDueDate.DueDateRuleOf(second)));
        Assert.Equal(provider, PendingDueDate.DueDateRuleOf(first));
        Assert.Equal(Reads(committed).Order(StringComparer.Ordinal), Reads(again).Order(StringComparer.Ordinal));
    }

    // ==== RDN67 ===============================================================================================================

    [Fact]
    public void RDN67_an_agent_may_not_bind_the_due_date_rule()
    {
        // [SCENARIO] RDN67 (RB30)
        var w = World();

        var result = w.Kernel.Execute(TestContexts.AgentForUser, CommandPlan.Of(new SetRuleBinding(Id(), Slot, DueDateToys.MonthEnd)));

        Assert.False(result.Committed);
        Assert.Contains(result.Errors, e => e.Code == RuleBindingErrorCodes.NeedsPerson);
        Assert.Equal(0L, w.Kernel.Load(RuleBindings.RecordOf(Company, Slot)).Version);
    }

    [Fact]
    public void RDN66_re_simulating_P21_under_RDN50_gives_the_same_due_date_and_marker()
    {
        // [SCENARIO] RDN66 for P21 under RDN50: the decided purchase command has no due date either.
        var full = Rdn50();
        var committed = Commit(full, P21());
        var decided = Assert.Single(full.Kernel.Audit, a => a.CommandId == committed.Steps[0].Command.CommandId).Command;

        var again = Rdn50().Kernel.Simulate(P, CommandPlan.Of(decided));

        Assert.Null(((PostPurchaseInvoice)decided).DueDate);
        Assert.Equal(PurchasePosted(committed).DueDate, PurchasePosted(again).DueDate);
        Assert.Equal(DueDateToys.MonthEnd, PendingDueDate.DueDateRuleOf(PurchasePosted(again)));
    }
}
