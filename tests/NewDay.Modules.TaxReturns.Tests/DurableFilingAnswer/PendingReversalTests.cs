using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using NewDay.Modules.TaxReturns.Tests.Settlement;
using static NewDay.Modules.TaxReturns.Tests.Settlement.SettlementTestData;
using static NewDay.Modules.TaxReturns.Tests.TaxReturnTestData;

namespace NewDay.Modules.TaxReturns.Tests.DurableFilingAnswer;

/// <summary>
/// Spec durable-filing-answer §1 (DF1–DF11, #312): the authority's answer to an electronic filing always commits. When a
/// void filing's settlement has no open date to be reversed on, <c>vat.settlement-reversal-pending</c> is recorded with
/// the answer and the reversal posts in the commit that opens or reopens a period.
/// </summary>
public sealed class PendingReversalTests
{
    private static readonly StreamId NovemberStream = TaxReturnStreams.Period(Company, Kmd, November);

    private static readonly DateOnly January2027 = new(2027, 1, 1);

    private static CommandContext SystemActor => As(ActorKind.System);

    private static RecordTaxFilingResult Result(DateOnly period, int filingNo, TaxFilingOutcome outcome) =>
        new(Id(), Kmd, period, filingNo, outcome, outcome == TaxFilingOutcome.Accepted ? "LOCAL-000000000001" : null, outcome == TaxFilingOutcome.Accepted ? null : ["x"]);

    private static TaxFilingStatus StatusOf(TaxFilingOutcome outcome) => outcome switch
    {
        TaxFilingOutcome.Accepted => TaxFilingStatus.Accepted,
        TaxFilingOutcome.Rejected => TaxFilingStatus.Rejected,
        _ => TaxFilingStatus.Failed,
    };

    /// <summary>DF1's givens: KMD November filed via emta (pending, settled on 30 Nov), then December and November closed.</summary>
    private static InMemoryKernel Df1Givens(params Command[] moreClosed)
    {
        var kernel = KmdNovember();
        Run(kernel, File(Kmd, November, KmdReturn.ChannelCode));
        Run(kernel, new ClosePeriod(Id(), December));
        Run(kernel, new ClosePeriod(Id(), November));
        foreach (var command in moreClosed)
        {
            Run(kernel, command);
        }

        return kernel;
    }

    /// <summary>DF1: the givens and the recorded rejection.</summary>
    private static InMemoryKernel Df1(params Command[] moreClosed)
    {
        var kernel = Df1Givens(moreClosed);
        Run(kernel, Result(November, 1, TaxFilingOutcome.Rejected), SystemActor);
        return kernel;
    }

    private static TaxPeriodSettlement OnlySettlement(InMemoryKernel kernel) => Assert.Single(Period(kernel, Kmd, November)!.Settlements!);

    private static string[] VatAndPeriodNames(ExecutionResult result) =>
        [.. Names(result).Where(n => n.StartsWith("vat.", StringComparison.Ordinal) || n.StartsWith("period.", StringComparison.Ordinal))];

    private static DateOnly[] TaxDatesOfTaxAccountLines(JournalEntry entry) =>
        [.. entry.Lines.Where(l => TaxAccounts.Contains(l.Account)).Select(l => l.TaxDate ?? entry.PostingDate)];

    /// <summary>The company's pending-reversals row (empty when it has none).</summary>
    private static TaxPendingReversal[] PendingRow(InMemoryKernel kernel) =>
        [.. kernel.State<TaxPendingReversals>(TaxReturnStreams.PendingReversals(Company))?.Reversals ?? []];

    private static int ReversalsIn(InMemoryKernel kernel) => kernel.Log.Select(e => e.Event).OfType<TaxSettlementReversed>().Count();

    // ---------------------------------------------------------------- The answer commits

    [Theory]
    [InlineData(TaxFilingOutcome.Rejected)]
    [InlineData(TaxFilingOutcome.Failed)]
    public void DF1_a_void_answer_commits_with_a_pending_reversal_when_no_period_is_open(TaxFilingOutcome outcome)
    {
        // [SCENARIO] V25, as amended by DF1.
        // [SCENARIO] DF1 (replaces V25): the answer is a fact and commits; only the ledger consequence waits.
        var kernel = Df1Givens();
        var journal = kernel.Journal.Count;
        var command = Result(November, 1, outcome);

        var simulated = Simulate(kernel, command, SystemActor);
        var result = Try(kernel, command, SystemActor);

        Assert.True(result.Committed && result.Succeeded, Json(result.Errors));
        Assert.Equal(["vat.filing-result-recorded", "vat.settlement-reversal-pending"], Names(result));
        Assert.All(result.Events, e => Assert.Equal(NovemberStream, e.Stream));
        Assert.Equal(Json(new TaxFilingResultRecorded(Kmd, November, 1, outcome, null, ["x"])), Json(OneEvent<TaxFilingResultRecorded>(result)));
        Assert.Equal(
            Json(new TaxSettlementReversalPending(Kmd, November, 1, "KMD-2026-11-1", Negated(NovemberLines()))),
            Json(OneEvent<TaxSettlementReversalPending>(result)));
        Assert.Empty(result.JournalEntries);
        Assert.Equal(journal, kernel.Journal.Count);
        Assert.Equal(Json(EventsOf(simulated)), Json(EventsOf(result)));

        var period = Period(kernel, Kmd, November)!;
        Assert.Equal((TaxPeriodStatus.Open, StatusOf(outcome)), (period.Status, period.Filings.Single().Status));
        Assert.Equal(["x"], period.Filings.Single().Problems);
        var settlement = OnlySettlement(kernel);
        Assert.Equal((true, false), (settlement.ReversalPending, settlement.Reversed));
        Assert.Equal([new TaxPendingReversal(Kmd, November, 1)], PendingRow(kernel));
        Assert.Equal((0.00m, 0.00m, 0.00m, -287.40m), Balances(kernel));
    }

    [Fact]
    public void DF1_an_acceptance_with_no_open_period_commits_and_leaves_nothing_pending()
    {
        // [SCENARIO] DF1, control: an accepted filing has nothing to reverse, so nothing is pending.
        var kernel = Df1Givens();

        var result = Run(kernel, Result(November, 1, TaxFilingOutcome.Accepted), SystemActor);

        Assert.Equal(["vat.filing-result-recorded"], Names(result));
        Assert.Equal((false, false), (OnlySettlement(kernel).ReversalPending, OnlySettlement(kernel).Reversed));
    }

    // ---------------------------------------------------------------- The reversal posts when a period opens

    [Fact]
    public void DF2_reopening_december_posts_the_pending_reversal_in_the_same_commit()
    {
        // [SCENARIO] DF2: V21's reversal, posted on the first open date; the tax-account lines keep November's tax date.
        var kernel = Df1();

        var reopen = Run(kernel, new ReopenPeriod(Id(), December));

        Assert.Equal(["period.reopened", "vat.settlement-reversed"], VatAndPeriodNames(reopen));
        var reversing = Negated(NovemberLines());
        Assert.Equal(Json(new TaxSettlementReversed(Kmd, November, 1, Dec(1), "KMD-2026-11-1", reversing)), Json(Reversed(reopen)));
        Assert.Equal(NovemberStream, reopen.Events.Single(e => e.Event is TaxSettlementReversed).Stream);
        OneEntry(reopen, Dec(1), "KMD-2026-11-1", reversing);
        Assert.Equal([Nov(30), Nov(30), Nov(30)], TaxDatesOfTaxAccountLines(Assert.Single(reopen.JournalEntries)));
        var settlement = OnlySettlement(kernel);
        Assert.Equal((false, true), (settlement.ReversalPending, settlement.Reversed));
        Assert.Empty(PendingRow(kernel));
        Assert.Equal((609.60m, -585.00m, -312.00m, 0.00m), Balances(kernel));
    }

    [Fact]
    public void DF3_reopening_november_posts_the_reversal_on_the_settlements_own_date()
    {
        // [SCENARIO] DF3: December stays closed; 30 Nov is open again, so the reversal posts there.
        var kernel = Df1();

        var reopen = Run(kernel, new ReopenPeriod(Id(), November));

        Assert.Equal(Nov(30), Reversed(reopen).PostingDate);
        OneEntry(reopen, Nov(30), "KMD-2026-11-1", Negated(NovemberLines()));
    }

    /// <summary>DF3a's givens: November and October closed, December soft-closed listing only the reversal command; the rejection recorded.</summary>
    private static InMemoryKernel Df3a()
    {
        var kernel = KmdNovember();
        Run(kernel, File(Kmd, November, KmdReturn.ChannelCode));
        Run(kernel, new ClosePeriod(Id(), October));
        Run(kernel, new ClosePeriod(Id(), November));
        Run(kernel, new SoftClosePeriod(Id(), December, ["vat.post-settlement-reversal"]));
        var answer = Run(kernel, Result(November, 1, TaxFilingOutcome.Rejected), SystemActor);
        Assert.Equal(["vat.filing-result-recorded", "vat.settlement-reversal-pending"], Names(answer));
        return kernel;
    }

    [Fact]
    public void DF3a_a_period_soft_closed_for_the_reversal_command_is_a_posting_date_for_the_reactor()
    {
        // [SCENARIO] DF3a: one posting-date predicate (M1): December does not list vat.record-filing-result, so the answer
        // leaves the reversal pending; it lists vat.post-settlement-reversal, so the reactor run by reopening October
        // posts the reversal on 1 Dec.
        var kernel = Df3a();

        var october = Run(kernel, new ReopenPeriod(Id(), October));

        Assert.Equal(Json(new TaxSettlementReversed(Kmd, November, 1, Dec(1), "KMD-2026-11-1", Negated(NovemberLines()))), Json(Reversed(october)));
        OneEntry(october, Dec(1), "KMD-2026-11-1", Negated(NovemberLines()));
        Assert.Empty(PendingRow(kernel));
    }

    [Fact]
    public void DF3a_a_person_may_run_the_reversal_command_and_it_uses_the_same_date()
    {
        // [SCENARIO] DF3a: no system-actor check; the handler's predicate gives the reactor's date.
        var kernel = Df3a();

        var posted = Run(kernel, new PostTaxSettlementReversal(Id(), Kmd, November, 1));

        Assert.Equal(["vat.settlement-reversed"], Names(posted));
        OneEntry(posted, Dec(1), "KMD-2026-11-1", Negated(NovemberLines()));
        Assert.Equal((false, true), (OnlySettlement(kernel).ReversalPending, OnlySettlement(kernel).Reversed));
    }

    [Fact]
    public void DF4_opening_the_next_fiscal_year_posts_the_reversal_on_its_first_day()
    {
        // [SCENARIO] DF4: the year's periods are opened by a reactor of the same plan; the reversal follows them.
        var kernel = Df1();

        var opened = Run(kernel, new OpenFiscalYear(Id(), January2027));

        Assert.Contains("period.opened", Names(opened));
        Assert.Equal(January2027, Reversed(opened).PostingDate);
        OneEntry(opened, January2027, "KMD-2026-11-1", Negated(NovemberLines()));
        Assert.Equal(0.00m, Balance(kernel, Authority));
    }

    [Fact]
    public void DF5_opening_a_period_before_the_settlement_date_leaves_the_reversal_pending()
    {
        // [SCENARIO] DF5: October reopened, but no open date on or after 30 Nov exists: nothing posts and the opening is
        // not refused. Reopening December afterwards posts it.
        var kernel = Df1(new ClosePeriod(Id(), October));
        var journal = kernel.Journal.Count;

        var october = Run(kernel, new ReopenPeriod(Id(), October));

        Assert.DoesNotContain(october.Events, e => e.Event is TaxSettlementReversed);
        Assert.Empty(october.JournalEntries);
        Assert.Equal(journal, kernel.Journal.Count);
        Assert.True(OnlySettlement(kernel).ReversalPending);

        var december = Run(kernel, new ReopenPeriod(Id(), December));

        Assert.Equal(Dec(1), Reversed(december).PostingDate);
        Assert.Equal(1, ReversalsIn(kernel));
    }

    [Fact]
    public void DF6_simulating_the_reopening_shows_the_reversal_and_writes_nothing()
    {
        // [SCENARIO] DF6: simulate equals commit (design rule 3); the Simulate helper proves nothing was written.
        var kernel = Df1();
        var journal = kernel.Journal.Count;
        var command = new ReopenPeriod(Id(), December);

        var simulated = Simulate(kernel, command);
        Assert.Equal(journal, kernel.Journal.Count);
        Assert.True(OnlySettlement(kernel).ReversalPending);
        var executed = Run(kernel, command);

        Assert.Single(simulated.Events, e => e.Event is TaxSettlementReversed);
        Assert.Equal(Json(EventsOf(simulated)), Json(EventsOf(executed)));
        Assert.Equal(
            Json(simulated.JournalEntries.Select(e => new { e.PostingDate, e.DocumentNo, Lines = LinesOf(e) })),
            Json(executed.JournalEntries.Select(e => new { e.PostingDate, e.DocumentNo, Lines = LinesOf(e) })));
    }

    [Fact]
    public void DF7_a_reversal_posts_once_and_a_command_for_a_reversal_that_is_not_pending_is_refused()
    {
        // [SCENARIO] DF7: reopening again issues nothing; the command itself refuses a filing without a pending reversal.
        var kernel = Df1();
        Run(kernel, new ReopenPeriod(Id(), December));
        Run(kernel, new ClosePeriod(Id(), December));

        var again = Run(kernel, new ReopenPeriod(Id(), December));

        Assert.DoesNotContain(again.Events, e => e.Event is TaxSettlementReversed);
        Assert.Empty(again.JournalEntries);
        Assert.Equal(1, ReversalsIn(kernel));

        var (log, journal) = (kernel.Log.Count, kernel.Journal.Count);
        foreach (var filingNo in new[] { 1, 9 })
        {
            var refused = Try(kernel, new PostTaxSettlementReversal(Id(), Kmd, November, filingNo), SystemActor);

            Assert.False(refused.Committed);
            var error = Assert.Single(refused.Errors);
            Assert.Equal((TaxReturnErrors.ReversalNotPending, "filingNo", "reversal-pending-only"), (error.Code, error.Field, error.Rule));
        }

        Assert.Equal((log, journal), (kernel.Log.Count, kernel.Journal.Count));
        Assert.Equal((609.60m, -585.00m, -312.00m, 0.00m), Balances(kernel));
    }

    [Fact]
    public void DF7_the_command_run_while_no_date_is_open_is_refused_and_the_reversal_stays_pending()
    {
        // [SCENARIO] DF7: nothing is open on or after 30 Nov, so the command has no date to post on.
        var kernel = Df1();
        var (log, journal) = (kernel.Log.Count, kernel.Journal.Count);

        var refused = Try(kernel, new PostTaxSettlementReversal(Id(), Kmd, November, 1), SystemActor);

        Assert.False(refused.Committed);
        var error = Assert.Single(refused.Errors);
        Assert.Equal((TaxReturnErrors.SettlementNoOpenPeriod, "periodStart", "settlement-open-period"), (error.Code, error.Field, error.Rule));
        Assert.Equal((log, journal), (kernel.Log.Count, kernel.Journal.Count));
        Assert.True(OnlySettlement(kernel).ReversalPending);
    }

    [Fact]
    public void DF8_filing_again_after_the_reversal_settles_in_full()
    {
        // [SCENARIO] DF8: November is still closed, so filing 2 settles on the first open date, 1 Dec.
        var kernel = Df1();
        Run(kernel, new ReopenPeriod(Id(), December));

        var again = Run(kernel, File(Kmd, November));

        Assert.Equal(
            Json(new TaxReturnSettled(Kmd, November, 2, Dec(1), "KMD-2026-11-2", 287.40m, NovemberLines())),
            Json(Settled(again)));
        Assert.Equal((0.00m, 0.00m, 0.00m, -287.40m), Balances(kernel));
    }

    [Fact]
    public void DF8a_while_the_reversal_is_pending_filing_again_settles_in_full_and_the_reversal_follows()
    {
        // [SCENARIO] DF8a: November is soft-closed listing only vat.file-return and December is closed, so the answer
        // leaves filing 1's reversal pending while filing 2 can still settle on 30 Nov. The pending reversal counts as
        // reversed, so filing 2 settles in full; reopening December then posts filing 1's reversal on 1 Dec.
        var kernel = KmdNovember();
        Run(kernel, File(Kmd, November, KmdReturn.ChannelCode));
        Run(kernel, new ClosePeriod(Id(), December));
        Run(kernel, new SoftClosePeriod(Id(), November, ["vat.file-return"]));
        var answer = Run(kernel, Result(November, 1, TaxFilingOutcome.Rejected), SystemActor);
        Assert.Equal(["vat.filing-result-recorded", "vat.settlement-reversal-pending"], Names(answer));

        var again = Run(kernel, File(Kmd, November));

        Assert.Equal(
            Json(new TaxReturnSettled(Kmd, November, 2, Nov(30), "KMD-2026-11-2", 287.40m, NovemberLines())),
            Json(Settled(again)));
        Assert.Equal((-609.60m, 585.00m, 312.00m, -574.80m), Balances(kernel));
        Assert.Equal([new TaxPendingReversal(Kmd, November, 1)], PendingRow(kernel));

        var reopen = Run(kernel, new ReopenPeriod(Id(), December));

        Assert.Equal((1, Dec(1), "KMD-2026-11-1"), (Reversed(reopen).FilingNo, Reversed(reopen).PostingDate, Reversed(reopen).DocumentNo));
        Assert.Equal((0.00m, 0.00m, 0.00m, -287.40m), Balances(kernel));
        Assert.Empty(PendingRow(kernel));
    }

    [Fact]
    public void DF9_a_rejected_amendment_with_no_open_period_waits_and_then_reverses_only_its_difference()
    {
        // [SCENARIO] DF9: V22 with December and November closed before the answer.
        var kernel = KmdNovember();
        Run(kernel, File(Kmd, November));
        Run(kernel, SaleDated(CustomerC, Dec(10), Nov(28), Services(1m, 500.00m)));
        Assert.Equal(120.00m, Settled(Run(kernel, Amend(Kmd, November, KmdReturn.ChannelCode))).Payable);
        Run(kernel, new ClosePeriod(Id(), December));
        Run(kernel, new ClosePeriod(Id(), November));
        TaxSettlementLine[] reversing = [L(Output, -120.00m), L(Authority, 120.00m)];

        var rejected = Run(kernel, Result(November, 2, TaxFilingOutcome.Rejected), SystemActor);

        Assert.Equal(["vat.filing-result-recorded", "vat.settlement-reversal-pending"], Names(rejected));
        Assert.Equal(Json(new TaxSettlementReversalPending(Kmd, November, 2, "KMD-2026-11-2", reversing)), Json(OneEvent<TaxSettlementReversalPending>(rejected)));
        Assert.Empty(rejected.JournalEntries);
        var period = Period(kernel, Kmd, November)!;
        Assert.Equal((TaxPeriodStatus.Filed, TaxFilingStatus.FiledByHand, TaxFilingStatus.Rejected), (period.Status, period.Filings[0].Status, period.Filings[1].Status));
        Assert.Equal([(false, false), (true, false)], period.Settlements!.Select(s => (s.ReversalPending, s.Reversed)));

        var reopen = Run(kernel, new ReopenPeriod(Id(), December));

        Assert.Equal(Json(new TaxSettlementReversed(Kmd, November, 2, Dec(1), "KMD-2026-11-2", reversing)), Json(Reversed(reopen)));
        OneEntry(reopen, Dec(1), "KMD-2026-11-2", reversing);
        Assert.Equal((0.00m, -120.00m, 0.00m, -287.40m), Balances(kernel));
    }

    [Fact]
    public void DF11_answers_pending_reversals_and_refiling_replay_identically_and_balance()
    {
        // [SCENARIO] DF11: DF1, DF2 and DF8.
        var kernel = Df1();
        Run(kernel, new ReopenPeriod(Id(), December));
        Run(kernel, File(Kmd, November));

        Assert.Single(kernel.Log.Select(e => e.Event).OfType<TaxSettlementReversalPending>());
        Assert.Equal(1, ReversalsIn(kernel));
        ReplayAssert.RebuildsIdenticalState(kernel);
        LedgerAssert.Balanced(kernel);
        AuditAssert.EveryEntryAudited(kernel);
    }

    // ---------------------------------------------------------------- Core: the worker records at once (country-neutral)

    [Fact]
    public async Task DF10_the_worker_records_a_rejection_at_once_and_reopening_posts_the_reversal()
    {
        // [SCENARIO] V26, as amended by DF10.
        // [SCENARIO] DF10 (replaces V26): TSET via the fake channel, settled on 30 Nov; November and December closed. The
        // worker records the rejection without an exception and without keeping anything in memory.
        var kernel = NewKernel(
            TaxReturnTestData.Modules(new TestReturnModule(), new SettlementTestModule(true, (SettlementTestModule.Code, SettlementTestModule.TsetSetup()))),
            NovemberDocuments());
        Run(kernel, File(SettlementTestModule.Code, November, TestReturnModule.FakeChannel));
        Run(kernel, new ClosePeriod(Id(), December));
        Run(kernel, new ClosePeriod(Id(), November));
        var trigger = kernel.Log.Last(e => e.Event is TaxReturnFiled);
        var channel = FakeFilingChannel.Rejecting("period-closed");

        var outcome = await new TaxFilingWorker(kernel, kernel, [channel], TestContexts.Default.Tenant).HandleAsync(trigger, Ct);

        Assert.Equal(TaxFilingOutcome.Rejected, outcome);
        Assert.Single(channel.Submissions);
        Assert.Equal(
            Json(new TaxFilingResultRecorded(SettlementTestModule.Code, November, 1, TaxFilingOutcome.Rejected, null, ["period-closed"])),
            Json(Assert.Single(kernel.Log.Select(e => e.Event).OfType<TaxFilingResultRecorded>())));
        var pending = Assert.Single(kernel.Log.Select(e => e.Event).OfType<TaxSettlementReversalPending>());
        Assert.Equal(Json(Negated(NovemberLines(SettlementTestModule.Authority))), Json(pending.Lines));
        Assert.Equal(TaxFilingStatus.Rejected, Period(kernel, SettlementTestModule.Code, November)!.Filings.Single().Status);
        Assert.Equal(-287.40m, Balance(kernel, SettlementTestModule.Authority));

        var reopen = Run(kernel, new ReopenPeriod(Id(), December));

        var reversed = Reversed(reopen);
        Assert.Equal((1, Dec(1), "TSET-2026-11-1"), (reversed.FilingNo, reversed.PostingDate, reversed.DocumentNo));
        Assert.Equal(0.00m, Balance(kernel, SettlementTestModule.Authority));
        Assert.Single(channel.Submissions);
    }
}
