using NewDay.Kernel;
using NewDay.Modules.Finance;

namespace NewDay.Modules.Sales;

/// <summary>
/// The read surface of sales invoice drafts (docs/specs/sales-invoice-drafts.md "Reads"): the record
/// <c>sales-invoice-draft</c> with its two actions, and the list <c>sales.invoice-draft-list</c> of open drafts. Reads only.
/// </summary>
internal static class InvoiceDraftReads
{
    /// <summary>
    /// Open drafts by saving date (read descending: newest first), ties by stream key (the draft id); per company and per
    /// customer; and by the customer name's prefix (partition <c>{company}|sort:customerName</c>). A closed draft has no
    /// entries, so it leaves the list.
    /// </summary>
    internal const string Index = "sales.invoice-draft-list";

    private const int IndexVersion = 1;

    /// <summary>The order of the list without <c>sort</c>: the newest save first.</summary>
    private static readonly QuerySort NewestFirst = new("savedOn", Descending: true);

    /// <summary>The custom field entity a draft's values belong to: the sales invoice's (decision 9).</summary>
    private const string CustomFieldEntity = SalesReadNames.Invoice;

    internal static IModuleBuilder Register(IModuleBuilder builder) => builder
        .ListIndex<SalesInvoiceDraftState>(Index, IndexVersion, SalesStreams.InvoiceDraftCategory, (stream, d, collation) => d.Status == SalesInvoiceDraftStatus.Draft ? Entries(stream, d, collation) : [])
        .RecordRead(RecordReadDefinition.For<SalesInvoiceDraftView>(SalesReadNames.InvoiceDraft, SalesStreams.InvoiceDraftCategory, ReadAsync) with
        {
            GuidIds = true, // The read parses the id as a GUID and keys it in "D" format (#745).
            TitleField = "customer",
            StatusField = "status",
            History = true,
            Actions =
            [
                // The invoice form with everything the draft holds (DR72, DR75, DR81, DR83); posting closes the draft.
                new RecordAction(
                    "sales.post-invoice",
                    new Dictionary<string, string>
                    {
                        ["draftId"] = "$self",
                        ["draftVersion"] = "$version",
                        ["customerId"] = "customer",
                        ["postingDate"] = "postingDate",
                        ["documentDate"] = "documentDate",
                        ["supplyDate"] = "supplyDate",
                        ["dueDate"] = "dueDate",
                        ["currency"] = "currency",
                        ["reference"] = "reference",
                        ["quoteId"] = "quoteId",
                        ["issuedNo"] = "issuedNo",
                        ["custom"] = "custom",
                        ["lines"] = "lines",
                    },
                    Labels("Open in the invoice form", "Ava arve vormis"),
                    WhenField: "status",
                    WhenEquals: InvoiceHandlers.DraftStatus.Draft),
                new RecordAction(
                    "sales.discard-invoice-draft",
                    new Dictionary<string, string> { ["draftId"] = "$self", ["draftVersion"] = "$version" },
                    Labels("Discard draft", "Loobu mustandist"),
                    WhenField: "status",
                    WhenEquals: InvoiceHandlers.DraftStatus.Draft),
            ],
        })
        .Query(QueryDefinition.For<SalesInvoiceDraftListRow>(SalesReadNames.InvoiceDraftList, SalesReadNames.InvoiceDraft, ListAsync));

    /// <summary>The list entries of an open draft: the date-first key in the company's and its customer's partition, and the name's sort key.</summary>
    private static IReadOnlyList<ListIndexEntry> Entries(StreamId stream, SalesInvoiceDraftState d, TextCollation collation)
    {
        var company = ListKeys.Company(stream);
        var saved = ListKeys.Date(d.Content.SavedOn);
        return
        [
            new(company, saved),
            new(ListKeys.Filter(company, "customer", d.Content.CustomerId.ToString("D")), saved),

            // Only the name's prefix may be in an index (spec personal-data decision 13); ties fall back on the draft id.
            new(ListKeys.Sort(company, "customerName"), ListKeys.PersonalText(d.Content.CustomerName, collation)),
        ];
    }

    private static async Task<RecordSnapshot?> ReadAsync(ReadScope scope, string id, CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(id, out var draftId))
        {
            return null;
        }

        var stream = SalesStreams.InvoiceDraft(scope.Company, draftId);
        if ((await scope.State.GetStateAsync(scope.Tenant, stream, cancellationToken).ConfigureAwait(false)) is not { State: SalesInvoiceDraftState state } row)
        {
            return null;
        }

        // The values of fields removed since the save are left out, so the content can be sent back (decision 9, DR19a).
        var d = state.Content;
        var custom = d.Custom;
        if (custom is not null
            && (await scope.State.GetStateAsync(scope.Tenant, CustomFields.Record(scope.Company, CustomFieldEntity), cancellationToken).ConfigureAwait(false))?.State is CustomFieldSet fields)
        {
            foreach (var removed in custom.Keys.Where(name => fields.Find(name) is not { Removed: false }).ToArray())
            {
                custom = custom.Without(removed);
            }

            custom = CustomFields.OrNull(custom);
        }

        var decimals = await DecimalsAsync(scope, d.NetCurrency, cancellationToken).ConfigureAwait(false);
        return new RecordSnapshot(stream, row.Version, new SalesInvoiceDraftView(
            d.DraftId.ToString("D"),
            InvoiceHandlers.DraftStatus.Of(state.Status),
            new RecordRef(d.CustomerId.ToString("D"), d.CustomerName),
            d.SavedOn,
            d.PostingDate,
            d.DocumentDate,
            d.SupplyDate,
            d.DueDate,
            d.Currency,
            d.NetCurrency,
            d.Reference,
            d.QuoteId?.ToString("D"),
            d.IssuedNo,
            custom,
            [.. d.Lines.Select(l => new SalesInvoiceDraftLineView(
                l.Description,
                l.Quantity,
                l.UnitPrice,
                l.ProductGroup,
                l.TaxCategory,
                l.Dimensions,
                l.ShipmentNo,
                l.ShipmentLineNo,
                l.SupplyDate,
                l.Quantity is { } quantity && l.UnitPrice is { } price ? InvoiceHandlers.DraftAmount(quantity, price, decimals) : null))],
            d.Net,
            state.InvoiceNo is { } invoiceNo ? new RecordRef(invoiceNo, invoiceNo) : null));
    }

    /// <summary>
    /// Open drafts newest first (or by name, either way): in saving date order the customer's partition when filtered, in
    /// name order the name's sort partition; the search (name and reference) and a filter the partition does not cover are
    /// checked on each row.
    /// </summary>
    private static async Task<QueryPage> ListAsync(ReadScope scope, QueryRequest request, CancellationToken cancellationToken)
    {
        var customer = request.Filters.GetValueOrDefault("customerId");
        Func<StateRow, bool> keep = r => Row((SalesInvoiceDraftState)r.State) is var d
            && (customer is null || ListKeys.Id(d.CustomerId) == ListKeys.Id(customer))
            && ListKeys.SearchMatches(request.Search, d.CustomerName, d.Reference);
        var scan = ListIndexReads.DocumentScan(ListKeys.Company(scope.Company), request.Sort ?? NewestFirst, "savedOn", null, request.Search, keep, ("customer", customer));
        return (await scope.PageAsync(request, Index, scan, cancellationToken).ConfigureAwait(false))
            .ToQueryPage(r => Row((SalesInvoiceDraftState)r.State));
    }

    private static SalesInvoiceDraftListRow Row(SalesInvoiceDraftState s) => new(
        s.Content.DraftId.ToString("D"),
        s.Content.CustomerId.ToString("D"),
        s.Content.CustomerName,
        s.Content.SavedOn,
        s.Content.PostingDate,
        s.Content.Reference,
        s.Content.NetCurrency,
        s.Content.Net);

    /// <summary>The decimals of the draft's net currency, as the save rounded the net in it.</summary>
    private static async Task<int> DecimalsAsync(ReadScope scope, string code, CancellationToken cancellationToken)
    {
        // The base currency's precision is on the company; another currency's on its own stream.
        var company = await scope.State.GetStateAsync(scope.Tenant, FinanceStreams.Company(scope.Company), cancellationToken).ConfigureAwait(false);
        if (company?.State is CompanyState c && string.Equals(c.BaseCurrency, code, StringComparison.Ordinal))
        {
            return c.BaseCurrencyDecimals;
        }

        var currency = await scope.State.GetStateAsync(scope.Tenant, FinanceStreams.Currency(scope.Company, code), cancellationToken).ConfigureAwait(false);
        return currency?.State is CurrencyState s ? s.Decimals : 2;
    }

    private static Dictionary<string, string> Labels(string en, string et) => new(StringComparer.Ordinal) { ["en"] = en, ["et"] = et };
}
