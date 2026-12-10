using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory;
using static NewDay.Modules.Manufacturing.Tests.CycData;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.M3Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;

namespace NewDay.Modules.Manufacturing.Tests;

/// <summary>
/// Section 13c, <c>cost.settle-cycle</c> solving a regular system (MF212–MF216, MF227–MF229, MF261, MF266), the worker's
/// period-end pass and the shared preconditions (not found, closed, pending, up to date). Every committed settlement here
/// is simulated first (design rule 3) unless the scenario reruns it.
/// </summary>
public sealed class CycleSettlementTests
{
    /// <summary>G-CYC, then the December settlement (simulated first); returns the settlement's result.</summary>
    private static (ManufacturingHarness H, CycDocs Docs, ExecutionResult Settlement) Mf212(CycGivens? givens = null)
    {
        var h = CycHarness(givens);
        var docs = Cyc(h);
        var settlement = SettleSimulated(h, Solvent, Dec26);
        return (h, docs, settlement);
    }

    private static void AssertStream(InMemoryKernel k, string item, string location, string period, string fraction, decimal unitCost, decimal quantity, decimal closingQuantity, decimal closingValue, decimal rest = 0m)
    {
        var row = CycleStreamOf(k, item, location, period);
        Assert.True(row is not null, $"{item}/{location} has no cost-cycle-stream row for {period}.");
        Assert.Equal(
            (fraction, unitCost, quantity, closingQuantity, closingValue, rest, false),
            (row.UnitCostFraction, row.UnitCost, row.Quantity, row.ClosingQuantity, row.ClosingValue, row.Rest, row.Floored));
        Assert.Equal(closingValue, Inv(k, item, location));
        Assert.Equal(closingQuantity, Position(k, item, location).Quantity);
    }

    [Fact]
    public void MF212_the_December_settlement_solves_23_over_10_and_posts_the_differences_on_31_Dec()
    {
        // [SCENARIO] MF212
        var (h, docs, result) = Mf212();
        var k = h.Kernel;

        // The entry: CA, dated 31 Dec, netted per reference (offsets group per production reference, C-M2).
        Assert.NotEmpty(result.JournalEntries);
        Assert.All(result.JournalEntries, e => Assert.Equal(Dec(31), e.PostingDate));
        Assert.All(result.JournalEntries, e => Assert.StartsWith("CA-", e.DocumentNo, StringComparison.Ordinal));
        Assert.Equal(
            N((InventoryAccount, S(Spent), 19.20m), (Wip, docs.Mo50, 6.00m), (Wip, docs.Mo51, -30.00m), (Wip, docs.Mo52, 4.80m)),
            NetByRef(result, InventoryAccount, Wip));
        Assert.All(result.JournalEntries.SelectMany(e => e.Lines).Where(l => l.Ledger is null), l => Assert.Contains(l.Account, new[] { InventoryAccount, Wip }));

        // The cents of every member line and cycle output (rounding once, in the fixed order).
        Assert.Equal((230.00m, 184.00m), (ConsumedValue(k, docs.Mo50, Solvent), ConsumedValue(k, docs.Mo52, Solvent)));
        Assert.Equal(184.00m, ConsumedValue(k, docs.Mo51, Spent));
        Assert.Equal(214.00m, OutputValue(k, docs.Mo51, Solvent));
        Assert.Equal((184.00m, 147.20m), (OutputValue(k, docs.Mo50, Spent), OutputValue(k, docs.Mo52, Spent)));
        Assert.Equal(0.00m, WipOf(k, docs.Mo51));

        // The rows: Q_SOLVENT = 180, Q_SPENT = 144, both 23/10; closing at round(c × Q).
        AssertStream(k, Solvent, Plant, Dec26, "23/10", 2.300000m, 180m, 0m, 0.00m);
        AssertStream(k, Spent, Plant, Dec26, "23/10", 2.300000m, 144m, 64m, 147.20m);
        var cycle = CycleOf(k, Solvent, Dec26)!;
        Assert.Equal((CycleBasis.Solved, (CycleFixedReason?)null, (long?)null), (cycle.Basis, cycle.FixedReason, cycle.Cursor));
        Assert.Equal(new[] { Solvent, Spent }, cycle.Members);
        Assert.Equal(new[] { "23/10", "23/10" }, cycle.Solution.Select(s => s.UnitCostFraction).ToArray());
        Assert.Contains(result.JournalEntries[0].DocumentNo, cycle.Entries);

        var settled = Assert.Single(Emitted<CostCycleSettled>(result));
        Assert.Equal((Solvent, Dec26, CycleBasis.Solved), (settled.CycleKey, settled.Period.ToString("yyyy-MM", System.Globalization.CultureInfo.InvariantCulture), settled.Basis));
        Assert.Equal(new[] { (Solvent, Plant, "23/10", 2.300000m), (Spent, Plant, "23/10", 2.300000m) }, settled.Solution.Select(s => (s.ItemNo, s.LocationCode, s.UnitCostFraction, s.UnitCost)).ToArray());
        EveryEntryBalances(k);
    }

    [Fact]
    public void MF213_the_workers_carry_the_settlement_to_COATING_and_COGS_and_every_cent_is_accounted_for()
    {
        // [SCENARIO] MF213
        var (h, docs, _) = Mf212();
        var k = h.Kernel;

        Assert.Equal(196.00m, OutputValue(k, docs.Mo50, Coating));
        Assert.Equal(156.80m, OutputValue(k, docs.Mo52, Coating));
        Assert.Equal(39.20m, Cogs1(k));
        Assert.All(new[] { docs.Mo50, docs.Mo51, docs.Mo52 }, o => Assert.Equal(0.00m, WipOf(k, o)));
        Assert.Equal(313.60m, Inv(k, Coating));
        InventoryEqualsTheLayers(k, Coating, Plant, FinishedGoods);
        Assert.Equal(147.20m, Inv(k, Spent));
        // Totals since GR-50: 200.00 + 150.00 + 30.00 + 120.00 = 500.00.
        Assert.Equal(500.00m, Inv(k, Coating) + Cogs1(k) + Inv(k, Spent) + Inv(k, Solvent));
        Assert.Equal(-300.00m, Balance(k, AppliedLabour));
        Assert.Equal(0.00m, Balance(k, Wip));
        EveryInboxIsCaughtUp(k);
        EveryEntryBalances(k);
    }

    [Fact]
    public void MF214_a_second_run_is_up_to_date_and_writes_nothing()
    {
        // [SCENARIO] MF214 (person's run): the settlement's own CA rows, its notices and the worker batches they caused are
        // not in the fingerprint (decision 74).
        var (h, _, _) = Mf212();
        var values = h.Values();

        var error = Refused(h, Solvent, Dec26, "cost.cycle-up-to-date");

        Assert.Null(error.Field);
        Assert.Equal(values, h.Values());
        h.Redeliver(freshWorkers: true);
        Assert.Equal(values, h.Values());
        Refused(h, Solvent, Dec26, "cost.cycle-up-to-date");
    }

    [Fact]
    public void MF212_MF214_the_worker_sends_the_settlement_after_31_Dec_and_its_redelivery_is_a_duplicate()
    {
        // [SCENARIO] MF212 ("the worker, 1 Jan") and MF214 (the worker's redelivered command).
        var reference = Mf212().H.Values();
        var h = CycHarness();
        Cyc(h);
        Assert.Null(CycleOf(h.Kernel, Solvent, Dec26));

        h.Today = Dec(31);
        h.Quiesce();
        Assert.Null(CycleOf(h.Kernel, Solvent, Dec26));

        h.Today = Jan(1);
        h.Quiesce();

        var first = Assert.Single(h.CycleAttempts, a => a.Outcome == CostBatchOutcome.Committed);
        Assert.Equal((Solvent, Dec26), (first.CycleKey, first.Period));
        Assert.Equal(reference, h.Values());

        var journal = h.Kernel.Journal.Count;
        var again = h.Execute(new SettleCostCycle(first.CommandId, Solvent, Month(Dec26)));
        Assert.True(again.Duplicate, "The redelivered command is a duplicate of the first run.");
        h.Redeliver(freshWorkers: true);
        Assert.Equal(journal, h.Kernel.Journal.Count);
        Assert.DoesNotContain(h.CycleAttempts.Skip(h.CycleAttempts.IndexOf(first) + 1), a => a.Outcome == CostBatchOutcome.Committed);
        Assert.Equal(reference, h.Values());
    }

    [Fact]
    public void MF215_replay_fresh_workers_and_other_worker_timings_give_the_same_fractions_and_cents()
    {
        // [SCENARIO] MF215
        var (reference, _, _) = Mf212();
        ReplayAssert.RebuildsIdenticalState(reference.Kernel);
        var values = reference.Values();

        // Both workers stopped until the end of January, then started; then the settlement.
        var stopped = CycHarness();
        stopped.Stop();
        Cyc(stopped);
        stopped.Start();
        stopped.Run(Settle(Solvent, Dec26));
        Assert.Equal(values, stopped.Values());
        Assert.Equal("23/10", CycleStreamOf(stopped.Kernel, Spent, Plant, Dec26)!.UnitCostFraction);

        // The production worker stopped from MO-52 on, so SH-50 is costed before MO-52's production rows.
        var late = CycHarness();
        Cyc(late, new CycRun(AfterStep: (step, _) =>
        {
            if (step == 3)
            {
                late.StopProduction();
            }
        }));
        late.StartProduction();
        late.Run(Settle(Solvent, Dec26));
        Assert.Equal(values, late.Values());
        ReplayAssert.RebuildsIdenticalState(late.Kernel);
    }

    [Fact]
    public void MF216_power_and_steam_supply_each_other_and_settle_at_319_over_590_and_240_over_59()
    {
        // [SCENARIO] MF216
        var h = EmptyHarness([.. Givens13c(), .. PowerGivens()]);
        var mo60 = OrderNo(h.Run(CreateOrder(Power, 1000m, Dec(2))));
        h.Run(Release(mo60, Dec(2)));
        h.Run(Consume(mo60, Dec(2), Comp(1, 10m)));
        h.Run(Time(mo60, Dec(2), Op(10, 10m)));
        h.Run(Output(mo60, Dec(2), 1000m));
        var mo61 = OrderNo(h.Run(CreateOrder(Steam, 100m, Dec(3))));
        h.Run(Release(mo61, Dec(3)));
        h.Run(Consume(mo61, Dec(3), Comp(1, 200m)));
        h.Run(Time(mo61, Dec(3), Op(10, 10m)));
        h.Run(Output(mo61, Dec(3), 100m));
        var k = h.Kernel;
        Assert.Equal(Json(new ProductionCycle(Power, [Power, Steam], Oct(1))), Json(GraphRow(k, Steam)!.Cycle));
        Assert.Equal((40.00m, 540.00m), (ConsumedValue(k, mo60, Steam), OutputValue(k, mo60, Power)));
        Assert.Equal((108.00m, 400.00m, 8.00m), (ConsumedValue(k, mo61, Power), OutputValue(k, mo61, Steam), WipOf(k, mo61)));

        var result = SettleSimulated(h, Power, Dec26);

        Assert.Equal(
            N((FinishedGoods, S(Power), 0.54m), (FinishedGoods, S(Steam), 7.46m), (Wip, mo61, -8.00m)),
            NetByRef(result, FinishedGoods, Wip));
        Assert.Equal((40.68m, 540.68m), (ConsumedValue(k, mo60, Steam), OutputValue(k, mo60, Power)));
        Assert.Equal((108.14m, 408.14m), (ConsumedValue(k, mo61, Power), OutputValue(k, mo61, Steam)));
        AssertStream(k, Power, Plant, Dec26, "319/590", 0.540678m, 1000m, 800m, 432.54m);
        AssertStream(k, Steam, Plant, Dec26, "240/59", 4.067797m, 120m, 110m, 447.46m);
        Assert.Equal((0.00m, 0.00m), (WipOf(k, mo60), WipOf(k, mo61)));
        EveryEntryBalances(k);
    }

    [Fact]
    public void MF227_unknowns_are_per_member_stream_and_a_transfer_is_a_linear_term()
    {
        // [SCENARIO] MF227
        var (h, _, _) = Mf212();
        CloseThrough(h, Dec(1));
        var po = No(h.Run(Po(V1, Jan(5), L1, PoLine(Solvent, 10m, 1.00m))), "PO");
        h.Run(IssuePo(po));
        h.Run(Receive(po, Jan(5), RcLine(1, 10m, "S-4")));
        var po2 = No(h.Run(Po(V1, Jan(5), L2, PoLine(Solvent, 10m, 3.00m))), "PO");
        h.Run(IssuePo(po2));
        h.Run(Receive(po2, Jan(5), RcLine(1, 10m, "S-4")));
        var cogs = Cogs1(h.Kernel);
        Sell(h, Solvent, 10m, Jan(15), "S-4", L1);
        Assert.Equal(cogs + 10.00m, Cogs1(h.Kernel));

        var result = SettleSimulated(h, Solvent, Jan27);

        NothingPosted(result);
        AssertStream(h.Kernel, Solvent, L1, Jan27, "1/1", 1.000000m, 10m, 0m, 0.00m);
        AssertStream(h.Kernel, Solvent, L2, Jan27, "3/1", 3.000000m, 10m, 10m, 30.00m);
        AssertStream(h.Kernel, Spent, Plant, Jan27, "23/10", 2.300000m, 64m, 64m, 147.20m);
        Assert.Equal(cogs + 10.00m, Cogs1(h.Kernel));
        Assert.Equal(147.20m, CycleStreamOf(h.Kernel, Spent, Plant, Jan27)!.StartValue);
    }

    [Fact]
    public void MF227_with_a_transfer_from_L2_the_L1_stream_settles_at_5_over_3()
    {
        // [SCENARIO] MF227 (with TR-1): 15 c_L1 = 10.00 + 5 c_L2.
        var (h, _, _) = Mf212();
        CloseThrough(h, Dec(1));
        var po = No(h.Run(Po(V1, Jan(5), L1, PoLine(Solvent, 10m, 1.00m))), "PO");
        h.Run(IssuePo(po));
        h.Run(Receive(po, Jan(5), RcLine(1, 10m, "S-4")));
        var po2 = No(h.Run(Po(V1, Jan(5), L2, PoLine(Solvent, 10m, 3.00m))), "PO");
        h.Run(IssuePo(po2));
        h.Run(Receive(po2, Jan(5), RcLine(1, 10m, "S-4")));
        h.Run(new PostStockTransfer(Id(), Jan(10), L2, L1, [new StockTransferLine(Solvent, 5m, Lot: "S-4")]));
        var cogs = Cogs1(h.Kernel);
        Sell(h, Solvent, 10m, Jan(15), "S-4", L1);
        Assert.Equal(cogs + 16.67m, Cogs1(h.Kernel));

        var result = SettleSimulated(h, Solvent, Jan27);

        NothingPosted(result);
        AssertStream(h.Kernel, Solvent, L1, Jan27, "5/3", 1.666667m, 15m, 5m, 8.33m);
        AssertStream(h.Kernel, Solvent, L2, Jan27, "3/1", 3.000000m, 10m, 5m, 15.00m);
        Assert.Equal(cogs + 16.67m, Cogs1(h.Kernel));
    }

    [Fact]
    public async Task MF228_a_stream_with_nothing_to_give_out_drops_out_and_its_charge_stays_expensed()
    {
        // [SCENARIO] MF228
        var (h, docs, _) = Mf212();
        CloseThrough(h, Dec(1));
        h.Run(ChargeInvoice(V4, "V4-51", Jan(8), docs.Gr50, 1, 18.00m));
        Assert.Equal(18.00m, Balance(h.Kernel, PriceDifference, Vendor(V4)));
        Assert.Equal(0.00m, Inv(h.Kernel, Solvent));

        var result = SettleSimulated(h, Solvent, Jan27);

        NothingPosted(result);
        Assert.Equal(18.00m, Balance(h.Kernel, PriceDifference, Vendor(V4)));
        Assert.Null(CycleStreamOf(h.Kernel, Solvent, Plant, Jan27));
        AssertStream(h.Kernel, Spent, Plant, Jan27, "23/10", 2.300000m, 64m, 64m, 147.20m);
        Assert.Equal(CycleBasis.Solved, CycleOf(h.Kernel, Solvent, Jan27)!.Basis);
        var system = await CycleSystem(h.Kernel, Solvent, Jan27);
        Assert.Contains(system, r => r.Kind == "stream" && r.ItemNo == Solvent && r.LocationCode == Plant && r.DroppedOut);
        Assert.DoesNotContain(await CloseBlockersAsync(h.Kernel, Jan(1)), b => b.Error.Code == "cost.cycle-unsettled");
        h.Run(new ClosePeriod(Id(), Jan(1)));
    }

    [Fact]
    public void MF229_a_period_pool_keeps_Decembers_COATING_and_gives_Januarys_cost_to_Januarys_outputs()
    {
        // [SCENARIO] MF229 (COAT tolerance set: erratum E58).
        var h = CycHarness(new CycGivens(CoatTolerance: 50m));
        var docs = Cyc(h, new CycRun(Mo52Batches: 16m));
        h.Run(Settle(Solvent, Dec26));
        // December: (80 × 2.30 + 120.00 − 147.20) × 8 / 16.
        Assert.Equal(78.40m, OutputValue(h.Kernel, docs.Mo52, Coating));
        Assert.Equal(78.40m, WipOf(h.Kernel, docs.Mo52));
        CloseThrough(h, Dec(1));

        var po = No(h.Run(Po(V1, Jan(5), Plant, PoLine(Solvent, 80m, 2.00m))), "PO");
        h.Run(IssuePo(po));
        h.Run(Receive(po, Jan(5), RcLine(1, 80m, "S-3")));
        h.Run(Consume(docs.Mo52, Jan(6), Comp(1, 80m, lot: "S-3")));
        h.Run(Time(docs.Mo52, Jan(6), Op(10, 4m)));
        h.Run(OutputLines(docs.Mo52, Jan(7), OutLine(1, 8m), OutLine(2, 64m, "SP-4")));
        var k = h.Kernel;
        // SP-4 returned cumulatively: round(128 × (184.00 + 160.00) / 160) − 147.20 = 128.00.
        var sp4 = CostOf(k, docs.Mo52)!.Outputs.Single(o => o.ItemNo == Spent && o.Lot == "SP-4" && !o.Reversed);
        Assert.Equal(128.00m, sp4.Attributed.Total);
        var january = CostOf(k, docs.Mo52)!.Outputs.Where(o => o.ItemNo == Coating && !o.Reversed).OrderBy(o => o.Version).ToArray();
        Assert.Equal(new[] { 78.40m, 230.40m }, january.Select(o => o.Attributed.Total).ToArray());

        var result = SettleSimulated(h, Solvent, Jan27);

        NothingPosted(result);
        AssertStream(k, Solvent, Plant, Jan27, "2/1", 2.000000m, 80m, 0m, 0.00m);
        AssertStream(k, Spent, Plant, Jan27, "43/20", 2.150000m, 128m, 128m, 275.20m);
        Assert.Equal(0.00m, WipOf(k, docs.Mo52));
        Assert.Equal(78.40m, CostOf(k, docs.Mo52)!.Outputs.Where(o => o.ItemNo == Coating && !o.Reversed).OrderBy(o => o.Version).First().Attributed.Total);
    }

    [Fact]
    public void MF229_a_late_hour_in_January_makes_the_settlement_stale_and_stays_with_Januarys_COATING()
    {
        // [SCENARIO] MF229 (the 20 Jan time posting; COAT tolerance set: erratum E58).
        var h = CycHarness(new CycGivens(CoatTolerance: 50m));
        var docs = Cyc(h, new CycRun(Mo52Batches: 16m));
        h.Run(Settle(Solvent, Dec26));
        CloseThrough(h, Dec(1));
        var po = No(h.Run(Po(V1, Jan(5), Plant, PoLine(Solvent, 80m, 2.00m))), "PO");
        h.Run(IssuePo(po));
        h.Run(Receive(po, Jan(5), RcLine(1, 80m, "S-3")));
        h.Run(Consume(docs.Mo52, Jan(6), Comp(1, 80m, lot: "S-3")));
        h.Run(Time(docs.Mo52, Jan(6), Op(10, 4m)));
        h.Run(OutputLines(docs.Mo52, Jan(7), OutLine(1, 8m), OutLine(2, 64m, "SP-4")));
        h.Run(Settle(Solvent, Jan27));
        var fingerprint = CycleOf(h.Kernel, Solvent, Jan27)!.Fingerprint;

        h.Run(Time(docs.Mo52, Jan(20), Op(10, 1m)));
        h.Run(Settle(Solvent, Jan27));

        var k = h.Kernel;
        Assert.NotEqual(fingerprint, CycleOf(k, Solvent, Jan27)!.Fingerprint);
        var coating = CostOf(k, docs.Mo52)!.Outputs.Where(o => o.ItemNo == Coating && !o.Reversed).OrderBy(o => o.Version).ToArray();
        Assert.Equal(new[] { 78.40m, 260.40m }, coating.Select(o => o.Attributed.Total).ToArray());
        Assert.Equal(0.00m, WipOf(k, docs.Mo52));
        Assert.Equal("43/20", CycleStreamOf(k, Spent, Plant, Jan27)!.UnitCostFraction);
    }

    [Fact]
    public void MF261_a_cycle_formed_on_1_Dec_starts_from_Novembers_part_B_value_without_a_previous_settlement()
    {
        // [SCENARIO] MF261: SOLVENT/PLANT on 30 Nov 50 l, 95.00 (receipt 70 × 1.90, issue 20); BOM SOLVENT valid from 1 Dec.
        var h = CycHarness(
            new CycGivens(SolventBomFrom: Dec(1)),
            StockIn(Nov(5), Plant, RLine(Solvent, 70m, 1.90m, lot: "S-0")),
            StockOut(Nov(10), Plant, ILine(Solvent, 20m, "S-0")));
        Assert.Equal(95.00m, Inv(h.Kernel, Solvent));
        var docs = Cyc(h);

        SettleSimulated(h, Solvent, Dec26);

        var k = h.Kernel;
        Assert.Null(CycleOf(k, Solvent, Nov26));
        Assert.Equal((216.67m, 173.33m), (ConsumedValue(k, docs.Mo50, Solvent), ConsumedValue(k, docs.Mo52, Solvent)));
        Assert.Equal((173.33m, 203.33m), (ConsumedValue(k, docs.Mo51, Spent), OutputValue(k, docs.Mo51, Solvent)));
        Assert.Equal((173.34m, 138.66m), (OutputValue(k, docs.Mo50, Spent), OutputValue(k, docs.Mo52, Spent)));
        AssertStream(k, Solvent, Plant, Dec26, "13/6", 2.166667m, 230m, 50m, 108.33m);
        AssertStream(k, Spent, Plant, Dec26, "13/6", 2.166667m, 144m, 64m, 138.67m);
        Assert.Equal(95.00m, CycleStreamOf(k, Solvent, Plant, Dec26)!.StartValue);
        Assert.Equal((193.33m, 154.67m), (OutputValue(k, docs.Mo50, Coating), OutputValue(k, docs.Mo52, Coating)));
    }

    [Fact]
    public void MF266_a_follows_line_is_a_linear_term_and_a_fixed_output_reversal_cancels_its_source()
    {
        // [SCENARIO] MF266
        var h = CycHarness();
        var docs = Cyc(h, new CycRun(ThroughStep: 3));
        h.Run(ReversePosting(docs.Output51, Dec(5)));
        h.Run(Output(docs.Mo51, Dec(5), 80m, lot: "S-2"));
        var mo52 = OrderNo(h.Run(CoOrder(Coating, 8m, Dec(5))));
        h.Run(Release(mo52, Dec(5)));
        var first = PostingNo(h.Run(Consume(mo52, Dec(6), Comp(1, 80m, lot: "S-2"))));
        h.Run(ReversePosting(first, Dec(6)));
        h.Run(Consume(mo52, Dec(6), Comp(1, 80m, lot: "S-2")));
        h.Run(Time(mo52, Dec(6), Op(10, 4m)));
        h.Run(OutputLines(mo52, Dec(7), OutLine(1, 8m), OutLine(2, 64m, "SP-2")));
        Sell(h, Coating, 2m, Dec(15));

        SettleSimulated(h, Solvent, Dec26);

        var k = h.Kernel;
        AssertStream(k, Solvent, Plant, Dec26, "23/10", 2.300000m, 260m, 0m, 0.00m);
        AssertStream(k, Spent, Plant, Dec26, "23/10", 2.300000m, 144m, 64m, 147.20m);
        Assert.Equal(230.00m, ConsumedValue(k, docs.Mo50, Solvent));
        Assert.Equal(184.00m, ConsumedValue(k, mo52, Solvent));
        Assert.Equal(214.00m, OutputValue(k, docs.Mo51, Solvent));
        Assert.Equal((184.00m, 147.20m), (OutputValue(k, docs.Mo50, Spent), OutputValue(k, mo52, Spent)));
        Assert.Equal((196.00m, 156.80m), (OutputValue(k, docs.Mo50, Coating), OutputValue(k, mo52, Coating)));
        Assert.All(new[] { docs.Mo50, docs.Mo51, mo52 }, o => Assert.Equal(0.00m, WipOf(k, o)));
        Assert.Equal(39.20m, Cogs1(k));
        EveryEntryBalances(k);
    }

    // --- the shared preconditions ------------------------------------------------------------------------------------------

    [Fact]
    public void An_unknown_key_is_refused_cycle_not_found()
    {
        var h = CycHarness();
        Cyc(h);
        var error = Refused(h, Coating, Dec26, "cost.cycle-not-found");
        Assert.Equal("cycleKey", error.Field);
        Refused(h, "NO-SUCH-ITEM", Dec26, "cost.cycle-not-found");
    }

    [Fact]
    public void A_closed_period_is_refused()
    {
        var h = CycHarness();
        Cyc(h);
        Refused(h, Solvent, "2026-10", "period.closed");
    }

    [Fact]
    public void A_member_stream_with_unprocessed_rows_is_refused_cycle_pending_suggesting_cost_adjust()
    {
        var h = CycHarness();
        Cyc(h);
        h.StopCosting();
        h.Run(StockOut(Dec(20), Plant, ILine(Spent, 1m, "SP-2")));

        var error = Refused(h, Solvent, Dec26, "cost.cycle-pending");

        Assert.Equal("cycleKey", error.Field);
        Assert.Contains(Spent, Arg(error, "stream"), StringComparison.Ordinal);
        Assert.Equal("cost.adjust", error.Suggestion?.Command);
        h.StartCosting();
        h.Run(Settle(Solvent, Dec26));
    }

    [Fact]
    public void A_cycle_order_with_unprocessed_rows_is_refused_cycle_pending_suggesting_production_adjust_cost()
    {
        var h = CycHarness(new CycGivens(CoatTolerance: 50m));
        var docs = Cyc(h);
        h.StopProduction();
        h.Run(Time(docs.Mo52, Dec(20), Op(10, 1m)));

        var error = Refused(h, Solvent, Dec26, "cost.cycle-pending");

        Assert.Contains(docs.Mo52, Arg(error, "stream"), StringComparison.Ordinal);
        Assert.Equal("production.adjust-cost", error.Suggestion?.Command);
    }

    [Fact]
    public void Rows_dated_after_the_periods_end_do_not_hold_the_settlement()
    {
        // "unprocessed movement rows or notices dated on or before the period's end": a January row waits for no one.
        var h = CycHarness();
        Cyc(h);
        h.StopCosting();
        h.Run(StockOut(Jan(4), Plant, ILine(Spent, 1m, "SP-2")));

        h.Run(Settle(Solvent, Dec26));

        Assert.Equal("23/10", CycleStreamOf(h.Kernel, Spent, Plant, Dec26)!.UnitCostFraction);
    }
}
