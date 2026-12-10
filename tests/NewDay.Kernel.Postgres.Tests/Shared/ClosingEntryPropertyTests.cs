using CsCheck;
using NewDay.Kernel.Testing;
using static NewDay.Kernel.Postgres.Tests.Balances;
using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>
/// docs/specs/year-end-close.md invariants YE101 and YE106 (#71, increment A) on both kernels, with test.close as the
/// closing command. Over random postings in 2025–2027 (income, expense and balance sheet accounts, DEPT on some lines,
/// parallel-ledger lines), closes of a year computed from the committed lines, reversals of earlier closes, refused
/// closing postings, simulations and retries:
/// YE101 every closing and reversal entry is marked and sums to zero per ledger;
/// YE106 the projection (closing key included), LedgerBalances and journal totals in all three modes equal the line sums,
/// live, after a rebuild of the projection and after replaying the event log.
/// </summary>
public abstract class ClosingEntryPropertyTests(Func<TimeProvider, IKernelFactory> factoryOf, PropertyBudget budget)
{
    private static readonly string[] Accounts = ["1000", "1200", "2950", "3000", "4000"];
    private static readonly string?[] Dim1s = [null, "SALES", "ADMIN"];
    private static readonly DateOnly First = new(2025, 1, 1);
    private static readonly ClosingEntries[] Modes = [ClosingEntries.Include, ClosingEntries.Exclude, ClosingEntries.Only];

    private abstract record Op;

    private sealed record PostOp(BalanceEntryInput[] Entries) : Op;

    private sealed record CloseOp(int Year, bool Simulate) : Op;

    private sealed record ReverseOp(int Pick) : Op;

    private sealed record RetryOp(int Pick) : Op;

    private sealed record RefusedOp(BalanceEntryInput Entry) : Op;

    private static readonly Gen<BalanceLineInput> Line =
        Gen.Select(Gen.Int[0, 4], Gen.Int[0, 2], Gen.Int[0, 3], Gen.Int[-100_000, 100_000], (account, dim1, dim2, cents) =>
            new BalanceLineInput(Accounts[account], cents == 0 ? 0.01m : cents / 100m, Dim1s[dim1], dim2 == 0 ? "P1" : null));

    private static readonly Gen<BalanceEntryInput> Entry =
        Gen.Select(Gen.Int[0, (365 * 3) - 1], Line.Array[1, 3], Gen.Int[0, 4], Gen.Int[0, 4], (day, lines, balancing, ifrs) =>
        {
            var all = lines.ToList();
            var sum = all.Sum(l => l.Amount);
            if (sum != 0m)
            {
                all.Add(new BalanceLineInput(Accounts[balancing], -sum));
            }

            if (ifrs == 0)
            {
                all.Add(new BalanceLineInput("3000", 1.11m, Ledger: "IFRS"));
                all.Add(new BalanceLineInput("1000", -1.11m, Ledger: "IFRS"));
            }

            return new BalanceEntryInput(First.AddDays(day), "G" + day, all);
        });

    private static readonly Gen<Op> Operation = Gen.Frequency(
        (6, Entry.Array[1, 2].Select(e => (Op)new PostOp(e))),
        (3, Gen.Select(Gen.Int[2025, 2027], Gen.Int[0, 3], (year, simulate) => (Op)new CloseOp(year, simulate == 0))),
        (2, Gen.Int[0, 20].Select(p => (Op)new ReverseOp(p))),
        (1, Gen.Int[0, 50].Select(p => (Op)new RetryOp(p))),
        (1, Entry.Select(e => (Op)new RefusedOp(e))));

    /// <summary>The closing entry of <paramref name="year"/> from the committed lines: every 3000/4000 key's net negated, the sum to 2950; null when nothing to close.</summary>
    private static BalanceEntryInput? ClosingOf(BalanceBooks books, int year)
    {
        var end = new DateOnly(year, 12, 31);
        var lines = books.LedgerBalances(Ctx.Company, new DateOnly(year, 1, 1), end, ClosingEntries.Include)
            .Where(r => r.Account is "3000" or "4000")
            .Select(r => new BalanceLineInput(r.Account, -r.Net, r.Global1, r.Global2))
            .ToList();
        if (lines.Count == 0)
        {
            return null;
        }

        var sum = lines.Sum(l => l.Amount);
        if (sum != 0m)
        {
            lines.Add(new BalanceLineInput("2950", -sum));
        }

        return new BalanceEntryInput(end, FormattableString.Invariant($"YE{year}-12"), lines);
    }

    [Fact]
    public Task YE101_YE106_closing_entries_balance_and_every_read_in_every_mode_equals_the_line_sums_live_rebuilt_and_replayed() =>
        Check.SampleAsync(Operation.Array[1, budget.MaxLength], async ops =>
        {
            await using var world = await BalanceWorld.StartAsync(factoryOf, new BalanceTestModule(), new LedgerModule(), new ClosingTestModule());
            var closes = new List<BalanceEntryInput>();
            var committed = new List<Command>();
            foreach (var op in ops)
            {
                switch (op)
                {
                    case PostOp post:
                    {
                        var command = Post(post.Entries);
                        if ((await world.RunAsync(command)).Committed)
                        {
                            committed.Add(command);
                        }

                        break;
                    }

                    case CloseOp close when ClosingOf(world.Books, close.Year) is { } entry:
                    {
                        var command = new TestClose(Guid.NewGuid(), [entry]);
                        if (close.Simulate)
                        {
                            var before = await world.RowsAsync();
                            var simulated = await world.Kernel.SimulateAsync(command);
                            Assert.True(simulated.Succeeded, Canon.Json(simulated.Errors));
                            Assert.True(Assert.Single(simulated.JournalEntries).Closing);
                            AssertRows(before, await world.RowsAsync());
                        }
                        else
                        {
                            var result = await world.RunAsync(command);
                            Assert.True(result.Committed, Canon.Json(result.Errors));
                            closes.Add(entry);
                            committed.Add(command);
                        }

                        break;
                    }

                    case ReverseOp reverse when closes.Count > 0:
                    {
                        var command = new TestClose(Guid.NewGuid(), [closes[reverse.Pick % closes.Count]], Reverse: true);
                        var result = await world.RunAsync(command);
                        Assert.True(result.Committed, Canon.Json(result.Errors));
                        committed.Add(command);
                        break;
                    }

                    case RetryOp retry when committed.Count > 0:
                        Assert.True((await world.RunAsync(committed[retry.Pick % committed.Count])).Duplicate);
                        break;
                    case RefusedOp refused:
                    {
                        var before = await world.RowsAsync();
                        var result = await world.RunAsync(new TestPost(Guid.NewGuid(), [refused.Entry], Closing: true));
                        Assert.False(result.Committed);
                        Assert.Equal("kernel.closing-entry-not-allowed", Assert.Single(result.Errors).Code);
                        AssertRows(before, await world.RowsAsync());
                        break;
                    }
                }
            }

            // YE101: every closing and reversal entry is marked and sums to zero per ledger; no other entry is marked.
            var posted = await world.Kernel.PostedEntriesAsync();
            var closingCommands = committed.OfType<TestClose>().Select(c => c.CommandId).ToHashSet();
            foreach (var entry in posted)
            {
                Assert.Equal(closingCommands.Contains(entry.CommandId), entry.Entry.Closing);
                Assert.All(entry.Entry.Lines.GroupBy(l => l.Ledger), g => Assert.Equal(0m, g.Sum(l => l.Amount.Amount)));
            }

            Assert.Equal(world.Books.Entries.Count(b => b.Entry.Closing), posted.Count(p => p.Entry.Closing));

            // YE106: the projection, LedgerBalances and totals in every mode equal the line sums …
            AssertRows(world.Books.Rows(Ctx.Company), await world.RowsAsync());
            (DateOnly From, DateOnly To)[] ranges = [(new(2025, 1, 1), new(2025, 12, 31)), (new(2026, 1, 1), new(2026, 12, 31)), (new(2025, 3, 10), new(2027, 12, 31)), (new(2026, 12, 31), new(2027, 1, 15))];
            var reads = (ICommittedReads)world.Kernel.Kernel;
            var queries = Modes.SelectMany(mode => new JournalLineQuery[]
            {
                new(To: new(2025, 12, 31), ClosingEntries: mode),
                new(From: new(2026, 2, 10), To: new(2027, 5, 20), ClosingEntries: mode),
                new(Accounts: ["3000", "4000", "2950"], From: new(2026, 12, 15), To: new(2026, 12, 31), Dimensions: [Dim(1, "SALES")], ClosingEntries: mode),
                new(Side: JournalSide.Debit, ClosingEntries: mode),
            }).ToArray();
            foreach (var mode in Modes)
            {
                foreach (var (from, to) in ranges)
                {
                    var rows = (await reads.ReadCommittedAsync(Ctx, r => r.LedgerBalances(from, to, mode), Ct)).Rows;
                    Assert.Equal(YearEndGivens.Text(world.Books.LedgerBalances(Ctx.Company, from, to, mode)), YearEndGivens.Text(rows));
                }
            }

            foreach (var query in queries)
            {
                AssertTotals(world.Books.Totals(Ctx.Company, query), await world.Kernel.History.SummarizeJournalAsync(Ctx.Tenant, Ctx.Company, query, Ct));
            }

            // … after replaying the event log (state) and rebuilding the projection (rows and totals in every mode).
            Assert.Equal(Canon.Json(State(await world.Kernel.StreamsAsync())), Canon.Json(State(await world.Kernel.ReplayAsync())));
            var rebuilt = await world.RebuiltAsync();
            AssertRows(world.Books.Rows(Ctx.Company), await rebuilt.ReadPeriodBalancesAsync(Ctx.Tenant, Ctx.Company, new PeriodBalanceQuery(), Ct));
            foreach (var query in queries)
            {
                AssertTotals(world.Books.Totals(Ctx.Company, query), await rebuilt.SummarizeJournalAsync(Ctx.Tenant, Ctx.Company, query, Ct));
            }
        }, iter: budget.Iterations, threads: budget.Threads);

    private static object[] State(IReadOnlyDictionary<StreamId, StreamSnapshot> streams) =>
        [.. streams.OrderBy(s => s.Key.ToString(), StringComparer.Ordinal).Select(s => (object)new { stream = s.Key.ToString(), version = s.Value.Version, state = s.Value.State })];
}

public sealed class InMemoryClosingEntryPropertyTests()
    : ClosingEntryPropertyTests(time => new InMemoryKernelFactory(time), new PropertyBudget(Iterations: 60, MaxLength: 20, Threads: Environment.ProcessorCount));

/// <summary>Every sequence gets its own database, so the budget is small.</summary>
[Collection(PostgresCollectionDefinition.Name)]
public sealed class PostgresClosingEntryPropertyTests(PostgresServer server)
    : ClosingEntryPropertyTests(time => new PostgresKernelFactory(server, new PostgresKernelOptions { Time = time }), new PropertyBudget(Iterations: 6, MaxLength: 12, Threads: 1));
