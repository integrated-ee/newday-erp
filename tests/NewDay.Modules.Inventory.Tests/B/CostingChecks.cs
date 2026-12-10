using System.Globalization;
using NewDay.Kernel;
using NewDay.Kernel.Testing;

namespace NewDay.Modules.Inventory.Tests.B;

/// <summary>One item and location as the costing invariants see it.</summary>
/// <param name="Item">The item.</param>
/// <param name="Location">The location.</param>
/// <param name="Average">True for an average item, false for FIFO.</param>
/// <param name="Version">The stock stream's version.</param>
/// <param name="Quantity">The stock stream's quantity.</param>
/// <param name="ProvisionalValue">The stock stream's provisional value.</param>
/// <param name="Cost">The cost stream's state, or null before anything was costed.</param>
/// <param name="JournalBalance">The sum of the journal lines with this stock reference.</param>
/// <param name="Pending">True while the movement row at the cost position + 1 exists.</param>
public sealed record StreamCosting(string Item, string Location, bool Average, long Version, decimal Quantity, decimal ProvisionalValue, CostState? Cost, decimal JournalBalance, bool Pending)
{
    public long Position => Cost?.Position ?? 0;

    public decimal AdjustmentTotal => Cost?.AdjustmentTotal ?? 0m;

    /// <summary>The open layers' value left (FIFO) or the pool's value (average).</summary>
    public decimal CostValue => Average ? Cost?.PoolValue ?? 0m : (Cost?.Layers ?? []).Sum(l => l.ValueLeft);

    /// <summary>The open layers' quantity left (FIFO) or the pool's quantity (average).</summary>
    public decimal CostQuantity => Average ? Cost?.PoolQuantity ?? 0m : (Cost?.Layers ?? []).Sum(l => l.QuantityLeft);
}

/// <summary>
/// The costing invariants of docs/specs/costing.md ("Invariants (property-tested)") as checks that throw on a violation,
/// over a <see cref="StreamCosting"/> snapshot, so the sabotage tests can prove each one fails on a broken variant. Linked
/// into the orders tests.
/// </summary>
public static class CostingChecks
{
    /// <summary>The categories postings lock: <c>stock/…</c>, <c>stock-serial/…</c>, <c>stock-lot/…</c>, <c>stock-document/…</c>.</summary>
    public static readonly string[] PostingLockCategories =
        [InventoryStreams.StockCategory, InventoryStreams.SerialCategory, InventoryStreams.LotCategory, InventoryStreams.DocumentCategory];

    /// <summary>Every item and location of the company's directory, as the invariants see it.</summary>
    public static StreamCosting[] Snapshot(InMemoryKernel kernel, CompanyId company)
    {
        var directory = kernel.State<StockDirectoryRow>(InventoryStreams.Directory(company));
        return [.. (directory?.Entries ?? []).Select(e =>
        {
            var stock = kernel.State<StockState>(InventoryStreams.Stock(company, e.ItemNo, e.LocationCode));
            var cost = kernel.State<CostState>(InventoryStreams.Cost(company, e.ItemNo, e.LocationCode));
            var item = kernel.State<ItemState>(InventoryStreams.Item(company, e.ItemNo));
            var reference = new StockRef(e.ItemNo, e.LocationCode);
            var balance = kernel.Journal.SelectMany(p => p.Entry.Lines).Where(l => l.Ledger is null && l.Stock == reference).Sum(l => l.Amount.Amount);
            var pending = kernel.State<StockMovementRow>(InventoryStreams.Movement(company, e.ItemNo, e.LocationCode, (cost?.Position ?? 0) + 1)) is not null;
            return new StreamCosting(
                e.ItemNo,
                e.LocationCode,
                item?.CostingMethod == CostingMethod.Average,
                kernel.Load(InventoryStreams.Stock(company, e.ItemNo, e.LocationCode)).Version,
                stock?.Quantity ?? 0m,
                stock?.Value ?? 0m,
                cost,
                balance,
                pending);
        })];
    }

    /// <summary>
    /// Inventory account = value on hand = open layers (the design doc's first test): for every item and location that is
    /// not pending, the journal's lines with its stock reference sum to the provisional value + the adjustment total, which
    /// equals the open layers' value left (or the pool's value), and the quantities match. Also in total.
    /// </summary>
    public static void InventoryEqualsValueOnHandEqualsLayers(IReadOnlyList<StreamCosting> streams)
    {
        foreach (var s in streams.Where(s => !s.Pending))
        {
            var onHand = s.ProvisionalValue + s.AdjustmentTotal;
            if (s.JournalBalance != onHand || onHand != s.CostValue || s.Quantity != s.CostQuantity)
            {
                throw new ScenarioFailedException(Invariant(
                    $"{s.Item}/{s.Location} (position {s.Position} of {s.Version}): inventory account {s.JournalBalance}, provisional {s.ProvisionalValue} + adjustments {s.AdjustmentTotal} = {onHand}, layers {s.CostValue}; quantity {s.Quantity}, layers {s.CostQuantity}."));
            }
        }

        if (streams.All(s => !s.Pending))
        {
            var journal = streams.Sum(s => s.JournalBalance);
            var layers = streams.Sum(s => s.CostValue);
            if (journal != layers)
            {
                throw new ScenarioFailedException(Invariant($"In total the inventory account is {journal} and the layers {layers}."));
            }
        }
    }

    /// <summary>Value is never stranded: layer and pool values are ≥ 0, and 0 at quantity 0; open layers have quantity left.</summary>
    public static void ValueNeverStranded(IReadOnlyList<StreamCosting> streams)
    {
        foreach (var s in streams.Where(s => s.Cost is not null))
        {
            var cost = s.Cost!;
            if (cost.PoolValue < 0 || cost.PoolQuantity < 0 || (cost.PoolQuantity == 0 && cost.PoolValue != 0))
            {
                throw new ScenarioFailedException(Invariant($"{s.Item}/{s.Location}: pool {cost.PoolQuantity} / {cost.PoolValue}."));
            }

            foreach (var layer in cost.Layers)
            {
                if (layer.QuantityLeft <= 0 || layer.ValueLeft < 0 || layer.QuantityLeft > layer.QuantityIn)
                {
                    throw new ScenarioFailedException(Invariant($"{s.Item}/{s.Location}: layer {layer.Version}/{layer.Line} has {layer.QuantityLeft} / {layer.ValueLeft} left of {layer.QuantityIn}."));
                }
            }
        }
    }

    /// <summary>Cost pending clears: once the worker has caught up and the periods are open, nothing is pending.</summary>
    public static void NothingPending(IReadOnlyList<StreamCosting> streams)
    {
        var pending = streams.Where(s => s.Pending || s.Position != s.Version).Select(s => Invariant($"{s.Item}/{s.Location} at {s.Position} of {s.Version}")).ToArray();
        if (pending.Length > 0)
        {
            throw new ScenarioFailedException("Cost is still pending for " + string.Join(", ", pending));
        }
    }

    /// <summary>
    /// COST71: a <c>cost.adjust</c> commit reads no key a posting locks (nor a <paramref name="forbidden"/> one), writes
    /// events only into a cost stream, entries only under CA numbers and numbers only from CA.
    /// </summary>
    public static void CostAdjustStaysOffPostingLocks(AuditRecord record, IReadOnlyList<RecordedEvent> events, IReadOnlyList<JournalEntry> entries, IReadOnlyList<string> forbidden)
    {
        var read = record.Reads.Where(r => forbidden.Contains(r.Stream.Category)).Select(r => r.Stream.ToString()).ToArray();
        if (read.Length > 0)
        {
            throw new ScenarioFailedException($"cost.adjust {record.CommandId} read {string.Join(", ", read)}.");
        }

        var written = events.Where(e => e.Stream.Category != InventoryStreams.CostCategory).Select(e => e.Stream.ToString()).ToArray();
        if (written.Length > 0)
        {
            throw new ScenarioFailedException($"cost.adjust {record.CommandId} wrote {string.Join(", ", written)}; only its cost stream may be written.");
        }

        if (events.Select(e => e.Stream).Distinct().Count() > 1)
        {
            throw new ScenarioFailedException($"cost.adjust {record.CommandId} wrote more than one cost stream.");
        }

        var documents = entries.Where(e => e.DocumentNo is not { } no || !no.StartsWith("CA-", StringComparison.Ordinal)).Select(e => e.DocumentNo ?? "(none)").ToArray();
        if (documents.Length > 0 || entries.Count > 1)
        {
            throw new ScenarioFailedException($"cost.adjust {record.CommandId} posted {entries.Count} entries ({string.Join(", ", documents)}); at most one, under a CA number.");
        }

        var numbers = record.Numbers.Where(n => n.Series != "CA").Select(n => n.Series).ToArray();
        if (numbers.Length > 0 || record.Numbers.Count != entries.Count)
        {
            throw new ScenarioFailedException($"cost.adjust {record.CommandId} drew {record.Numbers.Count} numbers ({string.Join(", ", numbers)}) for {entries.Count} entries.");
        }
    }

    /// <summary>COST71: <c>period.close</c> reads no key a posting locks.</summary>
    public static void CloseReadsNoPostingLock(AuditRecord record, IReadOnlyList<string> forbidden) =>
        CloseReadsNoPostingLock(record.Reads.Select(r => r.Stream), forbidden);

    /// <summary>COST71 on a read set (a refused close has no audit record, only its result's reads).</summary>
    public static void CloseReadsNoPostingLock(IEnumerable<StreamId> reads, IReadOnlyList<string>? forbidden = null)
    {
        var categories = forbidden ?? PostingLockCategories;
        var read = reads.Where(s => categories.Contains(s.Category)).Select(s => s.ToString()).ToArray();
        if (read.Length > 0)
        {
            throw new ScenarioFailedException("period.close read " + string.Join(", ", read));
        }
    }

    private static string Invariant(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);
}
