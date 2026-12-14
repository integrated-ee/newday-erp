using System.Globalization;
using System.Text;
using System.Text.Json;
using NewDay.Kernel;

namespace NewDay.Modules.Inventory;

/// <summary>
/// <c>stock.lots</c> (docs/specs/manufacturing.md, "Lot dimensions", decisions 70 and 79): the lots of up to 20 items with
/// quantity on hand, ordered by width across the items. Each item's lots are a partition of the width index, one entry per
/// lot and location with stock, keyed by the width in micrometres (12 digits, so ordinal order is numeric order), the lot
/// and the location. A page merges the partitions by that key (then item), reads at most 10 × limit entries, applies the
/// other filters while it scans and continues from where the scan stopped, so it reads O(page) states.
/// </summary>
internal static class LotReads
{
    private const string WidthIndex = "inventory.lot-width";

    /// <summary>The most items one query names (decision 79).</summary>
    public const int MaxItems = 20;

    /// <summary>How many index entries a page reads at most, per row of its limit.</summary>
    private const int ScanFactor = 10;

    internal static IModuleBuilder Register(IModuleBuilder builder) => builder
        .ListIndex<StockLotState>(WidthIndex, InventoryStreams.LotCategory, WidthEntries)
        .Query(QueryDefinition.For<StockLotRow>(InventoryM2ReadNames.Lots, InventoryM2ReadNames.Lot, LotsAsync).WithOpenField("lotId"))
        .RecordRead(RecordReadDefinition.For<StockLotView>(InventoryM2ReadNames.Lot, InventoryStreams.LotCategory, ReadLotAsync) with
        {
            // The id is {itemNo}:{lot} with the lot as sent (the key escapes it), raw first, then unescaped (#745).
            Locate = async (scope, id, ct) => (await FindLotAsync(scope, id, ct).ConfigureAwait(false))?.Row.Stream,
            TitleField = "lot",
            History = true,
            Actions =
            [
                new RecordAction(
                    InventoryRules.Name<CorrectLotAttributes>(),
                    new Dictionary<string, string> { ["itemNo"] = "itemNo", ["lot"] = "lot", ["attributes"] = "attributes" },
                    new Dictionary<string, string> { ["en"] = "Correct dimensions", ["et"] = "Paranda mõõtmeid" },
                    WhenField: "hasAttributes",
                    WhenEquals: "true"),
            ],
        });

    /// <summary>
    /// The lot row a <c>stock-lot</c> id names, with its item number; null when there is none. Tries the raw route id first
    /// so a lot literally containing '%' (e.g. A%20B) is not double-unescaped (#535); falls back to unescaping only when the
    /// host left an encoded character such as %2F in the segment. The record read and its probe (#745) both find lots here.
    /// </summary>
    private static async Task<(string ItemNo, StateRow Row)?> FindLotAsync(ReadScope scope, string id, CancellationToken ct)
    {
        async Task<(string ItemNo, StateRow Row)?> FindAsync(string candidate)
        {
            var colon = candidate.IndexOf(':', StringComparison.Ordinal);
            if (colon <= 0 || colon == candidate.Length - 1)
            {
                return null;
            }

            var (itemNo, lotNo) = (candidate[..colon], candidate[(colon + 1)..]);
            var row = await scope.State.GetStateAsync(scope.Tenant, InventoryStreams.Lot(scope.Company, itemNo, lotNo), ct).ConfigureAwait(false);
            return row is { State: StockLotState } ? (itemNo, row) : null;
        }

        var raw = id ?? "";
        var found = await FindAsync(raw).ConfigureAwait(false);
        if (found is null)
        {
            var unescaped = Uri.UnescapeDataString(raw);
            if (!string.Equals(unescaped, raw, StringComparison.Ordinal))
            {
                found = await FindAsync(unescaped).ConfigureAwait(false);
            }
        }

        return found;
    }

    /// <summary>
    /// The <c>stock-lot</c> record: id <c>{itemNo}:{lot}</c> split at the first ':' (item numbers never contain one); the
    /// lot's attributes, remaining length and quantity per location; <c>hasAttributes</c> when the item has lot attributes.
    /// </summary>
    private static async Task<RecordSnapshot?> ReadLotAsync(ReadScope scope, string id, CancellationToken ct)
    {
        if (await FindLotAsync(scope, id, ct).ConfigureAwait(false) is not { ItemNo: var itemNo, Row: { State: StockLotState lot } row })
        {
            return null;
        }

        var item = (await scope.State.GetStateAsync(scope.Tenant, InventoryStreams.Item(scope.Company, itemNo), ct).ConfigureAwait(false))?.State as ItemState;
        var a = lot.Attributes;
        var onHand = lot.Locations.Sum(l => l.Quantity);
        return new RecordSnapshot(row.Stream, row.Version, new StockLotView(
            lot.ItemNo,
            lot.Lot,
            lot.Expiry,
            a?.Width,
            a?.Thickness,
            a?.Length,
            a?.Weight,
            lot.LengthIsQuantity ? onHand : lot.RemainingLength,
            lot.LengthIsQuantity,
            onHand,
            [.. lot.Locations.Select(l => new StockLotLocationView(l.LocationCode, l.Quantity))],
            a,
            item?.LotAttributes is not null ? "true" : "false"));
    }

    /// <summary>The width key of a width in mm: micrometres as a 12-digit zero-padded integer; no width sorts as 0.</summary>
    public static string WidthKey(decimal? width) =>
        decimal.ToInt64(decimal.Round((width ?? 0m) * 1000m, 0, MidpointRounding.AwayFromZero)).ToString("D12", CultureInfo.InvariantCulture);

    private static string ItemPartition(string company, string item) => ListKeys.Filter(company, "item", item);

    private static string LocationPartition(string company, string location) => ListKeys.Filter(company, "location", location);

    /// <summary>
    /// Per location with stock: an entry in the item's partition (width key, lot, location) and one in the location's
    /// partition (item, width key, lot), so a width correction moves both in its commit (PW93).
    /// </summary>
    private static IReadOnlyList<ListIndexEntry> WidthEntries(StreamId stream, StockLotState lot)
    {
        var company = ListKeys.Company(stream);
        var partition = ItemPartition(company, lot.ItemNo);
        var width = WidthKey(lot.Attributes?.Width);
        var entries = new List<ListIndexEntry>();
        foreach (var l in lot.Locations.Where(l => l.Quantity > 0))
        {
            entries.Add(new ListIndexEntry(partition, ListKeys.Join(width, lot.Lot, l.LocationCode)));
            entries.Add(new ListIndexEntry(LocationPartition(company, l.LocationCode), ListKeys.Join(lot.ItemNo, width, lot.Lot)));
        }

        return entries;
    }

    private sealed record Filters(
        string? Location, decimal? WidthMin, decimal? WidthMax, decimal? ThicknessMin, decimal? ThicknessMax, decimal? LengthMin, decimal? WeightMin, decimal? WeightMax, bool AvailableOnly);

    /// <summary>One entry of the merge: its item, the index row and the location the entry is for.</summary>
    private sealed record Entry(string Item, ListIndexRow Row)
    {
        public string Location => Row.SortKey[(Row.SortKey.LastIndexOf(ListKeys.Separator) + 1)..];
    }

    /// <summary>Where the next page starts: the last entry's sort key, item and stream key.</summary>
    private sealed record Cursor(string SortKey, string Item);

    private static async Task<QueryPage> LotsAsync(ReadScope scope, QueryRequest request, CancellationToken ct)
    {
        var locationOnly = request.Filters.GetValueOrDefault("itemNo") is not { Length: > 0 } && request.Filters.GetValueOrDefault("locationCode") is { Length: > 0 };
        var items = locationOnly ? [] : Items(request.Filters.GetValueOrDefault("itemNo"));
        var filters = new Filters(
            request.Filters.GetValueOrDefault("locationCode") is { Length: > 0 } location ? location : null,
            Number(request, "widthMin"),
            Number(request, "widthMax"),
            Number(request, "thicknessMin"),
            Number(request, "thicknessMax"),
            Number(request, "lengthMin"),
            Number(request, "weightMin"),
            Number(request, "weightMax"),
            string.Equals(request.Filters.GetValueOrDefault("availableOnly"), "true", StringComparison.OrdinalIgnoreCase));
        var stocks = new Dictionary<(string, string), StockState?>();
        if (locationOnly)
        {
            return await LocationLotsAsync(scope, request, filters, stocks, ct).ConfigureAwait(false);
        }

        var low = filters.WidthMin is { } min ? WidthKey(Math.Ceiling(min * 1000m) / 1000m) : null;
        var high = filters.WidthMax is { } max ? ListKeys.RangeEnd(WidthKey(Math.Floor(max * 1000m) / 1000m)) : null;
        var cursor = request.After is null ? null : Decode(request.After, Hash(request));
        var company = ListKeys.Company(scope.Company);
        var budget = ScanFactor * request.Limit;

        // Each item's partition from the cursor (or the low key), up to the budget; a partition that filled its read may
        // have more entries than were read, so the merge stops at the least last entry of those (the horizon).
        var read = new List<Entry>();
        (string SortKey, string Item)? horizon = null;
        foreach (var item in items)
        {
            var after = cursor is null
                ? low is null ? null : new ListIndexCursor(low, "")
                : string.CompareOrdinal(item, cursor.Item) <= 0
                    ? new ListIndexCursor(cursor.SortKey, InventoryStreams.Lot(scope.Company, item, LotOf(cursor.SortKey)).Key)
                    : new ListIndexCursor(cursor.SortKey, "");
            var page = await scope.State.ListIndexAsync(scope.Tenant, new ListIndexRead(WidthIndex, ItemPartition(company, item), budget) { After = after }, ct).ConfigureAwait(false);
            var inRange = page.TakeWhile(r => high is null || ListIndexOrder.Compare(r.SortKey, high) < 0).ToArray();
            read.AddRange(inRange.Select(r => new Entry(item, r)));
            if (page.Count == budget && inRange.Length == page.Count)
            {
                var last = (page[^1].SortKey, item);
                horizon = horizon is null || Compare(last, horizon.Value) < 0 ? last : horizon;
            }
        }

        read.Sort((a, b) => Compare((a.Row.SortKey, a.Item), (b.Row.SortKey, b.Item)));
        var kept = new List<(Entry Entry, StockLotRow Row)>();
        Entry? examined = null;
        var scanned = 0;
        var ended = true;
        foreach (var entry in read)
        {
            if ((horizon is { } h && Compare((entry.Row.SortKey, entry.Item), h) > 0) || scanned >= budget)
            {
                ended = false;
                break;
            }

            scanned++;
            examined = entry;
            if (entry.Row.Row.State is StockLotState state && await RowAsync(scope, state, entry.Location, filters, stocks, ct).ConfigureAwait(false) is { } row)
            {
                kept.Add((entry, row));
                if (kept.Count > request.Limit)
                {
                    break;
                }
            }
        }

        var rows = kept.Take(request.Limit).ToArray();
        var next = kept.Count > request.Limit ? rows[^1].Entry
            : !ended ? examined
            : null;
        return new QueryPage([.. rows.Select(r => (object)r.Row)], next is null ? null : Encode(new Cursor(next.Row.SortKey, next.Item), Hash(request)));
    }

    /// <summary>
    /// <c>stock.lots</c> by location only (PW91, PW121): the location's partition of the width index (item, width key, lot).
    /// The partition holds exactly the lots with stock at the location, so without another filter the scan reads one
    /// page of entries and builds the rows of that page only: O(page). A width, thickness, length, weight or
    /// availability filter makes it a filtering scan of the shipped filters, bounded by the scan budget (LU14).
    /// </summary>
    private static async Task<QueryPage> LocationLotsAsync(ReadScope scope, QueryRequest request, Filters filters, Dictionary<(string, string), StockState?> stocks, CancellationToken ct)
    {
        var location = filters.Location!;
        var partition = LocationPartition(ListKeys.Company(scope.Company), location);
        var descending = request.Sort?.Descending ?? false;
        if (!Filtering(filters))
        {
            var plain = await scope.PageAsync(request, WidthIndex, new ListIndexScan(partition, descending), ct).ConfigureAwait(false);
            var built = new List<object>(plain.Rows.Count);
            foreach (var r in plain.Rows)
            {
                if (r.State is StockLotState lot && await RowAsync(scope, lot, location, filters, stocks, ct).ConfigureAwait(false) is { } row)
                {
                    built.Add(row);
                }
            }

            return new QueryPage(built, plain.Next);
        }

        var rows = new Dictionary<string, StockLotRow>(StringComparer.Ordinal);
        var scan = new ListIndexScan(partition, descending)
        {
            KeepAsync = async (r, token) =>
            {
                if (r.State is not StockLotState lot || await RowAsync(scope, lot, location, filters, stocks, token).ConfigureAwait(false) is not { } row)
                {
                    return false;
                }

                rows[r.Stream.Key] = row;
                return true;
            },
        };
        var page = await scope.PageAsync(request, WidthIndex, scan, ct).ConfigureAwait(false);
        return new QueryPage([.. page.Rows.Select(r => (object)rows[r.Stream.Key])], page.Next);
    }

    /// <summary>True when a filter other than the location narrows the rows (the location's partition does not cover it).</summary>
    private static bool Filtering(Filters f) =>
        f.WidthMin is not null || f.WidthMax is not null || f.ThicknessMin is not null || f.ThicknessMax is not null
        || f.LengthMin is not null || f.WeightMin is not null || f.WeightMax is not null || f.AvailableOnly;

    /// <summary>
    /// The row of a lot at a location if it passes the filters. Reserved and available: a lot's available quantity is
    /// its quantity less what is reserved of that lot, and never more than the stream's unreserved quantity (a
    /// reservation without a lot takes from every lot of the stream).
    /// </summary>
    private static async Task<StockLotRow?> RowAsync(ReadScope scope, StockLotState lot, string location, Filters f, Dictionary<(string, string), StockState?> stocks, CancellationToken ct)
    {
        if (lot.Locations.FirstOrDefault(l => l.LocationCode == location) is not { Quantity: > 0 } here)
        {
            return null;
        }

        if (f.Location is not null && here.LocationCode != f.Location)
        {
            return null;
        }

        if (!stocks.TryGetValue((lot.ItemNo, location), out var stock))
        {
            stock = (await scope.State.GetStateAsync(scope.Tenant, InventoryStreams.Stock(scope.Company, lot.ItemNo, location), ct).ConfigureAwait(false))?.State as StockState;
            stocks[(lot.ItemNo, location)] = stock;
        }

        var a = lot.Attributes;
        var byLot = stock?.ReservedByLot.Where(r => r.Lot == lot.Lot).Sum(r => r.Quantity) ?? 0m;
        var unreserved = stock is null ? here.Quantity : stock.Quantity - stock.Reserved;
        var available = Math.Max(0m, Math.Min(here.Quantity - byLot, unreserved));
        var reserved = here.Quantity - available;
        var remaining = lot.LengthIsQuantity ? here.Quantity : lot.RemainingLength;
        var compared = lot.LengthIsQuantity && f.AvailableOnly ? available : remaining;
        if (!Within(a?.Width, f.WidthMin, f.WidthMax)
            || !Within(a?.Thickness, f.ThicknessMin, f.ThicknessMax)
            || !Within(a?.Weight, f.WeightMin, f.WeightMax)
            || !Within(compared, f.LengthMin, null)
            || (f.AvailableOnly && available <= 0))
        {
            return null;
        }

        return new StockLotRow(
            ListKeys.Join(lot.ItemNo, lot.Lot, here.LocationCode),
            lot.ItemNo,
            lot.Lot,
            here.LocationCode,
            a?.Width,
            a?.Thickness,
            a?.Length,
            a?.Weight,
            remaining,
            here.Quantity,
            reserved,
            available,
            LotId: $"{lot.ItemNo}:{lot.Lot}",
            UnitCost: LotCosts.UnitCost(stock, lot.Lot));
    }

    private static bool Within(decimal? value, decimal? min, decimal? max) =>
        (min is null && max is null) || (value is { } v && (min is null || v >= min) && (max is null || v <= max));

    private static int Compare((string SortKey, string Item) a, (string SortKey, string Item) b)
    {
        var bySort = ListIndexOrder.Compare(a.SortKey, b.SortKey);
        return bySort != 0 ? bySort : string.CompareOrdinal(a.Item, b.Item);
    }

    private static string LotOf(string sortKey)
    {
        var parts = sortKey.Split(ListKeys.Separator);
        return string.Join(ListKeys.Separator, parts[1..^1]);
    }

    /// <summary>The item numbers of <c>itemNo</c>: required, comma-separated, at most <see cref="MaxItems"/>, each once.</summary>
    private static string[] Items(string? text)
    {
        var items = (text ?? "").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Distinct(StringComparer.Ordinal).ToArray();
        if (items.Length == 0)
        {
            throw new QueryRefusedException(new TypedError(
                "query.parameter-required", "stock.lots names its item: give itemNo (up to 20, comma-separated).", "itemNo", "lots-name-item"));
        }

        if (items.Length > MaxItems)
        {
            throw new QueryRefusedException(new TypedError(
                "query.parameter-invalid",
                $"stock.lots takes at most {MaxItems} items; {items.Length} were given.",
                "itemNo",
                "lots-item-limit",
                args: ErrorArgs.Of(("max", MaxItems.ToString(CultureInfo.InvariantCulture)), ("given", items.Length.ToString(CultureInfo.InvariantCulture)))));
        }

        return [.. items.Order(StringComparer.Ordinal)];
    }

    private static decimal? Number(QueryRequest request, string name)
    {
        if (request.Filters.GetValueOrDefault(name) is not { Length: > 0 } text)
        {
            return null;
        }

        return decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out var value)
            ? value
            : throw new QueryRefusedException(new TypedError("query.parameter-invalid", $"{name} is a number, e.g. 1000.", name, "lots-number-filter"));
    }

    // A cursor: "l1." + 16 hex digits of the query's hash + "." + base64url of the JSON of the last entry's key and item.
    private const string Prefix = "l1.";

    /// <summary>FNV-1a (64 bit) of the index and the request's filters: a cursor of another query is refused.</summary>
    private static ulong Hash(QueryRequest request)
    {
        var hash = 14695981039346656037UL;
        foreach (var part in request.Filters.OrderBy(f => f.Key, StringComparer.Ordinal).SelectMany(f => new[] { f.Key, f.Value }).Prepend(WidthIndex))
        {
            foreach (var b in Encoding.UTF8.GetBytes(part + "\u0000"))
            {
                hash = (hash ^ b) * 1099511628211UL;
            }
        }

        return hash;
    }

    private static string Encode(Cursor cursor, ulong hash) =>
        Prefix + hash.ToString("x16", CultureInfo.InvariantCulture) + "." + Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(cursor)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static Cursor Decode(string text, ulong hash)
    {
        if (!text.StartsWith(Prefix, StringComparison.Ordinal)
            || text.Length < Prefix.Length + 17
            || text[Prefix.Length + 16] != '.'
            || !string.Equals(text.Substring(Prefix.Length, 16), hash.ToString("x16", CultureInfo.InvariantCulture), StringComparison.Ordinal))
        {
            throw new FormatException("Not a cursor of this stock.lots query.");
        }

        var body = text[(Prefix.Length + 17)..].Replace('-', '+').Replace('_', '/');
        body = body.PadRight(body.Length + ((4 - (body.Length % 4)) % 4), '=');
        return JsonSerializer.Deserialize<Cursor>(Encoding.UTF8.GetString(Convert.FromBase64String(body)))
            ?? throw new FormatException("Not a cursor of this stock.lots query.");
    }
}
