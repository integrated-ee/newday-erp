using System.Text.Json;
using NewDay.Kernel.Testing;
using static NewDay.Kernel.Postgres.Tests.Balances;
using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;
using static NewDay.Kernel.Postgres.Tests.YearEndGivens;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>
/// docs/specs/year-end-close.md section 8 (#71, increment A) on both kernels: the closing mark (YE84–YE86), the
/// <see cref="IReadContext.LedgerBalances"/> read with its overlay and recorded read (YE87, YE88, YE90), the closing
/// filter of every journal read (YE91) and the <c>closing</c> key of the balance projection with rebuild and replay
/// (YE94). test.close is the test module's registered closing command; test.post is not one. Expected values are the
/// spec's hand-computed numbers or sums over the journal lines the test itself committed (<see cref="BalanceBooks"/>).
/// </summary>
public abstract class ClosingEntryScenarios(Func<TimeProvider, IKernelFactory> factoryOf)
{
    private const string NotAllowed = "kernel.closing-entry-not-allowed";

    private static readonly DateOnly Jan1 = D(2026, 1, 1);
    private static readonly DateOnly Dec31 = D(2026, 12, 31);

    private Task<BalanceWorld> StartAsync() =>
        BalanceWorld.StartAsync(factoryOf, new BalanceTestModule(), new LedgerModule(), new ClosingTestModule());

    /// <summary>The Givens' entries, each its own posting.</summary>
    private async Task<BalanceWorld> GivensAsync()
    {
        var world = await StartAsync();
        await world.GivenAsync(Entries());
        return world;
    }

    /// <summary>YE84's given: the Givens, then YE2026-12 posted by test.close.</summary>
    private async Task<(BalanceWorld World, TestClose Close)> ClosedAsync()
    {
        var world = await GivensAsync();
        var close = Close(Ye2026);
        await world.GivenAsync(close);
        return (world, close);
    }

    private static ExplainService Explainer(BalanceWorld world) => new(world.Kernel.Catalog, world.Kernel.History);

    private static ICommittedReads Committed(BalanceWorld world) =>
        world.Kernel.Kernel as ICommittedReads ?? throw new InvalidOperationException("The kernel under test reads no committed state.");

    private static async Task<long> SequenceOfAsync(BalanceWorld world, Guid commandId) =>
        Assert.Single(await world.Kernel.PostedEntriesAsync(), p => p.CommandId == commandId).Sequence;

    private static void AssertLedgerRows(IEnumerable<LedgerBalanceRow> expected, IEnumerable<LedgerBalanceRow> actual) =>
        Assert.Equal(Text(expected), Text(actual));

    private static (string Account, decimal Amount, string? G1, string? G2, string? G3, string? G4, long SetId, string? Ledger)[] Lines(JournalEntry entry) =>
        [.. entry.Lines.Select(l => (l.Account, l.Amount.Amount, l.Dimensions.Global1, l.Dimensions.Global2, l.Dimensions.Global3, l.Dimensions.Global4, l.Dimensions.DimensionSetId, l.Ledger))];

    // ---- YE84–YE86: the closing mark -------------------------------------------------------------------------------

    [Fact]
    public async Task YE84_a_registered_closing_command_commits_an_entry_stored_and_explained_as_closing()
    {
        // [SCENARIO] YE84: test.close with Closing = true is committed; the stored entry has closing true (memory and
        // PostgreSQL); the kernel explain of the entry and of its lines says so. The ordinary entries stay unmarked, so an
        // implementation that marks everything (or nothing) fails.
        var (world, close) = await ClosedAsync();
        await using var _ = world;

        var posted = await world.Kernel.PostedEntriesAsync();
        var closing = Assert.Single(posted, p => p.CommandId == close.CommandId);
        Assert.True(closing.Entry.Closing, "The stored closing entry must carry the mark.");
        Assert.Equal(Lines(ClosingTestModule.EntryOf(Ye2026, true)), Lines(closing.Entry));
        Assert.Equal(("YE2026-12", Dec31), (closing.Entry.DocumentNo, closing.Entry.PostingDate));
        Assert.All(posted.Where(p => p.CommandId != close.CommandId), p => Assert.False(p.Entry.Closing, $"Entry {p.Entry.DocumentNo} is ordinary."));
        Assert.True(Assert.Single(world.Books.Entries, b => b.Entry.DocumentNo == "YE2026-12").Entry.Closing, "The command result must return the entry marked closing.");

        var explainer = Explainer(world);
        var entry = Assert.Single((await explainer.ExplainAsync(Ctx, new ExplainRequest(new EntryTarget(closing.Sequence)), Ct))!.Entries);
        Assert.Equal(4, entry.Lines.Count);
        Assert.True(entry.Closing, "The explained closing entry must say closing (ExplainedEntry.Closing, YEE6).");
        Assert.All(entry.Lines, l => Assert.True(l.Closing, $"Explained line {l.Index} of the closing entry must say closing."));
        Assert.Equal(ClosingTestModule.CloseName, entry.Command.CommandName);
        var line = Assert.Single((await explainer.ExplainAsync(Ctx, new ExplainRequest(new JournalLineTarget(closing.Sequence, 0)), Ct))!.Entries);
        Assert.True(Assert.Single(line.Lines).Closing);
        Assert.True(line.Closing, "The entry of an explained closing line says closing too.");
        Assert.Equal(ClosingTestModule.CloseName, line.Command.CommandName);

        var e7 = Assert.Single(posted, p => p.Entry.DocumentNo == "INV-3");
        var ordinary = Assert.Single((await explainer.ExplainAsync(Ctx, new ExplainRequest(new EntryTarget(e7.Sequence)), Ct))!.Entries);
        Assert.False(ordinary.Closing, "An ordinary explained entry is not closing.");
        Assert.All(ordinary.Lines, l => Assert.False(l.Closing, "An ordinary entry's explained lines are not closing."));
    }

    [Fact]
    public async Task YE84_simulating_the_closing_command_returns_exactly_what_executing_commits_and_writes_nothing()
    {
        // [SCENARIO] YE84 with K3 (design rule 3): the simulation of test.close returns the marked entry and writes
        // nothing (no entry, no projection row); executing right after commits exactly that entry.
        await using var world = await GivensAsync();
        var rowsBefore = await world.RowsAsync();
        var entriesBefore = (await world.Kernel.PostedEntriesAsync()).Count;
        var close = Close(Ye2026);

        var simulated = await world.Kernel.SimulateAsync(close);

        Assert.True(simulated.Succeeded, Canon.Json(simulated.Errors));
        Assert.False(simulated.Committed);
        var previewed = Assert.Single(simulated.JournalEntries);
        Assert.True(previewed.Closing);
        Assert.Equal(entriesBefore, (await world.Kernel.PostedEntriesAsync()).Count);
        AssertRows(rowsBefore, await world.RowsAsync());

        var executed = await world.RunAsync(close);

        Assert.True(executed.Committed, Canon.Json(executed.Errors));
        var committed = Assert.Single(executed.JournalEntries);
        Assert.Equal((previewed.Closing, previewed.PostingDate, previewed.DocumentNo), (committed.Closing, committed.PostingDate, committed.DocumentNo));
        Assert.Equal(Lines(previewed), Lines(committed));
    }

    [Fact]
    public async Task YE85_an_unregistered_command_posting_a_closing_entry_is_refused_closing_command_and_nothing_is_written()
    {
        // [SCENARIO] YE85: test.post with an entry marked closing → kernel.closing-entry-not-allowed (no field, rule
        // closing-command, args command test.post). Executed or simulated, nothing is written.
        await using var world = await GivensAsync();
        var rowsBefore = await world.RowsAsync();
        var entriesBefore = (await world.Kernel.PostedEntriesAsync()).Count;
        var command = new TestPost(Guid.NewGuid(), [Ye2026], Closing: true);

        foreach (var result in new[] { await world.Kernel.SimulateAsync(command), await world.RunAsync(command) })
        {
            Assert.False(result.Committed);
            var error = Assert.Single(result.Errors);
            Assert.Equal((NotAllowed, (string?)null, "closing-command"), (error.Code, error.Field, error.Rule));
            Assert.Equal(new Dictionary<string, string> { ["command"] = ClosingTestModule.PostName }, error.Args);
            Assert.Null(error.Suggestion);
        }

        Assert.Equal(entriesBefore, (await world.Kernel.PostedEntriesAsync()).Count);
        AssertRows(rowsBefore, await world.RowsAsync());

        // The same command without the mark is an ordinary posting and commits: the refusal is about the mark only.
        await world.GivenAsync(new TestPost(Guid.NewGuid(), [E(D(2026, 12, 15), "OK", L(Bank, 1m), L(Revenue, -1m))]));
    }

    [Fact]
    public async Task YE85_a_closing_entry_with_a_parallel_ledger_line_is_refused_closing_primary_ledger_even_from_a_closing_command()
    {
        // [SCENARIO] YE85: test.close with a closing entry that balances per ledger but holds IFRS lines →
        // kernel.closing-entry-not-allowed with rule closing-primary-ledger, args command test.close. Nothing written.
        await using var world = await GivensAsync();
        var rowsBefore = await world.RowsAsync();
        var entriesBefore = (await world.Kernel.PostedEntriesAsync()).Count;
        var withIfrs = E(Dec31, "YE2026-12", [.. Ye2026.Lines, L(Revenue, 10m, ledger: "IFRS"), L(Retained, -10m, ledger: "IFRS")]);
        var command = Close(withIfrs);

        foreach (var result in new[] { await world.Kernel.SimulateAsync(command), await world.RunAsync(command) })
        {
            Assert.False(result.Committed);
            var error = Assert.Single(result.Errors);
            Assert.Equal((NotAllowed, (string?)null, "closing-primary-ledger"), (error.Code, error.Field, error.Rule));
            Assert.Equal(new Dictionary<string, string> { ["command"] = ClosingTestModule.CloseName }, error.Args);
        }

        Assert.Equal(entriesBefore, (await world.Kernel.PostedEntriesAsync()).Count);
        AssertRows(rowsBefore, await world.RowsAsync());
    }

    [Fact]
    public async Task YE85_a_refused_closing_step_rolls_back_the_whole_plan()
    {
        // [SCENARIO] YE85 (atomic plans): a plan whose first step posts an ordinary entry and whose second step is
        // test.post with a closing entry is refused as a whole; neither entry is written.
        await using var world = await GivensAsync();
        var rowsBefore = await world.RowsAsync();

        var result = await world.RunAsync(Post(D(2026, 12, 12), "FIRST", Bank, Revenue, 5m), new TestPost(Guid.NewGuid(), [Ye2026], Closing: true));

        Assert.False(result.Committed);
        Assert.Contains(result.Errors, e => e.Code == NotAllowed && e.Rule == "closing-command");
        AssertRows(rowsBefore, await world.RowsAsync());
    }

    [Fact]
    public async Task YE86_the_reversal_of_a_closing_entry_is_closing_too_and_only_a_closing_command_may_post_it()
    {
        // [SCENARIO] YE86: JournalEntry.Reverse of YE2026-12 posted by the registered closing command commits marked
        // closing, with every line negated; posted by test.post it is refused as YE85 (the mark survives Reverse).
        var (world, _) = await ClosedAsync();
        await using var __ = world;

        var refused = await world.RunAsync(new TestPost(Guid.NewGuid(), [Ye2026], Closing: true, Reverse: true));
        Assert.False(refused.Committed);
        Assert.Equal((NotAllowed, "closing-command"), (Assert.Single(refused.Errors).Code, refused.Errors[0].Rule));

        var reversal = new TestClose(Guid.NewGuid(), [Ye2026], Reverse: true);
        await world.GivenAsync(reversal);

        var stored = Assert.Single(await world.Kernel.PostedEntriesAsync(), p => p.CommandId == reversal.CommandId).Entry;
        Assert.True(stored.Closing, "The reversal of a closing entry is a closing entry.");
        Assert.Equal(("YE2026-12", Dec31), (stored.DocumentNo, stored.PostingDate));
        Assert.Equal(
            [(Revenue, -1500.00m, "SALES"), (Purchases, 300.00m, "ADMIN"), (Salaries, 800.00m, "ADMIN"), (Retained, 400.00m, (string?)null)],
            stored.Lines.Select(l => (l.Account, l.Amount.Amount, l.Dimensions.Global1)).ToArray());

        // After the close and its reversal every balance is what it was before the close (YE50's property, in A).
        var reads = Committed(world);
        AssertLedgerRows(Before2026, (await reads.ReadCommittedAsync(Ctx, r => r.LedgerBalances(Jan1, Dec31, ClosingEntries.Include), Ct)).Rows);
        Assert.Empty((await reads.ReadCommittedAsync(Ctx, r => r.LedgerBalances(Jan1, Dec31, ClosingEntries.Only), Ct)).Rows);
    }

    // ---- YE87, YE88, YE90: the LedgerBalances read -----------------------------------------------------------------

    [Fact]
    public async Task YE87_a_handler_reads_the_net_per_account_and_global_slots_sorted_in_all_three_modes()
    {
        // [SCENARIO] YE87: LedgerBalances(2026-01-01, 2026-12-31, Include) over the Givens gives exactly 1000 2940.00;
        // 1200 620.00; 2100 −300.00; 2410 −360.00; 2900 −2500.00; 3000 (SALES) −1500.00; 4000 (ADMIN) 300.00; 4100 (ADMIN)
        // 800.00. After YE84 3000, 4000 and 4100 are gone and 2950 −400.00 is there; Exclude gives the rows before YE84;
        // Only gives YE2026-12's lines.
        await using var world = await GivensAsync();

        var before = await world.RunAsync(new TestReadBalances(Guid.NewGuid(), Jan1, Dec31, ClosingEntries.Include));
        Assert.True(before.Committed, Canon.Json(before.Errors));
        AssertLedgerRows(Before2026, ReadRows(before));

        await world.GivenAsync(Close(Ye2026));

        var expected = new Dictionary<ClosingEntries, LedgerBalanceRow[]>
        {
            [ClosingEntries.Include] = After2026,
            [ClosingEntries.Exclude] = Before2026,
            [ClosingEntries.Only] = Only2026,
        };
        foreach (var (mode, rows) in expected)
        {
            var read = await world.RunAsync(new TestReadBalances(Guid.NewGuid(), Jan1, Dec31, mode));
            Assert.True(read.Committed, Canon.Json(read.Errors));
            AssertLedgerRows(rows, ReadRows(read));
            AssertLedgerRows(world.Books.LedgerBalances(Ctx.Company, Jan1, Dec31, mode), ReadRows(read));
        }
    }

    [Fact]
    public async Task YE87_the_read_is_of_the_range_the_primary_ledger_and_the_company_only_and_leaves_out_keys_netting_to_zero()
    {
        // [SCENARIO] YE87 (decision 18: "the net per (account, global slots 1–4) of the primary ledger over [from, to]
        // … non-zero keys only"): lines dated 31 Dec 2025 and 1 Jan 2027, IFRS lines, another company's posting and a key
        // whose lines net to zero (1200 slot 2 P1 +5 / −5) never show; two slot-2 values of one account are two rows,
        // null before a value.
        await using var world = await GivensAsync();
        await world.GivenAsync(
            Post(E(D(2025, 12, 31), "OLD", L(Bank, 7m), L(Revenue, -7m, "SALES"))),
            Post(E(D(2027, 1, 1), "NEW", L(Bank, 9m), L(Revenue, -9m, "SALES"))),
            Post(E(D(2026, 6, 1), "IFRS", L(Bank, 11m, ledger: "IFRS"), L(Revenue, -11m, ledger: "IFRS"))),
            Post(E(D(2026, 6, 2), "ZERO", L(Receivables, 5m, "SALES", "P1"), L(Receivables, -5m, "SALES", "P1"))),
            Post(E(D(2026, 6, 3), "SLOT2", L(Purchases, 2m, "ADMIN", "P1"), L(Payables, -2m))));
        await world.GivenAsync(OtherCompany(), Post(D(2026, 6, 1), "X", Bank, Revenue, 1000m));

        var read = await world.RunAsync(new TestReadBalances(Guid.NewGuid(), Jan1, Dec31, ClosingEntries.Include));

        LedgerBalanceRow[] expected =
        [
            Lb(Bank, 2940.00m), Lb(Receivables, 620.00m), Lb(Payables, -302.00m), Lb(Vat, -360.00m), Lb(Capital, -2500.00m),
            Lb(Revenue, -1500.00m, "SALES"), Lb(Purchases, 300.00m, "ADMIN"), new(Purchases, "ADMIN", "P1", null, null, 2.00m), Lb(Salaries, 800.00m, "ADMIN"),
        ];
        AssertLedgerRows(expected, ReadRows(read));
    }

    [Fact]
    public async Task YE87_a_read_from_after_to_is_a_handler_bug_and_throws_ArgumentException()
    {
        // [SCENARIO] YE87 / Model: from > to throws ArgumentException (a bug in the handler, not a business refusal).
        await using var world = await GivensAsync();

        await Assert.ThrowsAnyAsync<ArgumentException>(() =>
            Committed(world).ReadCommittedAsync(Ctx, r => r.LedgerBalances(Dec31, Jan1, ClosingEntries.Include), Ct));
        var oneDay = await Committed(world).ReadCommittedAsync(Ctx, r => r.LedgerBalances(D(2026, 12, 10), D(2026, 12, 10), ClosingEntries.Include), Ct);
        AssertLedgerRows([Lb(Receivables, 620.00m), Lb(Vat, -120.00m), Lb(Revenue, -500.00m, "SALES")], oneDay.Rows);
    }

    [Fact]
    public async Task YE88_a_later_step_reads_the_entries_of_earlier_steps_of_its_plan_simulated_and_executed()
    {
        // [SCENARIO] YE88: step 1 test.posts 3000 −10.00 (SALES) / 1000 +10.00 on 15 Dec; step 2 reads LedgerBalances for
        // December. It sees 3000 at −510.00 (E7's −500.00 plus step 1's): the plan's overlay is in the read, simulated and
        // executed alike. (Erratum YEE1: step 1's revenue line carries SALES, so it adds to E7's key.)
        await using var world = await GivensAsync();
        Command[] plan =
        [
            new TestPost(Guid.NewGuid(), [E(D(2026, 12, 15), "OVL", L(Revenue, -10.00m, "SALES"), L(Bank, 10.00m))]),
            new TestReadBalances(Guid.NewGuid(), D(2026, 12, 1), Dec31, ClosingEntries.Include),
        ];
        LedgerBalanceRow[] expected = [Lb(Bank, 10.00m), Lb(Receivables, 620.00m), Lb(Vat, -120.00m), Lb(Revenue, -510.00m, "SALES")];

        var simulated = await world.Kernel.SimulateAsync(plan);
        Assert.True(simulated.Succeeded, Canon.Json(simulated.Errors));
        AssertLedgerRows(expected, ReadRows(simulated, 1));

        var executed = await world.RunAsync(plan);
        Assert.True(executed.Committed, Canon.Json(executed.Errors));
        AssertLedgerRows(expected, ReadRows(executed, 1));

        // The overlay holds only the plan's own earlier steps: a fresh read after the commit sees the same December.
        AssertLedgerRows(expected, ReadRows(await world.RunAsync(new TestReadBalances(Guid.NewGuid(), D(2026, 12, 1), Dec31, ClosingEntries.Include))));
    }

    [Fact]
    public async Task YE88_the_overlay_honours_the_mode_a_closing_step_counts_in_include_and_only_but_not_in_exclude()
    {
        // [SCENARIO] YE88 with decision 18's modes: a plan test.close (YE2026-12), then three reads of 2026. Include sees
        // the closed books, Exclude the books before, Only the closing lines: the overlay is filtered like the store.
        await using var world = await GivensAsync();

        var result = await world.RunAsync(
            Close(Ye2026),
            new TestReadBalances(Guid.NewGuid(), Jan1, Dec31, ClosingEntries.Include),
            new TestReadBalances(Guid.NewGuid(), Jan1, Dec31, ClosingEntries.Exclude),
            new TestReadBalances(Guid.NewGuid(), Jan1, Dec31, ClosingEntries.Only));

        Assert.True(result.Committed, Canon.Json(result.Errors));
        AssertLedgerRows(After2026, ReadRows(result, 1));
        AssertLedgerRows(Before2026, ReadRows(result, 2));
        AssertLedgerRows(Only2026, ReadRows(result, 3));
    }

    [Fact]
    public async Task YE90_the_read_is_recorded_as_a_ledger_balance_read_with_its_range_mode_count_and_digest_and_kept_on_replay()
    {
        // [SCENARIO] YE90: YE87's read, committed. The step's read set holds a LedgerBalanceRead (from 2026-01-01, to
        // 2026-12-31, Include, 8 rows, SHA-256 of the canonical rows); its audit record holds the same as an AuditRead of
        // kind LedgerBalance on the company's period calendar; the same values after a replay / rebuild.
        await using var world = await GivensAsync();
        var command = new TestReadBalances(Guid.NewGuid(), Jan1, Dec31, ClosingEntries.Include);
        var digest = Sha256(Before2026);

        var result = await world.RunAsync(command);

        Assert.True(result.Committed, Canon.Json(result.Errors));
        var recorded = Assert.Single(result.Steps[0].Reads.OfType<LedgerBalanceRead>());
        Assert.Equal((Jan1, Dec31, ClosingEntries.Include, 8, digest), (recorded.From, recorded.To, recorded.Mode, recorded.RowCount, recorded.Sha256));
        Assert.Equal(Periods.Calendar(Ctx.Company), recorded.Stream);
        AssertLedgerRows(Before2026, recorded.Rows.Rows);

        var audit = await AuditReadAsync(world.Kernel.History, command.CommandId);
        AssertAuditValue(audit, digest);

        IKernelHistory replayed = world.Kernel switch
        {
            InMemoryUnderTest memory => memory.Inner.Replay(),
            PostgresUnderTest postgres => await RebuildAsync(postgres.Inner),
            _ => throw new InvalidOperationException(),
        };
        var again = await AuditReadAsync(replayed, command.CommandId);
        Assert.Equal((audit.Kind, audit.Stream, audit.Value), (again.Kind, again.Stream, again.Value));
    }

    private static async Task<IKernelHistory> RebuildAsync(PostgresKernel kernel)
    {
        await kernel.RebuildProjectionsAsync(Ct);
        await kernel.RebuildAccountBalancesAsync(Ct);
        return kernel;
    }

    private static async Task<AuditRead> AuditReadAsync(IKernelHistory history, Guid commandId)
    {
        var record = Assert.Single(await history.FindAuditAsync(Ctx.Tenant, [commandId], Ct));
        return Assert.Single(record.Reads, r => r.Kind == AuditReadKind.LedgerBalance);
    }

    private static void AssertAuditValue(AuditRead read, string digest)
    {
        Assert.Equal(Periods.Calendar(Ctx.Company), read.Stream);
        Assert.NotNull(read.Value);
        var value = JsonDocument.Parse(read.Value).RootElement;
        Assert.Equal("2026-01-01", value.GetProperty("from").GetString());
        Assert.Equal("2026-12-31", value.GetProperty("to").GetString());
        Assert.Equal("include", value.GetProperty("mode").GetString(), ignoreCase: true);
        Assert.Equal(8, value.GetProperty("rows").GetInt32());
        Assert.Equal(digest, value.GetProperty("sha256").GetString());
    }

    // ---- YE91: the closing filter of every journal read ------------------------------------------------------------

    [Fact]
    public async Task YE91_totals_lines_batches_and_explain_honour_include_exclude_and_only_and_agree_with_LedgerBalances()
    {
        // [SCENARIO] YE91: after YE84, JournalLineQuery with Include, Exclude and Only gives all lines, no closing lines,
        // only closing lines, in totals, line pages, read batches and explain alike; amounts and totals agree with
        // LedgerBalances in the same mode.
        var (world, close) = await ClosedAsync();
        await using var _ = world;
        var closingSequence = await SequenceOfAsync(world, close.CommandId);
        var explainer = Explainer(world);

        foreach (var mode in new[] { ClosingEntries.Include, ClosingEntries.Exclude, ClosingEntries.Only })
        {
            var query = new JournalLineQuery(From: Jan1, To: Dec31, ClosingEntries: mode);

            var totals = await world.Kernel.History.SummarizeJournalAsync(Ctx.Tenant, Ctx.Company, query, Ct);
            AssertTotals(world.Books.Totals(Ctx.Company, query), totals);
            var ledger = (await Committed(world).ReadCommittedAsync(Ctx, r => r.LedgerBalances(Jan1, Dec31, mode), Ct)).Rows;
            var ledgerByAccount = ledger.GroupBy(r => r.Account).ToDictionary(g => g.Key, g => g.Sum(r => r.Net));
            Assert.Equal(
                ledgerByAccount.OrderBy(p => p.Key, StringComparer.Ordinal).ToArray(),
                totals.Where(t => t.Net != 0m).Select(t => KeyValuePair.Create(t.Account, t.Net)).ToArray());

            var lines = await world.Kernel.History.FindJournalLinesAsync(Ctx.Tenant, Ctx.Company, query, JournalLineOrder.Journal, 1000, null, Ct);
            Assert.All(lines, l => Assert.Equal(l.Sequence == closingSequence, l.Closing));
            var closingLines = lines.Count(l => l.Sequence == closingSequence);
            var ordinaryLines = lines.Count - closingLines;
            Assert.Equal(
                mode switch { ClosingEntries.Include => (4, 14), ClosingEntries.Exclude => (0, 14), _ => (4, 0) },
                (closingLines, ordinaryLines));

            var revenue = (await explainer.ExplainAsync(Ctx, new ExplainRequest(new BalanceTarget(Revenue, From: Jan1, To: Dec31, ClosingEntries: mode)), Ct))!;
            Assert.Equal(mode switch { ClosingEntries.Include => 0m, ClosingEntries.Exclude => -1500.00m, _ => 1500.00m }, revenue.Amount);
            Assert.Equal(
                mode switch { ClosingEntries.Include => ["INV-1", "INV-3", "YE2026-12"], ClosingEntries.Exclude => ["INV-1", "INV-3"], _ => new[] { "YE2026-12" } },
                revenue.Entries.Select(e => e.DocumentNo).ToArray());
            Assert.All(revenue.Entries, e => Assert.All(e.Lines, l => Assert.Equal(e.Sequence == closingSequence, l.Closing)));
        }

        // One batch may mix the modes (a report with an Exclude column beside an Include one).
        JournalLineQuery[] batch = [new(To: Dec31), new(To: Dec31, ClosingEntries: ClosingEntries.Exclude), new(To: Dec31, ClosingEntries: ClosingEntries.Only)];
        var read = await world.Kernel.History.ReadJournalBatchAsync(Ctx.Tenant, Ctx.Company, new JournalReadBatch(batch), Ct);
        for (var i = 0; i < batch.Length; i++)
        {
            AssertTotals(world.Books.Totals(Ctx.Company, batch[i]), read.Totals[i]);
        }
    }

    [Fact]
    public async Task YE91_the_mode_applies_to_partial_months_and_whole_months_alike()
    {
        // [SCENARIO] YE91 with decision 18 ("partial months filter lines by their entry's flag"): ranges that end inside
        // December (before and on the closing date), whole December, and from mid-month on, in each mode, equal the line
        // sums; a closing entry dated 31 Dec counts only in ranges that reach 31 Dec.
        var (world, _) = await ClosedAsync();
        await using var __ = world;
        (DateOnly? From, DateOnly? To)[] ranges =
        [
            (null, D(2026, 12, 30)), (null, Dec31), (D(2026, 12, 1), Dec31), (D(2026, 12, 11), Dec31), (D(2026, 12, 31), D(2026, 12, 31)), (D(2026, 3, 15), D(2027, 1, 31)), (null, null),
        ];
        foreach (var mode in new[] { ClosingEntries.Include, ClosingEntries.Exclude, ClosingEntries.Only })
        {
            foreach (var (from, to) in ranges)
            {
                var query = new JournalLineQuery(From: from, To: to, ClosingEntries: mode);
                AssertTotals(world.Books.Totals(Ctx.Company, query), await world.Kernel.History.SummarizeJournalAsync(Ctx.Tenant, Ctx.Company, query, Ct));
                var slots = new JournalLineQuery([Revenue], from, to, Dimensions: [Dim(1, "SALES")], Side: JournalSide.Debit, ClosingEntries: mode);
                AssertTotals(world.Books.Totals(Ctx.Company, slots), await world.Kernel.History.SummarizeJournalAsync(Ctx.Tenant, Ctx.Company, slots, Ct));
            }
        }

        var only = await world.Kernel.History.SummarizeJournalAsync(Ctx.Tenant, Ctx.Company, new JournalLineQuery([Revenue], To: D(2026, 12, 30), ClosingEntries: ClosingEntries.Only), Ct);
        Assert.Empty(only);
        var balances = await world.Kernel.History.SummarizeAccountBalancesAsync(Ctx.Tenant, Ctx.Company, [Revenue, Retained], Dec31, Ct);
        AssertBalances(new Dictionary<string, decimal> { [Revenue] = 0m, [Retained] = -400.00m }, balances);
    }

    // ---- YE94 / YE106: the projection's closing key, rebuild and replay -----------------------------------------------

    [Fact]
    public async Task YE94_the_projection_keeps_closing_lines_in_their_own_row_and_a_rebuild_and_replay_give_identical_rows_and_balances()
    {
        // [SCENARIO] YE94: YE84 plus 2025 closed by test.close. December 2026 has for 3000 (SALES) one row with closing
        // false (credit 500.00) and one with closing true (debit 1500.00), in that order. The rebuild (in memory Replay(),
        // PostgreSQL RebuildAccountBalancesAsync) gives identical rows, closing key included, and every balance with and
        // without closing entries is identical; replaying the event log rebuilds identical state (YE106).
        await using var world = await StartAsync();
        await world.GivenAsync(Post(E0), Close(Ye2025));
        await world.GivenAsync(Entries());
        await world.GivenAsync(Close(Ye2026));

        var live = await world.RowsAsync();
        AssertRows(world.Books.Rows(Ctx.Company), live);
        AssertRows(
            [Row(Revenue, D(2026, 12, 1), 0m, 500.00m, "SALES"), Row(Revenue, D(2026, 12, 1), 1500.00m, 0m, "SALES", closing: true)],
            await world.RowsAsync(new PeriodBalanceQuery([Revenue], D(2026, 12, 1), D(2026, 12, 1))));
        AssertRows(
            [Row(OtherIncome, D(2025, 6, 1), 0m, 100.00m), Row(OtherIncome, D(2025, 12, 1), 100.00m, 0m, closing: true)],
            await world.RowsAsync(new PeriodBalanceQuery([OtherIncome])));

        var queries = new List<JournalLineQuery>();
        foreach (var mode in new[] { ClosingEntries.Include, ClosingEntries.Exclude, ClosingEntries.Only })
        {
            queries.Add(new JournalLineQuery(To: D(2025, 12, 31), ClosingEntries: mode));
            queries.Add(new JournalLineQuery(To: Dec31, ClosingEntries: mode));
            queries.Add(new JournalLineQuery(From: D(2026, 1, 1), To: Dec31, ClosingEntries: mode));
            queries.Add(new JournalLineQuery(From: D(2025, 12, 31), To: D(2026, 12, 30), ClosingEntries: mode));
        }

        var liveTotals = new List<IReadOnlyList<JournalAccountTotals>>();
        foreach (var query in queries)
        {
            var totals = await world.Kernel.History.SummarizeJournalAsync(Ctx.Tenant, Ctx.Company, query, Ct);
            AssertTotals(world.Books.Totals(Ctx.Company, query), totals);
            liveTotals.Add(totals);
        }

        var replayedStreams = await world.Kernel.ReplayAsync();
        Assert.Equal(Canon.Json(StateText(await world.Kernel.StreamsAsync())), Canon.Json(StateText(replayedStreams)));

        var rebuilt = await world.RebuiltAsync();
        AssertRows(live, await rebuilt.ReadPeriodBalancesAsync(Ctx.Tenant, Ctx.Company, new PeriodBalanceQuery(), Ct));
        for (var i = 0; i < queries.Count; i++)
        {
            AssertTotals(liveTotals[i], await rebuilt.SummarizeJournalAsync(Ctx.Tenant, Ctx.Company, queries[i], Ct));
        }

        Assert.All(await rebuilt.FindEntriesAsync(Ctx.Tenant, Ctx.Company, new EntryQuery(), 100, null, Ct), p => Assert.Equal(p.Entry.DocumentNo is "YE2025-12" or "YE2026-12", p.Entry.Closing));
    }

    private static object[] StateText(IReadOnlyDictionary<StreamId, StreamSnapshot> streams) =>
        [.. streams.OrderBy(s => s.Key.ToString(), StringComparer.Ordinal).Select(s => (object)new { stream = s.Key.ToString(), version = s.Value.Version, state = s.Value.State })];

    [Fact]
    public async Task YE94_a_retried_closing_command_is_a_duplicate_and_counts_once_in_the_closing_row()
    {
        // [SCENARIO] YE94 with BP6: test.close executed twice with the same id is a duplicate; December's closing row of
        // 3000 holds 1500.00, not 3000.00.
        await using var world = await GivensAsync();
        var close = Close(Ye2026);
        await world.GivenAsync(close);

        var again = await world.RunAsync(close);

        Assert.True(again.Duplicate);
        var rows = await world.RowsAsync(new PeriodBalanceQuery([Revenue], D(2026, 12, 1), D(2026, 12, 1)));
        Assert.Equal(1500.00m, Assert.Single(rows, r => r.Closing).Debit);
        AssertRows(world.Books.Rows(Ctx.Company), await world.RowsAsync());
    }
}

public sealed class InMemoryClosingEntryScenarios() : ClosingEntryScenarios(time => new InMemoryKernelFactory(time));

[Collection(PostgresCollectionDefinition.Name)]
public sealed class PostgresClosingEntryScenarios(PostgresServer server)
    : ClosingEntryScenarios(time => new PostgresKernelFactory(server, new PostgresKernelOptions { Time = time }));
