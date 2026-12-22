using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory.Tests.A2;
using static NewDay.Modules.Inventory.Tests.B.CostingTestData;
using static NewDay.Modules.Inventory.Tests.B.CostPendingOpenSetKit;
using static NewDay.Modules.Inventory.Tests.InventoryTestData;

namespace NewDay.Modules.Inventory.Tests.B;

/// <summary>
/// #771 as properties over random histories (the A1 and A2 documents of <see cref="CostingPropertyTests"/> on W, F, P and S
/// at MAIN and SHOP, some of the last steps dated in December; the worker stopped and started at random; people's
/// <c>cost.adjust</c> with random <c>toVersion</c>; November soft-closed and reopened), checked after every step:
/// (1) the <c>cost.pending</c> blockers equal the full scan, a fold over every logged event, for any period, and the
/// close of November and the <c>cost.pending</c> list agree with it (behaviour unchanged; passes before and after #771);
/// (2) the close reads no key of an item and location that is not pending, and its footprint grows with the pending
/// ones only (#771). A fixed history walks every path: pairs in, out and back in, partial batches, a transfer, a
/// December posting, a reversal and a soft-closed November that refuses the worker. In memory.
/// </summary>
public sealed class CostPendingOpenSetPropertyTests
{
    private static readonly string[] AllItems = [W, F, P, S];
    private static readonly string[] Locations = [Main, Shop];

    private static readonly (DateOnly Start, DateOnly End)[] Ranges =
    [
        (new DateOnly(2026, 10, 1), new DateOnly(2026, 10, 31)), (Nov(1), Nov(4)), (Nov(5), Nov(6)), (Nov(1), Nov(30)), (December(1), December(3)), (December(1), December(31)),
    ];

    /// <summary>s[0..8] as the A2 generator reads them; s[9] picks the step kind.</summary>
    private static readonly Gen<int[][]> Steps = Gen.Int[0, 9999].Array[10].Array[1, 30];

    private enum StepKind
    {
        Document,
        PersonAdjust,
        Stop,
        Start,
        SoftClose,
        Reopen,
    }

    private static StepKind KindOf(int[] s) => (s[9] % 100) switch
    {
        < 68 => StepKind.Document,
        < 82 => StepKind.PersonAdjust,
        < 88 => StepKind.Stop,
        < 94 => StepKind.Start,
        < 97 => StepKind.SoftClose,
        _ => StepKind.Reopen,
    };

    /// <summary>Half the generated documents move FILTER where the A2 generator moves WIDGET (as <see cref="CostingPropertyTests"/>).</summary>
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

    /// <summary>Step <paramref name="i"/>'s document: the A2 generator's (dated 2 Nov + i / 4), from step 20 on now and then dated in December.</summary>
    private static Command DocumentOf(int[] s, int i)
    {
        var command = WithFilter(InventoryA2PropertyTests.ToCommand(s, i), s[3] % 2 == 0);
        return i >= 20 && s[9] % 3 == 0 ? Dated(command, December(i - 19)) : command;
    }

    /// <summary>A person's cost.adjust: random item and location, toVersion null or position + 0…3.</summary>
    private static AdjustCost PersonAdjust(CostingHarness costing, int[] s)
    {
        var item = AllItems[s[0] % 4];
        var location = Locations[s[1] % 2];
        long? to = s[2] % 4 == 0 ? null : costing.Position(item, location) + (s[2] % 4);
        return Adjust(item, location, toVersion: to);
    }

    private static void RunHistory(int[][] steps, Action<CostingHarness> check)
    {
        var costing = NewCosting();
        for (var i = 0; i < steps.Length; i++)
        {
            var s = steps[i];
            switch (KindOf(s))
            {
                case StepKind.Document:
                    var document = DocumentOf(s, i);
                    costing.Execute(document, document is PostStockCount ? InventoryA2TestData.AnnaPosts : null);
                    break;
                case StepKind.PersonAdjust:
                    costing.Execute(PersonAdjust(costing, s));
                    break;
                case StepKind.Stop:
                    costing.Stop();
                    break;
                case StepKind.Start:
                    costing.Start();
                    break;
                case StepKind.SoftClose:
                    costing.Execute(new SoftClosePeriod(Id(), Nov(1), s[0] % 2 == 0 ? ["cost.adjust"] : ["revaluation.post"]));
                    break;
                default:
                    costing.Execute(new ReopenPeriod(Id(), Nov(1)));
                    break;
            }

            check(costing);
        }

        ReplayAssert.RebuildsIdenticalState(costing.Kernel);
    }

    private static string Print(int[][] steps) =>
        Json(steps.Select((s, i) => new { kind = KindOf(s).ToString(), document = KindOf(s) == StepKind.Document ? DocumentOf(s, i) : null }));

    /// <summary>
    /// A fixed history through every path, checked after each step: three pairs pending then costed by the worker;
    /// FILTER:SHOP pending again (issue 5 Nov), a transfer MAIN → SHOP (6 Nov) making FILTER:MAIN pending, a partial
    /// batch, both costed; WIDGET:MAIN pending from 2 Dec; the 5 Nov issue reversed on 7 Nov; November soft-closed without
    /// cost.adjust and the worker run (COST21: its batches commit, dated 1 Dec); reopened, FILTER:SHOP back in (8 Nov)
    /// and costed by a person.
    /// </summary>
    private static void RunDirected(Action<CostingHarness> check)
    {
        var costing = NewCosting();
        void Step(Action action)
        {
            action();
            check(costing);
        }

        Step(costing.Stop);
        Step(() => costing.Run(Receipt(Nov(2), Shop, RLine(F, 10m, 2.00m))));
        Step(() => costing.Run(Receipt(Nov(2), Main, RLine(F, 10m, 2.00m, A01))));
        Step(() => costing.Run(Receipt(Nov(3), Main, RLine(W, 5m, 12.50m, A01))));
        Step(() => costing.Start());
        Step(costing.Stop);
        Step(() => costing.Run(IssueF(Nov(5), 3m)));
        Step(() => costing.Run(TransferF(Nov(6), 4m)));
        Step(() => costing.Run(Adjust(F, Shop, toVersion: 2)));
        Step(() => costing.Run(Adjust(F, Main)));
        Step(() => costing.Run(Adjust(F, Shop)));
        Step(() => costing.Run(Issue(December(2), Main, ILine(W, 1m, A01))));
        Step(() => costing.Run(Reverse("ST-4", Nov(7))));
        Step(() => costing.Run(new SoftClosePeriod(Id(), Nov(1), ["revaluation.post"])));
        Step(() => costing.Start());
        Assert.False(costing.Pending(F, Shop) || costing.Pending(W, Main), "COST21: the worker's batches commit, the November one dated 1 Dec.");
        Step(costing.Stop);
        Step(() => costing.Run(new ReopenPeriod(Id(), Nov(1))));
        Step(() => costing.Run(IssueF(Nov(8), 1m)));
        Step(() => costing.Run(Adjust(F, Shop)));
        ReplayAssert.RebuildsIdenticalState(costing.Kernel);
    }

    /// <summary>The fold, after checking it agrees with the kernel's own derived pending state and that no notice was sent.</summary>
    private static PendingPair[] CheckedFold(InMemoryKernel kernel)
    {
        AssertNoNotices(kernel);
        var pending = Fold(kernel.Log);
        Assert.Equal(Json(KernelPending(kernel)), Json(pending));
        return pending;
    }

    private static int s_blocked;

    private static void TheCloseBlocksOnTheFullScan(CostingHarness costing)
    {
        var kernel = costing.Kernel;
        var pending = CheckedFold(kernel);
        foreach (var (start, end) in Ranges)
        {
            Assert.Equal(Json(Expected(pending, end)), Json(Sync(SlotAsync(kernel, start, end))));
        }

        var close = kernel.Simulate(TestContexts.Default, CommandPlan.Of(new ClosePeriod(Id(), Nov(1))));
        var november = Expected(pending, Nov(30));
        if (november.Length > 0)
        {
            Assert.Equal(Json(Refusal(Nov(1), Nov(30), november)), Json(close.Errors));
        }
        else
        {
            Assert.DoesNotContain(close.Errors, e => e.Code == InventoryErrors.CostPending || e.Code == PeriodErrorCodes.CloseBlocked);
        }

        Assert.Equal(Json(pending), Json(Listed(Sync(All<CostPendingRow>(kernel, InventoryReadNames.CostPending, limit: 500)))));
        s_blocked += november.Length;
    }

    private static readonly Lazy<int> Baseline = new(() =>
        Names(NewCosting().Kernel.Simulate(TestContexts.Default, CommandPlan.Of(new ClosePeriod(Id(), Nov(1))))).Count);

    private static int s_costed;

    private static void TheCloseReadsOnlyThePendingOnes(CostingHarness costing)
    {
        var kernel = costing.Kernel;
        var pending = CheckedFold(kernel);
        var close = kernel.Simulate(TestContexts.Default, CommandPlan.Of(new ClosePeriod(Id(), Nov(1))));
        var costed = Pairs(kernel).Where(p => !pending.Any(q => q.Item == p.Item && q.Location == p.Location)).ToArray();

        AssertNoKeyOf(close, costed, "costed");
        var names = Names(close).Count;
        Assert.True(
            names <= Baseline.Value + 2 + (4 * pending.Length),
            $"The close touched {names} names with {pending.Length} pending and {costed.Length} costed items and locations; with none it touches {Baseline.Value}.");
        s_costed += costed.Length;
    }

    [Fact]
    public void The_close_blocks_on_exactly_the_items_and_locations_the_full_scan_finds_pending_for_any_period()
    {
        // [INVARIANT] Behaviour unchanged by #771 (COST50, COST52, COST53, COST57): after every step, for every period
        // asked, the cost.pending blockers (text, args, order) equal the fold over all events; the close of November is
        // refused with exactly them (period.close-blocked first) or not blocked; the cost.pending list agrees. Replay = state.
        s_blocked = 0;
        Steps.Sample(steps => RunHistory(steps, TheCloseBlocksOnTheFullScan), iter: 40, threads: 1, print: Print);
        RunDirected(TheCloseBlocksOnTheFullScan);

        Assert.True(s_blocked > 40, $"The histories must leave pending items and locations in November; only {s_blocked} blockers were seen.");
    }

    [Fact]
    public void The_close_reads_only_the_pending_items_and_locations_after_every_step()
    {
        // [INVARIANT] #771: after every step the close of November reads no stream keyed by an item and location that is
        // not pending (cost stream, movement row, cost inbox), and touches at most 2 + 4 names per pending pair more than
        // the close of a company where nothing ever moved.
        s_costed = 0;
        Steps.Sample(steps => RunHistory(steps, TheCloseReadsOnlyThePendingOnes), iter: 40, threads: 1, print: Print);
        RunDirected(TheCloseReadsOnlyThePendingOnes);

        Assert.True(s_costed > 40, $"The histories must leave costed items and locations; only {s_costed} were seen.");
    }
}
