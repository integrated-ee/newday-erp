using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Ledger.Tests.YearEnd.YearEndBooks;

namespace NewDay.Modules.Ledger.Tests.YearEnd;

/// <summary>
/// Issue #813 with the real year-end commands (the orchestrator's scenarios on #813): <c>year-end.reopen</c> and
/// <c>year-end.hard-close</c> are declared person-only and keep their code <c>year-end.person-only</c> and rule
/// <c>person-only</c>; <c>year-end.close</c> is not declared (an agent may still close the year, YE29). The check comes
/// after step-up (hard-close: a person without a recent sign-in is told to sign in again) and before the hooks (an agent
/// gets the person-only refusal even for a year the handler would refuse for another reason). Only the code and rule of
/// a refusal are asserted here (see the open question on the field and arguments of <c>year-end.person-only</c>). Each
/// outcome is simulated and executed and both must agree (<see cref="YearEndBooks.When"/>). Times come from the books'
/// fixed clock.
/// </summary>
public sealed class YearEndPersonOnlyTests
{
    private static CommandContext SignedInAgo(YearEndBooks books, TimeSpan ago) => TestContexts.SignedIn(books.Kernel.UtcNow - ago);

    private static void AssertRefused(YeOutcome outcome, string code, string rule)
    {
        Assert.False(outcome.Committed);
        var error = Assert.Single(outcome.Errors);
        Assert.Equal((code, rule), (error.Code, error.Rule));
        Assert.Empty(outcome.Simulated.Events);
    }

    [Fact]
    public void A_person_without_a_sign_in_time_cannot_reopen_the_year()
    {
        // [SCENARIO] The hole of #813: a schedule or a follow-up runs as a person whose sign-in time is not known.
        var books = Closed();

        var outcome = books.When(ReopenYear(), TestContexts.Default);

        AssertRefused(outcome, YearEndErrors.PersonOnly, "person-only");
        Assert.Equal(YearEndStatus.Closed, books.Status(Y2026));
    }

    [Theory]
    [InlineData(ActorKind.Agent)]
    [InlineData(ActorKind.Plugin)]
    [InlineData(ActorKind.System)]
    public void Anyone_but_a_person_is_refused_reopening_even_with_a_sign_in_time(ActorKind kind)
    {
        var books = Closed();
        var context = (kind == ActorKind.Agent ? TestContexts.AgentForUser : TestContexts.Default with { Actor = new Actor("test-" + kind, kind), OnBehalfOf = null })
            with { SignedInAt = books.Kernel.UtcNow };

        var outcome = books.When(ReopenYear(), context);

        AssertRefused(outcome, YearEndErrors.PersonOnly, "person-only");
        Assert.Equal(YearEndStatus.Closed, books.Status(Y2026));
    }

    [Fact]
    public void A_person_signed_in_hours_ago_reopens_the_year()
    {
        // [SCENARIO] The positive case: "signed in now" has no window for a command that is not also step-up.
        var books = Closed();

        var outcome = books.When(ReopenYear(), SignedInAgo(books, TimeSpan.FromHours(3)));

        Assert.True(outcome.Committed, Json(outcome.Errors));
        Assert.Equal(YearEndStatus.Open, books.Status(Y2026));
    }

    [Fact]
    public void An_agent_reopening_a_year_that_was_never_closed_is_refused_person_only_before_the_handler_looks_at_the_year()
    {
        // The check comes before the hooks: the handler would refuse 2027 (never closed) with its own code.
        var books = Closed();

        var outcome = books.When(ReopenYear(Y2027), TestContexts.AgentForUser with { SignedInAt = books.Kernel.UtcNow });

        AssertRefused(outcome, YearEndErrors.PersonOnly, "person-only");
    }

    [Fact]
    public void Hard_closing_without_a_sign_in_time_asks_for_a_recent_sign_in_first()
    {
        // The check comes after step-up: hard-close is both.
        var books = Closed();

        var outcome = books.When(HardCloseYear(), TestContexts.Default);

        AssertRefused(outcome, KernelErrorCodes.RecentSignInRequired, "recent-sign-in");
        Assert.Equal(YearEndStatus.Closed, books.Status(Y2026));
    }

    [Theory]
    [InlineData(ActorKind.Agent)]
    [InlineData(ActorKind.Plugin)]
    [InlineData(ActorKind.System)]
    public void Anyone_but_a_person_is_refused_hard_closing_with_person_only(ActorKind kind)
    {
        var books = Closed();
        var context = (kind == ActorKind.Agent ? TestContexts.AgentForUser : TestContexts.Default with { Actor = new Actor("test-" + kind, kind), OnBehalfOf = null })
            with { SignedInAt = books.Kernel.UtcNow };

        var outcome = books.When(HardCloseYear(), context);

        AssertRefused(outcome, YearEndErrors.PersonOnly, "person-only");
        Assert.Equal(YearEndStatus.Closed, books.Status(Y2026));
    }

    [Fact]
    public void A_person_signed_in_two_minutes_ago_hard_closes_the_year()
    {
        var books = Closed();

        var outcome = books.When(HardCloseYear(), SignedInAgo(books, TimeSpan.FromMinutes(2)));

        Assert.True(outcome.Committed, Json(outcome.Errors));
        Assert.Equal(YearEndStatus.HardClosed, books.Status(Y2026));
    }

    [Fact]
    public void An_agent_without_a_sign_in_time_still_closes_the_year()
    {
        // year-end.close is not declared (orchestrator, #813; decision 15 of the year-end spec).
        var books = Givens();

        var outcome = books.When(CloseYear(), TestContexts.AgentForUser);

        Assert.True(outcome.Committed, Json(outcome.Errors));
        Assert.Equal(YearEndStatus.Closed, books.Status(Y2026));
    }
}
