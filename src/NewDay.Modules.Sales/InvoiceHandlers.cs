using System.Globalization;
using NewDay.Kernel;
using NewDay.Modules.Finance;

namespace NewDay.Modules.Sales;

/// <summary>
/// Handlers and projections of sales invoices and credit memos, and the one posting rule both use.
/// <para>
/// The entry's lines, in order: the receivables line (index 0, naming the customer as party), then
/// revenue lines grouped by account and dimensions, then tax lines grouped by tax account, category,
/// rate and tax date, each group in order of first appearance; zero lines are left out. A credit memo
/// builds the same groups from the invoice's lines with the opposite sign, so it reverses the invoice
/// line by line. In a foreign currency each revenue and tax line is converted at the document's rate
/// and the receivables line balances the entry.
/// </para>
/// </summary>
internal static partial class InvoiceHandlers
{
    private const int UnitDecimals = 6;

    /// <summary>Quantities and unit prices stay below this; an amount that still overflows when summed or converted is refused <c>invoice.amount-too-large</c>.</summary>
    private const decimal MaxMagnitude = 1_000_000_000_000m;

    public static Decision PostInvoice(PostSalesInvoice c, IReadContext reads)
    {
        if (c.CustomerId != Guid.Empty)
        {
            // Read by every invoice that posts: the last one by the kernel, for the party of the receivables line (ADR 0047).
            reads.Prefetch([
                FinanceStreams.Company(reads.Context.Company),
                SalesStreams.Customer(reads.Context.Company, c.CustomerId),
                new PersonalDataSubject(SalesStreams.CustomerPartyKind, c.CustomerId).Stream,
            ]);
        }

        if (!SalesRules.CompanyExists(reads))
        {
            return Decision.Refuse(SalesRules.CompanyNotFound());
        }

        var company = reads.Context.Company;

        // A posting from a draft (docs/specs/sales-invoice-drafts.md decision 4): the draft check comes alone, before
        // anything else the handler checks; the invoice is then this command's content, not the draft's.
        if (c.DraftId is { } draftId && OpenDraft(company, draftId, c.DraftVersion, reads).Refusal is { } draftRefusal)
        {
            return Decision.Refuse(draftRefusal);
        }

        if (c.Lines is null || c.Lines.Count == 0)
        {
            return Decision.Refuse(new TypedError(SalesErrors.InvoiceNoLines, "The invoice has no lines.", "lines", "lines-required"));
        }

        var errors = new List<TypedError>();
        for (var i = 0; i < c.Lines.Count; i++)
        {
            CheckLine(c.Lines[i], i, errors);
            SalesLineText.Check(c.Lines[i], i, reads, errors);
        }

        var customer = reads.Get<CustomerState>(SalesStreams.Customer(company, c.CustomerId));
        if (customer is null)
        {
            errors.Add(SalesRules.CustomerNotFound(c.CustomerId, "customerId"));
        }
        else if (customer.Blocked)
        {
            // Spec slice-4/parties decision 5: a blocked customer gets no new receivable; credit memos and payments still work.
            errors.Add(new TypedError(
                SalesErrors.CustomerBlocked,
                $"Customer {customer.Name} is blocked: no new invoices.",
                "customerId",
                "customer-not-blocked",

                // Only a person can unblock (review of #248), so only a person is told to.
                reads.Context.Actor.Kind == ActorKind.Person
                    ? new SuggestedCommand(SalesRules.Name<UpdateCustomer>(), "Unblock the customer if new invoices are allowed again.")
                    : null));
        }

        var documentDate = c.DocumentDate ?? c.PostingDate;
        if (c.DueDate is { } due && due < documentDate)
        {
            errors.Add(new TypedError(
                SalesErrors.InvoiceDueDateBeforeDocumentDate,
                FormattableString.Invariant($"The due date {due:yyyy-MM-dd} is before the document date {documentDate:yyyy-MM-dd}."),
                "dueDate",
                "due-on-or-after-document-date"));
        }

        var currency = ExchangeRates.Lookup(company, c.Currency, c.PostingDate, "currency", reads);
        if (currency.Error is { } currencyError)
        {
            errors.Add(currencyError);
        }

        // Spec issued-numbers-and-annex-warnings decisions 2-4: trimmed, at most 50, never a series number, unique.
        var issuedNo = IssuedNumbers.Normalize(c.IssuedNo);
        IssuedNumbers.CheckForm(issuedNo, reads, errors);

        // Setup lookups need a valid line set, the customer and the currency; until then they would only add noise.
        if (errors.Count > 0)
        {
            return Decision.Refuse(errors);
        }

        if (IssuedNumbers.Duplicate(issuedNo, reads) is { } duplicate)
        {
            return Decision.Refuse(duplicate);
        }

        var receivables = PostingSetup.ReceivablesAccount(company, customer!.PostingGroup, "customerId", reads);
        if (receivables.Error is { } receivablesError)
        {
            errors.Add(receivablesError);
        }

        var matches = MatchShipments(customer.CustomerId, c.Lines, currency.Currency, errors, reads);
        var facts = new TaxPointFacts(documentDate, c.SupplyDate, PostingDate: c.PostingDate);
        var lines = new List<CalculatedLine>();
        var registrations = new List<EmittedEvent>();
        for (var i = 0; i < c.Lines.Count; i++)
        {
            var line = c.Lines[i];

            // A line's own supply date goes ahead of the invoice's; a line that invoices a shipment defaults to the
            // shipment's posting date (docs/specs/orders.md S1, OR124).
            var match = matches.GetValueOrDefault(i);
            var supplyDate = line.SupplyDate ?? match?.ShipmentDate ?? c.SupplyDate;
            var lineFacts = supplyDate == facts.SupplyDate ? facts : facts with { SupplyDate = supplyDate };

            // Sales account, amount, tax category, tax and dimensions: the checks a quote shares (crm spec R28a–R28d).
            var check = SalesLineChecks.Check(company, customer, line, i, currency.Currency, lineFacts, reads);
            errors.AddRange(check.Errors);
            if (errors.Count > 0)
            {
                continue;
            }

            if (check.Dimensions!.Registration is { } registration && registrations.All(r => r.Stream != registration.Stream))
            {
                registrations.Add(registration);
            }

            var calculation = check.Calculation!;
            lines.Add(Calculated(
                company,
                new PostedSalesLine(
                    i + 1,
                    line.Description,
                    line.Quantity,
                    line.UnitPrice,
                    check.Amount,
                    line.ProductGroup,
                    calculation.Category,
                    calculation.Rate,
                    calculation.ChargedAmount,
                    calculation.TaxDate,
                    check.SalesAccount!,
                    check.Dimensions.Dimensions!,
                    check.Category.Default,
                    match is null ? null : new PostedShipmentMatch(line.ShipmentNo!, line.ShipmentLineNo ?? 0, line.Quantity),
                    line.PersonText),
                calculation,
                PostingSetup.ProductGroupName(company, line.ProductGroup, reads),
                reads));
        }

        if (errors.Count > 0)
        {
            return Decision.Refuse(errors);
        }

        if (lines.All(l => l.Line.Amount == 0m))
        {
            return Decision.Refuse(NothingToPost());
        }

        var accounting = AccountingCurrency(company, reads);
        var buyer = Snapshot(company, customer, reads);

        // An explicit due date wins; otherwise the company's due-date rule gives it (reservation-due-date-numbering-rules
        // decisions 13 and 14), whose built-in rule is the document date plus the customer's payment terms.
        var (dueDate, dueDateRule) = DueDates.Decide(
            c.DueDate,
            () => new DueDateRequest(
                company,
                DueDateSide.Receivable,
                SalesStreams.Party(customer.CustomerId),
                documentDate,
                c.PostingDate,
                currency.Currency.Code,
                customer.PaymentTermsDays,
                SalesRules.Name<PostSalesInvoice>()),
            reads);
        // The series is the company's rule numbering.series (reservation-due-date-numbering-rules Model §3); built-in: SI.
        var series = reads.SeriesFor(new NumberSeriesRequest(
            company,
            SalesNumberSeries.InvoiceKind,
            SalesNumberSeries.Invoice,
            SalesRules.Name<PostSalesInvoice>(),
            documentDate,
            c.PostingDate,
            SalesStreams.Party(customer.CustomerId),
            null,
            currency.Currency.Code));
        return Decision.WithNumber(series, no =>
        {
            return Posted(
                () => Build(no.Value, c.PostingDate, currency.Currency, accounting, currency.Rate, receivables.Account!, SalesStreams.Party(customer.CustomerId), customer.Name, lines, credit: false),
                posting => Invoice(posting));

            Decision Invoice(Posting posting)
            {
                var posted = new SalesInvoicePosted(
                    no.Value,
                    customer.CustomerId,
                    customer.Name,
                    string.IsNullOrWhiteSpace(c.Reference) ? null : c.Reference,
                    c.PostingDate,
                    documentDate,
                    lines.Min(l => l.TaxDate),
                    dueDate,
                    currency.Currency.Code,
                    currency.Rate,
                    posting.Net,
                    posting.Tax,
                    posting.Net + posting.Tax,
                    posting.TotalAccounting,
                    receivables.Account!,
                    lines.Select(l => l.Line).ToArray(),
                    posting.TaxLines,
                    buyer,
                    c.QuoteId,
                    customer.PostingGroup,
                    c.DueDate is null ? customer.PaymentTermsDays : null,

                    // As the kernel validated them, defaults filled (spec slice-4/custom-fields decision 10).
                    CustomFields.OrNull(c.Custom),
                    issuedNo,
                    dueDateRule);
                var decision = Decision.Emit(SalesStreams.Invoice(company, no.Value), posted);
                foreach (var registration in registrations)
                {
                    decision = decision.AndEmit(registration.Stream, registration.Event);
                }

                // The draft closes in the same step as its invoice, after it (sales-invoice-drafts decision 4, DR30).
                if (c.DraftId is { } closed)
                {
                    decision = decision.AndEmit(SalesStreams.InvoiceDraft(company, closed), new SalesInvoiceDraftPosted(closed, no.Value));
                }

                return decision.AndPost(posting.Entry);
            }
        });
    }

    /// <summary>The longest credit memo reason, after trimming (docs/specs/ui-polish.md U14).</summary>
    private const int MaxCreditMemoReason = 250;

    public static Decision PostCreditMemo(PostSalesCreditMemo c, IReadContext reads)
    {
        if (!SalesRules.CompanyExists(reads))
        {
            return Decision.Refuse(SalesRules.CompanyNotFound());
        }

        var company = reads.Context.Company;
        var invoiceStream = IsDocumentNo(c.InvoiceNo) ? SalesStreams.Invoice(company, c.InvoiceNo) : default;
        var state = IsDocumentNo(c.InvoiceNo) ? reads.Get<SalesInvoiceState>(invoiceStream) : null;
        if (state is null)
        {
            return Decision.Refuse(new TypedError(SalesErrors.InvoiceNotFound, $"No posted sales invoice has the number '{c.InvoiceNo}'.", "invoiceNo", "invoice-exists", args: ErrorArgs.Of(("no", c.InvoiceNo))));
        }

        var invoice = state.Invoice;
        var documentDate = c.DocumentDate ?? c.PostingDate;
        var errors = new List<TypedError>();
        // Credited in full by one credit memo; an invoice credited by partial credit memos is refused over-credited below.
        if (state.CreditMemoNo is { } creditedBy && state.Credits is not { Count: > 0 })
        {
            errors.Add(new TypedError(
                SalesErrors.InvoiceAlreadyCredited,
                $"Invoice {invoice.No} has already been credited by {creditedBy}.",
                "invoiceNo",
                "credit-once"));
        }

        if (c.PostingDate < invoice.PostingDate)
        {
            errors.Add(new TypedError(
                SalesErrors.CreditMemoBeforeInvoice,
                FormattableString.Invariant($"The credit memo cannot post before the invoice it credits ({invoice.PostingDate:yyyy-MM-dd})."),
                "postingDate",
                "credit-memo-on-or-after-invoice"));
        }

        if (documentDate < invoice.DocumentDate)
        {
            errors.Add(CreditMemoDatedBefore(invoice.DocumentDate, "document date"));
        }

        // The reason is the document's own field (docs/specs/ui-polish.md U13, U14): trimmed, empty is none.
        var reason = string.IsNullOrWhiteSpace(c.Reason) ? null : c.Reason.Trim();
        if (reason is { Length: > MaxCreditMemoReason })
        {
            errors.Add(new TypedError(
                SalesErrors.CreditMemoReasonTooLong,
                FormattableString.Invariant($"The reason is {reason.Length} characters long; at most {MaxCreditMemoReason} are allowed."),
                "reason",
                "reason-length"));
        }

        var issuedNo = IssuedNumbers.Normalize(c.IssuedNo);
        IssuedNumbers.CheckForm(issuedNo, reads, errors);
        if (errors.Count > 0)
        {
            return Decision.Refuse(errors);
        }

        // A credit memo may not take the issued number of the invoice it credits either: that invoice still holds it
        // when the credit memo posts (#194, decision on the spec's credit memo gap).
        if (IssuedNumbers.Duplicate(issuedNo, reads) is { } duplicate)
        {
            return Decision.Refuse(duplicate);
        }

        var accounting = AccountingCurrency(company, reads);
        var currency = DocumentCurrency(company, invoice.Currency, accounting, reads);
        if (currency is null)
        {
            return Decision.Refuse(new TypedError(FinanceErrors.CurrencyNotFound, $"Currency '{invoice.Currency}' of invoice {invoice.No} does not exist.", "invoiceNo", "currency-exists", args: ErrorArgs.Of(("currency", invoice.Currency))));
        }

        // A credit memo reverses what the invoice charged: the invoice's rates and tax amounts, treatments and tax
        // accounts as stored on it, whatever the rate table or the category says now. Only its tax date is its own,
        // from the category's tax point rule applied to the credit memo's dates (and the reporting-date slot, asked as a
        // credit memo's line: spec slice-3/tax-returns K29, K32).
        // A partial credit memo (docs/specs/orders.md decision 8, S4) credits named quantities of lines, or what is left.
        var partial = c.Lines is { Count: > 0 } || state.Credits is { Count: > 0 };
        var credited = partial
            ? CreditedLines(state, c.Lines, currency.Value.Decimals, AccountingRule(currency.Value, accounting, invoice.ExchangeRate), errors)
            : [.. invoice.Lines.Select(l => new CreditedLine(l, l.LineNo, null, null, null))];
        if (errors.Count > 0)
        {
            return Decision.Refuse(errors);
        }

        var facts = new TaxPointFacts(documentDate, PostingDate: c.PostingDate);
        var lines = new List<CalculatedLine>();
        foreach (var (line, _, amountAccounting, taxAccounting, baseAccounting) in credited)
        {
            var category = reads.Get<TaxCategoryState>(FinanceStreams.TaxCategory(company, line.TaxCategory));
            var charged = invoice.TaxLines.FirstOrDefault(t => t.Category == line.TaxCategory && t.Rate == line.TaxRate && t.TaxDate == line.TaxDate)
                ?? throw new InvalidOperationException($"Invoice {invoice.No} line {line.LineNo} has no tax line; every posted invoice line belongs to one.");
            var dates = category is null
                ? new CreditMemoTaxDates(documentDate, documentDate)
                : TaxReporting.CreditMemoDates(company, category, TaxDirection.Sales, facts, reads);
            var taxDate = dates.TaxDate;
            if (dates.TaxPoint < line.TaxDate)
            {
                errors.Add(CreditMemoDatedBefore(line.TaxDate, "tax date of line " + line.LineNo.ToString(CultureInfo.InvariantCulture)));
                break;
            }

            // A copied line keeps its person text unless that person was erased: the line then posts with its
            // plaintext description only, so nothing is sealed for an erased subject (invoice-line-person-names M2).
            lines.Add(new CalculatedLine(
                SalesLineText.IsErased(line.PersonText) ? line with { PersonText = null } : line,
                line.TaxAmount,
                line.TaxRate,
                taxDate,
                charged.Treatment,
                charged.RateValidFrom,
                charged.Account,
                category?.Name ?? line.TaxCategory,
                PostingSetup.ProductGroupName(company, line.ProductGroup, reads),
                amountAccounting,
                taxAccounting,
                baseAccounting));
        }

        if (errors.Count > 0)
        {
            return Decision.Refuse(errors);
        }

        var series = reads.SeriesFor(new NumberSeriesRequest(
            company,
            SalesNumberSeries.CreditMemoKind,
            SalesNumberSeries.CreditMemo,
            SalesRules.Name<PostSalesCreditMemo>(),
            documentDate,
            c.PostingDate,
            SalesStreams.Party(invoice.CustomerId),
            null,
            currency.Value.Code));
        return Decision.WithNumber(series, no =>
        {
            return Posted(
                () => Build(no.Value, c.PostingDate, currency.Value, accounting, invoice.ExchangeRate, invoice.ReceivablesAccount, SalesStreams.Party(invoice.CustomerId), invoice.CustomerName, lines, credit: true),
                posting => CreditMemo(posting));

            Decision CreditMemo(Posting posting)
            {
                var posted = new SalesCreditMemoPosted(
                    no.Value,
                    invoice.No,
                    invoice.CustomerId,
                    invoice.CustomerName,
                    c.PostingDate,
                    documentDate,
                    lines.Min(l => l.TaxDate),
                    invoice.Currency,
                    invoice.ExchangeRate,
                    posting.Net,
                    posting.Tax,
                    posting.Net + posting.Tax,
                    posting.TotalAccounting,
                    invoice.ReceivablesAccount,
                    lines.Select(l => l.Line).ToArray(),
                    posting.TaxLines,
                    invoice.Customer,
                    invoice.PostingGroup,
                    reason,
                    issuedNo);
                return Decision
                    .Emit(SalesStreams.CreditMemo(company, no.Value), posted)
                    .AndEmit(invoiceStream, new SalesInvoiceCredited(
                        invoice.No,
                        no.Value,
                        partial ? [.. credited.Select(x => new InvoiceLineCredit(x.InvoiceLineNo, x.Line.Quantity, x.Line.Amount, x.Line.TaxAmount, x.AmountAccounting ?? 0m, x.TaxAccounting ?? 0m, x.BaseAccounting ?? 0m))] : null))
                    .AndPost(posting.Entry);
            }
        });
    }

    /// <summary>
    /// The customer as the document names it: the record version this posting read (a recorded version read, so
    /// a change of the customer before commit reruns the posting). Never from the caller's input. The address line is
    /// composed here, once, and kept (docs/specs/invoice-logo-and-address.md decision A5); the company's country decides
    /// whether the buyer's is printed.
    /// </summary>
    private static PartySnapshot Snapshot(CompanyId company, CustomerState customer, IReadContext reads) => new(
        customer.Name,
        customer.RegistrationNumber,
        customer.VatNumber,
        customer.Address,
        customer.Version,
        customer.PostalCode,
        customer.City,
        customer.CountryCode,
        customer.NaturalPerson,
        customer.Street2,
        customer.Region,
        BuyerAddresses.Printed(
            customer.Address,
            customer.Street2,
            customer.PostalCode,
            customer.City,
            customer.Region,
            customer.CountryCode,
            reads.Use<CompanyState, string>(FinanceStreams.Company(company), s => s!.Country)));

    public static SalesInvoiceState? ApplyInvoice(SalesInvoiceState? state, Event e) => e switch
    {
        SalesInvoicePosted posted => new SalesInvoiceState(posted, null),
        SalesInvoiceCredited { Lines: null } credited when state is not null => state with { CreditMemoNo = credited.CreditMemoNo },
        SalesInvoiceCredited credited when state is not null => Full(
            state with { Credits = [.. state.Credits ?? [], .. credited.Lines!.Select(l => new InvoiceCredit(credited.CreditMemoNo, l))] },
            credited.CreditMemoNo),
        SalesInvoiceCreditReversed reversed when state is not null && state.Credits is { Count: > 0 } credits => Full(
            state with { Credits = [.. credits.Where(c => c.CreditMemoNo != reversed.CreditMemoNo)], CreditMemoNo = state.CreditMemoNo == reversed.CreditMemoNo ? null : state.CreditMemoNo },
            null),
        SalesInvoiceCreditReversed reversed when state is not null && state.CreditMemoNo == reversed.CreditMemoNo => state with { CreditMemoNo = null },
        _ => state,
    };

    /// <summary>
    /// An invoice whose partial credits leave nothing on any line is credited in full by <paramref name="memoNo"/>; one that
    /// is no longer so is not credited.
    /// </summary>
    private static SalesInvoiceState Full(SalesInvoiceState state, string? memoNo)
    {
        var open = state.Invoice.Lines.Any(l => (state with { CreditMemoNo = null }).NotCredited(l).Quantity > 0m);
        return state with { CreditMemoNo = open ? null : memoNo ?? state.CreditMemoNo };
    }

    /// <summary>
    /// The lines a partial credit memo credits (docs/specs/orders.md decision 8, S4), with the invoice line each credits:
    /// the named quantities, or without lines what is not yet credited of every line. The amount and tax are the partial
    /// take of what the line has not yet credited (round(v × q / Q), exactly v when q = Q), so the credits add up to the
    /// invoice to the cent. Lines are numbered from 1 in the credit memo's order. Refusals go to <paramref name="errors"/>.
    /// </summary>
    private static List<CreditedLine> CreditedLines(SalesInvoiceState state, IReadOnlyList<SalesCreditMemoLine>? requested, int decimals, Func<decimal, decimal> toAccounting, List<TypedError> errors)
    {
        var credited = new List<CreditedLine>();
        var left = state.Invoice.Lines.ToDictionary(l => l.LineNo, l => (state with { CreditMemoNo = null }).NotCredited(l));

        // Review m5: each credit records its amount and tax in the accounting currency; the credit that takes a line's last
        // unit takes the rest of that line's accounting share, so AR, revenue and tax end at exactly 0.
        var shares = AccountingShares(state.Invoice, toAccounting);
        var leftAccounting = state.Invoice.Lines.ToDictionary(
            l => l.LineNo,
            l =>
            {
                var credits = (state.Credits ?? []).Where(c => c.Line.LineNo == l.LineNo).Select(c => c.Line).ToArray();
                return (
                    Amount: shares[l.LineNo].Amount - credits.Sum(c => c.AmountAccounting),
                    Tax: shares[l.LineNo].Tax - credits.Sum(c => c.TaxAccounting),
                    Base: shares[l.LineNo].Base - credits.Sum(c => c.BaseAccounting));
            });
        CreditedLine Credit(PostedSalesLine line, int lineNo, decimal quantity, decimal q, decimal amount, decimal tax, SalesCreditMemoLine? request)
        {
            var last = quantity == q;
            var amountAccounting = last ? leftAccounting[line.LineNo].Amount : toAccounting(amount);
            var taxAccounting = last ? leftAccounting[line.LineNo].Tax : toAccounting(tax);
            var baseAccounting = last ? leftAccounting[line.LineNo].Base : toAccounting(amount); // review m-e
            leftAccounting[line.LineNo] = (leftAccounting[line.LineNo].Amount - amountAccounting, leftAccounting[line.LineNo].Tax - taxAccounting, leftAccounting[line.LineNo].Base - baseAccounting);
            return new CreditedLine(Partial(line, lineNo, quantity, amount, tax, request), line.LineNo, amountAccounting, taxAccounting, baseAccounting);
        }

        if (requested is not { Count: > 0 })
        {
            foreach (var line in state.Invoice.Lines.Where(l => left[l.LineNo].Quantity > 0m))
            {
                var (q, amount, tax) = left[line.LineNo];
                credited.Add(Credit(line, credited.Count + 1, q, q, amount, tax, null));
            }

            if (credited.Count == 0)
            {
                errors.Add(OverCredited(0m, "lines"));
            }

            return credited;
        }

        for (var i = 0; i < requested.Count; i++)
        {
            var at = string.Create(CultureInfo.InvariantCulture, $"lines[{i}]");
            if (requested[i] is not { } request)
            {
                errors.Add(new TypedError(SalesErrors.CreditMemoLineRequired, "A line is missing.", at, "line-required"));
                continue;
            }

            if (request.Quantity <= 0m || request.Quantity >= MaxMagnitude || decimal.Round(request.Quantity, UnitDecimals) != request.Quantity)
            {
                errors.Add(new TypedError(
                    SalesErrors.CreditMemoQuantityInvalid,
                    FormattableString.Invariant($"The quantity must be greater than 0 and below {MaxMagnitude} with at most {UnitDecimals} decimals; got {request.Quantity}."),
                    at + ".quantity",
                    "quantity-positive"));
                continue;
            }

            var line = state.Invoice.Lines.FirstOrDefault(l => l.LineNo == request.InvoiceLineNo);
            if (line is null)
            {
                errors.Add(new TypedError(
                    SalesErrors.CreditMemoLineNotFound,
                    $"Invoice {state.Invoice.No} has no line {request.InvoiceLineNo.ToString(CultureInfo.InvariantCulture)}.",
                    at + ".invoiceLineNo",
                    "invoice-line-exists",
                    args: ErrorArgs.Of(("line", request.InvoiceLineNo.ToString(CultureInfo.InvariantCulture)))));
                continue;
            }

            if ((request.ReturnReceiptNo is not null || request.ReturnLineNo is not null) && line.Shipment is null)
            {
                errors.Add(new TypedError(
                    SalesErrors.CreditMemoReturnNotMatched,
                    $"Invoice {state.Invoice.No} line {line.LineNo.ToString(CultureInfo.InvariantCulture)} invoiced no shipment, so it cannot name a customer return.",
                    at + ".returnReceiptNo",
                    "return-of-shipment-line"));
                continue;
            }

            var (q, amount, tax) = left[line.LineNo];
            if (request.Quantity > q)
            {
                errors.Add(OverCredited(q, at + ".quantity"));
                continue;
            }

            var takeAmount = Take(request.Quantity, q, amount, decimals);
            var takeTax = Take(request.Quantity, q, tax, decimals);
            left[line.LineNo] = (q - request.Quantity, amount - takeAmount, tax - takeTax);
            credited.Add(Credit(line, i + 1, request.Quantity, q, takeAmount, takeTax, request));
        }

        return credited;
    }

    /// <summary>A credit memo line with the invoice line it credits and, on a partial credit, its accounting amounts.</summary>
    private sealed record CreditedLine(PostedSalesLine Line, int InvoiceLineNo, decimal? AmountAccounting, decimal? TaxAccounting, decimal? BaseAccounting);

    /// <summary>The conversion a document's lines post with: at its rate, rounded to the accounting currency, or none.</summary>
    private static Func<decimal, decimal> AccountingRule(Currency document, Currency accounting, decimal rate) =>
        document == accounting ? a => a : a => decimal.Round(a * rate, accounting.Decimals, MidpointRounding.AwayFromZero);

    /// <summary>
    /// Each invoice line's share of what the invoice posted in the accounting currency: per revenue group (account and
    /// dimensions) and tax group (category, rate and tax date) the group converts as a whole, as <c>Build</c> posted it;
    /// each line takes its own amount converted, the group's last line the rest. The tax base of a tax group shares the
    /// same way (review m-e).
    /// </summary>
    private static Dictionary<int, (decimal Amount, decimal Tax, decimal Base)> AccountingShares(SalesInvoicePosted invoice, Func<decimal, decimal> toAccounting)
    {
        var amounts = Shares(invoice.Lines.GroupBy(l => (l.SalesAccount, l.Dimensions)), l => l.Amount, toAccounting);
        var taxes = Shares(invoice.Lines.GroupBy(l => (l.TaxCategory, l.TaxRate, l.TaxDate)), l => l.TaxAmount, toAccounting);
        var bases = Shares(invoice.Lines.GroupBy(l => (l.TaxCategory, l.TaxRate, l.TaxDate)), l => l.Amount, toAccounting);
        return invoice.Lines.ToDictionary(l => l.LineNo, l => (amounts[l.LineNo], taxes[l.LineNo], bases[l.LineNo]));

        static Dictionary<int, decimal> Shares<TKey>(IEnumerable<IGrouping<TKey, PostedSalesLine>> groups, Func<PostedSalesLine, decimal> of, Func<decimal, decimal> convert)
        {
            var shares = new Dictionary<int, decimal>();
            foreach (var group in groups)
            {
                var lines = group.ToArray();
                var total = convert(lines.Sum(of));
                for (var i = 0; i < lines.Length; i++)
                {
                    shares[lines[i].LineNo] = i == lines.Length - 1 ? total - lines[..^1].Sum(l => shares[l.LineNo]) : convert(of(lines[i]));
                }
            }

            return shares;
        }
    }

    /// <summary>The partial-take rule: round(v × q / Q) at the currency's precision, exactly v when q = Q.</summary>
    private static decimal Take(decimal quantity, decimal of, decimal value, int decimals) =>
        quantity == of ? value : decimal.Round(value * quantity / of, decimals, MidpointRounding.AwayFromZero);

    /// <summary>An invoice line as a partial credit memo credits it: its price, tax rate, tax date, account and dimensions.</summary>
    private static PostedSalesLine Partial(PostedSalesLine line, int lineNo, decimal quantity, decimal amount, decimal tax, SalesCreditMemoLine? request) => line with
    {
        LineNo = lineNo,
        Quantity = quantity,
        Amount = amount,
        TaxAmount = tax,
        Shipment = line.Shipment is { } shipment
            ? shipment with { Quantity = quantity, ReturnReceiptNo = request?.ReturnReceiptNo, ReturnLineNo = request?.ReturnLineNo }
            : null,
    };

    private static TypedError OverCredited(decimal notCredited, string field) => new(
        SalesErrors.CreditMemoOverCredited,
        FormattableString.Invariant($"Only {notCredited} of the invoice line is not yet credited."),
        field,
        "credit-at-most-not-credited",
        args: ErrorArgs.Of(("notCredited", notCredited.ToString(CultureInfo.InvariantCulture))));

    /// <summary>True when a line names a shipment (docs/specs/orders.md S2).</summary>
    private static bool IsMatched(SalesLine line) => line.ShipmentNo is not null || line.ShipmentLineNo is not null;

    /// <summary>
    /// Asks <see cref="SalesSlots.ShipmentMatch"/> about the lines of an invoice that name shipments. Without a provider
    /// every such line is refused <c>sales.shipment-matching-unavailable</c>; the provider's errors go to
    /// <paramref name="errors"/>.
    /// </summary>
    private static Dictionary<int, ShipmentMatch> MatchShipments(Guid customerId, IReadOnlyList<SalesLine> commandLines, Currency currency, List<TypedError> errors, IReadContext reads)
    {
        var matched = new Dictionary<int, ShipmentMatch>();
        var requests = new List<ShipmentMatchLine>();
        for (var i = 0; i < commandLines.Count; i++)
        {
            if (commandLines[i] is { } line && IsMatched(line))
            {
                requests.Add(new ShipmentMatchLine(i, line.ShipmentNo ?? string.Empty, line.ShipmentLineNo ?? 0, line.Quantity, line.ProductGroup));
            }
        }

        if (requests.Count == 0)
        {
            return matched;
        }

        var answer = reads.Provide(SalesSlots.ShipmentMatch, new ShipmentMatchRequest(customerId, currency.Code, requests));
        if (answer is null)
        {
            errors.AddRange(requests.Select(r => ShipmentMatchingUnavailable(r.Index, "Invoice lines cannot be matched to shipments here: no module matches invoices to shipments.")));
            return matched;
        }

        errors.AddRange(answer.Errors);
        foreach (var match in answer.Matches)
        {
            matched[match.Index] = match;
        }

        return matched;
    }

    /// <summary>The refusal of a line that names a shipment where no shipment can be matched.</summary>
    private static TypedError ShipmentMatchingUnavailable(int index, string message, SuggestedCommand? suggestion = null) => new(
        SalesErrors.ShipmentMatchingUnavailable,
        message,
        string.Create(CultureInfo.InvariantCulture, $"lines[{index}].shipmentNo"),
        "shipment-matching-available",
        suggestion);

    public static SalesCreditMemoState? ApplyCreditMemo(SalesCreditMemoState? state, Event e) => e switch
    {
        SalesCreditMemoPosted posted => new SalesCreditMemoState(posted),
        SalesCreditMemoReversed reversed when state is not null => state with { ReversedOn = reversed.PostingDate },
        SalesInternalCorrectionMarked marked when state is not null => state with { InternalCorrection = true, InternalCorrectionVersion = marked.Version },
        SalesInternalCorrectionUnmarked unmarked when state is not null => state with { InternalCorrection = false, InternalCorrectionVersion = unmarked.Version },
        _ => state,
    };

    /// <summary>
    /// Builds the entry and the tax lines of a document. Amounts in <paramref name="lines"/> are as on the
    /// document (positive); <paramref name="credit"/> turns the signs. Null when every line is zero.
    /// Every line has a text from data in the company's language, never the caller's line text (ADR 0009
    /// item 4): receivables "{no} {customer}", revenue "{no} {product posting groups}", tax
    /// "{no} {category} {rate}%".
    /// </summary>
    private static Posting? Build(
        string no,
        DateOnly postingDate,
        Currency document,
        Currency accounting,
        decimal rate,
        string receivablesAccount,
        PartyRef party,
        string customerName,
        IReadOnlyList<CalculatedLine> lines,
        bool credit,
        DateOnly? reversalTaxDate = null)
    {
        var foreign = document != accounting;
        var sign = credit ? 1m : -1m; // revenue and tax: credited on an invoice, debited on a credit memo
        decimal Accounting(decimal amount) => foreign ? decimal.Round(amount * rate, accounting.Decimals, MidpointRounding.AwayFromZero) : amount;
        Money? Source(decimal amount) => foreign ? new Money(amount, document) : null;

        var journal = new List<JournalLine>();
        foreach (var group in lines.GroupBy(l => (l.Line.SalesAccount, l.Line.Dimensions)))
        {
            var net = group.Sum(l => l.Line.Amount);

            // A partial credit memo's lines carry their accounting amounts (review m5); others convert as a group.
            var amount = group.Where(l => l.AmountAccounting is not null).Sum(l => l.AmountAccounting!.Value)
                + Accounting(group.Where(l => l.AmountAccounting is null).Sum(l => l.Line.Amount));
            if (amount != 0m)
            {
                var names = string.Join(", ", group.Select(l => l.ProductGroupName).Distinct(StringComparer.Ordinal));
                journal.Add(new JournalLine(
                    group.Key.SalesAccount,
                    new Money(sign * amount, accounting),
                    group.Key.Dimensions,
                    SourceAmount: Source(sign * net),
                    Description: $"{no} {names}"));
            }
        }

        var taxLines = new List<PostedTaxLine>();
        foreach (var group in lines.GroupBy(l => (l.TaxAccount, l.Line.TaxCategory, l.TaxRate, l.TaxDate)))
        {
            var first = group.First();
            var @base = group.Sum(l => l.Line.Amount);
            var tax = group.Sum(l => l.TaxAmount);
            var taxAccounting = group.Where(l => l.TaxAccounting is not null).Sum(l => l.TaxAccounting!.Value)
                + Accounting(group.Where(l => l.TaxAccounting is null).Sum(l => l.TaxAmount));
            var taxDate = reversalTaxDate ?? group.Key.TaxDate;
            int? entryLine = null;
            if (group.Key.TaxAccount is { } account && taxAccounting != 0m)
            {
                entryLine = journal.Count + 1; // the receivables line goes first
                journal.Add(new JournalLine(
                    account,
                    new Money(sign * taxAccounting, accounting),
                    Dimensions.None,
                    taxDate == postingDate ? null : taxDate,
                    Source(sign * tax),
                    Description: string.Create(CultureInfo.InvariantCulture, $"{no} {first.CategoryName} {group.Key.TaxRate:0.####}%")));
            }

            taxLines.Add(new PostedTaxLine(
                entryLine,
                group.Key.TaxCategory,
                first.Treatment,
                group.Key.TaxRate,
                first.RateValidFrom,
                taxDate,
                @base,
                tax,
                group.Where(l => l.BaseAccounting is not null).Sum(l => l.BaseAccounting!.Value)
                    + Accounting(group.Where(l => l.BaseAccounting is null).Sum(l => l.Line.Amount)),
                taxAccounting,
                group.Key.TaxAccount));
        }

        if (journal.Count == 0)
        {
            return null;
        }

        var totalAccounting = -journal.Sum(l => l.Amount.Amount);
        var totalDocument = lines.Sum(l => l.Line.Amount + l.TaxAmount);
        var receivables = new JournalLine(
            receivablesAccount,
            new Money(totalAccounting, accounting),
            Dimensions.None,
            SourceAmount: Source(-sign * totalDocument),
            // ADR 0024 amends ADR 0009 item 4: the line names the customer by its party reference only, never by name.
            Description: no,
            Party: party);
        var entry = new JournalEntry(postingDate, [receivables, .. journal], no);
        return new Posting(
            entry,
            taxLines,
            lines.Sum(l => l.Line.Amount),
            lines.Sum(l => l.TaxAmount),
            credit ? -totalAccounting : totalAccounting);
    }

    /// <summary>An invoice line with its tax calculation.</summary>
    private static CalculatedLine Calculated(CompanyId company, PostedSalesLine line, TaxCalculation calculation, string productGroupName, IReadContext reads)
    {
        var category = reads.Get<TaxCategoryState>(FinanceStreams.TaxCategory(company, calculation.Category))!;
        var taxAccount = calculation.Treatment == TaxTreatment.Normal ? category.PayableAccount : null;
        return new CalculatedLine(
            line, calculation.ChargedAmount, calculation.Rate, calculation.TaxDate, calculation.Treatment, calculation.RateValidFrom, taxAccount, category.Name, productGroupName);
    }

    private static void CheckLine(SalesLine? line, int index, List<TypedError> errors) => CheckLine(line, index, InvoiceLineCodes, errors);

    /// <summary>The codes of a document's line checks: the invoice's, or a standalone credit memo's (spec standalone-credit-memos open question 9).</summary>
    private sealed record LineCodes(string LineRequired, string DescriptionRequired, string QuantityInvalid, string UnitPriceInvalid, string AmountTooLarge, string NothingToPost);

    private static readonly LineCodes InvoiceLineCodes = new(
        LineRequired: SalesErrors.InvoiceLineRequired,
        DescriptionRequired: SalesErrors.InvoiceDescriptionRequired,
        QuantityInvalid: SalesErrors.InvoiceQuantityInvalid,
        UnitPriceInvalid: SalesErrors.InvoiceUnitPriceInvalid,
        AmountTooLarge: SalesErrors.InvoiceAmountTooLarge,
        NothingToPost: SalesErrors.InvoiceNothingToPost);

    private static readonly LineCodes CreditMemoLineCodes = new(
        LineRequired: SalesErrors.CreditMemoLineRequired,
        DescriptionRequired: SalesErrors.CreditMemoDescriptionRequired,
        QuantityInvalid: SalesErrors.CreditMemoQuantityInvalid,
        UnitPriceInvalid: SalesErrors.CreditMemoUnitPriceInvalid,
        AmountTooLarge: SalesErrors.CreditMemoAmountTooLarge,
        NothingToPost: SalesErrors.CreditMemoNothingToPost);

    private static void CheckLine(SalesLine? line, int index, LineCodes codes, List<TypedError> errors)
    {
        var at = string.Create(CultureInfo.InvariantCulture, $"lines[{index}]");
        if (line is null)
        {
            errors.Add(new TypedError(codes.LineRequired, "A line is missing.", at, "line-required"));
            return;
        }

        if (string.IsNullOrWhiteSpace(line.Description))
        {
            errors.Add(new TypedError(codes.DescriptionRequired, "Every line needs a description.", at + ".description", "description-required"));
        }

        CheckQuantity(line.Quantity, at, codes, errors);
        CheckUnitPrice(line.UnitPrice, at, codes, errors);
    }

    /// <summary>A line's quantity: greater than 0, below <see cref="MaxMagnitude"/>, at most <see cref="UnitDecimals"/> decimals.</summary>
    private static void CheckQuantity(decimal quantity, string at, LineCodes codes, List<TypedError> errors)
    {
        if (quantity <= 0m || quantity >= MaxMagnitude || decimal.Round(quantity, UnitDecimals) != quantity)
        {
            errors.Add(new TypedError(
                codes.QuantityInvalid,
                FormattableString.Invariant($"The quantity must be greater than 0 and below {MaxMagnitude} with at most {UnitDecimals} decimals; got {quantity}."),
                at + ".quantity",
                "quantity-positive"));
        }
    }

    /// <summary>A line's unit price: 0 or more, below <see cref="MaxMagnitude"/>, at most <see cref="UnitDecimals"/> decimals.</summary>
    private static void CheckUnitPrice(decimal unitPrice, string at, LineCodes codes, List<TypedError> errors)
    {
        if (unitPrice < 0m || unitPrice >= MaxMagnitude || decimal.Round(unitPrice, UnitDecimals) != unitPrice)
        {
            errors.Add(new TypedError(
                codes.UnitPriceInvalid,
                FormattableString.Invariant($"The unit price must be 0 or more and below {MaxMagnitude} with at most {UnitDecimals} decimals; got {unitPrice}."),
                at + ".unitPrice",
                "unit-price-not-negative"));
        }
    }

    private static Currency AccountingCurrency(CompanyId company, IReadContext reads) =>
        reads.Use<CompanyState, Currency>(FinanceStreams.Company(company), s => s!.AccountingCurrency());

    private static Currency? DocumentCurrency(CompanyId company, string code, Currency accounting, IReadContext reads)
    {
        if (code == accounting.Code)
        {
            return accounting;
        }

        var decimals = reads.Use<CurrencyState, int?>(FinanceStreams.Currency(company, code), s => s?.Decimals);
        return decimals is { } d ? new Currency(code, d) : null;
    }

    private static bool IsDocumentNo(string? no) => !string.IsNullOrWhiteSpace(no);

    private static TypedError CreditMemoDatedBefore(DateOnly invoiceDate, string what) => new(
        SalesErrors.CreditMemoBeforeInvoice,
        FormattableString.Invariant($"The credit memo cannot be dated, or fall in a tax period, before the invoice it credits (its {what} is {invoiceDate:yyyy-MM-dd})."),
        "documentDate",
        "credit-memo-on-or-after-invoice");

    /// <summary>Builds the posting, refusing amounts that overflow a decimal (with a large exchange rate or many large lines).</summary>
    private static Decision Posted(Func<Posting?> build, Func<Posting, Decision> then) => Posted(build, then, InvoiceLineCodes);

    private static Decision Posted(Func<Posting?> build, Func<Posting, Decision> then, LineCodes codes)
    {
        Posting? posting;
        try
        {
            posting = build();
        }
        catch (OverflowException)
        {
            return Decision.Refuse(new TypedError(codes.AmountTooLarge, "The document's amounts are too large to post.", "lines", "amount-in-range"));
        }

        return posting is null ? Decision.Refuse(NothingToPost(codes)) : then(posting);
    }

    private static TypedError NothingToPost() => NothingToPost(InvoiceLineCodes);

    private static TypedError NothingToPost(LineCodes codes) =>
        new(codes.NothingToPost, "Every line amounts to zero, so there is nothing to post.", "lines", "amount-not-zero");

    /// <summary>
    /// A document line with what posting needs from its tax calculation; amounts as on the document (positive). The tax
    /// date is this document's (a credit memo keeps the invoice's line as it was but has its own tax date).
    /// <see cref="ProductGroupName"/> names the revenue line the document line posts to.
    /// </summary>
    private sealed record CalculatedLine(
        PostedSalesLine Line,
        decimal TaxAmount,
        decimal TaxRate,
        DateOnly TaxDate,
        TaxTreatment Treatment,
        DateOnly? RateValidFrom,
        string? TaxAccount,
        string CategoryName,
        string ProductGroupName,
        decimal? AmountAccounting = null,
        decimal? TaxAccounting = null,
        decimal? BaseAccounting = null);

    /// <summary>A document's entry and tax lines; totals as on the document.</summary>
    private sealed record Posting(JournalEntry Entry, IReadOnlyList<PostedTaxLine> TaxLines, decimal Net, decimal Tax, decimal TotalAccounting);
}
