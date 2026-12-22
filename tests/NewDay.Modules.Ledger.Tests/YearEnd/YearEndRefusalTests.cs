using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using static NewDay.Modules.Ledger.Tests.YearEnd.YearEndBooks;

namespace NewDay.Modules.Ledger.Tests.YearEnd;

/// <summary>
/// docs/specs/year-end-close.md §3 (increment B): the refusals of <c>year-end.close</c> (YE20–YE22, YE25–YE28, decision 11),
/// the in-process halves of YE29 and YE30, and the validator on <c>company.open-fiscal-year</c> (YE33). Each refusal writes
/// nothing, simulate included (checked by <see cref="YearEndBooks.When"/>). YE23 and YE34 (cost.pending) are in the
/// inventory tests, YE24 (VAT warning) in the tax return tests, YE29's 403 and YE30's REST and MCP refusals in the host
/// tests, YE31 and YE32 in <see cref="YearEndPostgresTests"/>.
/// </summary>
public sealed class YearEndRefusalTests
{
    [Fact]
    public void YE20_open_and_soft_closed_earlier_periods_are_one_failure_naming_the_first()
    {
        // [SCENARIO] YE20: November open and October soft-closed.
        var books = Givens(closeThrough: 9);
        books.Given(new SoftClosePeriod(Id(), MonthStart(10), ["revaluation.post"]));

        var outcome = books.When(CloseYear());

        var failure = Assert.Single(AssertBlocked(outcome, "earlier-periods-closed", "period.close", YearEndErrors.PeriodsNotClosed));
        AssertError(failure, YearEndErrors.PeriodsNotClosed, "start", "earlier-periods-closed", "period.close", Year2026(("count", "2"), ("first", "2026-10-01")));
        Assert.Equal(YearEndStatus.Open, books.Status(Y2026));
        Assert.Empty(books.ClosingJournal());
    }

    [Fact]
    public void YE20_the_blocked_error_carries_the_failures_rule_and_suggestion_and_the_failures_follow_with_their_own_texts()
    {
        // decision 11: the first failure's rule and suggestion are on the blocked error; errors[1] has its own message.
        var outcome = Givens(closeThrough: 9).When(CloseYear());

        var failure = Assert.Single(AssertBlocked(outcome, "earlier-periods-closed", "period.close", YearEndErrors.PeriodsNotClosed));
        Assert.Equal(("2", "2026-10-01"), (failure.Args!["count"], failure.Args["first"]));
        Assert.False(string.IsNullOrWhiteSpace(outcome.Errors[0].Message));
        Assert.NotEqual(outcome.Errors[0].Message, failure.Message);
    }

    [Fact]
    public void YE21_all_twelve_periods_closed_refuses_with_last_period_closed()
    {
        // [SCENARIO] YE21
        var books = Givens(closeThrough: 12);

        var outcome = books.When(CloseYear());

        var failure = Assert.Single(AssertBlocked(outcome, "last-period-postable", "period.reopen", YearEndErrors.LastPeriodClosed));
        AssertError(failure, YearEndErrors.LastPeriodClosed, "start", "last-period-postable", "period.reopen", Year2026(("period", "2026-12-01")));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void YE22_december_soft_closed_allowing_only_revaluation_refuses_with_or_without_anything_to_close(bool withEntries)
    {
        // [SCENARIO] YE22, and YE13's "the same with or without anything to close".
        var books = withEntries ? Givens() : Givens([E1()]);
        books.Given(new SoftClosePeriod(Id(), Dec1, ["revaluation.post"]));

        var outcome = books.When(CloseYear());

        var failure = Assert.Single(AssertBlocked(outcome, "last-period-postable", "period.reopen", YearEndErrors.LastPeriodSoftClosed));
        AssertError(failure, YearEndErrors.LastPeriodSoftClosed, "start", "last-period-postable", "period.reopen", Year2026(("period", "2026-12-01")));
        Assert.Equal(PeriodStatus.SoftClosed, books.PeriodStatusOf(Dec1));
    }

    [Fact]
    public void YE25_without_a_result_account_the_close_is_blocked_by_no_result_account()
    {
        // [SCENARIO] YE25, first half.
        var books = Givens(resultAccount: false);

        var outcome = books.When(CloseYear());

        var failure = Assert.Single(AssertBlocked(outcome, "result-account-set", "ledger-setup.set", YearEndErrors.NoResultAccount));
        AssertError(failure, YearEndErrors.NoResultAccount, "start", "result-account-set", "ledger-setup.set", Year2026());
    }

    [Fact]
    public void YE25_a_cleared_result_account_is_the_same_as_none()
    {
        var books = Givens();
        books.Given(ResultAccount(""));

        var outcome = books.When(CloseYear());

        Assert.Single(AssertBlocked(outcome, "result-account-set", "ledger-setup.set", YearEndErrors.NoResultAccount));
    }

    [Fact]
    public void YE25_a_blocked_result_account_is_blocked_by_finances_account_blocked()
    {
        // [SCENARIO] YE25, second half: 2950 blocked after it was set.
        var books = Givens();
        books.Given(new UpdateAccount(Id(), Retained, Blocked: true));

        var outcome = books.When(CloseYear());

        Assert.False(outcome.Committed);
        Assert.Equal(YearEndErrors.CloseBlocked, outcome.Errors[0].Code);
        Assert.Equal("1", outcome.Errors[0].Args!["count"]);
        Assert.Equal(FinanceErrors.AccountBlocked, outcome.Errors[0].Args!["blockers"]);
        var failure = Assert.Single(outcome.Errors.Skip(1));
        Assert.Equal(FinanceErrors.AccountBlocked, failure.Code);
        Assert.Equal(Retained, failure.Args!["account"]);
    }

    [Fact]
    public void YE25_a_result_account_whose_category_changed_away_from_equity_is_refused_not_equity()
    {
        // decision 2 / Model step 3.4: the category is checked when the close decides, not only when the setup is saved.
        var books = Givens();
        books.Given(new UpdateAccount(Id(), Retained, Category: AccountCategory.Liability));

        var outcome = books.When(CloseYear());

        Assert.False(outcome.Committed);
        Assert.Equal(YearEndErrors.CloseBlocked, outcome.Errors[0].Code);
        var failure = Assert.Single(outcome.Errors.Skip(1));
        Assert.Equal((YearEndErrors.ResultAccountNotEquity, Retained, "liability"), (failure.Code, failure.Args!["account"], failure.Args["category"]));
    }

    [Theory]
    [InlineData("2026-02-01")]
    [InlineData("2030-01-01")]
    [InlineData("2026-12-31")]
    public void YE26_a_start_that_is_not_the_first_day_of_a_fiscal_year_is_year_not_found_alone(string start)
    {
        // [SCENARIO] YE26: args start only (no from, to); suggestion company.open-fiscal-year.
        var outcome = Givens().When(CloseYear(DateOnly.Parse(start, System.Globalization.CultureInfo.InvariantCulture)));

        var error = Assert.Single(outcome.Errors);
        AssertError(error, YearEndErrors.YearNotFound, "start", "fiscal-year-exists", "company.open-fiscal-year", ("start", start));
    }

    [Fact]
    public void YE26_year_not_found_stops_at_once_even_with_other_failures()
    {
        // decision 11: the year must exist; nothing else is collected (here no result account and November open).
        var outcome = Givens(closeThrough: 10, resultAccount: false).When(CloseYear(new DateOnly(2026, 2, 1)));

        Assert.Equal(YearEndErrors.YearNotFound, Assert.Single(outcome.Errors).Code);
    }

    [Fact]
    public void YE27_closing_a_closed_year_again_is_already_closed_alone()
    {
        // [SCENARIO] YE27
        // The closed year's December is closed (the close closed it) and the result account is cleared afterwards, so the
        // collected checks would find last-period-closed and no-result-account; already-closed comes alone, before them.
        // (A period of the closed year cannot be reopened to make the point: YE41 refuses it.)
        var books = Closed();
        books.Given(ResultAccount(""));
        Assert.Equal(PeriodStatus.Closed, books.PeriodStatusOf(D(12, 1)));

        var outcome = books.When(CloseYear());

        var error = Assert.Single(outcome.Errors);
        AssertError(error, YearEndErrors.AlreadyClosed, "start", "year-open", "year-end.reopen", Year2026());
    }

    [Fact]
    public void YE27_closing_a_hard_closed_year_is_year_hard_closed_alone()
    {
        // [SCENARIO] YE27 after YE60.
        var books = Closed();
        books.GivenAs(TestContexts.SignedIn(books.Kernel.UtcNow.AddMinutes(-2)), HardCloseYear());

        var outcome = books.When(CloseYear());

        var error = Assert.Single(outcome.Errors);
        AssertError(error, YearEndErrors.YearHardClosed, "start", "year-not-hard-closed", null, Year2026());
    }

    [Fact]
    public void YE28_an_open_previous_year_blocks_the_close_naming_it()
    {
        // [SCENARIO] YE28: fiscal year 2025 open (its periods closed).
        var books = WithChart(with2025: true);
        books.Given(CloseMonths(12, 2025));
        books.Given(E1(), E2(), E3(), E4(), E5(), E7());
        books.Given(CloseMonths(11));
        books.Given(ResultAccount());

        var outcome = books.When(CloseYear());

        var failure = Assert.Single(AssertBlocked(outcome, "previous-year-closed", "year-end.close", YearEndErrors.PreviousYearOpen));
        AssertError(failure, YearEndErrors.PreviousYearOpen, "start", "previous-year-closed", "year-end.close", Year2026(("previous", "2025-01-01")));
    }

    [Fact]
    public void YE28_a_closed_previous_year_does_not_block()
    {
        var books = WithChart(with2025: true);
        books.Given([.. CloseMonths(11, 2025), ResultAccount()]);
        books.Given(CloseYear(Y2025));
        books.Given(E1(), E2(), E3(), E4(), E5(), E7());
        books.Given(CloseMonths(11));

        var outcome = books.When(CloseYear());

        Assert.True(outcome.Committed, Json(outcome.Errors));
    }

    [Fact]
    public void YE29_an_agent_may_close_the_year()
    {
        // decision 15: year-end.close may be run by agents (the policy engine may still ask for approval).
        var outcome = Givens().When(CloseYear(), TestContexts.AgentForUser);

        Assert.True(outcome.Committed, Json(outcome.Errors));
    }

    [Fact]
    public void YE29_an_agent_reopening_the_year_is_refused_person_only()
    {
        // [SCENARIO] YE29, second half.
        var books = Closed();

        var outcome = books.When(ReopenYear(), TestContexts.AgentForUser);

        // The kernel's person-only refusal (#813) carries no args, so only code, field, rule and suggestion are asserted.
        var error = Assert.Single(outcome.Errors, e => e.Code == YearEndErrors.PersonOnly);
        Assert.Equal((YearEndErrors.PersonOnly, "start", "person-only", (string?)null), (error.Code, error.Field, error.Rule, error.Suggestion?.Command));
        Assert.Equal(YearEndStatus.Closed, books.Status(Y2026));
    }

    [Fact]
    public void YE30_reverse_closing_sent_in_process_by_a_person_after_a_close_finds_nothing_to_reverse()
    {
        // [SCENARIO] YE30, in process: pendingReversal is false after every commit.
        var books = Closed();
        Assert.False(books.YearState(Y2026)!.PendingReversal);

        var outcome = books.When(new ReverseYearEndClosing(Id(), Y2026));

        var error = Assert.Single(outcome.Errors);
        AssertError(error, YearEndErrors.NothingToReverse, "start", "reversal-pending", null, Year2026());
        Assert.Single(books.ClosingJournal());
    }

    [Fact]
    public void YE30_reverse_closing_after_a_full_reopen_also_finds_nothing_to_reverse()
    {
        var books = Closed();
        books.Given(ReopenYear());

        var outcome = books.When(new ReverseYearEndClosing(Id(), Y2026));

        Assert.Equal(YearEndErrors.NothingToReverse, Assert.Single(outcome.Errors).Code);
        Assert.Equal(2, books.ClosingJournal().Length); // the close and its one reversal, nothing more
    }

    [Fact]
    public void YE30_reverse_closing_is_marked_internal()
    {
        Assert.True(InternalCommandAttribute.IsOn(typeof(ReverseYearEndClosing)));
        Assert.False(InternalCommandAttribute.IsOn(typeof(CloseFiscalYear)));
        Assert.False(InternalCommandAttribute.IsOn(typeof(ReopenFiscalYear)));
        Assert.False(InternalCommandAttribute.IsOn(typeof(HardCloseFiscalYear)));
    }

    [Fact]
    public void YE33_opening_a_year_before_a_closed_year_is_refused_later_year_closed()
    {
        // [SCENARIO] YE33: 2026 closed; no 2025.
        var books = Closed();

        var outcome = books.When(new OpenFiscalYear(Id(), Y2025));

        var error = Assert.Single(outcome.Errors, e => e.Code == YearEndErrors.LaterYearClosed);
        // from / to name the new year being opened (erratum YEE25, ruling 1); next is the closed later year.
        AssertError(error, YearEndErrors.LaterYearClosed, "start", "later-year-open", "year-end.reopen", ("from", "2025-01-01"), ("to", "2025-12-31"), ("next", "2026-01-01"));
        Assert.Null(books.Kernel.State<PeriodCalendar>(Periods.Calendar(Company))!.Find(new DateOnly(2025, 6, 1)));
    }

    [Fact]
    public void YE33_with_2026_open_the_earlier_year_opens_as_today()
    {
        // [SCENARIO] YE33, second half.
        var books = Givens();

        var outcome = books.When(new OpenFiscalYear(Id(), Y2025));

        Assert.True(outcome.Committed, Json(outcome.Errors));
        Assert.NotNull(books.Kernel.State<PeriodCalendar>(Periods.Calendar(Company))!.Find(new DateOnly(2025, 6, 1)));
    }

    [Fact]
    public void YE33_opening_a_year_before_a_hard_closed_year_is_refused_too()
    {
        var books = Closed();
        books.GivenAs(TestContexts.SignedIn(books.Kernel.UtcNow.AddMinutes(-2)), HardCloseYear());

        var outcome = books.When(new OpenFiscalYear(Id(), Y2025));

        Assert.Contains(outcome.Errors, e => e.Code == YearEndErrors.LaterYearClosed && e.Field == "start");
    }

    [Fact]
    public void YE33_opening_the_year_after_a_closed_year_is_allowed()
    {
        // Only the year *after* the new one is checked: opening 2028 after a closed 2026 (2027 open) is fine.
        var books = Closed();

        var outcome = books.When(new OpenFiscalYear(Id(), new DateOnly(2028, 1, 1)));

        Assert.True(outcome.Committed, Json(outcome.Errors));
    }
}
