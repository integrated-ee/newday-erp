using System.Globalization;
using NewDay.Kernel;
using NewDay.Modules.Finance;

namespace NewDay.Modules.Purchasing;

/// <summary>
/// The rows of the synchronous projections that list our documents per vendor and vendor document number
/// (<see cref="PurchaseStreams.VendorInvoiceNoCategory"/>, <see cref="PurchaseStreams.VendorCreditMemoNoCategory"/>).
/// </summary>
/// <param name="DocumentNos">Our document numbers (e.g. <c>PI-1</c>) posted with this vendor number, oldest first.</param>
public sealed record VendorDocumentNumbers(IReadOnlyList<string> DocumentNos);

/// <summary>
/// Handlers and projections of purchase invoices and credit memos, and the one posting rule both use (spec purchases
/// P21–P46), the purchase-side twin of the sales rule (ADR 0007 items 5–9).
/// <para>
/// The entry's lines, in order: the payables line (index 0, naming the vendor as party), then the expense lines
/// grouped by account and dimensions, then per tax category, rate and tax date the deductible tax line and, for
/// reverse charge, the self-assessed tax line; each group in order of first appearance, zero lines left out. A credit
/// memo builds the same groups from the invoice's lines with the opposite sign, so it reverses the invoice line by
/// line. In a foreign currency each expense and tax line is converted at the document's rate and the payables line
/// balances the entry. Line texts come from data in the company's language, never from the document (ADR 0002 item 9).
/// </para>
/// </summary>
internal static partial class PurchaseInvoiceHandlers
{
    private const int UnitDecimals = 6;

    /// <summary>Quantities and unit prices stay below this; an amount that still overflows when summed or converted is refused.</summary>
    private const decimal MaxMagnitude = 1_000_000_000_000m;

    public static Decision PostInvoice(PostPurchaseInvoice c, IReadContext reads)
    {
        if (!PurchaseRules.CompanyExists(reads))
        {
            return Decision.Refuse(PurchaseRules.CompanyNotFound());
        }

        if (c.Lines is null || c.Lines.Count == 0)
        {
            return Decision.Refuse(new TypedError(PurchaseErrors.InvoiceNoLines, "The invoice has no lines.", "lines", "lines-required"));
        }

        var company = reads.Context.Company;
        var errors = new List<TypedError>();
        for (var i = 0; i < c.Lines.Count; i++)
        {
            CheckLine(c.Lines[i], i, InvoiceLineCodes, errors);
            CheckLineAccount(c.Lines[i], i, errors);
            CheckReferences(c.Lines[i], i, errors);
            if (c.Lines[i] is { } line && IsReturn(line))
            {
                errors.Add(ReturnLineNotAllowed(i));
            }
            else if (c.Lines[i] is { } charge && IsCharge(charge) && charge.Quantity * charge.UnitPrice <= 0m)
            {
                errors.Add(new TypedError(
                    PurchaseErrors.ChargeNotPositive,
                    "A landed-cost charge on an invoice is above 0.",
                    string.Create(CultureInfo.InvariantCulture, $"lines[{i}].unitPrice"),
                    "charge-positive",
                    new SuggestedCommand(PurchaseRules.Name<PostStandalonePurchaseCreditMemo>(), "Credit a charge with the vendor's credit memo naming the receipt line.")));
            }
        }

        if (string.IsNullOrWhiteSpace(c.VendorInvoiceNo))
        {
            errors.Add(new TypedError(
                PurchaseErrors.InvoiceVendorInvoiceNoRequired, "The vendor's invoice number is required.", "vendorInvoiceNo", "vendor-invoice-no-required"));
        }
        else if (c.VendorInvoiceNo.Trim().Length > PurchaseRules.MaxVendorNumberLength)
        {
            errors.Add(new TypedError(
                PurchaseErrors.InvoiceVendorInvoiceNoTooLong,
                FormattableString.Invariant($"The vendor's invoice number can have at most {PurchaseRules.MaxVendorNumberLength} characters; it has {c.VendorInvoiceNo.Trim().Length}."),
                "vendorInvoiceNo",
                "vendor-invoice-no-length"));
        }

        var vendor = reads.Get<VendorState>(PurchaseStreams.Vendor(company, c.VendorId));
        if (vendor is null)
        {
            errors.Add(PurchaseRules.VendorNotFound(c.VendorId, "vendorId"));
        }
        else if (vendor.Blocked)
        {
            // Spec slice-4/parties decision 5: a blocked vendor gets no new payable; credit memos and payments still work.
            errors.Add(new TypedError(
                PurchaseErrors.VendorBlocked,
                $"Vendor {vendor.Name} is blocked: no new purchase invoices.",
                "vendorId",
                "vendor-not-blocked",

                // Only a person can unblock (review of #248), so only a person is told to.
                reads.Context.Actor.Kind == ActorKind.Person
                    ? new SuggestedCommand(PurchaseRules.Name<UpdateVendor>(), "Unblock the vendor if new purchase invoices are allowed again.")
                    : null));
        }

        if (c.DueDate is { } due && due < c.DocumentDate)
        {
            errors.Add(new TypedError(
                PurchaseErrors.InvoiceDueDateBeforeDocumentDate,
                FormattableString.Invariant($"The due date {due:yyyy-MM-dd} is before the vendor's invoice date {c.DocumentDate:yyyy-MM-dd}."),
                "dueDate",
                "due-on-or-after-document-date"));
        }

        var currency = ExchangeRates.Lookup(company, c.Currency, c.PostingDate, "currency", reads);
        if (currency.Error is { } currencyError)
        {
            errors.Add(currencyError);
        }

        // Setup lookups need valid lines, the vendor and the currency; until then they would only add noise.
        if (errors.Count > 0)
        {
            return Decision.Refuse(errors);
        }

        if (DuplicateInvoice(company, vendor!.VendorId, c.VendorInvoiceNo, reads) is { } duplicate)
        {
            errors.Add(new TypedError(
                PurchaseErrors.InvoiceDuplicateVendorInvoice,
                $"Vendor invoice {c.VendorInvoiceNo.Trim()} of {vendor.Name} is already posted as {duplicate}.",
                "vendorInvoiceNo",
                "vendor-invoice-unique",
                new SuggestedCommand(PurchaseRules.Name<PostPurchaseCreditMemo>(), $"If {duplicate} is wrong, credit it first; otherwise this invoice is already entered."),
                ErrorArgs.Of(("vendorNo", c.VendorInvoiceNo.Trim()), ("no", duplicate))));
        }

        var payables = PostingSetup.PayablesAccount(company, vendor.PostingGroup, "vendorId", reads);
        if (payables.Error is { } payablesError)
        {
            errors.Add(payablesError);
        }

        var accounting = AccountingCurrency(company, reads);
        var matches = MatchReceipts(vendor.VendorId, c.Lines, currency.Currency, accounting, currency.Rate, errors, reads);
        var facts = new TaxPointFacts(c.DocumentDate, c.SupplyDate, PostingDate: c.PostingDate);
        var registrations = new List<EmittedEvent>();
        var lines = CalculateLines(company, vendor, c.Lines, currency.Currency, facts, null, creditMemo: false, errors, registrations, reads, matches);
        if (errors.Count > 0)
        {
            return Decision.Refuse(errors);
        }

        if (lines.All(l => l.Line.Amount == 0m))
        {
            return Decision.Refuse(NothingToPost(InvoiceLineCodes));
        }

        // An explicit due date wins; otherwise the company's due-date rule gives it (reservation-due-date-numbering-rules
        // decisions 13 and 14), whose built-in rule is the vendor's invoice date plus the vendor's payment terms.
        var (dueDate, dueDateRule) = DueDates.Decide(
            c.DueDate,
            () => new DueDateRequest(
                company,
                DueDateSide.Payable,
                PurchaseStreams.Party(vendor.VendorId),
                c.DocumentDate,
                c.PostingDate,
                currency.Currency.Code,
                vendor.PaymentTermsDays,
                PurchaseRules.Name<PostPurchaseInvoice>()),
            reads);
        var vendorInvoiceNo = c.VendorInvoiceNo.Trim();
        // The series is the company's rule numbering.series (reservation-due-date-numbering-rules Model §3); built-in: PI.
        var series = reads.SeriesFor(new NumberSeriesRequest(
            company,
            PurchaseNumberSeries.InvoiceKind,
            PurchaseNumberSeries.Invoice,
            PurchaseRules.Name<PostPurchaseInvoice>(),
            c.DocumentDate,
            c.PostingDate,
            PurchaseStreams.Party(vendor.VendorId),
            null,
            currency.Currency.Code));
        return Decision.WithNumber(series, no =>
        {
            return Posted(
                () => Build(no.Value, c.PostingDate, currency.Currency, accounting, currency.Rate, payables.Account!, PurchaseStreams.Party(vendor.VendorId), vendor.Name, lines, credit: false),
                posting => Invoice(posting));

            Decision Invoice(Posting posting)
            {
                var posted = new PurchaseInvoicePosted(
                    no.Value,
                    vendor.VendorId,
                    vendor.Name,
                    vendorInvoiceNo,
                    c.PostingDate,
                    c.DocumentDate,
                    lines.Min(l => l.TaxDate),
                    dueDate,
                    currency.Currency.Code,
                    currency.Rate,
                    posting.Net,
                    posting.Tax,
                    posting.Net + posting.Tax,
                    posting.TotalAccounting,
                    payables.Account!,
                    lines.Select(l => l.Line).ToArray(),
                    posting.TaxLines,
                    new PartySnapshot(vendor.Name, vendor.RegistrationNumber, vendor.VatNumber, vendor.Address, vendor.Version, vendor.PostalCode, vendor.City, vendor.CountryCode, vendor.NaturalPerson),
                    vendor.PostingGroup,
                    c.DueDate is null ? vendor.PaymentTermsDays : null,
                    c.InboundEInvoiceId,
                    dueDateRule);
                var decision = Decision.Emit(PurchaseStreams.Invoice(company, no.Value), posted);
                foreach (var registration in registrations)
                {
                    decision = decision.AndEmit(registration.Stream, registration.Event);
                }

                return decision.AndPost(posting.Entry);
            }
        });
    }

    public static Decision PostCreditMemo(PostPurchaseCreditMemo c, IReadContext reads)
    {
        if (!PurchaseRules.CompanyExists(reads))
        {
            return Decision.Refuse(PurchaseRules.CompanyNotFound());
        }

        var company = reads.Context.Company;
        var invoiceStream = IsDocumentNo(c.InvoiceNo) ? PurchaseStreams.Invoice(company, c.InvoiceNo) : default;
        var state = IsDocumentNo(c.InvoiceNo) ? reads.Get<PurchaseInvoiceState>(invoiceStream) : null;
        if (state is null)
        {
            return Decision.Refuse(new TypedError(
                PurchaseErrors.InvoiceNotFound, $"No posted purchase invoice has the number '{c.InvoiceNo}'.", "invoiceNo", "invoice-exists", args: ErrorArgs.Of(("no", c.InvoiceNo))));
        }

        var invoice = state.Invoice;
        var documentDate = c.DocumentDate ?? c.PostingDate;
        var errors = new List<TypedError>();
        if (state.CreditMemoNo is { } creditedBy)
        {
            errors.Add(new TypedError(
                PurchaseErrors.InvoiceAlreadyCredited,
                $"Purchase invoice {invoice.No} has already been credited by {creditedBy}.",
                "invoiceNo",
                "credit-once"));
        }

        if (c.PostingDate < invoice.PostingDate)
        {
            errors.Add(new TypedError(
                PurchaseErrors.CreditMemoBeforeInvoice,
                FormattableString.Invariant($"The credit memo cannot post before the invoice it credits ({invoice.PostingDate:yyyy-MM-dd})."),
                "postingDate",
                "credit-memo-on-or-after-invoice"));
        }

        if (documentDate < invoice.DocumentDate)
        {
            errors.Add(CreditMemoDatedBefore(invoice.DocumentDate, "document date"));
        }

        var vendorCreditMemoNo = string.IsNullOrWhiteSpace(c.VendorCreditMemoNo) ? null : c.VendorCreditMemoNo.Trim();
        if (vendorCreditMemoNo is { Length: > PurchaseRules.MaxVendorNumberLength })
        {
            errors.Add(new TypedError(
                PurchaseErrors.CreditMemoVendorCreditMemoNoTooLong,
                FormattableString.Invariant($"The vendor's credit memo number can have at most {PurchaseRules.MaxVendorNumberLength} characters; it has {vendorCreditMemoNo.Length}."),
                "vendorCreditMemoNo",
                "vendor-credit-memo-no-length"));
        }
        else if (vendorCreditMemoNo is not null && DuplicateCreditMemo(company, invoice.VendorId, vendorCreditMemoNo, reads) is { } duplicate)
        {
            errors.Add(new TypedError(
                PurchaseErrors.CreditMemoDuplicateVendorCreditMemo,
                $"Vendor credit memo {vendorCreditMemoNo} of {invoice.VendorName} is already posted as {duplicate}.",
                "vendorCreditMemoNo",
                "vendor-credit-memo-unique",
                args: ErrorArgs.Of(("vendorNo", vendorCreditMemoNo), ("no", duplicate))));
        }

        if (errors.Count > 0)
        {
            return Decision.Refuse(errors);
        }

        var accounting = AccountingCurrency(company, reads);
        var currency = DocumentCurrency(company, invoice.Currency, accounting, reads);
        if (currency is null)
        {
            return Decision.Refuse(new TypedError(
                FinanceErrors.CurrencyNotFound, $"Currency '{invoice.Currency}' of invoice {invoice.No} does not exist.", "invoiceNo", "currency-exists", args: ErrorArgs.Of(("currency", invoice.Currency))));
        }

        // A credit memo reverses what the invoice posted: its rates, tax amounts, treatments and tax accounts as stored
        // on it, whatever the rate table or the category says now. Only its tax date is its own, from the category's
        // tax point rule applied to the credit memo's dates (and the reporting-date slot, asked as a credit memo's line:
        // spec slice-3/tax-returns K29, K32).
        var facts = new TaxPointFacts(documentDate, PostingDate: c.PostingDate);
        var lines = new List<CalculatedLine>();
        foreach (var line in invoice.Lines)
        {
            var category = reads.Get<TaxCategoryState>(FinanceStreams.TaxCategory(company, line.TaxCategory));
            var posted = invoice.TaxLines.FirstOrDefault(t => t.Category == line.TaxCategory && t.Rate == line.TaxRate && t.TaxDate == line.TaxDate)
                ?? throw new InvalidOperationException($"Invoice {invoice.No} line {line.LineNo} has no tax line; every posted invoice line belongs to one.");
            var dates = category is null
                ? new CreditMemoTaxDates(documentDate, documentDate)
                : TaxReporting.CreditMemoDates(company, category, TaxDirection.Purchase, facts, reads);
            var taxDate = dates.TaxDate;

            // Checked against the invoice line's tax point: a late invoice is reported on its posting date (K27), and
            // its credit memo may still be dated before that.
            var invoicePoint = line.TaxPoint ?? line.TaxDate;
            if (dates.TaxPoint < invoicePoint)
            {
                errors.Add(CreditMemoDatedBefore(invoicePoint, "tax date of line " + line.LineNo.ToString(CultureInfo.InvariantCulture)));
                break;
            }

            lines.Add(new CalculatedLine(
                line,
                line.ChargedTax + line.SelfAssessedTax,
                taxDate,
                posted.Treatment,
                posted.RateValidFrom,
                posted.DeductibleAccount,
                posted.ReverseChargeAccount,
                category?.Name ?? line.TaxCategory,
                PostingSetup.AccountName(company, line.Account, reads),
                PriceDifferenceName(company, line, reads)));
        }

        if (errors.Count > 0)
        {
            return Decision.Refuse(errors);
        }

        var series = reads.SeriesFor(new NumberSeriesRequest(
            company,
            PurchaseNumberSeries.CreditMemoKind,
            PurchaseNumberSeries.CreditMemo,
            PurchaseRules.Name<PostPurchaseCreditMemo>(),
            documentDate,
            c.PostingDate,
            PurchaseStreams.Party(invoice.VendorId),
            null,
            currency.Value.Code));
        return Decision.WithNumber(series, no =>
        {
            return Posted(
                () => Build(no.Value, c.PostingDate, currency.Value, accounting, invoice.ExchangeRate, invoice.PayablesAccount, PurchaseStreams.Party(invoice.VendorId), invoice.VendorName, lines, credit: true),
                posting => CreditMemo(posting));

            Decision CreditMemo(Posting posting)
            {
                var posted = new PurchaseCreditMemoPosted(
                    no.Value,
                    invoice.No,
                    invoice.VendorId,
                    invoice.VendorName,
                    vendorCreditMemoNo,
                    c.PostingDate,
                    documentDate,
                    lines.Min(l => l.TaxDate),
                    invoice.Currency,
                    invoice.ExchangeRate,
                    posting.Net,
                    posting.Tax,
                    posting.Net + posting.Tax,
                    posting.TotalAccounting,
                    invoice.PayablesAccount,
                    lines.Select(l => l.Line).ToArray(),
                    posting.TaxLines,
                    invoice.Vendor,
                    invoice.PostingGroup);
                return Decision
                    .Emit(PurchaseStreams.CreditMemo(company, no.Value), posted)
                    .AndEmit(invoiceStream, new PurchaseInvoiceCredited(invoice.No, no.Value))
                    .AndPost(posting.Entry);
            }
        });
    }

    /// <summary>
    /// Calculates the lines of a purchase document as an invoice of these lines would post them (spec purchases P21–P30,
    /// vat-from-item): account, amount at the currency's precision, tax category (the line's own, else its product group's
    /// default for the vendor), tax and dimensions. Errors go to <paramref name="errors"/>, each on the line's own field;
    /// dimension registrations to <paramref name="registrations"/>. A standalone credit memo passes the original invoice's
    /// date as <paramref name="rateDate"/> (the rate that was charged) and <paramref name="creditMemo"/> true, so the
    /// reporting-date slot keeps its own date (spec slice-3/tax-returns K29, K32).
    /// </summary>
    private static List<CalculatedLine> CalculateLines(
        CompanyId company,
        VendorState vendor,
        IReadOnlyList<PurchaseLine> commandLines,
        Currency currency,
        TaxPointFacts facts,
        DateOnly? rateDate,
        bool creditMemo,
        List<TypedError> errors,
        List<EmittedEvent> registrations,
        IReadContext reads,
        IReadOnlyDictionary<int, MatchedLine>? matches = null)
    {
        var lines = new List<CalculatedLine>();
        for (var i = 0; i < commandLines.Count; i++)
        {
            var line = commandLines[i];
            var at = string.Create(CultureInfo.InvariantCulture, $"lines[{i}]");
            var amount = decimal.Round(line.Quantity * line.UnitPrice, currency.Decimals, MidpointRounding.AwayFromZero);

            // A line matched to a receipt posts to the GRNI account the order posting setup names, which allows no direct
            // posting by design (docs/specs/orders.md): it takes the item's product group for the tax default.
            MatchedLine? matched = null;
            if (IsMatched(line) || IsReturn(line) || IsCharge(line))
            {
                if (matches is null || !matches.TryGetValue(i, out matched))
                {
                    continue; // refused already: no provider, or the provider's error on this line
                }
            }

            var match = matched?.Match;
            if (match is not null)
            {
                line = line with { Account = match.GrniAccount, ProductGroup = line.ProductGroup ?? match.ProductGroup };
            }

            var account = match is null
                ? PostingSetup.DirectPostingAccount(company, line.Account ?? string.Empty, at + ".account", reads)
                : new AccountLookup(match.GrniAccount, null);

            // A product group named on the line must exist, also beside a named category (spec vat-from-item T20).
            if (!string.IsNullOrWhiteSpace(line.TaxCategory) && line.ProductGroup is { } group
                && !(FinanceCodes.IsValid(group) && reads.Use<ProductPostingGroupState, bool>(FinanceStreams.ProductPostingGroup(company, group), s => s is not null)))
            {
                errors.Add(new TypedError(
                    FinanceErrors.PostingGroupNotFound,
                    $"Product posting group '{group}' does not exist.",
                    at + ".productGroup",
                    "posting-group-exists",
                    new SuggestedCommand(PurchaseRules.Name<CreateProductPostingGroup>(), "Create the product posting group, or leave it out.")));
                continue;
            }

            // The line's own category, else its product group's default switched by the vendor's VAT treatment (spec vat-from-item).
            var resolved = TaxCategoryDefaults.Resolve(
                company, line.TaxCategory, line.ProductGroup, vendor.TaxParty(), TaxDirection.Purchase, at + ".taxCategory", at + ".productGroup", reads);
            if (resolved.Error is { } categoryError)
            {
                errors.Add(categoryError);
                continue;
            }

            var tax = TaxEngine.Calculate(
                new TaxLineRequest(company, resolved.Category!, TaxDirection.Purchase, amount, currency, facts, at + ".taxCategory", rateDate, creditMemo),
                reads);
            var dimensions = DimensionSets.Resolve(company, line.Dimensions ?? [], at + ".dimensions", reads);
            errors.AddRange(new[] { account.Error }.OfType<TypedError>().Concat(tax.Errors).Concat(dimensions.Errors));
            if (errors.Count > 0)
            {
                continue;
            }

            if (dimensions.Registration is { } registration && registrations.All(r => r.Stream != registration.Stream))
            {
                registrations.Add(registration);
            }

            var calculation = tax.Calculation!;
            var selfAssessed = calculation.Treatment == TaxTreatment.ReverseCharge ? calculation.TaxAmount : 0m;
            var receipt = match is null
                ? null
                : IsCharge(line)
                ? new PostedReceiptMatch(
                    line.ChargeReceiptNo ?? string.Empty,
                    line.ChargeReceiptLineNo ?? 0,
                    line.Quantity,
                    0m,
                    matched!.AmountAccounting,
                    match.GrniAccount,
                    match.PriceDifferenceAccount,
                    match.GrniDimensions,
                    IsCharge: true)
                : new PostedReceiptMatch(
                    IsReturn(line) ? line.ReturnShipmentNo ?? string.Empty : line.ReceiptNo ?? string.Empty,
                    IsReturn(line) ? line.ReturnLineNo ?? 0 : line.ReceiptLineNo ?? 0,
                    line.Quantity,
                    match.Cleared,
                    matched!.AmountAccounting - match.Cleared,
                    match.GrniAccount,
                    match.PriceDifferenceAccount,
                    match.GrniDimensions,
                    IsReturn(line));
            var posted = new PostedPurchaseLine(
                i + 1,
                line.Description,
                line.Quantity,
                line.UnitPrice,
                amount,
                line.Account!,
                calculation.Category,
                calculation.Rate,
                calculation.ChargedAmount,
                selfAssessed,
                calculation.TaxDate,
                dimensions.Dimensions!,
                line.ProductGroup,
                resolved.Default,
                calculation.TaxPoint,
                receipt);
            var category = reads.Get<TaxCategoryState>(FinanceStreams.TaxCategory(company, calculation.Category))!;
            var deducts = calculation.Treatment is TaxTreatment.Normal or TaxTreatment.ReverseCharge;
            lines.Add(new CalculatedLine(
                posted,
                calculation.ChargedAmount + selfAssessed,
                calculation.TaxDate,
                calculation.Treatment,
                calculation.RateValidFrom,
                deducts ? category.DeductibleAccount : null,
                calculation.Treatment == TaxTreatment.ReverseCharge ? category.ReverseChargePayableAccount : null,
                category.Name,
                PostingSetup.AccountName(company, line.Account!, reads),
                PriceDifferenceName(company, posted, reads)));
        }

        return lines;
    }

    /// <summary>A line names a receipt (docs/specs/orders.md, "Purchase invoices matched to receipts").</summary>
    private static bool IsMatched(PurchaseLine line) => line.ReceiptNo is not null || line.ReceiptLineNo is not null;

    /// <summary>A line names at most one of a receipt, a return and a charged receipt (manufacturing M3 review minor 4).</summary>
    private static void CheckReferences(PurchaseLine? line, int index, List<TypedError> errors)
    {
        if (line is not null && (IsMatched(line) ? 1 : 0) + (IsReturn(line) ? 1 : 0) + (IsCharge(line) ? 1 : 0) > 1)
        {
            errors.Add(new TypedError(
                PurchaseErrors.LineReferencesConflict,
                "A line names either a receipt, a return or a charged receipt, not more than one.",
                string.Create(CultureInfo.InvariantCulture, $"lines[{index}]"),
                "one-reference-per-line"));
        }
    }

    /// <summary>A line is a landed-cost charge on a receipt line (docs/specs/manufacturing.md MF123).</summary>
    private static bool IsCharge(PurchaseLine line) => line.ChargeReceiptNo is not null || line.ChargeReceiptLineNo is not null;

    /// <summary>A line names a return to the vendor (docs/specs/orders.md S3).</summary>
    private static bool IsReturn(PurchaseLine line) => line.ReturnShipmentNo is not null || line.ReturnLineNo is not null;

    /// <summary>The refusal of a return reference where only a vendor credit memo's line may have one.</summary>
    private static TypedError ReturnLineNotAllowed(int index) => new(
        PurchaseErrors.ReturnLineNotAllowed,
        "Only the vendor's credit memo credits a return line.",
        string.Create(CultureInfo.InvariantCulture, $"lines[{index}].returnShipmentNo"),
        "return-on-vendor-credit-memo",
        new SuggestedCommand(PurchaseRules.Name<PostStandalonePurchaseCreditMemo>(), "Post the vendor's credit memo with the return line."));

    /// <summary>A matched line names no account (its accounts come from the order posting setup); any other line names one.</summary>
    private static void CheckLineAccount(PurchaseLine? line, int index, List<TypedError> errors)
    {
        if (line is null)
        {
            return;
        }

        var at = string.Create(CultureInfo.InvariantCulture, $"lines[{index}].account");
        if ((IsMatched(line) || IsReturn(line) || IsCharge(line)) && !string.IsNullOrWhiteSpace(line.Account))
        {
            errors.Add(new TypedError(
                PurchaseErrors.ReceiptLineAccount,
                "A line matched to a receipt takes its accounts from the order posting setup; leave the account out.",
                at,
                "matched-line-without-account"));
        }
        else if (!IsMatched(line) && !IsReturn(line) && !IsCharge(line) && line.Account is null)
        {
            errors.Add(new TypedError(PurchaseErrors.InvoiceAccountRequired, "The line needs an account.", at, "account-required"));
        }
    }

    /// <summary>
    /// Asks <see cref="PurchasingSlots.ReceiptMatch"/> about the matched lines of an invoice, each with its net amount in
    /// the accounting currency at the invoice's rate. Without a provider every matched line is refused
    /// <c>purchase.receipt-matching-unavailable</c>; the provider's errors go to <paramref name="errors"/>.
    /// </summary>
    private static Dictionary<int, MatchedLine> MatchReceipts(
        Guid vendorId,
        IReadOnlyList<PurchaseLine> commandLines,
        Currency currency,
        Currency accounting,
        decimal rate,
        List<TypedError> errors,
        IReadContext reads,
        bool credit = false)
    {
        var matched = new Dictionary<int, MatchedLine>();
        var requests = new List<ReceiptMatchLine>();
        for (var i = 0; i < commandLines.Count; i++)
        {
            var line = commandLines[i];
            if (!IsMatched(line) && !IsReturn(line) && !IsCharge(line))
            {
                continue;
            }

            var amount = decimal.Round(line.Quantity * line.UnitPrice, currency.Decimals, MidpointRounding.AwayFromZero);
            var amountAccounting = currency == accounting ? amount : decimal.Round(amount * rate, accounting.Decimals, MidpointRounding.AwayFromZero);
            requests.Add(IsCharge(line)
                ? new ReceiptMatchLine(i, line.ChargeReceiptNo ?? string.Empty, line.ChargeReceiptLineNo ?? 0, line.Quantity, amountAccounting, Charge: true)
                : IsReturn(line)
                ? new ReceiptMatchLine(i, string.Empty, 0, line.Quantity, amountAccounting, line.ReturnShipmentNo ?? string.Empty, line.ReturnLineNo ?? 0)
                : new ReceiptMatchLine(i, line.ReceiptNo ?? string.Empty, line.ReceiptLineNo ?? 0, line.Quantity, amountAccounting));
        }

        if (requests.Count == 0)
        {
            return matched;
        }

        var answer = reads.Provide(PurchasingSlots.ReceiptMatch, new ReceiptMatchRequest(vendorId, currency.Code, requests, credit));
        if (answer is null)
        {
            errors.AddRange(requests.Select(r => new TypedError(
                PurchaseErrors.ReceiptMatchingUnavailable,
                "Invoice lines cannot be matched to receipts here: no module matches invoices to receipts.",
                string.Create(CultureInfo.InvariantCulture, $"lines[{r.Index}].{(r.Charge ? "chargeReceiptNo" : r.ReturnShipmentNo is null ? "receiptNo" : "returnShipmentNo")}"),
                "receipt-matching-available")));
            return matched;
        }

        errors.AddRange(answer.Errors);
        foreach (var match in answer.Matches)
        {
            matched[match.Index] = new MatchedLine(match, requests.Single(r => r.Index == match.Index).AmountAccounting);
        }

        return matched;
    }

    /// <summary>The name of a matched line's price-difference account; null on an unmatched line.</summary>
    private static string? PriceDifferenceName(CompanyId company, PostedPurchaseLine line, IReadContext reads) =>
        line.Receipt is { } receipt ? PostingSetup.AccountName(company, receipt.PriceDifferenceAccount, reads) : null;

    public static PurchaseInvoiceState? ApplyInvoice(PurchaseInvoiceState? state, Event e) => e switch
    {
        PurchaseInvoicePosted posted => new PurchaseInvoiceState(posted, null),
        PurchaseInvoiceCredited credited when state is not null => state with { CreditMemoNo = credited.CreditMemoNo },
        PurchaseInvoiceCreditReversed reversed when state is not null && state.CreditMemoNo == reversed.CreditMemoNo => state with { CreditMemoNo = null },
        _ => state,
    };

    public static PurchaseCreditMemoState? ApplyCreditMemo(PurchaseCreditMemoState? state, Event e) => e switch
    {
        PurchaseCreditMemoPosted posted => new PurchaseCreditMemoState(posted),
        PurchaseCreditMemoReversed reversed when state is not null => state with { ReversedOn = reversed.PostingDate },
        PurchaseInternalCorrectionMarked marked when state is not null => state with { InternalCorrection = true, InternalCorrectionVersion = marked.Version },
        PurchaseInternalCorrectionUnmarked unmarked when state is not null => state with { InternalCorrection = false, InternalCorrectionVersion = unmarked.Version },
        _ => state,
    };

    /// <summary>The row key of an invoice's vendor invoice number.</summary>
    public static string? InvoiceNumberKey(PurchaseInvoicePosted e) => PurchaseStreams.VendorNumberKey(e.VendorId, e.VendorInvoiceNo);

    /// <summary>The row key of a credit memo's vendor credit memo number; null (no row) when it has none.</summary>
    public static string? CreditMemoNumberKey(PurchaseCreditMemoPosted e) =>
        e.VendorCreditMemoNo is { } no ? PurchaseStreams.VendorNumberKey(e.VendorId, no) : null;

    /// <summary>Adds an invoice to the row of its vendor invoice number.</summary>
    public static VendorDocumentNumbers ApplyInvoiceNumber(VendorDocumentNumbers? row, PurchaseInvoicePosted e) => Add(row, e.No);

    /// <summary>Adds a credit memo to the row of its vendor credit memo number.</summary>
    public static VendorDocumentNumbers ApplyCreditMemoNumber(VendorDocumentNumbers? row, PurchaseCreditMemoPosted e) => Add(row, e.No);

    private static VendorDocumentNumbers Add(VendorDocumentNumbers? row, string no) => new([.. row?.DocumentNos ?? [], no]);

    /// <summary>
    /// The number of this company's uncredited invoice of the vendor with this vendor invoice number, or null. Reads the
    /// row of the number (so a concurrent posting of the same number reruns this command) and each invoice it lists
    /// (so a concurrent credit memo does too).
    /// </summary>
    private static string? DuplicateInvoice(CompanyId company, Guid vendorId, string vendorInvoiceNo, IReadContext reads)
    {
        var key = PurchaseRules.VendorNumberKey(vendorInvoiceNo);
        var row = reads.Get<VendorDocumentNumbers>(StreamId.For(PurchaseStreams.VendorInvoiceNoCategory, PurchaseStreams.VendorNumberKey(vendorId, vendorInvoiceNo)));
        foreach (var no in row?.DocumentNos.Distinct(StringComparer.Ordinal) ?? [])
        {
            var invoice = reads.Get<PurchaseInvoiceState>(PurchaseStreams.Invoice(company, no));
            if (invoice is { CreditMemoNo: null }
                && invoice.Invoice.VendorId == vendorId
                && PurchaseRules.VendorNumberKey(invoice.Invoice.VendorInvoiceNo) == key)
            {
                return invoice.Invoice.No;
            }
        }

        return null;
    }

    /// <summary>The number of this company's credit memo of the vendor with this vendor credit memo number that is not reversed, or null.</summary>
    private static string? DuplicateCreditMemo(CompanyId company, Guid vendorId, string vendorCreditMemoNo, IReadContext reads)
    {
        var key = PurchaseRules.VendorNumberKey(vendorCreditMemoNo);
        var row = reads.Get<VendorDocumentNumbers>(StreamId.For(PurchaseStreams.VendorCreditMemoNoCategory, PurchaseStreams.VendorNumberKey(vendorId, vendorCreditMemoNo)));
        foreach (var no in row?.DocumentNos.Distinct(StringComparer.Ordinal) ?? [])
        {
            // A reversed standalone credit memo frees its vendor number (spec standalone-credit-memos SCM23).
            var memo = reads.Get<PurchaseCreditMemoState>(PurchaseStreams.CreditMemo(company, no)) is { ReversedOn: null } held ? held.CreditMemo : null;
            if (memo is not null
                && memo.VendorId == vendorId
                && memo.VendorCreditMemoNo is { } existing
                && PurchaseRules.VendorNumberKey(existing) == key)
            {
                return memo.No;
            }
        }

        return null;
    }

    /// <summary>
    /// Builds the entry and the tax lines of a document. Amounts in <paramref name="lines"/> are as on the document
    /// (positive); <paramref name="credit"/> turns the signs. Null when every line is zero. Texts: payables
    /// "{no} {vendor}", expense "{no} {account name}", tax "{no} {category} {rate}%". A reversal passes
    /// <paramref name="reversalTaxDate"/>: the tax lines are grouped as on the reversed document (so every amount is its
    /// exact negative) but carry this tax date.
    /// </summary>
    private static Posting? Build(
        string no,
        DateOnly postingDate,
        Currency document,
        Currency accounting,
        decimal rate,
        string payablesAccount,
        PartyRef party,
        string vendorName,
        IReadOnlyList<CalculatedLine> lines,
        bool credit,
        DateOnly? reversalTaxDate = null)
    {
        var foreign = document != accounting;
        var sign = credit ? -1m : 1m; // expenses and deductible tax: debited on an invoice, credited on a credit memo
        decimal Accounting(decimal amount) => foreign ? decimal.Round(amount * rate, accounting.Decimals, MidpointRounding.AwayFromZero) : amount;
        Money? Source(decimal amount) => foreign ? new Money(amount, document) : null;

        var journal = new List<JournalLine>();
        foreach (var group in lines.Where(l => l.Line.Receipt is null).GroupBy(l => (l.Line.Account, l.Line.Dimensions)))
        {
            var net = group.Sum(l => l.Line.Amount);
            var amount = Accounting(net);
            if (amount != 0m)
            {
                journal.Add(new JournalLine(
                    group.Key.Account,
                    new Money(sign * amount, accounting),
                    group.Key.Dimensions,
                    SourceAmount: Source(sign * net),
                    Description: $"{no} {group.First().AccountName}"));
            }
        }

        // A matched line posts in two parts (docs/specs/orders.md): GRNI cleared C at the receipt line's dimensions, and
        // the price difference D = A − C at the line's, both naming the vendor; a zero difference is left out. Amounts are
        // the accounting currency's, fixed when the invoice posted, so a credit memo and its reversal repeat them exactly.
        foreach (var line in lines.Where(l => l.Line.Receipt is not null))
        {
            var receipt = line.Line.Receipt!;
            if (receipt.Cleared != 0m)
            {
                journal.Add(new JournalLine(
                    receipt.GrniAccount,
                    new Money(sign * receipt.Cleared, accounting),
                    receipt.GrniDimensions,
                    Description: $"{no} {line.AccountName}",
                    Party: party));
            }

            if (receipt.Difference != 0m)
            {
                journal.Add(new JournalLine(
                    receipt.PriceDifferenceAccount,
                    new Money(sign * receipt.Difference, accounting),
                    line.Line.Dimensions,
                    Description: $"{no} {line.PriceDifferenceName}",
                    Party: party));
            }
        }

        var taxLines = new List<PostedPurchaseTaxLine>();
        foreach (var group in lines.GroupBy(l => (l.Line.TaxCategory, l.Line.TaxRate, l.TaxDate)))
        {
            var first = group.First();
            var @base = group.Sum(l => l.Line.Amount);
            var tax = group.Sum(l => l.TaxAmount);
            var taxAccounting = Accounting(tax);
            var text = string.Create(CultureInfo.InvariantCulture, $"{no} {first.CategoryName} {group.Key.TaxRate:0.####}%");
            var taxDate = reversalTaxDate ?? group.Key.TaxDate;
            DateOnly? lineDate = taxDate == postingDate ? null : taxDate;
            int? deductibleLine = null;
            int? reverseChargeLine = null;
            if (first.DeductibleAccount is { } deductible && taxAccounting != 0m)
            {
                deductibleLine = journal.Count + 1; // the payables line goes first
                journal.Add(new JournalLine(deductible, new Money(sign * taxAccounting, accounting), Dimensions.None, lineDate, Source(sign * tax), Description: text));
            }

            if (first.ReverseChargeAccount is { } selfAssessed && taxAccounting != 0m)
            {
                reverseChargeLine = journal.Count + 1;
                journal.Add(new JournalLine(selfAssessed, new Money(-sign * taxAccounting, accounting), Dimensions.None, lineDate, Source(-sign * tax), Description: text));
            }

            taxLines.Add(new PostedPurchaseTaxLine(
                deductibleLine,
                reverseChargeLine,
                group.Key.TaxCategory,
                first.Treatment,
                group.Key.TaxRate,
                first.RateValidFrom,
                taxDate,
                @base,
                tax,
                Accounting(@base),
                taxAccounting,
                first.DeductibleAccount,
                first.ReverseChargeAccount));
        }

        if (journal.Count == 0)
        {
            return null;
        }

        // The payables line balances the entry: what is owed is the net and the charged tax, never the self-assessed tax.
        var owed = journal.Sum(l => l.Amount.Amount);
        var charged = lines.Sum(l => l.Line.ChargedTax);
        var documentNet = lines.Sum(l => l.Line.Amount);
        var payables = new JournalLine(
            payablesAccount,
            new Money(-owed, accounting),
            Dimensions.None,
            SourceAmount: Source(-sign * (documentNet + charged)),
            // ADR 0024 amends ADR 0009 item 4: the line names the vendor by its party reference only, never by name.
            Description: no,
            Party: party);
        var entry = new JournalEntry(postingDate, [payables, .. journal], no);
        return new Posting(entry, taxLines, documentNet, charged, sign * owed);
    }

    /// <summary>The codes of a document's line checks: the invoice's, or a standalone credit memo's (spec standalone-credit-memos open question 9).</summary>
    private sealed record LineCodes(string LineRequired, string DescriptionRequired, string QuantityInvalid, string UnitPriceInvalid, string AmountTooLarge, string NothingToPost);

    private static readonly LineCodes InvoiceLineCodes = new(
        LineRequired: PurchaseErrors.InvoiceLineRequired,
        DescriptionRequired: PurchaseErrors.InvoiceDescriptionRequired,
        QuantityInvalid: PurchaseErrors.InvoiceQuantityInvalid,
        UnitPriceInvalid: PurchaseErrors.InvoiceUnitPriceInvalid,
        AmountTooLarge: PurchaseErrors.InvoiceAmountTooLarge,
        NothingToPost: PurchaseErrors.InvoiceNothingToPost);

    private static readonly LineCodes CreditMemoLineCodes = new(
        LineRequired: PurchaseErrors.CreditMemoLineRequired,
        DescriptionRequired: PurchaseErrors.CreditMemoDescriptionRequired,
        QuantityInvalid: PurchaseErrors.CreditMemoQuantityInvalid,
        UnitPriceInvalid: PurchaseErrors.CreditMemoUnitPriceInvalid,
        AmountTooLarge: PurchaseErrors.CreditMemoAmountTooLarge,
        NothingToPost: PurchaseErrors.CreditMemoNothingToPost);

    private static void CheckLine(PurchaseLine? line, int index, LineCodes codes, List<TypedError> errors)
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

        if (line.Quantity <= 0m || line.Quantity >= MaxMagnitude || decimal.Round(line.Quantity, UnitDecimals) != line.Quantity)
        {
            errors.Add(new TypedError(
                codes.QuantityInvalid,
                FormattableString.Invariant($"The quantity must be greater than 0 and below {MaxMagnitude} with at most {UnitDecimals} decimals; got {line.Quantity}."),
                at + ".quantity",
                "quantity-positive"));
        }

        if (line.UnitPrice < 0m || line.UnitPrice >= MaxMagnitude || decimal.Round(line.UnitPrice, UnitDecimals) != line.UnitPrice)
        {
            errors.Add(new TypedError(
                codes.UnitPriceInvalid,
                FormattableString.Invariant($"The unit price must be 0 or more and below {MaxMagnitude} with at most {UnitDecimals} decimals; got {line.UnitPrice}."),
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
        PurchaseErrors.CreditMemoBeforeInvoice,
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

    private static TypedError NothingToPost(LineCodes codes) =>
        new(codes.NothingToPost, "Every line amounts to zero, so there is nothing to post.", "lines", "amount-not-zero");

    /// <summary>
    /// A document line with what posting needs from its tax calculation; amounts as on the document (positive).
    /// <see cref="TaxAmount"/> is the tax deducted (charged or self-assessed). The tax date is this document's (a credit
    /// memo keeps the invoice's line as it was but has its own tax date).
    /// </summary>
    private sealed record CalculatedLine(
        PostedPurchaseLine Line,
        decimal TaxAmount,
        DateOnly TaxDate,
        TaxTreatment Treatment,
        DateOnly? RateValidFrom,
        string? DeductibleAccount,
        string? ReverseChargeAccount,
        string CategoryName,
        string AccountName,
        string? PriceDifferenceName = null);

    /// <summary>A matched line's answer from <see cref="PurchasingSlots.ReceiptMatch"/> and its net amount A in the accounting currency.</summary>
    private sealed record MatchedLine(ReceiptMatch Match, decimal AmountAccounting);

    /// <summary>A document's entry and tax lines; totals as on the document.</summary>
    private sealed record Posting(JournalEntry Entry, IReadOnlyList<PostedPurchaseTaxLine> TaxLines, decimal Net, decimal Tax, decimal TotalAccounting);
}
