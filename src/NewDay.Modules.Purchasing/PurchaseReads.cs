using System.Globalization;
using NewDay.Kernel;
using NewDay.Modules.Finance;

namespace NewDay.Modules.Purchasing;

/// <summary>
/// The purchasing module's read surface (ADR 0008, mirroring sales): vendor, purchase invoice and credit memo records,
/// their lists, the lookups the purchase forms pick from, the vendor balances read model and the designed views.
/// Reads only.
/// </summary>
internal static class PurchaseReads
{
    /// <summary>The most vendor posting groups the setup lookup reads per company (a small category read whole).</summary>
    private const int MaxRows = 5000;

    /// <summary>Vendors by name in the company's collation (then id); partition <c>{company}</c>.</summary>
    internal const string VendorIndex = "purchasing.vendor-list";

    /// <summary>Version 2 (list-usability-2 section 7, #327): the name's prefix in the company's collation.</summary>
    private const int VendorIndexVersion = 2;

    /// <summary>The vendor lookup: display order by name, word starts of name and registration or VAT number.</summary>
    internal const string VendorLookupIndex = "purchasing.vendor-lookup";

    /// <summary>
    /// Version 3 (list-usability-2 section 7, #327): display order in the company's collation, word keys folded (marks off).
    /// Version 2 (spec slice-4/parties decision 8): the option's detail and search keys have the vendor's number.
    /// </summary>
    private const int VendorLookupVersion = 3;

    /// <summary>The version of the vendor's search card (<see cref="VendorCard"/>): raise it when the card changes, so the index <c>search.vendor</c> is built again.</summary>
    private const int VendorSearchVersion = 1;

    /// <summary>
    /// Invoices by posting date, then number in number order (read descending); per company, per vendor and per status;
    /// and one partition per other sortable column (docs/specs/slice-4/list-usability.md open question 1).
    /// </summary>
    internal const string InvoiceIndex = "purchasing.invoice-list";

    /// <summary>Version 3 (list-usability-2 section 7, #327): the vendor name sort in the company's collation. Version 2 (list-usability): status and sort partitions.</summary>
    private const int InvoiceIndexVersion = 3;

    /// <summary>The invoice lookup: number order, word starts of number, vendor name and vendor invoice number.</summary>
    internal const string InvoiceLookupIndex = "purchasing.invoice-lookup";

    /// <summary>Version 2 (list-usability-2 section 7, #327): word keys folded (marks off), so a search without accents is a prefix read.</summary>
    private const int InvoiceLookupVersion = 2;

    /// <summary>Credit memos as invoices; per company, per vendor and per credited invoice, and per sortable column.</summary>
    internal const string CreditMemoIndex = "purchasing.credit-memo-list";

    /// <summary>Version 3 (list-usability-2 section 7, #327): the vendor name sort in the company's collation. Version 2 (list-usability): sort partitions.</summary>
    private const int CreditMemoIndexVersion = 3;

    /// <summary>
    /// The credit memo lookup: the credit memos that can still be reversed (its one user is <c>purchase.reverse-credit-memo</c>:
    /// standalone and not reversed, docs/specs/standalone-credit-memos.md SCM62), in number order, word starts of number
    /// and detail.
    /// </summary>
    internal const string CreditMemoLookupIndex = "purchasing.credit-memo-lookup";

    /// <summary>Version 2 (list-usability-2 section 7, #327): word keys folded (marks off), so a search without accents is a prefix read.</summary>
    private const int CreditMemoLookupVersion = 2;

    /// <summary>The order of the document lists without <c>sort</c>: newest first (paged-read-models L21).</summary>
    private static readonly QuerySort NewestFirst = new("postingDate", Descending: true);

    /// <summary>The order of the vendor list without <c>sort</c>: by name.</summary>
    private static readonly QuerySort ByName = new("name", Descending: false);

    /// <summary>
    /// The vendor in the global search (docs/specs/global-search.md, section 1): found by its number and, as personal
    /// terms, by name, registration number, VAT number and e-mail.
    /// </summary>
    private static SearchCard VendorCard(VendorState v) => new(
        v.Name,
        string.Join(" · ", new[] { v.Number, v.RegistrationNumber }.Where(t => !string.IsNullOrWhiteSpace(t))) is { Length: > 0 } detail ? detail : null,
        [
            new(v.Number ?? "", SearchTermKind.Code),
            new(v.Name, SearchTermKind.Name, Personal: true),
            new(v.RegistrationNumber ?? "", SearchTermKind.Code, Personal: true),
            new(v.VatNumber ?? "", SearchTermKind.Code, Personal: true),
            new(v.Email ?? "", SearchTermKind.Code, Personal: true),
        ]);

    internal static IModuleBuilder Register(IModuleBuilder builder)
    {
        builder
            .ListIndex<VendorState>(VendorIndex, VendorIndexVersion, PurchaseStreams.VendorCategory, (stream, v, collation) => [new(ListKeys.Company(stream), ListKeys.PersonalText(v.Name, collation))])
            .ListIndex<VendorState>(VendorLookupIndex, VendorLookupVersion, PurchaseStreams.VendorCategory, (stream, v, collation) => ListKeys.PersonalLookup(ListKeys.Company(stream), ListKeys.PersonalText(v.Name, collation), VendorOption(v)))
            .ListIndex<PurchaseInvoiceState>(InvoiceIndex, InvoiceIndexVersion, PurchaseStreams.InvoiceCategory, (stream, s, collation) => ListKeys.DocumentEntries(
                ListKeys.Company(stream),
                s.Invoice.PostingDate,
                s.Invoice.No,
                [("vendor", s.Invoice.VendorId.ToString("D")), ("status", Status(s))],
                [("number", null), ("vendorName", ListKeys.PersonalText(s.Invoice.VendorName, collation)), ("dueDate", ListKeys.Date(s.Invoice.DueDate))]))
            .ListIndex<PurchaseInvoiceState>(InvoiceLookupIndex, InvoiceLookupVersion, PurchaseStreams.InvoiceCategory, (stream, s) => ListKeys.PersonalLookup(ListKeys.Company(stream), ListKeys.Number(s.Invoice.No), InvoiceOption(s)))
            .ListIndex<PurchaseCreditMemoState>(
                CreditMemoIndex,
                CreditMemoIndexVersion,
                PurchaseStreams.CreditMemoCategory,
                (stream, s, collation) => ListKeys.DocumentEntries(
                    ListKeys.Company(stream),
                    s.CreditMemo.PostingDate,
                    s.CreditMemo.No,
                    [("vendor", s.CreditMemo.VendorId.ToString("D")), ("invoice", s.CreditMemo.InvoiceNo)],
                    [("number", null), ("vendorName", ListKeys.PersonalText(s.CreditMemo.VendorName, collation))]))
            .ListIndex<PurchaseCreditMemoState>(
                CreditMemoLookupIndex,
                CreditMemoLookupVersion,
                PurchaseStreams.CreditMemoCategory,
                (stream, s) => Reversible(s) ? ListKeys.PersonalLookup(ListKeys.Company(stream), ListKeys.Number(s.CreditMemo.No), CreditMemoOption(s)) : [])
            .Search(SearchDefinition.For<VendorState>(PurchaseReadNames.Vendor, PurchaseStreams.VendorCategory, VendorSearchVersion, (_, v) => VendorCard(v)) with
            {
                PersonalTerms = true,
                Exact = (scope, text, cancellationToken) => PartyNumberIndex.FindAsync(PurchaseStreams.VendorNumberIndexCategory, scope, text, PurchaseStreams.Vendor, cancellationToken),
            })
            .RecordRead(RecordReadDefinition.For<VendorView>(PurchaseReadNames.Vendor, PurchaseStreams.VendorCategory, ReadVendorAsync) with
            {
                GuidIds = true, // The read parses the id as a GUID and keys it in "D" format (#745).
                TitleField = "name",
                History = true,
                Attachments = true,
                Related =
                [
                    new RelatedList("invoices", PurchaseReadNames.InvoiceList, "vendorId", Labels("Purchase invoices", "Ostuarved"), ["number", "vendorInvoiceNo", "postingDate", "dueDate", "total", "status"]),
                    new RelatedList("credit-memos", PurchaseReadNames.CreditMemoList, "vendorId", Labels("Purchase credit memos", "Ostu kreeditarved"), ["number", "invoiceNo", "postingDate", "total"]),
                ],
                Actions =
                [
                    new RecordAction("purchase.post-invoice", new Dictionary<string, string> { ["vendorId"] = "$self", ["postingDate"] = "$today" }, Labels("New purchase invoice", "Uus ostuarve")),
                    new RecordAction(
                        "purchase.post-standalone-credit-memo",
                        new Dictionary<string, string> { ["vendorId"] = "$self", ["postingDate"] = "$today" },
                        Labels("New credit memo with lines", "Uus kreeditarve ridadega")),
                    new RecordAction(
                        "vendor.update",
                        new Dictionary<string, string>
                        {
                            ["vendorId"] = "$self",
                            ["name"] = "name",
                            ["postingGroup"] = "postingGroup",
                            ["paymentTermsDays"] = "paymentTermsDays",
                            ["registrationNumber"] = "registrationNumber",
                            ["vatNumber"] = "vatNumber",
                            ["address"] = "address",
                            ["postalCode"] = "postalCode",
                            ["city"] = "city",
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
                        "vendor.request-bank-account-change",
                        new Dictionary<string, string> { ["vendorId"] = "$self", ["bankAccounts"] = "bankAccounts", ["expectedVersion"] = "$version" },
                        Labels("Change bank accounts", "Muuda pangakontosid"),
                        WhenField: "bankAccountChange",
                        WhenEquals: BankAccountChangeStatus.None),
                    new RecordAction(
                        "vendor.confirm-bank-account-change",
                        new Dictionary<string, string> { ["vendorId"] = "$self", ["expectedVersion"] = "$version" },
                        Labels("Confirm bank accounts", "Kinnita pangakontod"),
                        WhenField: "bankAccountChange",
                        WhenEquals: BankAccountChangeStatus.Pending),
                    new RecordAction(
                        "vendor.reject-bank-account-change",
                        new Dictionary<string, string> { ["vendorId"] = "$self", ["expectedVersion"] = "$version" },
                        Labels("Reject bank accounts", "Lükka pangakontod tagasi"),
                        WhenField: "bankAccountChange",
                        WhenEquals: BankAccountChangeStatus.Pending),
                    new RecordAction(
                        "vendor.accept-vat-treatment",
                        new Dictionary<string, string> { ["vendorId"] = "$self", ["expectedVersion"] = "$version" },
                        Labels("Accept VAT treatment", "Kinnita käibemaksukohtlemine"),
                        WhenField: "vatTreatmentProposal",
                        WhenEquals: VatTreatmentProposalStatus.Pending),
                    new RecordAction(
                        "vendor.reject-vat-treatment",
                        new Dictionary<string, string> { ["vendorId"] = "$self", ["expectedVersion"] = "$version" },
                        Labels("Reject VAT treatment", "Lükka käibemaksukohtlemine tagasi"),
                        WhenField: "vatTreatmentProposal",
                        WhenEquals: VatTreatmentProposalStatus.Pending),
                ],

                // History's "Restore this version" (slice-1-hardening H17).
                Restore = new RecordAction(
                    "vendor.restore-version",
                    new Dictionary<string, string> { ["vendorId"] = "$self", ["version"] = "$historyVersion", ["expectedVersion"] = "$version" },
                    Labels("Restore this version", "Taasta see versioon")),
            })
            .RecordRead(RecordReadDefinition.For<PurchaseInvoiceView>(PurchaseReadNames.Invoice, PurchaseStreams.InvoiceCategory, ReadInvoiceAsync) with
            {
                TitleField = "number",
                NumberField = "number",
                StatusField = "status",
                History = true,
                Journal = true,
                Attachments = true,
                Related = [new RelatedList("credit-memos", PurchaseReadNames.CreditMemoList, "invoiceNo", Labels("Purchase credit memos", "Ostu kreeditarved"), ["number", "postingDate", "total"])],
                Actions =
                [
                    new RecordAction(
                        "purchase.post-credit-memo",
                        new Dictionary<string, string> { ["invoiceNo"] = "$self", ["postingDate"] = "$today" },
                        Labels("Credit", "Krediteeri"),
                        WhenField: "status",
                        WhenEquals: InvoiceStatus.Posted),
                ],
            })
            .RecordRead(RecordReadDefinition.For<PurchaseCreditMemoView>(PurchaseReadNames.CreditMemo, PurchaseStreams.CreditMemoCategory, ReadCreditMemoAsync) with
            {
                TitleField = "number",
                NumberField = "number",
                History = true,
                Journal = true,
                Attachments = true,

                // Only a standalone credit memo that holds is reversed (docs/specs/standalone-credit-memos.md SCM72).
                Actions =
                [
                    new RecordAction(
                        "purchase.reverse-credit-memo",
                        new Dictionary<string, string> { ["creditMemoNo"] = "$self", ["postingDate"] = "$today" },
                        Labels("Reverse", "Tühista"),
                        WhenField: "status",
                        WhenEquals: CreditMemoStatus.Posted,
                        UnlessField: "invoice"),
                ],
            })
            .Query(QueryDefinition.For<VendorListRow>(PurchaseReadNames.VendorList, PurchaseReadNames.Vendor, VendorListAsync))
            .Query(QueryDefinition.For<PurchaseInvoiceListRow>(PurchaseReadNames.InvoiceList, PurchaseReadNames.Invoice, InvoiceListAsync))
            .Query(QueryDefinition.For<PurchaseCreditMemoListRow>(PurchaseReadNames.CreditMemoList, PurchaseReadNames.CreditMemo, CreditMemoListAsync))
            .Lookup(new LookupDefinition(PurchaseReadNames.Vendor, VendorLookupAsync))
            .Lookup(new LookupDefinition(PurchaseReadNames.Invoice, InvoiceLookupAsync))
            .Lookup(new LookupDefinition(PurchaseReadNames.CreditMemo, CreditMemoLookupAsync))
            .Lookup(new LookupDefinition(PurchaseReadNames.VendorPostingGroup, VendorPostingGroupLookupAsync));
        foreach (var view in PurchaseViews.All)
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

    private static async Task<RecordSnapshot?> ReadVendorAsync(ReadScope scope, string id, CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(id, out var vendorId))
        {
            return null;
        }

        var stream = PurchaseStreams.Vendor(scope.Company, vendorId);
        if ((await scope.State.GetStateAsync(scope.Tenant, stream, cancellationToken).ConfigureAwait(false)) is not { State: VendorState vendor } row)
        {
            return null;
        }

        // The ledger balance of the vendor's payables is a credit; the record shows what is owed, positive.
        var balance = await scope.BalanceAsync(PurchaseStreams.Party(vendorId), cancellationToken).ConfigureAwait(false);
        return new RecordSnapshot(stream, row.Version, new VendorView(
            vendor.VendorId.ToString("D"),
            vendor.Name,
            vendor.RegistrationNumber,
            vendor.VatNumber,
            vendor.Address,
            vendor.PostingGroup,
            vendor.PaymentTermsDays,
            -balance,
            vendor.BankAccounts,
            vendor.PendingBankAccounts is null ? BankAccountChangeStatus.None : BankAccountChangeStatus.Pending,
            vendor.PendingBankAccounts,
            vendor.VatTreatment is { } treatment ? TaxCategoryDefaults.Code(treatment) : null,
            vendor.PendingVatTreatment is null ? VatTreatmentProposalStatus.None : VatTreatmentProposalStatus.Pending,
            vendor.PendingVatTreatment is { } pending ? TaxCategoryDefaults.Code(pending) : null,
            vendor.Number,
            vendor.Email,
            vendor.Phone,
            vendor.ContactName,
            vendor.PostalCode,
            vendor.City,
            vendor.CountryCode,
            vendor.LanguageCode,
            vendor.Blocked));
    }

    private static async Task<RecordSnapshot?> ReadInvoiceAsync(ReadScope scope, string id, CancellationToken cancellationToken)
    {
        var stream = PurchaseStreams.Invoice(scope.Company, DocumentNo(id));
        if ((await scope.State.GetStateAsync(scope.Tenant, stream, cancellationToken).ConfigureAwait(false)) is not { State: PurchaseInvoiceState state } row)
        {
            return null;
        }

        var i = state.Invoice;
        return new RecordSnapshot(stream, row.Version, new PurchaseInvoiceView(
            i.No,
            Status(state),
            state.CreditMemoNo,
            new RecordRef(i.VendorId.ToString("D"), i.Vendor?.Name ?? i.VendorName),
            i.VendorInvoiceNo,
            i.PostingDate,
            i.DocumentDate,
            i.VatDate,
            i.DueDate,
            i.Currency,
            i.ExchangeRate,
            Lines(i.Lines),
            i.Net,
            i.Tax,
            i.Total,
            i.TotalAccounting,
            i.Vendor?.RegistrationNumber,
            i.Vendor?.VatNumber,
            i.Vendor?.Address,
            i.Vendor?.Version,
            i.Vendor?.PostalCode,
            i.Vendor?.City,
            i.Vendor?.CountryCode,
            i.DueDateRule));
    }

    private static async Task<RecordSnapshot?> ReadCreditMemoAsync(ReadScope scope, string id, CancellationToken cancellationToken)
    {
        var stream = PurchaseStreams.CreditMemo(scope.Company, DocumentNo(id));
        if ((await scope.State.GetStateAsync(scope.Tenant, stream, cancellationToken).ConfigureAwait(false)) is not { State: PurchaseCreditMemoState state } row)
        {
            return null;
        }

        var m = state.CreditMemo;
        return new RecordSnapshot(stream, row.Version, new PurchaseCreditMemoView(
            m.No,
            m.InvoiceNo is { } invoiceNo ? new RecordRef(invoiceNo, invoiceNo) : null,
            new RecordRef(m.VendorId.ToString("D"), m.Vendor?.Name ?? m.VendorName),
            m.VendorCreditMemoNo,
            m.PostingDate,
            m.DocumentDate,
            m.VatDate,
            m.Currency,
            Lines(m.Lines),
            m.Net,
            m.Tax,
            m.Total,
            m.TotalAccounting,
            m.Vendor?.RegistrationNumber,
            m.Vendor?.VatNumber,
            m.Vendor?.Address,
            m.Vendor?.Version,
            m.Vendor?.PostalCode,
            m.Vendor?.City,
            m.Vendor?.CountryCode,
            m.OriginalInvoiceNo,
            m.OriginalInvoiceDate,
            state.ReversedOn,
            state.ReversedOn is null ? CreditMemoStatus.Posted : CreditMemoStatus.Reversed));
    }

    private static async Task<QueryPage> VendorListAsync(ReadScope scope, QueryRequest request, CancellationToken cancellationToken)
    {
        // By name either way (the index's one order, read in the sort's direction); a search checks each row (list-usability
        // open question 2).
        var unknown = request.Filters.GetValueOrDefault("unknownCountry");
        var sort = request.Sort ?? ByName;
        var page = await CountryCodes.ReadAsync(
            scope,
            async isUnknown =>
            {
                VendorListRow Row(StateRow r) => VendorRow((VendorState)r.State, isUnknown);
                var scan = new ListIndexScan(ListKeys.Company(scope.Company), sort.Descending)
                {
                    Keep = string.IsNullOrWhiteSpace(request.Search) && unknown is null
                        ? null
                        : r => Row(r) is var v
                            && (unknown is null || ListPaging.FilterEquals(v.UnknownCountry ? "true" : "false", unknown))
                            && ListKeys.SearchMatches(request.Search, v.Name, v.RegistrationNumber, v.VatNumber),
                };
                return (await scope.PageAsync(request, VendorIndex, scan, cancellationToken).ConfigureAwait(false)).ToQueryPage(Row);
            },
            cancellationToken).ConfigureAwait(false);

        // Each row on the page shows what is owed from the vendor's ledger balance, as the vendor record does: whatever
        // posts to the vendor (invoices, credit memos, payments from another module) counts, so list and record agree.
        // One read for the whole page.
        var onPage = page.Rows.Cast<VendorListRow>().ToArray();
        var balances = await scope.BalancesAsync([.. onPage.Select(r => PurchaseStreams.Party(Guid.Parse(r.Id)))], cancellationToken).ConfigureAwait(false);
        return page with { Rows = [.. onPage.Select(r => r with { Balance = -balances.GetValueOrDefault(PurchaseStreams.Party(Guid.Parse(r.Id))) })] };
    }

    private static async Task<QueryPage> InvoiceListAsync(ReadScope scope, QueryRequest request, CancellationToken cancellationToken)
    {
        // As the sales invoice list (list-usability open questions 1-3).
        var vendor = request.Filters.GetValueOrDefault("vendorId");
        var status = request.Filters.GetValueOrDefault("status");
        var range = request.Ranges.GetValueOrDefault("postingDate");
        Func<StateRow, bool> keep = r => InvoiceRow((PurchaseInvoiceState)r.State) is var i
            && (vendor is null || ListKeys.Id(i.VendorId) == ListKeys.Id(vendor))
            && (status is null || i.Status == status)
            && InRange(range, i.PostingDate)
            && ListKeys.SearchMatches(request.Search, i.Number, i.VendorName, i.VendorInvoiceNo);
        var scan = ListIndexReads.DocumentScan(ListKeys.Company(scope.Company), request.Sort ?? NewestFirst, "postingDate", range, request.Search, keep, ("vendor", vendor), ("status", status));
        return (await scope.PageAsync(request, InvoiceIndex, scan, cancellationToken).ConfigureAwait(false))
            .ToQueryPage(r => InvoiceRow((PurchaseInvoiceState)r.State));
    }

    private static async Task<QueryPage> CreditMemoListAsync(ReadScope scope, QueryRequest request, CancellationToken cancellationToken)
    {
        // In posting date order the invoice's partition (the narrowest), then the vendor's (list-usability LU34a), the other
        // checked on each row; search, other sorts and the date range as on the invoice list.
        var vendor = request.Filters.GetValueOrDefault("vendorId");
        var invoice = request.Filters.GetValueOrDefault("invoiceNo");
        var range = request.Ranges.GetValueOrDefault("postingDate");
        Func<StateRow, bool> keep = r => CreditMemoRow((PurchaseCreditMemoState)r.State) is var m
            && (vendor is null || ListKeys.Id(m.VendorId) == ListKeys.Id(vendor))
            && (invoice is null || (m.InvoiceNo is { } credited && ListKeys.Id(credited) == ListKeys.Id(invoice)))
            && InRange(range, m.PostingDate)
            && ListKeys.SearchMatches(request.Search, m.Number, m.InvoiceNo, m.VendorName, m.VendorCreditMemoNo);
        var scan = ListIndexReads.DocumentScan(ListKeys.Company(scope.Company), request.Sort ?? NewestFirst, "postingDate", range, request.Search, keep, ("invoice", invoice), ("vendor", vendor));
        return (await scope.PageAsync(request, CreditMemoIndex, scan, cancellationToken).ConfigureAwait(false))
            .ToQueryPage(r => CreditMemoRow((PurchaseCreditMemoState)r.State));
    }

    private static VendorListRow VendorRow(VendorState v, Func<string?, bool> isUnknownCountry) =>
        new(v.VendorId.ToString("D"), v.Name, v.RegistrationNumber, v.VatNumber, v.PostingGroup, v.PaymentTermsDays, 0m, v.Number, v.Blocked, v.CountryCode, isUnknownCountry(v.CountryCode));

    private static PurchaseInvoiceListRow InvoiceRow(PurchaseInvoiceState s) => new(
        s.Invoice.No,
        s.Invoice.No,
        s.Invoice.VendorId.ToString("D"),
        s.Invoice.VendorName,
        s.Invoice.VendorInvoiceNo,
        s.Invoice.PostingDate,
        s.Invoice.DueDate,
        s.Invoice.Currency,
        s.Invoice.Total,
        Status(s));

    private static PurchaseCreditMemoListRow CreditMemoRow(PurchaseCreditMemoState s)
    {
        var m = s.CreditMemo;
        return new PurchaseCreditMemoListRow(m.No, m.No, m.InvoiceNo, m.VendorId.ToString("D"), m.VendorName, m.VendorCreditMemoNo, m.PostingDate, m.Currency, m.Total);
    }

    private static bool InRange(QueryRange? range, DateOnly date) =>
        range is null || ((range.From is not { } from || date >= from) && (range.To is not { } to || date <= to));

    internal static async Task<IReadOnlyList<LookupOption>> VendorLookupAsync(ReadScope scope, string text, int limit, CancellationToken cancellationToken)
    {
        // The found options in the index's display order: the name's prefix in the company's collation.
        var collation = await scope.CollationAsync(cancellationToken).ConfigureAwait(false);
        return await scope.PersonalLookupAsync(
            VendorLookupIndex,
            text,
            limit,
            r => r.State is VendorState v ? VendorOption(v) : null,
            r => ListKeys.PersonalText(((VendorState)r.State).Name, collation),
            cancellationToken).ConfigureAwait(false);
    }

    private static Task<IReadOnlyList<LookupOption>> InvoiceLookupAsync(ReadScope scope, string text, int limit, CancellationToken cancellationToken) =>
        scope.PersonalLookupAsync(
            InvoiceLookupIndex,
            text,
            limit,
            r => r.State is PurchaseInvoiceState s ? InvoiceOption(s) : null,
            r => ListKeys.Number(((PurchaseInvoiceState)r.State).Invoice.No),
            cancellationToken);

    private static Task<IReadOnlyList<LookupOption>> CreditMemoLookupAsync(ReadScope scope, string text, int limit, CancellationToken cancellationToken) =>
        scope.PersonalLookupAsync(
            CreditMemoLookupIndex,
            text,
            limit,
            r => r.State is PurchaseCreditMemoState s && Reversible(s) ? CreditMemoOption(s) : null,
            r => ListKeys.Number(((PurchaseCreditMemoState)r.State).CreditMemo.No),
            cancellationToken);

    /// <summary>True for a standalone credit memo that is not reversed: the one kind <c>purchase.reverse-credit-memo</c> takes.</summary>
    private static bool Reversible(PurchaseCreditMemoState s) => s.CreditMemo.InvoiceNo is null && s.ReversedOn is null;

    /// <summary>A credit memo as the reversal's picker offers it: <c>{vendor} {vendor credit memo no.} · {posting date} · {total} {currency}</c>.</summary>
    private static LookupOption CreditMemoOption(PurchaseCreditMemoState s) => new(
        s.CreditMemo.No,
        s.CreditMemo.No,
        string.Create(CultureInfo.InvariantCulture, $"{s.CreditMemo.Vendor?.Name ?? s.CreditMemo.VendorName} {s.CreditMemo.VendorCreditMemoNo} · {s.CreditMemo.PostingDate:yyyy-MM-dd} · {s.CreditMemo.Total:0.00##########} {s.CreditMemo.Currency}"));

    /// <summary>
    /// A vendor as the picker offers it: the name, and on the second line the number and the registration number
    /// (<c>V-0001 · 10000002</c>), the number alone without a registration number, and for a vendor stored before numbers
    /// the registration or VAT number (spec slice-4/parties decision 8).
    /// </summary>
    private static LookupOption VendorOption(VendorState v) => new(
        v.VendorId.ToString("D"),
        v.Name,
        v.Number is null ? v.RegistrationNumber ?? v.VatNumber : v.RegistrationNumber is null ? v.Number : v.Number + " · " + v.RegistrationNumber);

    private static LookupOption InvoiceOption(PurchaseInvoiceState s) => new(s.Invoice.No, s.Invoice.No, s.Invoice.VendorName + " " + s.Invoice.VendorInvoiceNo);

    private static async Task<IReadOnlyList<LookupOption>> VendorPostingGroupLookupAsync(ReadScope scope, string text, int limit, CancellationToken cancellationToken) =>
        LookupDefinition.Match(
            (await scope.AllStatesWithinCapAsync(FinanceStreams.VendorPostingGroupCategory, scope.CompanyPrefix, MaxRows, cancellationToken).ConfigureAwait(false))
                .Select(r => r.State)
                .OfType<VendorPostingGroupState>()
                .OrderBy(g => g.Code, StringComparer.Ordinal)
                .Select(g => new LookupOption(g.Code, g.Code, g.Description)),
            text,
            limit);

    private static string Status(PurchaseInvoiceState state) => state.CreditMemoNo is null ? InvoiceStatus.Posted : InvoiceStatus.Credited;

    private static PurchaseDocumentLineView[] Lines(IReadOnlyList<PostedPurchaseLine> lines) =>
        lines.Select(l => new PurchaseDocumentLineView(l.LineNo, l.Description, l.Quantity, l.UnitPrice, l.Account, l.TaxCategory, l.TaxRate, l.Amount, l.ChargedTax, l.SelfAssessedTax)).ToArray();

    /// <summary>The document number a record id names, unescaped once (see the sales read surface).</summary>
    private static string DocumentNo(string id) => Uri.UnescapeDataString(id);

    private static Dictionary<string, string> Labels(string en, string et) => new(StringComparer.Ordinal) { ["en"] = en, ["et"] = et };
}

/// <summary>The purchasing module's lookups for other modules' reads.</summary>
public static class PurchaseLookups
{
    /// <summary>
    /// The options of the <c>vendor</c> lookup (<c>GET /lookup/vendor</c>) for a text: exactly what the lookup answers,
    /// e.g. for the payments module's party lookup (docs/specs/filter-pickers.md section 2). Reads O(limit).
    /// </summary>
    /// <param name="scope">The read scope.</param>
    /// <param name="text">The search text; empty for all.</param>
    /// <param name="limit">The most options.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    public static Task<IReadOnlyList<LookupOption>> VendorsAsync(ReadScope scope, string text, int limit, CancellationToken cancellationToken = default) =>
        PurchaseReads.VendorLookupAsync(scope, text, limit, cancellationToken);
}
