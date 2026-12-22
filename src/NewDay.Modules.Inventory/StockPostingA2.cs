using System.Globalization;
using NewDay.Kernel;
using NewDay.Modules.Finance;

namespace NewDay.Modules.Inventory;

/// <summary>
/// Part A2 of the stock postings (docs/specs/inventory.md, "Stock documents and movements", "Reversal"):
/// <c>stock.post-transfer</c>, <c>stock.move-bins</c>, <c>stock.post-count</c> and the reversal of each. Pure, like the
/// receipt and issue: every stock stream and serial row a posting touches is read with a version read, so two postings
/// that take the same stock cannot both commit.
/// </summary>
internal static partial class StockPosting
{
    // --- transfers -----------------------------------------------------------------------------------------------

    /// <summary>A checked transfer or bin move line.</summary>
    private sealed record MoveLine(
        int Index,
        ItemState Item,
        InventoryPostingSetupState? Setup,
        decimal Quantity,
        string? FromBin,
        string? ToBin,
        string? Lot,
        DateOnly? LotExpiry,
        IReadOnlyList<string>? Serials,
        decimal Value = 0m,
        decimal? InValue = null)
    {
        /// <summary>The value the destination gets: the source's value, or a standard stream's rule value (MF46).</summary>
        public decimal Received => InValue ?? Value;
    }

    public static Decision Transfer(PostStockTransfer c, IReadContext reads)
    {
        if (Header(reads, c.Lines?.Count ?? 0) is { } refused)
        {
            return refused;
        }

        var company = reads.Context.Company;
        var currency = InventoryRules.AccountingCurrency(reads)!.Value;
        var errors = new List<TypedError>();
        var from = TransferLocation(company, c.FromLocationCode, "fromLocationCode", reads, errors);
        var to = TransferLocation(company, c.ToLocationCode, "toLocationCode", reads, errors);
        if (from is not null && to is not null && from.Code == to.Code)
        {
            errors.Add(new TypedError(InventoryErrors.SameLocation, "A transfer needs two different locations.", "toLocationCode", "transfer-between-locations", args: ErrorArgs.Of(("location", to.Code))));
        }

        if (errors.Count > 0)
        {
            return Decision.Refuse(errors);
        }

        var lines = CheckMoveLines(company, c.Lines!.Select(l => (l.ItemNo, l.Quantity, l.FromBin, l.ToBin, l.Lot, l.Serials)).ToArray(), from!, to!, needsSetup: true, reads, errors);
        if (InventoryRules.CheckPeriod(company, c.PostingDate, InventoryRules.Name<PostStockTransfer>(), reads) is { } period)
        {
            errors.Add(period);
        }

        var sources = Streams(company, lines.Select(l => l.Item.No), from!.Code, c.PostingDate, reads, errors);
        var targets = Streams(company, lines.Select(l => l.Item.No), to!.Code, c.PostingDate, reads, errors)
            .ToDictionary(s => s.Key, s => s.Value.NotFirstOfItem(), StringComparer.Ordinal);

        // Values in line order: each line takes round(V × q / Q) of what the source has left (the last unit takes V), and
        // the destination gets exactly that value.
        var valued = new List<MoveLine>();
        foreach (var l in lines)
        {
            var source = sources[l.Item.No];
            var available = source.Bucket(l.FromBin, l.Lot);
            if (l.Quantity > available)
            {
                errors.Add(Insufficient(l.Item.No, from.Code, l.FromBin, l.Lot, l.Serials, available, l.Quantity, Path(l.Index) + ".quantity"));
                continue;
            }

            if (source.CheckReserved(l.Lot, l.Quantity, null, Path(l.Index) + ".quantity") is { } reserved)
            {
                errors.Add(reserved);
                continue;
            }

            // A standard item leaves at the source's rule and arrives at the destination's; the cent between goes to the
            // adjustment account (MF46).
            var target = targets[l.Item.No];
            var value = source.OutProvisional(l.Quantity, l.Lot, l.Serials);
            var received = target.Standard is not null ? target.InValue(l.Quantity) : value;
            source.Take(l.FromBin, l.Lot, l.Quantity, value);
            target.Put(l.ToBin, l.Lot, l.Quantity, received);
            valued.Add(l with { Value = value, InValue = received });
        }

        if (errors.Count > 0)
        {
            return Decision.Refuse(errors);
        }

        var series = InventoryNumberSeries.For(reads, InventoryNumberSeries.StockKind, InventoryNumberSeries.Stock, InventoryRules.Name<PostStockTransfer>(), null, c.PostingDate, c.FromLocationCode);
        return Decision.WithNumber(series, number =>
        {
            var no = number.Value;
            var outs = Fresh(sources);
            var ins = Fresh(targets);
            var posted = new List<StockTransferPostedLine>();
            var journal = new JournalLines(no, c.PostingDate, currency);
            foreach (var l in valued)
            {
                var source = outs[l.Item.No];
                var target = ins[l.Item.No];
                var outLine = source.Lines.Count + 1;
                var inLine = target.Lines.Count + 1;
                source.Add(new StockMovementLine(l.FromBin, l.Lot, null, l.Serials, -l.Quantity, -l.Value, StockValuation.Outbound, null, null, new StockLineRef(l.Item.No, to.Code, target.Version, inLine)));
                target.Add(new StockMovementLine(l.ToBin, l.Lot, l.LotExpiry, l.Serials, l.Quantity, l.Received, StockValuation.Follows, null, null, new StockLineRef(l.Item.No, from.Code, source.Version, outLine)));
                posted.Add(new StockTransferPostedLine(l.Item.No, l.Quantity, l.Value, l.FromBin, l.ToBin, l.Lot, l.Serials, source.Version, outLine, target.Version, inLine));
                journal.Inventory(l.Setup!.InventoryAccount, l.Received, new StockRef(l.Item.No, to.Code), l.Item.Description);
                journal.Inventory(l.Setup.InventoryAccount, -l.Value, new StockRef(l.Item.No, from.Code), l.Item.Description);
                if (l.Received != l.Value)
                {
                    journal.Offset(l.Setup.AdjustmentAccount, l.Value - l.Received, Dimensions.None, InventoryRules.AccountName(company, l.Setup.AdjustmentAccount, reads));
                }
            }

            // The transfer-out is written first, then the transfer-in (the serial rows end where the transfer-in puts them).
            var decision = Decision.Emit(InventoryStreams.Document(company, no), new StockTransferPosted(no, c.PostingDate, from.Code, to.Code, posted));
            decision = EmitMovements(decision, [.. outs.Values.Select(s => (s, StockMovementKind.TransferOut)), .. ins.Values.Select(s => (s, StockMovementKind.TransferIn))], no, c.PostingDate);
            return journal.Build() is { } entry ? decision.AndPost(entry) : decision;
        });
    }

    /// <summary>A transfer's location: it exists and is not blocked; the errors name <paramref name="field"/>.</summary>
    private static LocationState? TransferLocation(CompanyId company, string code, string field, IReadContext reads, List<TypedError> errors)
    {
        var location = InventoryRules.Location(company, code, reads);
        if (location is null)
        {
            errors.Add(InventoryRules.LocationNotFound(code, field));
            return null;
        }

        if (location.Blocked)
        {
            errors.Add(new TypedError(InventoryErrors.LocationBlocked, $"Location {code} is blocked.", field, "location-not-blocked", args: ErrorArgs.Of(("location", code))));
            return null;
        }

        return location;
    }

    /// <summary>
    /// The line rules of a transfer or bin move: the item, the quantity, the bins at both ends, the lot and the serials
    /// (each in the source bin). Returns the lines whose source side checked out, so their availability is checked too
    /// even when the destination side was refused; every refusal goes to <paramref name="errors"/>.
    /// </summary>
    private static List<MoveLine> CheckMoveLines(
        CompanyId company,
        IReadOnlyList<(string ItemNo, decimal Quantity, string? FromBin, string? ToBin, string? Lot, IReadOnlyList<string>? Serials)> lines,
        LocationState from,
        LocationState to,
        bool needsSetup,
        IReadContext reads,
        List<TypedError> errors)
    {
        var checkedLines = new List<MoveLine>();
        var serialsSeen = new HashSet<(string Item, string Serial)>();
        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            var at = Path(i);
            var lineErrors = new List<TypedError>();
            var item = CheckItem(company, line.ItemNo, at, reads, lineErrors);
            CheckQuantity(line.Quantity, item, at, lineErrors);
            var setup = item is null || !needsSetup ? null : CheckSetup(company, item, at, reads, lineErrors);
            CheckBin(from, line.FromBin, inbound: false, at, lineErrors, "fromBin");
            if (item is not null)
            {
                CheckLot(item, line.Lot, at, lineErrors);
                CheckSerials(item, line.Quantity, line.Serials, at, serialsSeen, lineErrors);
                if (item.Tracking == ItemTracking.Serial && line.Serials is { } serials && !lineErrors.Any(e => e.Field?.StartsWith(at + ".serials", StringComparison.Ordinal) == true))
                {
                    for (var j = 0; j < serials.Count; j++)
                    {
                        var held = reads.Get<StockSerialState>(InventoryStreams.Serial(company, item.No, serials[j]));
                        if (held is not { InStock: true } || held.LocationCode != from.Code || held.Bin != line.FromBin)
                        {
                            lineErrors.Add(SerialNotInStock(serials[j], held, string.Create(CultureInfo.InvariantCulture, $"{at}.serials[{j}]")));
                        }
                    }
                }
            }

            // The destination side: a refusal there does not keep the source side from being checked for stock.
            var toErrors = new List<TypedError>();
            if (from.Code == to.Code && line.FromBin is not null && line.FromBin == line.ToBin)
            {
                toErrors.Add(new TypedError(InventoryErrors.SameBin, "A bin move needs two different bins.", at + ".toBin", "move-between-bins", args: ErrorArgs.Of(("bin", line.ToBin))));
            }
            else
            {
                CheckBin(to, line.ToBin, inbound: true, at, toErrors, "toBin");
            }

            errors.AddRange(lineErrors);
            errors.AddRange(toErrors);
            if (lineErrors.Count == 0)
            {
                var expiry = line.Lot is { } lot ? LotExpiry(company, item!.No, lot, reads) : null;
                checkedLines.Add(new MoveLine(i, item!, setup, line.Quantity, line.FromBin, line.ToBin, line.Lot, expiry, line.Serials));
            }
        }

        return checkedLines;
    }

    /// <summary>A lot's expiry (fixed at its first receipt), as a value read; an inbound line carries it to its new bucket.</summary>
    private static DateOnly? LotExpiry(CompanyId company, string item, string lot, IReadContext reads) =>
        reads.Use<StockLotState, DateOnly?>(InventoryStreams.Lot(company, item, lot), l => l?.Expiry);

    /// <summary>Fresh working copies of checked streams, so a continuation that runs twice starts from the same state.</summary>
    private static Dictionary<string, StreamWork> Fresh(Dictionary<string, StreamWork> streams) =>
        streams.ToDictionary(s => s.Key, s => s.Value.Copy(), StringComparer.Ordinal);

    /// <summary>One <c>stock.movement-posted</c> per stream with lines, in the order given.</summary>
    private static Decision EmitMovements(Decision decision, IEnumerable<(StreamWork Stream, StockMovementKind Kind)> streams, string no, DateOnly date)
    {
        foreach (var (stream, kind) in streams)
        {
            if (stream.Lines.Count > 0)
            {
                decision = decision.AndEmit(stream.Stream, new StockMovementPosted(
                    stream.Item, stream.Location, no, kind, date, stream.Version, stream.Version == 1, stream.FirstOfItem && kind != StockMovementKind.Reversal, [.. stream.Lines]) { Specific = stream.Specific, LengthIsQuantity = stream.LengthIsQuantity });
            }
        }

        return decision;
    }

    // --- bin moves -----------------------------------------------------------------------------------------------

    public static Decision MoveBins(MoveStockBins c, IReadContext reads)
    {
        if (Header(reads, c.Lines?.Count ?? 0) is { } refused)
        {
            return refused;
        }

        var company = reads.Context.Company;
        var location = LocationFor(company, c.LocationCode, reads, out var locationError);
        if (locationError is not null)
        {
            return Decision.Refuse(locationError);
        }

        if (!location!.BinsRequired)
        {
            return Decision.Refuse(new TypedError(InventoryErrors.BinNotUsed, $"Location {location.Code} does not use bins.", "locationCode", "bins-follow-location", args: ErrorArgs.Of(("location", location.Code))));
        }

        var errors = new List<TypedError>();
        var lines = CheckMoveLines(company, c.Lines!.Select(l => (l.ItemNo, l.Quantity, (string?)l.FromBin, (string?)l.ToBin, l.Lot, l.Serials)).ToArray(), location, location, needsSetup: false, reads, errors);
        if (InventoryRules.CheckPeriod(company, c.PostingDate, InventoryRules.Name<MoveStockBins>(), reads) is { } period)
        {
            errors.Add(period);
        }

        var streams = Streams(company, lines.Select(l => l.Item.No), location.Code, c.PostingDate, reads, errors);
        foreach (var l in lines)
        {
            var stream = streams[l.Item.No];
            var available = stream.Bucket(l.FromBin, l.Lot);
            if (l.Quantity > available)
            {
                errors.Add(Insufficient(l.Item.No, location.Code, l.FromBin, l.Lot, l.Serials, available, l.Quantity, Path(l.Index) + ".quantity"));
                continue;
            }

            stream.Take(l.FromBin, l.Lot, l.Quantity, 0m);
            stream.Put(l.ToBin, l.Lot, l.Quantity, 0m);
        }

        if (errors.Count > 0)
        {
            return Decision.Refuse(errors);
        }

        var series = InventoryNumberSeries.For(reads, InventoryNumberSeries.StockKind, InventoryNumberSeries.Stock, InventoryRules.Name<MoveStockBins>(), null, c.PostingDate, c.LocationCode);
        return Decision.WithNumber(series, number =>
        {
            var no = number.Value;
            var work = Fresh(streams);
            var posted = new List<StockBinsMovedLine>();
            foreach (var l in lines)
            {
                var stream = work[l.Item.No];
                var outLine = stream.Add(new StockMovementLine(l.FromBin, l.Lot, null, l.Serials, -l.Quantity, 0m, StockValuation.None, null, null, null));
                var inLine = stream.Add(new StockMovementLine(l.ToBin, l.Lot, l.LotExpiry, l.Serials, l.Quantity, 0m, StockValuation.None, null, null, null));
                posted.Add(new StockBinsMovedLine(l.Item.No, l.Quantity, l.FromBin!, l.ToBin!, l.Lot, l.Serials, stream.Version, outLine, inLine));
            }

            // Bin moves never touch the journal (design doc).
            var decision = Decision.Emit(InventoryStreams.Document(company, no), new StockBinsMoved(no, c.PostingDate, location.Code, posted));
            return EmitMovements(decision, work.Values.Select(s => (s, StockMovementKind.BinMove)), no, c.PostingDate);
        });
    }

    // --- counts --------------------------------------------------------------------------------------------------

    /// <summary>A checked count line.</summary>
    private sealed record CountLine(
        int Index,
        StockCountLine Line,
        ItemState Item,
        InventoryPostingSetupState Setup,
        BinState? Bin,
        DateOnly? LotExpiry,
        StockSerialState? Held,
        DimensionResolution Dimensions,
        decimal Book = 0m,
        decimal Value = 0m,
        StockValuation Valuation = StockValuation.Stated);

    public static Decision Count(PostStockCount c, IReadContext reads)
    {
        if (Header(reads, c.Lines?.Count ?? 0) is { } refused)
        {
            return refused;
        }

        var company = reads.Context.Company;
        var currency = InventoryRules.AccountingCurrency(reads)!.Value;
        var errors = new List<TypedError>();

        // Who approved: the person behind the posting (decision 2), never a field.
        var approver = reads.Context.Actor.Kind == ActorKind.Person ? CanonicalPerson(reads.Context.Actor.Id)
            : reads.Context.OnBehalfOf is { Kind: ActorKind.Person } person ? CanonicalPerson(person.Id)
            : null;
        if (approver is null)
        {
            errors.Add(new TypedError(
                InventoryErrors.CountNeedsPerson,
                "A count is approved by a person; an agent can post it only on a person's behalf.",
                rule: "count-approved-by-person"));
        }

        // Counter ids are stored and compared canonical (#194 m1): a GUID in its lower-case "D" form, anything else as given.
        var counters = (c.CountedBy ?? []).Select(CanonicalPerson).ToList();
        if (counters.Count == 0)
        {
            errors.Add(new TypedError(InventoryErrors.CountCountedByRequired, "Say who counted.", "countedBy", "count-names-counters"));
        }

        var named = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < counters.Count; i++)
        {
            var id = counters[i];
            if (!string.IsNullOrWhiteSpace(id) && !named.Add(id))
            {
                errors.Add(new TypedError(
                    InventoryErrors.CountCounterDuplicate,
                    $"{id} is already named as a counter.",
                    string.Create(CultureInfo.InvariantCulture, $"countedBy[{i}]"),
                    "counter-once",
                    args: ErrorArgs.Of(("person", id))));
                continue;
            }

            var membership = string.IsNullOrWhiteSpace(id) ? null : reads.Provide(KernelSlots.CompanyMember, new CompanyMemberRequest(company, id));
            if (membership is not { Status: MembershipStatus.Active })
            {
                errors.Add(new TypedError(
                    InventoryErrors.CountPersonNotMember,
                    $"{id} is not an active member of the company.",
                    string.Create(CultureInfo.InvariantCulture, $"countedBy[{i}]"),
                    "counters-are-members",
                    args: ErrorArgs.Of(("person", id))));
            }
        }

        if (string.IsNullOrWhiteSpace(c.Reason))
        {
            errors.Add(new TypedError(InventoryErrors.CountReasonRequired, "Give the reason for the count.", "reason", "count-has-reason"));
        }

        if (c.CountDate > c.PostingDate)
        {
            errors.Add(new TypedError(
                InventoryErrors.CountDateAfterPosting,
                "The count date cannot be after the posting date.",
                "countDate",
                "count-date-not-after-posting",
                args: ErrorArgs.Of(("countDate", InventoryRules.Day(c.CountDate)), ("postingDate", InventoryRules.Day(c.PostingDate)))));
        }

        var location = LocationFor(company, c.LocationCode, reads, out var locationError);
        if (locationError is not null)
        {
            errors.Add(locationError);
            return Decision.Refuse(errors);
        }

        var lines = new List<CountLine>();
        var seen = new HashSet<(string Item, string? Bin, string? Lot, string? Serial)>();
        var serials = new HashSet<(string Item, string Serial)>();
        for (var i = 0; i < c.Lines!.Count; i++)
        {
            var line = c.Lines[i];
            var at = Path(i);
            var lineErrors = new List<TypedError>();
            if (!seen.Add((line.ItemNo, line.Bin, line.Lot, line.Serial)))
            {
                lineErrors.Add(new TypedError(InventoryErrors.CountDuplicateLine, "The count already has a line for this item, bin, lot and serial number.", at, "count-line-once", args: ErrorArgs.Of(("item", line.ItemNo))));
            }

            // A serial is one unit: it may appear on one line of the count only, whatever the bin (#194 M1).
            if (!string.IsNullOrWhiteSpace(line.Serial) && !serials.Add((line.ItemNo, line.Serial)))
            {
                lineErrors.Add(new TypedError(InventoryErrors.SerialDuplicate, $"Serial number {line.Serial} appears twice in the document.", at + ".serial", "serial-once-per-document", args: ErrorArgs.Of(("serial", line.Serial))));
            }

            var item = CheckItem(company, line.ItemNo, at, reads, lineErrors);
            if (!CountQuantityValid(line.CountedQuantity))
            {
                lineErrors.Add(new TypedError(InventoryErrors.QuantityInvalid, "The counted quantity must be at least 0 with at most 6 decimals.", at + ".countedQuantity", "quantity-format"));
            }
            else if (item is { Tracking: ItemTracking.Serial } && line.CountedQuantity is not (0m or 1m))
            {
                lineErrors.Add(new TypedError(InventoryErrors.CountSerialQuantity, "A serial number is counted as 0 or 1.", at + ".countedQuantity", "serial-counted-once"));
            }

            if (line.ExpectedQuantity is { } expected && !CountQuantityValid(expected))
            {
                lineErrors.Add(new TypedError(InventoryErrors.QuantityInvalid, "The expected quantity must be at least 0 with at most 6 decimals.", at + ".expectedQuantity", "quantity-format"));
            }

            if (line.UnitCost is { } cost && (cost < 0 || InventoryRules.Decimals(cost) > InventoryRules.QuantityDecimals))
            {
                lineErrors.Add(new TypedError(InventoryErrors.UnitCostInvalid, "The unit cost must be at least 0 with at most 6 decimals.", at + ".unitCost", "unit-cost-format"));
            }
            else if (line.UnitCost is not null && item is { CostingMethod: CostingMethod.Standard })
            {
                lineErrors.Add(new TypedError(
                    InventoryErrors.CountUnitCostStandard,
                    $"Item {item.No} is valued at standard cost; its count surplus is valued at the standard.",
                    at + ".unitCost",
                    "standard-surplus-at-rule",
                    args: ErrorArgs.Of(("item", item.No))));
            }

            var setup = item is null ? null : CheckSetup(company, item, at, reads, lineErrors);
            CheckBin(location!, line.Bin, inbound: false, at, lineErrors);
            DateOnly? expiry = null;
            StockSerialState? held = null;
            if (item is not null)
            {
                if (CheckLot(item, line.Lot, at, lineErrors) && line.Lot is { } lot)
                {
                    expiry = LotExpiry(company, item.No, lot, reads);
                }

                if (item.Tracking == ItemTracking.Serial)
                {
                    if (string.IsNullOrWhiteSpace(line.Serial))
                    {
                        lineErrors.Add(new TypedError(
                            InventoryErrors.SerialCountMismatch,
                            $"Item {item.No} is tracked by serial number; a count line names one serial number.",
                            at + ".serial",
                            "one-serial-per-unit",
                            args: ErrorArgs.Of(("quantity", InventoryRules.Number(line.CountedQuantity)), ("serials", "0"))));
                    }
                    else
                    {
                        held = reads.Get<StockSerialState>(InventoryStreams.Serial(company, item.No, line.Serial));
                    }
                }
                else if (line.Serial is not null)
                {
                    lineErrors.Add(new TypedError(InventoryErrors.SerialsNotUsed, $"Item {item.No} is not tracked by serial number.", at + ".serial", "serials-follow-tracking", args: ErrorArgs.Of(("item", item.No))));
                }
            }

            if (setup is not null)
            {
                var offset = PostingSetup.DirectPostingAccount(company, setup.AdjustmentAccount, at + ".itemNo", reads);
                if (offset.Error is { } offsetError)
                {
                    lineErrors.Add(offsetError);
                }
            }

            var dimensions = DimensionSets.Resolve(company, line.Dimensions ?? [], at + ".dimensions", reads);
            lineErrors.AddRange(dimensions.Errors);
            errors.AddRange(lineErrors);
            if (lineErrors.Count == 0)
            {
                lines.Add(new CountLine(i, line, item!, setup!, location!.Bins.FirstOrDefault(b => b.Code == line.Bin), expiry, held, dimensions));
            }
        }

        if (InventoryRules.CheckPeriod(company, c.PostingDate, InventoryRules.Name<PostStockCount>(), reads) is { } period)
        {
            errors.Add(period);
        }

        if (errors.Count > 0)
        {
            return Decision.Refuse(errors);
        }

        var streams = Streams(company, lines.Select(l => l.Item.No), location!.Code, c.PostingDate, reads, errors);
        if (errors.Count > 0)
        {
            return Decision.Refuse(errors);
        }

        // The book of each line, its difference and the difference's value, in line order: a shortage takes
        // round(V × d / Q) (the last unit takes V); a surplus is worth its stated unit cost, else the provisional average.
        var valued = new List<CountLine>();
        foreach (var l in lines)
        {
            var line = l.Line;
            var at = Path(l.Index);
            var stream = streams[l.Item.No];
            var here = l.Held is { InStock: true } h && h.LocationCode == location.Code && h.Bin == line.Bin && h.Lot == line.Lot;
            var book = l.Item.Tracking == ItemTracking.Serial ? (here ? 1m : 0m) : stream.Bucket(line.Bin, line.Lot);
            if (line.ExpectedQuantity is { } expected && expected != book)
            {
                errors.Add(new TypedError(
                    InventoryErrors.CountBookChanged,
                    $"The book quantity is {InventoryRules.Number(book)}, not the {InventoryRules.Number(expected)} the count expected.",
                    at + ".expectedQuantity",
                    "count-against-the-book",
                    args: ErrorArgs.Of(("book", InventoryRules.Number(book)), ("expected", InventoryRules.Number(expected)))));
                continue;
            }

            var difference = line.CountedQuantity - book;
            if (line.UnitCost is not null && difference <= 0)
            {
                // Only a surplus takes a unit cost (#194, M1 rulings).
                errors.Add(new TypedError(
                    InventoryErrors.CountUnitCostNotUsed,
                    $"Only a surplus takes a unit cost; the line counts {InventoryRules.Number(line.CountedQuantity)} against a book of {InventoryRules.Number(book)}.",
                    at + ".unitCost",
                    "unit-cost-on-surplus-only",
                    args: ErrorArgs.Of(("counted", InventoryRules.Number(line.CountedQuantity)), ("book", InventoryRules.Number(book)))));
                continue;
            }

            if (difference < 0)
            {
                var quantity = -difference;
                var value = stream.OutProvisional(quantity, line.Lot, l.Held is { InStock: true } && l.Item.Tracking == ItemTracking.Serial && line.Serial is { } serial ? [serial] : null);
                stream.Take(line.Bin, line.Lot, quantity, value);
                valued.Add(l with { Book = book, Value = -value, Valuation = StockValuation.Outbound });
            }
            else if (difference > 0)
            {
                if (l.Bin is { Blocked: true })
                {
                    errors.Add(new TypedError(InventoryErrors.BinBlocked, $"Bin {line.Bin} at {location.Code} is blocked.", at + ".bin", "bin-not-blocked", args: ErrorArgs.Of(("location", location.Code), ("bin", line.Bin))));
                    continue;
                }

                if (l.Held is { InStock: true } elsewhere)
                {
                    errors.Add(new TypedError(
                        InventoryErrors.SerialInStock,
                        $"Serial number {line.Serial} is in stock at {elsewhere.LocationCode}.",
                        at + ".serial",
                        "serial-in-one-place",
                        args: ErrorArgs.Of(("serial", line.Serial), ("location", elsewhere.LocationCode), ("bin", elsewhere.Bin))));
                    continue;
                }

                decimal value;
                if (stream.Standard is not null)
                {
                    value = stream.InValue(difference);
                }
                else if (line.UnitCost is { } cost)
                {
                    value = InventoryRules.Round(difference * cost, currency);
                }
                else if (stream.Quantity > 0)
                {
                    value = InventoryRules.Round(stream.Value * difference / stream.Quantity, currency);
                }
                else
                {
                    errors.Add(new TypedError(InventoryErrors.CountUnitCostRequired, "There is no stock here to value the surplus at; give its unit cost.", at + ".unitCost", "surplus-has-a-cost"));
                    continue;
                }

                stream.Put(line.Bin, line.Lot, difference, value);
                valued.Add(l with { Book = book, Value = value, Valuation = StockValuation.Stated });
            }
            else
            {
                valued.Add(l with { Book = book });
            }
        }

        if (errors.Count > 0)
        {
            return Decision.Refuse(errors);
        }

        var series = InventoryNumberSeries.For(reads, InventoryNumberSeries.StockKind, InventoryNumberSeries.Stock, InventoryRules.Name<PostStockCount>(), c.CountDate, c.PostingDate, c.LocationCode);
        return Decision.WithNumber(series, number =>
        {
            var no = number.Value;
            var work = Fresh(streams);
            var posted = new List<StockCountPostedLine>();
            var journal = new JournalLines(no, c.PostingDate, currency);
            var moved = new List<DimensionResolution>();
            foreach (var l in valued)
            {
                var line = l.Line;
                var difference = line.CountedQuantity - l.Book;
                var offsetDimensions = l.Dimensions.Dimensions ?? Dimensions.None;
                long? version = null;
                int? lineNo = null;
                if (difference != 0)
                {
                    var stream = work[l.Item.No];
                    version = stream.Version;
                    lineNo = stream.Add(new StockMovementLine(
                        line.Bin, line.Lot, difference > 0 ? l.LotExpiry : null, line.Serial is { } serial ? [serial] : null, difference, l.Value, l.Valuation, l.Setup.AdjustmentAccount, l.Dimensions.Dimensions, null));
                    journal.Inventory(l.Setup.InventoryAccount, l.Value, new StockRef(l.Item.No, location.Code), l.Item.Description);
                    journal.Offset(l.Setup.AdjustmentAccount, -l.Value, offsetDimensions, InventoryRules.AccountName(company, l.Setup.AdjustmentAccount, reads));
                    moved.Add(l.Dimensions);
                }

                posted.Add(new StockCountPostedLine(
                    l.Item.No, line.Bin, line.Lot, line.Serial, l.Book, line.CountedQuantity, difference, line.UnitCost, l.Value, l.Setup.AdjustmentAccount, line.Dimensions, offsetDimensions, version, lineNo));
            }

            var decision = Decision.Emit(InventoryStreams.Document(company, no), new StockCountPosted(no, c.PostingDate, c.CountDate, location.Code, [.. counters], approver!, c.Reason, posted));
            decision = EmitMovements(decision, work.Values.Select(s => (s, StockMovementKind.Count)), no, c.PostingDate);

            // A count is authoritative: below what is reserved, it cuts the reservations in the same commit (I-M8).
            foreach (var (itemNo, counted) in streams)
            {
                if (counted.State is { } before)
                {
                    var lots = valued.Where(v => v.Item.No == itemNo && v.Line.Lot is not null).Select(v => v.Line.Lot!).ToHashSet(StringComparer.Ordinal);
                    foreach (var cut in StockReservations.Cuts(before, counted.Quantity, counted.LotQuantity, lots))
                    {
                        decision = decision.AndEmit(counted.Stream, cut);
                    }
                }
            }

            var registered = new HashSet<StreamId>();
            foreach (var registration in moved.Select(d => d.Registration).OfType<EmittedEvent>())
            {
                if (registered.Add(registration.Stream))
                {
                    decision = decision.AndEmit(registration.Stream, registration.Event);
                }
            }

            if (journal.Build() is { } entry)
            {
                decision = decision.AndPost(entry);
            }

            return ApproverIsCounter(counters, approver!) is { } warning ? decision.AndWarn(warning) : decision;
        });
    }

    /// <summary>A counted or expected quantity: at least 0, at most 6 decimals.</summary>
    private static bool CountQuantityValid(decimal quantity) => quantity >= 0 && InventoryRules.Decimals(quantity) <= InventoryRules.QuantityDecimals;

    /// <summary>A person id in canonical form: a GUID as lower-case "D", anything else unchanged.</summary>
    internal static string CanonicalPerson(string id) =>
        Guid.TryParse(id, out var guid) ? guid.ToString("D") : id;

    /// <summary>The warning <c>count.approver-is-counter</c> on the approver's index among the counters, or null.</summary>
    internal static TypedError? ApproverIsCounter(IReadOnlyList<string> counters, string? approver)
    {
        var index = approver is null ? -1 : counters.ToList().IndexOf(approver);
        return index < 0
            ? null
            : new TypedError(
                InventoryErrors.CountApproverIsCounter,
                "The person approving this count also counted it.",
                string.Create(CultureInfo.InvariantCulture, $"countedBy[{index}]"),
                "approver-not-counter",
                args: ErrorArgs.Of(("person", approver)));
    }

    // --- reversal ------------------------------------------------------------------------------------------------

    /// <summary>
    /// Reverses a transfer (the transfer back: the destination's line fixed to its transfer-in, the source's line
    /// following it), a bin move (the move back) or a count (the opposite of each difference: a surplus by the fixed
    /// rule, a shortage following its line). Every reversed line is paired with the line it reverses.
    /// </summary>
    private static Decision ReverseA2(StockDocumentState document, DateOnly date, Currency currency, IReadContext reads, List<TypedError> errors)
    {
        const string field = "documentNo";
        var company = reads.Context.Company;
        var no = document.No;
        var moved = document.Lines.Where(l => l.Quantity != 0).ToArray();
        var location = document.LocationCode;
        var to = document.ToLocationCode ?? location;
        var items = new Dictionary<string, (ItemState Item, InventoryPostingSetupState Setup)>(StringComparer.Ordinal);
        var streams = Streams(company, moved.Select(l => l.ItemNo), location, date, reads, errors);
        var targets = document.Kind == StockDocumentKind.Transfer ? Streams(company, moved.Select(l => l.ItemNo), to, date, reads, errors) : null;
        if (errors.Count > 0)
        {
            return Decision.Refuse(errors);
        }

        // Check the opposite movement is possible and value it, in line order.
        var values = new List<(StockDocumentLine Line, decimal Value)>();
        var transferBack = new Dictionary<(string Item, long Version, int Line), decimal>();
        foreach (var line in moved)
        {
            var (outLocation, outBin, outStreams, outbound) = document.Kind switch
            {
                StockDocumentKind.Transfer => (to, line.ToBin, targets!, true),
                StockDocumentKind.BinMove => (location, line.ToBin, streams, true),
                _ => (location, line.Bin, streams, line.Quantity > 0),
            };
            var quantity = Math.Abs(line.Quantity);
            if (!outbound)
            {
                // A count shortage comes back: its serial must not be in stock again.
                foreach (var serial in line.Serials ?? [])
                {
                    if (reads.Get<StockSerialState>(InventoryStreams.Serial(company, line.ItemNo, serial)) is { InStock: true } held)
                    {
                        errors.Add(new TypedError(
                            InventoryErrors.SerialInStock,
                            $"Serial number {serial} is in stock again at {held.LocationCode}.",
                            field,
                            "serial-in-one-place",
                            args: ErrorArgs.Of(("serial", serial), ("location", held.LocationCode), ("bin", held.Bin))));
                    }
                }

                var back = streams[line.ItemNo].Standard is not null ? streams[line.ItemNo].InValue(quantity) : -line.Value;
                streams[line.ItemNo].Put(line.Bin, line.Lot, quantity, back);
                values.Add((line, back));
                continue;
            }

            foreach (var serial in line.Serials ?? [])
            {
                var held = reads.Get<StockSerialState>(InventoryStreams.Serial(company, line.ItemNo, serial));
                if (held is not { InStock: true } || held.LocationCode != outLocation || held.Bin != outBin)
                {
                    errors.Add(SerialNotInStock(serial, held, field));
                }
            }

            var stream = outStreams[line.ItemNo];
            var available = stream.Bucket(outBin, line.Lot);
            if (quantity > available)
            {
                errors.Add(Insufficient(line.ItemNo, outLocation, outBin, line.Lot, line.Serials, available, quantity, field));
                continue;
            }

            // Fixed to the original line: its value, capped at what the stream holds; the last unit takes exactly V.
            // A standard stream gives back the rule's value; the transfer's source takes it back at its own rule (MF46).
            var value = document.Kind == StockDocumentKind.BinMove ? 0m
                : stream.Standard is not null ? stream.OutValue(quantity)
                : quantity == stream.Quantity ? stream.Value
                : Math.Min(Math.Abs(line.Value), stream.Value);
            stream.Take(outBin, line.Lot, quantity, value);
            switch (document.Kind)
            {
                case StockDocumentKind.Transfer:
                    var source = streams[line.ItemNo];
                    var received = source.Standard is not null ? source.InValue(quantity) : value;
                    source.Put(line.Bin, line.Lot, quantity, received);
                    transferBack[(line.ItemNo, line.Version, line.Line)] = received;
                    break;
                case StockDocumentKind.BinMove:
                    stream.Put(line.Bin, line.Lot, quantity, 0m);
                    break;
            }

            values.Add((line, value));
        }

        if (errors.Count > 0)
        {
            return Decision.Refuse(errors);
        }

        var work = Fresh(streams);
        var outs = targets is null ? null : Fresh(targets);
        var journal = new JournalLines(no, date, currency);
        foreach (var (line, value) in values)
        {
            var quantity = Math.Abs(line.Quantity);
            var expiry = line.Lot is { } lot ? LotExpiry(company, line.ItemNo, lot, reads) : null;
            var original = new StockLineRef(line.ItemNo, location, line.Version, line.Line);
            switch (document.Kind)
            {
                case StockDocumentKind.Transfer:
                {
                    var (item, setup) = Moved(company, line.ItemNo, items, reads);
                    var target = outs![line.ItemNo];
                    var source = work[line.ItemNo];
                    var outLine = target.Add(new StockMovementLine(
                        line.ToBin, line.Lot, null, line.Serials, -quantity, -value, StockValuation.Fixed, null, null, new StockLineRef(line.ItemNo, to, line.ToVersion!.Value, line.ToLine!.Value)));
                    var received = transferBack[(line.ItemNo, line.Version, line.Line)];
                    source.Add(new StockMovementLine(line.Bin, line.Lot, expiry, line.Serials, quantity, received, StockValuation.Follows, null, null, new StockLineRef(line.ItemNo, to, target.Version, outLine)));
                    journal.Inventory(setup.InventoryAccount, received, new StockRef(line.ItemNo, location), item.Description);
                    journal.Inventory(setup.InventoryAccount, -value, new StockRef(line.ItemNo, to), item.Description);
                    if (received != value)
                    {
                        journal.Offset(setup.AdjustmentAccount, value - received, Dimensions.None, InventoryRules.AccountName(company, setup.AdjustmentAccount, reads));
                    }

                    break;
                }

                case StockDocumentKind.BinMove:
                {
                    // No entry, as when it was posted, so no posting setup is read (#922).
                    if (R957.OldRead) { Moved(company, line.ItemNo, items, reads); }
                    var stream = work[line.ItemNo];
                    stream.Add(new StockMovementLine(line.ToBin, line.Lot, null, line.Serials, -quantity, 0m, StockValuation.None, null, null, new StockLineRef(line.ItemNo, location, line.Version, line.ToLine!.Value)));
                    stream.Add(new StockMovementLine(line.Bin, line.Lot, expiry, line.Serials, quantity, 0m, StockValuation.None, null, null, original));
                    break;
                }

                default:
                {
                    var (item, setup) = Moved(company, line.ItemNo, items, reads);
                    var stream = work[line.ItemNo];
                    var stock = new StockRef(line.ItemNo, location);
                    var offsetName = InventoryRules.AccountName(company, line.OffsetAccount, reads);
                    if (line.Quantity > 0)
                    {
                        // A surplus goes back out, fixed to its line: the offset is reversed at the original value and the
                        // adjustment account takes any cap difference (none when the offset is the adjustment account).
                        stream.Add(new StockMovementLine(line.Bin, line.Lot, null, line.Serials, -quantity, -value, StockValuation.Fixed, line.OffsetAccount, line.OffsetDimensions, original));
                        journal.Inventory(setup.InventoryAccount, -value, stock, item.Description);
                        journal.Offset(line.OffsetAccount, line.Value, line.OffsetDimensions, offsetName);
                        journal.Offset(setup.AdjustmentAccount, value - line.Value, Dimensions.None, () => InventoryRules.AccountName(company, setup.AdjustmentAccount, reads));
                    }
                    else
                    {
                        // A shortage comes back at its own value, following its line.
                        // A standard stream takes it back at the rule; the difference to the shortage's value goes to adjustment.
                        stream.Add(new StockMovementLine(line.Bin, line.Lot, expiry, line.Serials, quantity, value, StockValuation.Follows, line.OffsetAccount, line.OffsetDimensions, original));
                        journal.Inventory(setup.InventoryAccount, value, stock, item.Description);
                        journal.Offset(line.OffsetAccount, line.Value, line.OffsetDimensions, offsetName);
                        journal.Offset(setup.AdjustmentAccount, -line.Value - value, Dimensions.None, () => InventoryRules.AccountName(company, setup.AdjustmentAccount, reads));
                    }

                    break;
                }
            }
        }

        // A transfer's destination is written first (its units leave), then the source they return to.
        var decision = Decision.Emit(InventoryStreams.Document(company, no), new StockDocumentReversed(no, date));
        decision = EmitMovements(decision, [.. (outs is null ? [] : outs.Values.Select(s => (s, StockMovementKind.Reversal))), .. work.Values.Select(s => (s, StockMovementKind.Reversal))], no, date);
        return journal.Build() is { } entry ? decision.AndPost(entry) : decision;
    }
}
