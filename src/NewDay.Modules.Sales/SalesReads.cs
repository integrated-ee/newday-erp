using System.Globalization;
using NewDay.Kernel;
using NewDay.Modules.Finance;

namespace NewDay.Modules.Sales;

/// <summary>
/// The sales module's read surface (ADR 0008): customer, invoice and credit memo records, their lists,
/// lookups, the customer balances read model and the designed views; the invoice drafts' in <see cref="InvoiceDraftReads"/>.
/// Reads only.
/// </summary>
internal static class SalesReads
{
    /// <summary>Customers by name in the company's collation (then id); partition <c>{company}</c>.</summary>
    internal const string CustomerIndex = "sales.customer-list";

    /// <summary>Version 2 (list-usability-2 section 7, #327): the name's prefix in the company's collation.</summary>
    private const int CustomerIndexVersion = 2;

    /// <summary>The customer lookup: display order by name, word starts of name and registration number.</summary>
    internal const string CustomerLookupIndex = "sales.customer-lookup";

    /// <summary>
    /// Version 3 (list-usability-2 section 7, #327): display order in the company's collation, word keys folded (marks off).
    /// Version 2 (spec slice-4/parties decision 8): the option's detail and search keys have the customer's number.
    /// </summary>
    private const int CustomerLookupVersion = 3;

    /// <summary>The version of the customer's search card (<see cref="CustomerCard"/>): raise it when the card changes, so the index <c>search.customer</c> is built again.</summary>
    private const int CustomerSearchVersion = 1;

    /// <summary>
    /// Invoices by posting date, then number in number order (read descending: newest first); per company, per customer
    /// and per status; and one partition per other sortable column (docs/specs/slice-4/list-usability.md open question 1).
    /// </summary>
    internal const string InvoiceIndex = "sales.invoice-list";

    /// <summary>Version 3 (list-usability-2 section 7, #327): the customer name sort in the company's collation. Version 2 (list-usability): status and sort partitions.</summary>
    private const int InvoiceIndexVersion = 3;

    /// <summary>
    /// The invoice lookup: the invoices that can still be credited (its one user is the credit memo's invoice), in number
    /// order, word starts of number and detail (docs/specs/ui-polish.md U11, U12).
    /// </summary>
    internal const string InvoiceLookupIndex = "sales.invoice-lookup";

    /// <summary>
    /// Version 4 (list-usability-2 section 7, #327): word keys folded (marks off). Version 3 (issued-numbers-and-annex-warnings
    /// IN13): the detail starts with the issued number, so the picker finds an invoice by it. Version 2 (ui-polish U11):
    /// credited invoices left out, detail with date and total.
    /// </summary>
    private const int InvoiceLookupVersion = 4;

    /// <summary>Credit memos as invoices; per company, per customer and per credited invoice, and per sortable column.</summary>
    internal const string CreditMemoIndex = "sales.credit-memo-list";

    /// <summary>Version 3 (list-usability-2 section 7, #327): the customer name sort in the company's collation. Version 2 (list-usability): sort partitions.</summary>
    private const int CreditMemoIndexVersion = 3;

    /// <summary>
    /// The credit memo lookup: the credit memos that can still be reversed (its one user is <c>sales.reverse-credit-memo</c>:
    /// standalone and not reversed, docs/specs/standalone-credit-memos.md SCM62), in number order, word starts of number
    /// and detail.
    /// </summary>
    internal const string CreditMemoLookupIndex = "sales.credit-memo-lookup";

    /// <summary>Version 2 (list-usability-2 section 7, #327): word keys folded (marks off).</summary>
    private const int CreditMemoLookupVersion = 2;

    /// <summary>The order of the document lists without <c>sort</c>: newest first (paged-read-models L21).</summary>
    private static readonly QuerySort NewestFirst = new("postingDate", Descending: true);

    /// <summary>The order of the customer list without <c>sort</c>: by name.</summary>
    private static readonly QuerySort ByName = new("name", Descending: false);

    /// <summary>
    /// The customer in the global search (docs/specs/global-search.md, section 1): found by its number and, as personal
    /// terms, by name, registration number, VAT number and e-mail.
    /// </summary>
    private static SearchCard CustomerCard(CustomerState c) => new(
        c.Name,
        string.Join(" · ", new[] { c.Number, c.RegistrationNumber }.Where(t => !string.IsNullOrWhiteSpace(t))) is { Length: > 0 } detail ? detail : null,
        [
            new(c.Number ?? "", SearchTermKind.Code),
            new(c.Name, SearchTermKind.Name, Personal: true),
            new(c.RegistrationNumber ?? "", SearchTermKind.Code, Personal: true),
            new(c.VatNumber ?? "", SearchTermKind.Code, Personal: true),
            new(c.Email ?? "", SearchTermKind.Code, Personal: true),
        ]);

    internal static IModuleBuilder Register(IModuleBuilder builder)
    {
        builder
            .ListIndex<CustomerState>(CustomerIndex, CustomerIndexVersion, SalesStreams.CustomerCategory, (stream, c, collation) => [new(ListKeys.Company(stream), ListKeys.PersonalText(c.Name, collation))])
            .ListIndex<CustomerState>(CustomerLookupIndex, CustomerLookupVersion, SalesStreams.CustomerCategory, (stream, c, collation) => ListKeys.PersonalLookup(ListKeys.Company(stream), ListKeys.PersonalText(c.Name, collation), CustomerOption(c)))
            .ListIndex<SalesInvoiceState>(InvoiceIndex, InvoiceIndexVersion, SalesStreams.InvoiceCategory, (stream, s, collation) => ListKeys.DocumentEntries(
                ListKeys.Company(stream),
                s.Invoice.PostingDate,
                s.Invoice.No,
                [("customer", s.Invoice.CustomerId.ToString("D")), ("status", InvoiceStatusOf(s))],
                [("number", null), ("customerName", ListKeys.PersonalText(s.Invoice.CustomerName, collation)), ("dueDate", ListKeys.Date(s.Invoice.DueDate))]))
            .ListIndex<SalesInvoiceState>(
                InvoiceLookupIndex,
                InvoiceLookupVersion,
                SalesStreams.InvoiceCategory,
                (stream, s) => s.CreditMemoNo is null ? ListKeys.PersonalLookup(ListKeys.Company(stream), ListKeys.Number(s.Invoice.No), InvoiceOption(s)) : [])
            .ListIndex<SalesCreditMemoState>(
                CreditMemoIndex,
                CreditMemoIndexVersion,
                SalesStreams.CreditMemoCategory,
                (stream, s, collation) => ListKeys.DocumentEntries(
                    ListKeys.Company(stream),
                    s.CreditMemo.PostingDate,
                    s.CreditMemo.No,
                    [("customer", s.CreditMemo.CustomerId.ToString("D")), ("invoice", s.CreditMemo.InvoiceNo)],
                    [("number", null), ("customerName", ListKeys.PersonalText(s.CreditMemo.CustomerName, collation))]))
            .ListIndex<SalesCreditMemoState>(
                CreditMemoLookupIndex,
                CreditMemoLookupVersion,
                SalesStreams.CreditMemoCategory,
                (stream, s) => Reversible(s) ? ListKeys.PersonalLookup(ListKeys.Company(stream), ListKeys.Number(s.CreditMemo.No), CreditMemoOption(s)) : [])
            .Search(SearchDefinition.For<CustomerState>(SalesReadNames.Customer, SalesStreams.CustomerCategory, CustomerSearchVersion, (_, c) => CustomerCard(c)) with
            {
                PersonalTerms = true,
                Exact = (scope, text, cancellationToken) => PartyNumberIndex.FindAsync(SalesStreams.CustomerNumberIndexCategory, scope, text, SalesStreams.Customer, cancellationToken),
            })
            .RecordRead(RecordReadDefinition.For<CustomerView>(SalesReadNames.Customer, SalesStreams.CustomerCategory, ReadCustomerAsync) with
            {
                GuidIds = true, // The read parses the id as a GUID and keys it in "D" format (#745).
                TitleField = "name",
                History = true,
                Attachments = true,
                Related =
                [
                    new RelatedList("invoices", SalesReadNames.InvoiceList, "customerId", Labels("Sales invoices", "Müügiarved"), ["number", "postingDate", "dueDate", "total", "status"]),
                    new RelatedList("credit-memos", SalesReadNames.CreditMemoList, "customerId", Labels("Credit memos", "Kreeditarved"), ["number", "invoiceNo", "postingDate", "total"]),
                ],
                Actions =
                [
                    new RecordAction("sales.post-invoice", new Dictionary<string, string> { ["customerId"] = "$self", ["postingDate"] = "$today" }, Labels("New sales invoice", "Uus müügiarve")),
                    new RecordAction(
                        "sales.post-standalone-credit-memo",
                        new Dictionary<string, string> { ["customerId"] = "$self", ["postingDate"] = "$today" },
                        Labels("New credit memo with lines", "Uus kreeditarve ridadega")),
                    new RecordAction(
                        "customer.update",
                        new Dictionary<string, string>
                        {
                            ["customerId"] = "$self",
                            ["name"] = "name",
                            ["postingGroup"] = "postingGroup",
                            ["paymentTermsDays"] = "paymentTermsDays",
                            ["registrationNumber"] = "registrationNumber",
                            ["vatNumber"] = "vatNumber",
                            ["address"] = "address",
                            ["street2"] = "street2",
                            ["postalCode"] = "postalCode",
                            ["city"] = "city",
                            ["region"] = "region",
                            ["countryCode"] = "countryCode",
                            ["email"] = "email",
                            ["phone"] = "phone",
                            ["contactName"] = "contactName",
                            ["languageCode"] = "languageCode",
                            ["blocked"] = "blocked",
                            ["vatTreatment"] = "vatTreatment",
                            ["expectedVersion"] = "$version",
                        },
                        Labels("Edit", "Muuda")),
                    new RecordAction(
                        "customer.accept-vat-treatment",
                        new Dictionary<string, string> { ["customerId"] = "$self", ["expectedVersion"] = "$version" },
                        Labels("Accept VAT treatment", "Kinnita käibemaksukohtlemine"),
                        WhenField: "vatTreatmentProposal",
                        WhenEquals: VatTreatmentProposalStatus.Pending),
                    new RecordAction(
                        "customer.reject-vat-treatment",
                        new Dictionary<string, string> { ["customerId"] = "$self", ["expectedVersion"] = "$version" },
                        Labels("Reject VAT treatment", "Lükka käibemaksukohtlemine tagasi"),
                        WhenField: "vatTreatmentProposal",
                        WhenEquals: VatTreatmentProposalStatus.Pending),
                ],

                // History's "Restore this version" (slice-1-hardening H17): the customer's own command, since the
                // generic record.restore-version is refused for customers.
                Restore = new RecordAction(
                    "customer.restore-version",
                    new Dictionary<string, string> { ["customerId"] = "$self", ["version"] = "$historyVersion", ["expectedVersion"] = "$version" },
                    Labels("Restore this version", "Taasta see versioon")),
            })
            .RecordRead(RecordReadDefinition.For<SalesInvoiceView>(SalesReadNames.Invoice, SalesStreams.InvoiceCategory, ReadInvoiceAsync) with
            {
                TitleField = "number",
                NumberField = "number",
                StatusField = "status",
                History = true,
                Journal = true,
                DocumentType = SalesReadNames.Invoice,
                Attachments = true,
                Related = [new RelatedList("credit-memos", SalesReadNames.CreditMemoList, "invoiceNo", Labels("Credit memos", "Kreeditarved"), ["number", "postingDate", "total"])],
                Actions =
                [
                    new RecordAction(
                        "sales.post-credit-memo",
                        new Dictionary<string, string> { ["invoiceNo"] = "$self", ["postingDate"] = "$today" },
                        Labels("Credit", "Krediteeri"),
                        WhenField: "status",
                        WhenEquals: InvoiceStatus.Posted),
                ],
            })
            .RecordRead(RecordReadDefinition.For<SalesCreditMemoView>(SalesReadNames.CreditMemo, SalesStreams.CreditMemoCategory, ReadCreditMemoAsync) with
            {
                TitleField = "number",
                NumberField = "number",
                StatusField = "status",
                History = true,
                Journal = true,
                DocumentType = SalesReadNames.CreditMemo,
                Attachments = true,

                // Only a standalone credit memo that holds is reversed (docs/specs/standalone-credit-memos.md SCM72).
                Actions =
                [
                    new RecordAction(
                        "sales.reverse-credit-memo",
                        new Dictionary<string, string> { ["creditMemoNo"] = "$self", ["postingDate"] = "$today" },
                        Labels("Reverse", "Tühista"),
                        WhenField: "status",
                        WhenEquals: CreditMemoStatus.Posted,
                        UnlessField: "invoice"),
                ],
            })
            .Query(QueryDefinition.For<CustomerListRow>(SalesReadNames.CustomerList, SalesReadNames.Customer, CustomerListAsync))
            .Query(QueryDefinition.For<SalesInvoiceListRow>(SalesReadNames.InvoiceList, SalesReadNames.Invoice, InvoiceListAsync))
            .Query(QueryDefinition.For<SalesCreditMemoListRow>(SalesReadNames.CreditMemoList, SalesReadNames.CreditMemo, CreditMemoListAsync))
            .Lookup(new LookupDefinition(SalesReadNames.Customer, CustomerLookupAsync))
            .Lookup(new LookupDefinition(SalesReadNames.Invoice, InvoiceLookupAsync))
            .Lookup(new LookupDefinition(SalesReadNames.CreditMemo, CreditMemoLookupAsync));
        InvoiceDraftReads.Register(builder);
        foreach (var view in SalesViews.All)
        {
            builder.View(view);
        }

        return builder;
    }

    /// <summary>Invoice statuses as the record and list show them.</summary>
    internal static class InvoiceStatus
    {
        internal const string Posted = "posted";
        internal const string Credited = "credited";
    }

    /// <summary>Credit memo statuses as the record shows them (docs/specs/standalone-credit-memos.md SCM72).</summary>
    internal static class CreditMemoStatus
    {
        internal const string Posted = "posted";
        internal const string Reversed = "reversed";
    }

    private static async Task<RecordSnapshot?> ReadCustomerAsync(ReadScope scope, string id, CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(id, out var customerId))
        {
            return null;
        }

        var stream = SalesStreams.Customer(scope.Company, customerId);
        if ((await scope.State.GetStateAsync(scope.Tenant, stream, cancellationToken).ConfigureAwait(false)) is not { State: CustomerState customer } row)
        {
            return null;
        }

        var balance = await scope.BalanceAsync(SalesStreams.Party(customerId), cancellationToken).ConfigureAwait(false);
        return new RecordSnapshot(stream, row.Version, new CustomerView(
            customer.CustomerId.ToString("D"),
            customer.Name,
            customer.RegistrationNumber,
            customer.VatNumber,
            customer.Address,
            customer.PostingGroup,
            customer.PaymentTermsDays,
            balance,
            customer.VatTreatment is { } treatment ? TaxCategoryDefaults.Code(treatment) : null,
            customer.PendingVatTreatment is null ? VatTreatmentProposalStatus.None : VatTreatmentProposalStatus.Pending,
            customer.PendingVatTreatment is { } pending ? TaxCategoryDefaults.Code(pending) : null,
            customer.Number,
            customer.Email,
            customer.Phone,
            customer.ContactName,
            customer.PostalCode,
            customer.City,
            customer.CountryCode,
            customer.LanguageCode,
            customer.Blocked,
            customer.Street2,
            customer.Region));
    }

    private static async Task<RecordSnapshot?> ReadInvoiceAsync(ReadScope scope, string id, CancellationToken cancellationToken)
    {
        var stream = SalesStreams.Invoice(scope.Company, DocumentNo(id));
        if ((await scope.State.GetStateAsync(scope.Tenant, stream, cancellationToken).ConfigureAwait(false)) is not { State: SalesInvoiceState state } row)
        {
            return null;
        }

        var i = state.Invoice;
        return new RecordSnapshot(stream, row.Version, new SalesInvoiceView(
            i.No,
            state.CreditMemoNo is null ? InvoiceStatus.Posted : InvoiceStatus.Credited,
            state.CreditMemoNo,
            new RecordRef(i.CustomerId.ToString("D"), i.Customer?.Name ?? i.CustomerName),
            i.PostingDate,
            i.DocumentDate,
            i.VatDate,
            i.DueDate,
            i.Currency,
            i.ExchangeRate,
            i.Reference,
            Lines(i.Lines),
            i.Net,
            i.Tax,
            i.Total,
            i.TotalAccounting,
            i.Customer?.RegistrationNumber,
            i.Customer?.VatNumber,
            i.Customer?.Address,
            i.Customer?.Version,
            i.Customer?.PostalCode,
            i.Customer?.City,
            i.Customer?.CountryCode,
            i.IssuedNo,
            i.DueDateRule,
            i.Customer?.Street2,
            i.Customer?.Region));
    }

    private static async Task<RecordSnapshot?> ReadCreditMemoAsync(ReadScope scope, string id, CancellationToken cancellationToken)
    {
        var stream = SalesStreams.CreditMemo(scope.Company, DocumentNo(id));
        if ((await scope.State.GetStateAsync(scope.Tenant, stream, cancellationToken).ConfigureAwait(false)) is not { State: SalesCreditMemoState state } row)
        {
            return null;
        }

        var m = state.CreditMemo;

        // The credited invoice's issued number, read from the invoice (spec issued-numbers-and-annex-warnings IN12).
        // A standalone credit memo (docs/specs/standalone-credit-memos.md) has no invoice in New Day.
        var invoice = m.InvoiceNo is { } creditedNo
            ? await scope.State.GetStateAsync(scope.Tenant, SalesStreams.Invoice(scope.Company, creditedNo), cancellationToken).ConfigureAwait(false)
            : null;
        var invoiceIssuedNo = (invoice?.State as SalesInvoiceState)?.Invoice.IssuedNo;
        return new RecordSnapshot(stream, row.Version, new SalesCreditMemoView(
            m.No,
            m.InvoiceNo is { } invoiceNo ? new RecordRef(invoiceNo, invoiceNo) : null,
            new RecordRef(m.CustomerId.ToString("D"), m.Customer?.Name ?? m.CustomerName),
            m.PostingDate,
            m.DocumentDate,
            m.VatDate,
            m.Currency,
            Lines(m.Lines),
            m.Net,
            m.Tax,
            m.Total,
            m.TotalAccounting,
            m.Customer?.RegistrationNumber,
            m.Customer?.VatNumber,
            m.Customer?.Address,
            m.Customer?.Version,
            state.ReversedOn is null ? CreditMemoStatus.Posted : CreditMemoStatus.Reversed,
            m.Reason,
            m.Customer?.PostalCode,
            m.Customer?.City,
            m.Customer?.CountryCode,
            m.IssuedNo,
            invoiceIssuedNo,
            m.OriginalInvoiceNo,
            m.OriginalInvoiceDate,
            state.ReversedOn,
            m.Customer?.Street2,
            m.Customer?.Region));
    }

    private static async Task<QueryPage> CustomerListAsync(ReadScope scope, QueryRequest request, CancellationToken cancellationToken)
    {
        // By name either way (the index's one order, read in the sort's direction); a search checks each row (list-usability
        // open question 2).
        var unknown = request.Filters.GetValueOrDefault("unknownCountry");
        var sort = request.Sort ?? ByName;
        var page = await CountryCodes.ReadAsync(
            scope,
            async isUnknown =>
            {
                CustomerListRow Row(StateRow r) => CustomerRow((CustomerState)r.State, isUnknown);
                var scan = new ListIndexScan(ListKeys.Company(scope.Company), sort.Descending)
                {
                    Keep = string.IsNullOrWhiteSpace(request.Search) && unknown is null
                        ? null
                        : r => Row(r) is var c
                            && (unknown is null || ListPaging.FilterEquals(c.UnknownCountry ? "true" : "false", unknown))
                            && ListKeys.SearchMatches(request.Search, c.Name, c.RegistrationNumber, c.VatNumber),
                };
                return (await scope.PageAsync(request, CustomerIndex, scan, cancellationToken).ConfigureAwait(false)).ToQueryPage(Row);
            },
            cancellationToken).ConfigureAwait(false);

        // Each row on the page shows its ledger balance, as the customer record does: whatever posts to the customer
        // (invoices, credit memos, payments from another module) counts, so the list and the record never disagree.
        // One read for the whole page.
        var onPage = page.Rows.Cast<CustomerListRow>().ToArray();
        var balances = await scope.BalancesAsync([.. onPage.Select(r => SalesStreams.Party(Guid.Parse(r.Id)))], cancellationToken).ConfigureAwait(false);
        return page with { Rows = [.. onPage.Select(r => r with { Balance = balances.GetValueOrDefault(SalesStreams.Party(Guid.Parse(r.Id))) })] };
    }

    private static async Task<QueryPage> InvoiceListAsync(ReadScope scope, QueryRequest request, CancellationToken cancellationToken)
    {
        // Ordered by posting date: the narrowest filter's partition (customer, then status) with the date range as a key
        // range; by another column: its sort partition. Every condition is checked on each row, so a combination is
        // correct whatever partition serves it (list-usability open questions 1-3).
        var customer = request.Filters.GetValueOrDefault("customerId");
        var status = request.Filters.GetValueOrDefault("status");
        var range = request.Ranges.GetValueOrDefault("postingDate");
        Func<StateRow, bool> keep = r => InvoiceRow((SalesInvoiceState)r.State) is var i
            && (customer is null || ListKeys.Id(i.CustomerId) == ListKeys.Id(customer))
            && (status is null || i.Status == status)
            && InRange(range, i.PostingDate)
            && ListKeys.SearchMatches(request.Search, i.Number, i.CustomerName, i.IssuedNo);
        var scan = ListIndexReads.DocumentScan(ListKeys.Company(scope.Company), request.Sort ?? NewestFirst, "postingDate", range, request.Search, keep, ("customer", customer), ("status", status));
        return (await scope.PageAsync(request, InvoiceIndex, scan, cancellationToken).ConfigureAwait(false))
            .ToQueryPage(r => InvoiceRow((SalesInvoiceState)r.State));
    }

    private static async Task<QueryPage> CreditMemoListAsync(ReadScope scope, QueryRequest request, CancellationToken cancellationToken)
    {
        // In posting date order the invoice's partition (the narrowest), then the customer's (list-usability LU34a), the other
        // checked on each row; search, other sorts and the date range as on the invoice list.
        var customer = request.Filters.GetValueOrDefault("customerId");
        var invoice = request.Filters.GetValueOrDefault("invoiceNo");
        var range = request.Ranges.GetValueOrDefault("postingDate");
        Func<StateRow, bool> keep = r => CreditMemoRow((SalesCreditMemoState)r.State) is var m
            && (customer is null || ListKeys.Id(m.CustomerId) == ListKeys.Id(customer))
            && (invoice is null || (m.InvoiceNo is { } credited && ListKeys.Id(credited) == ListKeys.Id(invoice)))
            && InRange(range, m.PostingDate)
            && ListKeys.SearchMatches(request.Search, m.Number, m.InvoiceNo, m.CustomerName, m.IssuedNo);
        var scan = ListIndexReads.DocumentScan(ListKeys.Company(scope.Company), request.Sort ?? NewestFirst, "postingDate", range, request.Search, keep, ("invoice", invoice), ("customer", customer));
        return (await scope.PageAsync(request, CreditMemoIndex, scan, cancellationToken).ConfigureAwait(false))
            .ToQueryPage(r => CreditMemoRow((SalesCreditMemoState)r.State));
    }

    private static CustomerListRow CustomerRow(CustomerState c, Func<string?, bool> isUnknownCountry) =>
        new(c.CustomerId.ToString("D"), c.Name, c.RegistrationNumber, c.VatNumber, c.PostingGroup, c.PaymentTermsDays, 0m, c.Number, c.Blocked, c.CountryCode, isUnknownCountry(c.CountryCode));

    private static SalesInvoiceListRow InvoiceRow(SalesInvoiceState s) => new(
        s.Invoice.No,
        s.Invoice.No,
        s.Invoice.CustomerId.ToString("D"),
        s.Invoice.CustomerName,
        s.Invoice.PostingDate,
        s.Invoice.DueDate,
        s.Invoice.Currency,
        s.Invoice.Total,
        InvoiceStatusOf(s),
        s.Invoice.IssuedNo);

    private static SalesCreditMemoListRow CreditMemoRow(SalesCreditMemoState s)
    {
        var m = s.CreditMemo;
        return new SalesCreditMemoListRow(m.No, m.No, m.InvoiceNo, m.CustomerId.ToString("D"), m.CustomerName, m.PostingDate, m.Currency, m.Total, m.IssuedNo);
    }

    private static string InvoiceStatusOf(SalesInvoiceState s) => s.CreditMemoNo is null ? InvoiceStatus.Posted : InvoiceStatus.Credited;

    private static bool InRange(QueryRange? range, DateOnly date) =>
        range is null || ((range.From is not { } from || date >= from) && (range.To is not { } to || date <= to));

    internal static async Task<IReadOnlyList<LookupOption>> CustomerLookupAsync(ReadScope scope, string text, int limit, CancellationToken cancellationToken)
    {
        // The found options in the index's display order: the name's prefix in the company's collation.
        var collation = await scope.CollationAsync(cancellationToken).ConfigureAwait(false);
        return await scope.PersonalLookupAsync(
            CustomerLookupIndex,
            text,
            limit,
            r => r.State is CustomerState c ? CustomerOption(c) : null,
            r => ListKeys.PersonalText(((CustomerState)r.State).Name, collation),
            cancellationToken).ConfigureAwait(false);
    }

    private static Task<IReadOnlyList<LookupOption>> CreditMemoLookupAsync(ReadScope scope, string text, int limit, CancellationToken cancellationToken) =>
        scope.PersonalLookupAsync(
            CreditMemoLookupIndex,
            text,
            limit,
            r => r.State is SalesCreditMemoState s && Reversible(s) ? CreditMemoOption(s) : null,
            r => ListKeys.Number(((SalesCreditMemoState)r.State).CreditMemo.No),
            cancellationToken);

    /// <summary>True for a standalone credit memo that is not reversed: the one kind <c>sales.reverse-credit-memo</c> takes.</summary>
    private static bool Reversible(SalesCreditMemoState s) => s.CreditMemo.InvoiceNo is null && s.ReversedOn is null;

    /// <summary>A credit memo as the reversal's picker offers it: <c>{customer} · {posting date} · {total} {currency}</c>, like an invoice.</summary>
    private static LookupOption CreditMemoOption(SalesCreditMemoState s) => new(
        s.CreditMemo.No,
        s.CreditMemo.No,
        string.Create(CultureInfo.InvariantCulture, $"{s.CreditMemo.Customer?.Name ?? s.CreditMemo.CustomerName} · {s.CreditMemo.PostingDate:yyyy-MM-dd} · {s.CreditMemo.Total:0.00##########} {s.CreditMemo.Currency}"));

    private static Task<IReadOnlyList<LookupOption>> InvoiceLookupAsync(ReadScope scope, string text, int limit, CancellationToken cancellationToken) =>
        scope.PersonalLookupAsync(
            InvoiceLookupIndex,
            text,
            limit,
            r => r.State is SalesInvoiceState { CreditMemoNo: null } s ? InvoiceOption(s) : null,
            r => ListKeys.Number(((SalesInvoiceState)r.State).Invoice.No),
            cancellationToken);

    /// <summary>
    /// A customer as the picker offers it: the name, and on the second line the number and the registration number
    /// (<c>C-0001 · 10000001</c>), either alone when the other is missing (spec slice-4/parties decision 8).
    /// </summary>
    private static LookupOption CustomerOption(CustomerState c) =>
        new(c.CustomerId.ToString("D"), c.Name, PartyOptionDetail(c.Number, c.RegistrationNumber));

    private static string? PartyOptionDetail(string? number, string? registrationNumber) =>
        (number, registrationNumber) switch
        {
            (null, null) => null,
            (null, { } registration) => registration,
            ({ } no, null) => no,
            ({ } no, { } registration) => no + " · " + registration,
        };

    /// <summary>
    /// An invoice as the credit memo picker offers it: <c>{customer} · {posting date} · {total} {currency}</c> (U11); the
    /// total padded to 2 decimals and never rounded, as the web app shows money. An invoice issued under another number
    /// shows it first (<c>MA2600040 · …</c>), so the picker finds it by it (spec issued-numbers-and-annex-warnings IN13).
    /// </summary>
    private static LookupOption InvoiceOption(SalesInvoiceState s) => new(
        s.Invoice.No,
        s.Invoice.No,
        (s.Invoice.IssuedNo is { } issued ? issued + " · " : "")
            + string.Create(CultureInfo.InvariantCulture, $"{s.Invoice.Customer?.Name ?? s.Invoice.CustomerName} · {s.Invoice.PostingDate:yyyy-MM-dd} · {s.Invoice.Total:0.00##########} {s.Invoice.Currency}"));

    private static SalesDocumentLineView[] Lines(IReadOnlyList<PostedSalesLine> lines) =>
        lines.Select(l => new SalesDocumentLineView(l.LineNo, SalesLineText.Display(l.Description, l.PersonText), l.Quantity, l.UnitPrice, l.ProductGroup, l.TaxCategory, l.TaxRate, l.Amount, l.TaxAmount)).ToArray();

    /// <summary>
    /// The document number a record id names. Document streams key the number escaped as a URI data string
    /// (<see cref="SalesStreams.Invoice"/>), and an id may arrive in that form (the stream key in explain's
    /// event streams, or a route segment whose <c>%2F</c> the server does not decode), so it is unescaped once.
    /// </summary>
    private static string DocumentNo(string id) => Uri.UnescapeDataString(id);

    private static Dictionary<string, string> Labels(string en, string et) => new(StringComparer.Ordinal) { ["en"] = en, ["et"] = et };
}

/// <summary>The sales module's lookups for other modules' reads.</summary>
public static class SalesLookups
{
    /// <summary>
    /// The options of the <c>customer</c> lookup (<c>GET /lookup/customer</c>) for a text: exactly what the lookup answers,
    /// e.g. for the payments module's party lookup (docs/specs/filter-pickers.md section 2). Reads O(limit).
    /// </summary>
    /// <param name="scope">The read scope.</param>
    /// <param name="text">The search text; empty for all.</param>
    /// <param name="limit">The most options.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    public static Task<IReadOnlyList<LookupOption>> CustomersAsync(ReadScope scope, string text, int limit, CancellationToken cancellationToken = default) =>
        SalesReads.CustomerLookupAsync(scope, text, limit, cancellationToken);
}
