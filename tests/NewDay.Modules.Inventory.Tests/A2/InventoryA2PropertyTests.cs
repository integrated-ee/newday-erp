using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Inventory.Tests.A2.InventoryA2TestData;
using static NewDay.Modules.Inventory.Tests.InventoryTestData;

namespace NewDay.Modules.Inventory.Tests.A2;

/// <summary>
/// docs/specs/inventory.md "Invariants (property-tested)", part A2: random sequences of receipts, issues, opening
/// receipts and reversals (the A1 generator) mixed with transfers, bin moves, counts and reversals of any earlier
/// document, on W, P and S at MAIN and SHOP, with dates that move forward and refused commands included. Over these:
/// the kernel harness (simulate = execute, refusals change nothing, entries balance, replay rebuilds identical state),
/// every A1 invariant (no negative stock, on hand = the stock ledger, value never stranded, the inventory account = value
/// on hand per stock reference, dates forward per stream), bin moves never touch the journal, transfers keep value inside
/// the inventory account, counts leave the counted quantity, retries are duplicates, rows are written once, and reverse
/// is undo for a transfer, bin move or count nothing else touched.
/// </summary>
public sealed class InventoryA2PropertyTests
{
    private static readonly string[] Items = [W, P, S];
    private static readonly string[] Locations = [Main, Shop];
    private static readonly string[] SerialPool = ["SN-1", "SN-2", "SN-3", "SN-4"];
    private static readonly decimal[] Costs = [0m, 0.125m, 3.333333m, 12.50m, 100.00m, 1.01m];

    /// <summary>One step: nine small numbers; the ninth picks A1 (receipt, issue, opening, reversal) or A2 commands.</summary>
    private static readonly Gen<int[]> Step = Gen.Int[0, 9999].Array[9];

    /// <summary>Sequences of 1 to 30 steps; step i is dated 2 Nov + i / 4 days.</summary>
    private static readonly Gen<int[][]> Steps = Step.Array[1, 30];

    private static string? BinAt(string location, int pick) => location == Main ? (pick % 2 == 0 ? A01 : A02) : null;

    /// <summary>The picks of line <paramref name="k"/> of a document: line 0 uses the step itself, later lines shifted picks.</summary>
    private static int[] LineSeed(int[] s, int k) => [.. s.Select((v, idx) => (v + (k * (idx + 1) * 7919)) % 10000)];

    /// <summary>
    /// Turns step <paramref name="i"/> into a command: about half A1 commands, half A2. A2 documents have 1–3 lines (#194
    /// m3); the header (date, locations) comes from the step, each line's item, bins, lot, quantity and serials from its
    /// own seed, so lines of one document may share a bucket, a serial or an item, and are sometimes refused for it.
    /// </summary>
    internal static Command ToCommand(int[] s, int i)
    {
        var kind = s[8] % 10;
        if (kind < 4)
        {
            return InventoryPropertyTests.ToCommand(s, i);
        }

        var date = Nov(2 + (i / 4));
        var from = Locations[s[1] % 2];
        var lineCount = 1 + (s[7] % 3);
        var seeds = Enumerable.Range(0, lineCount).Select(k => LineSeed(s, k)).ToArray();

        static string ItemOf(int[] l) => Items[l[0] % 3];
        static string? LotOf(int[] l) => ItemOf(l) == P ? (l[3] % 2 == 0 ? "L-1" : "L-2") : null;
        static decimal QuantityOf(int[] l) => ItemOf(l) == S ? 1 + (l[4] % 2) : (l[4] % 7 == 0 ? 0.5m : 1 + (l[4] % 5));
        static IReadOnlyList<string>? SerialsOf(int[] l) =>
            ItemOf(l) == S ? [.. Enumerable.Range(0, (int)QuantityOf(l)).Select(k => SerialPool[(l[5] + k) % SerialPool.Length])] : null;

        switch (kind)
        {
            case 4:
            case 5:
            {
                // Mostly to the other location; now and then the same one (refused stock.same-location).
                var to = s[6] % 20 == 0 ? from : (from == Main ? Shop : Main);
                return Transfer(date, from, to, [.. seeds.Select(l => TLine(ItemOf(l), QuantityOf(l), BinAt(from, l[2]), BinAt(to, l[6] / 3), LotOf(l), SerialsOf(l)))]);
            }

            case 6:
            {
                // Mostly at MAIN between its two bins; now and then at SHOP or into the same bin (both refused).
                var location = s[1] % 9 == 0 ? Shop : Main;
                return Move(date, location, [.. seeds.Select(l =>
                {
                    var fromBin = l[2] % 2 == 0 ? A01 : A02;
                    var toBin = l[6] % 15 == 0 ? fromBin : (fromBin == A01 ? A02 : A01);
                    return MLine(ItemOf(l), QuantityOf(l), fromBin, toBin, LotOf(l), SerialsOf(l));
                })]);
            }

            case 7:
            case 8:
                return Count(date, from, [.. seeds.Select(l =>
                {
                    var item = ItemOf(l);
                    decimal counted = item == S ? l[4] % 2 : l[4] % 7;
                    string? serial = item == S ? SerialPool[l[5] % SerialPool.Length] : null;
                    decimal? cost = l[6] % 3 == 0 ? null : Costs[l[6] % Costs.Length];
                    return CLine(item, counted, BinAt(from, l[2]), LotOf(l), serial, unitCost: cost);
                })]);

            default:
                return Reverse("ST-" + (1 + (s[6] % 12)), date);
        }
    }

    private static Command[] Commands(int[][] steps) => [.. steps.Select(ToCommand)];

    private static InMemoryKernel Fresh()
    {
        var kernel = new InMemoryKernel(ModuleCatalog.Build(A2Modules()));
        foreach (var command in Givens())
        {
            Run(kernel, command);
        }

        return kernel;
    }

    [Fact]
    public void The_kernel_harness_holds_with_transfers_moves_and_counts_and_replay_rebuilds_identical_state()
    {
        // CheckSequences simulates then executes every plan (they must agree, and the simulation writes nothing), checks a
        // refused plan changed nothing, every entry balances, and replaying the log rebuilds identical state, sync rows,
        // list index entries and read models; then the A1 invariants (inventory account = value on hand per stock
        // reference, no negative bucket, on hand = the stock ledger, value never stranded, dates forward).
        KernelProperties.CheckSequences(
            Fresh,
            Steps.Select(steps => Commands(steps).Select(c => new[] { c }).ToArray()),
            invariant: InventoryPropertyTests.AllInvariants,
            iterations: 60);
    }

    [Fact]
    public void Every_invariant_holds_after_every_commit_bin_moves_never_touch_the_journal_and_retries_are_duplicates()
    {
        Steps.Sample(
            steps =>
            {
                var kernel = Fresh();
                var rows = new Dictionary<StreamId, string>();
                var committed = new List<Command>();
                var kinds = new Dictionary<string, Command>(StringComparer.Ordinal);
                foreach (var command in Commands(steps))
                {
                    var journal = kernel.Journal.Count;
                    var valueBefore = Items.ToDictionary(i => i, i => Locations.Sum(l => Position(kernel, i, l).Value));
                    var result = kernel.Execute(TestContexts.Default, CommandPlan.Of(command));
                    if (result.Committed)
                    {
                        committed.Add(command);
                        foreach (var number in result.Numbers)
                        {
                            kinds[number.Value] = command;
                        }

                        CheckCommitted(kernel, command, result, journal, valueBefore, kinds);
                    }
                    else
                    {
                        Assert.Equal(journal, kernel.Journal.Count);
                    }

                    InventoryPropertyTests.AllInvariants(kernel);
                    RowsAreWrittenOnce(kernel, rows);
                }

                var log = kernel.Log.Count;
                var entries = kernel.Journal.Count;
                foreach (var command in committed)
                {
                    var retry = kernel.Execute(TestContexts.Default, CommandPlan.Of(command));
                    Assert.True(retry.Duplicate, $"A retry of committed {ContractNameAttribute.Of(command.GetType())} must be a duplicate.");
                }

                Assert.Equal((log, entries), (kernel.Log.Count, kernel.Journal.Count));
            },
            iter: 80,
            threads: 1,
            print: steps => Json(Commands(steps)));
    }

    /// <summary>The A2 checks on one committed command.</summary>
    private static void CheckCommitted(InMemoryKernel kernel, Command command, ExecutionResult result, int journalBefore, Dictionary<string, decimal> valueBefore, Dictionary<string, Command> kinds)
    {
        switch (command)
        {
            case MoveStockBins:
                // Bin moves never touch the journal, and move no value.
                Assert.Empty(result.JournalEntries);
                Assert.Equal(journalBefore, kernel.Journal.Count);
                Assert.All(Emitted<StockMovementPosted>(result).SelectMany(m => m.Lines), l => Assert.Equal(0m, l.Value));
                Assert.All(Emitted<StockMovementPosted>(result), m => Assert.Equal(StockMovementKind.BinMove, m.Kind));
                break;

            case PostStockTransfer transfer:
            {
                // Value moves between stock references of the inventory account and nowhere else; the item's total value is kept.
                // (A transfer of zero value posts no lines, so it may have no entry: "zero lines are left out".)
                Assert.True(result.JournalEntries.Count <= 1, "A transfer posts at most one entry.");
                Assert.All(result.JournalEntries.SelectMany(e => e.Lines), l => Assert.True(l.Account == InventoryAccount && l.Stock is not null, $"A transfer posted to {l.Account}."));
                foreach (var item in transfer.Lines.Select(l => l.ItemNo).Distinct())
                {
                    Assert.Equal(valueBefore[item], Locations.Sum(l => Position(kernel, item, l).Value));
                }

                var lines = Emitted<StockMovementPosted>(result).SelectMany(m => m.Lines).ToArray();
                Assert.Equal(0m, lines.Sum(l => l.Value));
                break;
            }

            case PostStockCount count:
            {
                // Each counted bucket holds its counted quantity afterwards (a serial line: the serial is there iff counted 1).
                foreach (var line in count.Lines)
                {
                    if (line.Serial is { } serial)
                    {
                        var state = Serial(kernel, line.ItemNo, serial);
                        var here = state is { InStock: true } && state.LocationCode == count.LocationCode && state.Bin == line.Bin;
                        Assert.Equal(line.CountedQuantity == 1m, here);
                    }
                    else
                    {
                        Assert.Equal(line.CountedQuantity, Bucket(kernel, line.ItemNo, count.LocationCode, line.Bin, line.Lot));
                    }
                }

                // A serial appears on at most one line of a committed count (#194 M1).
                var counted = count.Lines.Where(l => l.Serial is not null).Select(l => l.ItemNo + "/" + l.Serial).ToArray();
                Assert.Equal(counted.Length, counted.Distinct(StringComparer.Ordinal).Count());

                // A count is one movement of kind count per stream it changes.
                Assert.All(Emitted<StockMovementPosted>(result), m => Assert.Equal(StockMovementKind.Count, m.Kind));

                // Only the adjustment account offsets a count.
                Assert.All(result.JournalEntries.SelectMany(e => e.Lines), l => Assert.True(l.Account is InventoryAccount or Adjustment, $"A count posted to {l.Account}."));
                break;
            }

            case ReverseStockDocument reverse when kinds.TryGetValue(reverse.DocumentNo, out var original) && original is MoveStockBins:
                Assert.Empty(result.JournalEntries);
                Assert.Equal(journalBefore, kernel.Journal.Count);
                break;

            case ReverseStockDocument reverse when kinds.TryGetValue(reverse.DocumentNo, out var original) && original is PostStockTransfer transfer:
                Assert.All(result.JournalEntries.SelectMany(e => e.Lines), l => Assert.Equal(InventoryAccount, l.Account));
                Assert.All(transfer.Lines.Select(l => l.ItemNo).Distinct(), item => Assert.Equal(valueBefore[item], Locations.Sum(l => Position(kernel, item, l).Value)));
                break;
        }
    }

    [Fact]
    public void Reverse_is_undo_for_a_transfer_bin_move_or_count_nothing_else_touched()
    {
        var gen = Gen.Select(Steps, Step);
        gen.Sample(
            sample =>
            {
                var (history, last) = sample;
                var kernel = Fresh();
                foreach (var command in Commands(history))
                {
                    kernel.Execute(TestContexts.Default, CommandPlan.Of(command));
                }

                // Force an A2 document (transfer, move or count) from the last step.
                var a2 = (int[])last.Clone();
                a2[8] = 4 + (a2[8] % 5);
                var document = ToCommand(a2, history.Length);
                if (document is ReverseStockDocument)
                {
                    return;
                }

                var before = Snapshot(kernel);
                var posted = kernel.Execute(TestContexts.Default, CommandPlan.Of(document));
                if (!posted.Committed)
                {
                    return;
                }

                var no = Assert.Single(posted.Numbers).Value;
                var date = document switch
                {
                    PostStockTransfer t => t.PostingDate,
                    MoveStockBins m => m.PostingDate,
                    PostStockCount c => c.PostingDate,
                    _ => throw new InvalidOperationException(),
                };
                var reversal = kernel.Execute(TestContexts.Default, CommandPlan.Of(Reverse(no, date)));
                Assert.True(reversal.Committed, $"Reversing {no} right after it posted must commit: {Json(reversal.Errors)}");
                Assert.Equal(before, Snapshot(kernel));
                InventoryPropertyTests.AllInvariants(kernel);
            },
            iter: 150,
            threads: 1,
            print: sample => Json(new { history = Commands(sample.Item1), last = ToCommand(sample.Item2, sample.Item1.Length) }));
    }

    /// <summary>Buckets, positions, serial places and every account balance: what "reverse is undo" compares.</summary>
    private static string Snapshot(InMemoryKernel kernel) => Json(new
    {
        stock = Items.SelectMany(i => Locations.Select(l => StockText(kernel, i, l))).ToArray(),
        serials = SerialPool.Select(sn => Serial(kernel, S, sn) is { InStock: true } s ? $"{sn}@{s.LocationCode}/{s.Bin}" : $"{sn}@-").ToArray(),
        balances = LedgerAssert.TrialBalance(kernel).Where(b => b.Value != 0).OrderBy(b => b.Key, StringComparer.Ordinal).Select(b => FormattableString.Invariant($"{b.Key}={b.Value:0.00}")).ToArray(),
    });

    private static string StockText(InMemoryKernel kernel, string item, string location)
    {
        var state = Stock(kernel, item, location);
        var buckets = (state?.Buckets ?? [])
            .Where(b => b.Quantity != 0)
            .Select(b => FormattableString.Invariant($"{b.Bin}/{b.Lot}={b.Quantity:0.######}"))
            .Order(StringComparer.Ordinal);
        return FormattableString.Invariant($"{item}/{location}: {state?.Quantity ?? 0m:0.######} {state?.Value ?? 0m:0.00} [{string.Join(", ", buckets)}]");
    }

    /// <summary>No stock-movement row, item-moved row or directory entry is ever rewritten.</summary>
    private static void RowsAreWrittenOnce(InMemoryKernel kernel, Dictionary<StreamId, string> seen)
    {
        var rows = Items.SelectMany(i => Locations.SelectMany(l => Enumerable.Range(1, (int)kernel.Load(InventoryStreams.Stock(Company, i, l)).Version)
                .Select(v => InventoryStreams.Movement(Company, i, l, v))))
            .Concat(Items.Select(i => InventoryStreams.ItemMoved(Company, i)));
        foreach (var row in rows)
        {
            var state = kernel.Load(row).State;
            if (state is null)
            {
                continue;
            }

            var text = Json(state);
            if (seen.TryGetValue(row, out var before))
            {
                Assert.True(before == text, $"Row {row} was rewritten.");
            }
            else
            {
                seen[row] = text;
            }
        }

        var directory = kernel.State<StockDirectoryRow>(InventoryStreams.Directory(Company));
        var entries = directory?.Entries.Select(e => e.ItemNo + "/" + e.LocationCode).ToArray() ?? [];
        Assert.Equal(entries.Length, entries.Distinct(StringComparer.Ordinal).Count());
        var key = InventoryStreams.Directory(Company);
        if (seen.TryGetValue(key, out var earlier))
        {
            Assert.All(earlier.Split('|', StringSplitOptions.RemoveEmptyEntries), e => Assert.Contains(e, entries));
        }

        seen[key] = string.Join('|', entries);
    }
}
