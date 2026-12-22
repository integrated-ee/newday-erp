using System.Globalization;
using NewDay.Kernel;
using NewDay.Modules.Finance;
using NewDay.Modules.Inventory;

namespace NewDay.Modules.Manufacturing;

/// <summary>
/// <c>production.adjust-cost</c> (docs/specs/manufacturing.md, "Attribution: what each output unit costs"): applies a batch
/// of an order's production movement rows of one date, or a run of the notices in its inbox of one date, to the production
/// cost stream, recomputes every output line's attributed value and posts the difference from what was recognised. Reads
/// only movement rows, notices, its own stream and setups (MF165); never the order or its postings.
/// </summary>
internal static class ProductionCosting
{
    /// <summary>The text of a reversal difference's line on the cost difference account, after the entry's number.</summary>
    internal const string ReversalDifferenceText = "reversal difference";

    public static Decision Adjust(AdjustProductionCost c, IReadContext reads)
    {
        var company = reads.Context.Company;
        var stream = ProductionStreams.Cost(company, c.OrderNo);
        var stored = reads.Get<ProductionCostState>(stream);
        var legacy = stored is null ? reads.Get<ProductionCostState>(ProductionStreams.LegacyCost(company, c.OrderNo)) : null;
        var state = stored ?? legacy ?? new ProductionCostState(c.OrderNo, 0, 0, Elements.Zero, [], [], 0m, 0m, 1m, false);
        var target = InventoryM2Streams.ProductionTarget(c.OrderNo);
        var sequence = new ProductionCostSequence(company, c.OrderNo, state, reads);
        var work = new Work(state);
        DateOnly date;
        long from, to;
        long? fromNotice = null, toNotice = null;
        string? incoming = null;
        if (c.Sources is { } run)
        {
            if (run.FromNotice != state.NoticesApplied + 1)
            {
                return Decision.Refuse(Stale(c.OrderNo, "sources.fromNotice", state.NoticesApplied));
            }

            var notices = new List<CostNoticeState>();
            for (var n = run.FromNotice; n <= run.ToNotice; n++)
            {
                var notice = reads.Get<CostNoticeState>(InventoryM2Streams.CostNotice(company, target, n));
                if (notice is null || (notices.Count > 0 && notice.Date != notices[0].Date))
                {
                    break;
                }

                notices.Add(notice);
            }

            if (notices.Count == 0)
            {
                return Decision.Refuse(UpToDate(c.OrderNo));
            }

            date = notices[0].Date;
            foreach (var notice in notices)
            {
                // A run is applied whole or not at all, so one notice that waits for its posting refuses it (#814).
                if (sequence.WaitsFor(notice) is { } posting)
                {
                    return Decision.Refuse(NotCosted(c.OrderNo, posting.DocumentNo, notice.N));
                }

                work.Notice(notice);
            }

            // What reached the order (explain, MF125, E42): the chains of the notice lines that changed a cost go on to
            // the outputs' notices as independent chains (CostNotes.ChainSeparator), each one hop longer.
            incoming = CostNotes.Join(notices.SelectMany(n => n.Lines)
                .Where(l => l.Delta.Total != 0m)
                .Select(l => l.Note)
                .OfType<string>()
                .SelectMany(CostNotes.Chains));

            from = state.Position + 1;
            to = state.Position;
            fromNotice = notices[0].N;
            toNotice = notices[^1].N;
        }
        else
        {
            from = state.Position + 1;
            if (c.FromVersion is { } given && given != from)
            {
                return Decision.Refuse(Stale(c.OrderNo, "fromVersion", state.Position));
            }

            var first = reads.Get<ProductionMovementRow>(ProductionStreams.Movement(company, c.OrderNo, from));
            if (first is null)
            {
                return Decision.Refuse(UpToDate(c.OrderNo, sequence.Notices()));
            }

            date = first.PostingDate;
            var (rows, noticesFrom) = sequence.Rows(first, c.ToVersion);
            if (noticesFrom is { } pending)
            {
                return Decision.Refuse(new TypedError(
                    ProductionErrors.SourcePending,
                    $"A cost notice of {c.OrderNo} dated {ManufacturingRules.Day(pending)} must be applied first.",
                    "orderNo",
                    "notices-first",
                    new SuggestedCommand(ManufacturingRules.Name<AdjustProductionCost>(), "Apply the order's notices first."),
                    ErrorArgs.Of(("order", c.OrderNo), ("date", ManufacturingRules.Day(pending)))));
            }

            to = from - 1;
            foreach (var row in rows)
            {
                work.Row(row);
                to = row.Version;
            }
        }

        var detail = work.Detail;
        var currency = ManufacturingRules.AccountingCurrency(reads);
        work.Attribute(currency.Decimals);
        var reference = new CostObjectRef(CostObjectKinds.ProductionOrder, c.OrderNo);
        var postings = new List<(DateOnly Date, JournalLine Line)>();
        var notify = new Dictionary<string, (StockLineRef Stock, DateOnly Date, List<CostNoticeLine> Lines)>(StringComparer.Ordinal);
        var changes = new List<ProductionOutputChange>();
        var wip = detail?.Setup?.WipAccount;
        var sharedAfter = work.SharedTotal();
        foreach (var (output, change) in work.Changes())
        {
            var lineDate = Later(date, output.Date);
            changes.Add(new ProductionOutputChange(output.Cost.Version, output.Cost.Line, output.Cost.Attributed, Elements.Sum([change]).Total, lineDate));
            if (output.Cost.StandardCredit is not null || wip is null)
            {
                continue;
            }

            var amount = change.Total;
            if (amount == 0m)
            {
                continue;
            }

            var stock = output.Cost.Stock;
            var setup = detail!.ProductGroup is { } group ? InventoryStreamsRead.Setup(company, OutputGroup(company, output.Cost.ItemNo, reads) ?? group, reads) : null;
            if (setup is null || stock is null)
            {
                continue;
            }

            postings.Add((lineDate, new JournalLine(setup.InventoryAccount, new Money(amount, currency), Dimensions.None, Description: $"{output.Cost.ItemNo}", Stock: new StockRef(stock.ItemNo, stock.LocationCode))));
            // The outputs' WIP credits of one date are one line (MF123: +355.00 and −355.00 on the order).
            var credit = postings.FindIndex(p => p.Date == lineDate && p.Line.Account == wip && p.Line.Description == "WIP" && p.Line.CostObject == reference);
            if (credit < 0)
            {
                postings.Add((lineDate, new JournalLine(wip, new Money(-amount, currency), detail.Dimensions, Description: "WIP", CostObject: reference)));
            }
            else
            {
                var merged = postings[credit].Line;
                postings.RemoveAt(credit);
                if (merged.Amount.Amount - amount != 0m)
                {
                    postings.Add((lineDate, merged with { Amount = new Money(merged.Amount.Amount - amount, currency) }));
                }
            }

            Work.Recognise(output);
            var key = InventoryM2Streams.StockTarget(stock.ItemNo, stock.LocationCode) + "|" + ManufacturingRules.Day(lineDate);
            if (!notify.TryGetValue(key, out var bucket))
            {
                bucket = (stock, lineDate, []);
                notify[key] = bucket;
            }

            var unit = output.Cost.Serial ?? output.Cost.Lot;
            bucket.Lines.Add(new CostNoticeLine(stock.Version, stock.Line, change)
            {
                Note = CostNotes.Chain(incoming, string.Create(
                    CultureInfo.InvariantCulture,
                    $"{c.OrderNo} output {output.Cost.ItemNo}{(unit is null ? "" : " " + unit)}: shared {state.SharedPool.Total:0.00} → {sharedAfter:0.00}, attributed {output.Cost.Attributed.Total - amount:0.00} → {output.Cost.Attributed.Total:0.00}")),
            });
        }

        // Abnormal loss (IAS 2.16): consumption and hours above the allowance; closed with no good output, everything
        // left in WIP (MF105). A function of totals: each batch posts the change.
        var abnormal = 0m;
        if (wip is not null && detail?.Setup is { } lossSetup)
        {
            // A standard order closed without good output settles its WIP to the variance accounts instead (MF105).
            var lossTarget = work.ClosedWithoutOutput && detail.Standard != true ? work.Charged - work.Recognised : work.Abnormal.Total;
            abnormal = lossTarget - state.AbnormalLoss;
            if (abnormal != 0m)
            {
                postings.Add((date, new JournalLine(lossSetup.AbnormalLossAccount, new Money(abnormal, currency), detail.Dimensions, Description: "abnormal loss", CostObject: reference)));
                postings.Add((date, new JournalLine(wip, new Money(-abnormal, currency), detail.Dimensions, Description: "WIP", CostObject: reference)));
            }
        }

        // The reversal difference (#910): what the units taken by the order's output reversals cost beyond the values those
        // outputs were posted at. In WIP while the order is open; on the cost difference account once it is closed with a
        // good output (with none it is part of the abnormal loss above). A function of totals too: a batch posts the change,
        // so the reopen's batch returns what was posted. Never dated before the close.
        var reversal = 0m;
        if (wip is not null && detail?.Setup is { } differenceSetup)
        {
            reversal = (work.ClosedOn is null || work.ClosedWithoutOutput ? 0m : work.ReversalDifference) - state.ReversalDifferencePosted;
            if (reversal != 0m)
            {
                var day = work.ClosedOn is { } closed ? Later(date, closed) : date;
                postings.Add((day, new JournalLine(differenceSetup.CostDifferenceAccount, new Money(reversal, currency), detail.Dimensions, Description: ReversalDifferenceText, CostObject: reference)));
                postings.Add((day, new JournalLine(wip, new Money(-reversal, currency), detail.Dimensions, Description: "WIP", CostObject: reference)));
            }
        }

        IReadOnlyList<ProductionReversalCost> reversals = reversal == 0m
            ? []
            : [.. work.Reversals().Select(r => new ProductionReversalCost(
                reads.Get<ProductionMovementRow>(ProductionStreams.Movement(company, c.OrderNo, r.Output.Version))?.DocumentNo ?? "",
                r.Output.ItemNo,
                r.Output.ReversedOn ?? date,
                r.Output.Attributed.Total,
                r.Cost))];

        // The entries post on their dates, or on the first later day a period accepts the command, as cost.adjust's do
        // (review minor): a cost date in a closed period does not block the order's costing.
        if (postings.Count > 0)
        {
            var calendar = reads.Get<PeriodCalendar>(Periods.Calendar(company));
            var name = ManufacturingRules.Name<AdjustProductionCost>();
            for (var i = 0; i < postings.Count; i++)
            {
                if (PeriodCalendar.EntryDate(calendar, postings[i].Date, name) is not { } entry)
                {
                    var day = ManufacturingRules.Day(postings[i].Date);
                    return Decision.Refuse(new TypedError(
                        PeriodErrorCodes.NotOpen,
                        $"No period on or after {day} accepts {name}.",
                        "orderNo",
                        "period-open",
                        new SuggestedCommand(ContractNameAttribute.Of(typeof(OpenPeriod))!, $"Open a period on or after {day}."),
                        ErrorArgs.Of(("date", day))));
                }

                postings[i] = (entry, postings[i].Line);
            }
        }

        var newState = work.State(to < from ? state.Position : to, toNotice ?? state.NoticesApplied, date) with
        {
            AbnormalLoss = state.AbnormalLoss + abnormal,
            ReversalDifferencePosted = state.ReversalDifferencePosted + reversal,
        };
        newState = newState with { Marks = Mark(state.Marks, FixedOverhead.Month(date), to >= from ? to : null, toNotice) };
        var dependants = notify.Values.Select(n => new StockStreamRef(n.Stock.ItemNo, n.Stock.LocationCode)).Distinct().ToArray();
        Decision Finish(string? no)
        {
            var applied = new ProductionCostApplied(c.OrderNo, from, to, fromNotice, toNotice, date, no, changes, abnormal, dependants)
            {
                ReversalDifference = reversal,
                ReversalDifferencePosted = newState.ReversalDifferencePosted,
                Reversals = reversals,
            };
            var decision = Decision.Emit(stream, ProductionCostRowChanged.Between(stored, newState)).AndEmit(ProductionStreamsM2.CostLog(company, c.OrderNo), applied);
            if (ProductionVariances.Relevant(newState))
            {
                // A standard order's fingerprint changed: it is pending until a settlement on the current fingerprint.
                decision = decision.AndSave(ProductionStreams.VariancePending(company, c.OrderNo), new ProductionVariancePendingRow(c.OrderNo, true));
            }
            else if (ProductionVariances.Relevant(state) && newState.Lines.Count == 0
                && reads.Get<ProductionVariancePendingRow>(ProductionStreams.VariancePending(company, c.OrderNo)) is { Pending: true })
            {
                // The close that made it pending was undone by a reopen before a settlement ran (#809). Without a cost line or a
                // standard output its variances are zero on every date, and so is all it ever settled: nothing is left to
                // settle, and settle-variances would refuse it for ever. An order with cost lines stays pending: it can only
                // end by a close, which settles it.
                decision = decision.AndSave(ProductionStreams.VariancePending(company, c.OrderNo), new ProductionVariancePendingRow(c.OrderNo, false));
            }

            if (fromNotice is not null)
            {
                var inbox = reads.Get<CostInboxState>(InventoryM2Streams.CostInbox(company, target))!;
                decision = decision.AndSave(InventoryM2Streams.CostInbox(company, target), CostNotices.Applied(company, inbox, toNotice!.Value, reads));
            }

            // One inbox per stock stream: its notices (one per date, oldest first) are numbered together.
            foreach (var stockTarget in notify.Values.GroupBy(n => InventoryM2Streams.StockTarget(n.Stock.ItemNo, n.Stock.LocationCode)))
            {
                var runs = stockTarget.OrderBy(n => n.Date).Select(n => (n.Date, (IReadOnlyList<CostNoticeLine>)n.Lines));
                decision = CostNotices.SendAll(company, stockTarget.Key, target, runs, decision, reads);
            }

            if (no is not null)
            {
                foreach (var group in postings.GroupBy(p => p.Date).OrderBy(g => g.Key))
                {
                    var lines = group.Select(p => p.Line with { Description = $"{no} {p.Line.Description}" }).ToArray();
                    decision = decision.AndPost(new JournalEntry(group.Key, lines, no));
                }
            }

            return decision;
        }

        return postings.Count == 0 ? Finish(null) : Decision.WithNumber(
                InventoryNumberSeries.For(reads, InventoryNumberSeries.CostAdjustmentKind, InventoryNumberSeries.CostAdjustment, ManufacturingRules.Name<AdjustProductionCost>(), null, date, null),
                number => Finish(number.Value));
    }

    private static List<ProductionPeriodMark> Mark(IReadOnlyList<ProductionPeriodMark> marks, DateOnly period, long? row, long? notice)
    {
        var list = marks.ToList();
        var index = list.FindIndex(m => m.Period == period);
        var mark = index >= 0 ? list[index] : new ProductionPeriodMark(period, 0, 0);
        mark = mark with { Row = Math.Max(mark.Row, row ?? 0), Notice = Math.Max(mark.Notice, notice ?? 0) };
        if (index >= 0)
        {
            list[index] = mark;
        }
        else
        {
            list.Add(mark);
            list.Sort((a, b) => a.Period.CompareTo(b.Period));
        }

        return list;
    }

    /// <summary>
    /// The outputs and charged cost as of <paramref name="end"/>: the cost lines and notice deltas dated on or before it,
    /// the outputs posted by then (reversed only when reversed by then), the close and progress as they stood, attributed
    /// by the same formula (section 9, "as of the period's end").
    /// </summary>
    internal static (IReadOnlyList<ProductionOutputCost> Outputs, CostElements Charged, bool Closed) AsOf(ProductionCostState state, DateOnly end, int decimals)
    {
        var (work, asOf) = AsOfWork(state, end, decimals);
        return (work.OutputCosts, Elements.Subtract(Elements.Sum(asOf.Lines.Select(l => l.Actual)), Elements.Sum(asOf.Outputs.Where(o => o.Frozen).Select(o => o.Attributed))), asOf.Closed);
    }

    /// <summary>
    /// The order as of <paramref name="end"/> for a cycle settlement's period pool (M3b): whether it was closed, its
    /// progress, and the abnormal loss the costing worker would have expensed by then (the same rule as a batch), so rows
    /// dated after the period never change the period's system. An order closed with no good output expensed its reversal
    /// difference too; that is not in the pool, so it is left out of the loss here (#910).
    /// </summary>
    internal static (bool Closed, decimal Progress, decimal AbnormalLoss) PeriodEnd(ProductionCostState state, DateOnly end, int decimals)
    {
        var (work, asOf) = AsOfWork(state, end, decimals);
        var loss = work.ClosedWithoutOutput && asOf.Detail?.Standard != true ? work.Charged - work.Recognised - work.ReversalDifference : work.Abnormal.Total;
        return (asOf.Closed, asOf.Progress, loss);
    }

    private static (Work Work, ProductionCostState State) AsOfWork(ProductionCostState state, DateOnly end, int decimals)
    {
        var lines = OutputReversals.Link(state.Lines, state.Outputs)
            .Where(l => l.Date <= end)
            .Select(l => l.Deltas.Any(d => d.Date > end) ? l with { Actual = Elements.Subtract(l.Actual, Elements.Sum(l.Deltas.Where(d => d.Date > end).Select(d => d.Delta))) } : l)
            .ToArray();
        var outputs = state.Outputs
            .Where(o => (o.Date ?? DateOnly.MinValue) <= end)
            .Select(o => o.Reversed && o.ReversedOn is { } on && on > end ? o with { Frozen = false, Reversed = false, ReversedOn = null, ReversalDifference = 0m } : o)
            .ToArray();
        var closed = state.ClosedOn is { } closedOn && closedOn <= end;
        var progress = state.Progresses.LastOrDefault(p => p.Date <= end)?.Progress ?? (state.Progresses.Count == 0 ? state.Progress : 0m);
        var asOf = state with { Lines = lines, Outputs = outputs, Closed = closed, ClosedOn = closed ? state.ClosedOn : null, Progress = progress };
        var work = new Work(asOf);
        work.Attribute(decimals);
        return (work, asOf);
    }

    private static string? OutputGroup(CompanyId company, string item, IReadContext reads) =>
        reads.Use<ItemState, string?>(InventoryStreams.Item(company, item), s => s?.ProductGroup);

    private static DateOnly Later(DateOnly a, DateOnly b) => a > b ? a : b;

    private static TypedError Stale(string order, string field, long position) => new(
        ProductionErrors.StaleBatch,
        string.Create(CultureInfo.InvariantCulture, $"This batch of {order} does not start where its cost stands ({position})."),
        field,
        "batch-in-order",
        args: ErrorArgs.Of(("order", order), ("position", position.ToString(CultureInfo.InvariantCulture))));

    private static TypedError NotCosted(string order, string? posting, long notice)
    {
        var n = notice.ToString(CultureInfo.InvariantCulture);
        return new TypedError(
            ProductionErrors.PostingNotCosted,
            $"Posting {posting} of order {order} is not costed yet, so cost notice {n} cannot be applied.",
            "sources",
            "source-costed",
            new SuggestedCommand(
                ManufacturingRules.Name<AdjustProductionCost>(),
                $"First apply any waiting cost notices numbered below {n}. Then cost the order's own postings: adjust the cost of order {order} with the notice run left empty."),
            ErrorArgs.Of(("order", order), ("posting", posting), ("notice", n)));
    }

    /// <summary>Nothing to cost. When only the order's own postings are costed and notices wait, it says so and names the next run.</summary>
    private static TypedError UpToDate(string order, IReadOnlyList<CostNoticeState>? waiting = null)
    {
        if (waiting is not { Count: > 0 })
        {
            return new TypedError(ProductionErrors.CostUpToDate, $"The cost of {order} is up to date.", "orderNo", "cost-pending", args: ErrorArgs.Of(("order", order)));
        }

        var from = waiting[0].N.ToString(CultureInfo.InvariantCulture);
        var to = waiting[^1].N.ToString(CultureInfo.InvariantCulture);
        return new TypedError(
            ProductionErrors.CostUpToDate,
            $"The postings of {order} are costed, but its cost notices from {from} on wait to be applied.",
            "orderNo",
            "cost-pending",
            new SuggestedCommand(ManufacturingRules.Name<AdjustProductionCost>(), $"Apply the next cost notices of {order}: adjust its cost with the notice run {from} to {to}."),
            ErrorArgs.Of(("order", order), ("notice", from)));
    }

    /// <summary>The stream's state while a batch works on it.</summary>
    private sealed class Work
    {
        private readonly ProductionCostState _start;
        private readonly List<ProductionCostLine> _lines;
        private readonly List<OutputWork> _outputs;
        private readonly List<DatedProgress> _progresses;
        private decimal _progress;
        private bool _closed;
        private DateOnly? _closedOn;

        public Work(ProductionCostState state)
        {
            _start = state;
            _lines = [.. OutputReversals.Link(state.Lines, state.Outputs)];
            _outputs = [.. state.Outputs.Select(o => new OutputWork(o, o.Attributed, DateOf(state, o)))];
            Detail = state.Detail;
            _progress = state.Progress;
            _closed = state.Closed;
            _closedOn = state.ClosedOn;
            _progresses = [.. state.Progresses];
        }

        public ProductionMovementDetail? Detail { get; private set; }

        /// <summary>The cost charged to the order: every line at its current actual, less the frozen outputs, whose reversal brought their value back as a line.</summary>
        public decimal Charged => _lines.Sum(l => l.Actual.Total) - Frozen.Total;

        private CostElements Frozen => Elements.Sum(_outputs.Where(o => o.Cost.Frozen).Select(o => o.Cost.Attributed));

        /// <summary>The date the order was closed on; null while it is open.</summary>
        public DateOnly? ClosedOn => _closed ? _closedOn ?? DateOnly.MinValue : null;

        /// <summary>
        /// What the units taken by the output reversals cost now beyond the values the outputs were posted at (#910): never
        /// part of the pools, whatever becomes of the order.
        /// </summary>
        public decimal ReversalDifference { get; private set; }

        /// <summary>The reversed outputs whose units cost something else than they were posted at, or did before the batch, with that cost.</summary>
        public IEnumerable<(ProductionOutputCost Output, decimal Cost)> Reversals()
        {
            var taken = Taken();
            var before = _start.Outputs.Where(o => o.ReversalDifference != 0m).Select(OutputReversals.Key).ToHashSet(StringComparer.Ordinal);
            foreach (var output in _outputs.Select(o => o.Cost))
            {
                var key = OutputReversals.Key(output);
                if (taken.TryGetValue(key, out var cost) && (cost != output.Attributed.Total || before.Contains(key)))
                {
                    yield return (output, cost);
                }
            }
        }

        private Dictionary<string, decimal> Taken() => OutputReversals.Taken(_lines, _outputs.Select(o => o.Cost));

        public IReadOnlyList<ProductionOutputCost> OutputCosts => [.. _outputs.Select(o => o.Cost)];

        public decimal Recognised => _outputs.Where(o => !o.Cost.Frozen).Sum(o => o.Cost.Recognised);

        public bool ClosedWithoutOutput => _closed && !_outputs.Any(o => !o.Cost.Frozen && o.Cost.Quantity > 0m);

        private static DateOnly DateOf(ProductionCostState state, ProductionOutputCost output) =>
            state.Lines.FirstOrDefault(l => l.Key == Key(output.Version, output.Line))?.Date ?? state.LastDate ?? DateOnly.MinValue;

        public void Row(ProductionMovementRow row)
        {
            if (row.Detail is { } detail)
            {
                Detail = detail;
                if (detail.Progress is { } progress)
                {
                    _progress = progress;
                    if (row.Kind == ProductionMovementKind.Progress)
                    {
                        _progresses.Add(new DatedProgress(row.PostingDate, progress));
                    }
                }
            }

            switch (row.Kind)
            {
                case ProductionMovementKind.Close:
                    _closed = true;
                    _closedOn = row.PostingDate;
                    return;
                case ProductionMovementKind.Reopen:
                    _closed = false;
                    _closedOn = null;
                    return;
                case ProductionMovementKind.Release or ProductionMovementKind.Change or ProductionMovementKind.Progress:
                    return;
            }

            var kind = row.Kind switch
            {
                ProductionMovementKind.Consumption => ProductionPostingKind.Consumption,
                ProductionMovementKind.Time => ProductionPostingKind.Time,
                ProductionMovementKind.Output => ProductionPostingKind.Output,
                _ => row.ReversedKind ?? ProductionPostingKind.Time,
            };
            if (row.Kind == ProductionMovementKind.Reversal && kind == ProductionPostingKind.Output)
            {
                var reversed = _outputs.Where(o => o.Cost.Version == row.Reverses && !o.Cost.Reversed).ToList();
                foreach (var output in reversed)
                {
                    // Frozen at its posted value, by element as the reversal brings it back; the R sent to it comes back
                    // (decision 18).
                    var back = row.Lines.FirstOrDefault(l => l.OutputLineNo is not null && l.Line == output.Cost.Line);
                    var frozen = back is null ? Elements.With(CostElement.Material, output.Cost.Posted) : Elements.Negate(back.Value);
                    output.Cost = output.Cost with { Frozen = true, Reversed = true, ReversedOn = row.PostingDate, Attributed = frozen };
                    output.Freeze = true;
                }

                // What the takes were posted at beyond the reversed values (erratum E18): one line for the whole posting.
                var posted = row.Lines.FirstOrDefault(OutputReversals.IsPostedDifference);
                var rest = posted?.Value.Material ?? 0m;
                var apart = reversed.Where(o => OutputReversals.HasDifference(o.Cost)).Select(o => o.Cost.Line).ToList();
                for (var i = 0; i < row.Lines.Count; i++)
                {
                    var line = row.Lines[i];
                    if (line.OutputLineNo is null)
                    {
                        if (line != posted)
                        {
                            Add(row, line, kind);
                        }

                        continue;
                    }

                    // The take of stock: at what its units cost when the row says it, else at the reversed value. The frozen
                    // line leaves the order at the reversed value, so the order's other outputs are unchanged (MF101), and
                    // what the units cost beyond it is reversal difference (#910). The take hears later R changes as notices.
                    var stock = i < row.StockLines.Count ? row.StockLines[i] : null;
                    var value = Elements.Negate(line.Value);
                    if (apart.Contains(line.Line) && i < row.StockValues.Count)
                    {
                        var more = row.StockValues[i] - value.Total;
                        value = value with { Material = value.Material + more };
                        rest -= more;
                    }

                    _lines.Add(new ProductionCostLine(Key(row.Version, line.Line), ProductionPostingKind.Consumption, null, value, row.PostingDate, line.ItemNo, null, null, 0m, 0m, 0m, stock) { Reverses = Key(row.Reverses, line.Line) });
                }

                if (rest != 0m)
                {
                    // What is left is a cycle output's, which stays in the pool; or the row was written before #910 and does not
                    // say what each output's units took: then it goes to the posting's first output.
                    posted ??= new ProductionPostedLine(row.Lines.Max(l => l.Line) + 1, null, null, null, null, 0m, 0m, Elements.Zero, null, null, null);
                    Add(row, posted with { Value = new CostElements(Material: rest) }, kind, reverses: row.StockValues.Count == 0 && apart.Count > 0 ? Key(row.Reverses, apart[0]) : null);
                }

                return;
            }

            for (var i = 0; i < row.Lines.Count; i++)
            {
                var line = row.Lines[i];
                if (line.OutputLineNo is not null)
                {
                    var stock = i < row.StockLines.Count ? row.StockLines[i] : null;
                    var standard = Detail?.Standard == true ? line.Value : null;
                    var cost = new ProductionOutputCost(
                        row.Version,
                        line.Line,
                        line.ItemNo!,
                        line.Quantity,
                        line.Lot,
                        line.Serials is [var serial] ? serial : null,
                        Elements.Zero,
                        Elements.Zero,
                        standard ?? line.Value,
                        line.Value.Total,
                        standard,
                        [],
                        false,
                        false) { Stock = stock, Posted = line.Value.Total, Date = row.PostingDate, Cycle = line.CycleOutput };
                    _outputs.Add(new OutputWork(cost, cost.Attributed, row.PostingDate));
                    _lines.Add(new ProductionCostLine(Key(row.Version, line.Line), ProductionPostingKind.Output, null, Elements.Zero, row.PostingDate, line.ItemNo, null, null, line.Quantity, 0m, 0m, stock));
                }
                else
                {
                    Add(row, line, kind, i < row.StockLines.Count ? row.StockLines[i] : null);
                }
            }
        }

        private void Add(ProductionMovementRow row, ProductionPostedLine line, ProductionPostingKind kind, StockLineRef? stock = null, string? reverses = null) =>
            _lines.Add(new ProductionCostLine(Key(row.Version, line.Line), kind, line.ForUnit, line.Value, row.PostingDate, line.ItemNo, line.ComponentLineNo, line.OperationNo, line.Quantity, line.Hours, line.LabourHours, stock) { Reverses = reverses });

        public void Notice(CostNoticeState notice)
        {
            if (notice.Source.StartsWith(InventoryM3bStreams.SourcePrefix, StringComparison.Ordinal))
            {
                CycleNotice(notice);
                return;
            }

            if (notice.Source.StartsWith(FixedOverhead.SourcePrefix, StringComparison.Ordinal))
            {
                // A fixed overhead settlement's reduction: a shared cost line of its own (section 7c).
                for (var k = 0; k < notice.Lines.Count; k++)
                {
                    _lines.Add(new ProductionCostLine(string.Create(CultureInfo.InvariantCulture, $"n{notice.N}:{k}"), ProductionPostingKind.Time, null, notice.Lines[k].Delta, notice.Date, null, null, null, 0m, 0m, 0m, null));
                }

                return;
            }

            var named = notice.Lines.Select(l => PostedStockLine.NamedBy(notice, l)).ToArray();
            var matched = new bool[notice.Lines.Count];
            for (var i = 0; i < _lines.Count; i++)
            {
                var line = _lines[i];
                if (line.Kind == ProductionPostingKind.Output)
                {
                    continue;
                }

                for (var k = 0; k < notice.Lines.Count; k++)
                {
                    var delta = notice.Lines[k];
                    if (named[k]?.Is(line.Stock) == true)
                    {
                        line = line with { Actual = Elements.Add(line.Actual, delta.Delta), Deltas = [.. line.Deltas, new DatedDelta(notice.Date, delta.Delta)] };
                        matched[k] = true;
                    }
                }

                _lines[i] = line;
            }

            // A bug guard (review minor): a stock stream only notifies the order about lines the order posted. One it has posted
            // and not costed yet is refused before this (ProductionCostSequence.WaitsFor), so what is left here is no line of it.
            if (Array.IndexOf(matched, false) is var at and >= 0)
            {
                throw new InvalidOperationException(FormattableString.Invariant(
                    $"Notice {notice.N} from {notice.Source} names v{notice.Lines[at].Version}/{notice.Lines[at].Line}, which is no stock line of the order."));
            }
        }

        /// <summary>
        /// A cycle settlement's notice (M3b): it posted every change itself, so nothing posts here. A consumption line's
        /// change becomes its actual; a cycle output's change its fixed value, already recognised; what the fallback sent
        /// to the cost difference account a cost line of its own.
        /// </summary>
        private void CycleNotice(CostNoticeState notice)
        {
            for (var k = 0; k < notice.Lines.Count; k++)
            {
                var delta = notice.Lines[k];
                if (PostedStockLine.NamedBy(notice, delta) is not { } named)
                {
                    _lines.Add(new ProductionCostLine(string.Create(CultureInfo.InvariantCulture, $"{CycleSettlement.DifferenceKeyPrefix}{notice.N}:{k}"), ProductionPostingKind.Time, null, delta.Delta, notice.Date, null, null, null, 0m, 0m, 0m, null));
                    continue;
                }

                var found = false;
                if (named.Output)
                {
                    foreach (var o in _outputs.Where(o => named.Is(o.Cost.Stock)))
                    {
                        var total = delta.Delta.Total;
                        o.Cost = o.Cost with { Posted = o.Cost.Posted + total, Recognised = o.Cost.Recognised + total };
                        o.Recognised = Elements.Add(o.Recognised, delta.Delta);
                        found = true;
                    }
                }
                else
                {
                    for (var i = 0; i < _lines.Count; i++)
                    {
                        var line = _lines[i];
                        if (line.Kind != ProductionPostingKind.Output && named.Is(line.Stock))
                        {
                            _lines[i] = line with { Actual = Elements.Add(line.Actual, delta.Delta), Deltas = [.. line.Deltas, new DatedDelta(notice.Date, delta.Delta)] };
                            found = true;
                        }
                    }
                }

                if (!found)
                {
                    throw new InvalidOperationException(FormattableString.Invariant($"Cycle notice {notice.N} names {named.Stream} v{delta.Version}/{delta.Line}, which is no stock line of the order."));
                }
            }
        }

        /// <summary>The abnormal loss of the order's shared cost: what is above the allowances (section 7c).</summary>
        public CostElements Abnormal { get; private set; } = Elements.Zero;

        /// <summary>
        /// Consumption of a component line above quantityPer × (1 + scrap%) × (1 + tolerance%) × (output so far + W_rem), at
        /// the line's average consumed value, and hours of an operation above its hours allowance plus setup, at their
        /// average value. Lines without a tolerance are not checked.
        /// </summary>
        private CostElements ComputeAbnormal(int decimals)
        {
            // Standard outputs expense every difference through the variances (section 9).
            var allowances = Detail?.Allowances ?? [];
            if (allowances.Count == 0 || Detail!.Outputs.Count == 0 || Detail.Standard)
            {
                return Elements.Zero;
            }

            var primary = Detail.Outputs[0];
            var done = _outputs.Where(o => !o.Cost.Frozen && o.Cost.ItemNo == primary.ItemNo).Sum(o => o.Cost.Quantity);
            var units = _closed ? done : Math.Max(done, primary.PlannedQuantity);
            if (Detail.Batches is { } batches && batches > 0m)
            {
                // A co-product order's allowances are per batch (question Q5 of #516): the batches are the co-products'
                // output weight (and, while open, the weight still planned) over one batch's weight.
                var batchWeight = CoProducts(Detail.Outputs).Sum(o => o.PlannedQuantity * WeightOf(o.ItemNo)) / batches;
                var sn = _outputs.Where(o => !o.Cost.Frozen && RoleOf(o.Cost.ItemNo) == BomOutputRole.CoProduct).Sum(o => o.Cost.Quantity * WeightOf(o.Cost.ItemNo));
                var remaining = _closed ? 0m : Remaining(_outputs.Where(o => !o.Cost.Frozen).ToList());
                units = batchWeight == 0m ? 0m : (sn + remaining) / batchWeight;
            }
            var total = Elements.Zero;
            foreach (var allowance in allowances.Where(a => a.TolerancePercent is not null))
            {
                var lines = _lines.Where(l => l.Unit is null && (allowance.ComponentLineNo is { } c
                    ? l.Kind == ProductionPostingKind.Consumption && l.ComponentLineNo == c
                    : l.Kind == ProductionPostingKind.Time && l.OperationNo == allowance.OperationNo)).ToList();
                var used = allowance.ComponentLineNo is null ? lines.Sum(l => l.Hours) : lines.Sum(l => l.Quantity);
                var allowed = (allowance.PerUnit * (1m + (allowance.TolerancePercent!.Value / 100m)) * units) + allowance.Fixed;
                var excess = used - allowed;
                if (excess <= 0m || used <= 0m)
                {
                    continue;
                }

                var value = Elements.ToArray(Elements.Sum(lines.Select(l => l.Actual)));
                var part = new decimal[value.Length];
                for (var e = 0; e < value.Length; e++)
                {
                    part[e] = ManufacturingRules.Round(value[e] * excess / used, decimals);
                }

                total = Elements.Add(total, Elements.Of(part));
            }

            return total;
        }

        /// <summary>An output item's role on the order: a by-product or returned output is valued at its fixed value (M3).</summary>
        private BomOutputRole RoleOf(string item) => Detail?.Outputs.FirstOrDefault(o => o.ItemNo == item)?.Role ?? BomOutputRole.CoProduct;

        /// <summary>A by-product, returned or cycle output: valued at its fixed value (M3, M3b).</summary>
        private bool IsFixed(OutputWork o) => o.Cost.Cycle || RoleOf(o.Cost.ItemNo) != BomOutputRole.CoProduct;

        private decimal WeightOf(string item) => Detail?.Outputs.FirstOrDefault(o => o.ItemNo == item)?.Weight is { } w && w > 0m ? w : 1m;

        private static IEnumerable<ProductionOutput> CoProducts(IReadOnlyList<ProductionOutput> outputs) => outputs.Where(o => o.Role == BomOutputRole.CoProduct);

        /// <summary>The weight still planned of the co-products (W_rem), from the given active outputs.</summary>
        private decimal Remaining(IReadOnlyList<OutputWork> active)
        {
            var remaining = 0m;
            foreach (var o in CoProducts(Detail?.Outputs ?? []))
            {
                var done = active.Where(a => a.Cost.ItemNo == o.ItemNo).Sum(a => a.Cost.Quantity);
                remaining += Math.Max(0m, o.PlannedQuantity - done) * WeightOf(o.ItemNo);
            }

            return remaining;
        }

        /// <summary>The fixed value of the active by-product and returned outputs, credited to the joint material (M3, MF133).</summary>
        private decimal ByProductCredit() =>
            _outputs.Where(o => !o.Cost.Frozen && IsFixed(o)).Sum(o => o.Cost.Posted);

        /// <summary>Recomputes every output's attributed value (the formula, total first).</summary>
        public void Attribute(int decimals)
        {
            var all = _outputs.Where(o => !o.Cost.Frozen).ToList();
            var fixedOutputs = all.Where(IsFixed).ToList();
            var sharing = all.Where(o => !IsFixed(o)).ToList();

            // A cycle order's period pool (M3b, decision 60, erratum E74): its outputs dated in an earlier month are valued
            // as of that month's end (the lines, notices and outputs dated by then, recursively month by month), and the rest
            // is shared over this month's outputs and W_rem. Later rows never change an earlier month's outputs, so the
            // result does not depend on when the worker runs, before or after the earlier month's settlement.
            var earlier = new List<OutputWork>();
            if (_outputs.Any(o => o.Cost.Cycle && !o.Cost.Reversed))
            {
                var latest = _lines.Select(l => l.Date).Concat(all.Select(o => o.Date)).DefaultIfEmpty(DateOnly.MinValue).Max();
                var period = new DateOnly(latest.Year, latest.Month, 1);
                earlier = [.. sharing.Where(o => o.Date < period)];
                if (earlier.Count > 0)
                {
                    var snapshot = _start with
                    {
                        Lines = [.. _lines],
                        Outputs = [.. _outputs.Select(o => o.Cost)],
                        Progresses = [.. _progresses],
                        Progress = _progress,
                        Closed = _closed,
                        ClosedOn = _closedOn,
                        Detail = Detail,
                    };
                    var (asOf, _, _) = AsOf(snapshot, period.AddDays(-1), decimals);
                    foreach (var output in earlier)
                    {
                        if (asOf.FirstOrDefault(x => x.Version == output.Cost.Version && x.Line == output.Cost.Line && x.ItemNo == output.Cost.ItemNo) is { } value)
                        {
                            output.Shared = value.Shared;
                            output.Direct = value.Direct;
                            output.Cost = output.Cost with { Shared = value.Shared, Direct = value.Direct, Attributed = value.Attributed };
                        }
                    }
                }
            }

            var active = sharing.Where(o => !earlier.Contains(o)).ToList();
            decimal Weight(string item) => WeightOf(item);

            // What the output reversals left is kept out of the pool, with the values the reversed outputs were posted at (#910).
            var taken = Taken();
            var frozen = Elements.Sum(_outputs.Where(o => o.Cost.Frozen && !taken.ContainsKey(OutputReversals.Key(o.Cost))).Select(o => o.Cost.Attributed));

            var units = _lines.Where(l => l.Unit is not null).Select(l => l.Unit!).Distinct().ToList();
            var outputUnits = active.Select(UnitOf).Where(u => u is not null).Select(u => u!).ToHashSet();
            // Shared pool (#528): subtract earlier outputs' Shared (not Attributed, which includes Direct), and on close add
            // any unattributed remainder of unit pools that have no active outputs (total pool minus what earlier outputs of
            // that unit already took as Direct).
            var shared = Elements.Sum(_lines.Where(l => l.Unit is null && !OutputReversals.IsApart(l, taken)).Select(l => l.Actual));
            if (_closed)
            {
                foreach (var unit in units.Where(u => !outputUnits.Contains(u)))
                {
                    var unitPool = Elements.Sum(_lines.Where(l => l.Unit == unit).Select(l => l.Actual));
                    var unitEarlier = Elements.Sum(earlier.Where(e => UnitOf(e) == unit).Select(e => e.Cost.Direct));
                    shared = Elements.Add(shared, Elements.Subtract(unitPool, unitEarlier));
                }
            }

            shared = Elements.Subtract(shared, frozen);
            Abnormal = ComputeAbnormal(decimals);
            shared = Elements.Subtract(shared, Abnormal);
            shared = Elements.Subtract(shared, Elements.Sum(earlier.Select(o => o.Cost.Shared)));

            // By-products and returned outputs keep their fixed value; it comes off the joint material (M3).
            foreach (var output in fixedOutputs)
            {
                output.Shared = Elements.With(CostElement.Material, output.Cost.Posted);
                output.Direct = Elements.Zero;
                output.Cost = output.Cost with { Shared = output.Shared, Direct = output.Direct, Attributed = output.Shared };
            }

            shared = shared with { Material = shared.Material - fixedOutputs.Sum(o => o.Cost.Posted) };
            var total = shared.Total;

            var remaining = _closed ? 0m : Remaining(sharing);
            var progress = Detail?.Sharing == ProductionSharing.EquivalentUnits ? _progress : 1m;
            var sn = active.Sum(a => a.Cost.Quantity * Weight(a.Cost.ItemNo));
            var d = sn + (progress * remaining);
            decimal cumulative = 0m, before = 0m;
            foreach (var output in active)
            {
                cumulative += output.Cost.Quantity * Weight(output.Cost.ItemNo);
                var upTo = d == 0m ? 0m : ManufacturingRules.Round(total * cumulative / d, decimals);
                var share = upTo - before;
                before = upTo;
                output.Shared = Elements.Split(share, shared, decimals);
                output.Direct = Elements.Zero;
            }

            foreach (var unit in units.Where(outputUnits.Contains))
            {
                var unitEarlier = Elements.Sum(earlier.Where(e => UnitOf(e) == unit).Select(e => e.Cost.Direct));
                var pool = Elements.Subtract(Elements.Sum(_lines.Where(l => l.Unit == unit).Select(l => l.Actual)), unitEarlier);
                var lines = active.Where(a => UnitOf(a) == unit).ToList();
                var q = lines.Sum(l => l.Cost.Quantity);
                var parts = Elements.ToArray(pool);
                var s = 0m;
                foreach (var line in lines)
                {
                    var previous = s;
                    s += line.Cost.Quantity;
                    var direct = new decimal[6];
                    for (var e = 0; e < 6; e++)
                    {
                        direct[e] = q == 0m ? 0m : ManufacturingRules.Round(parts[e] * s / q, decimals) - ManufacturingRules.Round(parts[e] * previous / q, decimals);
                    }

                    line.Direct = Elements.Of(direct);
                }
            }

            foreach (var output in active)
            {
                var attributed = Elements.Add(output.Shared, output.Direct);
                output.Cost = output.Cost with { Shared = output.Shared, Direct = output.Direct, Attributed = attributed };
            }

            // Each reversed output's difference, for the reads and explain. With no good output on a closed order it is part of
            // the abnormal loss (erratum E1), so nothing is left to show.
            ReversalDifference = 0m;
            foreach (var output in _outputs)
            {
                if (taken.TryGetValue(OutputReversals.Key(output.Cost), out var cost))
                {
                    var difference = cost - output.Cost.Attributed.Total;
                    ReversalDifference += difference;
                    output.Cost = output.Cost with { ReversalDifference = ClosedWithoutOutput ? 0m : difference };
                }
            }

            // Variances of standard outputs: the formula types on quantities attributed like costs (round6), the rest types
            // take the remainder per element (section 9).
            if (Detail?.CostSheet is { } sheet)
            {
                (decimal Usage, decimal Labour, decimal Machine)? orderLevel = Detail.Batches is { } batches && batches > 0m ? OrderLevel(sheet, batches, sn, d, decimals) : null;
                decimal cum = 0m;
                foreach (var output in active)
                {
                    var from = cum;
                    cum += output.Cost.Quantity * Weight(output.Cost.ItemNo);
                    if (output.Cost.StandardCredit is { } credit)
                    {
                        output.Cost = output.Cost with
                        {
                            Variances = orderLevel is { } level
                                ? Shared(level, output.Cost.Attributed, credit, from, cum, sn, decimals)
                                : Variances(sheet, output, active, outputUnits, credit, from, cum, d, decimals),
                        };
                    }
                }
            }
        }

        /// <summary>
        /// A co-product order's usage and efficiency variances, at order level (the Model, "Co-products and by-products"):
        /// the shared quantities attributed to the output so far against the batches it stands for, B = S_n / one batch's
        /// weight, on the per-batch cost sheet.
        /// </summary>
        private (decimal Usage, decimal Labour, decimal Machine) OrderLevel(CostSheet sheet, decimal batches, decimal sn, decimal d, int decimals)
        {
            var batchWeight = CoProducts(Detail!.Outputs).Sum(o => o.PlannedQuantity * WeightOf(o.ItemNo)) / batches;
            var b = batchWeight == 0m ? 0m : sn / batchWeight;
            decimal Done(decimal quantity) => d == 0m ? 0m : ManufacturingRules.Round(quantity * sn / d, 6);
            var shared = _lines.Where(l => l.Unit is null).ToList();
            var usage = 0m;
            foreach (var component in sheet.Components)
            {
                var consumed = Done(shared.Where(l => l.Kind == ProductionPostingKind.Consumption && l.ItemNo == component.ItemNo).Sum(l => l.Quantity));
                usage += ManufacturingRules.Round((consumed - (b * component.QuantityPer)) * component.UnitCost, decimals);
            }

            decimal labour = 0m, machine = 0m;
            foreach (var operation in sheet.Operations)
            {
                var time = shared.Where(l => l.Kind == ProductionPostingKind.Time && l.OperationNo == operation.OperationNo).ToList();
                labour += ManufacturingRules.Round((Done(time.Sum(l => l.LabourHours)) - (b * operation.Hours * operation.CrewSize)) * operation.LabourRate, decimals);
                machine += ManufacturingRules.Round((Done(time.Sum(l => l.Hours)) - (b * operation.Hours)) * operation.MachineRate, decimals);
            }

            return (usage, labour, machine);
        }

        /// <summary>A co-product line's variances: its cumulative share of the order-level ones; the rate and cost types take the rest per element.</summary>
        private static IReadOnlyList<VarianceAmount> Shared((decimal Usage, decimal Labour, decimal Machine) level, CostElements attributed, CostElements credit, decimal before, decimal after, decimal sn, int decimals)
        {
            decimal Share(decimal total) => sn == 0m ? 0m : ManufacturingRules.Round(total * after / sn, decimals) - ManufacturingRules.Round(total * before / sn, decimals);
            var usage = Share(level.Usage);
            var labour = Share(level.Labour);
            var machine = Share(level.Machine);
            var v = Elements.Subtract(attributed, credit);
            return
            [
                new VarianceAmount(VarianceType.MaterialUsage, usage),
                new VarianceAmount(VarianceType.MaterialCost, v.Material - usage),
                new VarianceAmount(VarianceType.LabourRate, v.Labour - labour),
                new VarianceAmount(VarianceType.LabourEfficiency, labour),
                new VarianceAmount(VarianceType.MachineRate, v.Machine - machine),
                new VarianceAmount(VarianceType.MachineEfficiency, machine),
                new VarianceAmount(VarianceType.Overhead, v.MaterialOverhead + v.ManufacturingOverhead),
                new VarianceAmount(VarianceType.Subcontracting, v.Subcontracting),
            ];
        }

        private IReadOnlyList<VarianceAmount> Variances(
            CostSheet sheet,
            OutputWork work,
            IReadOnlyList<OutputWork> active,
            HashSet<ProductionUnit> outputUnits,
            CostElements credit,
            decimal before,
            decimal after,
            decimal d,
            int decimals)
        {
            // Quantities are attributed as costs are: the shared lines by the cumulative share, a unit's own lines (a CTRL
            // consumed for its serial) to the output lines of that unit by quantity.
            var output = work.Cost;
            var unit = UnitOf(work);
            var unitQuantity = unit is null ? 0m : active.Where(a => UnitOf(a) == unit).Sum(a => a.Cost.Quantity);
            bool IsShared(ProductionCostLine l) => l.Unit is null || (_closed && !outputUnits.Contains(l.Unit));
            decimal Attributed(IEnumerable<ProductionCostLine> lines, Func<ProductionCostLine, decimal> quantity)
            {
                var list = lines.ToList();
                var shared = list.Where(IsShared).Sum(quantity);
                var share = d == 0m ? 0m : ManufacturingRules.Round(shared * after / d, 6) - ManufacturingRules.Round(shared * before / d, 6);
                var own = unit is null || unitQuantity == 0m ? 0m : list.Where(l => !IsShared(l) && l.Unit == unit).Sum(quantity);
                return share + (own == 0m ? 0m : ManufacturingRules.Round(own * output.Quantity / unitQuantity, 6));
            }

            var q = output.Quantity;
            var usage = 0m;
            foreach (var component in sheet.Components)
            {
                var consumed = Attributed(_lines.Where(l => l.Kind == ProductionPostingKind.Consumption && l.ItemNo == component.ItemNo), l => l.Quantity);
                usage += ManufacturingRules.Round((consumed - (q * component.QuantityPer)) * component.UnitCost, decimals);
            }

            decimal labourEfficiency = 0m, machineEfficiency = 0m;
            foreach (var operation in sheet.Operations)
            {
                var time = _lines.Where(l => l.Kind == ProductionPostingKind.Time && l.OperationNo == operation.OperationNo).ToList();
                labourEfficiency += ManufacturingRules.Round((Attributed(time, l => l.LabourHours) - (q * operation.Hours * operation.CrewSize)) * operation.LabourRate, decimals);
                machineEfficiency += ManufacturingRules.Round((Attributed(time, l => l.Hours) - (q * operation.Hours)) * operation.MachineRate, decimals);
            }

            var v = Elements.Subtract(output.Attributed, credit);
            return
            [
                new VarianceAmount(VarianceType.MaterialUsage, usage),
                new VarianceAmount(VarianceType.MaterialCost, v.Material - usage),
                new VarianceAmount(VarianceType.LabourRate, v.Labour - labourEfficiency),
                new VarianceAmount(VarianceType.LabourEfficiency, labourEfficiency),
                new VarianceAmount(VarianceType.MachineRate, v.Machine - machineEfficiency),
                new VarianceAmount(VarianceType.MachineEfficiency, machineEfficiency),
                new VarianceAmount(VarianceType.Overhead, v.MaterialOverhead + v.ManufacturingOverhead),
                new VarianceAmount(VarianceType.Subcontracting, v.Subcontracting),
            ];
        }

        /// <summary>
        /// Records an output's change as recognised: the caller calls it only once the change is posted (review minor), so
        /// a change that could not post stays a change for the next batch.
        /// </summary>
        public static void Recognise(OutputWork output)
        {
            if (output.Cost.Frozen)
            {
                output.Cost = output.Cost with { Recognised = 0m };
                return;
            }

            output.Recognised = output.Cost.Attributed;
            output.Cost = output.Cost with { Recognised = output.Cost.Attributed.Total };
        }

        /// <summary>Each output whose recognised value changes, with the change by element; <see cref="Recognise"/> records it once posted.</summary>
        public IEnumerable<(OutputWork Output, CostElements Change)> Changes()
        {
            foreach (var output in _outputs)
            {
                if (output.Cost.StandardCredit is not null)
                {
                    continue;
                }

                if (output.Freeze)
                {
                    // Retract what was recognised above the posted provisional value.
                    var retract = output.Cost.Posted - output.Cost.Recognised;
                    output.Freeze = false;
                    if (retract != 0m)
                    {
                        yield return (output, Elements.With(CostElement.Material, retract));
                    }
                    else
                    {
                        output.Cost = output.Cost with { Recognised = 0m };
                    }

                    continue;
                }

                if (output.Cost.Frozen)
                {
                    continue;
                }

                var change = output.Cost.Attributed.Total - output.Cost.Recognised;
                if (change != 0m)
                {
                    var delta = Elements.Subtract(output.Cost.Attributed, output.Recognised);
                    yield return (output, Elements.IsZero(delta) ? Elements.With(CostElement.Material, change) : delta);
                }
                else
                {
                    output.Recognised = output.Cost.Attributed;
                }
            }
        }

        /// <summary>The shared pool's total as the batch leaves it (as <see cref="State"/> computes it), for the notices' notes.</summary>
        public decimal SharedTotal()
        {
            var output = _outputs.Where(o => !o.Cost.Frozen).Select(UnitOf).Where(u => u is not null).ToHashSet();
            var taken = Taken();
            return _lines.Where(l => (l.Unit is null || (_closed && !output.Contains(l.Unit))) && !OutputReversals.IsApart(l, taken)).Sum(l => l.Actual.Total) - ByProductCredit();
        }

        public ProductionCostState State(long position, long notices, DateOnly date)
        {
            // At close, the pools of units never output move to the shared pool (decision 19).
            var output = _outputs.Where(o => !o.Cost.Frozen).Select(UnitOf).Where(u => u is not null).ToHashSet();
            bool Shared(ProductionCostLine l) => l.Unit is null || (_closed && !output.Contains(l.Unit));
            var units = _lines.Where(l => !Shared(l)).GroupBy(l => l.Unit!).Select(g => new ProductionUnitPool(g.Key, Elements.Sum(g.Select(l => l.Actual)))).ToArray();
            var taken = Taken();
            var shared = Elements.Sum(_lines.Where(l => Shared(l) && !OutputReversals.IsApart(l, taken)).Select(l => l.Actual));
            shared = shared with { Material = shared.Material - ByProductCredit() };
            return _start with
            {
                Position = position,
                NoticesApplied = notices,
                SharedPool = shared,
                UnitPools = units,
                Outputs = [.. _outputs.Select(o => o.Cost)],
                Charged = Charged,
                Progress = _progress,
                Closed = _closed,
                ClosedOn = _closedOn,
                Progresses = [.. _progresses],
                Lines = [.. _lines],
                Detail = Detail,
                LastDate = date,
            };
        }

        private static ProductionUnit? UnitOf(OutputWork output) =>
            output.Cost.Serial is { } serial ? new ProductionUnit(output.Cost.ItemNo, Serial: serial)
            : output.Cost.Lot is { } lot ? new ProductionUnit(output.Cost.ItemNo, Lot: lot)
            : null;
    }

    private static string Key(long version, int line) => OutputReversals.Key(version, line);

    private sealed class OutputWork(ProductionOutputCost cost, CostElements recognised, DateOnly date)
    {
        public ProductionOutputCost Cost { get; set; } = cost;

        public CostElements Recognised { get; set; } = recognised;

        public DateOnly Date { get; } = date;

        public CostElements Shared { get; set; } = Elements.Zero;

        public CostElements Direct { get; set; } = Elements.Zero;

        public bool Freeze { get; set; }
    }
}
