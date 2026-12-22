using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Ledger.Tests.YearEnd.YearEndBooks;

namespace NewDay.Modules.Ledger.Tests.YearEnd;

/// <summary>
/// docs/specs/year-end-close.md YE31 and YE32 (increment B) on PostgreSQL (needs Docker), each round on a fresh database:
/// a close racing a December posting never misses it (decision 18's phase 2 under the exclusive calendar lock), and a close of
/// 2027 racing a reopen of 2026 never both commit and never deadlock (both lock the two year-end streams in key order).
/// </summary>
public sealed class YearEndPostgresTests(LedgerPostgres postgres) : IClassFixture<LedgerPostgres>
{
    private const int Rounds = 6;

    private static readonly TimeSpan RoundTimeout = TimeSpan.FromSeconds(60);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<PostgresKernel> KernelAsync() =>
        await PostgresKernel.CreateAsync(await postgres.CreateDatabaseAsync(), YearEndBooks.Modules(), cancellationToken: Ct);

    private static async Task GivenAsync(IKernel kernel, params Command[] commands)
    {
        foreach (var command in commands)
        {
            var result = await kernel.ExecuteAsync(TestContexts.Default, CommandPlan.Of(command), Ct);
            Assert.True(result.Committed && result.Succeeded, $"Given {ContractNameAttribute.Of(command.GetType())}: {Json(result.Errors)}");
        }
    }

    private static Command[] Givens() => [.. Chart(), E1(), E2(), E3(), E4(), E5(), E7(), .. CloseMonths(11), ResultAccount()];

    private static async Task<IReadOnlyList<LedgerBalanceRow>> BalancesAsync(PostgresKernel kernel, DateOnly from, DateOnly to) =>
        (await kernel.ReadCommittedAsync(TestContexts.Default, r => r.LedgerBalances(from, to, ClosingEntries.Include), Ct)).Rows;

    [Fact]
    public async Task YE31_a_close_racing_a_december_journal_never_commits_an_entry_that_misses_a_committed_posting()
    {
        // [SCENARIO] YE31: year-end.close 2026 and journal.post 15 Dec (4000 +10.00 / 1000 −10.00), concurrently.
        var orders = new HashSet<string>(StringComparer.Ordinal);
        for (var round = 0; round < Rounds; round++)
        {
            await using var kernel = await KernelAsync();
            await GivenAsync(kernel, Givens());

            var close = kernel.ExecuteAsync(TestContexts.Default, CommandPlan.Of(CloseYear()), Ct);
            var journal = kernel.ExecuteAsync(TestContexts.Default, CommandPlan.Of(new PostJournal(Id(), D(12, 15), "Late invoice", [new JournalLineInput(Purchases, 10.00m), new JournalLineInput(Bank, -10.00m)])), Ct);
            var both = Task.WhenAll(close, journal);
            Assert.True(await Task.WhenAny(both, Task.Delay(RoundTimeout, Ct)) == both, $"Round {round}: the plans did not finish (deadlock?).");

            var closed = await close;
            var posted = await journal;
            Assert.True(closed.Committed, $"Round {round}: the close must commit: {Json(closed.Errors)}");
            var entry = Assert.Single(closed.JournalEntries);
            var purchasesClosed = entry.Lines.Where(l => l.Account == Purchases).Sum(l => l.Amount.Amount);
            if (posted.Committed)
            {
                // The journal committed first: the close was decided again and closes 4000 at −310.00.
                Assert.Equal(-310.00m, purchasesClosed);
                orders.Add("journal-first");
            }
            else
            {
                // The close committed first: the journal is refused period.closed.
                Assert.Contains(posted.Errors, e => e.Code == PeriodErrorCodes.Closed);
                Assert.Equal(-300.00m, purchasesClosed);
                orders.Add("close-first");
            }

            // After every round the 2026 income and expense nets (closing entries included) are all zero.
            Assert.DoesNotContain(await BalancesAsync(kernel, Y2026, Dec31), r => r.Account is Revenue or OtherIncome or Purchases or Salaries);
        }

        Assert.NotEmpty(orders);
    }

    [Fact]
    public async Task YE32_a_close_of_2027_racing_a_reopen_of_2026_never_both_commit()
    {
        // [SCENARIO] YE32: 2026 closed; 2027's periods but December closed; year-end.close 2027 and year-end.reopen 2026.
        for (var round = 0; round < Rounds; round++)
        {
            await using var kernel = await KernelAsync();
            await GivenAsync(kernel, [.. Givens(), CloseYear(), .. CloseMonths(11, 2027)]);

            var close = kernel.ExecuteAsync(TestContexts.Default, CommandPlan.Of(CloseYear(Y2027)), Ct);
            var reopen = kernel.ExecuteAsync(DefaultContext, CommandPlan.Of(ReopenYear()), Ct);
            var both = Task.WhenAll(close, reopen);
            Assert.True(await Task.WhenAny(both, Task.Delay(RoundTimeout, Ct)) == both, $"Round {round}: the plans did not finish (deadlock?).");

            var closed = await close;
            var reopened = await reopen;
            Assert.False(closed.Committed && reopened.Committed, $"Round {round}: both committed.");
            Assert.True(closed.Committed || reopened.Committed, $"Round {round}: neither committed: {Json(closed.Errors)} / {Json(reopened.Errors)}");
            if (closed.Committed)
            {
                Assert.Contains(reopened.Errors, e => e.Code == YearEndErrors.LaterYearClosed);
            }
            else
            {
                Assert.Equal(YearEndErrors.CloseBlocked, closed.Errors[0].Code);
                Assert.Contains(closed.Errors, e => e.Code == YearEndErrors.PreviousYearOpen);
            }
        }
    }

    [Fact]
    public async Task YE10_the_close_and_its_reopen_agree_on_postgres_and_in_memory()
    {
        // YE105/YE106 for the ledger commands: the same commands give the same entries and year state on both kernels.
        var memory = new YearEndBooks();
        await using var pg = await KernelAsync();
        Command[] script = [.. Givens(), CloseYear(), ReopenYear(), CloseYear()];
        foreach (var command in script)
        {
            // A person signed in (#813), so the reopen runs on both kernels rather than being refused on both.
            var m = memory.Kernel.Execute(DefaultContext, CommandPlan.Of(command));
            var p = await pg.ExecuteAsync(DefaultContext, CommandPlan.Of(command), Ct);
            Assert.Equal(Describe(m), Describe(p));
        }

        var row = await pg.GetStateAsync(TestContexts.Default.Tenant, LedgerStreams.YearEnd(Company, Y2026), Ct);
        Assert.Equal(Json(memory.YearState(Y2026)), Json(row?.State));
        Assert.Equal(memory.LedgerBalances(Y2026, Dec31, ClosingEntries.Only), await pg.ReadCommittedAsync(TestContexts.Default, r => r.LedgerBalances(Y2026, Dec31, ClosingEntries.Only), Ct));
    }
}
