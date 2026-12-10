using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using NewDay.Modules.Payments;
using NewDay.Modules.Sales;
using static NewDay.Modules.Ledger.Tests.LedgerTestData;

namespace NewDay.Modules.Ledger.Tests;

/// <summary>
/// Spec docs/specs/slice-4/period-close.md §2 (PC20–PC29, revaluation: hard) and §5 (PC50–PC52, recurring journals:
/// warning): what the ledger module reports through <see cref="PeriodSlots.CloseBlockers"/> and how
/// <c>period.close</c> answers it. Every scenario is simulated and executed (the simulation is the preview).
/// </summary>
public sealed class PeriodCloseTests
{
    private const string Gbp = "GBP";

    private static ClosePeriod CloseNovember() => new(Id(), Nov(1));

    private static PostRevaluation Revalue(DateOnly? date = null) => new(Id(), date ?? Nov30);

    /// <summary>Asserts the close was refused with period.close-blocked first and the given blocker codes after it.</summary>
    internal static TypedError[] AssertBlocked(ScenarioResult result, string rule, string suggestion, params string[] codes)
    {
        result.ThenRefused(PeriodErrorCodes.CloseBlocked, "start");
        var errors = result.Executed.Errors;
        var blocked = errors[0];
        Assert.Equal(PeriodErrorCodes.CloseBlocked, blocked.Code);
        Assert.Equal(("start", rule, suggestion), (blocked.Field, blocked.Rule, blocked.Suggestion?.Command));
        Assert.Equal(codes.Length.ToString(System.Globalization.CultureInfo.InvariantCulture), blocked.Args!["count"]);
        Assert.Equal(string.Join(",", codes), blocked.Args["blockers"]);
        Assert.Equal(codes, errors.Skip(1).Select(e => e.Code));
        Assert.All(errors.Skip(1), e => Assert.Equal("start", e.Field));
        Assert.NotEqual(PeriodStatus.Closed, NovemberStatus(result.Kernel)); // open, or soft-closed as before (PC29)
        return [.. errors.Skip(1)];
    }

    /// <summary>Asserts the close committed and returns its warnings (null when none).</summary>
    internal static IReadOnlyList<TypedError>? AssertClosed(ScenarioResult result, DateOnly start)
    {
        var closed = Assert.Single(EventsOf<PeriodClosed>(result.Executed));
        Assert.Equal(start, closed.Start);
        Assert.True(result.Executed.Committed);
        return closed.Warnings;
    }

    private static PeriodStatus NovemberStatus(InMemoryKernel kernel) =>
        Assert.Single(kernel.State<PeriodCalendar>(Periods.Calendar(Company))!.Periods, p => p.Start == Nov(1)).Status;

    // --- §2 revaluation ------------------------------------------------------------------------------------------------

    [Fact]
    public void PC20_open_usd_items_not_revalued_on_30_Nov_refuse_the_close()
    {
        // [SCENARIO] PC20: SI-1 (+3.72) and PI-1 (−30.00) would be revalued; nothing is.
        var result = WithRevaluationGivens().When(CloseNovember());

        var blocker = Assert.Single(AssertBlocked(result, "revaluation-posted", "revaluation.post", LedgerErrors.RevaluationNotPosted));
        Assert.Equal("revaluation-posted", blocker.Rule);
        Assert.Equal("revaluation.post", blocker.Suggestion?.Command);
        Assert.Equal(Json(new Dictionary<string, string> { ["date"] = "2026-11-30" }), Json(blocker.Args));
        Assert.Null(result.Executed.Errors[0].Args!.GetValueOrDefault("warnings"));
    }

    [Fact]
    public void PC21_after_the_revaluation_the_close_commits_without_warnings()
    {
        // [SCENARIO] PC21
        var warnings = AssertClosed(WithRevaluationGivens().GivenExecuted(Revalue()).When(CloseNovember()), Nov(1));

        Assert.Null(warnings);
    }

    [Fact]
    public void PC22_a_reversed_revaluation_does_not_count()
    {
        // [SCENARIO] PC22
        var result = WithRevaluationGivens().GivenExecuted(Revalue(), new ReverseRevaluation(Id(), "RV-1")).When(CloseNovember());

        var blocker = Assert.Single(AssertBlocked(result, "revaluation-posted", "revaluation.post", LedgerErrors.RevaluationNotPosted));
        Assert.False(blocker.Args!.ContainsKey("no"), "A reversed revaluation must not be named as holding.");
    }

    [Fact]
    public void PC23_an_unchanged_rate_leaves_nothing_to_revalue_and_does_not_block()
    {
        // [SCENARIO] PC23: USD stays 0.92 on 30 Nov.
        AssertClosed(WithUsd().GivenExecuted(SalesInvoice(), PurchaseInvoice(1000.00m)).When(CloseNovember()), Nov(1));
    }

    [Fact]
    public void PC23_a_difference_that_rounds_to_zero_does_not_block()
    {
        // [SCENARIO] PC23: 1.00 USD booked 0.92; at 0.921 it is 0.921, rounded 0.92: no difference. A wrong
        // implementation comparing rates instead of rounded amounts would block.
        AssertClosed(WithUsd(UsdRate(Nov30, 0.921m)).GivenExecuted(PurchaseInvoice(1.00m)).When(CloseNovember()), Nov(1));
    }

    [Fact]
    public void PC24_base_currency_invoices_are_not_revalued()
    {
        // [SCENARIO] PC24
        AssertClosed(WithUsd(UsdRate(Nov30, 0.95m)).GivenExecuted(SalesInvoice(currency: Eur)).When(CloseNovember()), Nov(1));
    }

    [Fact]
    public void PC24_an_unapplied_usd_payment_is_a_prepayment_and_not_revalued()
    {
        // [SCENARIO] PC24 / month-end G35: 50.00 USD at 0.92 = 46.00 would be 47.50 at 0.95, but payments are kept
        // at their transaction rate.
        AssertClosed(WithUsd(UsdRate(Nov30, 0.95m)).GivenExecuted(Receive(50.00m, Nov(10))).When(CloseNovember()), Nov(1));
    }

    [Fact]
    public void PC25_an_invoice_paid_in_full_before_the_period_end_is_not_open()
    {
        // [SCENARIO] PC25
        AssertClosed(
            WithUsd(UsdRate(Nov30, 0.95m)).GivenExecuted(SalesInvoice(), Receive(124.00m, Nov(20), applyTo: "SI-1")).When(CloseNovember()),
            Nov(1));
    }

    [Fact]
    public void PC26_items_posted_in_November_do_not_block_October()
    {
        // [SCENARIO] PC26
        AssertClosed(WithRevaluationGivens().When(new ClosePeriod(Id(), Oct(1))), Oct(1));
    }

    [Fact]
    public void PC27_an_item_posted_after_the_revaluation_blocks_again_naming_the_revaluation_to_reverse()
    {
        // [SCENARIO] PC27: RV-1 lists SI-1 and PI-1; SI-2 (50.00 USD net, 62.00 with VAT) is posted on 29 Nov at 0.92
        // after it, so it has a difference at 0.95 that RV-1 does not cover (one posted 30 Nov at 0.95 would have none).
        var afterRv1 = WithRevaluationGivens().GivenExecuted(Revalue(), SalesInvoice(net: 50.00m, postingDate: Nov(29)));

        var result = afterRv1.When(CloseNovember());

        var blocker = Assert.Single(AssertBlocked(result, "revaluation-posted", "revaluation.reverse", LedgerErrors.RevaluationNotPosted));
        Assert.Equal(Json(new Dictionary<string, string> { ["date"] = "2026-11-30", ["no"] = "RV-1" }), Json(blocker.Args));
        Assert.Equal("revaluation.reverse", blocker.Suggestion?.Command);

        AssertClosed(afterRv1.GivenExecuted(new ReverseRevaluation(Id(), "RV-1"), Revalue()).When(CloseNovember()), Nov(1));
    }

    [Fact]
    public void PC28_an_item_without_a_usable_rate_blocks_even_when_its_rate_would_not_differ()
    {
        // [SCENARIO] PC28: no USD difference at all (0.92 throughout), only the GBP rate is missing.
        var result = WithUsd()
            .GivenExecuted(new CreateCurrency(Id(), Gbp, "Pound sterling", 2), new ImportExchangeRates(Id(), "ECB", Nov(5), Eur, [new ImportedRate(Gbp, 0.87m)]))
            .GivenExecuted(SalesInvoice(currency: Gbp))
            .When(CloseNovember());

        // Decision 14: its own code, rule and next command (set the rate), not "post" or "reverse" a revaluation.
        var blocker = Assert.Single(AssertBlocked(result, "rate-usable", "currency.set-exchange-rate", LedgerErrors.RateMissing));
        Assert.Equal(("rate-usable", "currency.set-exchange-rate"), (blocker.Rule, blocker.Suggestion?.Command));
        Assert.Equal(Json(new Dictionary<string, string> { ["currency"] = Gbp, ["date"] = "2026-11-30" }), Json(blocker.Args));
    }

    [Fact]
    public void PC28_a_missing_rate_and_a_usd_difference_are_two_blockers()
    {
        // [SCENARIO] PC28 / decision 14: currencies with a usable rate are still checked; sorted by code.
        var result = WithUsd(UsdRate(Nov30, 0.95m))
            .GivenExecuted(new CreateCurrency(Id(), Gbp, "Pound sterling", 2), new ImportExchangeRates(Id(), "ECB", Nov(5), Eur, [new ImportedRate(Gbp, 0.87m)]))
            .GivenExecuted(SalesInvoice(), SalesInvoice(currency: Gbp))
            .When(CloseNovember());

        AssertBlocked(result, "revaluation-posted", "revaluation.post", LedgerErrors.RevaluationNotPosted, LedgerErrors.RateMissing);
    }

    // --- PC60–PC63: a holding revaluation must equal posting it again (decision 13) ---------------------------------------

    private static void AssertStale(ScenarioResult result)
    {
        var blocker = Assert.Single(AssertBlocked(result, "revaluation-posted", "revaluation.reverse", LedgerErrors.RevaluationNotPosted));
        Assert.Equal(Json(new Dictionary<string, string> { ["date"] = "2026-11-30", ["no"] = "RV-1" }), Json(blocker.Args));
        Assert.Equal("revaluation.reverse", blocker.Suggestion?.Command);
    }

    [Fact]
    public void PC60_a_partial_payment_dated_in_November_applied_after_the_revaluation_makes_it_stale()
    {
        // [SCENARIO] PC60: RV-1 revalued SI-1 at 124.00 open; 62.00 is settled on 20 Nov, recorded after RV-1.
        var stale = WithRevaluationGivens().GivenExecuted(Revalue(), Receive(62.00m, Nov(20), applyTo: "SI-1"));

        AssertStale(stale.When(CloseNovember()));
        AssertClosed(stale.GivenExecuted(new ReverseRevaluation(Id(), "RV-1"), Revalue()).When(CloseNovember()), Nov(1));
    }

    [Fact]
    public void PC60_a_full_payment_after_the_revaluation_leaves_a_listed_item_that_is_no_longer_open()
    {
        // [SCENARIO] PC60: SI-1 paid in full on 25 Nov; RV-1 still lists it.
        AssertStale(WithRevaluationGivens().GivenExecuted(Revalue(), Receive(124.00m, Nov(25), applyTo: "SI-1")).When(CloseNovember()));
    }

    [Fact]
    public void PC60_a_payment_dated_after_the_period_end_does_not_make_it_stale()
    {
        // [SCENARIO] PC60: a settlement dated 3 Dec does not change what was open on 30 Nov (month-end G33).
        AssertClosed(WithRevaluationGivens().GivenExecuted(Revalue(), Receive(124.00m, Dec(3), applyTo: "SI-1")).When(CloseNovember()), Nov(1));
    }

    [Fact]
    public void PC61_a_credit_memo_dated_in_November_after_the_revaluation_makes_it_stale()
    {
        // [SCENARIO] PC61: the credit memo applies itself to SI-1, so SI-1 is no longer open on 30 Nov.
        AssertStale(WithRevaluationGivens().GivenExecuted(Revalue(), new PostSalesCreditMemo(Id(), "SI-1", Nov(28))).When(CloseNovember()));
    }

    [Fact]
    public void PC62_an_unapplication_dated_in_November_after_the_revaluation_makes_it_stale()
    {
        // [SCENARIO] PC62: SI-1 was settled on 20 Nov before RV-1 (so RV-1 lists PI-1 only); the settlement is undone on
        // 29 Nov after RV-1, so SI-1 is open on 30 Nov with +3.72 that RV-1 does not list.
        var settlement = Id();
        var result = WithRevaluationGivens()
            .GivenExecuted(Receive(124.00m, Nov(20)), new ApplyPayment(settlement, "PR-1", Nov(20), [new PaymentApplication("SI-1", null)]))
            .GivenExecuted(Revalue(), new UnapplySettlement(Id(), settlement, Nov(29)))
            .When(CloseNovember());

        AssertStale(result);
    }

    [Fact]
    public void PC63_a_corrected_period_end_rate_after_the_revaluation_makes_it_stale()
    {
        // [SCENARIO] PC63: RV-1 was computed at 0.95; the 30 Nov rate is corrected to 0.96. Back to 0.95 it holds again.
        var corrected = WithRevaluationGivens().GivenExecuted(Revalue(), UsdRate(Nov30, 0.96m));

        AssertStale(corrected.When(CloseNovember()));
        AssertClosed(corrected.GivenExecuted(UsdRate(Nov30, 0.95m)).When(CloseNovember()), Nov(1));
    }

    [Fact]
    public void PC29_soft_close_then_revaluation_then_close_is_the_month_end_workflow()
    {
        // [SCENARIO] PC29: the revaluation posts into the soft-closed month, then the close commits.
        var softClosed = WithRevaluationGivens().GivenExecuted(new SoftClosePeriod(Id(), Nov(1), ["revaluation.post"]));

        AssertBlocked(softClosed.When(CloseNovember()), "revaluation-posted", "revaluation.post", LedgerErrors.RevaluationNotPosted);
        Assert.Equal(PeriodStatus.Closed, NovemberStatusAfter(softClosed.GivenExecuted(Revalue()).When(CloseNovember())));
    }

    private static PeriodStatus NovemberStatusAfter(ScenarioResult result)
    {
        AssertClosed(result, Nov(1));
        return NovemberStatus(result.Kernel);
    }

    // --- §5 recurring journals (warning) ---------------------------------------------------------------------------------

    [Fact]
    public void PC50_a_template_posted_in_October_but_not_in_November_is_a_warning()
    {
        // [SCENARIO] PC50
        var warnings = AssertClosed(WithPack().GivenExecuted(RentTemplate(), PostRent(Oct(1))).When(CloseNovember()), Nov(1));

        var warning = Assert.Single(warnings!);
        Assert.Equal((LedgerErrors.RecurringNotPosted, "start"), (warning.Code, warning.Field));
        Assert.Equal("journal.post-recurring", warning.Suggestion?.Command);
        Assert.Equal(Json(new Dictionary<string, string> { ["code"] = "RENT", ["date"] = "2026-10-01" }), Json(warning.Args));
    }

    [Fact]
    public void PC50_the_date_is_the_latest_posting_in_the_previous_period_and_templates_are_sorted_by_code()
    {
        // [SCENARIO] PC50: RENT posted 1 and 15 Oct; PARKING posted 3 Oct. Warnings PARKING then RENT (subject order).
        var parking = new CreateRecurringJournal(Id(), "PARKING", "Parking", [L(Expenses, 40.00m), L(Bank, -40.00m)], false);
        var warnings = AssertClosed(
            WithPack().GivenExecuted(RentTemplate(), parking, PostRent(Oct(1)), PostRent(Oct(15)), PostRent(Oct(3), code: "PARKING")).When(CloseNovember()),
            Nov(1))!;

        Assert.Equal(["PARKING", "RENT"], warnings.Select(w => w.Args!["code"]));
        Assert.Equal(["2026-10-03", "2026-10-15"], warnings.Select(w => w.Args!["date"]));
    }

    [Fact]
    public void PC51_posting_the_template_in_November_clears_the_warning()
    {
        // [SCENARIO] PC51
        Assert.Null(AssertClosed(WithPack().GivenExecuted(RentTemplate(), PostRent(Oct(1)), PostRent(Nov(1))).When(CloseNovember()), Nov(1)));
    }

    [Fact]
    public void PC52_a_reversed_posting_a_never_posted_template_or_a_manual_journal_give_no_warning()
    {
        // [SCENARIO] PC52
        Assert.Null(AssertClosed(
            WithPack().GivenExecuted(RentTemplate(), PostRent(Oct(1)), new ReverseJournal(Id(), "GJ-1", Oct(1))).When(CloseNovember()),
            Nov(1)));
        Assert.Null(AssertClosed(WithPack().GivenExecuted(RentTemplate()).When(CloseNovember()), Nov(1)));
        Assert.Null(AssertClosed(WithPack().GivenExecuted(RentTemplate(), RentAccrual(postingDate: Oct(1))).When(CloseNovember()), Nov(1)));
    }

    [Fact]
    public void PC56_an_October_posting_reversed_by_hand_in_November_still_counts_as_posted_in_October()
    {
        // [SCENARIO] PC56 / decision 15: GJ-1 held at the end of October; the reversal on 5 Nov is a later correction.
        var warnings = AssertClosed(
            WithPack().GivenExecuted(RentTemplate(), PostRent(Oct(1)), new ReverseJournal(Id(), "GJ-1", Nov(5))).When(CloseNovember()),
            Nov(1));

        var warning = Assert.Single(warnings!);
        Assert.Equal(LedgerErrors.RecurringNotPosted, warning.Code);
        Assert.Equal(Json(new Dictionary<string, string> { ["code"] = "RENT", ["date"] = "2026-10-01" }), Json(warning.Args));
    }

    [Fact]
    public void PC52_a_template_posted_two_periods_ago_gives_no_warning()
    {
        // [SCENARIO] PC52: only the period just before counts (RENT posted 1 Sep, closing November).
        Assert.Null(AssertClosed(WithPack().GivenExecuted(RentTemplate(), PostRent(new DateOnly(2026, 9, 1))).When(CloseNovember()), Nov(1)));
    }

    [Fact]
    public void PC50_warnings_do_not_hide_a_hard_blocker_and_are_named_in_the_refusal()
    {
        // [SCENARIO] PC3 / PC50: a refused close names the warnings' codes in args.
        var result = WithRevaluationGivens().GivenExecuted(RentTemplate(), PostRent(Oct(1))).When(CloseNovember());

        AssertBlocked(result, "revaluation-posted", "revaluation.post", LedgerErrors.RevaluationNotPosted);
        Assert.Equal(LedgerErrors.RecurringNotPosted, result.Executed.Errors[0].Args!["warnings"]);
    }
}
