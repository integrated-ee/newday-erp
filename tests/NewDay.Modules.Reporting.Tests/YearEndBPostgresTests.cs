using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using NewDay.Modules.Ledger;
using static NewDay.Modules.Reporting.Tests.ReportingTestData;
using static NewDay.Modules.Reporting.Tests.YearEndOps;
using static NewDay.Modules.Reporting.Tests.YearEndTestData;

namespace NewDay.Modules.Reporting.Tests;

/// <summary>
/// docs/specs/year-end-close.md invariants YE100–YE107 "in memory and on PostgreSQL" (#71, increment B; needs Docker): the
/// same year-end script, with the same ids at the same instants, gives step for step the same events, entries, errors and
/// warnings on the PostgreSQL kernel as in memory (where <see cref="YearEndBPropertyTests"/> checks the invariants), the same
/// year-end state, the same balances in all three modes, and the same balance projection after a rebuild (YE106).
/// </summary>
public sealed class YearEndBPostgresTests(ReportingPostgres postgres) : IClassFixture<ReportingPostgres>
{
    /// <summary>A script through every year-end command: close 2025, post, close 2026, reopen 2026 and correct it, close again, hard-close 2025, refusals.</summary>
    private static Op[] Script() =>
    [
        new PostOp(100, [new TestLine(Revenue, -1000.00m, "SALES"), new TestLine(Salaries, 400.00m, "ADMIN")], Bank),
        new PostOp(200, [new TestLine(OtherIncome, -50.00m)], Receivables),
        new CloseMonthsOp(2025),
        new YearCloseOp(2025),
        new PostOp(400, [new TestLine(Revenue, -700.00m, "SALES"), new TestLine(Purchases, 250.00m, "ADMIN"), new TestLine(Purchases, 30.00m)], Bank),
        new PostOp(500, [new TestLine(Revenue, -10.00m, "ADMIN")], Bank),
        new YearCloseOp(2026),          // refused: periods not closed (collected errors)
        new CloseMonthsOp(2026),
        new YearCloseOp(2026),          // YE2026-12
        new PostOp(450, [new TestLine(Salaries, 5.00m)], Bank), // refused: period.closed
        new ReopenPeriodOp(2026, 3),    // refused: year-end.year-closed
        new YearReopenOp(2025),         // refused: later year closed
        new YearReopenOp(2026),         // reverses YE2026-12, reopens December
        new ReopenPeriodOp(2026, 11),
        new PostOp(690, [new TestLine(Salaries, 120.00m, "ADMIN")], Payables),
        new ClosePeriodOp(2026, 11),
        new YearCloseOp(2026),          // YE2026-12/2
        new HardCloseOp(2025),
        new HardCloseOp(2026),
        new YearReopenOp(2026),         // refused: hard-closed
        new PostOp(800, [new TestLine(Revenue, -60.00m, "SALES")], Bank), // 2027
    ];

    private static async Task<List<string>> PlayAsync(IKernel kernel, TestClock clock)
    {
        var n = 0;
        Guid Next() => new($"7e000000-0000-4000-8000-{++n:D12}");
        var outcomes = new List<string>();
        clock.Now = StartAt;
        foreach (var command in Setup())
        {
            var result = await kernel.ExecuteAsync(TestContexts.Default, CommandPlan.Of(command), Ct);
            Assert.True(result.Committed, Json(result.Errors));
        }

        foreach (var op in Script())
        {
            foreach (var command in Commands(op, Next))
            {
                clock.Now = clock.Now.AddMinutes(1);
                var context = Context(clock.Now);
                var simulated = await kernel.SimulateAsync(context, CommandPlan.Of(command), Ct);
                var executed = await kernel.ExecuteAsync(context, CommandPlan.Of(command), Ct);
                var described = Json(executed.Steps.Select(s => new
                {
                    command = ContractNameAttribute.Of(s.Command.GetType()),
                    events = s.Events.Select(e => new { stream = e.Stream.ToString(), e.Event }),
                    journal = s.JournalEntries.Select(e => new { e.PostingDate, e.DocumentNo, e.Description, e.Closing, lines = e.Lines }),
                    errors = s.Errors,
                    warnings = s.Warnings,
                }));
                Assert.Equal(described, Json(simulated.Steps.Select(s => new
                {
                    command = ContractNameAttribute.Of(s.Command.GetType()),
                    events = s.Events.Select(e => new { stream = e.Stream.ToString(), e.Event }),
                    journal = s.JournalEntries.Select(e => new { e.PostingDate, e.DocumentNo, e.Description, e.Closing, lines = e.Lines }),
                    errors = s.Errors,
                    warnings = s.Warnings,
                })));
                outcomes.Add(executed.Committed + " " + described);
            }
        }

        return outcomes;
    }

    private static async Task<string> FinalAsync(ICommittedReads reads, IStateStore states)
    {
        var parts = new List<string>();
        foreach (var year in new[] { 2025, 2026, 2027 })
        {
            var row = await states.GetStateAsync(TestContexts.Default.Tenant, LedgerStreams.YearEnd(Company, Start(year)), Ct);
            parts.Add(year + " " + Json(row?.State));
            foreach (var mode in new[] { ClosingEntries.Include, ClosingEntries.Exclude, ClosingEntries.Only })
            {
                var rows = await reads.ReadCommittedAsync(TestContexts.Default, r => r.LedgerBalances(Start(year), End(year), mode), Ct);
                parts.Add($"{year} {mode} {rows.CanonicalText()}");
            }
        }

        return string.Join('\n', parts);
    }

    [Fact]
    public async Task YE105_YE106_the_year_end_script_gives_the_same_results_on_postgres_as_in_memory()
    {
        var memoryClock = new TestClock(StartAt);
        var memory = new InMemoryKernel(ModuleCatalog.Build(YearEndLedgerData.LedgerModules()), memoryClock);
        var pgClock = new TestClock(StartAt);
        await using var pg = await PostgresKernel.CreateAsync(await postgres.CreateDatabaseAsync(), YearEndLedgerData.LedgerModules(), new PostgresKernelOptions { Time = pgClock }, Ct);

        var inMemory = await PlayAsync(memory, memoryClock);
        var onPostgres = await PlayAsync(pg, pgClock);

        Assert.Equal(inMemory.Count, onPostgres.Count);
        for (var i = 0; i < inMemory.Count; i++)
        {
            Assert.Equal(inMemory[i], onPostgres[i]);
        }

        // The script has teeth: both closes of 2026, the reversal, and the collected refusal happened.
        var all = string.Join('\n', inMemory);
        Assert.Contains("\"YE2026-12/2\"", all, StringComparison.Ordinal);
        Assert.Contains("year-end.closing-reversed", all, StringComparison.Ordinal);
        Assert.Contains("year-end.close-blocked", all, StringComparison.Ordinal);
        Assert.Contains("year-end.hard-closed", all, StringComparison.Ordinal);

        var final = await FinalAsync(memory, memory);
        Assert.Equal(final, await FinalAsync(pg, pg));

        // YE106 on PostgreSQL: rebuilding the balance projection (closing key included) changes no balance in any mode.
        await pg.RebuildAccountBalancesAsync(Ct);
        Assert.Equal(final, await FinalAsync(pg, pg));
    }
}
