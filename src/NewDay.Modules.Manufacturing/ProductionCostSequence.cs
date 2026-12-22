using NewDay.Kernel;
using NewDay.Modules.Inventory;

namespace NewDay.Modules.Manufacturing;

/// <summary>A stock line of an order's posting, as a cost notice names it.</summary>
/// <param name="Stream">The item and location: <c>stock:{item}:{location}</c>.</param>
/// <param name="Version">The item's movement there.</param>
/// <param name="Line">The movement's line.</param>
/// <param name="Output">True for what an output put into stock; false for what the order took out of it.</param>
internal readonly record struct PostedStockLine(string Stream, long Version, int Line, bool Output)
{
    /// <summary>The key of a stock line the order posted.</summary>
    /// <param name="stock">The stock line.</param>
    /// <param name="output">Whether an output put it into stock.</param>
    public static PostedStockLine Of(StockLineRef stock, bool output) =>
        new(InventoryM2Streams.StockTarget(stock.ItemNo, stock.LocationCode), stock.Version, stock.Line, output);

    /// <summary>
    /// What one line of a notice names. A stock stream names itself in the notice's source; a cycle settlement names the
    /// item and location in the line's note, and it alone can name an output. Null for a line that names no posting: a fixed
    /// overhead settlement's reduction, and what a cycle settlement sent to the cost difference account.
    /// </summary>
    /// <param name="notice">The notice.</param>
    /// <param name="line">One of its lines.</param>
    public static PostedStockLine? NamedBy(CostNoticeState notice, CostNoticeLine line)
    {
        if (notice.Source.StartsWith(FixedOverhead.SourcePrefix, StringComparison.Ordinal))
        {
            return null;
        }

        if (!notice.Source.StartsWith(InventoryM3bStreams.SourcePrefix, StringComparison.Ordinal))
        {
            return new PostedStockLine(notice.Source, line.Version, line.Line, Output: false);
        }

        var (kind, item, location) = InventoryM3bStreams.ParseNote(line.Note);
        return kind == InventoryM3bStreams.DifferenceNote
            ? null
            : new PostedStockLine(InventoryM2Streams.StockTarget(item, location), line.Version, line.Line, kind == InventoryM3bStreams.OutputNote);
    }

    /// <summary>True when this names <paramref name="stock"/>.</summary>
    /// <param name="stock">A stock line of the order, or null.</param>
    public bool Is(StockLineRef? stock) =>
        stock is not null && stock.Version == Version && stock.Line == Line && InventoryM2Streams.StockTarget(stock.ItemNo, stock.LocationCode) == Stream;
}

/// <summary>
/// The sequence in which an order's cost takes the order's own postings and the notices sent to it
/// (docs/specs/manufacturing.md, "Batches, dates and the guards", erratum E14). One rule for all who need it: the costing
/// worker and the production-order page ask it for the next batch (<see cref="ProductionCostingWorker.NextBatch"/>), and
/// <c>production.adjust-cost</c> before it takes rows, so what the first two offer the command accepts. Pure: the order's cost
/// and the committed rows and notices in, the next batch out.
/// </summary>
/// <param name="company">The company.</param>
/// <param name="order">The production order.</param>
/// <param name="state">The order's cost, or null before its first batch.</param>
/// <param name="reads">Reads.</param>
internal sealed class ProductionCostSequence(CompanyId company, string order, ProductionCostState? state, IReadContext reads)
{
    /// <summary>The most rows one batch takes.</summary>
    public const int MaxRows = 1000;

    /// <summary>How many rows are read ahead at a time in the search for a notice's posting.</summary>
    private const int ReadAhead = 100;

    private HashSet<PostedStockLine>? _costed;

    /// <summary>The stock lines of the postings costed so far: what a notice can be applied to.</summary>
    private HashSet<PostedStockLine> Costed => _costed ??=
    [
        .. (state?.Lines ?? []).Where(l => l.Stock is not null && l.Kind != ProductionPostingKind.Output).Select(l => PostedStockLine.Of(l.Stock!, output: false)),
        .. (state?.Outputs ?? []).Where(o => o.Stock is not null).Select(o => PostedStockLine.Of(o.Stock!, output: true)),
    ];

    /// <summary>
    /// The next batch of the order's own rows, from <paramref name="first"/> on: rows of one date, at most
    /// <see cref="MaxRows"/>. No rows, and the date of the earliest notice, when the order's notices go first: they do while
    /// any of them, not only the next, is dated before the rows. Notices are numbered in the order they were sent, not by date
    /// (review M1). Rows go before notices of the same date.
    /// <para>
    /// The exception (#879): notices are also applied in the order they were sent, so while the next one names a posting that
    /// is not costed yet, none can be applied, whatever its date. The rows then go first, up to and including that posting,
    /// and no further.
    /// </para>
    /// </summary>
    /// <param name="first">The first row not costed yet.</param>
    /// <param name="last">The last row the batch may take, or null.</param>
    public (IReadOnlyList<ProductionMovementRow> Rows, DateOnly? NoticesFrom) Rows(ProductionMovementRow first, long? last = null)
    {
        var target = InventoryM2Streams.ProductionTarget(order);
        var inbox = reads.Get<CostInboxState>(InventoryM2Streams.CostInbox(company, target));
        HashSet<PostedStockLine>? awaited = null;
        if (inbox is { PendingMinDate: { } pending } && inbox.Applied < inbox.Counter && pending < first.PostingDate)
        {
            awaited = reads.Get<CostNoticeState>(InventoryM2Streams.CostNotice(company, target, inbox.Applied + 1)) is { } next ? NotCosted(next) : [];
            if (awaited.Count == 0)
            {
                return ([], pending);
            }
        }

        var rows = new List<ProductionMovementRow>();
        for (var version = first.Version; rows.Count < MaxRows && (last is not { } max || version <= max); version++)
        {
            var row = version == first.Version ? first : reads.Get<ProductionMovementRow>(ProductionStreams.Movement(company, order, version));
            if (row is null || row.PostingDate != first.PostingDate)
            {
                break;
            }

            rows.Add(row);
            awaited?.ExceptWith(StockLines(row));
            if (awaited is { Count: 0 })
            {
                break;
            }
        }

        return (rows, null);
    }

    /// <summary>
    /// The next batch of notices: the run of one date from the inbox's next, ended before a later notice that names a posting
    /// not costed yet, since a run is applied whole or not at all. The first is always in it: the caller asks after
    /// <see cref="Rows"/> gave none, or when no row is left.
    /// </summary>
    public IReadOnlyList<CostNoticeState> Notices()
    {
        var (_, run) = CostNotices.Unapplied(company, InventoryM2Streams.ProductionTarget(order), reads);
        return run.Count < 2 ? run : [run[0], .. run.Skip(1).TakeWhile(n => NotCosted(n).Count == 0)];
    }

    /// <summary>
    /// The first posting that <paramref name="notice"/> names and the order has not costed yet, however far behind the cost
    /// is; null when every line it names is costed, or is no line of the order.
    /// </summary>
    /// <param name="notice">The notice.</param>
    public ProductionMovementRow? WaitsFor(CostNoticeState notice)
    {
        var lines = NotCosted(notice);
        if (lines.Count == 0)
        {
            return null;
        }

        var from = (state?.Position ?? 0) + 1;
        for (var version = from; ; version++)
        {
            if ((version - from) % ReadAhead == 0)
            {
                reads.Prefetch([.. Enumerable.Range(0, ReadAhead).Select(i => ProductionStreams.Movement(company, order, version + i))]);
            }

            if (reads.Get<ProductionMovementRow>(ProductionStreams.Movement(company, order, version)) is not { } row)
            {
                return null;
            }

            if (StockLines(row).Any(lines.Contains))
            {
                return row;
            }
        }
    }

    /// <summary>The lines a notice names that no costed posting has.</summary>
    private HashSet<PostedStockLine> NotCosted(CostNoticeState notice)
    {
        var lines = notice.Lines.Select(l => PostedStockLine.NamedBy(notice, l)).OfType<PostedStockLine>().ToHashSet();
        if (lines.Count > 0)
        {
            lines.ExceptWith(Costed);
        }

        return lines;
    }

    /// <summary>The stock lines a row leaves on the order once it is costed. An output's reversal takes stock out, as a consumption does.</summary>
    private static IEnumerable<PostedStockLine> StockLines(ProductionMovementRow row)
    {
        var reversedOutput = row is { Kind: ProductionMovementKind.Reversal, ReversedKind: ProductionPostingKind.Output };
        for (var i = 0; i < Math.Min(row.Lines.Count, row.StockLines.Count); i++)
        {
            if (row.StockLines[i] is { } stock)
            {
                yield return PostedStockLine.Of(stock, output: row.Lines[i].OutputLineNo is not null && !reversedOutput);
            }
        }
    }
}
