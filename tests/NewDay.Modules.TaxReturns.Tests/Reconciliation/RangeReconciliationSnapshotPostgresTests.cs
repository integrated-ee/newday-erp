using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using Npgsql;
using static NewDay.Modules.TaxReturns.Tests.Reconciliation.NeutralBooks;
using static NewDay.Modules.TaxReturns.Tests.Reconciliation.ReconciliationKit;
using static NewDay.Modules.TaxReturns.Tests.Reconciliation.ReconciliationReturnsModule;
using static NewDay.Modules.TaxReturns.Tests.TaxReturnTestData;

namespace NewDay.Modules.TaxReturns.Tests.Reconciliation;

/// <summary>
/// Decision 6 of the erratum of 22 Dec 2026 to docs/specs/standard-reports.md, on PostgreSQL (needs Docker): the balances and
/// the lines of a VAT reconciliation come from one snapshot, so opening + movement + settlements = closing (SR122) also when
/// a posting commits during the read.
/// </summary>
/// <remarks>
/// The posting is the hardest one for a read in parts: it draws its entry number first and commits last, held before COMMIT
/// while another entry, with a higher number, commits. A read that bounded its lines by the journal position it saw would
/// count it.
/// </remarks>
public sealed class RangeReconciliationSnapshotPostgresTests(TaxReturnsPostgres postgres) : IClassFixture<TaxReturnsPostgres>
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(60);

    /// <summary>
    /// Books with 1.00 on the input tax account before March, a purchase in March (tax 120.00) settled there, 3.00 on the
    /// output tax account in May (EARLY), and 7.00 on the input tax account in April (LATE) written but not committed.
    /// </summary>
    private sealed class Books(PostgresKernel kernel, NpgsqlDataSource database, TaskCompletionSource commit, Task posting) : IAsyncDisposable
    {
        public NpgsqlDataSource Database => database;

        public static async Task<Books> StartAsync(string connection)
        {
            // The two entries have no account in common: a posting holds its accounts' balance rows until it commits.
            var late = Entry(Day(4, 10), InputTax, 7m, documentNo: "LATE");
            var early = new PostLedgerEntry(Id(), Day(5, 10), "EARLY", "Correction", [new LedgerLine(OutputTax, -3m), new LedgerLine(Rounding, 3m)]);
            var written = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var commit = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var hooks = new KernelTestHooks
            {
                BeforeCommit = async (plan, _, ct) =>
                {
                    if (plan.PlanId == late.CommandId)
                    {
                        written.TrySetResult();
                        await commit.Task.WaitAsync(Patience, ct);
                    }
                },
            };
            var kernel = await PostgresKernel.CreateAsync(connection, NeutralBooks.Modules(), new PostgresKernelOptions { Hooks = hooks }, Ct);
            await GivenAsync(kernel, Company, [.. Setup(), Entry(Day(2, 20), InputTax, 1m), BoughtFrom(Day(3, 12), 500m, "P-1"), File(Monthly, Day(3, 1))]);
            var books = new Books(kernel, NpgsqlDataSource.Create(connection), commit, GivenAsync(kernel, Company, late));
            await Task.WhenAny(written.Task, books.Posting).WaitAsync(Patience, Ct);
            Assert.True(written.Task.IsCompleted, "The late entry must wait before its COMMIT.");
            await GivenAsync(kernel, Company, early);
            return books;
        }

        private Task Posting => posting;

        /// <summary>Lets the late entry commit, and waits until it has.</summary>
        public async Task CommitLateAsync()
        {
            commit.TrySetResult();
            await posting.WaitAsync(Patience, Ct);
        }

        /// <summary>The reconciliation from March to May, with the journal read through <paramref name="through"/> when given.</summary>
        public Task<VatReconciliationReport> ReadAsync(Func<IExplainService, IExplainService>? through = null)
        {
            IExplainService explain = new ExplainService(kernel.Catalog, kernel);
            var scope = new ReadScope(TestContexts.Default.Tenant, Company, kernel, kernel.ReadModels, through is null ? explain : through(explain)) { Today = Today };
            return new TaxReturnReader(kernel.Catalog, scope).ReconciliationAsync(Monthly, Day(3, 1), Day(5, 31), Ct);
        }

        public async Task AssertLateHasTheLowerNumberAsync()
        {
            var entries = (await kernel.ReadJournalAsync(Ct)).ToDictionary(e => e.Entry.DocumentNo ?? "", e => e.EntryId);
            Assert.True(entries["LATE"] < entries["EARLY"], "The entry that committed last must have the lower number.");
        }

        public async ValueTask DisposeAsync()
        {
            commit.TrySetResult();
            await Task.WhenAny(posting, Task.Delay(Patience, CancellationToken.None));
            await database.DisposeAsync();
            await kernel.DisposeAsync();
        }
    }

    /// <summary>The report without the late entry, or with it: whole either way, and never half of it.</summary>
    private static void AssertReport(VatReconciliationReport report, bool withLate)
    {
        Assert.All(report.Accounts, a => Assert.True(
            a.Opening + a.Movement + a.Settlements == a.Closing, $"Opening + movement + settlements must be closing, but got {Rendered.Of(a)}"));
        Assert.Equal(
            withLate ? Rendered.Accounts(In, InputTax, 1m, 1m, 127m, -120m, 8m, 127m, 0m) : Rendered.Accounts(In, InputTax, 1m, 1m, 120m, -120m, 1m, 120m, 0m),
            Rendered.Of(AccountsOf(report, In)));
        Assert.Equal(Rendered.Accounts(Out, OutAccounts, -1m, 0m, 3m, 0m, 3m, 3m, 0m), Rendered.Of(AccountsOf(report, Out)));
    }

    /// <summary>An explain service after whose every answer something happens before the reader gets it.</summary>
    private sealed class Interrupted(IExplainService inner, Func<Task> interrupt) : IExplainService
    {
        private async Task<T> ThenAsync<T>(Task<T> read)
        {
            var answer = await read;
            await interrupt();
            return answer;
        }

        public Task<Explanation?> ExplainAsync(CommandContext context, ExplainRequest request, CancellationToken cancellationToken = default) =>
            ThenAsync(inner.ExplainAsync(context, request, cancellationToken));

        public Task<IReadOnlyList<JournalAccountTotals>> SummarizeJournalAsync(CommandContext context, JournalLineQuery query, CancellationToken cancellationToken = default) =>
            ThenAsync(inner.SummarizeJournalAsync(context, query, cancellationToken));

        public Task<IReadOnlyList<JournalLineRow>> FindJournalLinesAsync(
            CommandContext context, JournalLineQuery query, JournalLineOrder order, int limit, JournalLineCursor? after = null, CancellationToken cancellationToken = default) =>
            ThenAsync(inner.FindJournalLinesAsync(context, query, order, limit, after, cancellationToken));

        public Task<long> JournalPositionAsync(CommandContext context, DateTimeOffset? knownAt, CancellationToken cancellationToken = default) =>
            ThenAsync(inner.JournalPositionAsync(context, knownAt, cancellationToken));

        public Task<JournalReadResult> ReadJournalBatchAsync(CommandContext context, JournalReadBatch batch, CancellationToken cancellationToken = default) =>
            ThenAsync(inner.ReadJournalBatchAsync(context, batch, cancellationToken));
    }

    [Fact]
    public async Task SR122_a_posting_that_commits_as_soon_as_the_journal_is_first_read_is_in_no_figure()
    {
        // [INVARIANT] SR122: a second read of the journal, for the lines or for a later page of them, would find the entry.
        await using var books = await Books.StartAsync(await postgres.CreateDatabaseAsync());

        var during = await books.ReadAsync(explain => new Interrupted(explain, books.CommitLateAsync));
        var after = await books.ReadAsync();

        await books.AssertLateHasTheLowerNumberAsync();
        AssertReport(during, withLate: false);
        AssertReport(after, withLate: true);
    }

    /// <summary>Waits until <paramref name="mode"/> on <c>journal_line</c> is asked for and not granted.</summary>
    private static async Task WaitingForLinesAsync(NpgsqlDataSource database, string mode, Task asker)
    {
        var deadline = DateTime.UtcNow + Patience;
        while (true)
        {
            await using var command = database.CreateCommand(
                "SELECT count(*) FROM pg_locks WHERE relation = 'journal_line'::regclass AND mode = $1 AND NOT granted AND database = (SELECT oid FROM pg_database WHERE datname = current_database())");
            command.Parameters.Add(new NpgsqlParameter { Value = mode });
            if ((long)(await command.ExecuteScalarAsync(Ct))! > 0)
            {
                return;
            }

            if (asker.IsCompleted)
            {
                await asker; // its failure, when it failed
                Assert.Fail($"It never waited for {mode} on journal_line.");
            }

            Assert.True(DateTime.UtcNow < deadline, $"No {mode} on journal_line was asked for in {Patience.TotalSeconds} s.");
            await Task.Delay(20, Ct);
        }
    }

    [Fact]
    public async Task SR122_a_posting_that_commits_between_the_balances_and_the_lines_of_the_one_read_is_in_no_figure()
    {
        // [INVARIANT] SR122, inside the kernel's batch. A session asks for the lines' table exclusively and waits behind the
        // late entry; the read takes its balances, which need no line, and waits for the lines behind that session. Then the
        // entry commits, the session gives up the table, and the read gets to the lines.
        await using var books = await Books.StartAsync(await postgres.CreateDatabaseAsync());
        await using var gate = await books.Database.OpenConnectionAsync(Ct);
        await using var transaction = await gate.BeginTransactionAsync(Ct);
        await using var command = new NpgsqlCommand("LOCK TABLE journal_line IN ACCESS EXCLUSIVE MODE", gate, transaction);
        var locking = command.ExecuteNonQueryAsync(Ct);
        Task<VatReconciliationReport> reading;
        try
        {
            await WaitingForLinesAsync(books.Database, "AccessExclusiveLock", locking);
            reading = books.ReadAsync();
            await WaitingForLinesAsync(books.Database, "AccessShareLock", reading);
        }
        finally
        {
            await books.CommitLateAsync();
            await locking;
            await transaction.RollbackAsync(CancellationToken.None);
        }

        var during = await reading;
        var after = await books.ReadAsync();

        await books.AssertLateHasTheLowerNumberAsync();
        AssertReport(during, withLate: false);
        AssertReport(after, withLate: true);
    }
}
