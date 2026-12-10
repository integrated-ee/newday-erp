using CsCheck;
using NewDay.Kernel.Testing;
using static NewDay.Kernel.Postgres.Tests.Balances;
using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>
/// docs/specs/balance-projection.md BP60 on both kernels: for random postings (two companies, two years, two dimension
/// slots, parallel-ledger lines), plans with a refused step, retries, simulations and closes and reopens of months, the
/// projection equals the sum of the journal lines for every company, account, dimension set and month, every balance
/// read equals the line sums, and a rebuild reads the same.
/// </summary>
public abstract class BalanceProjectionPropertyTests(Func<TimeProvider, IKernelFactory> factoryOf, PropertyBudget budget)
{
    private static readonly string[] Accounts = ["1000", "1200", "3000", "4000"];
    private static readonly string?[] Dim1s = [null, "SALES", "ADMIN"];
    private static readonly DateOnly First = new(2026, 1, 1);
    private static readonly CompanyId B = new(new Guid("b0000000-0000-4000-8000-000000000303"));

    private abstract record Op;

    private sealed record PostOp(bool InB, BalanceEntryInput[] Entries) : Op;

    private sealed record PlanOp(BalanceEntryInput[] First, BalanceEntryInput[] Second) : Op;

    private sealed record RetryOp(int Pick) : Op;

    private sealed record SimulateOp(BalanceEntryInput[] Entries) : Op;

    private sealed record CloseOp(int Month, bool Reopen) : Op;

    private static readonly Gen<BalanceLineInput> Line =
        Gen.Select(Gen.Int[0, 3], Gen.Int[0, 2], Gen.Int[0, 3], Gen.Int[-100_000, 100_000], (account, dim1, dim2, cents) =>
            new BalanceLineInput(Accounts[account], cents == 0 ? 0.01m : cents / 100m, Dim1s[dim1], dim2 == 0 ? "P1" : null));

    private static readonly Gen<BalanceEntryInput> Entry =
        Gen.Select(Gen.Int[0, 729], Line.Array[1, 3], Gen.Int[0, 3], Gen.Int[0, 4], (day, lines, balancing, ifrs) =>
        {
            var all = lines.ToList();
            var sum = all.Sum(l => l.Amount);
            if (sum != 0m)
            {
                all.Add(new BalanceLineInput(Accounts[balancing], -sum));
            }

            if (ifrs == 0)
            {
                all.Add(new BalanceLineInput("1000", 1.11m, Ledger: "IFRS"));
                all.Add(new BalanceLineInput("3000", -1.11m, Ledger: "IFRS"));
            }

            return new BalanceEntryInput(First.AddDays(day), "G" + day, all);
        });

    private static readonly Gen<Op> Operation = Gen.Frequency(
        (6, Gen.Select(Gen.Int[0, 3], Entry.Array[1, 2], (b, entries) => (Op)new PostOp(b == 0, entries))),
        (2, Gen.Select(Entry.Array[1, 1], Entry.Array[1, 1], (a, b) => (Op)new PlanOp(a, b))),
        (1, Gen.Int[0, 50].Select(p => (Op)new RetryOp(p))),
        (1, Entry.Array[1, 2].Select(e => (Op)new SimulateOp(e))),
        (2, Gen.Select(Gen.Int[0, 23], Gen.Bool, (m, reopen) => (Op)new CloseOp(m, reopen))));

    private static DateOnly Month(int index) => First.AddMonths(index);

    [Fact]
    public Task BP60_the_projection_and_every_balance_read_equal_the_sum_of_journal_lines_live_and_after_a_rebuild() =>
        Check.SampleAsync(Operation.Array[1, budget.MaxLength], async ops =>
        {
            // [SCENARIO] BP60: the invariant of #303. Company A has the 24 months of 2026–2027 open (so closed months
            // refuse); company B has no periods.
            await using var world = await BalanceWorld.StartAsync(factoryOf);
            var inB = Ctx with { Company = B };
            for (var month = 0; month < 24; month++)
            {
                await world.GivenAsync(new OpenPeriod(Guid.NewGuid(), Month(month), Month(month + 1).AddDays(-1)));
            }

            var committed = new List<(CommandContext Context, Command Command)>();
            var instants = new List<DateTimeOffset>();
            foreach (var op in ops)
            {
                switch (op)
                {
                    case PostOp post:
                    {
                        var context = post.InB ? inB : Ctx;
                        var command = new PostBalanceEntries(Guid.NewGuid(), post.Entries);
                        if ((await world.RunAsync(context, command)).Committed)
                        {
                            committed.Add((context, command));
                        }

                        break;
                    }

                    case PlanOp plan:
                        await world.RunAsync(Ctx, new PostBalanceEntries(Guid.NewGuid(), plan.First), new PostBalanceEntries(Guid.NewGuid(), plan.Second));
                        break;
                    case RetryOp retry when committed.Count > 0:
                    {
                        var (context, command) = committed[retry.Pick % committed.Count];
                        Assert.True((await world.RunAsync(context, command)).Duplicate);
                        break;
                    }

                    case SimulateOp simulate:
                    {
                        var before = await world.RowsAsync();
                        await world.Kernel.Kernel.SimulateAsync(Ctx, CommandPlan.Of(new PostBalanceEntries(Guid.NewGuid(), simulate.Entries)), Ct);
                        AssertRows(before, await world.RowsAsync());
                        break;
                    }

                    case CloseOp close:
                        await world.RunAsync(close.Reopen ? new ReopenPeriod(Guid.NewGuid(), Month(close.Month)) : new ClosePeriod(Guid.NewGuid(), Month(close.Month)));
                        break;
                }

                instants.Add(world.Clock.Now);
            }

            foreach (var company in new[] { Ctx.Company, B })
            {
                AssertRows(world.Books.Rows(company), await world.RowsAsync(company: company));
            }

            // Review M2 of #303: on PostgreSQL the G/L detail's index table holds exactly the primary-ledger lines.
            await world.AssertLineIndexAsync();

            var rebuilt = await world.RebuiltAsync();
            foreach (var company in new[] { Ctx.Company, B })
            {
                AssertRows(world.Books.Rows(company), await rebuilt.ReadPeriodBalancesAsync(Ctx.Tenant, company, new PeriodBalanceQuery(), Ct));
            }

            await world.AssertLineIndexAsync();

            DateOnly?[] dates = [null, new(2026, 1, 14), new(2026, 6, 30), new(2026, 12, 31), new(2027, 3, 17), new(2027, 12, 31)];
            foreach (var asOf in dates)
            {
                AssertBalances(
                    world.Books.Balances(Ctx.Company, Accounts, asOf),
                    await world.Kernel.History.SummarizeAccountBalancesAsync(Ctx.Tenant, Ctx.Company, Accounts, asOf, Ct));
            }

            var middle = instants.Count == 0 ? (DateTimeOffset?)null : instants[instants.Count / 2];
            JournalLineQuery[] queries =
            [
                new(From: new(2026, 2, 10), To: new(2027, 5, 20)),
                new(From: new(2026, 3, 1), To: new(2026, 3, 31), Dimensions: [Dim(1, "SALES")]),
                new(To: new(2027, 1, 15), KnownAt: middle),
                new(Accounts: ["1000", "3000"], From: new(2026, 7, 4), Side: JournalSide.Credit, Dimensions: [Dim(2, "P1")]),
            ];
            foreach (var query in queries)
            {
                AssertTotals(world.Books.Totals(Ctx.Company, query), await world.Kernel.History.SummarizeJournalAsync(Ctx.Tenant, Ctx.Company, query, Ct));
                AssertTotals(world.Books.Totals(B, query), await world.Kernel.History.SummarizeJournalAsync(Ctx.Tenant, B, query, Ct));
            }
        }, iter: budget.Iterations, threads: budget.Threads);
}

public sealed class InMemoryBalanceProjectionPropertyTests()
    : BalanceProjectionPropertyTests(time => new InMemoryKernelFactory(time), new PropertyBudget(Iterations: 60, MaxLength: 20, Threads: Environment.ProcessorCount));

/// <summary>Every sequence gets its own database, so the budget is small.</summary>
[Collection(PostgresCollectionDefinition.Name)]
public sealed class PostgresBalanceProjectionPropertyTests(PostgresServer server)
    : BalanceProjectionPropertyTests(time => new PostgresKernelFactory(server, new PostgresKernelOptions { Time = time }), new PropertyBudget(Iterations: 6, MaxLength: 12, Threads: 1));
