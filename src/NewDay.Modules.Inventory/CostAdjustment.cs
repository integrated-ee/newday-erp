using System.Globalization;
using NewDay.Kernel;
using NewDay.Modules.Finance;

namespace NewDay.Modules.Inventory;

/// <summary>
/// The <c>cost.adjust</c> handler (docs/specs/costing.md, "cost.adjust: one batch"). Pure: it reads its cost stream, the
/// stock movement rows of the batch (written once, never locked by a posting), the cost movement row of a cross-stream
/// <c>follows</c> line's source, the item, the location, the inventory setup, the period calendar and account names, and
/// never a stock, serial, lot or document stream (COST71). It values each movement line by the valuation table, records
/// the batch in one <c>cost.applied</c>, and posts the differences from the provisional values in one <c>CA</c> entry.
/// </summary>
internal static class CostAdjustment
{
    /// <summary>
    /// The most movement lines one batch costs, and the most notices one notice run of a stock stream applies
    /// (docs/specs/manufacturing.md decision 101, #788; was 1,000). A movement is never split: documents have at most 500
    /// lines, so a 500-line document is a batch of its own.
    /// </summary>
    public const int MaxBatchLines = 500;

    /// <summary>The most takes one batch forwards revaluations to, over all its layers (costing part C, "Forwarding is paged", #1005).</summary>
    public const int MaxForwardTakes = 1000;

    /// <summary>
    /// The names (streams and rows) a batch has touched when it passes no more late cost on: half of what one plan may touch
    /// (period-close decision 17). What it does not get to waits for the next batch.
    /// </summary>
    public const int ForwardFootprint = CommandPlan.DefaultMaxPlanFootprint / 2;

    /// <summary>The names it may touch for that, however many it had touched before (as decision 99 has it for a cycle's page).</summary>
    public const int MinForwardNames = 500;

    /// <summary>
    /// The most names that costing a line with one layer touches: the reversal of a FIFO item's customer return, when return and shipment
    /// are documents of their own. A further movement is costed only while that many for each of its lines still fit, with the names for
    /// passing late costs on. A line with many layers needs <see cref="NamesPerLayer"/> for each further one.
    /// </summary>
    private const int NamesPerLine = 11;

    /// <summary>The names for each layer that goods leave or come back from: its row and the take's (#1020).</summary>
    private const int NamesPerLayer = 2;

    public static Decision Adjust(AdjustCost c, IReadContext context, CostingOptions options)
    {
        // Every read goes through the counter, so that a batch stops passing late costs on before the plan is too large.
        var reads = new CountingReads(context);
        Prefetch(c, reads);
        if (!InventoryRules.CompanyExists(reads))
        {
            return Decision.Refuse(InventoryRules.CompanyNotFound());
        }

        var company = reads.Context.Company;
        var item = InventoryRules.Item(company, c.ItemNo, reads);
        if (item is null)
        {
            return Decision.Refuse(InventoryRules.ItemNotFound(c.ItemNo, "itemNo"));
        }

        if (!InventoryRules.IsCode(c.LocationCode) || !reads.Use<LocationState, bool>(InventoryStreams.Location(company, c.LocationCode), s => s is not null))
        {
            return Decision.Refuse(InventoryRules.LocationNotFound(c.LocationCode, "locationCode"));
        }

        var stream = InventoryStreams.Cost(company, item.No, c.LocationCode);
        var state = reads.Get<CostState>(stream);
        var position = state?.Position ?? 0;
        var target = InventoryM2Streams.StockTarget(item.No, c.LocationCode);
        var inbox = reads.Get<CostInboxState>(InventoryM2Streams.CostInbox(company, target));
        var sequence = new ItemCostSequence(company, target, position, inbox, reads);
        if (c.Sources is { } run)
        {
            if (run.FromNotice != (inbox?.Applied ?? 0) + 1)
            {
                return Decision.Refuse(new TypedError(
                    InventoryErrors.CostStaleBatch,
                    string.Create(CultureInfo.InvariantCulture, $"This notice run does not start at the inbox's next notice ({(inbox?.Applied ?? 0) + 1})."),
                    "sources.fromNotice",
                    "cost-batch-in-order",
                    Suggest(item.No, c.LocationCode),
                    ErrorArgs.Of(("applied", Text(inbox?.Applied ?? 0)))));
            }

            if (inbox is null || inbox.Applied >= inbox.Counter)
            {
                // No inbox yet, or nothing left in it: the run has nothing to apply (MF273).
                return Decision.Refuse(UpToDate(item.No, c.LocationCode));
            }

            return Notices(c, item, state, inbox, sequence, sequence.Run(run.ToNotice), reads, options);
        }

        if (c.FromVersion is null && c.ToVersion is null)
        {
            // Auto: a forwarding page first, then the notices or the movements, whichever go first (ItemCostSequence).
            if (state is { Forwarding.Count: > 0 })
            {
                return Forward(c, item, state, reads, options);
            }

            var nextRow = reads.Get<StockMovementRow>(InventoryStreams.Movement(company, item.No, c.LocationCode, position + 1));
            if (inbox is not null && inbox.Applied < inbox.Counter && (nextRow is null || sequence.Before(nextRow.PostingDate).NoticesFrom is not null))
            {
                return Notices(c, item, state, inbox, sequence, sequence.NextRun(), reads, options);
            }
        }

        if (c.FromVersion is { } given && given != position + 1)
        {
            return Decision.Refuse(new TypedError(
                InventoryErrors.CostStaleBatch,
                string.Create(CultureInfo.InvariantCulture, $"This cost batch does not start where costing stands (version {position})."),
                "fromVersion",
                "cost-batch-in-order",
                Suggest(item.No, c.LocationCode),
                ErrorArgs.Of(("position", Text(position)))));
        }

        if (state?.Forwarding.Any(f => f.Earlier?.Charge is { } at
                && reads.Get<StockMovementRow>(InventoryStreams.Movement(company, item.No, c.LocationCode, at.Version)) is { } charge && IsRule1Difference(charge, charge.Lines[at.Line - 1])) == true)
        {
            // A layer gets it for what was left of it when it was booked, so the movements after it wait (#932).
            return Decision.Refuse(new TypedError(
                InventoryErrors.CostSourcePending,
                $"A late cost of {item.No} at {c.LocationCode} is not shared to its end yet; that goes first.",
                "fromVersion",
                "late-cost-first",
                Suggest(item.No, c.LocationCode),
                ErrorArgs.Of(("item", item.No), ("location", c.LocationCode))));
        }

        var from = position + 1;
        if (c.ToVersion is { } to && to < from)
        {
            return Decision.Refuse(VersionInvalid(item.No, c.LocationCode, to));
        }

        var first = reads.Get<StockMovementRow>(InventoryStreams.Movement(company, item.No, c.LocationCode, from));
        if (first is null)
        {
            return Decision.Refuse(UpToDate(item.No, c.LocationCode));
        }

        if (state?.Forwarding.Any(f => f.Sharing is not null) == true)
        {
            // Movements given by hand while a late cost is shared out: what they cost depends on the pool it leaves (#943).
            return Forward(c, item, state, reads, options, d => d.AndWarn(new TypedError(
                InventoryErrors.CostLateCostFirst,
                string.Create(CultureInfo.InvariantCulture, $"A late cost of {item.No} at {c.LocationCode} was passed on first. Movement {from} is not costed yet."),
                "fromVersion",
                "late-cost-first",
                args: ErrorArgs.Of(("item", item.No), ("location", c.LocationCode), ("version", Text(from))))));
        }

        var (noticesFrom, upTo) = sequence.Before(first.PostingDate);
        if (noticesFrom is { } earlier)
        {
            // Batches go in date order: a notice dated before the movement is applied first (rows before notices on a date).
            var day = InventoryRules.Day(earlier);
            return Decision.Refuse(new TypedError(
                InventoryErrors.CostSourcePending,
                string.Create(CultureInfo.InvariantCulture, $"A cost notice of {item.No} at {c.LocationCode} dated {day} must be applied first; the next notice in order is {inbox!.Applied + 1}."),
                "itemNo",
                "notices-first",
                Suggest(item.No, c.LocationCode),
                ErrorArgs.Of(("item", item.No), ("location", c.LocationCode), ("date", day))));
        }

        if (c.ToVersion is { } last && !Exists(company, item.No, c.LocationCode, last, reads))
        {
            // Rows are written in version order, so the first missing one is found by halving (from exists, last not).
            long low = from, high = last;
            while (high - low > 1)
            {
                var middle = low + ((high - low) / 2);
                if (Exists(company, item.No, c.LocationCode, middle, reads))
                {
                    low = middle;
                }
                else
                {
                    high = middle;
                }
            }

            return Decision.Refuse(VersionInvalid(item.No, c.LocationCode, high));
        }

        var currency = InventoryRules.AccountingCurrency(reads)!.Value;
        var work = new CostWork(company, item, c.LocationCode, state, currency, reads, options);
        var end = 0L;

        // While the next notice waits for a movement, the batch ends with that one: then the notices go first again (#889).
        var max = Math.Min(c.ToVersion ?? long.MaxValue, upTo ?? long.MaxValue);
        for (var version = from; version <= max; version++)
        {
            var row = version == from ? first : reads.Get<StockMovementRow>(InventoryStreams.Movement(company, item.No, c.LocationCode, version));
            if (row is null || row.PostingDate != first.PostingDate || (version != from && (work.LineCount + row.Lines.Count > MaxBatchLines || !work.HasRoomFor(row))))
            {
                break;
            }

            if (PendingSource(company, item.No, c.LocationCode, row, reads) is { } source)
            {
                if (version == from)
                {
                    return Decision.Refuse(new TypedError(
                        InventoryErrors.CostSourcePending,
                        $"The cost of {source.ItemNo} at {source.LocationCode} must be brought up to date in order first.",
                        "itemNo",
                        "source-costed",
                        Suggest(source.ItemNo, source.LocationCode),
                        ErrorArgs.Of(("item", source.ItemNo), ("location", source.LocationCode), ("version", Text(source.Version)))));
                }

                break;
            }

            work.Cost(row);
            end = version;
            if (!work.ShareCharges() || work.SharesEarlier)
            {
                // What the next movement takes of the pool depends on what is left of the late cost (#943), and how much of a price difference
                // a layer gets depends on what is left of the layer (#932). So it waits.
                break;
            }
        }

        // A landed-cost or rule-2 line revalued a layer (decision 64): its R goes on to the takes in the same batch.
        work.ForwardAll();
        var postings = work.Postings();
        if (postings.Count == 0 && !work.HasForwarded)
        {
            return work.Records(Decision.Emit(stream, work.Applied(from, end, first.PostingDate, null, null)), first.PostingDate);
        }

        return Finish(company, stream, work, first.PostingDate, postings, a => work.Applied(from, end, first.PostingDate, a.EntryDate, a.No), reads, currency);
    }

    /// <summary>A price difference under late-cost rule 1.</summary>
    private static bool IsRule1Difference(StockMovementRow row, StockMovementLine line) =>
        !line.LandedCost && row.Kind != StockMovementKind.LandedCost && (line.Rule ?? row.Rule) != 2;

    /// <summary>
    /// Names what nearly every batch reads, known from the command alone (ADR 0047): a hint, so a wrong guess costs its bytes
    /// and nothing else. The last one is the first line's cost movement row, which the batch's own event folds.
    /// </summary>
    private static void Prefetch(AdjustCost c, CountingReads reads)
    {
        if (!InventoryRules.IsCode(c.ItemNo) || !InventoryRules.IsCode(c.LocationCode))
        {
            return;
        }

        var company = reads.Context.Company;
        var target = InventoryM2Streams.StockTarget(c.ItemNo, c.LocationCode);
        var soon = new List<StreamId>
        {
            FinanceStreams.Company(company),
            InventoryStreams.Item(company, c.ItemNo),
            InventoryStreams.Location(company, c.LocationCode),
            InventoryStreams.Cost(company, c.ItemNo, c.LocationCode),
            InventoryM2Streams.CostInbox(company, target),
            Periods.Calendar(company),
        };
        if (c.Sources is { } run)
        {
            for (var n = run.FromNotice; n <= run.ToNotice && n < run.FromNotice + ItemCostSequence.PrefetchedNotices; n++)
            {
                soon.Add(InventoryM2Streams.CostNotice(company, target, n));
            }
        }
        else if (c.FromVersion is { } from)
        {
            soon.Add(InventoryStreams.Movement(company, c.ItemNo, c.LocationCode, from));
            soon.Add(InventoryStreams.CostMovement(company, c.ItemNo, c.LocationCode, from, 1));
            if (c.ToVersion is { } to && to > from)
            {
                soon.Add(InventoryStreams.Movement(company, c.ItemNo, c.LocationCode, from + 1));
                soon.Add(InventoryStreams.Movement(company, c.ItemNo, c.LocationCode, to));
            }
        }

        reads.Prefetch(soon);
    }

    /// <summary>
    /// A notice run: each notice line revalues its layer (R) and the change is forwarded to the layer's takes. Refused whole
    /// when one of the notices waits for a movement that is not costed yet.
    /// </summary>
    private static Decision Notices(
        AdjustCost c, ItemState item, CostState? state, CostInboxState inbox, ItemCostSequence sequence, IReadOnlyList<CostNoticeState> notices, CountingReads reads, CostingOptions options)
    {
        var company = reads.Context.Company;
        var target = InventoryM2Streams.StockTarget(item.No, c.LocationCode);
        if (notices.Count == 0)
        {
            return Decision.Refuse(UpToDate(item.No, c.LocationCode));
        }

        var position = state?.Position ?? 0;
        if (notices.Select(sequence.WaitsFor).FirstOrDefault(v => v is not null) is { } waited)
        {
            return Decision.Refuse(new TypedError(
                InventoryErrors.CostSourcePending,
                string.Create(CultureInfo.InvariantCulture, $"Stock movement {waited} of {item.No} at {c.LocationCode} must be costed before its notice."),
                "itemNo",
                "source-costed",
                Suggest(item.No, c.LocationCode),
                ErrorArgs.Of(("item", item.No), ("location", c.LocationCode), ("version", Text(waited)))));
        }

        var currency = InventoryRules.AccountingCurrency(reads)!.Value;
        var work = new CostWork(company, item, c.LocationCode, state, currency, reads, options);
        var date = notices[0].Date;
        var from = notices[0].N;
        var to = notices[^1].N;

        // A notice of more than 500 lines, stored before #1005, is a run of its own: its next 500 lines, and the inbox remembers how far.
        var first = notices[0];
        var done = inbox.AppliedLines ?? 0;
        var left = first.Lines.Count - done;
        if (done > 0 || left > MaxBatchLines)
        {
            notices = [first with { Lines = [.. first.Lines.Skip(done).Take(MaxBatchLines)] }, .. notices.Skip(1)];
        }

        // It reads the notices that are left, so it goes before the late costs are passed on, which stops at a number of names.
        var inboxAfter = left > MaxBatchLines ? inbox with { AppliedLines = done + MaxBatchLines } : CostNotices.Applied(company, inbox, to, reads);
        foreach (var notice in notices)
        {
            work.Notice(notice);
        }

        work.ShareLate();
        work.ShareEarlier();
        work.ForwardAll();
        var stream = InventoryStreams.Cost(company, item.No, c.LocationCode);
        CostApplied Applied((DateOnly? EntryDate, string? No) a) =>
            work.Applied(position + 1, position, date, a.EntryDate, a.No) with { FromNotice = from, ToNotice = to };
        Decision WithInbox(Decision d) =>
            d.AndSave(InventoryM2Streams.CostInbox(company, target), inboxAfter);
        if (!work.HasForwarded)
        {
            return WithInbox(work.Records(Decision.Emit(stream, Applied((null, null))), date));
        }

        return Finish(company, stream, work, date, [], Applied, reads, currency, WithInbox);
    }

    /// <summary>
    /// The next page of a pending forwarding (the takes earlier batches did not get to), of an average stream's pass (more than 500
    /// lines) or of a late cost shared out there.
    /// </summary>
    private static Decision Forward(AdjustCost c, ItemState item, CostState state, CountingReads reads, CostingOptions options, Func<Decision, Decision>? more = null)
    {
        var company = reads.Context.Company;
        var currency = InventoryRules.AccountingCurrency(reads)!.Value;
        var work = new CostWork(company, item, c.LocationCode, state, currency, reads, options);
        var date = state.Forwarding.Max(f => f.Date);
        foreach (var pending in state.Forwarding)
        {
            work.Continue(pending);
        }

        work.ShareCharges();
        work.ShareLate();
        work.ShareEarlier();
        work.ForwardAll();
        var stream = InventoryStreams.Cost(company, item.No, c.LocationCode);
        CostApplied Applied((DateOnly? EntryDate, string? No) a) => work.Applied(state.Position + 1, state.Position, date, a.EntryDate, a.No) with { FromNotice = 0, ToNotice = 0 };
        if (work.HasForwarded)
        {
            return Finish(company, stream, work, date, [], Applied, reads, currency, more);
        }

        var decision = work.Records(Decision.Emit(stream, Applied((null, null))), date);
        return more is null ? decision : more(decision);
    }

    /// <summary>The batch's event, its CA entries (the merged movement entry and the forwarded shares by date), records and notices.</summary>
    private static Decision Finish(
        CompanyId company,
        StreamId stream,
        CostWork work,
        DateOnly batchDate,
        List<Posting> postings,
        Func<(DateOnly? EntryDate, string? No), CostApplied> applied,
        CountingReads reads,
        Currency currency,
        Func<Decision, Decision>? more = null)
    {
        var calendar = reads.Get<PeriodCalendar>(Periods.Calendar(company));
        var dates = postings.Count > 0 ? new List<DateOnly> { batchDate } : [];
        dates.AddRange(work.ForwardedDates());
        var entryDates = new Dictionary<DateOnly, DateOnly>();
        foreach (var d in dates.Distinct().Order())
        {
            if (EntryDate(calendar, d) is not { } entry)
            {
                var day = InventoryRules.Day(d);
                return Decision.Refuse(new TypedError(
                    PeriodErrorCodes.NotOpen,
                    $"No period on or after {day} accepts cost.adjust.",
                    "itemNo",
                    "period-open",
                    new SuggestedCommand(ContractNameAttribute.Of(typeof(OpenPeriod))!, $"Open a period on or after {day}."),
                    ErrorArgs.Of(("date", day))));
            }

            entryDates[d] = entry;
        }

        var series = InventoryNumberSeries.For(reads, InventoryNumberSeries.CostAdjustmentKind, InventoryNumberSeries.CostAdjustment, InventoryRules.Name<AdjustCost>(), null, batchDate, null);
        return Decision.WithNumber(series, number =>
        {
            var no = number.Value;
            var entries = new List<JournalEntry>();
            if (postings.Count > 0)
            {
                entries.Add(new JournalEntry(entryDates[batchDate], [.. postings.Select(p => p.Line(no, currency, entryDates[batchDate], calendar))], no));
            }

            var sales = new List<CogsAdjustmentState>();
            foreach (var (d, lines) in work.Forwarded())
            {
                // One entry per date: the shares forwarded on the batch's own date join its movement entry (MF168).
                var forwarded = lines.Select(p => p.Line(no, currency, entryDates[d], calendar)).ToArray();
                var same = entries.FindIndex(e => e.PostingDate == entryDates[d]);
                if (same >= 0)
                {
                    entries[same] = new JournalEntry(entries[same].PostingDate, [.. entries[same].Lines, .. forwarded], no);
                }
                else
                {
                    entries.Add(new JournalEntry(entryDates[d], forwarded, no));
                }

                foreach (var p in lines.Where(p => p.SaleDocumentNo is not null && p.SaleDate is not null))
                {
                    sales.Add(new CogsAdjustmentState(
                        entryDates[d], no, sales.Count + 1, p.Account, p.Amount, work.ItemNo, p.SaleDocumentNo!, p.SaleDate!.Value,
                        p.Party is { } party && Guid.TryParse(party.Id, out var customer) ? customer : null, p.Earlier(entryDates[d], calendar)));
                }
            }

            var decision = Decision.Emit(stream, applied((entries[0].PostingDate, no)));
            foreach (var sale in sales)
            {
                decision = decision.AndSave(InventoryM2Streams.CogsAdjustment(company, no, sale.N), sale);
            }

            foreach (var entry in entries)
            {
                decision = decision.AndPost(entry);
            }

            decision = work.Records(decision, batchDate);
            return more is null ? decision : more(decision);
        });
    }

    private static TypedError UpToDate(string item, string location) => new(
        InventoryErrors.CostUpToDate,
        $"The cost of {item} at {location} is up to date.",
        "itemNo",
        "cost-pending",
        args: ErrorArgs.Of(("item", item), ("location", location)));

    /// <summary>The CA entry's date: <see cref="PeriodCalendar.EntryDate"/> for <c>cost.adjust</c>.</summary>
    internal static DateOnly? EntryDate(PeriodCalendar? calendar, DateOnly date) =>
        PeriodCalendar.EntryDate(calendar, date, InventoryRules.Name<AdjustCost>());

    private static bool Exists(CompanyId company, string item, string location, long version, CountingReads reads) =>
        reads.Use<StockMovementRow, bool>(InventoryStreams.Movement(company, item, location, version), r => r is not null);

    /// <summary>The source of the movement's first cross-stream <c>follows</c> line that is not costed yet, or null.</summary>
    private static StockLineRef? PendingSource(CompanyId company, string item, string location, StockMovementRow row, CountingReads reads)
    {
        foreach (var line in row.Lines)
        {
            if (line.Valuation == StockValuation.Follows && line.Paired is { } source && !SameStream(source, item, location)
                && reads.Get<CostMovementRow>(InventoryStreams.CostMovement(company, source.ItemNo, source.LocationCode, source.Version, source.Line)) is null)
            {
                return source;
            }
        }

        return null;
    }

    internal static bool SameStream(StockLineRef line, string item, string location) => line.ItemNo == item && line.LocationCode == location;

    private static TypedError VersionInvalid(string item, string location, long version) => new(
        InventoryErrors.CostVersionInvalid,
        string.Create(CultureInfo.InvariantCulture, $"Stock movement {version} of {item} at {location} does not exist."),
        "toVersion",
        "version-exists",
        Suggest(item, location),
        ErrorArgs.Of(("item", item), ("location", location), ("version", Text(version))));

    internal static SuggestedCommand Suggest(string item, string location) =>
        new(InventoryRules.Name<AdjustCost>(), $"Send cost.adjust with only item {item} and location {location}, without versions or notices (itemNo {item}, locationCode {location}).");

    private static string Text(long value) => value.ToString(CultureInfo.InvariantCulture);

    /// <summary>One line of the CA entry before it has its number: an inventory line or a group of offsets.</summary>
    private sealed record Posting(string Account, decimal Amount, Dimensions Dimensions, PartyRef? Party, StockRef? Stock, string Name)
    {
        public CostObjectRef? CostObject { get; init; }

        /// <summary>The date of the sale a forwarded cost of goods sold line adjusts, or null.</summary>
        public DateOnly? SaleDate { get; init; }

        /// <summary>The shipment (the take's document) a forwarded cost of goods sold line adjusts, or null.</summary>
        public string? SaleDocumentNo { get; init; }

        /// <summary>
        /// True when the line adjusts a sale of a period before <paramref name="entryDate"/>'s: the company's accounting
        /// period (review minor), or the calendar month when the company has no period at the entry date.
        /// </summary>
        public bool Earlier(DateOnly entryDate, PeriodCalendar? calendar) =>
            SaleDate is { } sale
            && (calendar?.Find(entryDate) is { } period
                ? sale < period.Start
                : sale.Year < entryDate.Year || (sale.Year == entryDate.Year && sale.Month < entryDate.Month));

        /// <summary>The journal line; a forwarded share of a sale of an earlier month is flagged <c>earlierSale</c> (MF185).</summary>
        public JournalLine Line(string no, Currency currency, DateOnly entryDate, PeriodCalendar? calendar) =>
            new(Account, new Money(Amount, currency), Dimensions, Description: $"{no} {Name}", Party: Party, Stock: Stock, CostObject: CostObject,
                EarlierSale: Earlier(entryDate, calendar));
    }

    /// <summary>A layer while a batch works on it.</summary>
    private sealed class Layer(CostLayer layer)
    {
        public CostLayer Opened { get; } = layer;

        public decimal QuantityLeft { get; set; } = layer.QuantityLeft;

        public decimal ValueLeft { get; set; } = layer.ValueLeft;
    }

    /// <summary>What a line got when it was costed.</summary>
    private sealed record CostedLine(decimal Actual, IReadOnlyList<CostTake> Takes, decimal? Share, decimal Late, decimal PoolLate, decimal? OnHand);

    /// <summary>Where a line's change of actual cost posts: the paired stream's inventory, nowhere, or an offset account.</summary>
    private sealed record Route(StockStreamRef? Cross, bool Skip, string? Account, Dimensions Dimensions, PartyRef? Party, CostObjectRef? CostObject);

    /// <summary>
    /// The batch at work: the pool or layers, the costed lines and the adjustments by offset (part B), and the layer, take
    /// and cost-line rows, the shares forwarded and the notices sent (part C, docs/specs/manufacturing.md "Costing part C").
    /// </summary>
    private sealed class CostWork
    {
        private readonly CompanyId _company;
        private readonly CountingReads _reads;
        private readonly CostingOptions _options;
        private readonly ItemState _item;
        private readonly string _location;
        private readonly bool _average;
        private readonly bool _specific;
        private readonly Currency _currency;
        private readonly List<Layer> _layers;
        private readonly List<CostAppliedLine> _lines = [];
        private readonly List<CostLayer> _opened = [];
        private readonly List<StockStreamRef> _dependants = [];
        private readonly Dictionary<(long Version, int Line), CostAppliedLine> _costed = [];
        private readonly Dictionary<long, StockMovementRow> _rows = [];
        private readonly List<(StockStreamRef Stock, decimal Amount)> _inventory = [];
        private readonly List<(string? Account, Dimensions Dimensions, PartyRef? Party, CostObjectRef? CostObject, decimal Amount)> _offsets = [];
        private readonly Dictionary<(string Target, DateOnly Date), List<CostNoticeLine>> _notices = [];
        private readonly List<(string Target, DateOnly Date)> _noticeOrder = [];
        private readonly Dictionary<(long Version, int Line), (decimal Quantity, decimal Actual, decimal? Share)> _followed = [];
        private readonly Dictionary<(long Version, int Line), CostLayerState?> _layerRows = [];
        private readonly HashSet<(long Version, int Line)> _layersChanged = [];
        private readonly Dictionary<(long Version, int Line, int N), CostTakeState> _takeRows = [];
        private readonly Dictionary<(long Version, int Line), CostLineState?> _costLines = [];
        private readonly HashSet<(long Version, int Line)> _costLinesChanged = [];
        private readonly Dictionary<StockLineRef, CostLineState> _crossFollowed = [];
        private readonly List<(long Version, int Line, DateOnly Date)> _queue = [];
        private readonly List<(DateOnly Date, Posting Posting)> _forwarded = [];
        private readonly List<CostForwarding> _pending = [];
        private readonly Dictionary<(long Version, int Line), string> _notes = [];
        private readonly List<CostForwardedShare> _shares = [];
        private readonly HashSet<string> _notified = new(StringComparer.Ordinal);
        private InventoryPostingSetupState? _setup;
        private readonly SortedList<(long Version, int Line), CostForwarding> _passes = [];

        /// <summary>An average stream's late costs on receipts of its own that are not shared out yet, oldest first (#943).</summary>
        private readonly List<CostForwarding> _charges = [];
        private readonly long _position;
        private readonly decimal _lateBefore;
        private readonly long? _backListedBefore;
        private readonly List<CostForwarding> _earlier = [];
        private readonly List<CostTake> _layerValues = [];
        private int _linesLeft = MaxBatchLines;
        private bool _changeRead;
        private (long Version, bool AtFifo)? _change;
        private long? _changedTo;
        private long? _backListedFrom;
        private decimal _poolQuantity;

        /// <summary>The pool's base value: from the movements only.</summary>
        private decimal _poolValue;

        /// <summary>The pool's late part: from notices (#923).</summary>
        private decimal _late;
        private bool? _cycleMember;
        private decimal _share;
        private decimal _revaluation;
        private decimal _poolRevaluation;
        private DateOnly _date;

        /// <summary>The rows the batch writes and has not read: with what it read, the names it touches.</summary>
        private int _unread;
        private int _takesLeft;
        private int _mostNames;

        public CostWork(CompanyId company, ItemState item, string location, CostState? state, Currency currency, CountingReads reads, CostingOptions options)
        {
            _company = company;
            _reads = reads;
            _options = options;
            _item = item;
            _location = location;
            _average = item.CostingMethod == CostingMethod.Average;
            _specific = item.CostingMethod == CostingMethod.Specific;
            _currency = currency;
            _layers = [.. (state?.Layers ?? []).Select(l => new Layer(l))];
            _poolQuantity = state?.PoolQuantity ?? 0m;
            _late = _lateBefore = state?.PoolLate ?? 0m;
            _poolValue = (state?.PoolValue ?? 0m) - _late;
            _backListedFrom = _backListedBefore = state?.BackListedFrom;
            _position = state?.Position ?? 0;

            // What waits stays in the state until a batch passes it on; one given by hand may come first (#976).
            foreach (var waiting in state?.Forwarding ?? [])
            {
                if (waiting.Sharing is not null)
                {
                    _charges.Add(waiting);
                }
                else if (waiting.Earlier is not null)
                {
                    _earlier.Add(waiting);
                }
                else if (_average || waiting.Origin is not null)
                {
                    Pass(waiting);
                }
                else
                {
                    _pending.Add(waiting);
                    if (waiting.Note is { } note)
                    {
                        _notes[(waiting.Version, waiting.Line)] = note;
                    }
                }
            }

            foreach (var followed in state?.Followed ?? [])
            {
                _followed[(followed.Version, followed.Line)] = (followed.Quantity, followed.Actual, followed.Share);
            }
        }

        public int LineCount => _lines.Count;

        /// <summary>The names the batch has touched so far.</summary>
        private int Names => _reads.Count + _unread;

        /// <summary>The names left for costing when so many further lines, with one layer each, are costed. The others are for passing late costs on.</summary>
        private int NamesLeft(int lines) => CommandPlan.DefaultMaxPlanFootprint - MinForwardNames - 100 - Names - (lines * NamesPerLine);

        /// <summary>False when so many further lines, with one layer each, could leave no room to pass late costs on.</summary>
        public bool HasRoomFor(int lines) => NamesLeft(lines) >= 0;

        /// <summary>
        /// False when costing a further movement could leave no room to pass late costs on, its layers counted too (#1020). For goods that come back it
        /// looks up the line they were taken with. It reads only what costing the movement reads as well, and only while there is room for that.
        /// </summary>
        public bool HasRoomFor(StockMovementRow row)
        {
            // A late cost goes on to a whole line before the batch can stop, and each return of the line's goods needs three names.
            if (!HasRoomFor(row.Lines.Count) || (Names > ForwardFootprint && row.Lines.Any(l => l.Valuation == StockValuation.Revalue)))
            {
                return false;
            }

            var left = NamesLeft(row.Lines.Count) - NamesForLeaving(row);
            foreach (var line in row.Lines)
            {
                // A standard item's goods come back at the standard, whatever they left with.
                if (left >= 0 && _item.CostingMethod != CostingMethod.Standard && line is { Valuation: StockValuation.Follows, Paired: { } source } && SameStream(source, _item.No, _location))
                {
                    left -= NamesForComingBack(source, left);
                }
            }

            return left >= 0;
        }

        /// <summary>
        /// The names that goods which come back need at most besides those of one layer: for every layer they were taken from its row and the take's, which
        /// is found by halving (<see cref="ForwardedTo"/>); with a late cost also the other movements that brought goods of the line back (<see cref="Split"/>).
        /// </summary>
        private int NamesForComingBack(StockLineRef source, int left)
        {
            var takes = CostOf(source).Takes;
            var names = Math.Max(takes.Count - 1, 0) * NamesPerLayer;
            if (names > left)
            {
                return names;
            }

            var late = LateOf(source) != 0m;
            foreach (var take in takes)
            {
                if (LayerRow(take.LayerVersion, take.LayerLine) is { Takes: > 0 } layer && (layer.Revaluation != 0m || layer.Cursor != 0))
                {
                    late = true;
                    names += int.Log2(layer.Takes);
                }
            }

            return late ? names + (CostLine(source.Version, source.Line)?.Followers.Count(f => !SameStream(f, _item.No, _location) || !_rows.ContainsKey(f.Version)) ?? 0) : names;
        }

        /// <summary>
        /// The names that the layers of the goods leaving with a movement need at most, besides one layer for each of its lines. The goods leave the
        /// oldest layers. The lines of an item with lots or serial numbers name them: then it can be the smallest layers, and the movement that opened
        /// a layer is read for each that is open (<see cref="Matches"/>).
        /// </summary>
        private int NamesForLeaving(StockMovementRow row)
        {
            var left = row.Lines.Sum(l => Math.Max(-l.Quantity, 0m));
            if (left == 0m)
            {
                return 0;
            }

            var names = _specific ? _layers.Select(l => l.Opened.Version).Distinct().Count(v => !_rows.ContainsKey(v)) : 0;
            foreach (var layer in _specific ? _layers.OrderBy(l => l.QuantityLeft) : _layers.AsEnumerable())
            {
                if (left <= 0m)
                {
                    break;
                }

                left -= layer.QuantityLeft;
                names += NamesPerLayer;
            }

            return names;
        }

        public string ItemNo => _item.No;

        public bool HasForwarded => _forwarded.Count > 0;

        /// <summary>A late cost for goods of before the change of the costing method is not shared to its end yet (#932).</summary>
        public bool SharesEarlier => _earlier.Count > 0;

        private StockStreamRef Self => new(_item.No, _location);

        private string Target => InventoryM2Streams.StockTarget(_item.No, _location);

        // --- part B: movements ---------------------------------------------------------------------------------------

        public void Cost(StockMovementRow row)
        {
            _rows[row.Version] = row;
            _date = row.PostingDate;
            if (_average && _passes.Count > 0 && _lines.Count == 0)
            {
                // Given by hand while a pass is not done: the late part it works out reaches these lines too.
                Pass(new CostForwarding(row.Version, 1, _date));
            }

            if (_average)
            {
                // From here on every line that undoes another is listed with it (CostState.BackListedFrom).
                _backListedFrom ??= row.Version;
            }

            for (var i = 0; i < row.Lines.Count; i++)
            {
                var lineNo = i + 1;
                var line = row.Lines[i];
                var quantity = Math.Abs(line.Quantity);
                var provisional = line.Valuation == StockValuation.Revalue ? line.Value : Math.Abs(line.Value);
                var takes = new List<CostTake>();
                CostFollowed? follow = null;
                decimal? brought = null;
                decimal actual, adjustment, late = 0m, closedLate = 0m;
                if (_item.CostingMethod == CostingMethod.Standard)
                {
                    // A standard item's line was valued at the rule when it posted; costing confirms it and adjusts nothing
                    // (docs/specs/manufacturing.md, MF47).
                    Costed(new CostAppliedLine(row.Version, lineNo, line.Valuation, line.Quantity, provisional, provisional, 0m, takes, row.DocumentNo, null));
                    continue;
                }

                var self = new StockLineRef(_item.No, _location, row.Version, lineNo);
                switch (line.Valuation)
                {
                    case StockValuation.Stated:
                        actual = provisional;
                        Add(row, lineNo, quantity, actual);
                        adjustment = 0m;
                        break;

                    case StockValuation.Outbound:
                    case StockValuation.Fixed:
                        late = TakeLate(line, quantity, _poolQuantity, _late);
                        actual = Take(line, quantity, provisional, takes, self) + (Cross(line) is null ? late : 0m);
                        _late -= late;
                        adjustment = provisional - actual;
                        follow = GiveBack(line, quantity, self);
                        break;

                    case StockValuation.Follows when SameStream(line.Paired!, _item.No, _location):
                        // What was forwarded to the goods after they were taken comes back with them, apart from their base cost
                        // (costing.md, erratum of 22 Dec 2026, #911).
                        AddFollower(line.Paired!, self);
                        (var baseCost, var share, follow) = Follow(line.Paired!, self, quantity);
                        late = LateBroughtBack(line.Paired!, self);
                        share += late;
                        Add(row, lineNo, quantity, baseCost, share, late);
                        brought = share;
                        actual = baseCost + share;
                        adjustment = actual - provisional;
                        break;

                    case StockValuation.Follows:
                        (actual, late) = CrossActual(line.Paired!, self);
                        Add(row, lineNo, quantity, actual, late, late);
                        actual += late;
                        if (_average && row.Kind == StockMovementKind.Reversal && BringsBack(line) is { } transferred)
                        {
                            AddFollower(transferred, self);
                        }

                        adjustment = actual - provisional;
                        break;

                    case StockValuation.Revalue:
                        actual = Revalue(row, line, provisional, takes, self);
                        adjustment = actual - provisional;
                        break;

                    case StockValuation.MethodChange:
                        actual = line.Value;
                        provisional = line.Value;
                        closedLate = _late;
                        ChangeMethod(row, lineNo, line.Value);
                        adjustment = 0m;
                        break;

                    default:
                        actual = 0m;
                        provisional = 0m;
                        adjustment = 0m;
                        break;
                }

                var after = line.Valuation == StockValuation.MethodChange && !_average ? closedLate : _late;
                Costed(new CostAppliedLine(row.Version, lineNo, line.Valuation, line.Quantity, provisional, actual, adjustment, takes, row.DocumentNo, follow)
                {
                    Share = brought,
                    Late = late == 0m ? null : late,
                    PoolLate = after == 0m ? null : after,
                    OnHand = _average ? _poolQuantity : null,
                });
                if (!_average && line.Valuation is StockValuation.Stated or StockValuation.Outbound or StockValuation.Fixed or StockValuation.Follows
                    || (!_average && line.Valuation == StockValuation.MethodChange && _layerRows.ContainsKey((row.Version, lineNo))))
                {
                    SetLine(row.Version, lineNo, actual);
                }

                if (_average && line.Valuation == StockValuation.Fixed && ReversesFollows(line))
                {
                    OffsetReturnReversal(line, quantity, late, provisional, actual, self);
                    continue;
                }

                if (ReversesEarlierReturn(line))
                {
                    OffsetEarlierReturnReversal(line, quantity, _share, provisional, actual);
                    continue;
                }

                Offset(line, row.Version, lineNo, adjustment, brought ?? 0m);
                if (_average && line.Valuation == StockValuation.Fixed && line.CostObject is not null && line.Paired is { } named && SameStream(named, _item.No, _location)
                    && Line(named) is { Valuation: StockValuation.Stated })
                {
                    // An output that is reversed: a notice that names the output still finds the line that took it out again.
                    AddFollower(named, self);
                }

                if (late != 0m && Cross(line) is not null && line.Valuation != StockValuation.Follows)
                {
                    // A transfer passes its late part on in a notice, never inside its base cost.
                    _poolRevaluation -= late;
                    Charge(self, line, RouteOf(line), late, _date, null);
                    var sent = CurrentLine(self);
                    _costLines[(self.Version, self.Line)] = sent with { Actual = sent.Actual with { Material = sent.Actual.Material + late } };
                    _costLinesChanged.Add((self.Version, self.Line));
                }
            }
        }

        /// <summary>
        /// The reversal of an average item's customer return gives the shipment's account what the return cost, its share of late
        /// costs included; only what goes beyond that, when its goods are the last in stock and take the whole value, is the item's
        /// adjustment account's (#929). The posting did the same with the values it knew: the return's to the one, the rest to the other.
        /// </summary>
        private void OffsetReturnReversal(StockMovementLine line, decimal quantity, decimal late, decimal provisional, decimal actual, StockLineRef self)
        {
            var returned = Line(line.Paired!)!;
            var beyond = Beyond(line, quantity, late);
            var cost = PartOf(OwnCost(line.Paired!, returned), quantity, Math.Abs(returned.Quantity)) + late - beyond;
            var posted = PartOf(Math.Abs(returned.Value), quantity, Math.Abs(returned.Quantity));
            var route = RouteOf(line);
            _inventory.Add((Self, provisional - actual));
            _offsets.Add((route.Account, route.Dimensions, route.Party, route.CostObject, cost - posted));
            _offsets.Add((null, Dimensions.None, null, null, actual - cost - (provisional - posted)));
            if (beyond != 0m)
            {
                _costLines[(self.Version, self.Line)] = CurrentLine(self) with { LateBeyond = beyond };
                _costLinesChanged.Add((self.Version, self.Line));
            }
        }

        /// <summary>
        /// The same for a return of before the item became FIFO (#932): its goods left with the layer of the change. The shipment's account
        /// gets what the return cost at the change and what the layer gave these units since, at most what they cost now.
        /// </summary>
        /// <param name="line">The reversal's line.</param>
        /// <param name="quantity">Its quantity.</param>
        /// <param name="since">The part of <paramref name="actual"/> that is later costs of the layers it took from.</param>
        /// <param name="provisional">What it was posted at.</param>
        /// <param name="actual">What it costs.</param>
        private void OffsetEarlierReturnReversal(StockMovementLine line, decimal quantity, decimal since, decimal provisional, decimal actual)
        {
            var returned = Line(line.Paired!)!;
            var known = CurrentLine(line.Paired!);
            var whole = Math.Abs(returned.Quantity);
            var atChange = PartOf(known.Actual.Total + (known.Later ?? 0m) - (known.SinceChange ?? 0m), quantity, whole);
            var cost = Math.Min(atChange + since, actual);
            var posted = PartOf(Math.Abs(returned.Value), quantity, whole);
            var route = RouteOf(line);
            _inventory.Add((Self, provisional - actual));
            _offsets.Add((route.Account, route.Dimensions, route.Party, route.CostObject, cost - posted));
            _offsets.Add((null, Dimensions.None, null, null, actual - cost - (provisional - posted)));
            if (since != 0m)
            {
                TookAgain(line, cost - atChange);
            }
        }

        /// <summary>True for the reversal of a customer's return of before the item became FIFO: the goods leave with a layer, for the shipment's account.</summary>
        private bool ReversesEarlierReturn(StockMovementLine line) =>
            !_average && line.Valuation == StockValuation.Fixed && line.CostObject is null && ReversesFollows(line) && LayerRow(line.Paired!.Version, line.Paired.Line) is null && IsEarlier(line.Paired);

        /// <summary>
        /// What a layer gave goods that a reversed return sent out again is noted on the shipment's line: a later return of them brings it back
        /// out of the shipment's account (<see cref="LateBroughtBack"/>).
        /// </summary>
        private void TookAgain(StockMovementLine line, decimal share)
        {
            var shipped = Line(line.Paired!)!.Paired!;
            var known = CurrentLine(shipped);
            _costLines[(shipped.Version, shipped.Line)] = known with { TookAgain = (known.TookAgain ?? 0m) + share };
            _costLinesChanged.Add((shipped.Version, shipped.Line));
        }

        private void Costed(CostAppliedLine line)
        {
            _costed[(line.Version, line.Line)] = line;
            _lines.Add(line);
            _unread++;
        }

        /// <summary>
        /// A costing method change line (manufacturing I-M6). Now FIFO: the pool and the line's value (the restatement)
        /// become one layer of the line, the pool 0. Now average (the change reversed): the layers left and the line's value
        /// become the pool, the layers' rows closed.
        /// </summary>
        private void ChangeMethod(StockMovementRow row, int line, decimal value)
        {
            if (!_average)
            {
                var quantity = _poolQuantity;
                var total = _poolValue + _late + value;
                _poolQuantity = 0m;
                _poolValue = 0m;
                _late = 0m;
                if (quantity != 0m || total != 0m)
                {
                    Add(row, line, quantity, total);
                }

                return;
            }

            foreach (var layer in _layers)
            {
                _poolQuantity += layer.QuantityLeft;
                _poolValue += layer.ValueLeft;
                if (LayerRow(layer.Opened.Version, layer.Opened.Line) is { } open)
                {
                    _layerRows[(layer.Opened.Version, layer.Opened.Line)] = open with { QuantityLeft = 0m, BaseLeft = 0m };
                    _layersChanged.Add((layer.Opened.Version, layer.Opened.Line));
                }
            }

            _layers.Clear();

            // The line before is the change this one reverses (nothing moved since): what of the late part went into the layer.
            _late = PoolLateOf(new StockLineRef(_item.No, _location, row.Version - 1, 1));
            _poolValue += value - _late;
        }

        /// <summary>
        /// A stated or follows line: a new layer with its row (FIFO and specific) or into the pool (average). The share of later
        /// costs that goods bring back is the layer's R, so its base is the same whenever that cost came (#911). On average
        /// <paramref name="late"/>, a part of the share, goes to the pool's late part and the rest to its base.
        /// </summary>
        private void Add(StockMovementRow row, int line, decimal quantity, decimal value, decimal share = 0m, decimal late = 0m)
        {
            if (_average)
            {
                _poolQuantity += quantity;
                _late += late;
                _poolValue += value + share - late;
                return;
            }

            var layer = new CostLayer(row.Version, line, row.PostingDate, row.DocumentNo, quantity, value, quantity, value);
            _opened.Add(layer);
            _layers.Add(new Layer(layer));
            _layerRows[(row.Version, line)] = new CostLayerState(_item.No, _location, row.Version, line, quantity, value, quantity, value, share, share, 0, 0m, 0);
            _layersChanged.Add((row.Version, line));
            _unread++;
        }

        /// <summary>
        /// An outbound or fixed line's actual cost: the pool rule (average), or the takes from the layers with each take's
        /// share of its layer's R (FIFO: a fixed line first from its own layer; specific: first from the layers of the lot or
        /// serials it names).
        /// </summary>
        private decimal Take(StockMovementLine line, decimal quantity, decimal provisional, List<CostTake> takes, StockLineRef self)
        {
            var own = line.Valuation == StockValuation.Fixed && line.Paired is { } p && SameStream(p, _item.No, _location) ? p : null;
            if (_average)
            {
                decimal actual;
                if (quantity == _poolQuantity)
                {
                    actual = _poolValue;
                }
                else if (own is not null)
                {
                    // A fixed line keeps its own value, capped at the pool (costing C2; #139 review B1: a partial return of
                    // a receipt line takes its share, not the whole line's cost). Reversing a follows line (a customer's
                    // return, a transfer-in) takes out what that line cost and what later costs gave its goods (#911).
                    actual = Math.Min(
                        Line(own) is { Valuation: StockValuation.Follows } inbound ? PartOf(OwnCost(own, inbound), quantity, Math.Abs(inbound.Quantity)) : provisional,
                        _poolValue);
                }
                else if (_poolQuantity <= 0)
                {
                    // A bug guard, as the FIFO one below: the stock stream let more out than the pool holds.
                    throw new InvalidOperationException(FormattableString.Invariant($"{_item.No}/{_location}: the cost pool holds {_poolQuantity}, so {quantity} cannot be valued; the stock stream holds more than its pool."));
                }
                else
                {
                    actual = InventoryRules.Round(_poolValue * quantity / _poolQuantity, _currency);
                }

                _poolQuantity -= quantity;
                _poolValue -= actual;
                return actual;
            }

            _share = 0m;
            var need = quantity;
            if (own is not null && _layers.FirstOrDefault(l => l.Opened.Version == own.Version && l.Opened.Line == own.Line) is { } ownLayer)
            {
                need -= TakeFrom(ownLayer, Math.Min(need, ownLayer.QuantityLeft), takes, self);
            }

            if (_specific && (line.Lot is not null || line.Serials is { Count: > 0 }))
            {
                foreach (var layer in _layers.Where(l => Matches(l, line)).ToList())
                {
                    if (need <= 0)
                    {
                        break;
                    }

                    need -= TakeFrom(layer, Math.Min(need, layer.QuantityLeft), takes, self);
                }
            }

            while (need > 0)
            {
                var oldest = _layers.FirstOrDefault()
                    ?? throw new InvalidOperationException(FormattableString.Invariant($"{_item.No}/{_location}: no cost layer is left for {need}; the stock stream holds more than its layers."));
                need -= TakeFrom(oldest, Math.Min(need, oldest.QuantityLeft), takes, self);
            }

            return takes.Sum(t => t.Value) + _share;
        }

        /// <summary>
        /// What the goods of an average <c>follows</c> line cost now without their late part (<see cref="LateOf"/>). A customer
        /// return's share of later costs is noted beside its actual cost (<see cref="NoteLater"/>).
        /// </summary>
        private decimal OwnCost(StockLineRef own, StockMovementLine inbound)
        {
            var row = CurrentLine(own);
            return row.Actual.Total - LateOf(own) + (SameStream(inbound.Paired!, _item.No, _location) ? row.Later ?? 0m : 0m);
        }

        /// <summary>True when a specific item's layer holds the lot or one of the serials the outbound line names.</summary>
        private bool Matches(Layer layer, StockMovementLine line)
        {
            var opened = Line(new StockLineRef(_item.No, _location, layer.Opened.Version, layer.Opened.Line));
            if (opened is null)
            {
                return false;
            }

            return line.Serials is { Count: > 0 } serials
                ? opened.Serials is { } held && held.Intersect(serials, StringComparer.Ordinal).Any()
                : opened.Lot == line.Lot;
        }

        /// <summary>
        /// The partial-take rule, round(left value × taken / left quantity), the take that empties a layer getting what is
        /// left; and part C: the take's row and its share of R, round(R × T_j / in) − round(R × T_{j−1} / in).
        /// </summary>
        private decimal TakeFrom(Layer layer, decimal taken, List<CostTake> takes, StockLineRef self)
        {
            var value = taken == layer.QuantityLeft ? layer.ValueLeft : InventoryRules.Round(layer.ValueLeft * taken / layer.QuantityLeft, _currency);
            layer.QuantityLeft -= taken;
            layer.ValueLeft -= value;
            takes.Add(new CostTake(layer.Opened.Version, layer.Opened.Line, taken, value));
            if (layer.QuantityLeft == 0)
            {
                _layers.Remove(layer);
            }

            var key = (layer.Opened.Version, layer.Opened.Line);
            if (LayerRow(key.Version, key.Line) is { } row)
            {
                var n = row.Takes + 1;
                var cumulative = row.QuantityTaken + taken;
                var share = Share(row.Revaluation, cumulative, row.QuantityIn) - Share(row.Revaluation, row.QuantityTaken, row.QuantityIn);
                _takeRows[(key.Version, key.Line, n)] = new CostTakeState(_item.No, _location, key.Version, key.Line, n, self, taken, cumulative, value, share);
                _layerRows[key] = row with
                {
                    QuantityLeft = row.QuantityLeft - taken,
                    BaseLeft = row.BaseLeft - value,
                    Takes = n,
                    QuantityTaken = cumulative,
                    RevaluationLeft = row.Revaluation - Share(row.Revaluation, cumulative, row.QuantityIn),
                };
                _layersChanged.Add(key);
                _unread++;
                _share += share;
            }

            return taken;
        }

        private decimal Share(decimal revaluation, decimal taken, decimal quantityIn) =>
            quantityIn == 0m ? 0m : InventoryRules.Round(revaluation * taken / quantityIn, _currency);

        /// <summary>
        /// A revalue line's actual share: average, or a row without D (written before part B), its provisional share
        /// (adjustment 0); FIFO, round(D × left / in) of the named layer of this stream, never below −(left value), added
        /// to that layer (0 when the layer is gone).
        /// </summary>
        private decimal Revalue(StockMovementRow movement, StockMovementLine line, decimal provisional, List<CostTake> takes, StockLineRef self)
        {
            // Rule 2 forwards the consumed share on every method; a landed-cost charge on FIFO or specific always revalues
            // its layer (part C), on average under rule 1 it keeps the on-hand share only, as a price difference does.
            if (line.Difference is { } d && line.Paired is { } receipt && SameStream(receipt, _item.No, _location))
            {
                var rule = line.Rule ?? movement.Rule;
                var landed = line.LandedCost || movement.Kind == StockMovementKind.LandedCost;
                // A cycle member's rows are never forwarded (M3b, decision 59): the cycle settlement takes the whole amount.
                if (_average && rule == 2 && !IsCycleMember())
                {
                    // The pool gets all of it, and gives what left its share of it afterwards (ShareCharges).
                    _poolValue += d;
                    _charges.Add(new CostForwarding(self.Version, self.Line, movement.PostingDate) { Sharing = new CostSharing(receipt.Version + 1, 1, 0m) { Others = new CostOtherGoods(0m) } });
                    return d;
                }

                if (!_average && LayerRow(receipt.Version, receipt.Line) is null && IsEarlier(receipt))
                {
                    return RevalueEarlier(movement, line, receipt, rule == 2 ? d : provisional, self);
                }

                if (!_average && (landed || rule == 2))
                {
                    return RevalueLayer(movement, line, receipt, d);
                }
            }

            if (_average)
            {
                _poolValue += provisional;
                return provisional;
            }

            var layer = line.Paired is { } paired && SameStream(paired, _item.No, _location)
                ? _layers.FirstOrDefault(l => l.Opened.Version == paired.Version && l.Opened.Line == paired.Line)
                : null;
            decimal share;
            if (line.Difference is not { } difference)
            {
                // No D on the row: the provisional share stands (adjustment 0), kept in its layer while the layer is open.
                if (layer is null)
                {
                    return provisional;
                }

                share = provisional;
            }
            else
            {
                if (layer is null)
                {
                    // The named layer is gone (or names another stream, a bug guard): nothing is left to revalue.
                    return 0m;
                }

                share = Math.Max(InventoryRules.Round(difference * layer.QuantityLeft / layer.Opened.QuantityIn, _currency), -layer.ValueLeft);
            }

            layer.ValueLeft += share;
            takes.Add(new CostTake(layer.Opened.Version, layer.Opened.Line, 0m, share));
            if (LayerRow(layer.Opened.Version, layer.Opened.Line) is { } row)
            {
                _layerRows[(layer.Opened.Version, layer.Opened.Line)] = row with { BaseLeft = row.BaseLeft + share };
                _layersChanged.Add((layer.Opened.Version, layer.Opened.Line));
            }

            return line.Difference is null ? provisional : share;
        }

        /// <summary>
        /// A landed-cost or rule-2 line on FIFO or specific (decision 64, MF123, MF134): the whole D is R of the receipt's
        /// layer, forwarded to its takes like a notice; the line's actual is D (its adjustment D − provisional posts against
        /// the price-difference account). The fold adds a revalue line without takes to the pool, so the pool gives it back.
        /// </summary>
        private decimal RevalueLayer(StockMovementRow row, StockMovementLine charge, StockLineRef receipt, decimal difference)
        {
            if (LayerRow(receipt.Version, receipt.Line) is not { } layer)
            {
                return 0m;
            }

            _layerRows[(receipt.Version, receipt.Line)] = layer with { Revaluation = layer.Revaluation + difference, Cursor = 1 };
            _layersChanged.Add((receipt.Version, receipt.Line));
            _notes[(receipt.Version, receipt.Line)] = Source(row, charge, receipt);
            _poolRevaluation -= difference;
            AddToLine(receipt.Version, receipt.Line, difference);
            Enqueue(receipt.Version, receipt.Line, row.PostingDate);
            return difference;
        }

        /// <summary>What revalued a receipt (explain, MF125): the document, its kind and the receipt's document and lot.</summary>
        private string Source(StockMovementRow row, StockMovementLine charge, StockLineRef receipt)
        {
            var kind = charge.LandedCost || row.Kind == StockMovementKind.LandedCost ? "landed cost" : "price difference";
            var lot = Line(receipt)?.Lot is { } l ? " lot " + l : "";
            return $"{row.DocumentNo} {kind} on {Row(receipt)?.DocumentNo ?? "?"}{lot}";
        }

        /// <summary>
        /// The chain of what revalued a layer, one more hop: the take that carries its share on (explain, MF125, erratum
        /// E27); the oldest hops are dropped past <see cref="CostNotes.MaxLength"/>.
        /// </summary>
        private static string? Hop(string? note, string? takeDocumentNo, StockLineRef take) =>
            note is null ? null : CostNotes.Chain(note, $"taken by {takeDocumentNo ?? "?"} ({take.ItemNo} at {take.LocationCode})");

        /// <summary>
        /// Shares the average stream's late costs on receipts of its own out, one after another, until all are done (true) or the batch is
        /// <see cref="Full"/> (false): the rest waits in the state for the next batch, and with it every later movement (#943).
        /// </summary>
        public bool ShareCharges()
        {
            if (_charges.Count > 0)
            {
                StartPassingOn();
            }

            while (_charges.Count > 0)
            {
                var row = Row(new StockLineRef(_item.No, _location, _charges[0].Version, 1))!;
                if (ShareOut(row, row.Lines[_charges[0].Line - 1], _charges[0].Sharing!) is { } rest)
                {
                    _charges[0] = _charges[0] with { Sharing = rest };
                    return false;
                }

                _charges.RemoveAt(0);
            }

            return true;
        }

        /// <summary>
        /// A landed-cost or rule-2 line on average (MF117, MF279, E29): the receipt's units are a virtual layer of q_r; the
        /// stream's outbound and fixed lines after it, oldest first and cumulative up to q_r, are its takes, each forwarded
        /// round(D × T_j / q_r) − round(D × T_{j−1} / q_r) out of the pool; the rest stays there. What was brought back counts net, so a
        /// cancelled sale gets no share (review minor 6), nor does a transfer that was reversed (#911). Goods a customer returned are in
        /// the pool with their share, which is noted on the return's line, so that they take it along when the return is reversed (#911):
        /// they come after everything that left. A reversed transfer or return is no take, but it can have taken units of the receipt when
        /// the location's other goods were too few (<see cref="TakenOfReceipt"/>, #1069). Null when it is done, or where it goes on.
        /// </summary>
        private CostSharing? ShareOut(StockMovementRow row, StockMovementLine charge, CostSharing at)
        {
            var (receipt, difference) = (charge.Paired!, charge.Difference!.Value);
            var received = Math.Abs(Line(receipt)?.Quantity ?? 0m);
            while (at.Version < row.Version && at.Quantity < received)
            {
                if (at.Listing is { } next)
                {
                    if (ListBack(receipt.Version + 1, next) is { } more)
                    {
                        return at with { Listing = more };
                    }

                    at = at with { Listing = null };
                }

                if (Row(new StockLineRef(_item.No, _location, at.Version, 1)) is not { } movement || at.Line > movement.Lines.Count)
                {
                    at = at with { Version = at.Version + 1, Line = 1 };
                    ReadAhead(at.Version);
                    continue;
                }

                if (Full)
                {
                    return at;
                }

                var self = new StockLineRef(_item.No, _location, at.Version, at.Line);
                var line = movement.Lines[at.Line - 1];
                if (IsTake(line))
                {
                    var undone = CostLine(self.Version, self.Line)?.Followers ?? [];
                    if (at.Version < _backListedFrom && MayBeUndone(movement, undone))
                    {
                        at = at with { Listing = receipt.Version + 1 };
                        continue;
                    }

                    var returned = StillBack(undone).Where(f => Row(f)?.Kind == StockMovementKind.SalesReturn).ToArray();
                    if (at.Returned)
                    {
                        foreach (var back in returned)
                        {
                            var quantity = Math.Min(received, at.Quantity + Math.Abs(Line(back)!.Quantity));
                            if (Share(difference, quantity, received) - Share(difference, at.Quantity, received) is var noted and not 0m)
                            {
                                NoteLater(back, noted);
                            }

                            at = at with { Quantity = quantity };
                        }
                    }
                    else
                    {
                        at = GiveShare(row, charge, at, movement, self, Math.Max(Net(Math.Abs(line.Quantity), undone), 0m))
                            with { ReturnedFrom = at.ReturnedFrom ?? (returned.Length > 0 ? at.Version : null) };
                    }
                }
                else if (!at.Returned && at.Others is { } others)
                {
                    (others, var taken) = TakenOfReceipt(receipt, row.Version, others, self, line);
                    at = at with { Others = others };
                    if (others.Search is not null)
                    {
                        return at;
                    }

                    if (taken > 0m && Cross(line) is null)
                    {
                        // A customer's return that is reversed: beyond its own goods, so for the item's adjustment account, not the shipment's (#929).
                        at = GiveShare(row, charge, at, movement, self, taken, new Route(null, false, null, Dimensions.None, null, null));
                    }
                    else if (taken > 0m && !CostedBeforeListing(self))
                    {
                        at = GiveShare(row, charge, at, movement, self, taken);
                    }
                }

                at = at with { Line = at.Line + 1 };
            }

            return !at.Returned && at.Quantity < received && at.ReturnedFrom is { } first
                ? ShareOut(row, charge, at with { Version = first, Line = 1, Returned = true, Others = null })
                : null;
        }

        /// <summary>Gives a line the share of so many units more, as far as the receipt has them, and says how far the late cost is shared out then.</summary>
        private CostSharing GiveShare(StockMovementRow row, StockMovementLine charge, CostSharing at, StockMovementRow movement, StockLineRef self, decimal units, Route? to = null)
        {
            var (receipt, difference) = (charge.Paired!, charge.Difference!.Value);
            var received = Math.Abs(Line(receipt)?.Quantity ?? 0m);
            var quantity = Math.Min(received, at.Quantity + units);
            _takesLeft--;
            if (Share(difference, quantity, received) - Share(difference, at.Quantity, received) is var share and not 0m)
            {
                var source = Source(row, charge, receipt);
                _shares.Add(new CostForwardedShare(receipt.Version, receipt.Line, Row(receipt)?.DocumentNo, self, movement.DocumentNo, movement.PostingDate, share, source));
                ForwardTake(self, 0m, share, movement.PostingDate > row.PostingDate ? movement.PostingDate : row.PostingDate, Hop(source, movement.DocumentNo, self), to);
                _poolValue -= share;
                _poolRevaluation -= share;
            }

            return at with { Quantity = quantity };
        }

        /// <summary>
        /// How many units of the receipt a line that is no take has taken (#1069): a reversed transfer or return takes the location's other goods
        /// first, those that came since the receipt and those that were there before it. The latter are looked up when they are needed: in books
        /// of before #923 by a search up to version <paramref name="last"/>, and when the batch has no line left for it, the line comes again in the
        /// next one (<see cref="CostOtherGoods.Search"/>).
        /// </summary>
        private (CostOtherGoods Others, decimal Units) TakenOfReceipt(StockLineRef receipt, long last, CostOtherGoods others, StockLineRef self, StockMovementLine line)
        {
            var since = others.Since + ChangeOfOthers(receipt, self, line);
            if (since >= 0m || line.Quantity > 0m)
            {
                return (others with { Since = since }, 0m);
            }

            var search = others.Search;
            if ((others.Before ?? BeforeReceipt(receipt, last, ref search)) is not { } before)
            {
                return (others with { Search = search }, 0m);
            }

            var left = before + since;
            var taken = Math.Clamp(-left, 0m, -line.Quantity);
            return (new CostOtherGoods(0m) { Before = left + taken }, taken);
        }

        /// <summary>
        /// What a line that is no take (<see cref="IsTake"/>) changes in the location's goods that are not the receipt's: goods in add to them, a
        /// reversed transfer or return takes from them. 0 for what brings back goods that left after the receipt, and for what takes them out
        /// again: those count with their take, net. With a change that opened at the FIFO value goods that came later leave after the receipt's,
        /// so of them only those count that were sent back before the change.
        /// </summary>
        private decimal ChangeOfOthers(StockLineRef receipt, StockLineRef self, StockMovementLine line)
        {
            if (line.Valuation is not (StockValuation.Stated or StockValuation.Follows or StockValuation.Fixed))
            {
                return 0m;
            }

            if (Row(self)!.Kind != StockMovementKind.TransferIn && BringsBack(line) is { } source)
            {
                return source.Version < receipt.Version ? line.Quantity : 0m;
            }

            return line.Quantity < 0m || _average || !Change()!.Value.AtFifo ? line.Quantity : SentBackBeforeChange(self);
        }

        /// <summary>How many of the units a transfer brought were sent back before the change; 0 for any other goods in.</summary>
        private decimal SentBackBeforeChange(StockLineRef arrived) =>
            Line(arrived)!.Valuation != StockValuation.Follows ? 0m
                : -(CostLine(arrived.Version, arrived.Line)?.Followers ?? []).Where(f => SameStream(f, _item.No, _location) && f.Version < Change()!.Value.Version).Sum(f => Line(f)!.Quantity);

        /// <summary>
        /// Whether what a movement's lines take of the receipt can be told: when a reversal takes more than came in since, what was there
        /// before the receipt is needed. False when the search for it goes on in the next batch.
        /// </summary>
        private bool KnowsOthers(StockLineRef receipt, long last, StockMovementRow? movement, ref CostOtherGoods? others)
        {
            if (others is not { Before: null } || movement is null)
            {
                return true;
            }

            var (since, missing) = (others.Since, false);
            for (var i = 0; i < movement.Lines.Count && !missing; i++)
            {
                if (!IsTake(movement.Lines[i]))
                {
                    since += ChangeOfOthers(receipt, new StockLineRef(_item.No, _location, movement.Version, i + 1), movement.Lines[i]);
                    missing = since < 0m && movement.Lines[i].Quantity < 0m;
                }
            }

            if (!missing)
            {
                return true;
            }

            var search = others.Search;
            var before = BeforeReceipt(receipt, last, ref search);
            others = others with { Before = before, Search = search };
            return before is not null;
        }

        /// <summary>The quantity on hand just before a receipt, its movement's other lines included. Null when the search for it goes on in the next batch.</summary>
        private decimal? BeforeReceipt(StockLineRef receipt, long last, ref CostQuantitySearch? search)
        {
            var movement = Row(receipt)!;
            var received = Math.Abs(movement.Lines[receipt.Line - 1].Quantity);
            if (search is null && CostedRow(receipt with { Line = movement.Lines.Count }).OnHand is { } recorded)
            {
                return recorded - received;
            }

            var from = search ?? new CostQuantitySearch(receipt.Version + 1, 1, 0m);
            var onHand = OnHandBefore(ref from, last);
            search = onHand is null ? from : null;
            return onHand - received;
        }

        /// <summary>
        /// A transfer whose reversal was costed before #911: the line that brought its goods back is not listed with it, so nothing could tell the
        /// other location of a late cost.
        /// </summary>
        private bool CostedBeforeListing(StockLineRef reversal) =>
            CostedRow(reversal).OnHand is null && CostLine(reversal.Version, reversal.Line)?.Followers.Any(f => !SameStream(f, _item.No, _location)) != true;

        /// <summary>
        /// An outbound or fixed line that took goods of the receipts before it. One that reverses a return or a transfer-in takes those goods
        /// out at their own cost and is no take of a receipt: a reversed return's goods count as out with the shipment again.
        /// </summary>
        private bool IsTake(StockMovementLine line) =>
            line.Valuation is StockValuation.Outbound or StockValuation.Fixed && line.Quantity < 0m
            && !(line.Valuation == StockValuation.Fixed && line.Paired is { } own && Line(own) is { Valuation: StockValuation.Follows });

        /// <summary>
        /// Books of before #911 do not list a reversed transfer or a reversed return with the line it undoes; those lines are found among
        /// the later movements. So when a take may have been undone that way (<see cref="MayBeUndone"/>), the movements from
        /// <paramref name="next"/> up to <see cref="CostState.BackListedFrom"/> are looked through, and what they undo is listed. That
        /// version then moves down to <paramref name="first"/>, so no movement is read for this twice, and none costed since #911. Null
        /// when it is done, or the movement it goes on with.
        /// </summary>
        private long? ListBack(long first, long next)
        {
            for (; next < _backListedFrom; next++)
            {
                if (Full)
                {
                    return next;
                }

                ReadAhead(next);
                if (Row(new StockLineRef(_item.No, _location, next, 1)) is not { Kind: StockMovementKind.Reversal } movement)
                {
                    continue;
                }

                for (var i = 0; i < movement.Lines.Count; i++)
                {
                    var self = new StockLineRef(_item.No, _location, next, i + 1);
                    if (BringsBack(movement.Lines[i]) is { } source && CostLine(source.Version, source.Line)?.Followers.Contains(self) != true)
                    {
                        AddFollower(source, self);
                    }
                }
            }

            _backListedFrom = first;
            return null;
        }

        private decimal Net(decimal taken, IReadOnlyList<StockLineRef> undone) => taken - undone.Sum(f => Line(f)?.Quantity ?? 0m);

        /// <summary>
        /// Whether a line that is not listed with the take can have undone it: a transfer-out with nothing listed, or a shipment with
        /// a customer's return that is listed as still back and was costed before #911 (<see cref="CostAppliedLine.Share"/>).
        /// </summary>
        private bool MayBeUndone(StockMovementRow taken, IReadOnlyList<StockLineRef> undone) =>
            taken.Kind == StockMovementKind.TransferOut
                ? undone.Count == 0
                : StillBack(undone).Any(f => Row(f)?.Kind == StockMovementKind.SalesReturn && CostOf(f).Share is null);

        /// <summary>
        /// The outbound line of this stream whose goods the line brings back (a <c>follows</c> line; for a reversed transfer
        /// through the other location's two lines) or takes out again (a reversed customer return); null for every other line.
        /// </summary>
        private StockLineRef? BringsBack(StockMovementLine line)
        {
            if (line.Paired is not { } paired)
            {
                return null;
            }

            if (line.Valuation == StockValuation.Follows && SameStream(paired, _item.No, _location))
            {
                return paired;
            }

            var source = line.Valuation == StockValuation.Fixed ? paired
                : line.Valuation == StockValuation.Follows && Line(paired) is { Valuation: StockValuation.Fixed } back ? back.Paired
                : null;
            return source is not null && Line(source) is { Valuation: StockValuation.Follows, Paired: { } taken } && SameStream(taken, _item.No, _location) ? taken : null;
        }

        /// <summary>The cost of a line this one follows or reverses: from this batch, or from an earlier one (its cost movement row).</summary>
        private (decimal Actual, IReadOnlyList<CostTake> Takes, decimal? Share) CostOf(StockLineRef line)
        {
            var row = CostedRow(line);
            return (row.Actual, row.Takes, row.Share);
        }

        /// <summary>What a line got when it was costed: from this batch, or its cost movement row.</summary>
        private CostedLine CostedRow(StockLineRef line)
        {
            if (SameStream(line, _item.No, _location) && _costed.TryGetValue((line.Version, line.Line), out var costed))
            {
                return new CostedLine(costed.Actual, costed.Takes, costed.Share, costed.Late ?? 0m, costed.PoolLate ?? 0m, costed.OnHand);
            }

            var row = _reads.Get<CostMovementRow>(InventoryStreams.CostMovement(_company, line.ItemNo, line.LocationCode, line.Version, line.Line))
                ?? throw new InvalidOperationException(FormattableString.Invariant($"{line.ItemNo}/{line.LocationCode} v{line.Version}/{line.Line} is not costed."));
            return new CostedLine(row.Actual, row.Takes, row.Share, row.Late ?? 0m, row.PoolLate ?? 0m, row.OnHand);
        }

        private decimal Actual(StockLineRef line) => CostOf(line).Actual;

        /// <summary>round(value × part / whole); the whole value for all of it.</summary>
        private decimal PartOf(decimal value, decimal part, decimal whole) =>
            part >= whole || whole <= 0m ? value : InventoryRules.Round(value * part / whole, _currency);

        /// <summary>
        /// A cross-stream <c>follows</c> line's actual cost. Bringing back a transfer reversal (the source's line follows the
        /// destination's <c>fixed</c> reversal line) it reads that line's cost line, base + R (the spec: "a target's follows
        /// read it"), and joins its followers, so a later share of the reversal is forwarded to this line by a notice (review
        /// M2). Both batches read that cost line by version, so either the share is already in the actual read here or the
        /// source's batch sees this follower; never both. Every other cross-stream follows line takes its source's part B
        /// actual: a transfer-in hears later shares by a notice to its own coordinates. A late part (#923) that the reversal
        /// passed on is apart from the base: it is this line's late part, as if a notice had named it. So is what the reversal got of a
        /// late cost on a receipt there (#1069). A cycle member has no late part: what a notice gave its line stays in the base.
        /// </summary>
        private (decimal Base, decimal Late) CrossActual(StockLineRef source, StockLineRef self)
        {
            if (Line(source) is { Valuation: StockValuation.Fixed }
                && Current(source, _crossFollowed.GetValueOrDefault(source)
                    ?? _reads.Get<CostLineState>(InventoryM2Streams.CostLine(_company, source.ItemNo, source.LocationCode, source.Version, source.Line))) is { } costLine)
            {
                _crossFollowed[source] = costLine with { Followers = [.. costLine.Followers, self] };
                var late = !_average ? 0m : (costLine.Late ?? 0m) + (costLine.Later is { } given and not 0m && !IsCycleMember() ? given : 0m);
                return (costLine.Actual.Total - late, late);
            }

            return (Actual(source), 0m);
        }

        /// <summary>
        /// A same-stream <c>follows</c> line's cost (I7): its part of the followed line's not-yet-followed base cost,
        /// round(left × q / left quantity, 2), and exactly what is left when it brings back the rest; and apart from it the
        /// share of later costs those goods got (#911): per take as <see cref="ForwardTake"/> splits it, from a pool
        /// (which gives a share only to what is still out) their part of what is left.
        /// </summary>
        private (decimal Base, decimal Share, CostFollowed Follow) Follow(StockLineRef source, StockLineRef self, decimal quantity)
        {
            var (sourceActual, takes, _) = CostOf(source);
            sourceActual -= CostedRow(source).Late;
            var sourceQuantity = Math.Abs(Line(source)?.Quantity ?? quantity);
            var early = EarlyShare(sourceActual, takes);
            var done = Followed(source, early, sourceQuantity);
            var leftQuantity = sourceQuantity - done.Quantity;
            var baseCost = PartOf(sourceActual - early - done.Actual, quantity, leftQuantity);
            var pooled = PartOf(PoolShare(source, takes) - done.Share, quantity, leftQuantity);
            var share = pooled;
            var followers = CostLine(source.Version, source.Line)!.Followers;
            foreach (var take in takes)
            {
                if (ForwardedTo(take, source) is var forwarded and not 0m)
                {
                    share += Split(followers, forwarded, sourceQuantity)[^1];
                }
            }

            return (baseCost, share, Follow(source, done, quantity, baseCost, pooled));
        }

        /// <summary>
        /// A fixed line reversing a same-stream <c>follows</c> line of the same stream gives that line's cost back to what
        /// its source has had followed, so the source can be followed again; null for every other line.
        /// </summary>
        private CostFollowed? GiveBack(StockMovementLine line, decimal quantity, StockLineRef self)
        {
            if (line.Valuation != StockValuation.Fixed || line.Paired is not { } own || !SameStream(own, _item.No, _location)
                || Line(own) is not { Valuation: StockValuation.Follows, Paired: { } source } followsLine)
            {
                return null;
            }

            if (!SameStream(source, _item.No, _location))
            {
                if (_average)
                {
                    // A reversed transfer-in: a share that a notice still brings it goes on with the goods.
                    AddFollower(own, self);
                }

                return null;
            }

            AddFollower(source, self);
            var followsQuantity = Math.Abs(followsLine.Quantity);
            var (followsActual, _, brought) = CostOf(own);
            var (sourceActual, takes, _) = CostOf(source);
            var sourceQuantity = Math.Abs(Line(source)?.Quantity ?? quantity);
            var early = EarlyShare(sourceActual, takes);
            var done = Followed(source, early, sourceQuantity);
            var pooled = takes.Count == 0 ? (brought ?? 0m) - CostedRow(own).Late : PartOf(done.Share, followsQuantity, done.Quantity);
            if (CostLine(own.Version, own.Line)?.Later is { } later and not 0m)
            {
                // Out with the shipment again, and with what the pool gave them meanwhile.
                NoteLater(source, PartOf(later, quantity, followsQuantity));
            }

            var baseCost = followsActual - (brought ?? PartOf(early, followsQuantity, sourceQuantity));
            return Follow(source, done, -quantity, -PartOf(baseCost, quantity, followsQuantity), -PartOf(pooled, quantity, followsQuantity));
        }

        /// <summary>Records what a line changes of its source's followed; the change also takes the early share out of what was recorded before #911.</summary>
        private CostFollowed Follow(StockLineRef source, (decimal Quantity, decimal Actual, decimal Share) done, decimal quantity, decimal baseCost, decimal pooled)
        {
            var key = (source.Version, source.Line);
            var recorded = _followed.GetValueOrDefault(key).Actual;
            _followed[key] = (done.Quantity + quantity, done.Actual + baseCost, done.Share + pooled);
            return new CostFollowed(source.Version, source.Line, quantity, done.Actual + baseCost - recorded) { Share = pooled };
        }

        /// <summary>
        /// What was followed of a line so far: quantity, base cost and pool share. A record of before #911 has no share, and its
        /// actual cost holds a part of the share the source got when it was costed.
        /// </summary>
        private (decimal Quantity, decimal Actual, decimal Share) Followed(StockLineRef source, decimal early, decimal sourceQuantity)
        {
            var done = _followed.GetValueOrDefault((source.Version, source.Line));
            return (done.Quantity, done.Share is null && done.Quantity != 0m ? done.Actual - PartOf(early, done.Quantity, sourceQuantity) : done.Actual, done.Share ?? 0m);
        }

        /// <summary>The share of its layers' R a line got when it was costed; 0 for an average line, whose cost is one amount.</summary>
        private static decimal EarlyShare(decimal actual, IReadOnlyList<CostTake> takes) => takes.Count == 0 ? 0m : actual - takes.Sum(t => t.Value);

        /// <summary>What a pool forwarded to an outbound line after it was costed.</summary>
        private decimal PoolShare(StockLineRef line, IReadOnlyList<CostTake> takes) =>
            CostLine(line.Version, line.Line) is not { } row ? 0m : row.Later ?? (takes.Count == 0 ? row.Actual.Total : 0m);

        /// <summary>
        /// The share a line's take from a layer has got so far. A layer's takes are numbered in the order they were costed, so
        /// the line's is found by halving; a take of before costing part C has no row and never got a share.
        /// </summary>
        private decimal ForwardedTo(CostTake taken, StockLineRef line)
        {
            if (LayerRow(taken.LayerVersion, taken.LayerLine) is not { } layer || (layer.Revaluation == 0m && layer.Cursor == 0))
            {
                return 0m;
            }

            var (low, high) = (1, layer.Takes);
            while (low <= high)
            {
                var middle = low + ((high - low) / 2);
                if (TakeRow(taken.LayerVersion, taken.LayerLine, middle) is not { } row)
                {
                    return 0m;
                }

                var order = (row.Take.Version, row.Take.Line).CompareTo((line.Version, line.Line));
                if (order == 0)
                {
                    return row.ShareForwarded;
                }

                (low, high) = order < 0 ? (middle + 1, high) : (low, middle - 1);
            }

            return 0m;
        }

        /// <summary>
        /// What each follower brings back of a take's share: round(share × what is back / the line's quantity), less what the
        /// followers still back before it got (MF111), so the one that brings the rest gets exactly the rest. A line that
        /// reverses a follower takes it out of what is back; its own part is 0.
        /// </summary>
        private decimal[] Split(IReadOnlyList<StockLineRef> followers, decimal share, decimal taken)
        {
            var parts = new decimal[followers.Count];
            var given = new Dictionary<StockLineRef, decimal>();
            decimal back = 0m, got = 0m;
            for (var i = 0; i < followers.Count; i++)
            {
                var line = Line(followers[i]);
                back += line?.Quantity ?? 0m;
                if (line is { Quantity: < 0m })
                {
                    got -= given.GetValueOrDefault(line.Paired!);
                    continue;
                }

                parts[i] = InventoryRules.Round(share * Math.Min(back, taken) / taken, _currency) - got;
                got += parts[i];
                given[followers[i]] = parts[i];
            }

            return parts;
        }

        /// <summary>The followers that no other follower reverses.</summary>
        private IEnumerable<StockLineRef> StillBack(IReadOnlyList<StockLineRef> followers)
        {
            var reversed = followers.Select(Line).Where(l => l is { Quantity: < 0m }).Select(l => l!.Paired).ToHashSet();
            return followers.Where(f => Line(f) is { Quantity: > 0m } && !reversed.Contains(f));
        }

        /// <summary>A movement line of this stream: from the batch, or its stock movement row.</summary>
        private StockMovementLine? Line(StockLineRef line)
        {
            var row = Row(line);
            return row is not null && line.Line >= 1 && line.Line <= row.Lines.Count ? row.Lines[line.Line - 1] : null;
        }

        private StockMovementRow? Row(StockLineRef line)
        {
            if (SameStream(line, _item.No, _location) && _rows.TryGetValue(line.Version, out var known))
            {
                return known;
            }

            var row = _reads.Get<StockMovementRow>(InventoryStreams.Movement(_company, line.ItemNo, line.LocationCode, line.Version));
            if (row is not null && SameStream(line, _item.No, _location))
            {
                _rows[line.Version] = row;
            }

            return row;
        }

        /// <summary>
        /// Where a line's change of actual cost posts: a transfer-out or a destination's transfer-reversal line against the
        /// paired stream's inventory; a fixed line reversing a stated or outbound line, and a follows line bringing back a
        /// fixed line, against the adjustment account; a cross-stream follows line nowhere (its source's batch posted it);
        /// every other line (a fixed line reversing a same-stream follows line, an output reversal with its production
        /// reference among them) against its own adjustment or offset account, dimensions, party and cost object.
        /// </summary>
        private Route RouteOf(StockMovementLine line)
        {
            var cross = Cross(line);
            if (line.Valuation == StockValuation.Follows && line.Paired is { } source && !SameStream(source, _item.No, _location))
            {
                return new Route(cross, true, null, Dimensions.None, null, null);
            }

            if (cross is not null)
            {
                return new Route(cross, false, null, Dimensions.None, null, null);
            }

            if ((line.Valuation == StockValuation.Fixed && line.CostObject is null && !ReversesFollows(line))
                || (line.Valuation == StockValuation.Follows && Line(line.Paired!) is { Valuation: StockValuation.Fixed }))
            {
                return new Route(null, false, null, Dimensions.None, null, null);
            }

            return new Route(null, false, line.AdjustmentAccount ?? line.OffsetAccount, line.OffsetDimensions ?? Dimensions.None, line.Party, line.CostObject);
        }

        /// <summary>
        /// A line's change of actual cost: this stream's inventory against its route. The share of later costs that goods bring
        /// back leaves the account it was posted to, the route of the line that took them (#911).
        /// </summary>
        private void Offset(StockMovementLine line, long version, int lineNo, decimal adjustment, decimal share)
        {
            var route = RouteOf(line);
            if (route.Cross is { } cross && !_dependants.Contains(cross))
            {
                _dependants.Add(cross);
            }

            if (route.Skip || (adjustment == 0 && share == 0))
            {
                return;
            }

            _inventory.Add((Self, adjustment));
            if (route.Cross is not null)
            {
                _inventory.Add((route.Cross, -adjustment));
                return;
            }

            _offsets.Add((route.Account, route.Dimensions, route.Party, route.CostObject, share - adjustment));
            if (share != 0 && Line(line.Paired!) is { } taken)
            {
                var from = RouteOf(taken);
                _offsets.Add((from.Account, from.Dimensions, from.Party, from.CostObject, -share));
            }

            if (adjustment != 0 && route.CostObject is { Kind: CostObjectKinds.ProductionOrder } order)
            {
                // The consumption's (or output reversal's) actual cost changed: the order hears it as a notice (part C).
                Notify(InventoryM2Streams.ProductionTarget(order.Id), _date, new CostNoticeLine(version, lineNo, new CostElements(Material: -adjustment)));
            }
        }

        /// <summary>A fixed line reversing a same-stream <c>follows</c> line (a customer return reversed): it adjusts where that line did.</summary>
        private bool ReversesFollows(StockMovementLine line) =>
            line.Paired is { } own && SameStream(own, _item.No, _location)
            && Line(own) is { Valuation: StockValuation.Follows, Paired: { } source } && SameStream(source, _item.No, _location);

        /// <summary>The paired stream of a transfer-out, or of a destination's transfer-reversal line (its own transfer-in follows the source); else null.</summary>
        private StockStreamRef? Cross(StockMovementLine line)
        {
            if (line.Paired is not { } paired)
            {
                return null;
            }

            if (line.Valuation == StockValuation.Outbound && !SameStream(paired, _item.No, _location))
            {
                return new StockStreamRef(paired.ItemNo, paired.LocationCode);
            }

            if (line.Valuation != StockValuation.Fixed || !SameStream(paired, _item.No, _location))
            {
                return null;
            }

            var inbound = Line(paired);
            return inbound is { Valuation: StockValuation.Follows, Paired: { } source } && !SameStream(source, _item.No, _location)
                ? new StockStreamRef(source.ItemNo, source.LocationCode)
                : null;
        }

        // --- part C: notices and forwarding ----------------------------------------------------------------------------

        /// <summary>
        /// Applies a notice: each line's delta revalues its layer (R; the sender already posted it to this stream's
        /// inventory) and queues the layer for forwarding; an average stream adds it to its late part from that line on (#923).
        /// </summary>
        public void Notice(CostNoticeState notice)
        {
            foreach (var line in notice.Lines)
            {
                var delta = line.Delta.Total;
                if (delta == 0m || _item.CostingMethod == CostingMethod.Standard)
                {
                    continue;
                }

                if (_average)
                {
                    _revaluation += delta;
                    _poolRevaluation += delta;
                    if (IsCycleMember() || Line(new StockLineRef(_item.No, _location, line.Version, line.Line)) is not { Valuation: StockValuation.Stated or StockValuation.Follows, Quantity: > 0m })
                    {
                        // A cycle's settlement works its members' pools out itself, notices included (M3b), so nothing is shared here.
                        _poolValue += delta;
                        NoticeOfTransfer(notice, line, delta);
                        continue;
                    }

                    LateArrived(notice, line, delta);
                    continue;
                }

                if (LayerRow(line.Version, line.Line) is null && IsEarlier(new StockLineRef(_item.No, _location, line.Version, line.Line)))
                {
                    EarlierArrived(notice, line, delta);
                    continue;
                }

                // A bug guard: a sender names the layer its line opened (review minor), so a notice without one is a bug.
                var row = LayerRow(line.Version, line.Line)
                    ?? throw new InvalidOperationException(FormattableString.Invariant($"{_item.No}/{_location}: notice {notice.N} names v{line.Version}/{line.Line}, which opened no layer."));
                _revaluation += delta;
                _layerRows[(line.Version, line.Line)] = row with { Revaluation = row.Revaluation + delta, Cursor = 1 };
                _layersChanged.Add((line.Version, line.Line));
                if (line.Note is { } note)
                {
                    _notes[(line.Version, line.Line)] = note;
                }

                AddToLine(line.Version, line.Line, delta);
                Enqueue(line.Version, line.Line, notice.Date);
            }
        }

        /// <summary>
        /// A cycle member's notice for a transfer-in: the share is in the pool and is noted on the line, so that it leaves
        /// with the goods when the transfer is reversed. When that is done already, it goes back to the source now (#911).
        /// </summary>
        private void NoticeOfTransfer(CostNoticeState notice, CostNoticeLine line, decimal delta)
        {
            var arrived = new StockLineRef(_item.No, _location, line.Version, line.Line);
            if (Row(arrived) is not { Kind: StockMovementKind.TransferIn })
            {
                return;
            }

            AddToLine(line.Version, line.Line, delta);
            foreach (var reversal in CostLine(line.Version, line.Line)!.Followers)
            {
                var taken = Row(reversal)!;
                var back = PartOf(delta, Math.Abs(Line(reversal)!.Quantity), Math.Abs(Line(arrived)!.Quantity));
                _shares.Add(new CostForwardedShare(line.Version, line.Line, Row(arrived)!.DocumentNo, reversal, taken.DocumentNo, taken.PostingDate, back, line.Note));
                ForwardTake(reversal, 0m, back, taken.PostingDate > notice.Date ? taken.PostingDate : notice.Date, Hop(line.Note, taken.DocumentNo, reversal));
                _poolRevaluation -= back;
            }
        }

        private bool IsCycleMember() => _cycleMember ??= _reads.Provide(InventorySlots.CycleMembers, new CycleMemberRequest(_company, _item.No));

        // --- an average stream's late part (#923) -----------------------------------------------------------------------

        /// <summary>
        /// What a line takes of the late part when goods leave: round(late × quantity / on hand); the last unit takes all of it.
        /// A line that reverses an arrival (a transfer sent back, a return or an output reversed) takes that line's late part, at most what is
        /// left. 0 for FIFO, whose <paramref name="late"/> is 0.
        /// </summary>
        private decimal TakeLate(StockMovementLine line, decimal quantity, decimal onHand, decimal late)
        {
            if (late == 0m || quantity == onHand)
            {
                return late;
            }

            return line.Valuation == StockValuation.Fixed && line.Paired is { } own && SameStream(own, _item.No, _location)
                ? AtMost(PartOf(LateOf(own), quantity, Math.Abs(Line(own)?.Quantity ?? quantity)), late)
                : InventoryRules.Round(late * quantity / onHand, _currency);
        }

        /// <summary>Of a line's own late part, no more than <paramref name="left"/>; nothing when what is left has the other sign.</summary>
        private static decimal AtMost(decimal own, decimal left) =>
            Math.Sign(own) != Math.Sign(left) ? 0m : Math.Abs(own) <= Math.Abs(left) ? own : left;

        /// <summary>What a reversed customer return takes of the late part beyond the return's own; 0 for every other line.</summary>
        private decimal Beyond(StockMovementLine line, decimal quantity, decimal late) =>
            line.Valuation == StockValuation.Fixed && ReversesFollows(line) ? late - AtMost(PartOf(LateOf(line.Paired!), quantity, Math.Abs(Line(line.Paired!)!.Quantity)), late) : 0m;

        /// <summary>What a same-stream <c>follows</c> line brings back of the late part its source took: by quantity, cumulative (<see cref="Split"/>).</summary>
        private decimal LateBroughtBack(StockLineRef source, StockLineRef self)
        {
            var known = CostLine(source.Version, source.Line);
            var back = LateOf(source) is var taken and not 0m ? Part(known?.Followers ?? [], taken, Math.Abs(Line(source)!.Quantity)) : 0m;
            if (known is { SinceChange: not null } or { TookAgain: not null } && self.Version > Change()!.Value.Version)
            {
                // The goods that came back before the change got none of it, so the rest bring it back; those of a return that was reversed
                // since took theirs from a layer.
                var after = known.Followers.Where(f => f.Version > Change()!.Value.Version).ToLookup(f => Line(f)!.Quantity < 0m && Line(f)!.Paired!.Version < Change()!.Value.Version);
                back += Part([.. after[false]], (known.SinceChange ?? 0m) + (known.TookAgain ?? 0m), OutAtChange(source) + after[true].Sum(f => Math.Abs(Line(f)!.Quantity)));
            }

            return back;

            decimal Part(IReadOnlyList<StockLineRef> followers, decimal share, decimal quantity)
            {
                for (var i = 0; i < followers.Count; i++)
                {
                    if (followers[i] == self)
                    {
                        return Split(followers, share, quantity)[i];
                    }
                }

                return 0m;
            }
        }

        /// <summary>A line's late part now.</summary>
        private decimal LateOf(StockLineRef line) => CostLine(line.Version, line.Line)?.Late ?? CostedRow(line).Late;

        /// <summary>The location's late part after a line now.</summary>
        private decimal PoolLateOf(StockLineRef line) => CostLine(line.Version, line.Line)?.PoolLate ?? CostedRow(line).PoolLate;

        /// <summary>A notice names goods that came in: their late part changes, and the lines after them take theirs again (<see cref="ShareLate"/>).</summary>
        private void LateArrived(CostNoticeState notice, CostNoticeLine line, decimal delta)
        {
            var arrived = new StockLineRef(_item.No, _location, line.Version, line.Line);
            if (_average)
            {
                _late += delta;
            }

            AddLate(arrived, delta);
            var pass = new CostForwarding(line.Version, line.Line, notice.Date) { Origin = arrived, Note = line.Note };
            Pass(pass);
            PassFollowers(arrived, pass);
        }

        /// <summary>The late part is worked out again from the line of <paramref name="pass"/> on.</summary>
        private void Pass(CostForwarding pass)
        {
            var key = (pass.Version, pass.Line);
            _passes[key] = _passes.TryGetValue(key, out var other) ? Joined(other, pass) : pass;
        }

        private static CostForwarding Joined(CostForwarding one, CostForwarding other) => other with
        {
            Date = one.Date > other.Date ? one.Date : other.Date,
            Origin = other.Origin ?? one.Origin,
            OnHand = other.OnHand ?? one.OnHand,
            Search = other.Search ?? one.Search,
            Note = CostNotes.Join(new[] { one.Note, other.Note }.OfType<string>().SelectMany(CostNotes.Chains)),
        };

        /// <summary>The lines that brought goods of <paramref name="line"/> back, or sent them back, depend on its late part, wherever the pass stops.</summary>
        private void PassFollowers(StockLineRef line, CostForwarding pass)
        {
            foreach (var follower in CostLine(line.Version, line.Line)?.Followers ?? [])
            {
                if (SameStream(follower, _item.No, _location) && follower.Version <= LastOnAverage)
                {
                    Pass(pass with { Version = follower.Version, Line = follower.Line, OnHand = null, Search = null });
                }
            }
        }

        /// <summary>The last costed movement that a pass over the late part goes through: on a FIFO item the change that ended the pool.</summary>
        private long LastOnAverage => _average ? _position : Change()?.Version ?? 0;

        /// <summary>
        /// Works the late part of the costed movements out again, in the order they were booked, from each line in <c>_passes</c> until it
        /// is what it was after some line; what changes is posted as a share (<see cref="Charge"/>). At most
        /// <see cref="MaxBatchLines"/> lines a batch, or until it is <see cref="Full"/>: the line to go on with stays in the state, and the
        /// item has cost pending there.
        /// </summary>
        public void ShareLate()
        {
            StartPassingOn();
            while (_passes.Count > 0)
            {
                var pass = _passes.Values[0];
                _passes.RemoveAt(0);
                var (version, number) = (pass.Version, pass.Line);
                if (Before(pass) is not (var onHand, var late))
                {
                    return;
                }

                for (var same = false; !same && version <= LastOnAverage;)
                {
                    if (Row(new StockLineRef(_item.No, _location, version, 1)) is not { } row || number > row.Lines.Count)
                    {
                        (version, number) = (version + 1, 1);
                        ReadAhead(version);
                        continue;
                    }

                    if (_passes.Remove((version, number), out var joined))
                    {
                        pass = Joined(pass, joined);
                    }

                    pass = pass with { Version = version, Line = number, OnHand = onHand, Search = null };
                    if (_linesLeft == 0 || Full)
                    {
                        Pass(pass);
                        return;
                    }

                    _linesLeft--;
                    var self = new StockLineRef(_item.No, _location, version, number);
                    var before = PoolLateOf(self);
                    if (!_average && version == LastOnAverage)
                    {
                        // What the goods on hand at the change have of it is the layer's (#932).
                        AddToChangedLayer(late - before, pass.Date, pass.Note);
                    }

                    (onHand, late) = TakeAgain(row, row.Lines[number - 1], self, onHand, late, pass);
                    same = late == before;
                    if (!same)
                    {
                        _costLines[(version, number)] = CurrentLine(self) with { PoolLate = late };
                        _costLinesChanged.Add((version, number));
                    }

                    number++;
                }
            }
        }

        /// <summary>One line of the pass: its late part again, the change posted; what is on hand after it, and the late part of that.</summary>
        private (decimal OnHand, decimal Late) TakeAgain(StockMovementRow row, StockMovementLine line, StockLineRef self, decimal onHand, decimal late, CostForwarding pass)
        {
            var quantity = Math.Abs(line.Quantity);
            switch (line.Valuation)
            {
                case StockValuation.Stated:
                case StockValuation.Follows when !SameStream(line.Paired!, _item.No, _location):
                    return (onHand + quantity, late + LateOf(self));

                case StockValuation.Follows:
                    var back = LateBroughtBack(line.Paired!, self);
                    Changed(row, line, self, back - LateOf(self), 0m, pass);
                    return (onHand + quantity, late + back);

                case StockValuation.Outbound:
                case StockValuation.Fixed:
                    var taken = TakeLate(line, quantity, onHand, late);
                    Changed(row, line, self, taken - LateOf(self), Beyond(line, quantity, taken), pass);
                    return (onHand - quantity, late - taken);

                default:
                    // A price difference is base value; a method change (reversed at once, the item being average) kept the late part.
                    return (onHand, late);
            }
        }

        /// <summary>A costed line's late part changed by <paramref name="d"/>: posted, noted on the line, and its followers' looked at too.</summary>
        private void Changed(StockMovementRow row, StockMovementLine line, StockLineRef self, decimal d, decimal beyond, CostForwarding pass)
        {
            var known = CostLine(self.Version, self.Line);
            var more = beyond - (known?.LateBeyond ?? 0m);
            if (d == 0m && more == 0m)
            {
                return;
            }

            var date = row.PostingDate > pass.Date ? row.PostingDate : pass.Date;
            var note = Hop(pass.Note, row.DocumentNo, self);
            var origin = pass.Origin ?? self;
            var back = line.Valuation == StockValuation.Follows;
            if (d != 0m)
            {
                _shares.Add(new CostForwardedShare(origin.Version, origin.Line, Row(origin)?.DocumentNo, self, row.DocumentNo, row.PostingDate, back ? -d : d, note));
            }

            if (back)
            {
                // Goods brought back take it out of the account it was posted to: the one of the line that took them.
                Charge(self, line, RouteOf(Line(line.Paired!)!), -d, date, note);
                PoolChanged(d);
            }
            else
            {
                Charge(self, line, RouteOf(line), d - more, date, note);
                if (more != 0m)
                {
                    Forwarded(date, Inventory(Self, -more));
                    Forwarded(date, OffsetPosting(new Route(null, false, null, Dimensions.None, null, null), more));
                    _revaluation -= more;
                }

                PoolChanged(-d);
            }

            var changed = CurrentLine(self);
            _costLines[(self.Version, self.Line)] = changed with
            {
                Actual = changed.Actual with { Material = changed.Actual.Material + d },
                Late = LateOf(self) + d,
                LateBeyond = beyond == 0m && known?.LateBeyond is null ? null : beyond,
                SinceChange = !_average && back ? (changed.SinceChange ?? 0m) + d : changed.SinceChange,
            };
            _costLinesChanged.Add((self.Version, self.Line));
            ChangedAt(self.Version);
            PassFollowers(self, pass);
            if (!_average)
            {
                BringBackAgain(self, line, date, note);
            }
        }

        /// <summary>The pool's late part changed. A FIFO stream has none: what is left at the change is the layer's.</summary>
        private void PoolChanged(decimal d)
        {
            if (_average)
            {
                _late += d;
                _poolRevaluation += d;
            }
        }

        // --- late costs for goods of before a change of the costing method (#932) ------------------------------------------

        /// <summary>The version of the movement that made this FIFO item's stream leave the average, and whether its opening value was <c>fifo</c>; null when none did.</summary>
        private (long Version, bool AtFifo)? Change()
        {
            if (!_changeRead)
            {
                _changeRead = true;
                if (_item.CostingMethod == CostingMethod.Fifo && _reads.Get<MethodChangeState>(InventoryStreams.MethodChange(_company, _item.No))?.Change is { } change
                    && change.Streams.FirstOrDefault(s => s.LocationCode == _location) is { } here)
                {
                    _change = (here.Version, change.OpeningValue == OpeningValueBasis.Fifo);
                }
            }

            return _change;
        }

        /// <summary>A line that was costed on average, before the item became FIFO: it opened no layer.</summary>
        private bool IsEarlier(StockLineRef line) => !_average && Change() is { } change && line.Version < change.Version;

        /// <summary>
        /// A notice names goods that came in before the change. A carrying change: the late part is worked out again up to the change, as for
        /// an average item (<see cref="ShareLate"/>). The opening value <c>fifo</c>: the goods it did not count left with the oldest takings.
        /// </summary>
        private void EarlierArrived(CostNoticeState notice, CostNoticeLine line, decimal delta)
        {
            var arrived = new StockLineRef(_item.No, _location, line.Version, line.Line);
            _revaluation += delta;
            if (Line(arrived) is not { Valuation: StockValuation.Stated or StockValuation.Follows, Quantity: > 0m })
            {
                AddToChangedLayer(delta, notice.Date, line.Note);
            }
            else if (Change()!.Value.AtFifo)
            {
                var from = LateOf(arrived);
                AddLate(arrived, delta);
                ShareFrom(arrived, new CostEarlierGoods(from, from + delta), notice.Date, line.Note);
            }
            else
            {
                LateArrived(notice, line, delta);
            }
        }

        /// <summary>
        /// A late cost on a receipt of before the change, at the receipt's location. Under rule 2 its line costs all of it; under rule 1 what
        /// was posted, and the rest is corrected once it is known how much of the goods had left (<see cref="KeepRule1"/>).
        /// </summary>
        private decimal RevalueEarlier(StockMovementRow row, StockMovementLine charge, StockLineRef receipt, decimal actual, StockLineRef self)
        {
            var note = Source(row, charge, receipt);
            _poolRevaluation -= actual;
            ShareFrom(receipt, new CostEarlierGoods(0m, charge.Difference!.Value) { Charge = self }, row.PostingDate, note);
            ShareEarlier();
            return actual;
        }

        private void ShareFrom(StockLineRef goods, CostEarlierGoods earlier, DateOnly date, string? note)
        {
            var change = Change()!.Value;
            var listed = _backListedFrom ?? change.Version;
            var readBack = change.AtFifo || listed > goods.Version + 1;
            _earlier.Add(new CostForwarding(!readBack ? goods.Version + 1 : change.AtFifo ? change.Version - 1 : Math.Min(listed, change.Version) - 1, 1, date)
            {
                Origin = goods,
                Note = note,
                Earlier = (readBack ? earlier : earlier with { Units = Math.Abs(Line(goods)!.Quantity) })
                    with { Others = earlier.Charge is null ? null : new CostOtherGoods(0m) },
            });
        }

        /// <summary>
        /// Shares late costs for goods of before the change: the oldest takings after them get their part, up to the units that can have
        /// left, and the layer of the change the rest. At most <see cref="MaxBatchLines"/> lines a batch; what is left waits in the state.
        /// </summary>
        public void ShareEarlier()
        {
            if (_earlier.Count > 0)
            {
                StartPassingOn();
            }

            while (_earlier.Count > 0)
            {
                if (ReadBack(_earlier[0]) is not { Earlier: { Units: not null, OnHand: null } } ready || !Give(ready))
                {
                    return;
                }

                _earlier.RemoveAt(0);
            }
        }

        /// <summary>
        /// Whether the batch may still read the movement: it has the lines and the names left for all of it, as a movement is never split. A
        /// batch that costed nothing else reads one at least, however long.
        /// </summary>
        private bool MayRead(StockMovementRow? row)
        {
            var lines = row?.Lines.Count ?? 0;
            var first = _linesLeft == MaxBatchLines && _lines.Count == 0;
            if (!first && (lines > _linesLeft || Full || !HasRoomFor(lines)))
            {
                return false;
            }

            _linesLeft = Math.Max(_linesLeft - lines, 0);
            return true;
        }

        /// <summary>
        /// From the change back to the goods, where that is needed: lists what brought goods back in the movements costed before #911
        /// (<see cref="CostState.BackListedFrom"/>), and with the opening value <c>fifo</c> counts what came in later. That value is the last goods
        /// received, so only the units it did not count can have left. Of two such arrivals the earlier one's goods left first, so then the
        /// movements before the goods are read back too (<see cref="ReadAheadOf"/>).
        /// </summary>
        private CostForwarding ReadBack(CostForwarding pass)
        {
            var (goods, earlier, version) = (pass.Origin!, pass.Earlier!, pass.Version);
            var change = Change()!.Value;
            if (earlier.Units is null)
            {
                for (; version > goods.Version && (change.AtFifo || version < (_backListedFrom ?? change.Version)); version--)
                {
                    if (!MayReadBack(version, goods.Version, out var row))
                    {
                        return _earlier[0] = pass with { Version = version, Earlier = earlier };
                    }

                    if (change.AtFifo)
                    {
                        var (arrived, _, taken) = Moved(row);
                        earlier = earlier with { Arrived = earlier.Arrived + arrived, Taken = earlier.Taken + taken };
                    }
                }

                // The opening value goes from the last line of a receipt to the first, so the later lines of the goods' own movement came later too.
                var later = change.AtFifo ? Moved(Row(goods), after: goods.Line).Arrived : 0m;
                var quantity = Math.Abs(Line(goods)!.Quantity);
                var onHand = (LayerRow(change.Version, 1)?.QuantityIn ?? 0m) - earlier.Arrived - later;
                var units = change.AtFifo ? quantity - Math.Clamp(onHand, 0m, quantity) : quantity;
                earlier = earlier with
                {
                    Units = units,
                    OnHand = change.AtFifo && units > 0m ? onHand - quantity + earlier.Taken : null,
                    Arrived = 0m,
                    Taken = 0m,
                    Others = earlier.Others is null ? null : new CostOtherGoods(-later),
                };
                version = goods.Version;
            }

            return earlier.OnHand is null ? _earlier[0] = pass with { Version = pass.Earlier!.Units is null ? goods.Version + 1 : pass.Version, Earlier = earlier } : ReadAheadOf(pass, earlier, version);
        }

        /// <summary>
        /// Before the goods: how many units of earlier arrivals the takings before the goods had not taken. The next takings are theirs. It
        /// stops where the goods on hand cannot make it more.
        /// </summary>
        private CostForwarding ReadAheadOf(CostForwarding pass, CostEarlierGoods earlier, long version)
        {
            for (; version > 0 && earlier.Ahead < earlier.Balance + earlier.OnHand!.Value; version--)
            {
                if (!MayReadBack(version, 0, out var row))
                {
                    return _earlier[0] = pass with { Version = version, Earlier = earlier };
                }

                var (arrived, named, taken) = Moved(row, before: version == pass.Origin!.Version ? pass.Origin.Line : int.MaxValue);
                // Fewer than none on hand: goods of here went back later, and what they were too few for was of the goods themselves (#1069).
                var (onHand, balance) = (earlier.OnHand.Value - arrived + taken, earlier.Balance + named - taken);
                earlier = earlier with { OnHand = onHand, Balance = balance, Ahead = Math.Max(earlier.Ahead, balance + Math.Min(onHand, 0m)) };
            }

            return _earlier[0] = pass with { Version = pass.Origin!.Version + 1, Earlier = earlier with { OnHand = null, Balance = 0m } };
        }

        /// <summary>A movement of a pass that goes back, listed with the lines it undoes when no batch did that; false when the batch may read no more.</summary>
        private bool MayReadBack(long version, long until, out StockMovementRow? row)
        {
            ReadBehind(version, until);
            row = Row(new StockLineRef(_item.No, _location, version, 1));
            if (!MayRead(row))
            {
                return false;
            }

            for (var i = 0; row is { Kind: StockMovementKind.Reversal } && i < row.Lines.Count; i++)
            {
                // A reversed transfer-in is listed with its line, a reversed return or transfer with the line that took the goods.
                var line = row.Lines[i];
                var self = new StockLineRef(_item.No, _location, version, i + 1);
                var source = BringsBack(line) ?? (line.Valuation == StockValuation.Fixed && Line(line.Paired!) is { Valuation: StockValuation.Follows } ? line.Paired : null);
                if (source is not null && !(CostLine(source.Version, source.Line)?.Followers ?? []).Contains(self))
                {
                    AddFollower(source, self);
                }
            }

            if (version < (_backListedFrom ?? Change()!.Value.Version))
            {
                _backListedFrom = version;
            }

            return true;
        }

        /// <summary>
        /// What a movement of before the change brought in and took out, as if goods that came back had never left. <c>Named</c>: of the
        /// arrivals, those a late cost can name, which are told apart by their order. Of the goods' own movement only the lines
        /// <paramref name="after"/> or <paramref name="before"/> them.
        /// </summary>
        private (decimal Arrived, decimal Named, decimal Taken) Moved(StockMovementRow? row, int after = 0, int before = int.MaxValue)
        {
            var (arrived, named, taken) = (0m, 0m, 0m);
            for (var i = after; i < Math.Min(row?.Lines.Count ?? 0, before - 1); i++)
            {
                var line = row!.Lines[i];
                var self = new StockLineRef(_item.No, _location, row.Version, i + 1);
                if (IsTake(line))
                {
                    taken += Math.Max(OutAtChange(self), 0m);
                }
                else if (line is { Valuation: StockValuation.Stated or StockValuation.Follows, Quantity: > 0m } && BringsBack(line) is null)
                {
                    // A transfer-in that was sent back before the change brought nothing.
                    var quantity = line.Valuation == StockValuation.Follows
                        ? line.Quantity + (CostLine(self.Version, self.Line)?.Followers ?? []).Where(f => SameStream(f, _item.No, _location) && f.Version < Change()!.Value.Version).Sum(f => Line(f)!.Quantity)
                        : line.Quantity;
                    arrived += quantity;
                    named += row.Kind is StockMovementKind.PurchaseReceipt or StockMovementKind.TransferIn or StockMovementKind.Output ? quantity : 0m;
                }
            }

            return (arrived, named, taken);
        }

        /// <summary>The takings of before the change, oldest first, each by what was still out at the change; then the rest. False when the batch may read no more.</summary>
        private bool Give(CostForwarding pass)
        {
            var (goods, earlier, version) = (pass.Origin!, pass.Earlier!, pass.Version);
            var change = Change()!.Value.Version;
            var quantity = Math.Abs(Line(goods)!.Quantity);
            var (units, given, ahead, others) = (earlier.Units!.Value, earlier.Given, earlier.Ahead, earlier.Others);
            var charge = earlier.Charge is { } at ? (Row: Row(at)!, Line: Line(at)!) : default;
            var rule1 = charge.Line is not null && (charge.Line.Rule ?? charge.Row.Rule) != 2;
            decimal For(decimal part) => Share(earlier.After, part, quantity) - Share(earlier.Before, part, quantity);
            for (; version < change && given < units; version++)
            {
                ReadAhead(version);
                var row = Row(new StockLineRef(_item.No, _location, version, 1));
                if (!MayRead(row) || !KnowsOthers(goods, change, row, ref others))
                {
                    _earlier[0] = pass with { Version = version, Earlier = earlier with { Given = given, Ahead = ahead, Others = others } };
                    return false;
                }

                for (var i = 0; i < (row?.Lines.Count ?? 0) && given < units; i++)
                {
                    var line = row!.Lines[i];
                    var self = new StockLineRef(_item.No, _location, version, i + 1);
                    var taken = 0m;
                    if (IsTake(line))
                    {
                        taken = OutAtChange(self);
                    }
                    else if (others is not null)
                    {
                        // A reversed transfer or return took what the location's other goods were too few for (#1069).
                        (others, taken) = TakenOfReceipt(goods, change, others, self, line);
                        taken = CostedBeforeListing(self) && Cross(line) is not null ? 0m : taken;
                    }

                    if (taken <= 0m)
                    {
                        continue;
                    }

                    if (IsTake(line))
                    {
                        var passed = Math.Min(ahead, taken);
                        ahead -= passed;
                        taken -= passed;
                        others = others is null ? null : others with { Since = others.Since - passed };
                    }

                    var before = For(given);
                    given = Math.Min(units, given + taken);
                    if (!rule1 && For(given) - before is var share and not 0m)
                    {
                        var date = row.PostingDate > pass.Date ? row.PostingDate : pass.Date;
                        var note = Hop(pass.Note, row.DocumentNo, self);
                        _shares.Add(new CostForwardedShare(goods.Version, goods.Line, Row(goods)?.DocumentNo, self, row.DocumentNo, row.PostingDate, share, pass.Note));
                        Charge(self, line, IsTake(line) || Cross(line) is not null ? RouteOf(line) : new Route(null, false, null, Dimensions.None, null, null), share, date, note);
                        var known = CurrentLine(self);
                        _costLines[(version, i + 1)] = known with { Actual = known.Actual with { Material = known.Actual.Material + share }, SinceChange = (known.SinceChange ?? 0m) + share };
                        _costLinesChanged.Add((version, i + 1));
                        BringBackAgain(self, line, date, note);
                    }
                }
            }

            var rest = For(quantity) - For(given);
            if (rule1)
            {
                KeepRule1(charge.Row, charge.Line!, rest, pass.Note);
            }
            else
            {
                AddToChangedLayer(rest, pass.Date, pass.Note);
            }

            return true;
        }

        /// <summary>
        /// Late-cost rule 1: what is for goods that had left before the change stays where the late cost was booked. Of the rest, freight
        /// goes to the whole layer of the change and a price difference only to what is left of it.
        /// </summary>
        private void KeepRule1(StockMovementRow row, StockMovementLine charge, decimal rest, string? note)
        {
            var key = (Change()!.Value.Version, 1);
            var kept = 0m;
            if (LayerRow(key.Version, 1) is not { } layer)
            {
                // Nothing was on hand at the change.
            }
            else if (charge.LandedCost || row.Kind == StockMovementKind.LandedCost)
            {
                kept = rest;
                AddToChangedLayer(rest, row.PostingDate, note);
            }
            else if (_layers.FirstOrDefault(l => (l.Opened.Version, l.Opened.Line) == key) is { } open)
            {
                kept = Math.Max(InventoryRules.Round(rest * open.QuantityLeft / open.Opened.QuantityIn, _currency), -open.ValueLeft);
                open.ValueLeft += kept;
                _layerValues.Add(new CostTake(key.Version, 1, 0m, kept));
                _layerRows[key] = layer with { BaseLeft = layer.BaseLeft + kept };
                _layersChanged.Add(key);
            }

            Forwarded(row.PostingDate, Inventory(Self, kept - charge.Value));
            Forwarded(row.PostingDate, OffsetPosting(RouteOf(charge), charge.Value - kept));
            _revaluation += kept - charge.Value;
        }

        /// <summary>
        /// What late costs give the goods that were on hand at the change: its layer's R, spread over all its units and forwarded to its takes.
        /// Where nothing was on hand, the item's adjustment account gets it, as the change gave it what a sold-out pool still held (E19).
        /// </summary>
        private void AddToChangedLayer(decimal amount, DateOnly date, string? note)
        {
            if (amount == 0m)
            {
                return;
            }

            var self = new StockLineRef(_item.No, _location, Change()!.Value.Version, 1);
            var known = CurrentLine(self);
            _costLines[(self.Version, 1)] = known with { Actual = known.Actual with { Material = known.Actual.Material + amount } };
            _costLinesChanged.Add((self.Version, 1));
            if (LayerRow(self.Version, 1) is not { QuantityIn: > 0m } layer)
            {
                Forwarded(date, Inventory(Self, -amount));
                Forwarded(date, OffsetPosting(new Route(null, false, null, Dimensions.None, null, null), amount));
                _revaluation -= amount;
                return;
            }

            _layerRows[(self.Version, 1)] = layer with { Revaluation = layer.Revaluation + amount, Cursor = 1 };
            _layersChanged.Add((self.Version, 1));
            if (CostNotes.Join(new[] { _notes.GetValueOrDefault((self.Version, 1)), note }.OfType<string>().SelectMany(CostNotes.Chains)) is { } joined)
            {
                _notes[(self.Version, 1)] = joined;
            }

            Enqueue(self.Version, 1, date);
        }

        /// <summary>
        /// A taking of before the change got a late cost: the goods that came back after the change bring their part to their layers, out of
        /// the account the taking's went to.
        /// </summary>
        private void BringBackAgain(StockLineRef taken, StockMovementLine line, DateOnly date, string? note)
        {
            var route = RouteOf(line);
            foreach (var follower in CostLine(taken.Version, taken.Line)?.Followers ?? [])
            {
                if (!SameStream(follower, _item.No, _location) || follower.Version < Change()!.Value.Version || LayerRow(follower.Version, follower.Line) is not { } layer
                    || LateBroughtBack(taken, follower) - LateOf(follower) is not (var e and not 0m))
                {
                    continue;
                }

                var back = Row(follower)!.PostingDate is var posted && posted > date ? posted : date;
                _layerRows[(follower.Version, follower.Line)] = layer with { Revaluation = layer.Revaluation + e, Cursor = 1 };
                _layersChanged.Add((follower.Version, follower.Line));
                if (note is not null)
                {
                    _notes[(follower.Version, follower.Line)] = note;
                }

                Forwarded(back, Inventory(Self, e));
                Forwarded(back, OffsetPosting(route, -e));
                if (route.CostObject is { Kind: CostObjectKinds.ProductionOrder } order)
                {
                    Notify(InventoryM2Streams.ProductionTarget(order.Id), back, new CostNoticeLine(follower.Version, follower.Line, new CostElements(Material: -e)));
                }

                _revaluation += e;
                AddLate(follower, e);
                Enqueue(follower.Version, follower.Line, back);
            }
        }

        private void AddLate(StockLineRef line, decimal d)
        {
            var known = CurrentLine(line);
            _costLines[(line.Version, line.Line)] = known with { Actual = known.Actual with { Material = known.Actual.Material + d }, Late = LateOf(line) + d };
            _costLinesChanged.Add((line.Version, line.Line));
        }

        /// <summary>What a taking of before the change still had out at the change.</summary>
        private decimal OutAtChange(StockLineRef taken) =>
            Net(Math.Abs(Line(taken)!.Quantity), [.. (CostLine(taken.Version, taken.Line)?.Followers ?? []).Where(f => SameStream(f, _item.No, _location) && f.Version < Change()!.Value.Version)]);

        /// <summary>
        /// What was on hand, and its late part, before a costed line: as the line before it left them. Lines costed before #923 do not
        /// say the quantity; it is then worked out back from the next line that does, or from the pool. Null when the batch has no
        /// line left for that search: it goes on in the next one.
        /// </summary>
        private (decimal OnHand, decimal Late)? Before(CostForwarding pass)
        {
            var (version, number) = (pass.Version, pass.Line);
            StockLineRef? previous = number > 1 ? new StockLineRef(_item.No, _location, version, number - 1)
                : version > 1 && Row(new StockLineRef(_item.No, _location, version - 1, 1)) is { Lines.Count: > 0 } row ? new StockLineRef(_item.No, _location, version - 1, row.Lines.Count)
                : null;
            if (previous is null)
            {
                return (0m, 0m);
            }

            var late = PoolLateOf(previous);
            if ((pass.OnHand ?? CostedRow(previous).OnHand) is { } known)
            {
                return (known, late);
            }

            var search = pass.Search ?? new CostQuantitySearch(version, number, 0m);
            if (OnHandBefore(ref search, LastOnAverage) is { } onHand)
            {
                return (onHand, late);
            }

            Pass(pass with { Search = search });
            return null;
        }

        /// <summary>
        /// The quantity on hand before the line where the search began: worked out back from the next line up to version <paramref name="last"/>
        /// that records it, or from the pool or the layer of the change. Null when the batch may read no more lines: <paramref name="search"/>
        /// then says where the next one goes on.
        /// </summary>
        private decimal? OnHandBefore(ref CostQuantitySearch search, long last)
        {
            var since = search.Quantity;
            for (var v = search.Version; v <= last; v++)
            {
                ReadAhead(v);
                var lines = Row(new StockLineRef(_item.No, _location, v, 1))?.Lines ?? [];
                for (var n = v == search.Version ? search.Line : 1; n <= lines.Count; n++)
                {
                    if (_linesLeft == 0 || Full)
                    {
                        search = new CostQuantitySearch(v, n, since);
                        return null;
                    }

                    _linesLeft--;
                    since += lines[n - 1].Valuation is StockValuation.Stated or StockValuation.Follows or StockValuation.Outbound or StockValuation.Fixed ? lines[n - 1].Quantity : 0m;
                    if (CostedRow(new StockLineRef(_item.No, _location, v, n)).OnHand is { } after)
                    {
                        return after - since;
                    }
                }
            }

            return (_average ? _poolQuantity : LayerRow(LastOnAverage, 1)?.QuantityIn ?? 0m) - since;
        }

        private const int LinesReadAhead = 20;

        /// <summary>Names the movements the pass comes to next, and what it reads of a movement of one line (ADR 0047: a hint only).</summary>
        private void ReadAhead(long version)
        {
            if (version % LinesReadAhead == 0 && version <= LastOnAverage)
            {
                ReadSoon(version, (int)Math.Min(LinesReadAhead, LastOnAverage - version + 1));
            }
        }

        /// <summary>The same for a pass that goes back, no further than after <paramref name="until"/>.</summary>
        private void ReadBehind(long version, long until)
        {
            if (version % LinesReadAhead == 0)
            {
                var first = Math.Max(version - LinesReadAhead + 1, until + 1);
                ReadSoon(first, (int)(version - first + 1));
            }
        }

        private void ReadSoon(long version, int count) =>
            _reads.Prefetch(
            [
                .. Enumerable.Range(0, count).SelectMany(i => (StreamId[])
                [
                    InventoryStreams.Movement(_company, _item.No, _location, version + i), InventoryStreams.CostMovement(_company, _item.No, _location, version + i, 1),
                    InventoryM2Streams.CostLine(_company, _item.No, _location, version + i, 1),
                ]),
            ]);

        /// <summary>Continues a pending forwarding from its cursor. A pass over lines costed on average is there from the state.</summary>
        public void Continue(CostForwarding pending)
        {
            if (!_average && pending.Origin is null)
            {
                Enqueue(pending.Version, pending.Line, pending.Date);
            }
        }

        private void Enqueue(long version, int line, DateOnly date)
        {
            var at = _queue.FindIndex(q => q.Version == version && q.Line == line);
            if (at >= 0)
            {
                _queue[at] = (version, line, date > _queue[at].Date ? date : _queue[at].Date);
                return;
            }

            _queue.Add((version, line, date));
        }

        /// <summary>From here on the batch passes late costs on. All that it passes on counts together, in takes and in names.</summary>
        private void StartPassingOn()
        {
            if (_mostNames > 0)
            {
                return;
            }

            _takesLeft = MaxForwardTakes;
            _mostNames = _options.PageBudget is { } names ? Names + names : Math.Max(ForwardFootprint, Names + MinForwardNames);
        }

        /// <summary>True when the batch passes no more late cost on: it has reached its number of takes or of names.</summary>
        private bool Full => _takesLeft == 0 || Names >= _mostNames;

        /// <summary>
        /// Forwards the queued layers' revaluations to their takes (and on to followers' layers), one layer after another, until the batch
        /// is <see cref="Full"/>. The first take is reached unless the batch was full before; the takes left wait in the state for the next batch (#1005).
        /// </summary>
        public void ForwardAll()
        {
            StartPassingOn();
            while (_queue.Count > 0)
            {
                var (version, line, date) = _queue[0];
                _queue.RemoveAt(0);
                if (!Full || _layersChanged.Contains((version, line)))
                {
                    ForwardLayer(version, line, date);
                }

                // Else it waits in the state already and nothing changed it here, so its row is not even read.
            }
        }

        private void ForwardLayer(long version, int line, DateOnly date)
        {
            if (LayerRow(version, line) is not { } row)
            {
                return;
            }

            var j = row.Cursor <= 0 ? 1 : row.Cursor;
            for (; j <= row.Takes && !Full; j++)
            {
                _takesLeft--;
                if (TakeRow(version, line, j) is not { } take)
                {
                    continue;
                }

                var before = take.Cumulative - take.Quantity;
                var share = Share(row.Revaluation, take.Cumulative, row.QuantityIn) - Share(row.Revaluation, before, row.QuantityIn);
                if (share == take.ShareForwarded)
                {
                    continue;
                }

                var takeRow = Row(take.Take);
                var takeDate = takeRow?.PostingDate ?? date;
                _shares.Add(new CostForwardedShare(
                    version,
                    line,
                    _layers.FirstOrDefault(l => l.Opened.Version == version && l.Opened.Line == line)?.Opened.DocumentNo ?? Row(new StockLineRef(_item.No, _location, version, line))?.DocumentNo,
                    take.Take,
                    takeRow?.DocumentNo,
                    takeRow?.PostingDate,
                    share - take.ShareForwarded,
                    _notes.GetValueOrDefault((version, line))));
                ForwardTake(take.Take, take.ShareForwarded, share, takeDate > date ? takeDate : date, Hop(_notes.GetValueOrDefault((version, line)), takeRow?.DocumentNo, take.Take));
                _takeRows[(version, line, j)] = take with { ShareForwarded = share };
            }

            var cursor = j <= row.Takes ? j : 0;
            row = LayerRow(version, line)!;
            _layerRows[(version, line)] = row with { Cursor = cursor, RevaluationLeft = row.Revaluation - Share(row.Revaluation, row.QuantityTaken, row.QuantityIn) };
            _layersChanged.Add((version, line));
            var waited = _pending.Find(p => p.Version == version && p.Line == line);
            _pending.RemoveAll(p => p.Version == version && p.Line == line);
            if (cursor != 0)
            {
                // The takes left get what they have not had yet, so it is dated no earlier than what waited here or this late cost (#976).
                _pending.Add(new CostForwarding(version, line, waited is not null && waited.Date > date ? waited.Date : date) { Note = _notes.GetValueOrDefault((version, line)) });
            }
        }

        /// <summary>
        /// One take's change of share d = new − old: inventory against the take's offset (COGS with the customer, the issue's
        /// offset, WIP with a notice to the order, or the paired stream's inventory with a notice to it); the part a
        /// same-stream follower brought back, round(share × returned / taken) cumulative over the followers, goes to that
        /// follower's layer as R and is forwarded from there. An average take's share is for what is still out only.
        /// </summary>
        private void ForwardTake(StockLineRef take, decimal old, decimal share, DateOnly date, string? note = null, Route? to = null)
        {
            if (Line(take) is not { } line)
            {
                return;
            }

            var d = share - old;
            var route = to ?? RouteOf(line);
            Charge(take, line, route, d, date, note);
            AddToLine(take.Version, take.Line, d);
            if (ReversesEarlierReturn(line))
            {
                TookAgain(line, d);
                var shipped = Line(line.Paired!)!.Paired!;
                BringBackAgain(shipped, Line(shipped)!, date, note);
            }

            var followers = CostLine(take.Version, take.Line)?.Followers ?? [];
            var taken = Math.Abs(line.Quantity);
            if (_average || followers.Count == 0 || taken == 0m || route.Cross is not null || route.Skip)
            {
                return;
            }

            var (had, gets) = (Split(followers, old, taken), Split(followers, share, taken));
            for (var i = 0; i < followers.Count; i++)
            {
                var follower = followers[i];
                var e = gets[i] - had[i];
                if (e == 0m || LayerRow(follower.Version, follower.Line) is not { } layer)
                {
                    continue;
                }

                // The follower's part is dated no earlier than the follower itself (review N1): a notice to the order dated
                // before its reversal row would name a line the order has not costed yet.
                var followerDate = Row(follower)?.PostingDate is { } posted && posted > date ? posted : date;
                _layerRows[(follower.Version, follower.Line)] = layer with { Revaluation = layer.Revaluation + e, Cursor = 1 };
                _layersChanged.Add((follower.Version, follower.Line));
                Forwarded(followerDate, Inventory(Self, e));
                Forwarded(followerDate, OffsetPosting(route, -e));
                if (route.CostObject is { Kind: CostObjectKinds.ProductionOrder } order)
                {
                    // A reversed consumption: its follower takes e out of WIP, so the order hears it on the reversal's line,
                    // as part B's Offset tells it (review M3).
                    Notify(InventoryM2Streams.ProductionTarget(order.Id), followerDate, new CostNoticeLine(follower.Version, follower.Line, new CostElements(Material: -e)));
                }

                _revaluation += e;
                AddToLine(follower.Version, follower.Line, e);
                Enqueue(follower.Version, follower.Line, followerDate);
            }
        }

        /// <summary>
        /// A costed line's cost changed by <paramref name="d"/>: inventory against <paramref name="route"/>, with a notice to the paired
        /// stream or to the order.
        /// </summary>
        private void Charge(StockLineRef take, StockMovementLine line, Route route, decimal d, DateOnly date, string? note)
        {
            if (route.Cross is { } cross)
            {
                Forwarded(date, Inventory(Self, -d));
                Forwarded(date, Inventory(cross, d));
                if (line.Valuation == StockValuation.Outbound)
                {
                    // A transfer-out: the paired transfer-in's layer gets the share.
                    Notify(InventoryM2Streams.StockTarget(cross.ItemNo, cross.LocationCode), date, new CostNoticeLine(line.Paired!.Version, line.Paired.Line, new CostElements(Material: d)) { Note = note });
                }
                else
                {
                    // A transfer reversal: the share goes to the source's follows line that brought it back (review M2). Until
                    // that line is costed it is no follower here, and it reads this line's actual with the share included.
                    foreach (var follower in CostLine(take.Version, take.Line)?.Followers ?? [])
                    {
                        if (!SameStream(follower, _item.No, _location))
                        {
                            Notify(InventoryM2Streams.StockTarget(cross.ItemNo, cross.LocationCode), date, new CostNoticeLine(follower.Version, follower.Line, new CostElements(Material: d)) { Note = note });
                        }
                    }
                }

                if (!_dependants.Contains(cross))
                {
                    _dependants.Add(cross);
                }

                _revaluation -= d;
            }
            else if (!route.Skip)
            {
                Forwarded(date, Inventory(Self, -d));
                var sale = line.Valuation == StockValuation.Outbound && route.Party is not null ? Row(take) : null;
                Forwarded(date, OffsetPosting(route, d) with { SaleDate = sale?.PostingDate, SaleDocumentNo = sale?.DocumentNo });
                if (route.CostObject is { Kind: CostObjectKinds.ProductionOrder } order)
                {
                    Notify(InventoryM2Streams.ProductionTarget(order.Id), date, new CostNoticeLine(take.Version, take.Line, new CostElements(Material: d)) { Note = note });
                }

                _revaluation -= d;
            }
        }

        private void Forwarded(DateOnly date, Posting posting)
        {
            if (posting.Amount != 0m)
            {
                _forwarded.Add((date, posting));
                _unread += posting.SaleDocumentNo is null ? 0 : 1; // The sale's COGS adjustment record.
            }
        }

        private Posting Inventory(StockStreamRef stock, decimal amount) =>
            new(Setup().InventoryAccount, amount, Dimensions.None, null, new StockRef(stock.ItemNo, stock.LocationCode), _item.Description);

        private Posting OffsetPosting(Route route, decimal amount)
        {
            var account = route.Account ?? Setup().AdjustmentAccount;
            return new Posting(account, amount, route.Dimensions, route.Party, null, InventoryRules.AccountName(_company, account, _reads)) { CostObject = route.CostObject };
        }

        private InventoryPostingSetupState Setup() => _setup ??= InventoryRules.Setup(_company, _item.ProductGroup, _reads)
            ?? throw new InvalidOperationException($"Item {_item.No} moved, so its inventory posting setup exists.");

        private void Notify(string target, DateOnly date, CostNoticeLine line)
        {
            if (!_notices.TryGetValue((target, date), out var lines))
            {
                lines = [];
                _notices[(target, date)] = lines;
                _noticeOrder.Add((target, date));
                _unread += _notified.Add(target) ? 1 : 0; // The target's inbox; below, a notice for every 500 lines.
            }

            _unread += lines.Count % MaxBatchLines == 0 ? 1 : 0;
            lines.Add(line);
        }

        // --- rows ---------------------------------------------------------------------------------------------------

        /// <summary>A layer's row: changed in this batch, stored, or (a layer opened before part C) made from the open layer.</summary>
        private CostLayerState? LayerRow(long version, int line)
        {
            if (_layerRows.TryGetValue((version, line), out var known))
            {
                return known;
            }

            var row = _reads.Get<CostLayerState>(InventoryM2Streams.CostLayer(_company, _item.No, _location, version, line));
            if (row is null && _layers.FirstOrDefault(l => l.Opened.Version == version && l.Opened.Line == line) is { } open)
            {
                row = new CostLayerState(_item.No, _location, version, line, open.Opened.QuantityIn, open.Opened.ValueIn, open.QuantityLeft, open.ValueLeft, 0m, 0m, 0, open.Opened.QuantityIn - open.QuantityLeft, 0);
            }

            _layerRows[(version, line)] = row;
            return row;
        }

        private CostTakeState? TakeRow(long version, int line, int n) =>
            _takeRows.TryGetValue((version, line, n), out var known)
                ? known
                : _reads.Get<CostTakeState>(InventoryM2Streams.CostTake(_company, _item.No, _location, version, line, n));

        private CostLineState? CostLine(long version, int line)
        {
            if (_costLines.TryGetValue((version, line), out var known))
            {
                return known;
            }

            var row = _reads.Get<CostLineState>(InventoryM2Streams.CostLine(_company, _item.No, _location, version, line));
            _costLines[(version, line)] = row;
            return row;
        }

        private void SetLine(long version, int line, decimal actual)
        {
            var row = CostLine(version, line);
            _costLines[(version, line)] = (row ?? new CostLineState(Target, version, line, new CostElements())) with { Actual = new CostElements(Material: actual) };
            _costLinesChanged.Add((version, line));
        }

        private void AddToLine(long version, int line, decimal delta)
        {
            var row = CurrentLine(new StockLineRef(_item.No, _location, version, line));
            _costLines[(version, line)] = row with { Actual = row.Actual with { Material = row.Actual.Material + delta }, Later = row.Later + delta };
            _costLinesChanged.Add((version, line));
            ChangedAt(version);
        }

        private void ChangedAt(long version)
        {
            if (_average && version > (_changedTo ?? 0))
            {
                _changedTo = version;
            }
        }

        /// <summary>
        /// A share of a late cost that stays in the pool or was posted for another line: it is noted for goods that may leave or come
        /// back later, and is no part of this line's actual cost.
        /// </summary>
        private void NoteLater(StockLineRef line, decimal share)
        {
            var row = CurrentLine(line);
            _costLines[(line.Version, line.Line)] = row with { Later = (row.Later ?? 0m) + share };
            _costLinesChanged.Add((line.Version, line.Line));
        }

        private void AddFollower(StockLineRef source, StockLineRef follower)
        {
            var row = CurrentLine(source);
            _costLines[(source.Version, source.Line)] = row with { Followers = [.. row.Followers.Append(follower).OrderBy(f => SameStream(f, source.ItemNo, source.LocationCode) ? f.Version : long.MaxValue)] };
            _costLinesChanged.Add((source.Version, source.Line));
        }

        private CostLineState CurrentLine(StockLineRef line) => Current(line, CostLine(line.Version, line.Line));

        /// <summary>
        /// A costed line's row with its current actual cost, made from its cost movement row when there is none.
        /// <see cref="CostLineState.Later"/> is set on average, and for a taking that was costed on average before the item became
        /// FIFO: null would say that its actual cost is only what came later, as in a row written before #911.
        /// </summary>
        private CostLineState Current(StockLineRef line, CostLineState? row)
        {
            if (row is not null && (row.Later is not null || !(_average || (_changeRead && SameStream(line, _item.No, _location) && IsEarlier(line)))))
            {
                return row;
            }

            var (actual, takes, _) = CostOf(line);
            var costed = CostedRow(line);
            var pooled = takes.Count == 0 && Line(line)?.Valuation is StockValuation.Outbound or StockValuation.Fixed;
            if (row is null)
            {
                return new CostLineState(InventoryM2Streams.StockTarget(line.ItemNo, line.LocationCode), line.Version, line.Line, new CostElements(Material: actual))
                {
                    Later = _average || pooled ? 0m : null,
                    Late = costed.Late == 0m ? null : costed.Late,
                    PoolLate = costed.PoolLate == 0m ? null : costed.PoolLate,
                };
            }

            return pooled
                ? row with { Actual = new CostElements(Material: actual + row.Actual.Total), Later = row.Actual.Total }
                : row with { Later = 0m };
        }

        // --- the result -----------------------------------------------------------------------------------------------

        /// <summary>The CA entry's lines: one inventory line per stock reference, the offsets grouped per account, dimension set and party; zeros left out.</summary>
        public List<Posting> Postings()
        {
            var postings = new List<Posting>();
            if (_inventory.Count == 0 && _offsets.Count == 0)
            {
                return postings;
            }

            foreach (var stock in _inventory.Select(i => i.Stock).Distinct())
            {
                var amount = _inventory.Where(i => i.Stock == stock).Sum(i => i.Amount);
                if (amount != 0)
                {
                    postings.Add(Inventory(stock, amount));
                }
            }

            var offsets = new List<(string Account, Dimensions Dimensions, PartyRef? Party, CostObjectRef? CostObject)>();
            var amounts = new Dictionary<(string Account, Dimensions Dimensions, PartyRef? Party, CostObjectRef? CostObject), decimal>();
            foreach (var (account, dimensions, party, costObject, amount) in _offsets)
            {
                var key = (account ?? Setup().AdjustmentAccount, dimensions, party, costObject);
                if (!amounts.ContainsKey(key))
                {
                    amounts[key] = 0m;
                    offsets.Add(key);
                }

                amounts[key] += amount;
            }

            foreach (var key in offsets.Where(k => amounts[k] != 0))
            {
                postings.Add(new Posting(key.Account, amounts[key], key.Dimensions, key.Party, null, InventoryRules.AccountName(_company, key.Account, _reads)) { CostObject = key.CostObject });
            }

            return postings;
        }

        /// <summary>The dates of the forwarded shares, oldest first.</summary>
        public IEnumerable<DateOnly> ForwardedDates() => _forwarded.Select(f => f.Date).Distinct().Order();

        /// <summary>The forwarded shares per date, oldest first, one line each (a share and its follower's part are not netted).</summary>
        public IEnumerable<(DateOnly Date, IReadOnlyList<Posting> Lines)> Forwarded() =>
            _forwarded.GroupBy(f => f.Date).OrderBy(g => g.Key).Select(g => (g.Key, (IReadOnlyList<Posting>)[.. g.Select(f => f.Posting)]));

        public CostApplied Applied(long from, long to, DateOnly movementDate, DateOnly? entryDate, string? documentNo) =>
            new(_item.No, _location, from, to, movementDate, entryDate, documentNo, [.. _lines], [.. _opened], [.. _dependants])
            {
                Notified = [.. _noticeOrder.Select(n => n.Target).Distinct()],
                Shares = [.. _shares],
                Revaluation = _revaluation,
                PoolRevaluation = _poolRevaluation,
                Forwarding = [.. _charges, .. _passes.Values, .. _earlier, .. _pending],
                LayerValues = _layerValues.Count == 0 ? null : [.. _layerValues],
                PoolLate = _late == _lateBefore ? null : _late,
                BackListedFrom = _backListedFrom == _backListedBefore ? null : _backListedFrom,
                ChangedTo = _changedTo,
            };

        /// <summary>Adds the rows the batch changed and its notices (per target, one per date) to a decision.</summary>
        public Decision Records(Decision decision, DateOnly date)
        {
            foreach (var key in _layersChanged)
            {
                if (_layerRows[key] is { } row)
                {
                    decision = decision.AndSave(InventoryM2Streams.CostLayer(_company, _item.No, _location, key.Version, key.Line), row);
                }
            }

            foreach (var (key, take) in _takeRows)
            {
                decision = decision.AndSave(InventoryM2Streams.CostTake(_company, _item.No, _location, key.Version, key.Line, key.N), take);
            }

            foreach (var key in _costLinesChanged)
            {
                if (_costLines[key] is { } line)
                {
                    decision = decision.AndSave(InventoryM2Streams.CostLine(_company, _item.No, _location, key.Version, key.Line), line);
                }
            }

            foreach (var (source, line) in _crossFollowed)
            {
                decision = decision.AndSave(InventoryM2Streams.CostLine(_company, source.ItemNo, source.LocationCode, source.Version, source.Line), line);
            }

            foreach (var target in _noticeOrder.Select(n => n.Target).Distinct())
            {
                var runs = _noticeOrder.Where(n => n.Target == target).Select(n => (n.Date, (IReadOnlyList<CostNoticeLine>)_notices[n]));
                decision = CostNotices.SendAll(_company, target, Target, runs, decision, _reads);
            }

            return decision;
        }
    }
}
