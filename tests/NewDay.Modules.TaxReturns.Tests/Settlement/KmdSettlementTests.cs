using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using static NewDay.Modules.TaxReturns.Tests.Settlement.SettlementTestData;
using static NewDay.Modules.TaxReturns.Tests.TaxReturnTestData;

namespace NewDay.Modules.TaxReturns.Tests.Settlement;

/// <summary>
/// Spec slice-4/vat-settlement §1–§3 (V1–V24) with the Estonian KMD: filing posts the return's result from the tax
/// accounts to the tax authority's prepayment account 1350, amendments post the difference, a void electronic filing
/// reverses its settlement.
/// </summary>
public sealed class KmdSettlementTests
{
    private static readonly StreamId NovemberStream = TaxReturnStreams.Period(Company, Kmd, November);

    private static CommandContext SystemActor => As(ActorKind.System);

    private static RecordTaxFilingResult Result(DateOnly period, int filingNo, TaxFilingOutcome outcome) =>
        new(Id(), Kmd, period, filingNo, outcome, outcome == TaxFilingOutcome.Accepted ? "LOCAL-000000000001" : null, outcome == TaxFilingOutcome.Accepted ? null : ["x"]);

    // ---------------------------------------------------------------- §1 Filing posts the result

    [Fact]
    public void V1_filing_KMD_november_posts_its_result_from_the_tax_accounts_to_the_prepayment_account()
    {
        // [SCENARIO] V1: payable 287.40 = box 12 − box 13; 2410, 2411 and 1310 cleared by exactly what they booked.
        var kernel = KmdNovember();

        var result = Run(kernel, File(Kmd, November));

        var filed = Filed(result);
        Assert.Equal((287.40m, 0.00m), (Box(filed.Return, "12"), Box(filed.Return, "13")));
        Assert.Equal(["vat.return-filed", "vat.return-settled"], Names(result));
        Assert.All(result.Events, e => Assert.Equal(NovemberStream, e.Stream));
        Assert.Equal(
            Json(new TaxReturnSettled(Kmd, November, 1, Nov(30), "KMD-2026-11-1", 287.40m, NovemberLines())),
            Json(Settled(result)));
        OneEntry(result, Nov(30), "KMD-2026-11-1", NovemberLines());
    }

    [Fact]
    public void V2_after_settling_the_tax_accounts_are_empty_and_the_authority_holds_box_12_minus_13()
    {
        // [SCENARIO] V2: the self-assessed 312.00 sits on 2411 and in 1310; settling clears both sides and it never
        // reaches 1350 (reverse charge nets out on the authority account).
        var kernel = KmdNovember();
        Assert.Equal((609.60m, -585.00m, -312.00m, 0.00m), Balances(kernel));

        var filed = Filed(Run(kernel, File(Kmd, November)));

        Assert.Equal((0.00m, 0.00m, 0.00m, -287.40m), Balances(kernel));
        Assert.Equal(-(Box(filed.Return, "12") - Box(filed.Return, "13")), Balance(kernel, Authority));
        Assert.Equal(0.00m, Balance(kernel, Rounding));
        LedgerAssert.Balanced(kernel);
    }

    [Fact]
    public void V3_a_refund_period_debits_the_authority_account()
    {
        // [SCENARIO] V3: December, sale 100.00 (tax 24.00), purchase 1000.00 (tax 240.00): box 13 216.00.
        var kernel = EstonianKernel(SaleToD(Dec(5), 100.00m), PurchaseFromV("A-2001", Dec(3), Dec(4), 1000.00m));

        var result = Run(kernel, File(Kmd, December));

        Assert.Equal((0.00m, 216.00m), (Box(Filed(result).Return, "12"), Box(Filed(result).Return, "13")));
        TaxSettlementLine[] lines = [L(Input, -240.00m), L(Output, 24.00m), L(Authority, 216.00m)];
        Assert.Equal(Json(new TaxReturnSettled(Kmd, December, 1, Dec(31), "KMD-2026-12-1", -216.00m, lines)), Json(Settled(result)));
        OneEntry(result, Dec(31), "KMD-2026-12-1", lines);
        Assert.Equal(216.00m, Balance(kernel, Authority));
    }

    [Theory]
    [InlineData("0.10", "0.06", "0.07", "0.01")]
    [InlineData("0.15", "0.12", "0.11", "-0.01")]
    public void V4_the_rounding_difference_between_box_4_and_the_booked_tax_goes_to_4900(string price, string booked, string declared, string rounding)
    {
        // [SCENARIO] V4 / V4a: three sales to D; each invoice rounds its tax, box 4 rounds 24 % of the summed base once.
        var p = decimal.Parse(price, System.Globalization.CultureInfo.InvariantCulture);
        var b = decimal.Parse(booked, System.Globalization.CultureInfo.InvariantCulture);
        var d = decimal.Parse(declared, System.Globalization.CultureInfo.InvariantCulture);
        var r = decimal.Parse(rounding, System.Globalization.CultureInfo.InvariantCulture);
        var kernel = EstonianKernel(SaleToD(Nov(5), p), SaleToD(Nov(6), p), SaleToD(Nov(7), p));
        Assert.Equal(-b, Balance(kernel, Output));

        var result = Run(kernel, File(Kmd, November));

        Assert.Equal((d, d), (Box(Filed(result).Return, "4"), Box(Filed(result).Return, "12")));
        TaxSettlementLine[] lines = [L(Output, b), L(Rounding, r), L(Authority, -d)];
        Assert.Equal(Json(new TaxReturnSettled(Kmd, November, 1, Nov(30), "KMD-2026-11-1", d, lines)), Json(Settled(result)));
        OneEntry(result, Nov(30), "KMD-2026-11-1", lines);
        Assert.Equal((0.00m, -d, r), (Balance(kernel, Output), Balance(kernel, Authority), Balance(kernel, Rounding)));
    }

    [Fact]
    public void V5_a_nil_return_or_one_without_tax_posts_nothing()
    {
        // [SCENARIO] V5: nothing booked on a tax account and nothing declared payable: no entry, no event.
        var nil = EstonianKernel();
        var exempt = EstonianKernel(Sale(CustomerC, Dec(5), Services(1m, 200.00m, EstonianTaxCategories.Exempt, "Training")));

        foreach (var kernel in new[] { nil, exempt })
        {
            var result = Run(kernel, File(Kmd, December));
            Assert.Equal(["vat.return-filed"], Names(result));
            Assert.Empty(result.JournalEntries);
        }
    }

    [Theory]
    [InlineData("closed", 12, 1)]
    [InlineData("soft-closed-listing-file-return", 11, 30)]
    [InlineData("soft-closed-listing-nothing", 12, 1)]
    public void V6_the_settlement_posts_on_the_period_end_or_the_first_open_date_after_it(string november, int month, int day)
    {
        // [SCENARIO] V6: the design doc's rule for a closed period; the filing itself is never refused for it.
        Command close = november switch
        {
            "closed" => new ClosePeriod(Id(), November),
            "soft-closed-listing-file-return" => new SoftClosePeriod(Id(), November, ["vat.file-return"]),
            _ => new SoftClosePeriod(Id(), November, []),
        };
        var kernel = KmdNovember(close);
        var date = new DateOnly(2026, month, day);

        var result = Run(kernel, File(Kmd, November));

        Assert.Equal(date, Settled(result).PostingDate);
        OneEntry(result, date, "KMD-2026-11-1", NovemberLines());
    }

    [Fact]
    public void V7_simulating_the_filing_shows_the_same_settlement_and_writes_nothing()
    {
        // [SCENARIO] V7: simulate equals commit (design rule 3); the Simulate helper also proves nothing was written.
        var kernel = KmdNovember();
        var journal = kernel.Journal.Count;
        var command = File(Kmd, November);

        var simulated = Simulate(kernel, command);
        Assert.Equal(journal, kernel.Journal.Count);
        var executed = Run(kernel, command);

        Assert.Equal(Json(NovemberLines()), Json(Settled(simulated).Lines));
        Assert.Equal(Json(EventsOf(simulated)), Json(EventsOf(executed)));
        Assert.Equal(
            Json(simulated.JournalEntries.Select(e => new { e.PostingDate, e.DocumentNo, Lines = LinesOf(e) })),
            Json(executed.JournalEntries.Select(e => new { e.PostingDate, e.DocumentNo, Lines = LinesOf(e) })));
    }

    [Fact]
    public void V8_a_blocked_authority_account_refuses_the_filing()
    {
        // [SCENARIO] V8: nothing filed, nothing posted.
        var kernel = KmdNovember(new UpdateAccount(Id(), Authority, Blocked: true));
        var log = kernel.Log.Count;
        var journal = kernel.Journal.Count;

        var refused = Try(kernel, File(Kmd, November));

        Assert.False(refused.Committed);
        Assert.Contains(refused.Errors, e => e.Code == FinanceErrors.AccountBlocked);
        Assert.Equal((log, journal), (kernel.Log.Count, kernel.Journal.Count));
        Assert.Null(Period(kernel, Kmd, November));
    }

    [Fact]
    public void V9_the_estonian_pack_answers_the_settlement_slot_for_KMD_in_estonia_only()
    {
        // [SCENARIO] V9: authority 1350, rounding 4900, payable 12 − 13; nothing for TEST or another country.
        var kernel = NewKernel(EstonianModules(new SettlementProbeModule()));

        SettlementAnswered Ask(string country, string code) =>
            Assert.IsType<SettlementAnswered>(Assert.Single(Run(kernel, new ProbeSettlement(Id(), country, code)).Events).Event);

        Assert.Equal(Json(new SettlementAnswered("1350", "4900", ["12:1", "13:-1"])), Json(Ask("EE", Kmd)));
        Assert.Equal(Json(new SettlementAnswered(null, null, null)), Json(Ask("EE", Test)));
        Assert.Equal(Json(new SettlementAnswered(null, null, null)), Json(Ask("LV", Kmd)));
    }

    [Fact]
    public void V9a_pack_version_9_adds_the_prepayment_account()
    {
        // [SCENARIO] V9a: Estonian pack version 9 (the branch said 11; renumbered in merge order: 8 is month-end's).
        var kernel = EstonianKernel();

        Assert.InRange(EstonianSetup.Version, 9, int.MaxValue); // integration of 2 Dec: 10 (parties) builds on 9
        var account = kernel.State<AccountState>(FinanceStreams.Account(Company, EstonianAccounts.TaxAuthority));
        Assert.NotNull(account);
        Assert.Equal(("1350", "Maksu- ja Tolliameti ettemaksukonto", AccountCategory.Asset, true, false), (account.No, account.Name, account.Category, account.DirectPosting, account.Blocked));
    }

    // ---------------------------------------------------------------- §2 Amendments post the difference

    [Fact]
    public void V10_an_amendment_posts_only_the_difference()
    {
        // [SCENARIO] V10: SI-9 (tax 120.00) dated 28 Nov posted 10 Dec; the amendment settles +120.00. V14: amending again
        // emits and posts nothing.
        var kernel = KmdNovember();
        Run(kernel, File(Kmd, November));
        Run(kernel, SaleDated(CustomerC, Dec(10), Nov(28), Services(1m, 500.00m)));
        Assert.Equal(-120.00m, Balance(kernel, Output));

        var result = Run(kernel, Amend(Kmd, November));

        Assert.Equal(["vat.return-amended", "vat.return-settled"], Names(result));
        var amended = OneEvent<TaxReturnAmended>(result);
        Assert.Equal((2, 407.40m), (amended.FilingNo, Box(amended.Return, "12")));
        TaxSettlementLine[] lines = [L(Output, 120.00m), L(Authority, -120.00m)];
        Assert.Equal(Json(new TaxReturnSettled(Kmd, November, 2, Nov(30), "KMD-2026-11-2", 120.00m, lines)), Json(Settled(result)));
        OneEntry(result, Nov(30), "KMD-2026-11-2", lines);
        Assert.Equal((0.00m, 0.00m, 0.00m, -407.40m), Balances(kernel));

        // [SCENARIO] V14
        var again = Try(kernel, Amend(Kmd, November));
        Assert.Empty(again.Events);
        Assert.Empty(again.JournalEntries);
        Assert.Equal(-407.40m, Balance(kernel, Authority));
    }

    [Fact]
    public void V11_an_amendment_that_changes_no_tax_account_posts_nothing()
    {
        // [SCENARIO] V11: a late exempt sale changes box 8 only.
        var kernel = KmdNovember();
        Assert.Single(Run(kernel, File(Kmd, November)).JournalEntries);
        Run(kernel, SaleDated(CustomerC, Dec(10), Nov(27), Services(1m, 200.00m, EstonianTaxCategories.Exempt, "Training")));

        var result = Run(kernel, Amend(Kmd, November));

        Assert.Equal(["vat.return-amended"], Names(result));
        Assert.Empty(result.JournalEntries);
        Assert.Equal(-287.40m, Balance(kernel, Authority));
    }

    [Fact]
    public void V12_an_amendment_that_lowers_the_payable_debits_the_authority_on_the_amended_period_end()
    {
        // [SCENARIO] V12: October filed (240.00), November filed nil, a purchase dated 25 Oct arrives 10 Nov and stays in
        // October (K28); the amendment deducts 288.00.
        var kernel = EstonianKernel(Sale(CustomerC, Oct(15), Services(1m, 1000.00m)));
        var october = Run(kernel, File(Kmd, October));
        Assert.Equal(Json(new TaxReturnSettled(Kmd, October, 1, Oct(31), "KMD-2026-10-1", 240.00m, [L(Output, 240.00m), L(Authority, -240.00m)])), Json(Settled(october)));
        Assert.Empty(Run(kernel, File(Kmd, November)).JournalEntries);
        Run(kernel, PurchaseFromV("A-1007", Oct(25), Nov(10), 1200.00m));

        var result = Run(kernel, Amend(Kmd, October));

        TaxSettlementLine[] lines = [L(Input, -288.00m), L(Authority, 288.00m)];
        Assert.Equal(Json(new TaxReturnSettled(Kmd, October, 2, Oct(31), "KMD-2026-10-2", -288.00m, lines)), Json(Settled(result)));
        OneEntry(result, Oct(31), "KMD-2026-10-2", lines);
        Assert.Equal((0.00m, 0.00m, 0.00m, 48.00m), Balances(kernel));
    }

    [Fact]
    public void V13_an_amendment_of_a_closed_accounting_period_posts_on_the_first_open_date()
    {
        // [SCENARIO] V13.
        var kernel = KmdNovember();
        Run(kernel, File(Kmd, November));
        Run(kernel, SaleDated(CustomerC, Dec(10), Nov(28), Services(1m, 500.00m)));
        Run(kernel, new ClosePeriod(Id(), November));

        var result = Run(kernel, Amend(Kmd, November));

        Assert.Equal(Dec(1), Settled(result).PostingDate);
        OneEntry(result, Dec(1), "KMD-2026-11-2", [L(Output, 120.00m), L(Authority, -120.00m)]);
    }

    // ---------------------------------------------------------------- §3 Electronic and void filings

    [Fact]
    public void V20_a_pending_electronic_filing_settles_and_its_acceptance_posts_nothing_more()
    {
        // [SCENARIO] V20: a pending filing counts (K35), so it settles with the filing.
        var kernel = KmdNovember();

        var filing = Run(kernel, File(Kmd, November, KmdReturn.ChannelCode));
        Assert.Equal(TaxFilingStatus.Pending, Filed(filing).Status);
        Assert.Equal(Json(new TaxReturnSettled(Kmd, November, 1, Nov(30), "KMD-2026-11-1", 287.40m, NovemberLines())), Json(Settled(filing)));
        OneEntry(filing, Nov(30), "KMD-2026-11-1", NovemberLines());

        var accepted = Run(kernel, Result(November, 1, TaxFilingOutcome.Accepted), SystemActor);

        Assert.Equal(["vat.filing-result-recorded"], Names(accepted));
        Assert.Empty(accepted.JournalEntries);
        Assert.Equal((0.00m, 0.00m, 0.00m, -287.40m), Balances(kernel));
    }

    [Theory]
    [InlineData(TaxFilingOutcome.Rejected)]
    [InlineData(TaxFilingOutcome.Failed)]
    public void V21_a_void_filing_reverses_its_settlement_and_filing_again_settles_again(TaxFilingOutcome outcome)
    {
        // [SCENARIO] V21: the reversal is the settlement negated, same order and document number, same date.
        var kernel = KmdNovember();
        Run(kernel, File(Kmd, November, KmdReturn.ChannelCode));

        var result = Run(kernel, Result(November, 1, outcome), SystemActor);

        Assert.Equal(["vat.filing-result-recorded", "vat.settlement-reversed"], Names(result));
        Assert.All(result.Events, e => Assert.Equal(NovemberStream, e.Stream));
        var reversing = Negated(NovemberLines());
        Assert.Equal(Json(new TaxSettlementReversed(Kmd, November, 1, Nov(30), "KMD-2026-11-1", reversing)), Json(Reversed(result)));
        OneEntry(result, Nov(30), "KMD-2026-11-1", reversing);
        Assert.Equal((609.60m, -585.00m, -312.00m, 0.00m), Balances(kernel));

        var again = Run(kernel, File(Kmd, November));

        Assert.Equal(Json(new TaxReturnSettled(Kmd, November, 2, Nov(30), "KMD-2026-11-2", 287.40m, NovemberLines())), Json(Settled(again)));
        Assert.Equal((0.00m, 0.00m, 0.00m, -287.40m), Balances(kernel));
    }

    [Fact]
    public void V22_a_rejected_amendment_reverses_only_its_difference()
    {
        // [SCENARIO] V22: filing 1 (manual) stays settled; filing 2's +120.00 is reversed; filing 3 settles it again.
        var kernel = KmdNovember();
        Run(kernel, File(Kmd, November));
        Run(kernel, SaleDated(CustomerC, Dec(10), Nov(28), Services(1m, 500.00m)));
        var amendment = Run(kernel, Amend(Kmd, November, KmdReturn.ChannelCode));
        Assert.Equal(120.00m, Settled(amendment).Payable);

        var rejected = Run(kernel, Result(November, 2, TaxFilingOutcome.Rejected), SystemActor);

        TaxSettlementLine[] reversing = [L(Output, -120.00m), L(Authority, 120.00m)];
        Assert.Equal(Json(new TaxSettlementReversed(Kmd, November, 2, Nov(30), "KMD-2026-11-2", reversing)), Json(Reversed(rejected)));
        OneEntry(rejected, Nov(30), "KMD-2026-11-2", reversing);
        Assert.Equal((0.00m, -120.00m, 0.00m, -287.40m), Balances(kernel));

        var third = Run(kernel, Amend(Kmd, November));

        Assert.Equal(Json(new TaxReturnSettled(Kmd, November, 3, Nov(30), "KMD-2026-11-3", 120.00m, [L(Output, 120.00m), L(Authority, -120.00m)])), Json(Settled(third)));
        Assert.Equal((0.00m, 0.00m, 0.00m, -407.40m), Balances(kernel));
    }

    [Fact]
    public void V23_a_reversal_into_a_closed_accounting_period_posts_on_the_first_open_date()
    {
        // [SCENARIO] V23.
        var kernel = KmdNovember();
        Run(kernel, File(Kmd, November, KmdReturn.ChannelCode));
        Run(kernel, new ClosePeriod(Id(), November));

        var result = Run(kernel, Result(November, 1, TaxFilingOutcome.Rejected), SystemActor);

        Assert.Equal(Dec(1), Reversed(result).PostingDate);
        OneEntry(result, Dec(1), "KMD-2026-11-1", Negated(NovemberLines()));
    }

    [Fact]
    public void V24_a_void_filing_that_settled_nothing_reverses_nothing()
    {
        // [SCENARIO] V24: a nil return filed electronically, then rejected.
        var kernel = EstonianKernel();
        Run(kernel, File(Kmd, December, KmdReturn.ChannelCode));

        var result = Run(kernel, Result(December, 1, TaxFilingOutcome.Rejected), SystemActor);

        Assert.Equal(["vat.filing-result-recorded"], Names(result));
        Assert.Empty(result.JournalEntries);
    }

    // ---------------------------------------------------------------- §5 Replay

    [Fact]
    public void V41_filings_amendments_and_void_filings_replay_identically_and_balance()
    {
        // [SCENARIO] V41.
        var kernel = KmdNovember();
        Run(kernel, File(Kmd, November));
        Run(kernel, SaleDated(CustomerC, Dec(10), Nov(28), Services(1m, 500.00m)));
        Run(kernel, Amend(Kmd, November, KmdReturn.ChannelCode));
        Run(kernel, Result(November, 2, TaxFilingOutcome.Rejected), SystemActor);
        Run(kernel, Amend(Kmd, November));

        Assert.Equal(4, kernel.Log.Select(e => e.Event).Count(e => e is TaxReturnSettled or TaxSettlementReversed));
        ReplayAssert.RebuildsIdenticalState(kernel);
        LedgerAssert.Balanced(kernel);
        AuditAssert.EveryEntryAudited(kernel);
        Assert.Equal((0.00m, 0.00m, 0.00m, -407.40m), Balances(kernel));
    }

    // ---------------------------------------------------------------- Review decisions (orchestrator, 1 Dec)

    /// <summary>The effective tax date of each tax-account line of an entry (its own, else the entry's posting date).</summary>
    private static DateOnly[] TaxDatesOfTaxAccountLines(JournalEntry entry) =>
        [.. entry.Lines.Where(l => TaxAccounts.Contains(l.Account)).Select(l => l.TaxDate ?? entry.PostingDate)];

    [Fact]
    public void V4b_one_invoice_with_four_lines_rounds_per_line_and_still_settles()
    {
        // [SCENARIO] V4b: 4 × 1.02 at 24 %: 0.2448 rounds to 0.24 per document line, 0.96 booked on one posted tax line;
        // box 4 = 24 % of 4.08 = 0.98. Four taxed document lines allow 0.04, so the 0.02 is rounding, not a refusal.
        var kernel = EstonianKernel(Sale(CustomerD, Nov(5), Services(1m, 1.02m), Services(1m, 1.02m), Services(1m, 1.02m), Services(1m, 1.02m)));
        Assert.Equal(-0.96m, Balance(kernel, Output));

        var result = Try(kernel, File(Kmd, November));

        Assert.True(result.Committed && result.Succeeded, $"KMD November must be filed, but got {Json(result.Errors)}");
        Assert.Equal((0.98m, 0.98m), (Box(Filed(result).Return, "4"), Box(Filed(result).Return, "12")));
        TaxSettlementLine[] lines = [L(Output, 0.96m), L(Rounding, 0.02m), L(Authority, -0.98m)];
        Assert.Equal(Json(new TaxReturnSettled(Kmd, November, 1, Nov(30), "KMD-2026-11-1", 0.98m, lines)), Json(Settled(result)));
        OneEntry(result, Nov(30), "KMD-2026-11-1", lines);
    }

    [Fact]
    public void V4c_a_sales_credit_memo_alone_in_a_later_period_counts_its_own_document_lines()
    {
        // [SCENARIO] V4c: SI-1 (5 Oct, 4 × 1.02, tax 0.96) credited in full by SC-1 on 5 Dec. December's box 4 is
        // 24 % of −4.08 = −0.98, booked −0.96; the credit memo's four document lines allow 0.04.
        var kernel = EstonianKernel(
            Sale(CustomerD, Oct(5), Services(1m, 1.02m), Services(1m, 1.02m), Services(1m, 1.02m), Services(1m, 1.02m)),
            SalesCredit("SI-1", Dec(5)));

        var result = Try(kernel, File(Kmd, December));

        Assert.True(result.Committed && result.Succeeded, $"KMD December must be filed, but got {Json(result.Errors)}");
        Assert.Equal((-0.98m, 0.98m), (Box(Filed(result).Return, "4"), Box(Filed(result).Return, "13")));
        TaxSettlementLine[] lines = [L(Output, -0.96m), L(Rounding, -0.02m), L(Authority, 0.98m)];
        Assert.Equal(Json(new TaxReturnSettled(Kmd, December, 1, Dec(31), "KMD-2026-12-1", -0.98m, lines)), Json(Settled(result)));
        OneEntry(result, Dec(31), "KMD-2026-12-1", lines);
    }

    [Fact]
    public void V4d_a_reverse_charged_purchase_credit_memo_alone_in_a_later_period_counts_its_own_document_lines()
    {
        // [SCENARIO] V4d: W's IE-90 (3 Oct, 4 × 1.02 RC-PURCHASE, self-assessed 0.96) credited in full on 5 Dec.
        // December: box 4 −0.98 (from box 1's base), box 5 −0.96 (booked), box 13 0.02.
        var kernel = EstonianKernel(
            Purchase(VendorW, "IE-90", Oct(3), Oct(4),
                Bought(1m, 1.02m, "4100", EstonianTaxCategories.ReverseChargePurchase), Bought(1m, 1.02m, "4100", EstonianTaxCategories.ReverseChargePurchase),
                Bought(1m, 1.02m, "4100", EstonianTaxCategories.ReverseChargePurchase), Bought(1m, 1.02m, "4100", EstonianTaxCategories.ReverseChargePurchase)),
            PurchaseCredit("PI-1", Dec(5), Dec(5), "IE-90-C"));

        var result = Try(kernel, File(Kmd, December));

        Assert.True(result.Committed && result.Succeeded, $"KMD December must be filed, but got {Json(result.Errors)}");
        var filed = Filed(result).Return;
        Assert.Equal((-0.98m, -0.96m, 0.02m), (Box(filed, "4"), Box(filed, "5"), Box(filed, "13")));
        TaxSettlementLine[] lines = [L(Input, 0.96m), L(SelfAssessed, -0.96m), L(Rounding, -0.02m), L(Authority, 0.02m)];
        Assert.Equal(Json(new TaxReturnSettled(Kmd, December, 1, Dec(31), "KMD-2026-12-1", -0.02m, lines)), Json(Settled(result)));
        OneEntry(result, Dec(31), "KMD-2026-12-1", lines);
    }

    [Fact]
    public void V6a_the_tax_account_lines_keep_the_periods_tax_date_when_the_entry_posts_later()
    {
        // [SCENARIO] V6a: November closed, the entry posts on 1 Dec; clearing November's tax is not December tax.
        var kernel = KmdNovember(new ClosePeriod(Id(), November));

        var result = Run(kernel, File(Kmd, November));

        var entry = Assert.Single(result.JournalEntries);
        Assert.Equal(Dec(1), entry.PostingDate);
        Assert.Equal([Nov(30), Nov(30), Nov(30)], TaxDatesOfTaxAccountLines(entry));
    }

    [Fact]
    public void V6b_no_open_period_after_the_period_end_refuses_the_filing_with_a_typed_error()
    {
        // [SCENARIO] V6b: November and December closed; the fiscal year has no later period.
        var kernel = KmdNovember(new ClosePeriod(Id(), December), new ClosePeriod(Id(), November));
        var (log, journal) = (kernel.Log.Count, kernel.Journal.Count);

        var refused = Try(kernel, File(Kmd, November));

        Assert.False(refused.Committed);
        var error = Assert.Single(refused.Errors);
        Assert.Equal((TaxReturnErrors.SettlementNoOpenPeriod, "periodStart", "settlement-open-period"), (error.Code, error.Field, error.Rule));
        Assert.Equal((log, journal), (kernel.Log.Count, kernel.Journal.Count));
        Assert.Null(Period(kernel, Kmd, November));
    }

    [Fact]
    public void V23a_the_reversal_keeps_the_periods_tax_date()
    {
        // [SCENARIO] V23a: the reversal posts on 1 Dec (November closed) and its tax-account lines stay November's.
        var kernel = KmdNovember();
        Run(kernel, File(Kmd, November, KmdReturn.ChannelCode));
        Run(kernel, new ClosePeriod(Id(), November));

        var result = Run(kernel, Result(November, 1, TaxFilingOutcome.Rejected), SystemActor);

        var entry = Assert.Single(result.JournalEntries);
        Assert.Equal(Dec(1), entry.PostingDate);
        Assert.Equal([Nov(30), Nov(30), Nov(30)], TaxDatesOfTaxAccountLines(entry));
    }

    // V25 is replaced by spec durable-filing-answer DF1 (#312): DurableFilingAnswer/PendingReversalTests.
}
