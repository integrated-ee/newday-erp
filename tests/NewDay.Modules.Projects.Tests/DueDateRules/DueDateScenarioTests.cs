using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Contracts;
using NewDay.Modules.Finance;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Sales;
using static NewDay.Modules.Projects.Tests.DueDateRules.DueDateKit;
using static NewDay.Modules.Projects.Tests.ProjectsTestData;

namespace NewDay.Modules.Projects.Tests.DueDateRules;

/// <summary>
/// docs/specs/reservation-due-date-numbering-rules.md §4 "Due dates: the default" (RDN40–RDN44) and §5 "a bound provider
/// and refinements" (RDN50–RDN57, RDN59) in memory, on G-DUE and G-TOY-DUE. RDN58 (the web marker) is a web test. Every
/// command is simulated before it is executed; both must agree, read sets included.
/// </summary>
public sealed class DueDateScenarioTests
{
    // ==== RDN40, RDN41 ========================================================================================================

    [Fact]
    public void RDN41_V1_without_a_due_date_is_due_19_Nov_with_terms_14_no_marker_and_reads_the_binding_at_0()
    {
        // [SCENARIO] RDN41
        var w = World(toys: false);

        var result = Commit(w, V1());

        var posted = SalesPosted(result);
        Assert.Equal(("SI-1", Nov19, (int?)14, (string?)null), (posted.No, posted.DueDate, posted.PaymentTermsDays, PendingDueDate.DueDateRuleOf(posted)));
        Assert.Single(Reads(result), r => r == BindingOf(Company) + "@0");
    }

    [Fact]
    public void RDN42_P21_without_a_due_date_is_due_17_Nov_from_the_vendors_invoice_date()
    {
        // [SCENARIO] RDN42
        var w = World(toys: false);

        var result = Commit(w, P21());

        var posted = PurchasePosted(result);
        Assert.Equal(("PI-1", Nov17, (int?)14, (string?)null), (posted.No, posted.DueDate, posted.PaymentTermsDays, PendingDueDate.DueDateRuleOf(posted)));
        Assert.Contains(BindingOf(Company) + "@0", Reads(result));
    }

    [Fact]
    public void RDN43_an_explicit_due_date_is_kept_and_no_binding_is_read()
    {
        // [SCENARIO] RDN43 (P41); bound to toy.before, which would refuse any date it gave, to show the rule is not asked.
        var w = World();
        Bind(w, DueDateToys.Before);

        var sales = Commit(w, V1(Nov30));
        var purchase = Commit(w, P21(Nov30));

        Assert.Equal((Nov30, (int?)null, (string?)null), (SalesPosted(sales).DueDate, SalesPosted(sales).PaymentTermsDays, PendingDueDate.DueDateRuleOf(SalesPosted(sales))));
        Assert.Equal((Nov30, (int?)null, (string?)null), (PurchasePosted(purchase).DueDate, PurchasePosted(purchase).PaymentTermsDays, PendingDueDate.DueDateRuleOf(PurchasePosted(purchase))));
        Assert.False(ReadsBinding(sales, Company), string.Join(", ", Reads(sales)));
        Assert.False(ReadsBinding(purchase, Company), string.Join(", ", Reads(purchase)));
        Assert.Equal(0, w.Spy.AllCalls);
    }

    [Fact]
    public void RDN44_an_invoice_without_lines_is_refused_as_today_without_asking_the_rule()
    {
        // [SCENARIO] RDN44 (V5, P33): bound to toy.throws, so a refusal that asked the rule would be provider-failed.
        var w = World();
        Bind(w, DueDateToys.Throws);

        var sales = Refuse(w, V1() with { Lines = [] });
        var purchase = Refuse(w, P21() with { Lines = [] });

        Assert.DoesNotContain(sales.Errors, e => e.Code.StartsWith("kernel.rule-", StringComparison.Ordinal));
        Assert.DoesNotContain(purchase.Errors, e => e.Code.StartsWith("kernel.rule-", StringComparison.Ordinal));
        Assert.Equal(0, w.Spy.AllCalls);
    }

    [Fact]
    public void RDN40_project_billing_without_a_due_date_reads_the_binding_and_with_one_does_not()
    {
        // [SCENARIO] RDN40 on J32's givens: the read set of the sales.post-invoice step.
        var without = Billing(toys: false);
        var withDate = Billing(toys: false);

        var asked = Commit(without, InvoiceTm(Nov5, Nov5));
        var given = Commit(withDate, InvoiceTm(Nov5, Nov5) with { DueDate = Dec1 });

        Assert.Contains(BindingOf(Company) + "@0", Reads(asked));
        Assert.False(ReadsBinding(given, Company));
        Assert.Equal(Nov19, SalesPosted(asked).DueDate);
        Assert.Equal(Dec1, SalesPosted(given).DueDate);
    }

    // ==== RDN50 ===============================================================================================================

    [Fact]
    public void RDN50_toy_month_end_makes_SI_1_and_PI_1_due_30_Nov_with_the_marker()
    {
        // [SCENARIO] RDN50
        var w = Rdn50();

        var sales = SalesPosted(Commit(w, V1()));
        var purchase = PurchasePosted(Commit(w, P21()));

        Assert.Equal((Nov30, (int?)14, (string?)DueDateToys.MonthEnd), (sales.DueDate, sales.PaymentTermsDays, PendingDueDate.DueDateRuleOf(sales)));
        Assert.Equal((Nov30, (string?)DueDateToys.MonthEnd), (purchase.DueDate, PendingDueDate.DueDateRuleOf(purchase)));
    }

    [Fact]
    public void RDN50_the_provider_is_asked_with_the_spec_request_and_the_built_in_date_as_previous()
    {
        // [SCENARIO] RDN50, the requests of V1 and P21 (Model §2).
        var w = Rdn50();

        Commit(w, V1());
        var sales = Assert.Single(w.Spy.Asks);
        Commit(w, P21());
        var purchase = Assert.Single(w.Spy.Asks);

        Assert.Equal(new DueDateRequest(Company, DueDateSide.Receivable, C, Nov5, Nov5, Eur, 14, "sales.post-invoice"), sales.Request);
        Assert.Equal(Nov19, sales.Previous.DueDate);
        Assert.Equal(new DueDateRequest(Company, DueDateSide.Payable, V, Nov3, Nov5, Eur, 14, "purchase.post-invoice"), purchase.Request);
        Assert.Equal(Nov17, purchase.Previous.DueDate);
    }

    [Fact]
    public async Task RDN50_explain_of_the_receivables_line_shows_the_payment_terms_and_the_due_date_rule()
    {
        // [SCENARIO] RDN50, explain: the payment terms fact stays (14) and the fact document.due-date-rule carries the
        // provider's title.
        var w = Rdn50();
        Commit(w, V1());

        var explanation = await w.Kernel.Explainer().ExplainAsync(P, new ExplainRequest(new DocumentTarget("SI-1")), TestContext.Current.CancellationToken);

        var line = Assert.Single(Assert.Single(explanation!.Entries, e => e.DocumentNo == "SI-1").Lines, l => l.Line.Account == EstonianAccounts.Receivables);
        Assert.Equal("14", Assert.Single(line.Facts, f => f.Code == PostingLineFacts.PaymentTerms).Value);
        var rule = Assert.Single(line.Facts, f => f.Code == PendingDueDate.DueDateRuleFact);
        Assert.Equal("Toy month end", rule.Value);
        Assert.Equal("Due date rule", rule.Label);
    }

    [Fact]
    public async Task RDN50_explain_of_an_unmarked_invoice_shows_no_due_date_rule_fact()
    {
        // [SCENARIO] RDN50 / RDN58 contrast: RDN41's SI-1 shows none.
        var w = World(toys: false);
        Commit(w, V1());

        var explanation = await w.Kernel.Explainer().ExplainAsync(P, new ExplainRequest(new DocumentTarget("SI-1")), TestContext.Current.CancellationToken);

        Assert.DoesNotContain(explanation!.Entries.SelectMany(e => e.Lines).SelectMany(l => l.Facts), f => f.Code == PendingDueDate.DueDateRuleFact);
    }

    // ==== RDN51 ===============================================================================================================

    [Fact]
    public void RDN51_toy_fixed_day_reads_Cs_record_and_falls_back_to_previous_for_V()
    {
        // [SCENARIO] RDN51
        var w = World();
        Bind(w, DueDateToys.FixedDay);
        SetDueDay(w, C, 25);

        var v1 = Commit(w, V1());
        var p21 = Commit(w, P21());

        Assert.Equal(Nov25, SalesPosted(v1).DueDate);
        Assert.Contains(DueDateToys.DueDayOf(Company, C) + "@1", Reads(v1));
        Assert.Equal((Nov17, (string?)DueDateToys.FixedDay), (PurchasePosted(p21).DueDate, PendingDueDate.DueDateRuleOf(PurchasePosted(p21))));
        Assert.Contains(DueDateToys.DueDayOf(Company, V) + "@0", Reads(p21));
    }

    // ==== RDN52 ===============================================================================================================

    [Fact]
    public void RDN52_an_explicit_due_date_wins_over_a_bound_provider()
    {
        // [SCENARIO] RDN52
        var w = Rdn50();

        var posted = SalesPosted(Commit(w, V1(Nov20)));

        Assert.Equal((Nov20, (string?)null), (posted.DueDate, PendingDueDate.DueDateRuleOf(posted)));
        Assert.Equal(0, w.Spy.AllCalls);
    }

    // ==== RDN53–RDN55 =========================================================================================================

    private static DueWorld Rdn53()
    {
        var w = World(law: true);
        Run(w.Kernel, new UpdateCustomer(Id(), CustomerC, PaymentTermsDays: new Optional<int?>(90)));
        w.Spy.Reset();
        return w;
    }

    [Fact]
    public void RDN53_the_statutory_refinement_caps_the_built_in_date_and_leaves_no_marker()
    {
        // [SCENARIO] RDN53: built-in 3 Feb 2027, capped by toy.cap-60 to 4 Jan 2027.
        var w = Rdn53();

        var result = Commit(w, V1());

        var posted = SalesPosted(result);
        Assert.Equal((Jan4, (int?)90, (string?)null), (posted.DueDate, posted.PaymentTermsDays, PendingDueDate.DueDateRuleOf(posted)));
        var cap = Assert.Single(w.Spy.Asks, a => a.Provider == LawToys.Cap60);
        Assert.Equal(Feb3, cap.Previous.DueDate);
    }

    [Fact]
    public void RDN53_the_refinement_leaves_a_payable_as_it_is()
    {
        // [SCENARIO] RDN53's refinement on the payable side: V's 90 days stay 90 days.
        var w = World(law: true);
        Run(w.Kernel, new UpdateVendor(Id(), VendorV, PaymentTermsDays: new Optional<int?>(90)));

        var posted = PurchasePosted(Commit(w, P21()));

        Assert.Equal(Nov3.AddDays(90), posted.DueDate);
    }

    [Fact]
    public void RDN54_the_statutory_refinement_runs_after_the_bound_provider()
    {
        // [SCENARIO] RDN54: toy.month-end gives 28 Feb 2027, then the cap: 4 Jan 2027; the marker names the bound provider.
        var w = Rdn53();
        Bind(w, DueDateToys.MonthEnd);

        var posted = SalesPosted(Commit(w, V1()));

        Assert.Equal((Jan4, (string?)DueDateToys.MonthEnd), (posted.DueDate, PendingDueDate.DueDateRuleOf(posted)));
        Assert.Equal([DueDateToys.MonthEnd, LawToys.Cap60], w.Spy.Asks.Select(a => a.Provider));
        Assert.Equal(Feb28, w.Spy.Asks[1].Previous.DueDate);
    }

    [Fact]
    public void RDN55_an_explicit_due_date_asks_no_rule_so_no_refinement_runs()
    {
        // [SCENARIO] RDN55 (decision 22)
        var w = Rdn53();

        var posted = SalesPosted(Commit(w, V1(Feb3)));

        Assert.Equal(Feb3, posted.DueDate);
        Assert.Equal(0, w.Spy.AllCalls);
    }

    // ==== RDN56 ===============================================================================================================

    [Fact]
    public void RDN56_company_B_is_unbound_and_never_asks_company_As_provider()
    {
        // [SCENARIO] RDN56
        var w = Rdn50(withB: true);

        var result = Commit(w, V1(), InB);

        var posted = SalesPosted(result);
        Assert.Equal((Nov19, (string?)null), (posted.DueDate, PendingDueDate.DueDateRuleOf(posted)));
        Assert.Equal(0, w.Spy.AllCalls);
        Assert.Contains(BindingOf(CompanyB) + "@0", Reads(result));
        Assert.False(ReadsBinding(result, Company));
    }

    // ==== RDN57 ===============================================================================================================

    [Fact]
    public void RDN57_contract_billing_posts_without_a_due_date_so_the_bound_rule_decides()
    {
        // [SCENARIO] RDN57, contract half.
        var w = Billing();
        Bind(w, DueDateToys.MonthEnd);

        var result = Commit(w, new BillContractPeriod(Id(), ContractCode, new DateOnly(2026, 11, 1), Nov5));

        var posted = SalesPosted(result);
        Assert.Equal((Nov30, (string?)DueDateToys.MonthEnd), (posted.DueDate, PendingDueDate.DueDateRuleOf(posted)));
    }

    [Fact]
    public void RDN57_project_billing_with_a_due_date_keeps_it_and_without_one_forwards_null_to_the_rule()
    {
        // [SCENARIO] RDN57, project half (review m6).
        var given = Billing();
        Bind(given, DueDateToys.MonthEnd);
        var asked = Billing();
        Bind(asked, DueDateToys.MonthEnd);

        var withDate = SalesPosted(Commit(given, InvoiceTm(Nov5, Nov5) with { DueDate = Dec1 }));
        var without = SalesPosted(Commit(asked, InvoiceTm(Nov5, Nov5)));

        Assert.Equal((Dec1, (string?)null), (withDate.DueDate, PendingDueDate.DueDateRuleOf(withDate)));
        Assert.Equal((Nov30, (string?)DueDateToys.MonthEnd), (without.DueDate, PendingDueDate.DueDateRuleOf(without)));
    }

    // ==== RDN59 ===============================================================================================================

    public static TheoryData<string> BillingCommands() => new() { "bill-period", "run-billing", "project" };

    private static Command BillingCommand(string kind) => kind switch
    {
        "bill-period" => new BillContractPeriod(Id(), ContractCode, new DateOnly(2026, 11, 1), Nov5),
        "run-billing" => new RunContractBilling(Id(), Nov5, ContractCode),
        _ => InvoiceTm(Nov5, Nov5),
    };

    /// <summary>Nothing of the billing was written: no SI number, no invoice, the period unbilled, the entries open.</summary>
    private static void NothingBilled(DueWorld w)
    {
        Assert.Equal(0L, w.Kernel.LastSequence(Company, "SI"));
        Assert.DoesNotContain(w.Kernel.Log, e => e.Event is SalesInvoicePosted or ContractPeriodInvoiced or ProjectInvoiced);
        Assert.All(new[] { E1, X1, E2, E3 }, e => Assert.Null(Entry(w.Kernel, e).InvoiceNo));
    }

    [Theory]
    [MemberData(nameof(BillingCommands))]
    public void RDN59_a_failing_or_missing_provider_refuses_the_whole_billing_plan_and_built_in_bills_again(string kind)
    {
        // [SCENARIO] RDN59, review m7.
        var w = Billing();
        Bind(w, DueDateToys.Throws);

        var failed = Refuse(w, BillingCommand(kind));
        RuleRefusal(failed, KernelErrorCodes.RuleProviderFailed, DueDateToys.Throws);
        NothingBilled(w);

        var restarted = WithoutToys(w);
        var missing = Refuse(restarted, BillingCommand(kind));
        RuleRefusal(missing, KernelErrorCodes.RuleProviderMissing, DueDateToys.Throws);
        NothingBilled(restarted);

        Run(restarted.Kernel, new SetRuleBinding(Id(), Slot, RuleBindings.BuiltIn));
        var billed = Commit(restarted, BillingCommand(kind));
        var posted = SalesPosted(billed);
        Assert.Equal(("SI-1", Nov19, (string?)null), (posted.No, posted.DueDate, PendingDueDate.DueDateRuleOf(posted)));
    }
}
