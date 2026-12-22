using System.Globalization;
using NewDay.Kernel;
using NewDay.Modules.Finance;

namespace NewDay.Modules.Sales;

/// <summary>
/// Standalone sales credit memos (docs/specs/standalone-credit-memos.md SCM40–SCM44, #405): a credit memo for an invoice
/// of the company's old system, posted with its own lines and tax as the negative of the invoice those lines would make,
/// and its reversal (the compensating command).
/// </summary>
internal static partial class InvoiceHandlers
{
    /// <summary>The longest original invoice number, after trimming (as a vendor's document number).</summary>
    private const int MaxOriginalInvoiceNo = 50;

    public static Decision PostStandaloneCreditMemo(PostStandaloneSalesCreditMemo c, IReadContext reads)
    {
        if (!SalesRules.CompanyExists(reads))
        {
            return Decision.Refuse(SalesRules.CompanyNotFound());
        }

        if (c.Lines is null || c.Lines.Count == 0)
        {
            return Decision.Refuse(new TypedError(SalesErrors.CreditMemoNoLines, "The credit memo has no lines.", "lines", "lines-required"));
        }

        var company = reads.Context.Company;
        var errors = new List<TypedError>();
        for (var i = 0; i < c.Lines.Count; i++)
        {
            CheckLine(c.Lines[i], i, CreditMemoLineCodes, errors);
            SalesLineText.Check(c.Lines[i], i, reads, errors);
            if (c.Lines[i] is { } line && IsMatched(line))
            {
                // Returns are matched in O3 (docs/specs/orders.md S3, #194 O2 decision 8); until then a credit memo names no shipment.
                errors.Add(ShipmentMatchingUnavailable(
                    i,
                    "A standalone credit memo line cannot be matched to a shipment; credit the matched invoice instead.",
                    new SuggestedCommand(SalesRules.Name<PostSalesCreditMemo>(), "Credit the invoice that was matched to the shipment.")));
            }
        }

        var documentDate = c.DocumentDate ?? c.PostingDate;
        var originalInvoiceNo = string.IsNullOrWhiteSpace(c.OriginalInvoiceNo) ? null : c.OriginalInvoiceNo.Trim();
        if (originalInvoiceNo is null)
        {
            errors.Add(new TypedError(
                SalesErrors.CreditMemoOriginalInvoiceNoRequired, "The number of the invoice the credit memo corrects is required.", "originalInvoiceNo", "original-invoice-no-required"));
        }
        else if (originalInvoiceNo.Length > MaxOriginalInvoiceNo)
        {
            errors.Add(new TypedError(
                SalesErrors.CreditMemoOriginalInvoiceNoTooLong,
                FormattableString.Invariant($"The original invoice number can have at most {MaxOriginalInvoiceNo} characters; it has {originalInvoiceNo.Length}."),
                "originalInvoiceNo",
                "original-invoice-no-length",
                args: ErrorArgs.Of(("max", MaxOriginalInvoiceNo.ToString(CultureInfo.InvariantCulture)))));
        }

        if (c.OriginalInvoiceDate is { } originalDate && originalDate > documentDate)
        {
            errors.Add(new TypedError(
                SalesErrors.CreditMemoOriginalInvoiceAfterCreditMemo,
                FormattableString.Invariant($"The original invoice date {originalDate:yyyy-MM-dd} is after the credit memo's date {documentDate:yyyy-MM-dd}."),
                "originalInvoiceDate",
                "original-invoice-on-or-before-credit-memo"));
        }

        var reason = string.IsNullOrWhiteSpace(c.Reason) ? null : c.Reason.Trim();
        if (reason is { Length: > MaxCreditMemoReason })
        {
            errors.Add(new TypedError(
                SalesErrors.CreditMemoReasonTooLong,
                FormattableString.Invariant($"The reason is {reason.Length} characters long; at most {MaxCreditMemoReason} are allowed."),
                "reason",
                "reason-length"));
        }

        // Spec slice-4/parties decision 5: a blocked customer still gets credit memos.
        var customer = reads.Get<CustomerState>(SalesStreams.Customer(company, c.CustomerId));
        if (customer is null)
        {
            errors.Add(SalesRules.CustomerNotFound(c.CustomerId, "customerId"));
        }

        var currency = ExchangeRates.Lookup(company, c.Currency, c.PostingDate, "currency", reads);
        if (currency.Error is { } currencyError)
        {
            errors.Add(currencyError);
        }

        // The issued number follows the rules of a credit memo of an invoice (spec issued-numbers-and-annex-warnings S1, S2).
        var issuedNo = IssuedNumbers.Normalize(c.IssuedNo);
        IssuedNumbers.CheckForm(issuedNo, reads, errors);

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

        // Its own dates decide the tax date (its period); the original invoice's date, when given, the rate that was
        // charged (spec open question 3). Asked as a credit memo's lines (K29, K32).
        var facts = new TaxPointFacts(documentDate, PostingDate: c.PostingDate);
        var lines = new List<CalculatedLine>();
        var registrations = new List<EmittedEvent>();
        for (var i = 0; i < c.Lines.Count; i++)
        {
            var line = c.Lines[i];
            var check = SalesLineChecks.Check(company, customer, line, i, currency.Currency, facts, reads, c.OriginalInvoiceDate, creditMemo: true);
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
                    PersonText: line.PersonText),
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
            return Decision.Refuse(NothingToPost(CreditMemoLineCodes));
        }

        var accounting = AccountingCurrency(company, reads);
        var buyer = Snapshot(company, customer, reads);
        var series = reads.SeriesFor(new NumberSeriesRequest(
            company,
            SalesNumberSeries.CreditMemoKind,
            SalesNumberSeries.CreditMemo,
            SalesRules.Name<PostStandaloneSalesCreditMemo>(),
            documentDate,
            c.PostingDate,
            SalesStreams.Party(customer.CustomerId),
            null,
            currency.Currency.Code));
        return Decision.WithNumber(series, no =>
        {
            return Posted(
                () => Build(no.Value, c.PostingDate, currency.Currency, accounting, currency.Rate, receivables.Account!, SalesStreams.Party(customer.CustomerId), customer.Name, lines, credit: true),
                posting => CreditMemo(posting),
                CreditMemoLineCodes);

            Decision CreditMemo(Posting posting)
            {
                var posted = new SalesCreditMemoPosted(
                    no.Value,
                    null,
                    customer.CustomerId,
                    customer.Name,
                    c.PostingDate,
                    documentDate,
                    lines.Min(l => l.TaxDate),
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
                    customer.PostingGroup,
                    reason,
                    IssuedNo: issuedNo,
                    OriginalInvoiceNo: originalInvoiceNo,
                    OriginalInvoiceDate: c.OriginalInvoiceDate);
                var decision = Decision.Emit(SalesStreams.CreditMemo(company, no.Value), posted);
                foreach (var registration in registrations)
                {
                    decision = decision.AndEmit(registration.Stream, registration.Event);
                }

                return decision.AndPost(posting.Entry);
            }
        });
    }

    public static Decision ReverseCreditMemo(ReverseSalesCreditMemo c, IReadContext reads)
    {
        if (!SalesRules.CompanyExists(reads))
        {
            return Decision.Refuse(SalesRules.CompanyNotFound());
        }

        var company = reads.Context.Company;
        var stream = IsDocumentNo(c.CreditMemoNo) ? SalesStreams.CreditMemo(company, c.CreditMemoNo) : default;
        var state = IsDocumentNo(c.CreditMemoNo) ? reads.Get<SalesCreditMemoState>(stream) : null;
        if (state is null)
        {
            return Decision.Refuse(new TypedError(
                SalesErrors.CreditMemoNotFound,
                $"No posted credit memo has the number '{c.CreditMemoNo}'.",
                "creditMemoNo",
                "credit-memo-exists",
                args: ErrorArgs.Of(("no", c.CreditMemoNo))));
        }

        var memo = state.CreditMemo;

        // A credit memo of an invoice with lines that invoice shipments is reversed: its reversal matches the lines again
        // (docs/specs/orders.md OR126, as the purchase side's OR75), and the invoice is no longer credited.
        var matched = memo.Lines.Any(l => l.Shipment is not null);
        if (memo.InvoiceNo is { } invoiceNo && !matched)
        {
            return Decision.Refuse(new TypedError(
                SalesErrors.CreditMemoCreditsAnInvoice,
                $"Credit memo {memo.No} credits invoice {invoiceNo}; only a credit memo without an invoice is reversed.",
                "creditMemoNo",
                "standalone-only",
                new SuggestedCommand(SalesRules.Name<PostSalesInvoice>(), $"If {invoiceNo} was credited by mistake, invoice the customer again.")));
        }

        if (state.ReversedOn is { } reversedOn)
        {
            return Decision.Refuse(new TypedError(
                SalesErrors.CreditMemoAlreadyReversed,
                FormattableString.Invariant($"Credit memo {memo.No} was already reversed on {reversedOn:yyyy-MM-dd}."),
                "creditMemoNo",
                "reverse-once"));
        }

        // A marked pair is out of the annex; reversing the memo would leave a live invoice out of it (#194, O2 review M2).
        if (state.InternalCorrection)
        {
            return Decision.Refuse(new TypedError(
                SalesErrors.CreditMemoMarkedInternalCorrection,
                $"{memo.No} is marked an internal correction, so it cannot be reversed.",
                "creditMemoNo",
                "reverse-not-internal-correction",
                new SuggestedCommand(SalesRules.Name<UnmarkSalesInternalCorrection>(), $"Take the internal-correction mark off {memo.No} first."),
                ErrorArgs.Of(("no", memo.No))));
        }

        // The reversal makes the invoice live again, so its issued number must still be free (#423; #194, O2 review M1).
        if (memo.InvoiceNo is { } creditedNo
            && reads.Get<SalesInvoiceState>(SalesStreams.Invoice(company, creditedNo))?.Invoice.IssuedNo is { } invoiceIssuedNo
            && IssuedNumbers.Holder(invoiceIssuedNo, reads) is { } holder)
        {
            return Decision.Refuse(new TypedError(
                SalesErrors.IssuedNoDuplicate,
                $"Invoice {creditedNo} was issued as {invoiceIssuedNo}, which {holder.No} now holds; the credit memo cannot be reversed.",
                "creditMemoNo",
                "issued-no-unique",
                holder.Kind == IssuedNumbers.InvoiceKind
                    ? new SuggestedCommand(SalesRules.Name<PostSalesCreditMemo>(), $"If {holder.No} is wrong, credit it first.")
                    : null,
                ErrorArgs.Of(("issuedNo", invoiceIssuedNo), ("no", holder.No))));
        }

        if (c.PostingDate < memo.PostingDate)
        {
            return Decision.Refuse(new TypedError(
                SalesErrors.CreditMemoReverseBeforeCreditMemo,
                FormattableString.Invariant($"The reversal cannot be dated before the credit memo ({memo.PostingDate:yyyy-MM-dd})."),
                "postingDate",
                "reverse-on-or-after-credit-memo"));
        }

        var accounting = AccountingCurrency(company, reads);
        var currency = DocumentCurrency(company, memo.Currency, accounting, reads)
            ?? throw new InvalidOperationException($"Currency {memo.Currency} of credit memo {memo.No} no longer exists; currencies are never deleted.");

        // A partial credit memo posted its lines' accounting amounts (review m5): the reversal posts exactly those back.
        var partialCredits = memo.InvoiceNo is { } partOf
            ? reads.Get<SalesInvoiceState>(SalesStreams.Invoice(company, partOf))?.Credits?.Where(x => x.CreditMemoNo == memo.No).Select(x => x.Line).ToArray()
            : null;
        if (partialCredits is not null && partialCredits.Length != memo.Lines.Count)
        {
            partialCredits = null;
        }

        // The credit memo's lines as it posted them, grouped as on the credit memo: the reversal is its entry negated line by line.
        var lines = memo.Lines.Select((line, index) =>
        {
            // A credit memo of an invoice keeps the invoice's lines (and their tax dates) and has tax lines on its own tax
            // dates; the reversal reports on its own date anyway, so the line's category and rate find its tax line.
            var tax = memo.TaxLines.FirstOrDefault(t => t.Category == line.TaxCategory && t.Rate == line.TaxRate && t.TaxDate == line.TaxDate)
                ?? memo.TaxLines.FirstOrDefault(t => memo.InvoiceNo is not null && t.Category == line.TaxCategory && t.Rate == line.TaxRate)
                ?? throw new InvalidOperationException($"Credit memo {memo.No} line {line.LineNo} has no tax line; every posted line belongs to one.");
            var categoryName = reads.Use<TaxCategoryState, string?>(FinanceStreams.TaxCategory(company, line.TaxCategory), s => s?.Name) ?? line.TaxCategory;
            return new CalculatedLine(
                line,
                line.TaxAmount,
                line.TaxRate,
                line.TaxDate,
                tax.Treatment,
                tax.RateValidFrom,
                tax.Account,
                categoryName,
                PostingSetup.ProductGroupName(company, line.ProductGroup, reads),
                partialCredits?[index].AmountAccounting,
                partialCredits?[index].TaxAccounting,
                partialCredits?[index].BaseAccounting);
        }).ToList();

        return Posted(
            () => Build(memo.No, c.PostingDate, currency, accounting, memo.ExchangeRate, memo.ReceivablesAccount, SalesStreams.Party(memo.CustomerId), memo.CustomerName, lines, credit: false, reversalTaxDate: c.PostingDate),
            posting => Reversed(posting),
            CreditMemoLineCodes);

        Decision Reversed(Posting posting)
        {
            var decision = Decision
                .Emit(stream, new SalesCreditMemoReversed(
                    memo.No,
                    memo.CustomerId,
                    memo.CustomerName,
                    c.PostingDate,
                    memo.DocumentDate,
                    c.PostingDate,
                    memo.Currency,
                    memo.ExchangeRate,
                    memo.Net,
                    memo.Tax,
                    memo.Total,
                    posting.TotalAccounting,
                    memo.ReceivablesAccount,
                    memo.Lines,
                    posting.TaxLines,
                    memo.Customer,
                    memo.PostingGroup,
                    memo.IssuedNo));
            if (memo.InvoiceNo is { } credited)
            {
                decision = decision.AndEmit(SalesStreams.Invoice(company, credited), new SalesInvoiceCreditReversed(credited, memo.No));
            }

            return decision.AndPost(posting.Entry);
        }
    }
}
