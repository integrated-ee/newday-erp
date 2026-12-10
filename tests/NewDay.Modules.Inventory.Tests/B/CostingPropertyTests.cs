using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory.Tests.A2;
using static NewDay.Modules.Inventory.Tests.B.CostingTestData;
using static NewDay.Modules.Inventory.Tests.InventoryTestData;

namespace NewDay.Modules.Inventory.Tests.B;

/// <summary>
/// docs/specs/costing.md "Invariants (property-tested)". The generator makes random sequences of the A1 and A2 documents
/// (receipts, issues, transfers both ways, bin moves, counts and reversals of random earlier documents) on W (average) and
/// F, P and S (FIFO) at MAIN and SHOP, with dates moving forward; the worker runs to quiescence at random points and is
/// stopped at others; people send <c>cost.adjust</c> with random <c>toVersion</c>; November is soft-closed and reopened at
/// random. COST71 is checked on every <c>cost.adjust</c> and <c>period.close</c> by <see cref="CostingHarness"/>.
/// </summary>
public sealed class CostingPropertyTests
{
    private static readonly string[] AllItems = [W, F, P, S];
    private static readonly string[] Locations = [Main, Shop];

    /// <summary>s[0..8] as the A2 generator reads them; s[9] picks the step kind.</summary>
    private static readonly Gen<int[]> Step = Gen.Int[0, 9999].Array[10];

    private static readonly Gen<int[][]> Steps = Step.Array[1, 30];

    /// <summary>One step: a document (70 %), a person's cost.adjust, stopping or starting the worker, or a period change.</summary>
    private static Command? ToStep(int[] s, int i, out StepKind kind)
    {
        var pick = s[9] % 100;
        kind = pick switch
        {
            < 70 => StepKind.Document,
            < 80 => StepKind.PersonAdjust,
            < 85 => StepKind.Stop,
            < 90 => StepKind.Start,
            < 95 => StepKind.SoftClose,
            _ => StepKind.Reopen,
        };
        return kind switch
        {
            StepKind.Document => WithFilter(InventoryA2PropertyTests.ToCommand(s, i), s[3] % 2 == 0),
            StepKind.SoftClose => new SoftClosePeriod(Id(), Nov(1), s[0] % 2 == 0 ? ["cost.adjust"] : ["revaluation.post"]),
            StepKind.Reopen => new ReopenPeriod(Id(), Nov(1)),
            _ => null,
        };
    }

    private enum StepKind
    {
        Document,
        PersonAdjust,
        Stop,
        Start,
        SoftClose,
        Reopen,
    }

    /// <summary>Half the generated documents move FILTER (FIFO, no tracking) where the A2 generator moves WIDGET.</summary>
    private static Command WithFilter(Command command, bool filter)
    {
        if (!filter)
        {
            return command;
        }

        static string Swap(string item) => item == W ? F : item;
        return command switch
        {
            PostStockReceipt r => r with { Lines = [.. r.Lines.Select(l => l with { ItemNo = Swap(l.ItemNo) })] },
            PostStockIssue r => r with { Lines = [.. r.Lines.Select(l => l with { ItemNo = Swap(l.ItemNo) })] },
            PostStockTransfer r => r with { Lines = [.. r.Lines.Select(l => l with { ItemNo = Swap(l.ItemNo) })] },
            MoveStockBins r => r with { Lines = [.. r.Lines.Select(l => l with { ItemNo = Swap(l.ItemNo) })] },
            PostStockCount r => r with { Lines = [.. r.Lines.Select(l => l with { ItemNo = Swap(l.ItemNo) })] },
            _ => command,
        };
    }

    /// <summary>A person's cost.adjust: random item and location, toVersion null or position + 0…3 (sometimes past the newest row).</summary>
    private static AdjustCost PersonAdjust(CostingHarness costing, int[] s)
    {
        var item = AllItems[s[0] % 4];
        var location = Locations[s[1] % 2];
        long? to = s[2] % 4 == 0 ? null : costing.Position(item, location) + (s[2] % 4);
        return Adjust(item, location, toVersion: to);
    }

    /// <summary>Runs one generated history; returns the harness and the reversals of receipts with an explicit offset.</summary>
    private static (CostingHarness Costing, List<(string Receipt, string Reversal, string Offset)> Reversals) RunHistory(int[][] steps)
    {
        var costing = NewCosting();
        var documents = new Dictionary<string, Command>(StringComparer.Ordinal);
        var reversals = new List<(string, string, string)>();
        for (var i = 0; i < steps.Length; i++)
        {
            var command = ToStep(steps[i], i, out var kind);
            switch (kind)
            {
                case StepKind.Stop:
                    costing.Stop();
                    break;
                case StepKind.Start:
                    costing.Start();
                    break;
                case StepKind.PersonAdjust:
                    costing.Execute(PersonAdjust(costing, steps[i]));
                    break;
                default:
                    var context = command is PostStockCount ? InventoryA2TestData.AnnaPosts : null;
                    var result = costing.Execute(command!, context);
                    if (!result.Committed)
                    {
                        break;
                    }

                    foreach (var number in result.Numbers.Where(n => n.Series == Series))
                    {
                        documents[number.Value] = command!;
                    }

                    if (command is ReverseStockDocument reverse
                        && documents.GetValueOrDefault(reverse.DocumentNo) is PostStockReceipt { Lines: [{ OffsetAccount: { } offset }] }
                        && offset != Adjustment)
                    {
                        reversals.Add((reverse.DocumentNo, reverse.DocumentNo, offset)); // a reversal draws no number: its entry carries the original's
                    }

                    break;
            }
        }

        return (costing, reversals);
    }

    [Fact]
    public void Every_costing_invariant_holds_once_the_worker_has_caught_up_and_running_it_twice_changes_nothing()
    {
        Steps.Sample(
            steps =>
            {
                var (costing, reversals) = RunHistory(steps);
                var kernel = costing.Kernel;
                costing.Start();
                if (IsNovemberSoftClosed(kernel))
                {
                    costing.Run(new ReopenPeriod(Id(), Nov(1)));
                }

                // Cost pending clears; inventory account = value on hand = open layers; value never stranded.
                var snapshot = CostingChecks.Snapshot(kernel, Company);
                CostingChecks.NothingPending(snapshot);
                CostingChecks.InventoryEqualsValueOnHandEqualsLayers(snapshot);
                CostingChecks.ValueNeverStranded(snapshot);

                // Replaying costs gives the same result to the cent; replaying events rebuilds identical state; FIFO order.
                CostOracle.AssertStoredCostsEqualRecosting(kernel, Company);
                CostOracle.AssertEventsRebuildCostState(kernel, Company);

                // Average adjustments are zero.
                Assert.All(Applied(kernel, W, Main).Concat(Applied(kernel, W, Shop)).SelectMany(a => a.Lines), l => Assert.Equal(0m, l.Adjustment));

                // Offsets net as decided: a receipt's own offset nets to zero over the receipt and its reversal.
                foreach (var (receipt, reversal, offset) in reversals)
                {
                    Assert.Equal(0m, NetOf(kernel, offset, receipt, reversal));
                }

                // Running cost adjustment twice changes nothing.
                var fingerprint = costing.Fingerprint();
                foreach (var batch in costing.Attempts.Where(a => a.Outcome == CostBatchOutcome.Committed).ToArray())
                {
                    var again = kernel.Execute(WorkerContext, CommandPlan.Of(new AdjustCost(batch.CommandId, batch.ItemNo, batch.LocationCode, batch.FromVersion, batch.ToVersion)));
                    Assert.True(again.Duplicate);
                }

                foreach (var s in snapshot.Where(s => s.Position >= 1))
                {
                    Assert.Equal("cost.stale-batch", Assert.Single(kernel.Execute(TestContexts.Default, CommandPlan.Of(Adjust(s.Item, s.Location, 1, s.Position))).Errors).Code);
                }

                foreach (var s in snapshot)
                {
                    Assert.Contains(kernel.Execute(TestContexts.Default, CommandPlan.Of(Adjust(s.Item, s.Location))).Errors, e => e.Code == "cost.up-to-date");
                }

                costing.Redeliver();
                costing.Redeliver(freshWorker: true);
                Assert.Equal(fingerprint, costing.Fingerprint());

                // Closing a period with only stock postings succeeds; replay and the ledger hold.
                Assert.Single(Emitted<PeriodClosed>(costing.Run(new ClosePeriod(Id(), Nov(1)))));
                LedgerAssert.Balanced(kernel);
                ReplayAssert.RebuildsIdenticalState(kernel);
            },
            iter: 60,
            threads: 1,
            print: steps => Json(steps.Select((s, i) => new { kind = s[9] % 100, command = ToStep(s, i, out _) })));
    }

    [Fact]
    public void Any_split_into_batches_gives_the_same_costs_to_the_cent()
    {
        // "The same holds for any random split into batches": one run costs after every document, the other has the worker
        // stopped while people send random batches, then catches up. Costs, layers and every account balance agree.
        Gen.Select(Steps, Gen.Int[1, 4].Array[40]).Sample(
            sample =>
            {
                var (steps, splits) = sample;
                var documents = steps.Select((s, i) => WithFilter(InventoryA2PropertyTests.ToCommand(s, i), s[3] % 2 == 0)).ToArray();

                var eager = NewCosting();
                var lazy = NewCosting();
                lazy.Stop();
                var split = 0;
                foreach (var document in documents)
                {
                    var context = document is PostStockCount ? InventoryA2TestData.AnnaPosts : null;
                    var a = eager.Execute(document, context);
                    var b = lazy.Execute(document, context);
                    Assert.Equal(a.Committed, b.Committed);
                    foreach (var item in AllItems)
                    {
                        foreach (var location in Locations)
                        {
                            if (lazy.Pending(item, location) && splits[split++ % splits.Length] == 1)
                            {
                                lazy.Execute(Adjust(item, location, toVersion: lazy.Position(item, location) + 1));
                            }
                        }
                    }
                }

                lazy.Start();

                foreach (var item in AllItems)
                {
                    foreach (var location in Locations)
                    {
                        Assert.Equal(Json(CostOf(eager, item, location)), Json(CostOf(lazy, item, location)));
                        for (var version = 1L; version <= eager.Version(item, location); version++)
                        {
                            for (var line = 1; line <= 3; line++)
                            {
                                Assert.Equal(Json(RowOf(eager, item, location, version, line)), Json(RowOf(lazy, item, location, version, line)));
                            }
                        }
                    }
                }

                Assert.Equal(Json(LedgerAssert.TrialBalance(eager.Kernel)), Json(LedgerAssert.TrialBalance(lazy.Kernel)));
            },
            iter: 40,
            threads: 1,
            print: sample => Json(new { documents = sample.Item1.Select((s, i) => WithFilter(InventoryA2PropertyTests.ToCommand(s, i), s[3] % 2 == 0)), splits = sample.Item2 }));
    }

    private static object? CostOf(CostingHarness costing, string item, string location) =>
        costing.Cost(item, location) is { } c ? new { c.Position, c.PoolQuantity, c.PoolValue, c.Layers, c.AdjustmentTotal } : null;

    private static object? RowOf(CostingHarness costing, string item, string location, long version, int line) =>
        costing.CostRow(item, location, version, line) is { } r ? new { r.Kind, r.Quantity, r.Provisional, r.Actual, r.Adjustment, r.Takes } : null;

    private static bool IsNovemberSoftClosed(InMemoryKernel kernel) =>
        kernel.Log.Where(e => (e.Event is PeriodSoftClosed { Start: var s } && s == Nov(1)) || (e.Event is PeriodReopened { Start: var r } && r == Nov(1)))
            .LastOrDefault()?.Event is PeriodSoftClosed;
}
