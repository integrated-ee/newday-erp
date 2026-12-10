using NewDay.Kernel;
using static NewDay.Modules.Ledger.Tests.LedgerTestData;

namespace NewDay.Modules.Ledger.Tests;

/// <summary>
/// Spec month-end §2, G11–G16: a journal can reverse itself on a later date in the same command, and
/// <c>journal.reverse</c> (the compensating command) leaves a journal's net effect on every account at zero.
/// </summary>
public sealed class ReversingJournalTests
{
    [Fact]
    public void G11_an_accrual_with_reverseOn_posts_its_reversal_on_that_date_under_the_same_number()
    {
        // [SCENARIO] G11
        var result = WithPack()
            .When(RentAccrual(reverseOn: Dec1))
            .ThenLines((Expenses, 500.00m), (Loans, -500.00m), (Expenses, -500.00m), (Loans, 500.00m))
            .ThenNumbers("GJ-1")
            .ThenLedgerBalances();

        var entries = result.Executed.JournalEntries;
        Assert.Equal(2, entries.Count);
        Assert.Equal((Nov30, "GJ-1"), (entries[0].PostingDate, entries[0].DocumentNo));
        Assert.Equal((Dec1, "GJ-1"), (entries[1].PostingDate, entries[1].DocumentNo));
        Assert.Equal(Dec1, Assert.Single(EventsOf<JournalPosted>(result.Executed)).ReverseOn);
        Assert.Equal(500.00m, BalanceOn(result.Kernel, Expenses, Nov30));
        Assert.Equal(0m, BalanceOn(result.Kernel, Expenses, Dec1));
    }

    [Theory]
    [InlineData(30)]
    [InlineData(29)]
    public void G12_a_reversal_date_not_after_the_posting_date_is_refused(int day) =>
        WithPack()
            .When(RentAccrual(reverseOn: Nov(day)))
            .ThenRefused(LedgerErrors.ReverseDateInvalid, "reverseOn");

    [Fact]
    public void G13_a_reversal_date_in_a_closed_period_refuses_the_whole_journal()
    {
        // [SCENARIO] G13: nothing is posted on 30 Nov either, and no number is drawn.
        var result = WithPack()
            .GivenExecuted(new ClosePeriod(Id(), Dec1))
            .When(RentAccrual(reverseOn: Dec1))
            .ThenRefused(PeriodErrorCodes.Closed, "reverseOn");

        Assert.Equal(0, result.Kernel.LastSequence(Company, LedgerNumberSeries.Journal));
        Assert.Equal(0m, Balance(result.Kernel, Expenses));
    }

    [Fact]
    public void G14_reversing_GJ_1_negates_its_entry_on_the_given_date()
    {
        // [SCENARIO] G14
        var accrual = RentAccrual();
        var result = WithPack()
            .GivenExecuted(accrual)
            .When(new ReverseJournal(Id(), "GJ-1", Nov30))
            .ThenEventsIn(LedgerStreams.Journal(Company, "GJ-1"), new JournalReversed("GJ-1", Nov30))
            .ThenLines((Expenses, -500.00m), (Loans, 500.00m))
            .ThenNumbers()
            .ThenLedgerBalances();

        var entry = Assert.Single(result.Executed.JournalEntries);
        Assert.Equal((Nov30, "GJ-1"), (entry.PostingDate, entry.DocumentNo));
        Assert.Equal((0m, 0m), (Balance(result.Kernel, Expenses), Balance(result.Kernel, Loans)));
        Assert.Equal(
            Json(new JournalState(new JournalPosted("GJ-1", Nov30, "November rent accrual", accrual.Lines, null, null), Nov30)),
            Json(result.Kernel.State<JournalState>(LedgerStreams.Journal(Company, "GJ-1"))));
    }

    [Fact]
    public void G14_a_reversal_on_a_later_date_posts_on_that_date()
    {
        var result = WithPack()
            .GivenExecuted(RentAccrual())
            .When(new ReverseJournal(Id(), "GJ-1", Dec(7)));

        Assert.Equal(Dec(7), Assert.Single(result.Executed.JournalEntries).PostingDate);
        Assert.Equal(500.00m, BalanceOn(result.Kernel, Expenses, Dec(6)));
        Assert.Equal(0m, BalanceOn(result.Kernel, Expenses, Dec(7)));
    }

    [Fact]
    public void G15_a_journal_is_reversed_once() =>
        WithPack()
            .GivenExecuted(RentAccrual(), new ReverseJournal(Id(), "GJ-1", Nov30))
            .When(new ReverseJournal(Id(), "GJ-1", Dec1))
            .ThenRefused(LedgerErrors.AlreadyReversed, "journalNo");

    [Fact]
    public void G15_an_unknown_journal_is_refused()
    {
        var result = WithPack()
            .GivenExecuted(RentAccrual())
            .When(new ReverseJournal(Id(), "GJ-9", Nov30))
            .ThenRefused(LedgerErrors.JournalNotFound, "journalNo");

        Assert.Equal("GJ-9", Error(result, LedgerErrors.JournalNotFound).Args?["no"]);
    }

    [Fact]
    public void G15_a_reversal_before_the_journal_is_refused() =>
        WithPack()
            .GivenExecuted(RentAccrual())
            .When(new ReverseJournal(Id(), "GJ-1", Nov(29)))
            .ThenRefused(LedgerErrors.ReverseBeforePosting, "postingDate");

    [Fact]
    public void G15_a_reversal_in_a_closed_period_is_refused() =>
        WithPack()
            .GivenExecuted(RentAccrual(postingDate: Oct(15)), new ClosePeriod(Id(), Oct(1)))
            .When(new ReverseJournal(Id(), "GJ-1", Oct(20)))
            .ThenRefused(PeriodErrorCodes.Closed, "postingDate");

    [Fact]
    public void G16_reversing_a_self_reversing_journal_undoes_both_of_its_entries()
    {
        // [SCENARIO] G16: the original is negated on 30 Nov and the automatic reversal on 1 Dec.
        var result = WithPack()
            .GivenExecuted(RentAccrual(reverseOn: Dec1))
            .When(new ReverseJournal(Id(), "GJ-1", Nov30))
            .ThenLines((Expenses, -500.00m), (Loans, 500.00m), (Expenses, 500.00m), (Loans, -500.00m))
            .ThenLedgerBalances();

        var entries = result.Executed.JournalEntries;
        Assert.Equal(new[] { Nov30, Dec1 }, entries.Select(e => e.PostingDate).ToArray());
        Assert.All(entries, e => Assert.Equal("GJ-1", e.DocumentNo));

        var all = Entries(result.Kernel, "GJ-1");
        Assert.Equal(4, all.Length);
        foreach (var account in new[] { Expenses, Loans })
        {
            Assert.Equal(0m, all.SelectMany(e => e.Lines).Where(l => l.Account == account).Sum(l => l.Amount.Amount));
            Assert.Equal(0m, BalanceOn(result.Kernel, account, Nov30));
            Assert.Equal(0m, BalanceOn(result.Kernel, account, Dec1));
        }
    }
}
