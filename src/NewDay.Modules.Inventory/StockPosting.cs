using System.Globalization;
using NewDay.Kernel;
using NewDay.Modules.Finance;

namespace NewDay.Modules.Inventory;

/// <summary>
/// The stock posting handlers: <c>stock.post-receipt</c>, <c>stock.post-issue</c> and <c>stock.reverse</c> (transfers,
/// bin moves and counts are in <c>StockPostingA2.cs</c>)
/// (docs/specs/inventory.md, "Stock documents and movements" and "Reversal"). Pure: state in, events and one journal
/// entry out. A posting reads every stock stream and serial row it touches with a version read, so two postings that
/// take the same stock cannot both commit; the kernel reruns the later one on the new state.
/// </summary>
internal static partial class StockPosting
{
    // --- receipts ------------------------------------------------------------------------------------------------

    public static Decision Receipt(PostStockReceipt c, IReadContext reads)
    {
        if (Header(reads, c.Lines?.Count ?? 0) is { } refused)
        {
            return refused;
        }

        var company = reads.Context.Company;
        var currency = InventoryRules.AccountingCurrency(reads)!.Value;
        var location = LocationFor(company, c.LocationCode, reads, out var locationError);
        if (locationError is not null)
        {
            return Decision.Refuse(locationError);
        }

        var errors = new List<TypedError>();
        var lines = new List<Resolved>();
        var serialsSeen = new HashSet<(string Item, string Serial)>();
        var lotExpiries = new Dictionary<(string Item, string Lot), DateOnly?>();
        var lotAttributes = new Dictionary<(string Item, string Lot), LotAttributes?>();
        var inventoryAccounts = InventoryRules.InventoryAccounts(company, reads);
        for (var i = 0; i < c.Lines!.Count; i++)
        {
            var line = c.Lines[i];
            var at = Path(i);
            var lineErrors = new List<TypedError>();
            var item = CheckItem(company, line.ItemNo, at, reads, lineErrors);
            CheckQuantity(line.Quantity, item, at, lineErrors);
            if (line.UnitCost is not { } cost)
            {
                // A standard item's line may leave the unit cost out: it is valued at the rule (MF44).
                if (item is not { CostingMethod: CostingMethod.Standard })
                {
                    lineErrors.Add(new TypedError(InventoryErrors.UnitCostRequired, "A receipt line needs a unit cost.", at + ".unitCost", "unit-cost-required"));
                }
            }
            else if (cost < 0 || InventoryRules.Decimals(cost) > InventoryRules.QuantityDecimals)
            {
                lineErrors.Add(new TypedError(InventoryErrors.UnitCostInvalid, "The unit cost must be at least 0 with at most 6 decimals.", at + ".unitCost", "unit-cost-format"));
            }

            var setup = item is null ? null : CheckSetup(company, item, at, reads, lineErrors);
            CheckBin(location!, line.Bin, inbound: true, at, lineErrors);
            DateOnly? lotExpiry = null;
            LotAttributes? attributes = null;
            if (item is not null)
            {
                if (CheckLot(item, line.Lot, at, lineErrors) && line.Lot is { } lot)
                {
                    lotExpiry = ResolveLotExpiry(company, item.No, lot, line.LotExpiry, at, reads, lotExpiries, lineErrors);
                    attributes = ResolveLotAttributes(company, item, lot, line.LotAttributes, at, reads, lotAttributes, lineErrors);
                }

                CheckSerials(item, line.Quantity, line.Serials, at, serialsSeen, lineErrors);
                if (item.Tracking == ItemTracking.Serial && line.Serials is { } serials)
                {
                    for (var j = 0; j < serials.Count; j++)
                    {
                        if (reads.Get<StockSerialState>(InventoryStreams.Serial(company, item.No, serials[j])) is { InStock: true } held)
                        {
                            lineErrors.Add(new TypedError(
                                InventoryErrors.SerialInStock,
                                $"Serial number {serials[j]} is already in stock at {held.LocationCode}.",
                                string.Create(CultureInfo.InvariantCulture, $"{at}.serials[{j}]"),
                                "serial-in-one-place",
                                args: ErrorArgs.Of(("serial", serials[j]), ("location", held.LocationCode), ("bin", held.Bin))));
                        }
                    }
                }
            }

            string? offset = null;
            if (c.Opening)
            {
                if (line.OffsetAccount is not null)
                {
                    lineErrors.Add(new TypedError(InventoryErrors.OpeningOffset, "An opening receipt line names no offset account.", at + ".offsetAccount", "opening-no-offset"));
                }
                else
                {
                    offset = setup?.InventoryAccount;
                }
            }
            else if (setup is not null || line.OffsetAccount is not null)
            {
                offset = CheckOffset(company, line.OffsetAccount ?? setup!.AdjustmentAccount, at, inventoryAccounts, reads, lineErrors);
            }

            var dimensions = DimensionSets.Resolve(company, line.Dimensions ?? [], at + ".dimensions", reads);
            lineErrors.AddRange(dimensions.Errors);
            errors.AddRange(lineErrors);
            if (lineErrors.Count == 0)
            {
                // A standard line without a unit cost is valued at the rule below, and its stated value is that value.
                var value = line.UnitCost is { } unitCost ? InventoryRules.Round(line.Quantity * unitCost, currency) : 0m;
                lines.Add(new Resolved(i, item!, setup!, line.Quantity, line.UnitCost ?? 0m, value, line.Bin, line.Lot, lotExpiry, line.Serials, offset!, line.Dimensions, dimensions, Stated: line.UnitCost is not null, Attributes: attributes));
            }
        }

        if (InventoryRules.CheckPeriod(company, c.PostingDate, InventoryRules.Name<PostStockReceipt>(), reads) is { } period)
        {
            errors.Add(period);
        }

        if (errors.Count > 0)
        {
            return Decision.Refuse(errors);
        }

        var streams = Streams(company, lines.Select(l => l.Item.No), c.LocationCode, c.PostingDate, reads, errors);
        if (errors.Count > 0)
        {
            return Decision.Refuse(errors);
        }

        // A standard stream takes each line at the rule, in line order; the stated value's difference goes to PPV (MF44, MF45).
        var ruled = new List<(Resolved Line, decimal Moved)>();
        foreach (var l in lines)
        {
            var stream = streams[l.Item.No];
            if (stream.Standard is { } standard)
            {
                var moved = stream.InValue(l.Quantity);
                stream.Put(l.Bin, l.Lot, l.Quantity, moved);
                ruled.Add((l.Stated ? l : l with { UnitCost = standard, Value = moved }, moved));
            }
            else
            {
                ruled.Add((l, l.Value));
            }
        }

        foreach (var stream in streams.Values)
        {
            stream.Rewind();
        }

        var series = InventoryNumberSeries.For(reads, InventoryNumberSeries.StockKind, InventoryNumberSeries.Stock, InventoryRules.Name<PostStockReceipt>(), null, c.PostingDate, c.LocationCode);
        return Decision.WithNumber(series, number =>
        {
            var no = number.Value;
            var posted = new List<StockReceiptPostedLine>();
            var journal = new JournalLines(no, c.PostingDate, currency);
            foreach (var (l, moved) in ruled)
            {
                var stream = streams[l.Item.No];
                var lineNo = stream.Add(new StockMovementLine(l.Bin, l.Lot, l.LotExpiry, l.Serials, l.Quantity, moved, StockValuation.Stated, l.Offset, l.Dimensions.Dimensions, null) { LotAttributes = l.Attributes });
                posted.Add(new StockReceiptPostedLine(
                    l.Item.No, l.Quantity, l.UnitCost, l.Value, l.Bin, l.Lot, l.LotExpiry, l.Serials, l.Offset, l.DimensionValues, l.Dimensions.Dimensions ?? Dimensions.None, stream.Version, lineNo,
                    MovedValue: stream.Standard is null ? null : moved));
                journal.Inventory(l.Setup.InventoryAccount, moved, new StockRef(l.Item.No, c.LocationCode), l.Item.Description);
                journal.Offset(l.Offset, -l.Value, l.Dimensions.Dimensions ?? Dimensions.None, InventoryRules.AccountName(company, l.Offset, reads));
                if (l.Value != moved)
                {
                    var ppv = l.Setup.PurchasePriceVarianceAccount!;
                    journal.Offset(ppv, l.Value - moved, Dimensions.None, InventoryRules.AccountName(company, ppv, reads));
                }
            }

            var decision = Decision.Emit(InventoryStreams.Document(company, no), new StockReceiptPosted(no, c.PostingDate, c.LocationCode, c.Opening, posted));
            return Finish(decision, streams.Values, no, StockMovementKind.Receipt, c.PostingDate, journal, lines.Select(l => l.Dimensions));
        });
    }

    // --- issues --------------------------------------------------------------------------------------------------

    public static Decision Issue(PostStockIssue c, IReadContext reads)
    {
        if (Header(reads, c.Lines?.Count ?? 0) is { } refused)
        {
            return refused;
        }

        var company = reads.Context.Company;
        var currency = InventoryRules.AccountingCurrency(reads)!.Value;
        var location = LocationFor(company, c.LocationCode, reads, out var locationError);
        if (locationError is not null)
        {
            return Decision.Refuse(locationError);
        }

        var errors = new List<TypedError>();
        var lines = new List<Resolved>();
        var serialsSeen = new HashSet<(string Item, string Serial)>();
        var inventoryAccounts = InventoryRules.InventoryAccounts(company, reads);
        for (var i = 0; i < c.Lines!.Count; i++)
        {
            var line = c.Lines[i];
            var at = Path(i);
            var lineErrors = new List<TypedError>();
            var item = CheckItem(company, line.ItemNo, at, reads, lineErrors);
            CheckQuantity(line.Quantity, item, at, lineErrors);
            var setup = item is null ? null : CheckSetup(company, item, at, reads, lineErrors);
            CheckBin(location!, line.Bin, inbound: false, at, lineErrors);
            if (item is not null)
            {
                CheckLot(item, line.Lot, at, lineErrors);
                CheckSerials(item, line.Quantity, line.Serials, at, serialsSeen, lineErrors);
                if (item.Tracking == ItemTracking.Serial && line.Serials is { } serials && !lineErrors.Any(e => e.Field?.StartsWith(at + ".serials", StringComparison.Ordinal) == true))
                {
                    for (var j = 0; j < serials.Count; j++)
                    {
                        var held = reads.Get<StockSerialState>(InventoryStreams.Serial(company, item.No, serials[j]));
                        if (held is not { InStock: true } || held.LocationCode != c.LocationCode || held.Bin != line.Bin)
                        {
                            lineErrors.Add(SerialNotInStock(serials[j], held, string.Create(CultureInfo.InvariantCulture, $"{at}.serials[{j}]")));
                        }
                    }
                }
            }

            string? offset = null;
            if (setup is not null || line.OffsetAccount is not null)
            {
                offset = CheckOffset(company, line.OffsetAccount ?? setup!.AdjustmentAccount, at, inventoryAccounts, reads, lineErrors);
            }

            var dimensions = DimensionSets.Resolve(company, line.Dimensions ?? [], at + ".dimensions", reads);
            lineErrors.AddRange(dimensions.Errors);
            errors.AddRange(lineErrors);
            if (lineErrors.Count == 0)
            {
                lines.Add(new Resolved(i, item!, setup!, line.Quantity, 0m, 0m, line.Bin, line.Lot, null, line.Serials, offset!, line.Dimensions, dimensions));
            }
        }

        if (InventoryRules.CheckPeriod(company, c.PostingDate, InventoryRules.Name<PostStockIssue>(), reads) is { } period)
        {
            errors.Add(period);
        }

        if (errors.Count > 0)
        {
            return Decision.Refuse(errors);
        }

        var streams = Streams(company, lines.Select(l => l.Item.No), c.LocationCode, c.PostingDate, reads, errors);
        if (errors.Count > 0)
        {
            return Decision.Refuse(errors);
        }

        // Values in line order: each line takes round(V × q / Q) of what is left; the line that takes the last unit takes V.
        var valued = new List<Resolved>();
        foreach (var l in lines)
        {
            var stream = streams[l.Item.No];
            var available = stream.Bucket(l.Bin, l.Lot);
            if (l.Quantity > available)
            {
                errors.Add(Insufficient(l.Item.No, c.LocationCode, l.Bin, l.Lot, l.Serials, available, l.Quantity, Path(l.Index) + ".quantity"));
                continue;
            }

            if (stream.CheckReserved(l.Lot, l.Quantity, null, Path(l.Index) + ".quantity") is { } reserved)
            {
                errors.Add(reserved);
                continue;
            }

            var value = stream.OutProvisional(l.Quantity, l.Lot, l.Serials);
            stream.Take(l.Bin, l.Lot, l.Quantity, value);
            valued.Add(l with { Value = value });
        }

        if (errors.Count > 0)
        {
            return Decision.Refuse(errors);
        }

        foreach (var stream in streams.Values)
        {
            stream.Rewind();
        }

        var series = InventoryNumberSeries.For(reads, InventoryNumberSeries.StockKind, InventoryNumberSeries.Stock, InventoryRules.Name<PostStockIssue>(), null, c.PostingDate, c.LocationCode);
        return Decision.WithNumber(series, number =>
        {
            var no = number.Value;
            var posted = new List<StockIssuePostedLine>();
            var journal = new JournalLines(no, c.PostingDate, currency);
            foreach (var l in valued)
            {
                var stream = streams[l.Item.No];
                var lineNo = stream.Add(new StockMovementLine(l.Bin, l.Lot, null, l.Serials, -l.Quantity, -l.Value, StockValuation.Outbound, l.Offset, l.Dimensions.Dimensions, null));
                posted.Add(new StockIssuePostedLine(l.Item.No, l.Quantity, l.Value, l.Bin, l.Lot, l.Serials, l.Offset, l.DimensionValues, l.Dimensions.Dimensions ?? Dimensions.None, stream.Version, lineNo));
                journal.Inventory(l.Setup.InventoryAccount, -l.Value, new StockRef(l.Item.No, c.LocationCode), l.Item.Description);
                journal.Offset(l.Offset, l.Value, l.Dimensions.Dimensions ?? Dimensions.None, InventoryRules.AccountName(company, l.Offset, reads));
            }

            var decision = Decision.Emit(InventoryStreams.Document(company, no), new StockIssuePosted(no, c.PostingDate, c.LocationCode, posted));
            return Finish(decision, streams.Values, no, StockMovementKind.Issue, c.PostingDate, journal, valued.Select(l => l.Dimensions));
        });
    }

    // --- reversal ------------------------------------------------------------------------------------------------

    public static Decision Reverse(ReverseStockDocument c, IReadContext reads)
    {
        if (!InventoryRules.CompanyExists(reads))
        {
            return Decision.Refuse(InventoryRules.CompanyNotFound());
        }

        var company = reads.Context.Company;
        var currency = InventoryRules.AccountingCurrency(reads)!.Value;
        const string field = "documentNo";
        var document = InventoryRules.IsCode(c.DocumentNo) ? reads.Get<StockDocumentState>(InventoryStreams.Document(company, c.DocumentNo)) : null;
        if (document is null && InventoryRules.IsCode(c.DocumentNo) && reads.Provide(InventorySlots.DocumentSources, new StockDocumentSourceRequest(company, c.DocumentNo)) is { } owner)
        {
            return Decision.Refuse(new TypedError(
                InventoryErrors.ReverseThroughSource,
                $"{c.DocumentNo} is not a stock document; reverse it with {owner}.",
                field,
                "reverse-through-source",
                new SuggestedCommand(owner, $"Reverse {c.DocumentNo} with {owner}."),
                ErrorArgs.Of(("no", c.DocumentNo), ("command", owner))));
        }

        if (document is null)
        {
            return Decision.Refuse(new TypedError(InventoryErrors.DocumentNotFound, $"There is no stock document '{c.DocumentNo}'.", field, "document-exists", args: ErrorArgs.Of(("no", c.DocumentNo))));
        }

        if (document.ReversedOn is not null)
        {
            return Decision.Refuse(new TypedError(InventoryErrors.AlreadyReversed, $"Stock document {document.No} is already reversed.", field, "reverse-once", args: ErrorArgs.Of(("no", document.No))));
        }

        if (c.PostingDate < document.PostingDate)
        {
            return Decision.Refuse(new TypedError(InventoryErrors.ReverseBeforeDocument, "The reversal cannot be dated before the document.", "postingDate", "reverse-after-document", args: ErrorArgs.Of(("date", InventoryRules.Day(document.PostingDate)))));
        }

        var errors = new List<TypedError>();
        if (InventoryRules.CheckPeriod(company, c.PostingDate, InventoryRules.Name<ReverseStockDocument>(), reads) is { } period)
        {
            errors.Add(period);
        }

        if (document.Kind is StockDocumentKind.Transfer or StockDocumentKind.BinMove or StockDocumentKind.Count)
        {
            return ReverseA2(document, c.PostingDate, currency, reads, errors);
        }

        var streams = Streams(company, document.Lines.Select(l => l.ItemNo), document.LocationCode, c.PostingDate, reads, errors);
        if (errors.Count > 0)
        {
            return Decision.Refuse(errors);
        }

        var inbound = document.Kind == StockDocumentKind.Receipt;
        var items = new Dictionary<string, (ItemState Item, InventoryPostingSetupState Setup)>(StringComparer.Ordinal);
        var values = new List<(StockDocumentLine Line, decimal Value)>();
        foreach (var line in document.Lines)
        {
            if (!items.ContainsKey(line.ItemNo))
            {
                var item = InventoryRules.Item(company, line.ItemNo, reads);
                var setup = item is null ? null : InventoryRules.Setup(company, item.ProductGroup, reads);
                if (item is null || setup is null)
                {
                    // An item or setup is never deleted; a document cannot name one that is gone.
                    throw new InvalidOperationException($"Stock document {document.No} names item {line.ItemNo}, which has no item or no inventory posting setup.");
                }

                items[line.ItemNo] = (item, setup);
            }

            var stream = streams[line.ItemNo];
            for (var j = 0; j < (line.Serials?.Count ?? 0); j++)
            {
                var serial = line.Serials![j];
                var held = reads.Get<StockSerialState>(InventoryStreams.Serial(company, line.ItemNo, serial));
                if (inbound && (held is not { InStock: true } || held.LocationCode != document.LocationCode || held.Bin != line.Bin))
                {
                    errors.Add(SerialNotInStock(serial, held, field));
                }
                else if (!inbound && held is { InStock: true })
                {
                    errors.Add(new TypedError(
                        InventoryErrors.SerialInStock,
                        $"Serial number {serial} is in stock again at {held.LocationCode}.",
                        field,
                        "serial-in-one-place",
                        args: ErrorArgs.Of(("serial", serial), ("location", held.LocationCode), ("bin", held.Bin))));
                }
            }

            if (inbound)
            {
                var available = stream.Bucket(line.Bin, line.Lot);
                if (line.Quantity > available)
                {
                    errors.Add(Insufficient(line.ItemNo, document.LocationCode, line.Bin, line.Lot, line.Serials, available, line.Quantity, field));
                    continue;
                }

                // Fixed to the original line: its value, capped at what the stream holds; the last unit takes exactly V. A
                // standard stream gives back the rule's value (MF46).
                var value = stream.Standard is not null ? stream.OutValue(line.Quantity)
                    : line.Quantity == stream.Quantity ? stream.Value
                    : Math.Min(line.Value, stream.Value);
                stream.Take(line.Bin, line.Lot, line.Quantity, value);
                values.Add((line, value));
            }
            else
            {
                var value = stream.Standard is not null ? stream.InValue(line.Quantity) : line.Value;
                stream.Put(line.Bin, line.Lot, line.Quantity, value);
                values.Add((line, value));
            }
        }

        if (errors.Count > 0)
        {
            return Decision.Refuse(errors);
        }

        foreach (var stream in streams.Values)
        {
            stream.Rewind();
        }

        var no = document.No;
        var journal = new JournalLines(no, c.PostingDate, currency);
        foreach (var (line, value) in values)
        {
            var stream = streams[line.ItemNo];
            var (item, setup) = items[line.ItemNo];
            var paired = new StockLineRef(line.ItemNo, document.LocationCode, line.Version, line.Line);
            var stock = new StockRef(line.ItemNo, document.LocationCode);
            var offsetName = InventoryRules.AccountName(company, line.OffsetAccount, reads);
            if (inbound)
            {
                // A standard receipt's PPV (stated − moved) is reversed exactly; the rule difference goes to adjustment.
                var moved = stream.Standard is null ? line.Value : (R957.OldRead ? null : line.MovedValue) ?? MovedValue(company, paired, reads);
                stream.Add(new StockMovementLine(line.Bin, line.Lot, null, line.Serials, -line.Quantity, -value, StockValuation.Fixed, line.OffsetAccount, line.OffsetDimensions, paired));
                journal.Inventory(setup.InventoryAccount, -value, stock, item.Description);
                journal.Offset(line.OffsetAccount, line.Value, line.OffsetDimensions, offsetName);
                if (line.Value != moved)
                {
                    journal.Offset(setup.PurchasePriceVarianceAccount!, moved - line.Value, Dimensions.None, InventoryRules.AccountName(company, setup.PurchasePriceVarianceAccount!, reads));
                }

                journal.Offset(setup.AdjustmentAccount, value - moved, Dimensions.None, () => InventoryRules.AccountName(company, setup.AdjustmentAccount, reads));
            }
            else
            {
                stream.Add(new StockMovementLine(line.Bin, line.Lot, null, line.Serials, line.Quantity, value, StockValuation.Follows, line.OffsetAccount, line.OffsetDimensions, paired));
                journal.Inventory(setup.InventoryAccount, value, stock, item.Description);
                journal.Offset(line.OffsetAccount, -line.Value, line.OffsetDimensions, offsetName);
                journal.Offset(setup.AdjustmentAccount, line.Value - value, Dimensions.None, () => InventoryRules.AccountName(company, setup.AdjustmentAccount, reads));
            }
        }

        var decision = Decision.Emit(InventoryStreams.Document(company, no), new StockDocumentReversed(no, c.PostingDate));
        return Finish(decision, streams.Values, no, StockMovementKind.Reversal, c.PostingDate, journal, []);
    }

    // --- shared --------------------------------------------------------------------------------------------------

    /// <summary>A checked line, ready to value and post.</summary>
    private sealed record Resolved(
        int Index,
        ItemState Item,
        InventoryPostingSetupState Setup,
        decimal Quantity,
        decimal UnitCost,
        decimal Value,
        string? Bin,
        string? Lot,
        DateOnly? LotExpiry,
        IReadOnlyList<string>? Serials,
        string Offset,
        IReadOnlyList<DimensionValueRef>? DimensionValues,
        DimensionResolution Dimensions,
        bool Stated = true,
        LotAttributes? Attributes = null);

    private static string Path(int i) => string.Create(CultureInfo.InvariantCulture, $"lines[{i}]");

    /// <summary>The company and the line count; a refusal when either is wrong.</summary>
    private static Decision? Header(IReadContext reads, int lines)
    {
        if (!InventoryRules.CompanyExists(reads))
        {
            return Decision.Refuse(InventoryRules.CompanyNotFound());
        }

        if (lines == 0)
        {
            return Decision.Refuse(new TypedError(InventoryErrors.NoLines, "The document needs at least one line.", "lines", "document-has-lines"));
        }

        return lines > InventoryRules.MaxLines
            ? Decision.Refuse(new TypedError(InventoryErrors.TooManyLines, "A stock document has at most 500 lines.", "lines", "document-max-lines", args: ErrorArgs.Of(("max", "500"))))
            : null;
    }

    internal static LocationState? LocationFor(CompanyId company, string code, IReadContext reads, out TypedError? error)
    {
        var location = InventoryRules.Location(company, code, reads);
        error = location is null ? InventoryRules.LocationNotFound(code, "locationCode")
            : location.Blocked ? new TypedError(InventoryErrors.LocationBlocked, $"Location {code} is blocked.", "locationCode", "location-not-blocked", args: ErrorArgs.Of(("location", code)))
            : null;
        return location;
    }

    internal static ItemState? CheckItem(CompanyId company, string itemNo, string at, IReadContext reads, List<TypedError> errors, string? field = null)
    {
        var item = InventoryRules.Item(company, itemNo, reads);
        if (item is null)
        {
            errors.Add(InventoryRules.ItemNotFound(itemNo, field ?? at + ".itemNo"));
            return null;
        }

        if (item.Blocked)
        {
            errors.Add(new TypedError(InventoryErrors.ItemBlocked, $"Item {itemNo} is blocked.", field ?? at + ".itemNo", "item-not-blocked", args: ErrorArgs.Of(("item", itemNo))));
            return null;
        }

        return item;
    }

    internal static void CheckQuantity(decimal quantity, ItemState? item, string at, List<TypedError> errors)
    {
        if (!InventoryRules.QuantityValid(quantity, whole: item?.Tracking == ItemTracking.Serial))
        {
            errors.Add(new TypedError(InventoryErrors.QuantityInvalid, "The quantity must be above 0 with at most 6 decimals, and whole for a serial item.", at + ".quantity", "quantity-format"));
        }
    }

    internal static InventoryPostingSetupState? CheckSetup(CompanyId company, ItemState item, string at, IReadContext reads, List<TypedError> errors, string? field = null)
    {
        var setup = InventoryRules.Setup(company, item.ProductGroup, reads);
        if (setup is null)
        {
            errors.Add(new TypedError(
                InventoryErrors.SetupMissing,
                $"Product group {item.ProductGroup} has no inventory posting setup.",
                field ?? at + ".itemNo",
                "inventory-setup-exists",
                new SuggestedCommand(InventoryRules.Name<SetInventoryPostingSetup>(), $"Set the inventory posting setup of {item.ProductGroup}."),
                ErrorArgs.Of(("productGroup", item.ProductGroup))));
        }
        else if (item.CostingMethod == CostingMethod.Standard)
        {
            CheckStandard(company, item, setup, field ?? at + ".itemNo", reads, errors);
        }

        return setup;
    }

    /// <summary>
    /// A standard item posts only with an active standard (<c>item.standard-cost-missing</c>) and a setup that names the
    /// purchase price variance and standard revaluation accounts (<c>inventory.standard-accounts-missing</c>;
    /// docs/specs/manufacturing.md MF26).
    /// </summary>
    internal static void CheckStandard(CompanyId company, ItemState item, InventoryPostingSetupState setup, string field, IReadContext reads, List<TypedError> errors)
    {
        if (StandardCosts.Standard(company, item.No, reads) is null)
        {
            errors.Add(new TypedError(
                InventoryErrors.ItemStandardCostMissing,
                $"Item {item.No} is valued at standard cost but has no active standard.",
                field,
                "standard-item-has-active-standard",
                new SuggestedCommand(InventoryRules.Name<ActivateStandardCost>(), $"Activate a standard of {item.No}."),
                ErrorArgs.Of(("item", item.No))));
        }
        else if (setup.PurchasePriceVarianceAccount is null || setup.StandardRevaluationAccount is null)
        {
            errors.Add(new TypedError(
                InventoryErrors.StandardAccountsMissing,
                $"Product group {item.ProductGroup} needs a purchase price variance and a standard revaluation account for standard item {item.No}.",
                field,
                "standard-accounts-set",
                new SuggestedCommand(InventoryRules.Name<SetInventoryPostingSetup>(), $"Add both accounts to the inventory posting setup of {item.ProductGroup}."),
                ErrorArgs.Of(("productGroup", item.ProductGroup), ("item", item.No))));
        }
    }

    internal static void CheckBin(LocationState location, string? bin, bool inbound, string at, List<TypedError> errors, string member = "bin")
    {
        var path = at + "." + member;
        if (!location.BinsRequired)
        {
            if (bin is not null)
            {
                errors.Add(new TypedError(InventoryErrors.BinNotUsed, $"Location {location.Code} does not use bins.", path, "bins-follow-location", args: ErrorArgs.Of(("location", location.Code))));
            }

            return;
        }

        if (bin is null)
        {
            errors.Add(new TypedError(InventoryErrors.BinRequired, $"Location {location.Code} requires a bin on every line.", path, "bins-follow-location", args: ErrorArgs.Of(("location", location.Code))));
            return;
        }

        var state = location.Bins.FirstOrDefault(b => b.Code == bin);
        if (state is null)
        {
            errors.Add(LocationHandlers.BinNotFound(location.Code, bin, path));
        }
        else if (inbound && state.Blocked)
        {
            errors.Add(new TypedError(InventoryErrors.BinBlocked, $"Bin {bin} at {location.Code} is blocked.", path, "bin-not-blocked", args: ErrorArgs.Of(("location", location.Code), ("bin", bin))));
        }
    }

    /// <summary>The lot follows the item's tracking; true when the line's lot is acceptable.</summary>
    internal static bool CheckLot(ItemState item, string? lot, string at, List<TypedError> errors)
    {
        var path = at + ".lot";
        if (item.Tracking == ItemTracking.Lot && string.IsNullOrWhiteSpace(lot))
        {
            errors.Add(new TypedError(InventoryErrors.LotRequired, $"Item {item.No} is tracked by lot; the line needs a lot.", path, "lot-follows-tracking", args: ErrorArgs.Of(("item", item.No))));
            return false;
        }

        if (item.Tracking != ItemTracking.Lot && lot is not null)
        {
            errors.Add(new TypedError(InventoryErrors.LotNotUsed, $"Item {item.No} is not tracked by lot.", path, "lot-follows-tracking", args: ErrorArgs.Of(("item", item.No))));
            return false;
        }

        return true;
    }

    internal static DateOnly? ResolveLotExpiry(CompanyId company, string item, string lot, DateOnly? given, string at, IReadContext reads, Dictionary<(string, string), DateOnly?> seen, List<TypedError> errors)
    {
        DateOnly? known;
        if (!seen.TryGetValue((item, lot), out known))
        {
            // A value read of the expiry only: it is fixed at the lot's first receipt, so a movement of the lot elsewhere
            // (which changes the row's quantity) does not make this receipt decide again.
            known = reads.Use<StockLotState, DateOnly?>(InventoryStreams.Lot(company, item, lot), l => l?.Expiry);
        }

        if (known is { } expiry && given is { } other && other != expiry)
        {
            errors.Add(new TypedError(
                InventoryErrors.LotExpiryConflict,
                $"Lot {lot} expires on {InventoryRules.Day(expiry)}.",
                at + ".lotExpiry",
                "lot-expiry-fixed",
                args: ErrorArgs.Of(("expiry", InventoryRules.Day(expiry)), ("lot", lot))));
            return known;
        }

        var resolved = known ?? given;
        seen[(item, lot)] = resolved;
        return resolved;
    }

    /// <summary>
    /// A lot's measured attributes on an inbound line (manufacturing I-M7): checked (≥ 0, 6 decimals, the width 3); the
    /// line that creates a lot of an item with attributes states every one (<c>lot.attributes-required</c>); a later line
    /// leaves them out or repeats them exactly (<c>lot.attributes-conflict</c>). Returns what the movement line carries:
    /// the attributes of a new lot, else null. The lot row is read by value (its attributes only).
    /// </summary>
    internal static LotAttributes? ResolveLotAttributes(CompanyId company, ItemState item, string lot, LotAttributes? given, string at, IReadContext reads, Dictionary<(string, string), LotAttributes?> seen, List<TypedError> errors)
    {
        var path = at + ".lotAttributes";
        if (given is not null && !CheckLotAttributes(given, path, errors))
        {
            return null;
        }

        bool exists;
        LotAttributes? known;
        if (seen.TryGetValue((item.No, lot), out known))
        {
            exists = true;
        }
        else
        {
            (exists, known) = reads.Use<StockLotState, (bool, LotAttributes?)>(InventoryStreams.Lot(company, item.No, lot), l => (l is not null, l?.Attributes));
        }

        if (known is not null)
        {
            if (given is not null && FirstDifference(known, given) is { } name)
            {
                var value = Attribute(known, name);
                errors.Add(new TypedError(
                    InventoryErrors.LotAttributesConflict,
                    $"Lot {lot} has {Wire(name)} {InventoryRules.Number(value ?? 0m)}.",
                    path + "." + Wire(name),
                    "lot-attributes-fixed",
                    new SuggestedCommand("lot.correct-attributes", "Correct the lot's attributes."),
                    ErrorArgs.Of((Wire(name), value is { } v ? InventoryRules.Number(v) : ""), ("lot", lot))));
            }

            seen[(item.No, lot)] = known;
            return null;
        }

        if (!exists && item.LotAttributes is { } required)
        {
            var missing = Enum.GetValues<LotAttribute>().Where(a => required.Has(a) && (given is null || Attribute(given, a) is null)).Select(Wire).ToArray();
            if (missing.Length > 0)
            {
                errors.Add(new TypedError(
                    InventoryErrors.LotAttributesRequired,
                    $"A new lot of {item.No} states {string.Join(", ", missing)}.",
                    path,
                    "new-lot-states-attributes",
                    args: ErrorArgs.Of(("missing", string.Join(",", missing)), ("item", item.No))));
                return null;
            }
        }

        if (exists)
        {
            seen[(item.No, lot)] = null;
            return null;
        }

        seen[(item.No, lot)] = given;
        return given;
    }

    /// <summary>Each attribute ≥ 0 with at most 6 decimals, the width at most 3 (<c>lot.attributes-invalid</c>, args the attribute).</summary>
    internal static bool CheckLotAttributes(LotAttributes attributes, string path, List<TypedError> errors)
    {
        var before = errors.Count;
        foreach (var a in Enum.GetValues<LotAttribute>())
        {
            if (Attribute(attributes, a) is not { } value)
            {
                continue;
            }

            var places = a == LotAttribute.Width ? 3 : InventoryRules.QuantityDecimals;
            if (value < 0 || InventoryRules.Decimals(value) > places)
            {
                errors.Add(new TypedError(
                    InventoryErrors.LotAttributesInvalid,
                    $"The {Wire(a)} must be at least 0 with at most {places} decimals.",
                    path + "." + Wire(a),
                    "lot-attribute-format",
                    args: ErrorArgs.Of((Wire(a), InventoryRules.Number(value)))));
            }
        }

        return errors.Count == before;
    }

    internal static decimal? Attribute(LotAttributes attributes, LotAttribute name) => name switch
    {
        LotAttribute.Width => attributes.Width,
        LotAttribute.Thickness => attributes.Thickness,
        LotAttribute.Length => attributes.Length,
        _ => attributes.Weight,
    };

    internal static string Wire(LotAttribute name) => name switch
    {
        LotAttribute.Width => "width",
        LotAttribute.Thickness => "thickness",
        LotAttribute.Length => "length",
        _ => "weight",
    };

    private static LotAttribute? FirstDifference(LotAttributes known, LotAttributes given) =>
        Enum.GetValues<LotAttribute>().Where(a => Attribute(given, a) is { } g && Attribute(known, a) != g).Select(a => (LotAttribute?)a).FirstOrDefault();

    internal static void CheckSerials(ItemState item, decimal quantity, IReadOnlyList<string>? serials, string at, HashSet<(string, string)> seen, List<TypedError> errors)
    {
        var path = at + ".serials";
        if (item.Tracking != ItemTracking.Serial)
        {
            if (serials is { Count: > 0 })
            {
                errors.Add(new TypedError(InventoryErrors.SerialsNotUsed, $"Item {item.No} is not tracked by serial number.", path, "serials-follow-tracking", args: ErrorArgs.Of(("item", item.No))));
            }

            return;
        }

        var given = serials ?? [];
        if (InventoryRules.QuantityValid(quantity, whole: true) && given.Count != quantity)
        {
            errors.Add(new TypedError(
                InventoryErrors.SerialCountMismatch,
                $"The line has {given.Count} serial numbers for a quantity of {InventoryRules.Number(quantity)}.",
                path,
                "one-serial-per-unit",
                args: ErrorArgs.Of(("quantity", InventoryRules.Number(quantity)), ("serials", given.Count.ToString(CultureInfo.InvariantCulture)))));
        }

        for (var j = 0; j < given.Count; j++)
        {
            var serialPath = string.Create(CultureInfo.InvariantCulture, $"{path}[{j}]");
            if (string.IsNullOrWhiteSpace(given[j]))
            {
                errors.Add(new TypedError(InventoryErrors.SerialCountMismatch, "A serial number is blank.", serialPath, "one-serial-per-unit"));
            }
            else if (!seen.Add((item.No, given[j])))
            {
                errors.Add(new TypedError(InventoryErrors.SerialDuplicate, $"Serial number {given[j]} appears twice in the document.", serialPath, "serial-once-per-document", args: ErrorArgs.Of(("serial", given[j]))));
            }
        }
    }

    /// <summary>The offset account: an existing, unblocked account that allows direct posting and is no inventory account.</summary>
    private static string? CheckOffset(CompanyId company, string account, string at, IReadOnlyList<string> inventoryAccounts, IReadContext reads, List<TypedError> errors)
    {
        var path = at + ".offsetAccount";
        if (inventoryAccounts.Contains(account, StringComparer.Ordinal))
        {
            errors.Add(new TypedError(InventoryErrors.OffsetIsInventory, $"Account {account} is an inventory account.", path, "offset-not-inventory", args: ErrorArgs.Of(("account", account))));
            return null;
        }

        var lookup = PostingSetup.DirectPostingAccount(company, account, path, reads);
        if (lookup.Error is { } error)
        {
            errors.Add(error);
            return null;
        }

        return account;
    }

    internal static TypedError SerialNotInStock(string serial, StockSerialState? held, string field) => new(
        InventoryErrors.SerialNotInStock,
        held is { InStock: true } ? $"Serial number {serial} is at {held.LocationCode}, not here." : $"Serial number {serial} is not in stock.",
        field,
        "serial-in-one-place",
        args: held is { InStock: true }
            ? ErrorArgs.Of(("serial", serial), ("location", held.LocationCode), ("bin", held.Bin))
            : ErrorArgs.Of(("serial", serial)));

    internal static TypedError Insufficient(string item, string location, string? bin, string? lot, IReadOnlyList<string>? serials, decimal available, decimal requested, string field) => new(
        InventoryErrors.Insufficient,
        $"There is not enough {item} in stock at {location}: {InventoryRules.Number(available)} available, {InventoryRules.Number(requested)} requested.",
        field,
        "no-negative-stock",
        args: ErrorArgs.Of(
            ("item", item),
            ("location", location),
            ("bin", bin),
            ("lot", lot),
            ("serial", serials is { Count: > 0 } ? string.Join(", ", serials) : null),
            ("available", InventoryRules.Number(available)),
            ("requested", InventoryRules.Number(requested))));

    /// <summary>
    /// The stock streams of the items, read with a version read, in the order the items first appear; refuses a
    /// posting dated before the latest movement of any of them.
    /// </summary>
    internal static Dictionary<string, StreamWork> Streams(CompanyId company, IEnumerable<string> items, string location, DateOnly date, IReadContext reads, List<TypedError> errors)
    {
        var streams = new Dictionary<string, StreamWork>(StringComparer.Ordinal);
        var currency = InventoryRules.AccountingCurrency(reads) ?? default;
        foreach (var item in items)
        {
            if (streams.ContainsKey(item))
            {
                continue;
            }

            var stream = InventoryStreams.Stock(company, item, location);
            var state = reads.Get<StockState>(stream);
            if (state is not null && state.LastDate > date)
            {
                errors.Add(new TypedError(
                    InventoryErrors.Backdated,
                    $"{item} at {location} has a movement on {InventoryRules.Day(state.LastDate)}.",
                    "postingDate",
                    "no-backdating",
                    args: ErrorArgs.Of(("item", item), ("location", location), ("lastDate", InventoryRules.Day(state.LastDate)))));
            }

            var firstOfItem = state is null && !reads.Use<ItemMovedRow, bool>(InventoryStreams.ItemMoved(company, item), r => r is not null);
            var itemState = InventoryRules.Item(company, item, reads);
            streams[item] = new StreamWork(item, location, stream, state, firstOfItem, StandardOf(company, item, reads), currency)
            {
                Specific = itemState is { CostingMethod: CostingMethod.Specific },
                LengthIsQuantity = itemState is { LengthIsQuantity: true },
            };
        }

        return streams;
    }

    /// <summary>
    /// The value a movement line moved (its stock movement row's line), for the reversal of a standard line whose document does
    /// not say it. Each row is a name of the plan, so a reversal that reads them needs more names than its posting (#922).
    /// </summary>
    internal static decimal MovedValue(CompanyId company, StockLineRef line, IReadContext reads) =>
        reads.Use<StockMovementRow, decimal?>(
            InventoryStreams.Movement(company, line.ItemNo, line.LocationCode, line.Version),
            r => r is not null && line.Line >= 1 && line.Line <= r.Lines.Count ? r.Lines[line.Line - 1].Value : null)
        ?? throw new InvalidOperationException($"{line.ItemNo}/{line.LocationCode} v{line.Version}/{line.Line} was posted, so its movement row exists.");

    /// <summary>The value standard s of a standard item (a value read), or null for an item of any other method.</summary>
    internal static decimal? StandardOf(CompanyId company, string item, IReadContext reads) =>
        InventoryRules.Item(company, item, reads) is { CostingMethod: CostingMethod.Standard }
            ? StandardCosts.Standard(company, item, reads)
            : null;

    /// <summary>The document event, one movement per stream, the dimension registrations and the entry.</summary>
    private static Decision Finish(Decision decision, IEnumerable<StreamWork> streams, string no, StockMovementKind kind, DateOnly date, JournalLines journal, IEnumerable<DimensionResolution> dimensions)
    {
        foreach (var stream in streams)
        {
            decision = decision.AndEmit(stream.Stream, new StockMovementPosted(stream.Item, stream.Location, no, kind, date, stream.Version, stream.Version == 1, stream.FirstOfItem && kind != StockMovementKind.Reversal, stream.Lines) { Specific = stream.Specific, LengthIsQuantity = stream.LengthIsQuantity });
        }

        var registered = new HashSet<StreamId>();
        foreach (var registration in dimensions.Select(d => d.Registration).OfType<EmittedEvent>())
        {
            if (registered.Add(registration.Stream))
            {
                decision = decision.AndEmit(registration.Stream, registration.Event);
            }
        }

        return journal.Build() is { } entry ? decision.AndPost(entry) : decision;
    }

    /// <summary>One stock stream a posting touches: what it holds while the lines are valued, and the movement it makes.</summary>
    /// <remarks>
    /// A standard stream (<paramref name="standard"/> set) values every line by the standard value rule
    /// (docs/specs/manufacturing.md, "A standard item's value rule"): in, round((Q + q) × s) − V; out, V − round((Q − q) × s),
    /// so the stream always holds round(Q × s).
    /// </remarks>
    internal sealed class StreamWork(string item, string location, StreamId stream, StockState? state, bool firstOfItem, decimal? standard = null, Currency currency = default)
    {
        private readonly Dictionary<(string? Bin, string? Lot), decimal> _buckets = Load(state);
        private readonly Dictionary<string, (decimal Quantity, decimal Value)> _units = LoadUnits(state);
        private readonly Dictionary<string, List<(string? Lot, decimal Quantity)>> _ownLeft = new(StringComparer.Ordinal);
        private readonly Dictionary<string, decimal> _drawnByLot = new(StringComparer.Ordinal);
        private decimal _drawnTotal;

        public string Item { get; } = item;

        public string Location { get; } = location;

        public StreamId Stream { get; } = stream;

        public bool FirstOfItem { get; } = firstOfItem;

        public long Version { get; } = (state?.Version ?? 0) + 1;

        public decimal Quantity { get; private set; } = state?.Quantity ?? 0m;

        public decimal Value { get; private set; } = state?.Value ?? 0m;

        public List<StockMovementLine> Lines { get; } = [];

        public decimal Bucket(string? bin, string? lot) => _buckets.GetValueOrDefault((bin, lot));

        /// <summary>A fresh copy at the committed state, with no lines.</summary>
        public StreamWork Copy() => new(Item, Location, Stream, state, FirstOfItem, Standard, currency) { Specific = Specific, LengthIsQuantity = LengthIsQuantity };

        /// <summary>A fresh copy at the committed state that never sets <c>firstOfItem</c> (a transfer-in: the transfer-out of the same command sets it).</summary>
        public StreamWork NotFirstOfItem() => new(Item, Location, Stream, state, firstOfItem: false, Standard, currency) { Specific = Specific, LengthIsQuantity = LengthIsQuantity };

        /// <summary>True for a specific item's stream: an outbound line naming a lot or serial goes out at that unit's own value.</summary>
        public bool Specific { get; init; }

        /// <summary>True when the item's quantity is a length (I-M7): the lot rows keep the remaining length.</summary>
        public bool LengthIsQuantity { get; init; }

        /// <summary>
        /// The provisional value of an outbound line: a standard stream's rule; a specific item's lot or serial at its own
        /// value, round(V_unit × q / Q_unit) (the last unit taking V_unit; docs/specs/manufacturing.md, "Specific costing");
        /// otherwise the average take round(V × q / Q), the last unit taking V.
        /// </summary>
        public decimal OutProvisional(decimal quantity, string? lot, IReadOnlyList<string>? serials)
        {
            if (Standard is not null)
            {
                return OutValue(quantity);
            }

            if (Specific && SpecificValue(quantity, lot, serials) is { } own)
            {
                return own;
            }

            return quantity == Quantity ? Value : InventoryRules.Round(Value * quantity / Quantity, currency);
        }

        private decimal? SpecificValue(decimal quantity, string? lot, IReadOnlyList<string>? serials)
        {
            if (serials is { Count: > 0 })
            {
                if (!serials.All(_units.ContainsKey))
                {
                    return null;
                }

                var total = 0m;
                foreach (var serial in serials)
                {
                    total += _units[serial].Value;
                    _units.Remove(serial);
                }

                return total;
            }

            if (lot is null || !_units.TryGetValue(lot, out var unit) || unit.Quantity <= 0m)
            {
                return null;
            }

            var value = quantity >= unit.Quantity ? unit.Value : InventoryRules.Round(unit.Value * quantity / unit.Quantity, currency);
            _units[lot] = (unit.Quantity - quantity, unit.Value - value);
            return value;
        }

        private static Dictionary<string, (decimal Quantity, decimal Value)> LoadUnits(StockState? state) =>
            (state?.Units ?? []).ToDictionary(u => u.Key, u => (u.Quantity, u.Value), StringComparer.Ordinal);

        /// <summary>The value standard s of a standard item's stream, or null.</summary>
        public decimal? Standard { get; } = standard;

        /// <summary>A standard stream's inbound value of <paramref name="quantity"/> now: round((Q + q) × s) − V.</summary>
        public decimal InValue(decimal quantity) => InventoryRules.Round((Quantity + quantity) * Standard!.Value, currency) - Value;

        /// <summary>A standard stream's outbound value of <paramref name="quantity"/> now: V − round((Q − q) × s).</summary>
        public decimal OutValue(decimal quantity) => Value - InventoryRules.Round((Quantity - quantity) * Standard!.Value, currency);

        /// <summary>The date a movement of this stream gets: <paramref name="date"/>, or the stream's last movement date when later (never backdated).</summary>
        public DateOnly MovementDate(DateOnly date) => state is not null && state.LastDate > date ? state.LastDate : date;

        public void Take(string? bin, string? lot, decimal quantity, decimal value)
        {
            _buckets[(bin, lot)] = Bucket(bin, lot) - quantity;
            Quantity -= quantity;
            Value -= value;
        }

        public void Put(string? bin, string? lot, decimal quantity, decimal value)
        {
            _buckets[(bin, lot)] = Bucket(bin, lot) + quantity;
            Quantity += quantity;
            Value += value;
        }

        /// <summary>Back to the committed state, once the lines are valued (the fold applies them again).</summary>
        public void Rewind()
        {
            _buckets.Clear();
            foreach (var (key, quantity) in Load(state))
            {
                _buckets[key] = quantity;
            }

            Quantity = state?.Quantity ?? 0m;
            Value = state?.Value ?? 0m;
            _units.Clear();
            foreach (var (key, unit) in LoadUnits(state))
            {
                _units[key] = unit;
            }

            _ownLeft.Clear();
            _drawnByLot.Clear();
            _drawnTotal = 0m;
        }

        /// <summary>Adds a line to the movement; returns its number, from 1.</summary>
        public int Add(StockMovementLine line)
        {
            Lines.Add(line);
            return Lines.Count;
        }

        private static Dictionary<(string? Bin, string? Lot), decimal> Load(StockState? state) =>
            (state?.Buckets ?? []).ToDictionary(b => (b.Bin, b.Lot), b => b.Quantity);

        /// <summary>The committed state the work started from.</summary>
        public StockState? State => state;

        /// <summary>The quantity of a lot here (every bin), after the lines taken so far.</summary>
        public decimal LotQuantity(string lot) => _buckets.Where(b => b.Key.Lot == lot).Sum(b => b.Value);

        /// <summary>
        /// The reservation check of an outbound line (I-M8; docs/specs/manufacturing.md erratum E88): the lines of one command
        /// are checked in order, each lowering <paramref name="own"/>, the reservation of the component line it consumes for
        /// (keyed by <paramref name="ownKey"/>, so several lines of one component line share it), by use: the part of its lot,
        /// then the part for no lot, then other lots in ordinal order. The line fits iff afterwards reserved ≤ on hand for
        /// the item and location (every reservation) and for its lot (lot reservations). Null when it fits (its draw is then
        /// kept for the later lines); else <c>stock.reserved</c> with the binding figures.
        /// </summary>
        public TypedError? CheckReserved(string? lot, decimal quantity, IReadOnlyList<LotReservation>? own, string field, string? ownKey = null)
        {
            static string Plain(decimal value) => InventoryRules.Number(value / 1.000000000000000000000000000000000m);

            if (state is not { Reserved: > 0 } held)
            {
                return null;
            }

            // What this line releases of its own reservation by use, in DrawDown's order.
            List<(string? Lot, decimal Quantity)>? parts = null;
            var draws = new List<(int Index, decimal Quantity)>();
            if (own is { Count: > 0 })
            {
                var key = ownKey ?? field;
                if (!_ownLeft.TryGetValue(key, out parts))
                {
                    parts = [.. own.Select(r => (r.Lot, r.Quantity))];
                    _ownLeft[key] = parts;
                }

                var left = quantity;
                var order = Enumerable.Range(0, parts.Count)
                    .OrderBy(i => lot is not null && parts[i].Lot == lot ? 0 : parts[i].Lot is null ? 1 : 2)
                    .ThenBy(i => parts[i].Lot ?? "", StringComparer.Ordinal)
                    .ToArray();
                foreach (var i in order)
                {
                    var take = Math.Min(left, parts[i].Quantity);
                    if (take > 0m)
                    {
                        draws.Add((i, take));
                        left -= take;
                    }
                }
            }

            var drawTotal = draws.Sum(d => d.Quantity);
            var reservedNow = held.Reserved - _drawnTotal;
            var total = (Quantity, reservedNow, Quantity - reservedNow + drawTotal);
            var binding = total;
            if (lot is not null)
            {
                var lotReserved = held.ReservedByLot.Where(r => r.Lot == lot).Sum(r => r.Quantity) - _drawnByLot.GetValueOrDefault(lot);
                var drawLot = draws.Where(d => parts![d.Index].Lot == lot).Sum(d => d.Quantity);
                var onLot = LotQuantity(lot);
                var lotAvailable = onLot - lotReserved + drawLot;
                if (lotAvailable < binding.Item3)
                {
                    binding = (onLot, lotReserved, lotAvailable);
                }
            }

            if (quantity <= binding.Item3)
            {
                foreach (var (i, take) in draws)
                {
                    var part = parts![i];
                    parts[i] = (part.Lot, part.Quantity - take);
                    _drawnTotal += take;
                    if (part.Lot is { } drawnLot)
                    {
                        _drawnByLot[drawnLot] = _drawnByLot.GetValueOrDefault(drawnLot) + take;
                    }
                }

                return null;
            }

            return new TypedError(
                InventoryErrors.Reserved,
                $"{Item} at {Location}: {Plain(Math.Max(0m, binding.Item3))} is available; the rest is reserved.",
                field,
                "outbound-within-available",
                args: ErrorArgs.Of(
                    ("item", Item),
                    ("location", Location),
                    ("onHand", Plain(binding.Item1)),
                    ("reserved", Plain(binding.Item2)),
                    ("available", Plain(Math.Max(0m, binding.Item3)))));
        }

    }

    /// <summary>
    /// The entry of a document: one inventory line per document line (with its stock reference, no dimensions), and the
    /// offset lines grouped per account and dimension set in order of first appearance. Zero lines are left out.
    /// </summary>
    internal sealed class JournalLines(string no, DateOnly date, Currency currency)
    {
        private readonly List<JournalLine> _inventory = [];
        private readonly List<(string Account, Dimensions Dimensions, Func<string> Name)> _offsetOrder = [];
        private readonly Dictionary<(string Account, Dimensions Dimensions), decimal> _offsets = [];

        public void Inventory(string account, decimal amount, StockRef stock, string description)
        {
            if (amount != 0)
            {
                _inventory.Add(new JournalLine(account, new Money(amount, currency), Dimensions.None, Description: $"{no} {description}", Stock: stock));
            }
        }

        public void Offset(string account, decimal amount, Dimensions dimensions, string name) => Offset(account, amount, dimensions, () => name);

        /// <summary>
        /// The same with a name that is read once the line is made, so never for a zero line. A reversal gives the adjustment account
        /// this way: its posting need not have read that name, and each name read counts for the plan's limit (#922).
        /// </summary>
        public void Offset(string account, decimal amount, Dimensions dimensions, Func<string> name)
        {
            if (R957.OldRead) { name(); }
            var key = (account, dimensions);
            if (!_offsets.ContainsKey(key))
            {
                _offsets[key] = 0m;
                _offsetOrder.Add((account, dimensions, name));
            }

            _offsets[key] += amount;
        }

        public JournalEntry? Build()
        {
            var lines = _inventory
                .Concat(_offsetOrder
                    .Select(o => (o, Amount: _offsets[(o.Account, o.Dimensions)]))
                    .Where(x => x.Amount != 0)
                    .Select(x => new JournalLine(x.o.Account, new Money(x.Amount, currency), x.o.Dimensions, Description: $"{no} {x.o.Name()}")))
                .ToArray();
            return lines.Length == 0 ? null : new JournalEntry(date, lines, no);
        }
    }
}

#pragma warning disable
public static class R957 { public static bool OldRead; public static decimal Garbage; }
