using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using NewDay.Modules.Payments;
using static NewDay.Modules.Ledger.Tests.LedgerTestData;

namespace NewDay.Modules.Ledger.Tests;

/// <summary>
/// Spec month-end §4, G30–G43: period-end revaluation of open foreign-currency invoices and credit memos at the
/// stored rate of the date, one line per item on its control account, unrealised gains and losses, reversed on the
/// first day of the next period; open items stay as booked. Givens: SI-1 124.00 USD and PI-1 1000.00 USD posted
/// 5 Nov at 0.92; USD 0.95 from 30 Nov.
/// </summary>
public sealed class RevaluationTests
{
    private static PostRevaluation Revalue(DateOnly? date = null) => new(Id(), date ?? Nov30);

    private static OpenItemState Item(InMemoryKernel kernel, string documentNo) =>
        kernel.State<OpenItemState>(PaymentStreams.OpenItem(Company, documentNo)) ?? throw new InvalidOperationException($"No open item {documentNo}.");

    private static RevaluedItem Pi1At095 => new("PI-1", V, Payables, Usd, -1000.00m, -920.00m, 0.95m, -950.00m, -30.00m);

    private static RevaluedItem Si1At095 => new("SI-1", C, Receivables, Usd, 124.00m, 114.08m, 0.95m, 117.80m, 3.72m);

    [Fact]
    public void G30_revaluing_30_Nov_posts_one_line_per_item_the_unrealised_gain_and_loss_and_reverses_on_1_Dec()
    {
        // [SCENARIO] G30: PI-1 1000 USD = 950.00 at 0.95 for 920.00 booked: 30.00 more owed, a loss. SI-1 124 USD =
        // 117.80 for 114.08 booked: a gain of 3.72. Items by currency, then document number: PI-1 before SI-1.
        var result = WithRevaluationGivens()
            .When(Revalue())
            .ThenEventsIn(
                LedgerStreams.Revaluation(Company, "RV-1"),
                new RevaluationPosted("RV-1", Nov30, Dec1, [Pi1At095, Si1At095], 3.72m, 30.00m))
            .ThenLines(
                (Payables, -30.00m), (Receivables, 3.72m), (UnrealizedGains, -3.72m), (UnrealizedLosses, 30.00m),
                (Payables, 30.00m), (Receivables, -3.72m), (UnrealizedGains, 3.72m), (UnrealizedLosses, -30.00m))
            .ThenNumbers("RV-1")
            .ThenLedgerBalances();

        var entries = result.Executed.JournalEntries;
        Assert.Equal(2, entries.Count);
        Assert.Equal((Nov30, "RV-1"), (entries[0].PostingDate, entries[0].DocumentNo));
        Assert.Equal((Dec1, "RV-1"), (entries[1].PostingDate, entries[1].DocumentNo));

        var lines = entries[0].Lines;
        Assert.Equal((V, "PI-1", new Money(0.00m, UsdCurrency)), (lines[0].Party, lines[0].Description, lines[0].SourceAmount));
        Assert.Equal((C, "SI-1", new Money(0.00m, UsdCurrency)), (lines[1].Party, lines[1].Description, lines[1].SourceAmount));
        Assert.Null(lines[2].Party);
        Assert.Null(lines[3].Party);
        Assert.Equal(C, entries[1].Lines[1].Party);
    }

    [Fact]
    public void G30_on_30_Nov_the_parties_balances_are_at_the_closing_rate_and_on_1_Dec_back_as_booked()
    {
        var result = WithRevaluationGivens().When(Revalue());

        Assert.Equal(117.80m, PartyBalanceOn(result.Kernel, Receivables, C, Nov30));
        Assert.Equal(-950.00m, PartyBalanceOn(result.Kernel, Payables, V, Nov30));
        Assert.Equal(114.08m, PartyBalanceOn(result.Kernel, Receivables, C, Dec1));
        Assert.Equal(-920.00m, PartyBalanceOn(result.Kernel, Payables, V, Dec1));
        Assert.Equal((-3.72m, 30.00m), (BalanceOn(result.Kernel, UnrealizedGains, Nov30), BalanceOn(result.Kernel, UnrealizedLosses, Nov30)));
        Assert.Equal((0m, 0m), (BalanceOn(result.Kernel, UnrealizedGains, Dec1), BalanceOn(result.Kernel, UnrealizedLosses, Dec1)));
    }

    [Fact]
    public void G30_the_revaluation_is_kept_under_its_number() =>
        WithRevaluationGivens()
            .When(Revalue())
            .ThenState(LedgerStreams.Revaluation(Company, "RV-1"), new RevaluationState(new RevaluationPosted("RV-1", Nov30, Dec1, [Pi1At095, Si1At095], 3.72m, 30.00m), false));

    [Fact]
    public void G31_open_items_stay_as_booked_and_a_later_settlement_realises_the_full_difference()
    {
        // [SCENARIO] G31: 124.00 USD received 10 Dec at 0.96 = 119.04 for 114.08 booked: 4.96 realised on 3510,
        // nothing left on 3520 after the 1 Dec reversal.
        var kernel = NewKernel(NewCustomer(), NewVendor(), CreateUsd(), UsdRate(Nov(1), 0.92m), UsdRate(Nov30, 0.95m), SalesInvoice(), PurchaseInvoice(1000.00m));
        _ = Run(kernel, Revalue());

        var si1 = Item(kernel, "SI-1");
        Assert.Equal((124.00m, 114.08m), (si1.Remaining, si1.RemainingAccounting));
        Assert.Equal((-1000.00m, -920.00m), (Item(kernel, "PI-1").Remaining, Item(kernel, "PI-1").RemainingAccounting));

        _ = Run(kernel, UsdRate(Dec(10), 0.96m));
        _ = Run(kernel, Receive(124.00m, Dec(10), "SI-1"));

        Assert.Equal((0m, 0m), (Item(kernel, "SI-1").Remaining, Item(kernel, "SI-1").RemainingAccounting));
        Assert.Equal(-4.96m, Balance(kernel, RealizedGains));
        Assert.Equal(0m, Balance(kernel, UnrealizedGains));
        Assert.Equal(0m, PartyBalanceOn(kernel, Receivables, C, Dec(10)));
        LedgerAssert.Balanced(kernel);
    }

    [Fact]
    public void G32_a_half_paid_invoice_is_revalued_on_what_is_open()
    {
        // [SCENARIO] G32: 62.00 of 124.00 USD paid 20 Nov releases 57.04 of 114.08; the open 62.00 USD is 58.90 at 0.95.
        var result = WithUsd(UsdRate(Nov(20), 0.95m))
            .GivenExecuted(SalesInvoice(), Receive(62.00m, Nov(20), "SI-1"))
            .When(Revalue())
            .ThenLines((Receivables, 1.86m), (UnrealizedGains, -1.86m), (Receivables, -1.86m), (UnrealizedGains, 1.86m));

        var posted = Assert.Single(EventsOf<RevaluationPosted>(result.Executed));
        Assert.Equal(Json(new[] { new RevaluedItem("SI-1", C, Receivables, Usd, 62.00m, 57.04m, 0.95m, 58.90m, 1.86m) }), Json(posted.Items));
        Assert.Equal((1.86m, 0m), (posted.Gains, posted.Losses));
    }

    [Fact]
    public void G33_an_item_paid_after_the_date_is_still_revalued_and_one_posted_after_it_is_not()
    {
        // [SCENARIO] G33: the revaluation for 30 Nov is run after a 3 Dec payment and a 2 Dec invoice were entered.
        var result = WithUsd(UsdRate(Nov30, 0.95m))
            .GivenExecuted(SalesInvoice(), Receive(124.00m, Dec(3), "SI-1"), PurchaseInvoice(10.00m, postingDate: Dec(2)))
            .When(Revalue());

        var posted = Assert.Single(EventsOf<RevaluationPosted>(result.Executed));
        Assert.Equal(Json(new[] { Si1At095 }), Json(posted.Items));
    }

    [Fact]
    public void G34_an_item_settled_on_the_date_is_not_revalued_even_if_unapplied_later()
    {
        // [SCENARIO] G34: SI-1 was settled on 20 Nov; the settlement was undone on 2 Dec, after the revaluation date.
        var payment = Receive(124.00m, Nov(20), "SI-1");
        var result = WithUsd(UsdRate(Nov(20), 0.95m))
            .GivenExecuted(SalesInvoice(), PurchaseInvoice(1000.00m), payment, new UnapplySettlement(Id(), payment.CommandId, Dec(2)))
            .When(Revalue());

        var posted = Assert.Single(EventsOf<RevaluationPosted>(result.Executed));
        Assert.Equal(Json(new[] { Pi1At095 }), Json(posted.Items));
    }

    [Fact]
    public void G34_an_item_unapplied_on_or_before_the_date_is_open_again_and_revalued()
    {
        var payment = Receive(124.00m, Nov(20), "SI-1");
        var result = WithUsd(UsdRate(Nov(20), 0.95m))
            .GivenExecuted(SalesInvoice(), payment, new UnapplySettlement(Id(), payment.CommandId, Nov(25)))
            .When(Revalue());

        var posted = Assert.Single(EventsOf<RevaluationPosted>(result.Executed));
        Assert.Equal(Json(new[] { Si1At095 }), Json(posted.Items));
    }

    [Fact]
    public void G35_base_currency_items_and_unapplied_payments_are_not_revalued()
    {
        // [SCENARIO] G35: SI-1 in EUR; PR-1 is 50.00 USD received and not applied (a prepayment, kept at its rate).
        var result = WithUsd(UsdRate(Nov30, 0.95m))
            .GivenExecuted(SalesInvoice(currency: null), Receive(50.00m, Nov(10)), PurchaseInvoice(1000.00m))
            .When(Revalue())
            .ThenLines((Payables, -30.00m), (UnrealizedLosses, 30.00m), (Payables, 30.00m), (UnrealizedLosses, -30.00m));

        var posted = Assert.Single(EventsOf<RevaluationPosted>(result.Executed));
        Assert.Equal(Json(new[] { Pi1At095 }), Json(posted.Items));
        Assert.Equal((0m, 30.00m), (posted.Gains, posted.Losses));
    }

    [Fact]
    public void G35_an_open_foreign_currency_credit_memo_is_revalued_like_an_invoice()
    {
        // SC-1 credits SI-1 and applies itself to it when posted (settlement id = its command id); unapplied on 12 Nov,
        // both are open again. SC-1 (−124.00 USD, −114.08) loses 3.72 at 0.95 while SI-1 gains 3.72. SI-2 (248.00 USD,
        // 184.00 + 44.16 = 228.16 booked) gains 7.44. Order: SC-1, SI-1, SI-2.
        var memo = new Sales.PostSalesCreditMemo(Id(), "SI-1", Nov(10));
        var result = WithUsd(UsdRate(Nov30, 0.95m))
            .GivenExecuted(SalesInvoice(), SalesInvoice(net: 200.00m), memo, new UnapplySettlement(Id(), memo.CommandId, Nov(12)))
            .When(Revalue())
            .ThenLines(
                (Receivables, -3.72m), (Receivables, 3.72m), (Receivables, 7.44m), (UnrealizedGains, -11.16m), (UnrealizedLosses, 3.72m),
                (Receivables, 3.72m), (Receivables, -3.72m), (Receivables, -7.44m), (UnrealizedGains, 11.16m), (UnrealizedLosses, -3.72m));

        var posted = Assert.Single(EventsOf<RevaluationPosted>(result.Executed));
        Assert.Equal(
            Json(new[]
            {
                new RevaluedItem("SC-1", C, Receivables, Usd, -124.00m, -114.08m, 0.95m, -117.80m, -3.72m),
                Si1At095,
                new RevaluedItem("SI-2", C, Receivables, Usd, 248.00m, 228.16m, 0.95m, 235.60m, 7.44m),
            }),
            Json(posted.Items));
        Assert.Equal((11.16m, 3.72m), (posted.Gains, posted.Losses));
    }

    [Fact]
    public void G36_with_no_difference_anywhere_the_revaluation_is_refused_and_draws_no_number()
    {
        // [SCENARIO] G36: the rate on 30 Nov is still 0.92.
        var result = WithUsd()
            .GivenExecuted(SalesInvoice(), PurchaseInvoice(1000.00m))
            .When(Revalue())
            .ThenRefused(LedgerErrors.NothingToRevalue, "postingDate");

        Assert.Equal(0, result.Kernel.LastSequence(Company, LedgerNumberSeries.Revaluation));
    }

    [Fact]
    public void G37_each_item_is_rounded_half_away_from_zero_on_its_own()
    {
        // [SCENARIO] G37: 1.00 USD × 0.925 = 0.925 rounds to 0.93 (banker's rounding would give 0.92 and no
        // difference); per item −0.01, so 0.02 in total, not round(2.00 × 0.925) − 1.84 = 0.01.
        var result = WithUsd(UsdRate(Nov30, 0.925m))
            .GivenExecuted(PurchaseInvoice(1.00m, vendorInvoiceNo: "V-1"), PurchaseInvoice(1.00m, vendorInvoiceNo: "V-2"))
            .When(Revalue())
            .ThenLines((Payables, -0.01m), (Payables, -0.01m), (UnrealizedLosses, 0.02m), (Payables, 0.01m), (Payables, 0.01m), (UnrealizedLosses, -0.02m));

        var posted = Assert.Single(EventsOf<RevaluationPosted>(result.Executed));
        Assert.Equal(
            Json(new[]
            {
                new RevaluedItem("PI-1", V, Payables, Usd, -1.00m, -0.92m, 0.925m, -0.93m, -0.01m),
                new RevaluedItem("PI-2", V, Payables, Usd, -1.00m, -0.92m, 0.925m, -0.93m, -0.01m),
            }),
            Json(posted.Items));
        Assert.Equal((0m, 0.02m), (posted.Gains, posted.Losses));
    }

    [Fact]
    public void G38_without_an_unrealised_losses_account_the_revaluation_is_refused_with_the_fix()
    {
        // [SCENARIO] G38: a difference is never dropped or posted elsewhere.
        var result = WithRevaluationGivens()
            .GivenExecuted(new SetLedgerSetup(Id(), UnrealizedLossesAccount: ""))
            .When(Revalue())
            .ThenRefused(FinanceErrors.SetupMissingAccount);

        Assert.Equal("ledger-setup.set", Error(result, FinanceErrors.SetupMissingAccount).Suggestion?.Command);
        Assert.Equal(0, result.Kernel.LastSequence(Company, LedgerNumberSeries.Revaluation));
    }

    [Fact]
    public void G38_gains_alone_need_no_losses_account() =>
        WithUsd(UsdRate(Nov30, 0.95m))
            .GivenExecuted(SalesInvoice(), new SetLedgerSetup(Id(), UnrealizedLossesAccount: ""))
            .When(Revalue())
            .ThenLines((Receivables, 3.72m), (UnrealizedGains, -3.72m), (Receivables, -3.72m), (UnrealizedGains, 3.72m));

    [Fact]
    public void G38_the_ledger_setup_names_the_accounts_the_revaluation_uses() =>
        WithRevaluationGivens()
            .GivenExecuted(new SetLedgerSetup(Id(), RealizedGains, EstonianAccounts.RealizedExchangeLosses))
            .When(Revalue())
            .ThenLines(
                (Payables, -30.00m), (Receivables, 3.72m), (RealizedGains, -3.72m), (EstonianAccounts.RealizedExchangeLosses, 30.00m),
                (Payables, 30.00m), (Receivables, -3.72m), (RealizedGains, 3.72m), (EstonianAccounts.RealizedExchangeLosses, -30.00m));

    [Theory]
    [InlineData(27)]
    [InlineData(29)]
    public void G39_a_date_that_is_not_a_period_end_is_refused(int day)
    {
        var result = WithRevaluationGivens()
            .When(Revalue(Nov(day)))
            .ThenRefused(LedgerErrors.NotPeriodEnd, "postingDate");

        Assert.Equal(0, result.Kernel.LastSequence(Company, LedgerNumberSeries.Revaluation));
    }

    [Fact]
    public void G39_a_year_end_without_next_years_periods_is_refused_because_the_reversal_cannot_post() =>
        WithRevaluationGivens()
            .When(Revalue(Dec(31)))
            .ThenRefused(PeriodErrorCodes.NotOpen);

    [Fact]
    public void G39_another_period_end_is_accepted() =>
        WithParties()
            .GivenExecuted(CreateUsd(), UsdRate(Oct(1), 0.92m), SalesInvoice(postingDate: Oct(5)), UsdRate(Oct(31), 0.95m))
            .When(Revalue(Oct(31)))
            .ThenLines((Receivables, 3.72m), (UnrealizedGains, -3.72m), (Receivables, -3.72m), (UnrealizedGains, 3.72m));

    [Fact]
    public void G40_a_date_is_revalued_once()
    {
        // [SCENARIO] G40
        var result = WithRevaluationGivens()
            .GivenExecuted(Revalue())
            .When(Revalue())
            .ThenRefused(LedgerErrors.AlreadyPosted, "postingDate");

        var error = Error(result, LedgerErrors.AlreadyPosted);
        Assert.Equal("RV-1", error.Args?["no"]);
        Assert.Equal("revaluation.reverse", error.Suggestion?.Command);
    }

    [Fact]
    public void G40_after_reversing_RV_1_the_date_is_revalued_again_as_RV_2() =>
        WithRevaluationGivens()
            .GivenExecuted(Revalue(), new ReverseRevaluation(Id(), "RV-1"))
            .When(Revalue())
            .ThenNumbers("RV-2")
            .ThenLines(
                (Payables, -30.00m), (Receivables, 3.72m), (UnrealizedGains, -3.72m), (UnrealizedLosses, 30.00m),
                (Payables, 30.00m), (Receivables, -3.72m), (UnrealizedGains, 3.72m), (UnrealizedLosses, -30.00m));

    [Fact]
    public void G41_reversing_RV_1_negates_both_of_its_entries_on_their_own_dates()
    {
        // [SCENARIO] G41
        var result = WithRevaluationGivens()
            .GivenExecuted(Revalue())
            .When(new ReverseRevaluation(Id(), "RV-1"))
            .ThenEventsIn(LedgerStreams.Revaluation(Company, "RV-1"), new RevaluationReversed("RV-1"))
            .ThenLines(
                (Payables, 30.00m), (Receivables, -3.72m), (UnrealizedGains, 3.72m), (UnrealizedLosses, -30.00m),
                (Payables, -30.00m), (Receivables, 3.72m), (UnrealizedGains, -3.72m), (UnrealizedLosses, 30.00m))
            .ThenNumbers()
            .ThenLedgerBalances();

        Assert.Equal(new[] { Nov30, Dec1 }, result.Executed.JournalEntries.Select(e => e.PostingDate).ToArray());
        Assert.All(result.Executed.JournalEntries, e => Assert.Equal("RV-1", e.DocumentNo));
        foreach (var account in new[] { Payables, Receivables, UnrealizedGains, UnrealizedLosses })
        {
            Assert.Equal(0m, Entries(result.Kernel, "RV-1").SelectMany(e => e.Lines).Where(l => l.Account == account).Sum(l => l.Amount.Amount));
        }

        Assert.Equal(114.08m, PartyBalanceOn(result.Kernel, Receivables, C, Nov30));
        Assert.True(result.Kernel.State<RevaluationState>(LedgerStreams.Revaluation(Company, "RV-1"))?.Reversed);
    }

    [Fact]
    public void G41_a_revaluation_is_reversed_once() =>
        WithRevaluationGivens()
            .GivenExecuted(Revalue(), new ReverseRevaluation(Id(), "RV-1"))
            .When(new ReverseRevaluation(Id(), "RV-1"))
            .ThenRefused(LedgerErrors.RevaluationAlreadyReversed, "revaluationNo");

    [Fact]
    public void G41_an_unknown_revaluation_is_refused() =>
        WithRevaluationGivens()
            .GivenExecuted(Revalue())
            .When(new ReverseRevaluation(Id(), "RV-9"))
            .ThenRefused(LedgerErrors.RevaluationNotFound, "revaluationNo");

    [Fact]
    public void G41_reversing_into_a_closed_period_is_refused() =>
        WithRevaluationGivens()
            .GivenExecuted(Revalue(), new ClosePeriod(Id(), Nov(1)))
            .When(new ReverseRevaluation(Id(), "RV-1"))
            .ThenRefused(PeriodErrorCodes.Closed);

    [Fact]
    public void G42_a_soft_closed_November_that_lists_revaluation_takes_the_revaluation_but_not_a_journal()
    {
        // [SCENARIO] G42
        var softClosed = WithRevaluationGivens().GivenExecuted(new SoftClosePeriod(Id(), Nov(1), ["revaluation.post"]));

        softClosed.When(Revalue()).ThenNumbers("RV-1");
        softClosed.When(RentAccrual()).ThenRefused(PeriodErrorCodes.SoftClosed);
    }

    [Fact]
    public void G42_a_closed_November_refuses_the_revaluation() =>
        // Since #70 (spec period-close PC20) November cannot close while its USD items need revaluing, so it closes
        // while the 30 Nov rate is still 0.92 (nothing to revalue) and the 0.95 rate arrives afterwards (decision 9).
        WithUsd()
            .GivenExecuted(SalesInvoice(), PurchaseInvoice(1000.00m), new ClosePeriod(Id(), Nov(1)), UsdRate(Nov30, 0.95m))
            .When(Revalue())
            .ThenRefused(PeriodErrorCodes.Closed);
}
