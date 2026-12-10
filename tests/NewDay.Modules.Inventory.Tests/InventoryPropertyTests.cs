using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Inventory.Tests.InventoryTestData;

namespace NewDay.Modules.Inventory.Tests;

/// <summary>
/// docs/specs/inventory.md "Invariants (property-tested)", part A1: random sequences of receipts (with and without lots
/// and serials, opening receipts included), issues and reversals of random earlier documents, on W, P and S at MAIN and
/// SHOP, with dates that move forward and refused commands included.
/// </summary>
public sealed class InventoryPropertyTests
{
    private static readonly string[] Items = [W, P, S];
    private static readonly string[] Locations = [Main, Shop];
    private static readonly string[] SerialPool = ["SN-1", "SN-2", "SN-3", "SN-4"];
    private static readonly decimal[] Costs = [0m, 0.125m, 3.333333m, 12.50m, 100.00m, 1.01m];
    private static readonly string?[] Offsets = [null, OpeningBalances, OtherExpense];

    /// <summary>One step: eight small numbers that pick the command, item, location, bin, lot, quantity, cost and so on.</summary>
    private static readonly Gen<int[]> Step = Gen.Int[0, 9999].Array[8];

    /// <summary>Sequences of 1 to 30 steps; step i is dated 2 Nov + i / 4 days.</summary>
    private static readonly Gen<int[][]> Steps = Step.Array[1, 30];

    /// <summary>Turns step <paramref name="i"/> into a command.</summary>
    internal static Command ToCommand(int[] s, int i)
    {
        var date = Nov(2 + (i / 4));
        var item = Items[s[0] % 3];
        var location = Locations[s[1] % 2];
        string? bin = location == Main ? (s[2] % 2 == 0 ? A01 : A02) : null;
        string? lot = item == P ? (s[3] % 2 == 0 ? "L-1" : "L-2") : null;
        var quantity = item == S ? 1 + (s[4] % 2) : (s[4] % 7 == 0 ? 0.5m : 1 + (s[4] % 5));
        IReadOnlyList<string>? serials = item == S ? [.. Enumerable.Range(0, (int)quantity).Select(k => SerialPool[(s[5] + k) % SerialPool.Length])] : null;
        var cost = Costs[s[6] % Costs.Length];
        var offset = Offsets[s[7] % Offsets.Length];
        return (s[7] / 10 % 10) switch
        {
            <= 4 => Receipt(date, location, RLine(item, quantity, cost, bin, lot, serials: serials, offset: offset)),
            <= 7 => Issue(date, location, ILine(item, quantity, bin, lot, serials, offset)),
            8 => Reverse("ST-" + (1 + (s[6] % 10)), date),
            _ => OpeningReceipt(date, location, RLine(item, quantity, cost, bin, lot, serials: serials)),
        };
    }

    private static Command[] Commands(int[][] steps) => [.. steps.Select(ToCommand)];

    private static InMemoryKernel Fresh()
    {
        var kernel = new InMemoryKernel(ModuleCatalog.Build(TestModules()));
        foreach (var command in Givens())
        {
            Run(kernel, command);
        }

        return kernel;
    }

    [Fact]
    public void The_kernel_harness_holds_simulate_equals_execute_refusals_change_nothing_entries_balance_and_replay_rebuilds_state()
    {
        KernelProperties.CheckSequences(
            Fresh,
            Steps.Select(steps => Commands(steps).Select(c => new[] { c }).ToArray()),
            invariant: AllInvariants,
            iterations: 60);
    }

    [Fact]
    public void Every_invariant_holds_after_every_commit_and_every_retry_is_a_duplicate()
    {
        Steps.Sample(
            steps =>
            {
                var kernel = Fresh();
                var rows = new Dictionary<StreamId, string>();
                var committed = new List<Command>();
                foreach (var command in Commands(steps))
                {
                    var result = kernel.Execute(TestContexts.Default, CommandPlan.Of(command));
                    if (result.Committed)
                    {
                        committed.Add(command);
                    }

                    AllInvariants(kernel);
                    RowsAreWrittenOnce(kernel, rows);
                }

                var log = kernel.Log.Count;
                var journal = kernel.Journal.Count;
                foreach (var command in committed)
                {
                    var retry = kernel.Execute(TestContexts.Default, CommandPlan.Of(command));
                    Assert.True(retry.Duplicate, $"A retry of committed {ContractNameAttribute.Of(command.GetType())} must be a duplicate.");
                }

                Assert.Equal((log, journal), (kernel.Log.Count, kernel.Journal.Count));
            },
            iter: 80,
            threads: 1,
            print: steps => Json(Commands(steps)));
    }

    [Fact]
    public void Reverse_is_undo_for_a_document_nothing_else_touched()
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

                var document = ToCommand(last, history.Length);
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
                var date = document is PostStockReceipt r ? r.PostingDate : ((PostStockIssue)document).PostingDate;
                var reversal = kernel.Execute(TestContexts.Default, CommandPlan.Of(Reverse(no, date)));
                Assert.True(reversal.Committed, $"Reversing {no} right after it posted must commit: {Json(reversal.Errors)}");
                Assert.Equal(before, Snapshot(kernel));
                AllInvariants(kernel);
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

    /// <summary>The A1 invariants on a kernel's committed state.</summary>
    internal static void AllInvariants(InMemoryKernel kernel)
    {
        decimal totalValue = 0;
        foreach (var item in Items)
        {
            foreach (var location in Locations)
            {
                var stream = InventoryStreams.Stock(Company, item, location);
                var state = kernel.State<StockState>(stream);
                var version = kernel.Load(stream).Version;
                var quantity = state?.Quantity ?? 0m;
                var value = state?.Value ?? 0m;
                totalValue += value;

                // No negative stock; value is never stranded.
                Assert.All(state?.Buckets ?? [], b => Assert.True(b.Quantity >= 0, $"{item}/{location} bucket {b.Bin}/{b.Lot} is {b.Quantity}."));
                Assert.Equal(quantity, (state?.Buckets ?? []).Sum(b => b.Quantity));
                Assert.True(value >= 0, $"{item}/{location} value is {value}.");
                Assert.True(quantity != 0 || value == 0, $"{item}/{location} holds {value} at quantity 0.");

                // Inventory account = value on hand, per stock reference.
                Assert.Equal(value, StockBalance(kernel, item, location));

                // On hand = the stock ledger; dates move forward per stream.
                var rows = Enumerable.Range(1, (int)version).Select(v => Movement(kernel, item, location, v)).ToArray();
                Assert.All(rows, r => Assert.NotNull(r));
                Assert.Equal(value, rows.Sum(r => r!.Lines.Sum(l => l.Value)));
                foreach (var bucket in state?.Buckets ?? [])
                {
                    Assert.Equal(bucket.Quantity, rows.Sum(r => r!.Lines.Where(l => l.Bin == bucket.Bin && l.Lot == bucket.Lot).Sum(l => l.Quantity)));
                }

                for (var v = 1; v < rows.Length; v++)
                {
                    Assert.True(rows[v]!.PostingDate >= rows[v - 1]!.PostingDate, $"{item}/{location} version {v + 1} is dated before version {v}.");
                }

                // A serial item's bucket holds exactly its serials in stock there.
                if (item == S)
                {
                    foreach (var bucket in state?.Buckets ?? [])
                    {
                        var here = SerialPool.Count(sn => Serial(kernel, S, sn) is { InStock: true } x && x.LocationCode == location && x.Bin == bucket.Bin);
                        Assert.Equal(bucket.Quantity, here);
                    }
                }
            }
        }

        // In total, the stock-referenced lines of the inventory account sum to the value over every item and location.
        var referenced = kernel.Journal.SelectMany(e => e.Entry.Lines).Where(l => l.Ledger is null && l.Account == InventoryAccount && l.Stock is not null).Sum(l => l.Amount.Amount);
        Assert.Equal(totalValue, referenced);

        // Every stock-referenced line is on an inventory account and carries no dimensions.
        Assert.All(kernel.Journal.SelectMany(e => e.Entry.Lines).Where(l => l.Stock is not null), l =>
        {
            Assert.Equal(InventoryAccount, l.Account);
            Assert.Equal(Dimensions.None, l.Dimensions);
        });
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
