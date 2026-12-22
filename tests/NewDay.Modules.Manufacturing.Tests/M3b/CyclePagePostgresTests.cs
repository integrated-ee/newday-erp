using System.Globalization;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory;
using static NewDay.Modules.Manufacturing.Tests.CycData;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.M3Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;
using static NewDay.Modules.Manufacturing.Tests.PageKit;

namespace NewDay.Modules.Manufacturing.Tests;

/// <summary>
/// The #788 amendment on PostgreSQL 17 (Testcontainers; every test makes its own databases): a page refused by the plan
/// footprint limit writes nothing and runs on another server under the same command id (MF334 (a)); a page and the
/// worker's batches for rows dated after the period run concurrently and the result equals a serial run (MF334 (b));
/// pages with concurrent worker batches equal the one-page settlement (MF338 on PostgreSQL, as MF226). Needs Docker.
/// </summary>
public sealed class CyclePagePostgresTests(ManufacturingPostgres postgres) : IClassFixture<ManufacturingPostgres>
{
    private static readonly CommandContext Ctx = TestContexts.Default;

    private static async Task<ExecutionResult> OkAsync(PostgresKernel pg, Command command)
    {
        var result = await pg.ExecuteAsync(Ctx, CommandPlan.Of(command), Ct);
        Assert.True(result.Committed && result.Succeeded, $"{ContractNameAttribute.Of(command.GetType())}: {Json(result.Errors)}");
        return result;
    }

    private static async Task DrainAsync(PostgresKernel pg)
    {
        var costing = new CostingWorker(pg, pg, Ctx.Tenant);
        var production = new ProductionCostingWorker(pg, pg, Ctx.Tenant);
        var delivered = 0;
        for (var round = 1; ; round = NextRound(round))
        {
            var log = await pg.ReadLogAsync(Ct);
            if (delivered >= log.Count)
            {
                return;
            }

            for (; delivered < log.Count; delivered++)
            {
                await costing.HandleAsync(log[delivered], Ct);
                await production.HandleAsync(log[delivered], Ct);
            }
        }
    }

    private static Task<PostgresKernel> KernelAsync(string database, CycleSettlementOptions? options = null, int maxPlanFootprint = CommandPlan.DefaultMaxPlanFootprint) =>
        PostgresKernel.CreateAsync(database, ModulesWith(options ?? new CycleSettlementOptions()), new PostgresKernelOptions { MaxPlanFootprint = maxPlanFootprint }, Ct);

    /// <summary>
    /// A database with the M1 givens and section 13c's givens (COAT tolerance 50 %), then MF264's history with
    /// <paramref name="issueDocuments"/> issue documents of <paramref name="lines"/> lines on 10 Dec, the workers drained
    /// after every step; November closed before the 10 Dec documents.
    /// </summary>
    private async Task<(PostgresKernel Kernel, string Database)> Mf264Async(CycleSettlementOptions? options = null, int maxPlanFootprint = CommandPlan.DefaultMaxPlanFootprint, decimal receipt = 2_600m, int issueDocuments = 5, int lines = 500)
    {
        var database = await postgres.CreateDatabaseAsync();
        var pg = await KernelAsync(database, options, maxPlanFootprint);
        async Task<ExecutionResult> Go(Command c)
        {
            var result = await OkAsync(pg, c);
            await DrainAsync(pg);
            return result;
        }

        foreach (var command in Givens().Concat(Givens13c(new CycGivens(CoatTolerance: 50m))))
        {
            await OkAsync(pg, command);
        }

        await DrainAsync(pg);
        var po = No(await Go(Po(V1, Dec(1), Plant, PoLine(Solvent, receipt, 2.00m))), "PO");
        await Go(IssuePo(po));
        await Go(Receive(po, Dec(1), RcLine(1, receipt, "S-1")));
        var mo50 = OrderNo(await Go(CoOrder(Coating, 10m, Dec(1))));
        await Go(Release(mo50, Dec(1)));
        await Go(Consume(mo50, Dec(2), Comp(1, 100m, lot: "S-1")));
        await Go(Time(mo50, Dec(2), Op(10, 5m)));
        await Go(OutputLines(mo50, Dec(3), OutLine(1, 10m), OutLine(2, 80m, "SP-1")));
        var mo51 = OrderNo(await Go(CreateOrder(Solvent, 80m, Dec(3))));
        await Go(Release(mo51, Dec(3)));
        await Go(Consume(mo51, Dec(4), Comp(1, 80m, lot: "SP-1")));
        await Go(Time(mo51, Dec(4), Op(10, 1m)));
        await Go(Output(mo51, Dec(5), 80m, lot: "S-2"));
        var mo52 = OrderNo(await Go(CoOrder(Coating, 8m, Dec(5))));
        await Go(Release(mo52, Dec(5)));
        await Go(Consume(mo52, Dec(6), Comp(1, 80m, lot: "S-2")));
        await Go(Time(mo52, Dec(6), Op(10, 4m)));
        await Go(OutputLines(mo52, Dec(7), OutLine(1, 8m), OutLine(2, 64m, "SP-2")));
        await Go(new ClosePeriod(Id(), Nov(1)));
        for (var document = 0; document < issueDocuments; document++)
        {
            await Go(StockOut(Dec(10), Plant, [.. Enumerable.Range(0, lines).Select(_ => ILine(Solvent, 1m, "S-1"))]));
        }

        return (pg, database);
    }

    private static async Task<CostCycleState?> CycleAsync(PostgresKernel pg, string period) =>
        await pg.StateAsync<CostCycleState>(InventoryM3bStreams.CostCycle(Company, Solvent, period), Ct);

    /// <summary>The values that must not depend on who won or how the pages split (as MF226's).</summary>
    private static async Task<string> ValuesAsync(PostgresKernel pg)
    {
        var journal = await pg.ReadJournalAsync(Ct);
        var states = await pg.StreamsAsync(Ct);
        var lineValues = new SortedDictionary<string, decimal>(StringComparer.Ordinal);
        foreach (var (stream, snapshot) in states)
        {
            switch (snapshot.State)
            {
                case CostMovementRow row when row.ItemNo is Solvent or Spent:
                    lineValues[stream.Key] = lineValues.GetValueOrDefault(stream.Key) + row.Actual;
                    break;
                case CostCycleLineState line:
                    lineValues[stream.Key] = lineValues.GetValueOrDefault(stream.Key) + line.Delta;
                    break;
            }
        }

        return Json(new
        {
            balances = journal.SelectMany(e => e.Entry.Lines).Where(l => l.Ledger is null)
                .GroupBy(l => string.Create(CultureInfo.InvariantCulture, $"{l.Account}|{l.Party}|{l.Stock}|{l.CostObject?.Id}"))
                .OrderBy(g => g.Key, StringComparer.Ordinal)
                .Select(g => new { key = g.Key, amount = g.Sum(l => l.Amount.Amount) })
                .Where(x => x.amount != 0m)
                .ToArray(),
            streams = states.Where(s => s.Key.Category == InventoryM3bStreams.CostCycleStreamCategory)
                .OrderBy(s => s.Key.ToString(), StringComparer.Ordinal)
                .Select(s => s.Value.State is CostCycleStreamState c ? new { c.ItemNo, c.LocationCode, c.Period, c.UnitCostFraction, c.ClosingQuantity, c.ClosingValue, c.Rest } : null)
                .ToArray(),
            outputs = states.Where(s => s.Key.Category == ProductionStreams.CostCategory)
                .OrderBy(s => s.Key.ToString(), StringComparer.Ordinal)
                .Select(s => s.Value.State is ProductionCostState c ? c.Outputs.Select(o => new { o.ItemNo, o.Lot, o.Attributed.Total }).ToArray() : null)
                .ToArray(),
            lines = lineValues.Where(x => x.Value != 0m).Select(x => x.Key + "=" + x.Value.ToString(CultureInfo.InvariantCulture)).ToArray(),
        });
    }

    // --- MF334 (a) -----------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task MF334a_a_page_over_the_footprint_limit_is_refused_writes_nothing_and_commits_on_a_server_with_the_default_limit()
    {
        // [SCENARIO] MF334 (a): MF331 after run 1 on PostgreSQL; two kernels over one store, one with MaxPlanFootprint 1,500
        // and one with the default. Run 2 on the first is refused kernel.plan-too-large (command cost.settle-cycle, limit
        // 1,500): nothing written, the cursor stays where run 1 left it and the close is still refused with reason posting.
        // The second kernel then commits run 2 under the same command id.
        var (pg, database) = await Mf264Async();
        await using var main = pg;
        await OkAsync(main, Settle(Solvent, Dec26));

        // MF331's givens: the workers caught up after run 1 (otherwise run 2 is refused cost.cycle-pending).
        await DrainAsync(main);
        var afterRun1 = await CycleAsync(main, Dec26);
        Assert.NotNull(afterRun1!.Cursor);
        await using var limited = await KernelAsync(database, maxPlanFootprint: 1_500);
        var log = (await main.ReadLogAsync(Ct)).Count;
        var cas = await main.LastSequenceAsync(Company, CaSeries, Ct);

        var run2 = Settle(Solvent, Dec26);
        var refused = await limited.ExecuteAsync(Ctx, CommandPlan.Of(run2), Ct);

        Assert.False(refused.Committed);
        var error = Assert.Single(refused.Errors, e => e.Code == KernelErrorCodes.PlanTooLarge);
        Assert.Equal(("cost.settle-cycle", "1500"), (Arg(error, "command"), Arg(error, "limit")));
        Assert.Equal(log, (await main.ReadLogAsync(Ct)).Count);
        Assert.Equal(cas, await main.LastSequenceAsync(Company, CaSeries, Ct));
        Assert.Equal(Json(afterRun1), Json(await CycleAsync(main, Dec26)));
        var close = await main.SimulateAsync(Ctx, CommandPlan.Of(new ClosePeriod(Id(), Dec(1))), Ct);
        Assert.False(close.Succeeded);
        var blocker = Assert.Single(close.Errors, e => e.Code == "cost.cycle-unsettled");
        Assert.Equal("posting", Arg(blocker, "reason"));

        var committed = await main.ExecuteAsync(Ctx, CommandPlan.Of(run2), Ct);

        Assert.True(committed.Committed && committed.Succeeded, Json(committed.Errors));
        Assert.False(committed.Duplicate);
        var afterRun2 = await CycleAsync(main, Dec26);
        Assert.True(afterRun2!.Cursor > afterRun1.Cursor, $"The cursor moves on from {afterRun1.Cursor} to {afterRun2.Cursor}.");
        Assert.Equal(afterRun1.Fingerprint, afterRun2.Fingerprint);
    }

    // --- MF334 (b) -----------------------------------------------------------------------------------------------------------

    /// <summary>GR-56 SOLVENT 10 l × 2.00 lot S-6 dated 2 Jan and an issue of 1 l dated 3 Jan; the workers not run.</summary>
    private static async Task JanuaryRowsAsync(PostgresKernel pg)
    {
        var po = No(await OkAsync(pg, Po(V1, Jan(2), Plant, PoLine(Solvent, 10m, 2.00m))), "PO");
        await OkAsync(pg, IssuePo(po));
        await OkAsync(pg, Receive(po, Jan(2), RcLine(1, 10m, "S-6")));
        await OkAsync(pg, StockOut(Jan(3), Plant, ILine(Solvent, 1m, "S-6")));
    }

    private static async Task SettleToTheEndAsync(PostgresKernel pg)
    {
        for (var run = 0; run < 20 && (await CycleAsync(pg, Dec26))?.Cursor is not null; run++)
        {
            await OkAsync(pg, Settle(Solvent, Dec26));
            await DrainAsync(pg);
        }

        Assert.Null((await CycleAsync(pg, Dec26))!.Cursor);
        await DrainAsync(pg);
    }

    [Fact]
    public async Task MF334b_a_page_and_the_workers_batches_for_January_rows_run_concurrently_and_the_result_equals_a_serial_run()
    {
        // [SCENARIO] MF334 (b): after run 1, GR-56 (2 Jan) and an issue of 1 l (3 Jan) are posted (SOLVENT/PLANT is empty at
        // 31 Dec); run 2 and the worker's batch for them run concurrently on two servers, round after round (a fresh
        // database each); one of the two reruns and both commit. Then the remaining runs and the workers: every value equals
        // a serial run's to the cent (the January lines are re-taken once, in the final block).
        var (serial, _) = await Mf264Async();
        await using (serial)
        {
            await OkAsync(serial, Settle(Solvent, Dec26));
            await DrainAsync(serial);
            await JanuaryRowsAsync(serial);
            await OkAsync(serial, new AdjustCost(Id(), Solvent, Plant));
            await DrainAsync(serial);
            await SettleToTheEndAsync(serial);
            var expected = await ValuesAsync(serial);

            for (var round = 0; round < 3; round++)
            {
                var (pg, database) = await Mf264Async();
                await using var p = pg;
                await using var other = await KernelAsync(database);
                await OkAsync(pg, Settle(Solvent, Dec26));
                await DrainAsync(pg);
                await JanuaryRowsAsync(pg);

                var results = await Task.WhenAll(
                    Task.Run(() => pg.ExecuteAsync(Ctx, CommandPlan.Of(Settle(Solvent, Dec26)), Ct), Ct),
                    Task.Run(() => other.ExecuteAsync(Ctx, CommandPlan.Of(new AdjustCost(Id(), Solvent, Plant)), Ct), Ct));

                Assert.All(results, r => Assert.True(r.Committed, $"Both commit (one reruns), round {round}: {Json(r.Errors)}"));
                await DrainAsync(pg);
                await SettleToTheEndAsync(pg);
                Assert.Equal(expected, await ValuesAsync(pg));
                var journal = await pg.ReadJournalAsync(Ct);
                Assert.All(journal, e => Assert.Equal(0m, e.Entry.Lines.Where(l => l.Ledger is null).Sum(l => l.Amount.Amount)));
            }
        }
    }

    // --- MF338 on PostgreSQL -------------------------------------------------------------------------------------------------

    [Fact]
    public async Task MF338_on_PostgreSQL_pages_with_concurrent_worker_batches_equal_the_one_page_settlement()
    {
        // [SCENARIO] MF338 on PostgreSQL with concurrent workers, as MF226: MF264's history at a small scale (GR-50 of 130 l,
        // one issue document of 30 lines) settled in pages of 12 names; before every page a January receipt and issue are
        // posted and their worker batch runs concurrently with the page on a second server. Every value equals the one-page
        // settlement of the same final history (a third database with an unbounded budget), and a further run is up to date.
        var paged = new CycleSettlementOptions { PageBudget = 12 };
        var (pg, database) = await Mf264Async(paged, receipt: 130m, issueDocuments: 1, lines: 30);
        await using var p = pg;
        await using var other = await KernelAsync(database, paged);
        var januaryRows = 0;
        for (var page = 0; page < 60; page++)
        {
            januaryRows++;
            await OkAsync(pg, StockIn(Jan(2), Plant, RLine(Solvent, 2m, 2.00m, "J-" + januaryRows.ToString(CultureInfo.InvariantCulture))));
            await OkAsync(pg, StockOut(Jan(2), Plant, ILine(Solvent, 1m, "J-" + januaryRows.ToString(CultureInfo.InvariantCulture))));
            var results = await Task.WhenAll(
                Task.Run(() => pg.ExecuteAsync(Ctx, CommandPlan.Of(Settle(Solvent, Dec26)), Ct), Ct),
                Task.Run(() => other.ExecuteAsync(Ctx, CommandPlan.Of(new AdjustCost(Id(), Solvent, Plant)), Ct), Ct));
            Assert.All(results, r => Assert.True(r.Committed, $"Both commit (one reruns), page {page + 1}: {Json(r.Errors)}"));
            await DrainAsync(pg);
            if ((await CycleAsync(pg, Dec26))!.Cursor is null)
            {
                break;
            }
        }

        Assert.Null((await CycleAsync(pg, Dec26))!.Cursor);
        Assert.True(januaryRows > 2, $"Pages of 12 names split the settlement ({januaryRows} pages).");
        var upToDate = await pg.ExecuteAsync(Ctx, CommandPlan.Of(Settle(Solvent, Dec26)), Ct);
        Assert.Contains(upToDate.Errors, e => e.Code == "cost.cycle-up-to-date");

        var (one, _) = await Mf264Async(new CycleSettlementOptions { PageBudget = Unbounded }, NoFootprintLimit, receipt: 130m, issueDocuments: 1, lines: 30);
        await using var o = one;
        for (var row = 1; row <= januaryRows; row++)
        {
            await OkAsync(one, StockIn(Jan(2), Plant, RLine(Solvent, 2m, 2.00m, "J-" + row.ToString(CultureInfo.InvariantCulture))));
            await OkAsync(one, StockOut(Jan(2), Plant, ILine(Solvent, 1m, "J-" + row.ToString(CultureInfo.InvariantCulture))));
        }

        await DrainAsync(one);
        await OkAsync(one, Settle(Solvent, Dec26));
        Assert.Null((await CycleAsync(one, Dec26))!.Cursor);
        await DrainAsync(one);

        Assert.Equal(await ValuesAsync(one), await ValuesAsync(pg));
        var states = await pg.StreamsAsync(Ct);
        string Canonical(IReadOnlyDictionary<StreamId, StreamSnapshot> all) =>
            Json(all.OrderBy(x => x.Key.ToString(), StringComparer.Ordinal).Select(x => new { Stream = x.Key.ToString(), x.Value.Version, x.Value.State }).ToArray());
        Assert.Equal(Canonical(states), Canonical(await pg.ReplayAsync(Ct)));
    }
}
