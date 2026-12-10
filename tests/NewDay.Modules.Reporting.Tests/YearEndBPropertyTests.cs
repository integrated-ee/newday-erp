using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using NewDay.Modules.Ledger;
using static NewDay.Modules.Reporting.Tests.ReportingTestData;
using static NewDay.Modules.Reporting.Tests.YearEndTestData;

namespace NewDay.Modules.Reporting.Tests;

/// <summary>
/// One operation of the year-end property runs, and the runner both the in-memory property and the PostgreSQL comparison
/// use. Commit instants come from a clock moved one minute per operation.
/// </summary>
public static class YearEndOps
{
    public static readonly string[] Chart = [Bank, Receivables, Payables, Vat, Capital, Retained, Revenue, OtherIncome, Purchases, Salaries];
    public static readonly string[] ProfitAndLoss = [Revenue, OtherIncome, Purchases, Salaries];
    public static readonly string?[] Depts = [null, "SALES", "ADMIN"];
    public static readonly int[] ClosableYears = [2025, 2026];

    public abstract record Op;

    public sealed record PostOp(int Day, TestLine[] Lines, string Balancing) : Op;

    public sealed record ClosePeriodOp(int Year, int Month) : Op;

    public sealed record ReopenPeriodOp(int Year, int Month) : Op;

    /// <summary>Closes January–November of the year, each its own plan (an already closed month is refused and skipped).</summary>
    public sealed record CloseMonthsOp(int Year) : Op;

    public sealed record YearCloseOp(int Year) : Op;

    public sealed record YearReopenOp(int Year) : Op;

    public sealed record HardCloseOp(int Year) : Op;

    /// <summary>
    /// Closes January–November of the year, then year-end.close: a close that can commit, so reopens and hard closes of
    /// a closed year (and the previous-year rules) are reached often enough (each needs a closed year first).
    /// </summary>
    public sealed record FullCloseOp(int Year) : Op;

    private static readonly Gen<TestLine> LineGen =
        Gen.Select(Gen.OneOf(Chart), Gen.Int[-300_000, 300_000], Gen.OneOf(Depts), (account, cents, dept) => new TestLine(account, cents == 0 ? 0.01m : cents / 100m, dept));

    public static readonly Gen<Op> OpGen = Gen.Frequency(
        (8, Gen.Select(Gen.Int[0, (365 * 3) - 1], LineGen.Array[1, 3], Gen.OneOf(Chart), (day, lines, balancing) => (Op)new PostOp(day, lines, balancing))),
        (2, Gen.Select(Gen.OneOf(2025, 2026, 2027), Gen.Int[1, 12], (y, m) => (Op)new ClosePeriodOp(y, m))),
        (2, Gen.Select(Gen.OneOf(2025, 2026, 2027), Gen.Int[1, 12], (y, m) => (Op)new ReopenPeriodOp(y, m))),
        (2, Gen.OneOf(ClosableYears).Select(y => (Op)new CloseMonthsOp(y))),
        (3, Gen.OneOf(ClosableYears).Select(y => (Op)new YearCloseOp(y))),
        (4, Gen.OneOf(ClosableYears).Select(y => (Op)new FullCloseOp(y))),
        (3, Gen.OneOf(ClosableYears).Select(y => (Op)new YearReopenOp(y))),
        (3, Gen.OneOf(ClosableYears).Select(y => (Op)new HardCloseOp(y))));

    public static readonly Gen<Op[]> Sequences = OpGen.Array[1, 30];

    public static DateOnly Start(int year) => new(year, 1, 1);

    public static DateOnly End(int year) => new(year, 12, 31);

    public static readonly DateTimeOffset StartAt = new(2026, 1, 1, 8, 0, 0, TimeSpan.Zero);

    /// <summary>The chart (with 2950 and fiscal years 2025–2027) and the year-end result account 2950.</summary>
    public static Command[] Setup() =>
    [
        .. ReportingTestData.Setup(withFiscalYear2025: true),
        Account(Retained, "Retained earnings", AccountCategory.Equity, Fixed(19)),
        new OpenFiscalYear(Fixed(26), new DateOnly(2027, 1, 1)),
        new SetLedgerSetup(Fixed(27), YearEndResultAccount: Retained),
    ];

    /// <summary>The plans of one operation, with deterministic ids from <paramref name="next"/>.</summary>
    public static Command[] Commands(Op op, Func<Guid> next) => op switch
    {
        PostOp p => [Post(p, next())],
        ClosePeriodOp c => [new ClosePeriod(next(), new DateOnly(c.Year, c.Month, 1))],
        ReopenPeriodOp r => [new ReopenPeriod(next(), new DateOnly(r.Year, r.Month, 1))],
        CloseMonthsOp m => [.. Enumerable.Range(1, 11).Select(month => (Command)new ClosePeriod(next(), new DateOnly(m.Year, month, 1)))],
        YearCloseOp y => [new CloseFiscalYear(next(), Start(y.Year))],
        YearReopenOp y => [new ReopenFiscalYear(next(), Start(y.Year), "Property reopen")],
        HardCloseOp y => [new HardCloseFiscalYear(next(), Start(y.Year), "Property hard close")],
        FullCloseOp f => [.. Commands(new CloseMonthsOp(f.Year), next), new CloseFiscalYear(next(), Start(f.Year))],
        _ => throw new ArgumentOutOfRangeException(nameof(op)),
    };

    private static PostTestEntry Post(PostOp p, Guid id)
    {
        var lines = p.Lines.ToList();
        var sum = lines.Sum(l => l.Amount);
        if (sum != 0m)
        {
            lines.Add(new TestLine(p.Balancing, -sum));
        }

        return new PostTestEntry(id, new DateOnly(2025, 1, 1).AddDays(p.Day), "P", lines);
    }

    /// <summary>The context of a step: a person signed in now (hard close needs a recent sign-in).</summary>
    public static CommandContext Context(DateTimeOffset now) => TestContexts.SignedIn(now);
}

/// <summary>
/// docs/specs/year-end-close.md invariants YE100–YE107 (#71, increment B) in memory: random postings (every category, DEPT
/// on some lines, dated 2025–2027), closes and reopens of their months, and year-end.close, year-end.reopen and
/// year-end.hard-close of 2025 and 2026. Every operation is simulated then executed; the oracles are computed from the
/// committed journal, not from the implementation's reads.
/// </summary>
public sealed class YearEndBPropertyTests
{
    private static T Sync<T>(Task<T> task) => task.GetAwaiter().GetResult();

    private static decimal Value(ReportResult result, string row, string column) =>
        result.Rows.FirstOrDefault(r => r.Code == row) is { } found ? Assert.Single(found.Cells, c => c.Column == column).Amount ?? 0m : 0m;

    private static YearEndState? State(InMemoryKernel kernel, int year) => kernel.State<YearEndState>(LedgerStreams.YearEnd(Company, YearEndOps.Start(year)));

    private static YearEndStatus Status(InMemoryKernel kernel, int year) => State(kernel, year)?.Status ?? YearEndStatus.Open;

    private static (string, string?, string?, string?, string?, decimal)[] LinesOf(JournalEntry entry) =>
        [.. entry.Lines.Select(l => (l.Account, l.Dimensions.Global1, l.Dimensions.Global2, l.Dimensions.Global3, l.Dimensions.Global4, l.Amount.Amount))];

    private static string Describe(ExecutionResult r) => Json(r.Steps.Select(s => new
    {
        command = ContractNameAttribute.Of(s.Command.GetType()),
        events = s.Events.Select(e => new { stream = e.Stream.ToString(), e.Event }),
        journal = s.JournalEntries.Select(e => new { e.PostingDate, e.DocumentNo, e.Description, e.Closing, lines = e.Lines }),
        errors = s.Errors,
        warnings = s.Warnings,
    }));

    private static decimal B(IEnumerable<JournalEntry> entries, string account, DateOnly date) =>
        entries.Where(e => e.PostingDate <= date).SelectMany(e => e.Lines).Where(l => l.Ledger is null && l.Account == account).Sum(l => l.Amount.Amount);

    private static readonly DateOnly[] SampleDates =
    [
        new(2025, 6, 30), new(2025, 12, 30), new(2025, 12, 31), new(2026, 1, 1), new(2026, 7, 15), new(2026, 12, 30), new(2026, 12, 31), new(2027, 1, 1), new(2027, 12, 31),
    ];

    [Fact]
    public void The_generators_operations_can_commit_each_year_end_command()
    {
        // The property's ops, contexts and setup in a fixed order, so a refusal here points at the code, not at chance: a
        // full close of 2025 and 2026, a reopen of 2026 and a full close again, then the hard closes of 2025 and 2026.
        var clock = new TestClock(YearEndOps.StartAt);
        var kernel = new InMemoryKernel(ModuleCatalog.Build(YearEndLedgerData.LedgerModules()), clock);
        Given(kernel, YearEndOps.Setup());
        var n = 0;
        Guid Next() => new($"7e100000-0000-4000-8000-{++n:D12}");
        YearEndOps.Op[] script =
        [
            new YearEndOps.PostOp(100, [new TestLine(Revenue, -1000.00m, "SALES"), new TestLine(Salaries, 400.00m, "ADMIN")], Bank),
            new YearEndOps.FullCloseOp(2025),
            new YearEndOps.PostOp(500, [new TestLine(Revenue, -700.00m, "SALES")], Bank),
            new YearEndOps.FullCloseOp(2026),
            new YearEndOps.YearReopenOp(2026),
            new YearEndOps.FullCloseOp(2026),
            new YearEndOps.HardCloseOp(2025),
            new YearEndOps.HardCloseOp(2026),
        ];

        var committed = new List<string>();
        foreach (var op in script)
        {
            foreach (var command in YearEndOps.Commands(op, Next))
            {
                clock.Now = clock.Now.AddMinutes(1);
                var result = kernel.Execute(YearEndOps.Context(clock.Now), CommandPlan.Of(command));
                var name = ContractNameAttribute.Of(command.GetType())!;
                if (name.StartsWith("year-end.", StringComparison.Ordinal))
                {
                    Assert.True(result.Committed, $"{op} {name}: {Json(result.Errors)}");
                    committed.Add(name);
                }
            }
        }

        Assert.Equal(
            ["year-end.close", "year-end.close", "year-end.reopen", "year-end.close", "year-end.hard-close", "year-end.hard-close"],
            committed);
    }

    [Fact]
    public void YE100_to_YE107_year_end_invariants_hold_over_random_sequences()
    {
        // Teeth: across the samples each year-end command commits at least once (a kernel that refuses them all would
        // satisfy every invariant vacuously), and none is ever refused as an unknown command.
        var committed = new int[3];
        YearEndOps.Sequences.Sample(
            ops =>
            {
                var clock = new TestClock(YearEndOps.StartAt);
                var kernel = new InMemoryKernel(ModuleCatalog.Build(YearEndLedgerData.LedgerModules()), clock);
                Given(kernel, YearEndOps.Setup());
                var lastClose = new Dictionary<int, (string, string?, string?, string?, string?, decimal)[]>();
                var changedSinceClose = new Dictionary<int, bool> { [2025] = false, [2026] = false };

                foreach (var op in ops)
                {
                    foreach (var command in YearEndOps.Commands(op, Guid.NewGuid))
                    {
                        clock.Now = clock.Now.AddMinutes(1);
                        var context = YearEndOps.Context(clock.Now);
                        var statusBefore = new[] { 2025, 2026, 2027 }.ToDictionary(y => y, y => Status(kernel, y));
                        var journalBefore = kernel.Journal.Count;
                        var logBefore = kernel.Log.Count;

                        var simulated = kernel.Simulate(context, CommandPlan.Of(command));
                        Assert.Equal(logBefore, kernel.Log.Count);
                        var executed = kernel.Execute(context, CommandPlan.Of(command));

                        // YE105: simulate equals execute, refusals included (the collected errors in the same order).
                        Assert.Equal(Describe(simulated), Describe(executed));
                        Assert.DoesNotContain(executed.Errors, e => e.Code == KernelErrorCodes.UnknownCommand);
                        if (executed.Committed)
                        {
                            switch (command)
                            {
                                case CloseFiscalYear:
                                    Interlocked.Increment(ref committed[0]);
                                    break;
                                case ReopenFiscalYear:
                                    Interlocked.Increment(ref committed[1]);
                                    break;
                                case HardCloseFiscalYear:
                                    Interlocked.Increment(ref committed[2]);
                                    break;
                            }
                        }

                        var posted = kernel.Journal.Skip(journalBefore).Select(p => p.Entry).ToArray();

                        // YE101: every entry balances; closing and reversal entries included.
                        Assert.All(posted, e => Assert.Equal(0m, e.Lines.Where(l => l.Ledger is null).Sum(l => l.Amount.Amount)));

                        // YE104: no ordinary entry in a year closed or hard-closed when it committed; no period of such a
                        // year reopened except by year-end.reopen's plan; pendingReversal false after every commit.
                        foreach (var entry in posted.Where(e => !e.Closing))
                        {
                            Assert.True(
                                !statusBefore.TryGetValue(entry.PostingDate.Year, out var s) || s == YearEndStatus.Open,
                                $"{ContractNameAttribute.Of(command.GetType())} posted on {entry.PostingDate} into a {s} year.");
                        }

                        if (command is ReopenPeriod reopen && statusBefore.GetValueOrDefault(reopen.Start.Year) != YearEndStatus.Open)
                        {
                            Assert.False(executed.Committed, $"period.reopen {reopen.Start} of a {statusBefore[reopen.Start.Year]} year committed.");
                        }

                        Assert.All(new[] { 2025, 2026, 2027 }, y => Assert.False(State(kernel, y)?.PendingReversal ?? false));

                        if (!executed.Committed)
                        {
                            Assert.Equal(journalBefore, kernel.Journal.Count);
                            continue;
                        }

                        foreach (var entry in posted.Where(e => !e.Closing && changedSinceClose.ContainsKey(e.PostingDate.Year)))
                        {
                            changedSinceClose[entry.PostingDate.Year] = true;
                        }

                        switch (command)
                        {
                            case CloseFiscalYear close:
                            {
                                var year = close.Start.Year;
                                var closed = Assert.Single(executed.Events.Select(e => e.Event).OfType<YearClosed>());
                                var entry = posted.SingleOrDefault(e => e.Closing);

                                // YE103: the lines are the rule over the year's committed entries; with no ordinary entry
                                // dated in the year since the last close, exactly the last close's lines.
                                var oracleBefore = OracleLinesBefore(kernel, year, entry);
                                Assert.Equal(Json(oracleBefore), Json(entry is null ? [] : LinesOf(entry)));
                                if (lastClose.TryGetValue(year, out var previous) && !changedSinceClose[year])
                                {
                                    Assert.Equal(Json(previous), Json(entry is null ? [] : LinesOf(entry)));
                                }

                                lastClose[year] = entry is null ? [] : LinesOf(entry);
                                changedSinceClose[year] = false;

                                // YE100: every P&L key nets to 0 over the year, closing entries included; 2950 moved by −result;
                                // result = IS RESULT YTD at the year end (closing entries excluded).
                                var rows = Sync(kernel.ReadCommittedAsync(TestContexts.Default, r => r.LedgerBalances(YearEndOps.Start(year), YearEndOps.End(year), ClosingEntries.Include), CancellationToken.None)).Rows;
                                Assert.DoesNotContain(rows, r => YearEndOps.ProfitAndLoss.Contains(r.Account));
                                Assert.Equal(-closed.Result, entry?.Lines.Where(l => l.Account == Retained).Sum(l => l.Amount.Amount) ?? 0m);
                                var income = Sync(Reports(kernel).RunAsync(StandardReports.IncomeStatement, Period(YearEndOps.Start(year), YearEndOps.End(year)), CancellationToken.None));
                                Assert.Equal(closed.Result, Value(income, "RESULT", "YTD"));
                                Assert.Equal(-kernel.Journal.Where(p => !p.Entry.Closing && p.Entry.PostingDate.Year == year).SelectMany(p => p.Entry.Lines).Where(l => YearEndOps.ProfitAndLoss.Contains(l.Account)).Sum(l => l.Amount.Amount), closed.Result);
                                break;
                            }

                            case ReopenFiscalYear reopenYear when posted.Length > 0:
                            {
                                // YE102: B(a, d) equals the balance without the reversed closing entry and its reversal.
                                var reversed = Assert.Single(posted);
                                var without = kernel.Journal.Select(p => p.Entry).Where(e => !(e.Closing && e.DocumentNo == reversed.DocumentNo && e.PostingDate.Year == reopenYear.Start.Year)).ToArray();
                                var all = kernel.Journal.Select(p => p.Entry).ToArray();
                                foreach (var account in YearEndOps.Chart)
                                {
                                    foreach (var date in SampleDates)
                                    {
                                        Assert.Equal(B(without, account, date), B(all, account, date));
                                    }
                                }

                                break;
                            }
                        }
                    }
                }

                AssertReportsAgree(kernel);

                // YE106: replay rebuilds identical state, year-end state included, and balances in all three modes.
                var replayed = kernel.Replay();
                Assert.Equal(
                    Json(kernel.Streams().OrderBy(s => s.Key.ToString(), StringComparer.Ordinal).Select(s => new { k = s.Key.ToString(), s.Value.State })),
                    Json(replayed.Streams().OrderBy(s => s.Key.ToString(), StringComparer.Ordinal).Select(s => new { k = s.Key.ToString(), s.Value.State })));
                foreach (var mode in new[] { ClosingEntries.Include, ClosingEntries.Exclude, ClosingEntries.Only })
                {
                    foreach (var year in new[] { 2025, 2026, 2027 })
                    {
                        Assert.Equal(
                            Sync(kernel.ReadCommittedAsync(TestContexts.Default, r => r.LedgerBalances(YearEndOps.Start(year), YearEndOps.End(year), mode), CancellationToken.None)),
                            Sync(replayed.ReadCommittedAsync(TestContexts.Default, r => r.LedgerBalances(YearEndOps.Start(year), YearEndOps.End(year), mode), CancellationToken.None)));
                    }
                }

                Assert.Equal(Json(kernel.Journal.Select(p => p.Entry.Closing)), Json(replayed.Journal.Select(p => p.Entry.Closing)));
            },
            iter: 60);

        Assert.True(committed.All(c => c > 0), $"Committed close / reopen / hard-close across the samples: {string.Join(" / ", committed)}; each must commit at least once.");
    }

    /// <summary>The rule's lines over the year's committed entries other than <paramref name="closing"/> itself.</summary>
    private static (string, string?, string?, string?, string?, decimal)[] OracleLinesBefore(InMemoryKernel kernel, int year, JournalEntry? closing)
    {
        var lines = kernel.Journal
            .Where(p => !ReferenceEquals(p.Entry, closing) && !(closing is not null && p.Entry.Closing && p.Entry.DocumentNo == closing.DocumentNo))
            .Where(p => p.Entry.PostingDate.Year == year)
            .SelectMany(p => p.Entry.Lines)
            .Where(l => l.Ledger is null && YearEndOps.ProfitAndLoss.Contains(l.Account))
            .GroupBy(l => (l.Account, l.Dimensions.Global1, l.Dimensions.Global2, l.Dimensions.Global3, l.Dimensions.Global4))
            .Select(g => (g.Key.Account, g.Key.Global1, g.Key.Global2, g.Key.Global3, g.Key.Global4, Amount: -g.Sum(l => l.Amount.Amount)))
            .Where(l => l.Amount != 0m)
            .OrderBy(l => l.Account, StringComparer.Ordinal)
            .ThenBy(l => l.Global1, StringComparer.Ordinal)
            .ThenBy(l => l.Global2, StringComparer.Ordinal)
            .ThenBy(l => l.Global3, StringComparer.Ordinal)
            .ThenBy(l => l.Global4, StringComparer.Ordinal)
            .ToList();
        var sum = lines.Sum(l => l.Amount);
        if (sum != 0m)
        {
            lines.Add((Retained, null, null, null, null, -sum));
        }

        return [.. lines];
    }

    /// <summary>
    /// YE107: BS balances at every sample date; BS RESULT at D is the sum over the years of their result up to D, counting a
    /// year as 0 when its closing entry holds and is dated on or before D; TB closing per account equals LedgerBalances with
    /// Include; IS (Exclude) equals the result of the same books without closing entries.
    /// </summary>
    private static void AssertReportsAgree(InMemoryKernel kernel)
    {
        var entries = kernel.Journal.Select(p => p.Entry).ToArray();
        foreach (var date in SampleDates)
        {
            var bs = Sync(Reports(kernel).RunAsync(StandardReports.BalanceSheet, Period(null, date), CancellationToken.None));
            Assert.Empty(bs.Checks.UnbalancedColumns);

            var expectedResult = 0m;
            foreach (var year in new[] { 2025, 2026, 2027 }.Where(y => YearEndOps.Start(y) <= date))
            {
                var holding = Status(kernel, year) != YearEndStatus.Open && State(kernel, year)?.DocumentNo is not null && YearEndOps.End(year) <= date;
                var closedWithoutEntry = Status(kernel, year) != YearEndStatus.Open && State(kernel, year)?.DocumentNo is null && YearEndOps.End(year) <= date;
                if (holding || closedWithoutEntry)
                {
                    continue;
                }

                var to = date < YearEndOps.End(year) ? date : YearEndOps.End(year);
                expectedResult -= entries.Where(e => !e.Closing && e.PostingDate >= YearEndOps.Start(year) && e.PostingDate <= to)
                    .SelectMany(e => e.Lines).Where(l => YearEndOps.ProfitAndLoss.Contains(l.Account)).Sum(l => l.Amount.Amount);
            }

            Assert.Equal(expectedResult, Value(bs, "RESULT", "BALANCE"));

            var tb = Sync(Reports(kernel).RunAsync(StandardReports.TrialBalance, Period(new DateOnly(date.Year, date.Month, 1), date), CancellationToken.None));
            var balances = Sync(kernel.ReadCommittedAsync(TestContexts.Default, r => r.LedgerBalances(new DateOnly(2025, 1, 1), date, ClosingEntries.Include), CancellationToken.None)).Rows
                .GroupBy(r => r.Account).ToDictionary(g => g.Key, g => g.Sum(r => r.Net));
            foreach (var account in YearEndOps.Chart)
            {
                Assert.Equal(balances.GetValueOrDefault(account), Value(tb, "ACCOUNTS:" + account, "CLOSING"));
            }
        }

        foreach (var year in new[] { 2025, 2026, 2027 })
        {
            var income = Sync(Reports(kernel).RunAsync(StandardReports.IncomeStatement, Period(YearEndOps.Start(year), YearEndOps.End(year)), CancellationToken.None));
            var withoutClosing = -entries.Where(e => !e.Closing && e.PostingDate.Year == year).SelectMany(e => e.Lines).Where(l => YearEndOps.ProfitAndLoss.Contains(l.Account)).Sum(l => l.Amount.Amount);
            Assert.Equal(withoutClosing, Value(income, "RESULT", "YTD"));
        }
    }
}
