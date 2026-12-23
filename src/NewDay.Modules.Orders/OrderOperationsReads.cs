using System.Text.Json.Nodes;
using NewDay.Kernel;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Sales;

namespace NewDay.Modules.Orders;

// docs/specs/operations-web.md (#504): the party names of the order lists (read at read time, once per party per read),
// the return lists and records, the sales-return lookup, the order posting setup list, Invoice on receipts and shipments,
// Edit on the order posting setup, and the grid and thin form views of the order lists. Reads only.

/// <summary>One return to a vendor of the purchase return list.</summary>
/// <param name="Id">The number.</param>
/// <param name="No">The number.</param>
/// <param name="VendorName">The vendor's name, read when the page is read.</param>
/// <param name="PostingDate">The posting date.</param>
/// <param name="NotCreditedValue">The value of the lines no vendor credit memo has credited yet.</param>
/// <param name="Reversed">True once reversed.</param>
/// <param name="VendorId">The vendor (a hidden filter).</param>
[AgentVisible(TrustReasons.CompanyText)]
public sealed record PurchaseReturnListRow(
    [Hidden] string Id,
    [Label("en", "No."), Label("et", "Nr"), RecordLink, Searchable] string No,
    [Label("en", "Vendor"), Label("et", "Hankija"), Searchable] string VendorName,
    [Label("en", "Posting date"), Label("et", "Kande kuupäev"), Sortable(SortOrder.Descending), RangeFilter] DateOnly PostingDate,
    [Label("en", "Not credited value"), Label("et", "Kreediteerimata väärtus"), Money] decimal NotCreditedValue,
    [Label("en", "Reversed"), Label("et", "Tühistatud"), Filter] bool Reversed,
    [Hidden, Label("en", "Vendor"), Label("et", "Hankija"), Filter(Lookup = PurchaseReadNames.Vendor)] Guid VendorId);

/// <summary>One customer return of the sales return list.</summary>
/// <param name="Id">The number.</param>
/// <param name="No">The number.</param>
/// <param name="CustomerName">The customer's name, read when the page is read.</param>
/// <param name="PostingDate">The posting date.</param>
/// <param name="NotCreditedQuantity">The returned quantity no credit memo has credited yet.</param>
/// <param name="Reversed">True once reversed.</param>
/// <param name="CustomerId">The customer (a hidden filter).</param>
[AgentVisible(TrustReasons.CompanyText)]
public sealed record SalesReturnListRow(
    [Hidden] string Id,
    [Label("en", "No."), Label("et", "Nr"), RecordLink, Searchable] string No,
    [Label("en", "Customer"), Label("et", "Klient"), Searchable] string CustomerName,
    [Label("en", "Posting date"), Label("et", "Kande kuupäev"), Sortable(SortOrder.Descending), RangeFilter] DateOnly PostingDate,
    [Label("en", "Not credited"), Label("et", "Kreediteerimata"), Scale(6)] decimal NotCreditedQuantity,
    [Label("en", "Reversed"), Label("et", "Tühistatud"), Filter] bool Reversed,
    [Hidden, Label("en", "Customer"), Label("et", "Klient"), Filter(Lookup = SalesReadNames.Customer)] Guid CustomerId);

/// <summary>One product group of the order posting setup list.</summary>
/// <param name="Id">The product group.</param>
/// <param name="ProductGroup">The product posting group.</param>
/// <param name="GrniAccount">Goods received not invoiced.</param>
/// <param name="ShippedNotInvoicedAccount">Shipped not invoiced.</param>
/// <param name="CogsAccount">Cost of goods sold.</param>
/// <param name="PriceDifferenceAccount">Price difference.</param>
public sealed record OrderPostingSetupListRow(
    [Hidden] string Id,
    [Label("en", "Product posting group"), Label("et", "Toote konteerimisgrupp"), Searchable, Sortable(SortOrder.Ascending)] string ProductGroup,
    [Label("en", "Goods received not invoiced"), Label("et", "Saabunud arveteta kaubad")] string GrniAccount,
    [Label("en", "Shipped not invoiced"), Label("et", "Lähetatud arveteta kaubad")] string ShippedNotInvoicedAccount,
    [Label("en", "Cost of goods sold"), Label("et", "Müüdud kaupade kulu")] string CogsAccount,
    [Label("en", "Price difference"), Label("et", "Hinnavahe")] string PriceDifferenceAccount);

/// <summary>A line of a return to a vendor.</summary>
/// <param name="LineNo">The line.</param>
/// <param name="ReceiptNo">The receipt returned from.</param>
/// <param name="ReceiptLineNo">The receipt line.</param>
/// <param name="OrderNo">The purchase order.</param>
/// <param name="ItemNo">The item.</param>
/// <param name="LocationCode">The location.</param>
/// <param name="Bin">The bin, or null.</param>
/// <param name="Lot">The lot, or null.</param>
/// <param name="Serials">The serial numbers, comma-separated, or null.</param>
/// <param name="Quantity">The quantity returned.</param>
/// <param name="Value">The value returned.</param>
/// <param name="NotCreditedQuantity">The quantity not credited yet.</param>
/// <param name="NotCreditedValue">The value not credited yet.</param>
public sealed record PurchaseReturnLineView(
    [Label("en", "Line"), Label("et", "Rida")] int LineNo,
    [Label("en", "Receipt"), Label("et", "Vastuvõtt"), Reference(OrderReadNames.PurchaseReceipt)] string ReceiptNo,
    [Label("en", "Receipt line"), Label("et", "Vastuvõtu rida")] int ReceiptLineNo,
    [Label("en", "Purchase order"), Label("et", "Ostutellimus"), Reference(OrderReadNames.PurchaseOrder)] string OrderNo,
    [Label("en", "Item"), Label("et", "Kaup")] string ItemNo,
    [Label("en", "Location"), Label("et", "Ladu")] string LocationCode,
    [Label("en", "Bin"), Label("et", "Riiul")] string? Bin,
    [Label("en", "Lot"), Label("et", "Partii")] string? Lot,
    [Label("en", "Serial numbers"), Label("et", "Seerianumbrid")] string? Serials,
    [Label("en", "Quantity"), Label("et", "Kogus"), Scale(6)] decimal Quantity,
    [Label("en", "Value"), Label("et", "Väärtus"), Money] decimal Value,
    [Label("en", "Not credited"), Label("et", "Kreediteerimata"), Scale(6)] decimal NotCreditedQuantity,
    [Label("en", "Not credited value"), Label("et", "Kreediteerimata väärtus"), Money] decimal NotCreditedValue);

/// <summary>The record of a return to a vendor.</summary>
/// <param name="No">The number.</param>
/// <param name="Vendor">The vendor.</param>
/// <param name="PostingDate">The posting date.</param>
/// <param name="Status">Posted or reversed.</param>
/// <param name="ReversedOn">The reversal date, or null.</param>
/// <param name="Lines">The lines.</param>
[Label("en", "Return to vendor"), Label("et", "Tagastus hankijale")]
public sealed record PurchaseReturnView(
    [Label("en", "No."), Label("et", "Nr")] string No,
    [Label("en", "Vendor"), Label("et", "Hankija"), Reference(PurchaseReadNames.Vendor)] Guid Vendor,
    [Label("en", "Posting date"), Label("et", "Kande kuupäev")] DateOnly PostingDate,
    [Label("en", "Status"), Label("et", "Olek"), Option("posted", "en", "Posted"), Option("posted", "et", "Konteeritud"), Option("reversed", "en", "Reversed"), Option("reversed", "et", "Tühistatud")] string Status,
    [Label("en", "Reversed on"), Label("et", "Tühistatud")] DateOnly? ReversedOn,
    [Label("en", "Lines"), Label("et", "Read")] IReadOnlyList<PurchaseReturnLineView> Lines);

/// <summary>A line of a customer return.</summary>
/// <param name="LineNo">The line.</param>
/// <param name="ShipmentNo">The shipment returned against.</param>
/// <param name="ShipmentLineNo">The shipment line.</param>
/// <param name="OrderNo">The sales order.</param>
/// <param name="ItemNo">The item.</param>
/// <param name="LocationCode">The location.</param>
/// <param name="Bin">The bin, or null.</param>
/// <param name="Lot">The lot, or null.</param>
/// <param name="Serials">The serial numbers, comma-separated, or null.</param>
/// <param name="Quantity">The quantity returned.</param>
/// <param name="Value">The value returned.</param>
/// <param name="CreditedQuantity">The quantity credit memos have credited.</param>
/// <param name="NotCreditedQuantity">The quantity not credited yet.</param>
public sealed record SalesReturnLineView(
    [Label("en", "Line"), Label("et", "Rida")] int LineNo,
    [Label("en", "Shipment"), Label("et", "Lähetus"), Reference(OrderReadNames.SalesShipment)] string ShipmentNo,
    [Label("en", "Shipment line"), Label("et", "Lähetuse rida")] int ShipmentLineNo,
    [Label("en", "Sales order"), Label("et", "Müügitellimus"), Reference(OrderReadNames.SalesOrder)] string OrderNo,
    [Label("en", "Item"), Label("et", "Kaup")] string ItemNo,
    [Label("en", "Location"), Label("et", "Ladu")] string LocationCode,
    [Label("en", "Bin"), Label("et", "Riiul")] string? Bin,
    [Label("en", "Lot"), Label("et", "Partii")] string? Lot,
    [Label("en", "Serial numbers"), Label("et", "Seerianumbrid")] string? Serials,
    [Label("en", "Quantity"), Label("et", "Kogus"), Scale(6)] decimal Quantity,
    [Label("en", "Value"), Label("et", "Väärtus"), Money] decimal Value,
    [Label("en", "Credited"), Label("et", "Kreediteeritud"), Scale(6)] decimal CreditedQuantity,
    [Label("en", "Not credited"), Label("et", "Kreediteerimata"), Scale(6)] decimal NotCreditedQuantity);

/// <summary>The record of a customer return.</summary>
/// <param name="No">The number.</param>
/// <param name="Customer">The customer.</param>
/// <param name="PostingDate">The posting date.</param>
/// <param name="Status">Posted or reversed.</param>
/// <param name="ReversedOn">The reversal date, or null.</param>
/// <param name="Lines">The lines.</param>
[Label("en", "Customer return"), Label("et", "Kliendi tagastus")]
public sealed record SalesReturnView(
    [Label("en", "No."), Label("et", "Nr")] string No,
    [Label("en", "Customer"), Label("et", "Klient"), Reference(SalesReadNames.Customer)] Guid Customer,
    [Label("en", "Posting date"), Label("et", "Kande kuupäev")] DateOnly PostingDate,
    [Label("en", "Status"), Label("et", "Olek"), Option("posted", "en", "Posted"), Option("posted", "et", "Konteeritud"), Option("reversed", "en", "Reversed"), Option("reversed", "et", "Tühistatud")] string Status,
    [Label("en", "Reversed on"), Label("et", "Tühistatud")] DateOnly? ReversedOn,
    [Label("en", "Lines"), Label("et", "Read")] IReadOnlyList<SalesReturnLineView> Lines);

/// <summary>The names of the operations-web reads of the Orders module.</summary>
public static class OrderListNames
{
    /// <summary>The returns to vendors, newest first; rows <see cref="PurchaseReturnListRow"/>.</summary>
    public const string PurchaseReturnList = "purchase.return-list";

    /// <summary>The customer returns, newest first; rows <see cref="SalesReturnListRow"/>.</summary>
    public const string SalesReturnList = "sales.return-list";

    /// <summary>The order posting setups by product group; rows <see cref="OrderPostingSetupListRow"/>.</summary>
    public const string PostingSetupList = "order-posting-setup.list";
}

/// <summary>
/// The party names of one read (operations-web.md decision 7): each customer or vendor is read at most once per read,
/// whether a search scan meets it or a page row shows it.
/// </summary>
internal sealed class PartyNames
{
    private readonly ReadScope _scope;
    private readonly Func<Guid, StreamId> _stream;
    private readonly Func<object?, string?> _name;
    private readonly Dictionary<Guid, string> _names = [];

    private PartyNames(ReadScope scope, Func<Guid, StreamId> stream, Func<object?, string?> name)
    {
        _scope = scope;
        _stream = stream;
        _name = name;
    }

    public static PartyNames Vendors(ReadScope scope) => new(scope, id => PurchaseStreams.Vendor(scope.Company, id), s => (s as VendorState)?.Name);

    public static PartyNames Customers(ReadScope scope) => new(scope, id => SalesStreams.Customer(scope.Company, id), s => (s as CustomerState)?.Name);

    /// <summary>The party's name (read once per read).</summary>
    public async ValueTask<string> NameAsync(Guid id, CancellationToken ct)
    {
        if (!_names.TryGetValue(id, out var name))
        {
            name = _name((await OrderReads.RowAsync(_scope, _stream(id), ct).ConfigureAwait(false))?.State) ?? "";
            _names[id] = name;
        }

        return name;
    }

    /// <summary>The name of a party already read by <see cref="NameAsync"/>.</summary>
    public string Name(Guid id) => _names.GetValueOrDefault(id, "");

    /// <summary>
    /// A page of a document list newest first (the date-first key in either direction): the first set filter is the
    /// partition, the date range a key range, the rest of the filters and the search (number fields and the party's name)
    /// are checked on each row. Every party on the page is read once.
    /// </summary>
    public static async Task<ListIndexPage> PageAsync<TState>(
        ReadScope scope,
        QueryRequest request,
        string index,
        string dateField,
        PartyNames names,
        Func<TState, Guid> party,
        Func<TState, string?[]> texts,
        Func<TState, bool> keep,
        bool checks,
        CancellationToken ct,
        params (string Filter, string? Value)[] filters)
        where TState : class
    {
        var searching = ListKeys.SearchText(request.Search).Length > 0;
        var scan = ListIndexReads.ListScan(
            ListKeys.Company(scope.Company),
            request.Sort ?? new QuerySort(dateField, true),
            dateField,
            request.Ranges.GetValueOrDefault(dateField),
            checks,
            r => r.State is TState s && keep(s),
            filters);
        if (searching)
        {
            scan = scan with
            {
                KeepAsync = async (r, token) => r.State is TState s
                    && ListKeys.SearchMatches(request.Search, [.. texts(s), await names.NameAsync(party(s), token).ConfigureAwait(false)]),
            };
        }

        var page = await scope.PageAsync(request, index, scan, ct).ConfigureAwait(false);
        foreach (var row in page.Rows)
        {
            await names.NameAsync(party((TState)row.State), ct).ConfigureAwait(false);
        }

        return page;
    }
}

/// <summary>The operations-web part of the Orders read surface (operations-web.md).</summary>
internal static class OrderOperationsReads
{
    private const string PurchaseReturnIndex = "orders.purchase-return-list";
    private const string SalesReturnIndex = "orders.sales-return-list";
    private const string SalesReturnLookupIndex = "orders.sales-return-lookup";

    /// <summary>Version 2 (list-usability-2 section 7, #327): word keys folded (marks off), so a search without accents is a prefix read.</summary>
    private const int SalesReturnLookupVersion = 2;
    private const string PostingSetupIndex = "orders.posting-setup-list";

    private static Dictionary<string, string> Map(params (string Key, string Value)[] pairs) =>
        pairs.ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal);

    internal static IModuleBuilder Register(IModuleBuilder builder)
    {
        builder
            .ListIndex<PurchaseReturnState>(PurchaseReturnIndex, OrderStreams.PurchaseReturnCategory, (s, r) => DocumentEntries(s, r.PostingDate, r.No, "vendor", r.VendorId))
            .ListIndex<SalesReturnState>(SalesReturnIndex, OrderStreams.SalesReturnCategory, (s, r) => DocumentEntries(s, r.PostingDate, r.No, "customer", r.CustomerId))
            .ListIndex<SalesReturnState>(SalesReturnLookupIndex, SalesReturnLookupVersion, OrderStreams.SalesReturnCategory, (s, r) => ListKeys.Lookup(ListKeys.Company(s), ListKeys.Number(r.No), SalesReturnOption(r)))
            .ListIndex<OrderPostingSetupState>(PostingSetupIndex, OrderStreams.PostingSetupCategory, (s, p) => [new(ListKeys.Company(s), p.ProductGroup)])
            .RecordRead(RecordReadDefinition.For<PurchaseReturnView>(OrderReadNames.PurchaseReturn, OrderStreams.PurchaseReturnCategory, ReadPurchaseReturnAsync) with
            {
                TitleField = "no",
                NumberField = "no",
                StatusField = "status",
                Journal = true,
                Actions =
                [
                    new RecordAction(OrderRules.Name<ReversePurchaseReturnShipment>(), Map(("returnShipmentNo", "$self"), ("postingDate", "$today")), OrderReads.Labels("Reverse", "Tühista"), WhenField: "status", WhenEquals: "posted"),
                ],
            })
            .RecordRead(RecordReadDefinition.For<SalesReturnView>(OrderReadNames.SalesReturn, OrderStreams.SalesReturnCategory, ReadSalesReturnAsync) with
            {
                TitleField = "no",
                NumberField = "no",
                StatusField = "status",
                Journal = true,
                Actions =
                [
                    new RecordAction(OrderRules.Name<ReverseSalesReturnReceipt>(), Map(("returnReceiptNo", "$self"), ("postingDate", "$today")), OrderReads.Labels("Reverse", "Tühista"), WhenField: "status", WhenEquals: "posted"),
                ],
            })
            .Query(QueryDefinition.For<PurchaseReturnListRow>(OrderListNames.PurchaseReturnList, OrderReadNames.PurchaseReturn, PurchaseReturnListAsync))
            .Query(QueryDefinition.For<SalesReturnListRow>(OrderListNames.SalesReturnList, OrderReadNames.SalesReturn, SalesReturnListAsync))
            .Query(QueryDefinition.For<OrderPostingSetupListRow>(OrderListNames.PostingSetupList, OrderReadNames.PostingSetup, PostingSetupListAsync))
            .Lookup(new LookupDefinition(OrderReadNames.SalesReturn, (scope, text, limit, ct) => scope.LookupAsync(SalesReturnLookupIndex, text, limit, r => SalesReturnOption((SalesReturnState)r.State), r => ListKeys.Number(((SalesReturnState)r.State).No), ct)))
            .ExtendRecord(
                OrderReadNames.PostingSetup,
                actions:
                [
                    new RecordAction(
                        OrderRules.Name<SetOrderPostingSetup>(),
                        Map(("productGroup", "$self"), ("grniAccount", "grniAccount"), ("shippedNotInvoicedAccount", "shippedNotInvoicedAccount"), ("cogsAccount", "cogsAccount"), ("priceDifferenceAccount", "priceDifferenceAccount")),
                        OrderReads.Labels("Edit", "Muuda")),
                ])
            .ExtendRecord(
                OrderReadNames.PurchaseReceipt,
                actions:
                [
                    new RecordAction(
                        OrderRules.Name<PostPurchaseInvoice>(),
                        Map(("vendorId", "vendorId"), ("currency", "currency"), ("postingDate", "$today"), ("lines", "invoiceLines")),
                        OrderReads.Labels("Invoice", "Arvelda"),
                        WhenField: "canInvoice",
                        WhenEquals: "true"),
                ])
            .ExtendRecord(
                OrderReadNames.SalesShipment,
                actions:
                [
                    new RecordAction(
                        OrderRules.Name<PostSalesInvoice>(),
                        Map(("customerId", "customerId"), ("currency", "currency"), ("postingDate", "$today"), ("lines", "invoiceLines")),
                        OrderReads.Labels("Invoice", "Arvelda"),
                        WhenField: "canInvoice",
                        WhenEquals: "true"),
                ]);
        foreach (var view in OrderViews.All)
        {
            builder.View(view);
        }

        return builder;
    }

    private static IReadOnlyList<ListIndexEntry> DocumentEntries(StreamId stream, DateOnly date, string no, string partyFilter, Guid party)
    {
        var company = ListKeys.Company(stream);
        var key = ListKeys.Join(ListKeys.Date(date), ListKeys.Number(no));
        return [new(company, key), new(ListKeys.Filter(company, partyFilter, party.ToString("D")), key)];
    }

    private static LookupOption SalesReturnOption(SalesReturnState r) => new(r.No, r.No, $"{r.PostingDate.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)}{(r.ReversedOn is null ? "" : " reversed")}");

    private static Guid? Party(string? text) => Guid.TryParse(text, out var id) ? id : null;

    private static async Task<QueryPage> PurchaseReturnListAsync(ReadScope scope, QueryRequest request, CancellationToken ct)
    {
        var vendorText = request.Filters.GetValueOrDefault("vendorId");
        var vendor = Party(vendorText);
        var reversed = request.Filters.GetValueOrDefault("reversed");
        if (vendorText is not null && vendor is null)
        {
            return new QueryPage([], null);
        }

        var names = PartyNames.Vendors(scope);
        var page = await PartyNames.PageAsync<PurchaseReturnState>(
            scope,
            request,
            PurchaseReturnIndex,
            "postingDate",
            names,
            r => r.VendorId,
            r => [r.No],
            r => (vendor is null || r.VendorId == vendor) && (reversed is null || ListPaging.FilterText(r.ReversedOn is not null) == reversed),
            reversed is not null,
            ct,
            ("vendor", vendor?.ToString("D"))).ConfigureAwait(false);
        return page.ToQueryPage(row =>
        {
            var r = (PurchaseReturnState)row.State;
            return new PurchaseReturnListRow(r.No, r.No, names.Name(r.VendorId), r.PostingDate, r.Lines.Sum(l => l.NotCreditedValue), r.ReversedOn is not null, r.VendorId);
        });
    }

    private static async Task<QueryPage> SalesReturnListAsync(ReadScope scope, QueryRequest request, CancellationToken ct)
    {
        var customerText = request.Filters.GetValueOrDefault("customerId");
        var customer = Party(customerText);
        var reversed = request.Filters.GetValueOrDefault("reversed");
        if (customerText is not null && customer is null)
        {
            return new QueryPage([], null);
        }

        var names = PartyNames.Customers(scope);
        var page = await PartyNames.PageAsync<SalesReturnState>(
            scope,
            request,
            SalesReturnIndex,
            "postingDate",
            names,
            r => r.CustomerId,
            r => [r.No],
            r => (customer is null || r.CustomerId == customer) && (reversed is null || ListPaging.FilterText(r.ReversedOn is not null) == reversed),
            reversed is not null,
            ct,
            ("customer", customer?.ToString("D"))).ConfigureAwait(false);
        return page.ToQueryPage(row =>
        {
            var r = (SalesReturnState)row.State;
            return new SalesReturnListRow(r.No, r.No, names.Name(r.CustomerId), r.PostingDate, r.Lines.Sum(l => l.Line.Quantity - l.Credited), r.ReversedOn is not null, r.CustomerId);
        });
    }

    private static async Task<QueryPage> PostingSetupListAsync(ReadScope scope, QueryRequest request, CancellationToken ct)
    {
        var scan = new ListIndexScan(ListKeys.Company(scope.Company), request.Sort?.Descending ?? false)
        {
            Keep = ListKeys.SearchText(request.Search).Length > 0 ? r => r.State is OrderPostingSetupState s && ListKeys.SearchMatches(request.Search, s.ProductGroup) : null,
        };
        return (await scope.PageAsync(request, PostingSetupIndex, scan, ct).ConfigureAwait(false)).ToQueryPage(r =>
        {
            var s = (OrderPostingSetupState)r.State;
            return new OrderPostingSetupListRow(s.ProductGroup, s.ProductGroup, s.GrniAccount, s.ShippedNotInvoicedAccount, s.CogsAccount, s.PriceDifferenceAccount);
        });
    }

    private static string? Serials(IReadOnlyList<string>? serials) => serials is { Count: > 0 } s ? string.Join(", ", s) : null;

    private static async Task<RecordSnapshot?> ReadPurchaseReturnAsync(ReadScope scope, string id, CancellationToken ct)
    {
        if (OrderReads.Id(id) is not { } no || await OrderReads.RowAsync(scope, OrderStreams.PurchaseReturn(scope.Company, no), ct).ConfigureAwait(false) is not { State: PurchaseReturnState r } row)
        {
            return null;
        }

        return new RecordSnapshot(row.Stream, row.Version, new PurchaseReturnView(
            r.No,
            r.VendorId,
            r.PostingDate,
            r.ReversedOn is null ? "posted" : "reversed",
            r.ReversedOn,
            [.. r.Lines.Select(l => new PurchaseReturnLineView(
                l.Line.LineNo,
                l.Line.ReceiptNo,
                l.Line.ReceiptLineNo,
                l.Line.OrderNo,
                l.Line.ItemNo,
                l.Line.LocationCode,
                l.Line.Bin,
                l.Line.Lot,
                Serials(l.Line.Serials),
                l.Line.Quantity,
                l.Line.Value,
                l.NotCreditedQuantity,
                l.NotCreditedValue))]));
    }

    private static async Task<RecordSnapshot?> ReadSalesReturnAsync(ReadScope scope, string id, CancellationToken ct)
    {
        if (OrderReads.Id(id) is not { } no || await OrderReads.RowAsync(scope, OrderStreams.SalesReturn(scope.Company, no), ct).ConfigureAwait(false) is not { State: SalesReturnState r } row)
        {
            return null;
        }

        return new RecordSnapshot(row.Stream, row.Version, new SalesReturnView(
            r.No,
            r.CustomerId,
            r.PostingDate,
            r.ReversedOn is null ? "posted" : "reversed",
            r.ReversedOn,
            [.. r.Lines.Select(l => new SalesReturnLineView(
                l.Line.LineNo,
                l.Line.ShipmentNo,
                l.Line.ShipmentLineNo,
                l.Line.OrderNo,
                l.Line.ItemNo,
                l.Line.LocationCode,
                l.Line.Bin,
                l.Line.Lot,
                Serials(l.Line.Serials),
                l.Line.Quantity,
                l.Line.Value,
                l.Credited,
                l.Line.Quantity - l.Credited))]));
    }

    /// <summary>
    /// The not-invoiced lines of a receipt as the matched purchase invoice's lines (operations-web.md decision 13): the
    /// order line's description, the not-invoiced quantity at the order's price, the receipt and its line, no account.
    /// Empty once reversed or invoiced.
    /// </summary>
    internal static async Task<IReadOnlyList<PurchaseLine>> ReceiptInvoiceLinesAsync(ReadScope scope, PurchaseReceiptState r, CancellationToken ct)
    {
        var open = r.ReversedOn is null ? r.Lines.Where(l => l.NotInvoicedQuantity > 0m).ToArray() : [];
        if (open.Length == 0)
        {
            return [];
        }

        var order = (await OrderReads.RowAsync(scope, OrderStreams.PurchaseOrder(scope.Company, r.OrderNo), ct).ConfigureAwait(false))?.State as PurchaseOrderState;
        return [.. open.Select(l => new PurchaseLine(
            order?.Lines.FirstOrDefault(o => o.Line.LineNo == l.Line.OrderLineNo)?.Line.Description ?? l.Line.ItemNo,
            l.NotInvoicedQuantity,
            l.Line.UnitPrice,
            null,
            ReceiptNo: r.No,
            ReceiptLineNo: l.Line.LineNo))];
    }

    /// <summary>The not-invoiced lines of a shipment as the sales invoice's lines (operations-web.md decision 13).</summary>
    internal static async Task<IReadOnlyList<SalesLine>> ShipmentInvoiceLinesAsync(ReadScope scope, SalesShipmentState s, CancellationToken ct)
    {
        var open = s.ReversedOn is null ? s.Lines.Where(l => l.NotInvoicedQuantity > 0m).ToArray() : [];
        if (open.Length == 0)
        {
            return [];
        }

        var order = (await OrderReads.RowAsync(scope, OrderStreams.SalesOrder(scope.Company, s.OrderNo), ct).ConfigureAwait(false))?.State as SalesOrderState;
        return [.. open.Select(l => new SalesLine(
            order?.Lines.FirstOrDefault(o => o.Line.LineNo == l.Line.OrderLineNo)?.Line.Description ?? l.Line.ItemNo,
            l.NotInvoicedQuantity,
            l.Line.UnitPrice,
            l.Line.ProductGroup,
            ShipmentNo: s.No,
            ShipmentLineNo: l.Line.LineNo))];
    }
}

/// <summary>The views of the order lists (operations-web.md "Navigation" and "Thin form views").</summary>
internal static class OrderViews
{
    private static JsonObject Section(string id, string en, string et, int order) => new()
    {
        ["id"] = id,
        ["title"] = new JsonObject { ["en"] = en, ["et"] = et },
        ["order"] = order,
    };

    private static string Grid(JsonObject section, string query, int navOrder, string en, string et, string? scope = null, string? create = null, string[]? filters = null)
    {
        var view = new JsonObject
        {
            ["id"] = query,
            ["version"] = 1,
            ["kind"] = "grid",
            ["title"] = new JsonObject { ["en"] = en, ["et"] = et },
            ["query"] = query,
            ["section"] = section,
            ["navOrder"] = navOrder,
        };
        if (scope is not null)
        {
            view["scope"] = scope;
        }

        if (filters is { Length: > 0 })
        {
            view["filters"] = new JsonArray([.. filters.Select(f => (JsonNode)new JsonObject { ["field"] = f })]);
        }

        if (create == "false")
        {
            view["create"] = false;
        }
        else if (create is not null)
        {
            view["create"] = new JsonObject { ["view"] = create };
        }

        return view.ToJsonString();
    }

    private static string Form(string command, string en, string et, string? today = null, bool preview = false)
    {
        var view = new JsonObject
        {
            ["id"] = command,
            ["version"] = 1,
            ["kind"] = "form",
            ["title"] = new JsonObject { ["en"] = en, ["et"] = et },
            ["command"] = command,
        };
        if (today is not null)
        {
            view["defaults"] = new JsonObject { [today] = "$today" };
        }

        if (preview)
        {
            view["preview"] = "journal-lines";
        }

        return view.ToJsonString();
    }

    /// <summary>Every view the Orders module ships.</summary>
    internal static readonly string[] All =
    [
        Grid(Section("sales", "Sales", "Müük", 10), OrderReadNames.SalesOrderList, 25, "Sales orders", "Müügitellimused", create: "sales.create-order", filters: ["status", "customerId", "itemNo", "orderDate"]),
        Grid(Section("sales", "Sales", "Müük", 10), OrderReadNames.ShipmentList, 27, "Shipments", "Lähetused", create: "false", filters: ["orderNo", "reversed", "customerId", "postingDate"]),
        Grid(Section("sales", "Sales", "Müük", 10), OrderListNames.SalesReturnList, 45, "Customer returns", "Kliendi tagastused", create: "sales.post-return-receipt", filters: ["reversed", "customerId", "postingDate"]),
        Grid(Section("purchases", "Purchases", "Ost", 20), OrderReadNames.PurchaseOrderList, 15, "Purchase orders", "Ostutellimused", create: "purchase.create-order", filters: ["status", "vendorId", "itemNo", "orderDate"]),
        Grid(Section("purchases", "Purchases", "Ost", 20), OrderReadNames.ReceiptList, 17, "Receipts", "Kauba vastuvõtud", create: "false", filters: ["orderNo", "reversed", "vendorId", "postingDate"]),
        Grid(Section("purchases", "Purchases", "Ost", 20), OrderListNames.PurchaseReturnList, 35, "Returns to vendors", "Tagastused hankijatele", create: "purchase.post-return-shipment", filters: ["reversed", "vendorId", "postingDate"]),
        Grid(Section("inventory", "Inventory", "Ladu", 25), OrderListNames.PostingSetupList, 90, "Order posting setup", "Tellimuste konteerimise seadistus", "inventory.setup", "order.set-posting-setup"),
        Form("sales.create-order", "New sales order", "Uus müügitellimus", "orderDate"),
        Form("sales.post-return-receipt", "New customer return", "Uus kliendi tagastus", "postingDate", preview: true),
        Form("purchase.create-order", "New purchase order", "Uus ostutellimus", "orderDate"),
        Form("purchase.post-return-shipment", "New return to vendor", "Uus tagastus hankijale", "postingDate", preview: true),
        Form("order.set-posting-setup", "Set order posting setup", "Määra tellimuste konteerimine"),
    ];
}
