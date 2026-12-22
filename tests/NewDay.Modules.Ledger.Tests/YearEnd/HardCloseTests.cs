using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Ledger.Tests.YearEnd.YearEndBooks;

namespace NewDay.Modules.Ledger.Tests.YearEnd;

/// <summary>
/// docs/specs/year-end-close.md §6 (increment B), YE60–YE62, decision 14: <c>year-end.hard-close</c> (person only, a reason,
/// a sign-in within 15 minutes) makes a closed year final; neither the year nor its periods reopen; later corrections post
/// in the current year.
/// </summary>
public sealed class HardCloseTests
{
    private const string Reason = "Annual report approved";

    private static CommandContext SignedInAgo(YearEndBooks books, TimeSpan ago) => TestContexts.SignedIn(books.Kernel.UtcNow - ago);

    [Fact]
    public void YE60_a_person_signed_in_two_minutes_ago_hard_closes_the_year_and_nothing_reopens_it()
    {
        // [SCENARIO] YE60
        var books = Closed();

        var outcome = books.When(HardCloseYear(reason: Reason), SignedInAgo(books, TimeSpan.FromMinutes(2)));

        Assert.True(outcome.Committed, Json(outcome.Errors));
        Assert.Equal(new[] { "year-end.hard-close" }, outcome.StepNames);
        Assert.Equal(new YearHardClosed(Y2026, Dec31, Reason), Assert.Single(outcome.Events));
        Assert.Equal(LedgerStreams.YearEnd(Company, Y2026), Assert.Single(outcome.Executed.Events).Stream);
        Assert.Empty(outcome.Executed.JournalEntries);
        Assert.Equal(YearEndStatus.HardClosed, books.Status(Y2026));

        AssertError(Assert.Single(books.When(ReopenYear()).Errors), YearEndErrors.YearHardClosed, "start", "year-not-hard-closed", null, Year2026());
        var periodReopen = Assert.Single(books.When(Reopen(12)).Errors, e => e.Code == YearEndErrors.YearHardClosed);
        Assert.Equal("start", periodReopen.Field);
        Assert.Equal(PeriodStatus.Closed, books.PeriodStatusOf(Dec1));
    }

    [Fact]
    public void YE61_hard_closing_an_open_year_is_not_closed()
    {
        // [SCENARIO] YE61: Givens (open).
        var books = Givens();

        var outcome = books.When(HardCloseYear(), SignedInAgo(books, TimeSpan.FromMinutes(2)));

        AssertError(Assert.Single(outcome.Errors), YearEndErrors.NotClosed, "start", "year-closed", "year-end.close", Year2026());
    }

    [Fact]
    public void YE61_hard_closing_twice_is_year_hard_closed()
    {
        var books = Closed();
        books.GivenAs(SignedInAgo(books, TimeSpan.FromMinutes(2)), HardCloseYear());

        var outcome = books.When(HardCloseYear(), SignedInAgo(books, TimeSpan.FromMinutes(2)));

        Assert.Equal(YearEndErrors.YearHardClosed, Assert.Single(outcome.Errors).Code);
    }

    [Fact]
    public void YE61_a_previous_year_closed_but_not_hard_closed_blocks_the_hard_close()
    {
        // [SCENARIO] YE61: YE10 with 2025 closed but not hard-closed.
        var books = WithChart(with2025: true);
        books.Given([.. CloseMonths(11, 2025), ResultAccount(), CloseYear(Y2025)]);
        books.Given(E1(), E2(), E3(), E4(), E5(), E7(), Close(1), Close(2), Close(3), Close(4), Close(5), Close(6), Close(7), Close(8), Close(9), Close(10), Close(11));
        books.Given(CloseYear());

        var outcome = books.When(HardCloseYear(), SignedInAgo(books, TimeSpan.FromMinutes(2)));

        var error = Assert.Single(outcome.Errors);
        AssertError(error, YearEndErrors.PreviousYearNotHardClosed, "start", "previous-year-hard-closed", "year-end.hard-close", Year2026(("previous", "2025-01-01")));

        // Once 2025 is hard-closed, 2026 may follow.
        books.GivenAs(SignedInAgo(books, TimeSpan.FromMinutes(2)), HardCloseYear(Y2025));
        Assert.True(books.When(HardCloseYear(), SignedInAgo(books, TimeSpan.FromMinutes(2))).Committed);
    }

    [Theory]
    [InlineData(120)]
    [InlineData(16)]
    public void YE61_a_sign_in_older_than_15_minutes_is_refused_recent_sign_in_required(int minutesAgo)
    {
        // [SCENARIO] YE61: signed in 2 hours ago.
        var books = Closed();

        var outcome = books.When(HardCloseYear(), SignedInAgo(books, TimeSpan.FromMinutes(minutesAgo)));

        Assert.Contains(outcome.Errors, e => e.Code == KernelErrorCodes.RecentSignInRequired);
        Assert.Equal(YearEndStatus.Closed, books.Status(Y2026));
    }

    [Fact]
    public void YE61_a_person_without_a_known_sign_in_time_is_refused_recent_sign_in_required()
    {
        var books = Closed();

        // TestContexts.Default: the person without a sign-in time (the books' default person has one, #813).
        var outcome = books.When(HardCloseYear(), TestContexts.Default);

        Assert.Contains(outcome.Errors, e => e.Code == KernelErrorCodes.RecentSignInRequired);
    }

    [Fact]
    public void YE61_an_agent_is_refused_person_only()
    {
        // [SCENARIO] YE61: an agent.
        var books = Closed();

        var outcome = books.When(HardCloseYear(), TestContexts.AgentForUser);

        // The kernel's person-only refusal (#813) carries no args, so only code, field, rule and suggestion are asserted.
        var error = Assert.Single(outcome.Errors, e => e.Code == YearEndErrors.PersonOnly);
        Assert.Equal((YearEndErrors.PersonOnly, "start", "person-only", (string?)null), (error.Code, error.Field, error.Rule, error.Suggestion?.Command));
        Assert.Equal(YearEndStatus.Closed, books.Status(Y2026));
    }

    [Fact]
    public void YE61_without_a_reason_the_hard_close_is_refused_reason_required()
    {
        var books = Closed();

        // [SCENARIO] YE61 / YE55 "Without a reason": refused on execute; the simulation shows it as a warning.
        _ = books.WhenWithoutReason(HardCloseYear(reason: null), TestContexts.WithoutReason(SignedInAgo(books, TimeSpan.FromMinutes(2))));

        Assert.Equal(YearEndStatus.Closed, books.Status(Y2026));
    }

    [Fact]
    public void YE62_a_prior_period_correction_after_the_hard_close_posts_in_2027_and_leaves_2026_unchanged()
    {
        // [SCENARIO] YE62: journal.post 15 Mar 2027: 2950 +50.00 / 2100 −50.00.
        var books = Closed();
        books.GivenAs(SignedInAgo(books, TimeSpan.FromMinutes(2)), HardCloseYear());
        var before = books.LedgerBalances(Y2026, Dec31);

        var outcome = books.When(new PostJournal(Id(), D(3, 15, 2027), "Prior-period correction", [new JournalLineInput(Retained, 50.00m), new JournalLineInput(Payables, -50.00m)]));

        Assert.True(outcome.Committed, Json(outcome.Errors));
        Assert.Equal(D(3, 15, 2027), Assert.Single(outcome.Executed.JournalEntries).PostingDate);
        Assert.Equal(before, books.LedgerBalances(Y2026, Dec31));
        Assert.Equal(-350.00m, books.Balance(Retained, D(3, 15, 2027)));
    }
}
