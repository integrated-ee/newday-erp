using NewDay.Kernel;
using NewDay.Modules.Finance;

namespace NewDay.Modules.Purchasing;

/// <summary>
/// Standalone purchase credit memos (docs/specs/standalone-credit-memos.md SCM1–SCM24, #405): a vendor's credit note whose
/// invoice is not in New Day, posted with its own lines and tax as the negative of the invoice those lines would make, and
/// its reversal (the compensating command).
/// </summary>
internal static partial class PurchaseInvoiceHandlers
{
    public static Decision PostStandaloneCreditMemo(PostStandalonePurchaseCreditMemo c, IReadContext reads)
    {
        if (!PurchaseRules.CompanyExists(reads))
        {
            return Decision.Refuse(PurchaseRules.CompanyNotFound());
        }

        if (c.Lines is null || c.Lines.Count == 0)
        {
            return Decision.Refuse(new TypedError(PurchaseErrors.CreditMemoNoLines, "The credit memo has no lines.", "lines", "lines-required"));
        }

        var company = reads.Context.Company;
        var errors = new List<TypedError>();
        for (var i = 0; i < c.Lines.Count; i++)
        {
            CheckLine(c.Lines[i], i, CreditMemoLineCodes, errors);
            if (c.Lines[i] is { } returnLine && IsReturn(returnLine) && IsMatched(returnLine))
            {
                errors.Add(ReturnLineNotAllowed(i));
                continue;
            }

            CheckReferences(c.Lines[i], i, errors);
            if (c.Lines[i] is { } line && IsMatched(line))
            {
                // Return lines are matched in O3 (docs/specs/orders.md S3); until then a vendor credit names no receipt.
                errors.Add(new TypedError(
                    PurchaseErrors.ReceiptMatchingUnavailable,
                    "A standalone credit memo line cannot be matched to a receipt; credit the matched invoice instead.",
                    FormattableString.Invariant($"lines[{i}].receiptNo"),
                    "receipt-matching-available",
                    new SuggestedCommand(PurchaseRules.Name<PostPurchaseCreditMemo>(), "Credit the invoice that was matched to the receipt.")));
            }
            else
            {
                CheckLineAccount(c.Lines[i], i, errors);
            }
        }

        if (string.IsNullOrWhiteSpace(c.VendorCreditMemoNo))
        {
            errors.Add(new TypedError(
                PurchaseErrors.CreditMemoVendorCreditMemoNoRequired, "The vendor's credit memo number is required.", "vendorCreditMemoNo", "vendor-credit-memo-no-required"));
        }
        else if (c.VendorCreditMemoNo.Trim().Length > PurchaseRules.MaxVendorNumberLength)
        {
            errors.Add(new TypedError(
                PurchaseErrors.CreditMemoVendorCreditMemoNoTooLong,
                FormattableString.Invariant($"The vendor's credit memo number can have at most {PurchaseRules.MaxVendorNumberLength} characters; it has {c.VendorCreditMemoNo.Trim().Length}."),
                "vendorCreditMemoNo",
                "vendor-credit-memo-no-length"));
        }

        var originalInvoiceNo = string.IsNullOrWhiteSpace(c.OriginalInvoiceNo) ? null : c.OriginalInvoiceNo.Trim();
        if (originalInvoiceNo is { Length: > PurchaseRules.MaxVendorNumberLength })
        {
            errors.Add(new TypedError(
                PurchaseErrors.CreditMemoOriginalInvoiceNoTooLong,
                FormattableString.Invariant($"The original invoice number can have at most {PurchaseRules.MaxVendorNumberLength} characters; it has {originalInvoiceNo.Length}."),
                "originalInvoiceNo",
                "original-invoice-no-length",
                args: ErrorArgs.Of(("max", PurchaseRules.MaxVendorNumberLength.ToString(System.Globalization.CultureInfo.InvariantCulture)))));
        }

        if (c.OriginalInvoiceDate is { } originalDate && originalDate > c.DocumentDate)
        {
            errors.Add(new TypedError(
                PurchaseErrors.CreditMemoOriginalInvoiceAfterCreditMemo,
                FormattableString.Invariant($"The original invoice date {originalDate:yyyy-MM-dd} is after the credit memo's date {c.DocumentDate:yyyy-MM-dd}."),
                "originalInvoiceDate",
                "original-invoice-on-or-before-credit-memo"));
        }

        // Spec slice-4/parties decision 5: a blocked vendor still gets credit memos.
        var vendor = reads.Get<VendorState>(PurchaseStreams.Vendor(company, c.VendorId));
        if (vendor is null)
        {
            errors.Add(PurchaseRules.VendorNotFound(c.VendorId, "vendorId"));
        }

        var currency = ExchangeRates.Lookup(company, c.Currency, c.PostingDate, "currency", reads);
        if (currency.Error is { } currencyError)
        {
            errors.Add(currencyError);
        }

        if (errors.Count > 0)
        {
            return Decision.Refuse(errors);
        }

        var vendorCreditMemoNo = c.VendorCreditMemoNo.Trim();
        if (DuplicateCreditMemo(company, vendor!.VendorId, vendorCreditMemoNo, reads) is { } duplicate)
        {
            errors.Add(new TypedError(
                PurchaseErrors.CreditMemoDuplicateVendorCreditMemo,
                $"Vendor credit memo {vendorCreditMemoNo} of {vendor.Name} is already posted as {duplicate}.",
                "vendorCreditMemoNo",
                "vendor-credit-memo-unique",
                args: ErrorArgs.Of(("vendorNo", vendorCreditMemoNo), ("no", duplicate))));
        }

        var payables = PostingSetup.PayablesAccount(company, vendor.PostingGroup, "vendorId", reads);
        if (payables.Error is { } payablesError)
        {
            errors.Add(payablesError);
        }

        // The credit memo's own dates decide its tax date (its period); the original invoice's date, when given, the rate
        // that was charged (spec open question 3). Asked as a credit memo's lines, so a filed period keeps them (K29, K32).
        var facts = new TaxPointFacts(c.DocumentDate, PostingDate: c.PostingDate);
        var registrations = new List<EmittedEvent>();

        // Lines crediting a return to the vendor match through the receipt-match slot (docs/specs/orders.md S3).
        var accountingCurrency = AccountingCurrency(company, reads);
        var matches = MatchReceipts(vendor.VendorId, c.Lines, currency.Currency, accountingCurrency, currency.Rate, errors, reads, credit: true);
        var lines = CalculateLines(company, vendor, c.Lines, currency.Currency, facts, c.OriginalInvoiceDate, creditMemo: true, errors, registrations, reads, matches);
        if (errors.Count > 0)
        {
            return Decision.Refuse(errors);
        }

        if (lines.All(l => l.Line.Amount == 0m))
        {
            return Decision.Refuse(NothingToPost(CreditMemoLineCodes));
        }

        var accounting = AccountingCurrency(company, reads);
        var series = reads.SeriesFor(new NumberSeriesRequest(
            company,
            PurchaseNumberSeries.CreditMemoKind,
            PurchaseNumberSeries.CreditMemo,
            PurchaseRules.Name<PostStandalonePurchaseCreditMemo>(),
            c.DocumentDate,
            c.PostingDate,
            PurchaseStreams.Party(vendor.VendorId),
            null,
            currency.Currency.Code));
        return Decision.WithNumber(series, no =>
        {
            return Posted(
                () => Build(no.Value, c.PostingDate, currency.Currency, accounting, currency.Rate, payables.Account!, PurchaseStreams.Party(vendor.VendorId), vendor.Name, lines, credit: true),
                posting => CreditMemo(posting),
                CreditMemoLineCodes);

            Decision CreditMemo(Posting posting)
            {
                var posted = new PurchaseCreditMemoPosted(
                    no.Value,
                    null,
                    vendor.VendorId,
                    vendor.Name,
                    vendorCreditMemoNo,
                    c.PostingDate,
                    c.DocumentDate,
                    lines.Min(l => l.TaxDate),
                    currency.Currency.Code,
                    currency.Rate,
                    posting.Net,
                    posting.Tax,
                    posting.Net + posting.Tax,
                    posting.TotalAccounting,
                    payables.Account!,
                    lines.Select(l => l.Line).ToArray(),
                    posting.TaxLines,
                    new PartySnapshot(vendor.Name, vendor.RegistrationNumber, vendor.VatNumber, vendor.Address, vendor.Version, vendor.PostalCode, vendor.City, vendor.CountryCode),
                    vendor.PostingGroup,
                    originalInvoiceNo,
                    c.OriginalInvoiceDate);
                var decision = Decision.Emit(PurchaseStreams.CreditMemo(company, no.Value), posted);
                foreach (var registration in registrations)
                {
                    decision = decision.AndEmit(registration.Stream, registration.Event);
                }

                return decision.AndPost(posting.Entry);
            }
        });
    }

    public static Decision ReverseCreditMemo(ReversePurchaseCreditMemo c, IReadContext reads)
    {
        if (!PurchaseRules.CompanyExists(reads))
        {
            return Decision.Refuse(PurchaseRules.CompanyNotFound());
        }

        var company = reads.Context.Company;
        var stream = IsDocumentNo(c.CreditMemoNo) ? PurchaseStreams.CreditMemo(company, c.CreditMemoNo) : default;
        var state = IsDocumentNo(c.CreditMemoNo) ? reads.Get<PurchaseCreditMemoState>(stream) : null;
        if (state is null)
        {
            return Decision.Refuse(new TypedError(
                PurchaseErrors.CreditMemoNotFound,
                $"No posted purchase credit memo has the number '{c.CreditMemoNo}'.",
                "creditMemoNo",
                "credit-memo-exists",
                args: ErrorArgs.Of(("no", c.CreditMemoNo))));
        }

        var memo = state.CreditMemo;

        // A credit memo of an invoice with lines matched to receipts is reversed: its reversal matches the lines again
        // (docs/specs/orders.md OR75, amending standalone-credit-memos SCM22), and the invoice is no longer credited.
        var matched = memo.Lines.Any(l => l.Receipt is not null);
        if (memo.InvoiceNo is { } invoiceNo && !matched)
        {
            return Decision.Refuse(new TypedError(
                PurchaseErrors.CreditMemoCreditsAnInvoice,
                $"Credit memo {memo.No} credits invoice {invoiceNo}; only a credit memo without an invoice is reversed.",
                "creditMemoNo",
                "standalone-only",
                new SuggestedCommand(PurchaseRules.Name<PostPurchaseInvoice>(), $"If {invoiceNo} was credited by mistake, post the vendor's invoice again.")));
        }

        if (state.ReversedOn is { } reversedOn)
        {
            return Decision.Refuse(new TypedError(
                PurchaseErrors.CreditMemoAlreadyReversed,
                FormattableString.Invariant($"Credit memo {memo.No} was already reversed on {reversedOn:yyyy-MM-dd}."),
                "creditMemoNo",
                "reverse-once"));
        }

        // A marked pair is out of the annex; reversing the memo would leave a live invoice out of it (#194, O2 review M2).
        if (state.InternalCorrection)
        {
            return Decision.Refuse(new TypedError(
                PurchaseErrors.CreditMemoMarkedInternalCorrection,
                $"{memo.No} is marked an internal correction, so it cannot be reversed.",
                "creditMemoNo",
                "reverse-not-internal-correction",
                new SuggestedCommand(PurchaseRules.Name<UnmarkPurchaseInternalCorrection>(), $"Take the internal-correction mark off {memo.No} first."),
                ErrorArgs.Of(("no", memo.No))));
        }

        // The reversal makes the invoice live again, so the vendor's invoice number must still be free (#194, O2 review M1).
        if (memo.InvoiceNo is { } creditedNo
            && reads.Get<PurchaseInvoiceState>(PurchaseStreams.Invoice(company, creditedNo))?.Invoice is { } credited
            && DuplicateInvoice(company, credited.VendorId, credited.VendorInvoiceNo, reads) is { } duplicate)
        {
            return Decision.Refuse(new TypedError(
                PurchaseErrors.InvoiceDuplicateVendorInvoice,
                $"Invoice {creditedNo} is the vendor's invoice {credited.VendorInvoiceNo.Trim()}, which {duplicate} now holds; the credit memo cannot be reversed.",
                "creditMemoNo",
                "vendor-invoice-unique",
                new SuggestedCommand(PurchaseRules.Name<PostPurchaseCreditMemo>(), $"If {duplicate} is wrong, credit it first."),
                ErrorArgs.Of(("vendorNo", credited.VendorInvoiceNo.Trim()), ("no", duplicate))));
        }

        if (c.PostingDate < memo.PostingDate)
        {
            return Decision.Refuse(new TypedError(
                PurchaseErrors.CreditMemoReverseBeforeCreditMemo,
                FormattableString.Invariant($"The reversal cannot be dated before the credit memo ({memo.PostingDate:yyyy-MM-dd})."),
                "postingDate",
                "reverse-on-or-after-credit-memo"));
        }

        var accounting = AccountingCurrency(company, reads);
        var currency = DocumentCurrency(company, memo.Currency, accounting, reads)
            ?? throw new InvalidOperationException($"Currency {memo.Currency} of credit memo {memo.No} no longer exists; currencies are never deleted.");

        // The credit memo's lines as it posted them: its rates, tax amounts, treatments and accounts; grouped as on the
        // credit memo, so the reversal is its entry negated line by line.
        var lines = memo.Lines.Select(line =>
        {
            // A credit memo of an invoice keeps the invoice's lines (and their tax dates) and has tax lines on its own tax
            // dates; the reversal reports on its own date anyway, so the line's category and rate find its tax line.
            var tax = memo.TaxLines.FirstOrDefault(t => t.Category == line.TaxCategory && t.Rate == line.TaxRate && t.TaxDate == line.TaxDate)
                ?? memo.TaxLines.FirstOrDefault(t => memo.InvoiceNo is not null && t.Category == line.TaxCategory && t.Rate == line.TaxRate)
                ?? throw new InvalidOperationException($"Credit memo {memo.No} line {line.LineNo} has no tax line; every posted line belongs to one.");
            var categoryName = reads.Use<TaxCategoryState, string?>(FinanceStreams.TaxCategory(company, line.TaxCategory), s => s?.Name) ?? line.TaxCategory;
            return new CalculatedLine(
                line,
                line.ChargedTax + line.SelfAssessedTax,
                line.TaxDate,
                tax.Treatment,
                tax.RateValidFrom,
                tax.DeductibleAccount,
                tax.ReverseChargeAccount,
                categoryName,
                PostingSetup.AccountName(company, line.Account, reads),
                PriceDifferenceName(company, line, reads));
        }).ToList();

        return Posted(
            () => Build(memo.No, c.PostingDate, currency, accounting, memo.ExchangeRate, memo.PayablesAccount, PurchaseStreams.Party(memo.VendorId), memo.VendorName, lines, credit: false, reversalTaxDate: c.PostingDate),
            posting =>
            {
                var decision = Decision
                .Emit(stream, new PurchaseCreditMemoReversed(
                    memo.No,
                    memo.VendorId,
                    memo.VendorName,
                    memo.VendorCreditMemoNo,
                    c.PostingDate,
                    memo.DocumentDate,
                    c.PostingDate,
                    memo.Currency,
                    memo.ExchangeRate,
                    memo.Net,
                    memo.Tax,
                    memo.Total,
                    posting.TotalAccounting,
                    memo.PayablesAccount,
                    memo.Lines,
                    posting.TaxLines,
                    memo.Vendor,
                    memo.PostingGroup));
                if (memo.InvoiceNo is { } credited)
                {
                    decision = decision.AndEmit(PurchaseStreams.Invoice(company, credited), new PurchaseInvoiceCreditReversed(credited, memo.No));
                }

                return decision.AndPost(posting.Entry);
            },
            CreditMemoLineCodes);
    }
}
