using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using static NewDay.Modules.Ledger.Tests.YearEnd.YearEndBooks;

namespace NewDay.Modules.Ledger.Tests.YearEnd;

/// <summary>
/// docs/specs/year-end-close.md §2 (increment B), YE10–YE19: <c>year-end.close</c> posts one closing entry per the rule
/// (decisions 1–5, 16, 17, 22), emits <c>year-end.closed</c>, and its reactor closes the year's last period in the same
/// plan. Every scenario is simulated and executed (K3, YE105).
/// </summary>
public sealed class YearEndCloseTests
{
    private static readonly StreamId Year2026 = LedgerStreams.YearEnd(Company, Y2026);

    [Fact]
    public void YE10_closing_2026_posts_the_closing_entry_emits_year_closed_and_closes_december()
    {
        // [SCENARIO] YE10
        var books = Givens();

        var outcome = books.When(CloseYear());

        Assert.True(outcome.Committed, Json(outcome.Errors));
        Assert.Equal(new[] { "year-end.close", "period.close" }, outcome.StepNames);

        var closed = Assert.Single(outcome.EventsOf<YearClosed>());
        Assert.Equal(new YearClosed(Y2026, Dec31, "YE2026-12", Retained, 400.00m, 3, 1), closed);
        Assert.Equal(Year2026, Assert.Single(outcome.Executed.Events, e => e.Event is YearClosed).Stream);
        var periodClosed = Assert.Single(outcome.EventsOf<PeriodClosed>());
        Assert.Equal(Dec1, periodClosed.Start);
        Assert.Null(periodClosed.Warnings);
        Assert.Equal(2, outcome.Events.Length);

        // The closing entry of the spec's table: closing, set id 0 on every line, English description.
        var entry = Assert.Single(outcome.Executed.JournalEntries);
        AssertEntry(Ye2026(), entry);
        Assert.True(entry.Closing);
        Assert.All(entry.Lines, l => Assert.Equal(0L, l.Dimensions.DimensionSetId));
        Assert.Equal(0m, entry.Lines.Sum(l => l.Amount.Amount)); // YE101

        // The year is closed and every 2026 period is closed.
        Assert.Equal(YearEndStatus.Closed, books.Status(Y2026));
        Assert.Equal((1, "YE2026-12", false), (books.YearState(Y2026)!.Closes, books.YearState(Y2026)!.DocumentNo, books.YearState(Y2026)!.PendingReversal));
        Assert.All(books.Months(), s => Assert.Equal(PeriodStatus.Closed, s));
        Assert.All(books.Months(2027), s => Assert.Equal(PeriodStatus.Open, s));
    }

    [Fact]
    public void YE10_the_close_is_committed_as_a_closing_entry_dated_on_the_last_day_and_every_pl_account_is_zero_over_the_year()
    {
        // [SCENARIO] YE10 / YE100: after the close every income and expense key of 2026 nets to 0, closing entries included;
        // 2950 moved by −400.00 (the result), and nothing dated 2027 is touched.
        var books = Closed();

        var stored = Assert.Single(books.ClosingJournal());
        Assert.Equal(Dec31, stored.PostingDate);
        var rows = books.LedgerBalances(Y2026, Dec31).Rows;
        Assert.DoesNotContain(rows, r => r.Account is Revenue or OtherIncome or Purchases or Salaries);
        Assert.Contains(rows, r => r.Account == Retained && r.Global1 is null && r.Net == -400.00m);
        Assert.Equal(-400.00m, books.Balance(Retained, Dec31));
        Assert.Equal(0m, books.Balance(Retained, new DateOnly(2026, 12, 30)));
    }

    [Fact]
    public void YE11_the_simulation_returns_exactly_the_events_and_entry_with_account_names_and_writes_nothing()
    {
        // [SCENARIO] YE11: simulate shows the closing entry with account names (A12); executing right after commits it.
        var books = Givens();
        var before = books.Fingerprint();

        var simulated = books.Kernel.Simulate(TestContexts.Default, CommandPlan.Of(CloseYear()));

        Assert.True(simulated.Succeeded, Json(simulated.Errors));
        Assert.Equal(before, books.Fingerprint());
        AssertEntry(Ye2026(), Assert.Single(simulated.JournalEntries));
        var names = simulated.Steps[0].AccountNames;
        Assert.Equal(("Revenue", "Purchases", "Salaries", "Retained earnings"), (names[Revenue], names[Purchases], names[Salaries], names[Retained]));
        Assert.Equal(new YearClosed(Y2026, Dec31, "YE2026-12", Retained, 400.00m, 3, 1), Assert.Single(simulated.Events.Select(e => e.Event).OfType<YearClosed>()));

        var executed = books.Kernel.Execute(TestContexts.Default, CommandPlan.Of(CloseYear()));
        Assert.Equal(Describe(simulated), Describe(executed));
    }

    [Fact]
    public void YE12_a_loss_is_a_negative_result_and_the_result_line_is_a_debit()
    {
        // [SCENARIO] YE12: only E1 and E5 (salary 800.00, no income).
        var books = Givens([E1(), E5()]);

        var outcome = books.When(CloseYear());

        Assert.Equal(new YearClosed(Y2026, Dec31, "YE2026-12", Retained, -800.00m, 1, 1), Assert.Single(outcome.EventsOf<YearClosed>()));
        AssertEntry(new JournalEntry(Dec31, [L(Salaries, -800.00m, "ADMIN"), L(Retained, 800.00m)], "YE2026-12", Ye2026Description, closing: true), Assert.Single(outcome.Executed.JournalEntries));
    }

    [Fact]
    public void YE13_a_year_with_nothing_to_close_still_closes_without_an_entry_and_closes_december()
    {
        // [SCENARIO] YE13: only E1 (no income or expense).
        var books = Givens([E1()]);

        var outcome = books.When(CloseYear());

        Assert.True(outcome.Committed, Json(outcome.Errors));
        Assert.Equal(new YearClosed(Y2026, Dec31, null, Retained, 0m, 0, 1), Assert.Single(outcome.EventsOf<YearClosed>()));
        Assert.Empty(outcome.Executed.JournalEntries);
        Assert.Empty(books.ClosingJournal());
        Assert.Equal(Dec1, Assert.Single(outcome.EventsOf<PeriodClosed>()).Start);
        Assert.Equal(PeriodStatus.Closed, books.PeriodStatusOf(Dec1));
        Assert.Equal((YearEndStatus.Closed, (string?)null), (books.Status(Y2026), books.YearState(Y2026)!.DocumentNo));
    }

    [Fact]
    public void YE13_with_december_soft_closed_without_year_end_close_a_year_with_nothing_to_close_is_refused_as_YE22()
    {
        // [SCENARIO] YE13 / YE22 / decision 10: the handler checks the last period itself, entry or not.
        var books = Givens([E1()]);
        books.Given(new SoftClosePeriod(Id(), Dec1, ["revaluation.post"]));

        var outcome = books.When(CloseYear());

        var failure = Assert.Single(AssertBlocked(outcome, "last-period-postable", "period.reopen", YearEndErrors.LastPeriodSoftClosed));
        AssertError(failure, YearEndErrors.LastPeriodSoftClosed, "start", "last-period-postable", "period.reopen", Year2026(("period", "2026-12-01")));
        Assert.Equal(YearEndStatus.Open, books.Status(Y2026));
    }

    [Fact]
    public void YE14_one_account_with_two_slot_values_gives_two_lines_in_slot_order_and_no_zero_result_line()
    {
        // [SCENARIO] YE14: E1 plus 1000 +100.00 / 3100 −100.00 (SALES) and 3100 +100.00 (ADMIN) / 1000 −100.00.
        var books = Givens([E1(), Entry(D(6, 1), "J-1", new(Bank, 100.00m), new(OtherIncome, -100.00m, "SALES")), Entry(D(6, 2), "J-2", new(OtherIncome, 100.00m, "ADMIN"), new(Bank, -100.00m))]);

        var outcome = books.When(CloseYear());

        Assert.Equal(new YearClosed(Y2026, Dec31, "YE2026-12", Retained, 0m, 1, 1), Assert.Single(outcome.EventsOf<YearClosed>()));
        AssertEntry(new JournalEntry(Dec31, [L(OtherIncome, -100.00m, "ADMIN"), L(OtherIncome, 100.00m, "SALES")], "YE2026-12", Ye2026Description, closing: true), Assert.Single(outcome.Executed.JournalEntries));
    }

    [Fact]
    public void YE15_only_slot_values_are_carried_no_dimension_set_party_cost_object_or_tax_date()
    {
        // [SCENARIO] YE15: E7's revenue line also carries PROJ P1 (a dimension set) and party C; a 4000 line carries the cost
        // object production-order:PO-1 and a tax date. The closing lines are YE10's exactly.
        var set = DimensionSets.IdOf([new DimensionValueRef("DEPT", "SALES"), new DimensionValueRef("PROJ", "P1")]);
        var e3 = Entry(D(3, 20), "BILL-1", new(Purchases, 300.00m, "ADMIN", CostObject: new CostObjectRef("production-order", "PO-1"), TaxDate: D(3, 18)), new(Payables, -300.00m));
        var e7 = Entry(D(12, 10), "INV-3", new(Receivables, 620.00m, Party: C), new(Revenue, -500.00m, "SALES", SetId: set, Party: C), new(Vat, -120.00m));
        var books = Givens([E1(), E2(), e3, E4(), E5(), e7]);

        var outcome = books.When(CloseYear());

        AssertEntry(Ye2026(), Assert.Single(outcome.Executed.JournalEntries));
    }

    [Fact]
    public async Task YE15a_after_a_mid_year_remap_of_slot_1_every_stored_slot_key_is_closed_verbatim()
    {
        // [SCENARIO] YE15a: REGION (NORTH, SOUTH) becomes slot 1 and DEPT slot 2 on 1 Jul 2026; E2 was posted before (slot 1
        // SALES), E7 after (slot 1 NORTH, slot 2 SALES).
        var books = WithChart();
        books.Given(new CreateDimension(Id(), "REGION", "Region"), new CreateDimensionValue(Id(), "REGION", "NORTH", "North"), new CreateDimensionValue(Id(), "REGION", "SOUTH", "South"));
        books.Given(E1(), E2(), E3(), E4(), E5());
        books.Given(new SetGlobalDimensions(Id(), "REGION", "DEPT", null, null));
        books.Given(Entry(D(12, 10), "INV-3", new(Receivables, 620.00m, Party: C), new(Revenue, -500.00m, "NORTH", "SALES"), new(Vat, -120.00m)));
        books.Given(CloseMonths(11));
        books.Given(ResultAccount());

        var outcome = books.When(CloseYear());

        AssertEntry(
            new JournalEntry(
                Dec31,
                [L(Revenue, 500.00m, "NORTH", "SALES"), L(Revenue, 1000.00m, "SALES"), L(Purchases, -300.00m, "ADMIN"), L(Salaries, -800.00m, "ADMIN"), L(Retained, -400.00m)],
                "YE2026-12",
                Ye2026Description,
                closing: true),
            Assert.Single(outcome.Executed.JournalEntries));

        // Every (3000, slots) key of 2026 nets to 0, and so does each slot filter of a journal line query.
        Assert.DoesNotContain(books.LedgerBalances(Y2026, Dec31).Rows, r => r.Account == Revenue);
        foreach (var filter in new[] { new GlobalDimensionValue(1, "SALES"), new GlobalDimensionValue(1, "NORTH"), new GlobalDimensionValue(2, "SALES") })
        {
            var totals = await books.Kernel.Explainer().SummarizeJournalAsync(TestContexts.Default, new JournalLineQuery([Revenue], Y2026, Dec31, Dimensions: [filter]), TestContext.Current.CancellationToken);
            Assert.Equal(0m, totals.Where(t => t.Account == Revenue).Sum(t => t.Net));
            Assert.NotEmpty(totals); // the filter matched lines: the check is not vacuous
        }
    }

    [Fact]
    public void YE16_blocked_accounts_and_accounts_without_direct_posting_are_closed_too()
    {
        // [SCENARIO] YE16: a journal 1000 +50.00 / 3100 −50.00 (no dimensions) on 5 May; then 4100 blocked and 3100 set to no
        // direct posting.
        var books = Givens([E1(), E2(), E3(), E4(), E5(), E7(), Entry(D(5, 5), "J-1", new(Bank, 50.00m), new(OtherIncome, -50.00m))], resultAccount: true);
        books.Given(new UpdateAccount(Id(), Salaries, Blocked: true), new UpdateAccount(Id(), OtherIncome, DirectPosting: false));

        var outcome = books.When(CloseYear());

        Assert.True(outcome.Committed, Json(outcome.Errors));
        Assert.Equal(new YearClosed(Y2026, Dec31, "YE2026-12", Retained, 450.00m, 4, 1), Assert.Single(outcome.EventsOf<YearClosed>()));
        AssertEntry(
            new JournalEntry(
                Dec31,
                [L(Revenue, 1500.00m, "SALES"), L(OtherIncome, 50.00m), L(Purchases, -300.00m, "ADMIN"), L(Salaries, -800.00m, "ADMIN"), L(Retained, -450.00m)],
                "YE2026-12",
                Ye2026Description,
                closing: true),
            Assert.Single(outcome.Executed.JournalEntries));
    }

    [Fact]
    public void YE17_lines_of_other_years_are_outside_the_close()
    {
        // [SCENARIO] YE17: 2025 exists with E0 and is closed (YE2025-12); 2027 has 3000 −50.00 on 5 Jan.
        var books = WithChart(with2025: true);
        books.Given(Entry(D(6, 30, 2025), "E0", new(Bank, 100.00m), new(OtherIncome, -100.00m)));
        books.Given(CloseMonths(11, 2025));
        books.Given(ResultAccount());
        var close2025 = books.When(CloseYear(Y2025));
        Assert.True(close2025.Committed, Json(close2025.Errors));
        AssertEntry(new JournalEntry(new DateOnly(2025, 12, 31), [L(OtherIncome, 100.00m), L(Retained, -100.00m)], "YE2025-12", "Year-end close 2025-01-01–2025-12-31", closing: true), Assert.Single(close2025.Executed.JournalEntries));
        books.Given(E1(), E2(), E3(), E4(), E5(), E7(), Entry(D(1, 5, 2027), "J-27", new(Revenue, -50.00m), new(Bank, 50.00m)));
        books.Given(CloseMonths(11));

        var outcome = books.When(CloseYear());

        AssertEntry(Ye2026(), Assert.Single(outcome.Executed.JournalEntries));
    }

    [Fact]
    public void YE18_december_soft_closed_allowing_year_end_close_takes_the_entry_and_is_then_closed()
    {
        // [SCENARIO] YE18
        var books = Givens();
        books.Given(new SoftClosePeriod(Id(), Dec1, ["revaluation.post", "year-end.close"]));

        var outcome = books.When(CloseYear());

        Assert.True(outcome.Committed, Json(outcome.Errors));
        AssertEntry(Ye2026(), Assert.Single(outcome.Executed.JournalEntries));
        Assert.Equal(PeriodStatus.Closed, books.PeriodStatusOf(Dec1));
    }

    [Fact]
    public void YE19_the_close_reads_the_balances_at_execution_not_those_of_an_earlier_simulation()
    {
        // [SCENARIO] YE19: a person adds income account 3200 and posts 3200 −10.00 / 1000 +10.00 on 15 Dec after simulating.
        var books = Givens();
        var simulated = books.Kernel.Simulate(TestContexts.Default, CommandPlan.Of(CloseYear()));
        Assert.Equal(400.00m, Assert.Single(simulated.Events.Select(e => e.Event).OfType<YearClosed>()).Result);

        books.Given(Account(NewIncome, "New income", AccountCategory.Income), Entry(D(12, 15), "J-9", new(NewIncome, -10.00m), new(Bank, 10.00m)));
        var executed = books.Kernel.Execute(TestContexts.Default, CommandPlan.Of(CloseYear()));

        Assert.True(executed.Committed, Json(executed.Errors));
        Assert.Equal(new YearClosed(Y2026, Dec31, "YE2026-12", Retained, 410.00m, 4, 1), Assert.Single(executed.Events.Select(e => e.Event).OfType<YearClosed>()));
        AssertEntry(
            new JournalEntry(Dec31, [L(Revenue, 1500.00m, "SALES"), L(NewIncome, 10.00m), L(Purchases, -300.00m, "ADMIN"), L(Salaries, -800.00m, "ADMIN"), L(Retained, -410.00m)], "YE2026-12", Ye2026Description, closing: true),
            Assert.Single(executed.JournalEntries));
    }

    [Fact]
    public void YE10_retrying_the_same_command_id_returns_the_stored_result_and_posts_nothing_more()
    {
        // Idempotent retries (CLAUDE.md invariants): the same close sent twice commits once.
        var books = Givens();
        var close = CloseYear();
        var first = books.Kernel.Execute(TestContexts.Default, CommandPlan.Of(close));
        Assert.True(first.Committed, Json(first.Errors));
        var journal = books.Kernel.Journal.Count;

        var again = books.Kernel.Execute(TestContexts.Default, CommandPlan.Of(close));

        Assert.True(again.Duplicate);
        Assert.Equal(journal, books.Kernel.Journal.Count);
        Assert.Single(books.ClosingJournal());
        Assert.Equal(1, books.YearState(Y2026)!.Closes);
    }

    [Fact]
    public void YE10_replaying_the_log_rebuilds_the_year_end_state_and_the_closing_mark()
    {
        // YE106 on one close: replay gives the same streams and the same closing entry.
        var books = Closed();

        var replayed = books.Kernel.Replay();

        Assert.Equal(
            Json(books.Kernel.Streams().OrderBy(s => s.Key.ToString(), StringComparer.Ordinal).Select(s => new { k = s.Key.ToString(), s.Value.State })),
            Json(replayed.Streams().OrderBy(s => s.Key.ToString(), StringComparer.Ordinal).Select(s => new { k = s.Key.ToString(), s.Value.State })));
        Assert.Equal(YearEndStatus.Closed, replayed.State<YearEndState>(Year2026)!.Status);
        Assert.True(Assert.Single(replayed.Journal, e => e.Entry.DocumentNo == "YE2026-12").Entry.Closing);
    }
}
