using System.Globalization;
using NewDay.Kernel;
using NewDay.Modules.Finance;
using NewDay.Modules.Payments;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Sales;

namespace NewDay.Modules.Banking;

/// <summary>One line of a bank posting's journal entry as the posting stored it, so its reversal negates exactly these lines.</summary>
/// <param name="Account">The G/L account.</param>
/// <param name="Amount">The amount in the accounting currency, debit positive.</param>
/// <param name="SourceAmount">The amount in the entry's currency when it is not the accounting currency; null otherwise.</param>
/// <param name="Dimensions">The line's dimensions.</param>
/// <param name="Description">The line's text.</param>
public sealed record BankPostingJournalLine(string Account, decimal Amount, decimal? SourceAmount, Dimensions Dimensions, [AgentVisible(TrustReasons.CompanyText)] string? Description);

/// <summary>
/// The journal entry a bank posting posted (record <see cref="BankStreams.Posting"/>, saved once with the posting): what
/// <c>bank-entry.reverse-posting</c> negates, whatever account names, dimension values or tax categories say since.
/// </summary>
/// <param name="EntryId">The bank entry.</param>
/// <param name="PostingDate">The posting's date (the entry's booking date).</param>
/// <param name="Currency">The entry's currency (the source amounts' currency).</param>
/// <param name="Lines">The lines, in the entry's order.</param>
/// <param name="TaxLines">The posting's tax lines, which the reversal repeats on its own date.</param>
/// <param name="ExchangeRate">The posting's exchange rate; 1 in the base currency.</param>
/// <param name="PostedLines">The posting's lines as its event carries them.</param>
/// <param name="VendorId">The posting's vendor, or null.</param>
/// <param name="Vendor">The posting's vendor snapshot, or null.</param>
/// <param name="VendorVatTreatment">The posting's vendor VAT treatment, or null.</param>
/// <param name="VendorDocumentNo">The posting's vendor document number, or null.</param>
[Label("en", "Posted bank entry"), Label("et", "Kirjendatud pangakanne")]
public sealed record BankPostingJournal(
    Guid EntryId,
    DateOnly PostingDate,
    string Currency,
    IReadOnlyList<BankPostingJournalLine> Lines,
    IReadOnlyList<PostedBankEntryTaxLine> TaxLines,
    decimal ExchangeRate = 1m,
    IReadOnlyList<PostedBankEntryLine>? PostedLines = null,
    Guid? VendorId = null,
    [PersonalData("vendor", nameof(VendorId), Document = true)] PartySnapshot? Vendor = null,
    PartyVatTreatment? VendorVatTreatment = null,
    string? VendorDocumentNo = null);

/// <summary>
/// The codes of a company's customer posting groups, vendor posting groups or tax categories, in creation order
/// (synchronous projections of their creation events): what lets <c>bank-entry.post-to-account</c> read the setup as it is
/// (each code's current state) to refuse receivables, payables and VAT accounts (spec bank-web BW10).
/// </summary>
/// <param name="Codes">The codes.</param>
public sealed record BankSetupCodes(IReadOnlyList<string> Codes);

/// <summary>
/// The handlers of <c>bank-entry.post-to-account</c>, <c>bank-entry.reverse-posting</c> and
/// <c>bank-entry.reject-proposal</c> (spec docs/specs/bank-web.md §1–§3). Pure: the command and what it reads in, a
/// decision out. A posting draws its number from <see cref="BankNumberSeries.Posting"/> and posts one journal entry on the
/// entry's booking date; VAT follows the purchase rules through the tax engine.
/// </summary>
internal static class BankPostingHandlers
{
    /// <summary>Line amounts stay below this, like payment amounts.</summary>
    private const decimal MaxAmount = 1_000_000_000_000m;

    /// <summary>The longest line description, like other ledger texts.</summary>
    internal const int MaxDescriptionLength = 200;

    /// <summary>The longest vendor document number (an invoice or receipt number).</summary>
    internal const int MaxVendorDocumentNoLength = 50;

    /// <summary>One checked command line with its VAT, signed like the entry.</summary>
    private sealed record CheckedLine(
        string Account,
        decimal Amount,
        decimal Net,
        decimal Tax,
        string? TaxCategory,
        TaxTreatment? Treatment,
        decimal Rate,
        string? CategoryName,
        string? DeductibleAccount,
        string? ReverseChargeAccount,
        string? Description,
        IReadOnlyList<DimensionValueRef>? DimensionValues,
        Dimensions Dimensions,
        string AccountName);

    public static Decision Post(PostBankEntryToAccount c, IReadContext reads)
    {
        var company = BankRules.Company(reads);
        if (company is null)
        {
            return Decision.Refuse(BankRules.CompanyNotFound());
        }

        var companyId = reads.Context.Company;
        var state = reads.Get<BankEntryState>(BankStreams.Entry(companyId, c.EntryId));
        if (state is null)
        {
            return Decision.Refuse(EntryNotFound(c.EntryId));
        }

        if (state.Status != BankEntryStatus.Open)
        {
            return Decision.Refuse(EntryNotOpen(state, "entryId"));
        }

        var entry = state.Entry;
        var errors = new List<TypedError>();
        var account = BankRules.Account(entry.BankAccount, reads);
        if (account is null)
        {
            return Decision.Refuse(BankRules.AccountNotFound(entry.BankAccount, "entryId"));
        }

        if (account.Blocked)
        {
            errors.Add(BankRules.AccountBlocked(account.Code, "entryId"));
        }

        var currency = ExchangeRates.Lookup(companyId, entry.Currency, entry.BookingDate, "entryId", reads);
        if (currency.Error is { } currencyError)
        {
            errors.Add(currencyError);
        }

        if (!string.IsNullOrWhiteSpace(c.Currency) && !string.Equals(c.Currency.Trim(), entry.Currency, StringComparison.OrdinalIgnoreCase))
        {
            errors.Add(new TypedError(
                BankErrors.EntryCurrencyMismatch,
                $"The lines are in {c.Currency.Trim()}; the bank entry is in {entry.Currency}.",
                "currency",
                "posting-in-entry-currency",
                args: ErrorArgs.Of(("currency", entry.Currency))));
        }

        var vendorDocumentNo = string.IsNullOrWhiteSpace(c.VendorDocumentNo) ? null : c.VendorDocumentNo.Trim();
        if (vendorDocumentNo is { Length: > MaxVendorDocumentNoLength })
        {
            errors.Add(new TypedError(
                BankErrors.EntryVendorDocumentNoTooLong,
                FormattableString.Invariant($"The vendor document number has at most {MaxVendorDocumentNoLength} characters; it has {vendorDocumentNo.Length}."),
                "vendorDocumentNo",
                "posting-vendor-document-no-length",
                args: ErrorArgs.Of(("max", MaxVendorDocumentNoLength.ToString(CultureInfo.InvariantCulture)))));
        }

        var (party, vendor) = Party(c, errors, reads);
        var lines = c.Lines ?? [];
        if (lines.Count == 0)
        {
            errors.Add(new TypedError(BankErrors.EntryNoLines, "Give at least one line to post the bank entry to.", "lines", "posting-has-lines"));
            return Decision.Refuse(errors);
        }

        var decimals = currency.Found ? currency.Currency.Decimals : company.Value.Decimals;
        var amounts = Amounts(lines, entry.Amount, decimals, errors);
        var controls = ControlAccounts(entry.Amount > 0m, reads);
        var registrations = new List<EmittedEvent>();
        var checkedLines = new List<CheckedLine>();
        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            if (line is null)
            {
                continue;
            }

            var at = string.Create(CultureInfo.InvariantCulture, $"lines[{i}]");
            var accountNo = line.Account ?? "";
            var lineErrors = new List<TypedError>();
            if (accountNo == account.GlAccount)
            {
                // The line would cancel the bank line and clear the entry without booking anything (spec bank-web BW10a);
                // another bank account's G/L account is a transfer and stays allowed.
                lineErrors.Add(new TypedError(
                    BankErrors.EntryOwnBankAccount,
                    $"Account {accountNo} is bank account {account.Code}'s own G/L account; post the entry to the account the money was for.",
                    at + ".account",
                    "posting-not-own-bank-account",
                    args: ErrorArgs.Of(("account", accountNo))));
            }
            else if (controls.TryGetValue(accountNo, out var control))
            {
                lineErrors.Add(new TypedError(
                    BankErrors.EntryControlAccount,
                    $"Account {accountNo} is a {control.Kind} account of the setup; only documents and payments post to it.",
                    at + ".account",
                    "posting-no-control-account",
                    control.Suggestion is { } suggested ? new SuggestedCommand(suggested, control.Hint) : null,
                    ErrorArgs.Of(("account", accountNo))));
            }
            else if (PostingSetup.DirectPostingAccount(companyId, accountNo, at + ".account", reads).Error is { } accountError)
            {
                lineErrors.Add(accountError);
            }

            if (line.Description is { } text && text.Trim().Length > MaxDescriptionLength)
            {
                lineErrors.Add(new TypedError(
                    BankErrors.EntryDescriptionTooLong,
                    FormattableString.Invariant($"A line's description has at most {MaxDescriptionLength} characters; it has {text.Trim().Length}."),
                    at + ".description",
                    "posting-description-length",
                    args: ErrorArgs.Of(("max", MaxDescriptionLength.ToString(CultureInfo.InvariantCulture)))));
            }

            Dimensions dimensions = Dimensions.None;
            if (line.Dimensions is { Count: > 0 } values)
            {
                var resolved = DimensionSets.Resolve(companyId, values, at + ".dimensions", reads);
                lineErrors.AddRange(resolved.Errors);
                dimensions = resolved.Dimensions ?? Dimensions.None;
                if (resolved.Registration is { } registration && registrations.All(r => r.Stream != registration.Stream))
                {
                    registrations.Add(registration);
                }
            }

            var amount = amounts[i];
            var tax = 0m;
            var net = amount ?? 0m;
            TaxTreatment? treatment = null;
            var rate = 0m;
            string? categoryName = null;
            string? deductible = null;
            string? reverseCharge = null;
            string? category = string.IsNullOrWhiteSpace(line.TaxCategory) ? null : line.TaxCategory.Trim();

            // The tax direction is always purchase: money out is VAT to deduct, money in with a category is a purchase
            // refund that reduces it (spec bank-web model, BW79a). Sales never post through the bank; they are invoices.
            if (category is not null && currency.Found)
            {
                var calculation = TaxEngine.Calculate(
                    new TaxLineRequest(
                        companyId,
                        category,
                        TaxDirection.Purchase,
                        Math.Abs(amount ?? 0m),
                        currency.Currency,
                        new TaxPointFacts(entry.BookingDate, entry.BookingDate, entry.BookingDate, PostingDate: entry.BookingDate),
                        at + ".taxCategory",
                        entry.BookingDate),
                    reads);
                lineErrors.AddRange(calculation.Errors);
                if (calculation.Calculation is { } calc)
                {
                    var categoryState = reads.Get<TaxCategoryState>(FinanceStreams.TaxCategory(companyId, calc.Category))!;
                    category = calc.Category;
                    categoryName = categoryState.Name;
                    treatment = calc.Treatment;
                    var sign = Math.Sign(amount ?? 0m);
                    var magnitude = Math.Abs(amount ?? 0m);
                    switch (calc.Treatment)
                    {
                        case TaxTreatment.Normal:
                            rate = calc.Rate;
                            tax = sign * decimal.Round(magnitude * rate / (100m + rate), decimals, MidpointRounding.AwayFromZero);
                            net = (amount ?? 0m) - tax;
                            deductible = categoryState.DeductibleAccount;
                            break;
                        case TaxTreatment.ReverseCharge:
                            rate = calc.Rate;
                            tax = sign * decimal.Round(magnitude * rate / 100m, decimals, MidpointRounding.AwayFromZero);
                            deductible = categoryState.DeductibleAccount;
                            reverseCharge = categoryState.ReverseChargePayableAccount;
                            break;
                    }
                }
            }

            errors.AddRange(lineErrors);
            if (lineErrors.Count == 0 && amount is { } given)
            {
                checkedLines.Add(new CheckedLine(
                    accountNo,
                    given,
                    net,
                    tax,
                    category,
                    treatment,
                    rate,
                    categoryName,
                    deductible,
                    reverseCharge,
                    string.IsNullOrWhiteSpace(line.Description) ? null : line.Description.Trim(),
                    line.Dimensions is { Count: > 0 } ? line.Dimensions : null,
                    dimensions,
                    PostingSetup.AccountName(companyId, accountNo, reads)));
            }
        }

        if (errors.Count > 0)
        {
            return Decision.Refuse(errors);
        }

        var accounting = new Currency(company.Value.BaseCurrency, company.Value.Decimals);
        var series = reads.SeriesFor(new NumberSeriesRequest(
            companyId,
            BankNumberSeries.PostingKind,
            BankNumberSeries.Posting,
            BankRules.Name<PostBankEntryToAccount>(),
            entry.BookingDate,
            entry.BookingDate,
            null,
            null,
            currency.Currency.Code));
        return Decision.WithNumber(series, no =>
        {
            var (journal, taxLines, stored) = Build(no.Value, entry, account.GlAccount, accounting, currency.Currency, currency.Rate, checkedLines);
            var posted = new BankEntryPostedToAccount(
                entry.EntryId,
                no.Value,
                entry.BookingDate,
                entry.BankAccount,
                account.GlAccount,
                entry.Amount,
                entry.Currency,
                currency.Rate,
                party,
                [.. checkedLines.Select(l => new PostedBankEntryLine(l.Account, l.Amount, l.Net, l.Tax, l.TaxCategory, l.Rate, l.Description, l.DimensionValues))],
                taxLines,
                vendor?.VendorId,
                vendor is null ? null : new PartySnapshot(vendor.Name, vendor.RegistrationNumber, vendor.VatNumber, vendor.Address, vendor.Version, vendor.PostalCode, vendor.City, vendor.CountryCode),
                vendor?.VatTreatment,
                vendorDocumentNo);
            var decision = Decision.Emit(BankStreams.Entry(companyId, entry.EntryId), posted);
            decision = registrations.Aggregate(decision, (d, r) => d.AndEmit(r.Stream, r.Event));
            return decision
                .AndSave(
                    BankStreams.Posting(companyId, no.Value),
                    stored with
                    {
                        ExchangeRate = posted.ExchangeRate,
                        PostedLines = posted.Lines,
                        VendorId = posted.VendorId,
                        Vendor = posted.Vendor,
                        VendorVatTreatment = posted.VendorVatTreatment,
                        VendorDocumentNo = posted.VendorDocumentNo,
                    })
                .AndPost(journal);
        });
    }

    public static Decision Reverse(ReverseBankEntryPosting c, IReadContext reads)
    {
        var company = BankRules.Company(reads);
        if (company is null)
        {
            return Decision.Refuse(BankRules.CompanyNotFound());
        }

        var companyId = reads.Context.Company;
        var state = reads.Get<BankEntryState>(BankStreams.Entry(companyId, c.EntryId));
        if (state is null)
        {
            return Decision.Refuse(EntryNotFound(c.EntryId));
        }

        if (state is not { Status: BankEntryStatus.Posted, PostingNo: { } postingNo })
        {
            return Decision.Refuse(new TypedError(
                BankErrors.EntryNotPosted,
                $"Bank entry {c.EntryId:D} is not posted to an account.",
                "entryId",
                "entry-posted"));
        }

        var posted = reads.Get<BankPostingJournal>(BankStreams.Posting(companyId, postingNo))
            ?? throw new InvalidOperationException($"Bank posting {postingNo} has no stored journal; every posting saves one.");
        if (c.PostingDate < posted.PostingDate)
        {
            return Decision.Refuse(new TypedError(
                BankErrors.EntryReversalBeforePosting,
                FormattableString.Invariant($"The reversal cannot be dated before the posting ({posted.PostingDate:yyyy-MM-dd})."),
                "postingDate",
                "reverse-on-or-after-posting"));
        }

        var decimals = BankRules.Decimals(posted.Currency, company.Value, reads) ?? company.Value.Decimals;
        var accounting = new Currency(company.Value.BaseCurrency, company.Value.Decimals);
        var source = new Currency(posted.Currency, decimals);
        var lines = posted.Lines.Select(l => new JournalLine(
            l.Account,
            new Money(-l.Amount, accounting),
            l.Dimensions,
            SourceAmount: l.SourceAmount is { } s ? new Money(-s, source) : null,
            Description: l.Description));
        return Decision
            .Emit(BankStreams.Entry(companyId, c.EntryId), new BankEntryPostingReversed(
                c.EntryId,
                postingNo,
                c.PostingDate,
                [.. posted.TaxLines.Select(t => t with { TaxDate = c.PostingDate })],
                posted.ExchangeRate,
                posted.PostedLines,
                posted.VendorId,
                posted.Vendor,
                posted.VendorVatTreatment,
                posted.VendorDocumentNo))
            .AndPost(new JournalEntry(c.PostingDate, lines, postingNo, postingNo));
    }

    public static Decision RejectProposal(RejectBankEntryProposal c, IReadContext reads)
    {
        if (BankRules.Company(reads) is null)
        {
            return Decision.Refuse(BankRules.CompanyNotFound());
        }

        var companyId = reads.Context.Company;
        var state = reads.Get<BankEntryState>(BankStreams.Entry(companyId, c.EntryId));
        if (state is null)
        {
            return Decision.Refuse(EntryNotFound(c.EntryId));
        }

        if (state.Status != BankEntryStatus.Open)
        {
            return Decision.Refuse(EntryNotOpen(state, "entryId"));
        }

        if (BankEntries.ProposalOf(state) is not { } proposal || state.ProposalRejected)
        {
            return Decision.Refuse(new TypedError(BankErrors.EntryNoProposal, $"Bank entry {c.EntryId:D} has no proposal to reject.", "entryId", "entry-has-proposal"));
        }

        var reason = string.IsNullOrWhiteSpace(c.Reason) ? null : c.Reason.Trim();
        return Decision.Emit(BankStreams.Entry(companyId, c.EntryId), new BankEntryProposalRejected(c.EntryId, proposal.Rule, reason));
    }

    /// <summary>The refusal for an unknown entry.</summary>
    internal static TypedError EntryNotFound(Guid entryId, string field = "entryId") =>
        new(BankErrors.EntryNotFound, $"No bank entry has the id {entryId:D}.", field, "entry-exists");

    /// <summary>The refusal for an entry that is not open: matched, posted, a duplicate or void.</summary>
    internal static TypedError EntryNotOpen(BankEntryState entry, string field) => new(
        BankErrors.EntryNotOpen,
        entry.Status switch
        {
            BankEntryStatus.Matched => $"Bank entry {entry.Entry.EntryId:D} is already matched to {entry.PaymentNo}.",
            BankEntryStatus.Posted => $"Bank entry {entry.Entry.EntryId:D} is already posted to an account as {entry.PostingNo}.",
            BankEntryStatus.Duplicate => $"Bank entry {entry.Entry.EntryId:D} repeats an entry already imported ({entry.Entry.DuplicateOf:D}); it is never matched.",
            _ => $"Bank entry {entry.Entry.EntryId:D} belongs to a voided statement.",
        },
        field,
        "entry-open",
        entry.Status switch
        {
            BankEntryStatus.Matched => new SuggestedCommand(BankRules.Name<UnmatchBankEntry>(), "Unmatch the entry first if it was matched wrongly."),
            BankEntryStatus.Posted => new SuggestedCommand(BankRules.Name<ReverseBankEntryPosting>(), "Reverse the posting first if it was posted wrongly."),
            _ => null,
        });

    /// <summary>
    /// The party the command names: a customer or a vendor that exists, or null; errors for both or an unknown one. A
    /// vendor comes with its record as the posting reads it (a version read), whose VAT treatment, registration and VAT
    /// numbers the event keeps for the VAT return (spec bank-web BW79).
    /// </summary>
    private static (PartyRef? Party, VendorState? Vendor) Party(PostBankEntryToAccount c, List<TypedError> errors, IReadContext reads)
    {
        if (c.CustomerId is not null && c.VendorId is not null)
        {
            errors.Add(new TypedError(BankErrors.EntryOneParty, "Name either a customer or a vendor, not both.", "customerId", "posting-one-party"));
            return (null, null);
        }

        var company = reads.Context.Company;
        if (c.CustomerId is { } customerId)
        {
            if (!reads.Use<CustomerState, bool>(SalesStreams.Customer(company, customerId), s => s is not null))
            {
                errors.Add(new TypedError(SalesErrors.CustomerNotFound, $"No customer has the id {customerId:D}.", "customerId", "customer-exists"));
                return (null, null);
            }

            return (SalesStreams.Party(customerId), null);
        }

        if (c.VendorId is { } vendorId)
        {
            if (reads.Get<VendorState>(PurchaseStreams.Vendor(company, vendorId)) is not { } vendor)
            {
                errors.Add(new TypedError(PurchaseErrors.VendorNotFound, $"No vendor has the id {vendorId:D}.", "vendorId", "vendor-exists"));
                return (null, null);
            }

            return (PurchaseStreams.Party(vendorId), vendor);
        }

        return (null, null);
    }

    /// <summary>
    /// Each line's amount, signed like the entry: the entry's amount for a single line without one; refusals for a missing
    /// amount among several lines, a zero amount or one with more decimals than the currency; and, when every amount is
    /// valid, for lines that do not sum to the entry.
    /// </summary>
    private static decimal?[] Amounts(IReadOnlyList<BankEntryPostingLine> lines, decimal entryAmount, int decimals, List<TypedError> errors)
    {
        var amounts = new decimal?[lines.Count];
        var valid = true;
        for (var i = 0; i < lines.Count; i++)
        {
            var at = string.Create(CultureInfo.InvariantCulture, $"lines[{i}].amount");
            var given = lines[i]?.Amount;
            if (given is null)
            {
                if (lines.Count == 1 && lines[i] is not null)
                {
                    amounts[i] = entryAmount;
                    continue;
                }

                errors.Add(new TypedError(BankErrors.EntryLineAmountRequired, "With several lines every line needs an amount.", at, "posting-line-amount-required"));
                valid = false;
                continue;
            }

            if (given.Value == 0m || Math.Abs(given.Value) >= MaxAmount || decimal.Round(given.Value, decimals) != given.Value)
            {
                errors.Add(new TypedError(
                    BankErrors.EntryLineAmountInvalid,
                    FormattableString.Invariant($"A line's amount must not be zero, must be below {MaxAmount} and have at most {decimals} decimals; got {given.Value}."),
                    at,
                    "posting-line-amount-valid"));
                valid = false;
                continue;
            }

            amounts[i] = given.Value;
        }

        if (valid && amounts.Sum(a => a ?? 0m) is var actual && actual != entryAmount)
        {
            errors.Add(new TypedError(
                BankErrors.EntrySplitUnbalanced,
                $"The lines add up to {Text(actual, decimals)}; the bank entry is {Text(entryAmount, decimals)}.",
                "lines",
                "posting-lines-sum-to-entry",
                args: ErrorArgs.Of(("expected", Text(entryAmount, decimals)), ("actual", Text(actual, decimals)))));
        }

        return amounts;
    }

    /// <summary>What kind of control account an account is, and the command that posts to it instead.</summary>
    private sealed record ControlUse(string Kind, string? Suggestion, string Hint);

    /// <summary>
    /// The receivables accounts of the customer posting groups, the payables accounts of the vendor posting groups and the
    /// VAT accounts of the tax categories, as the setup is now (spec bank-web BW10, as month-end G7/G8): each group or
    /// category the company created, read by its code. The command suggested instead follows the entry's sign (refunds
    /// RF48): money in on receivables is a payment received, money out on receivables a refund to a customer; money in on
    /// payables a refund from a vendor, money out on payables a payment made.
    /// </summary>
    private static Dictionary<string, ControlUse> ControlAccounts(bool moneyIn, IReadContext reads)
    {
        var company = reads.Context.Company;
        var controls = new Dictionary<string, ControlUse>(StringComparer.Ordinal);
        var received = moneyIn
            ? new ControlUse("receivables", BankRules.Name<RecordReceivedPayment>(), "Record the money as a payment received from the customer.")
            : new ControlUse("receivables", BankRules.Name<RecordCustomerRefund>(), "Record the money as a refund to the customer.");
        var made = moneyIn
            ? new ControlUse("payables", BankRules.Name<RecordVendorRefund>(), "Record the money as a refund from the vendor.")
            : new ControlUse("payables", BankRules.Name<RecordMadePayment>(), "Record the money as a payment made to the vendor.");
        var vat = new ControlUse("VAT", null, "Give the line a tax category instead.");
        foreach (var code in reads.Get<BankSetupCodes>(BankStreams.SetupCodes(BankStreams.CustomerGroupCodesCategory, company))?.Codes ?? [])
        {
            if (reads.Use<CustomerPostingGroupState, string?>(FinanceStreams.CustomerPostingGroup(company, code), s => s?.ReceivablesAccount) is { } receivables)
            {
                controls.TryAdd(receivables, received);
            }
        }

        foreach (var code in reads.Get<BankSetupCodes>(BankStreams.SetupCodes(BankStreams.VendorGroupCodesCategory, company))?.Codes ?? [])
        {
            if (reads.Use<VendorPostingGroupState, string?>(FinanceStreams.VendorPostingGroup(company, code), s => s?.PayablesAccount) is { } payables)
            {
                controls.TryAdd(payables, made);
            }
        }

        foreach (var code in reads.Get<BankSetupCodes>(BankStreams.SetupCodes(BankStreams.TaxCategoryCodesCategory, company))?.Codes ?? [])
        {
            var accounts = reads.Use<TaxCategoryState, (string? Payable, string? Deductible, string? ReverseCharge)>(
                FinanceStreams.TaxCategory(company, code),
                s => (s?.PayableAccount, s?.DeductibleAccount, s?.ReverseChargePayableAccount));
            foreach (var vatAccount in new[] { accounts.Payable, accounts.Deductible, accounts.ReverseCharge }.OfType<string>())
            {
                controls.TryAdd(vatAccount, vat);
            }
        }

        return controls;
    }

    /// <summary>
    /// The posting's journal entry, its tax lines and what the reversal keeps: the bank's G/L account with the entry's
    /// amount, each command line's account with its net negated, then the VAT per category and rate in order of first
    /// appearance (deductible, and the self-assessed account for reverse charge). In a foreign currency each line is
    /// converted on its own and the rounding cent goes to the first largest contra line, so the entry balances.
    /// </summary>
    private static (JournalEntry Entry, IReadOnlyList<PostedBankEntryTaxLine> TaxLines, BankPostingJournal Stored) Build(
        string no, BankEntryImported entry, string glAccount, Currency accounting, Currency currency, decimal rate, IReadOnlyList<CheckedLine> lines)
    {
        var foreign = currency != accounting;
        decimal Accounting(decimal amount) => foreign ? decimal.Round(amount * rate, accounting.Decimals, MidpointRounding.AwayFromZero) : amount;

        var bank = new BankPostingJournalLine(glAccount, Accounting(entry.Amount), foreign ? entry.Amount : null, Dimensions.None, no);
        var contras = lines.Select(l => new BankPostingJournalLine(
            l.Account,
            Accounting(-l.Net),
            foreign ? -l.Net : null,
            l.Dimensions,
            l.Description ?? $"{no} {l.AccountName}")).ToList();

        // The VAT lines per category and rate, in order of first appearance.
        var groups = lines
            .Select((l, i) => (Line: l, Index: i))
            .Where(x => x.Line.TaxCategory is not null)
            .GroupBy(x => (x.Line.TaxCategory, x.Line.Rate))
            .ToArray();
        var vatLines = new List<BankPostingJournalLine>();
        var taxAccountings = new List<decimal>();
        foreach (var group in groups)
        {
            var first = group.First().Line;
            var tax = -group.Sum(x => x.Line.Tax);
            var taxAccounting = Accounting(tax);
            taxAccountings.Add(taxAccounting);
            var books = first.Treatment is TaxTreatment.Normal or TaxTreatment.ReverseCharge;
            var text = string.Create(CultureInfo.InvariantCulture, $"{no} {first.CategoryName} {group.Key.Rate:0.####}%");
            if (books && taxAccounting != 0m && first.DeductibleAccount is { } deductible)
            {
                vatLines.Add(new BankPostingJournalLine(deductible, taxAccounting, foreign ? tax : null, Dimensions.None, text));
            }

            if (books && taxAccounting != 0m && first.ReverseChargeAccount is { } selfAssessed)
            {
                vatLines.Add(new BankPostingJournalLine(selfAssessed, -taxAccounting, foreign ? -tax : null, Dimensions.None, text));
            }
        }

        // The cent that converting each line on its own leaves goes to the contra line with the largest absolute amount in
        // the entry's currency, the first of them on a tie (spec bank-web model "Foreign currency").
        var difference = -(bank.Amount + contras.Sum(l => l.Amount) + vatLines.Sum(l => l.Amount));
        if (difference != 0m && contras.Count > 0)
        {
            var largest = 0;
            for (var i = 1; i < contras.Count; i++)
            {
                if (Math.Abs(lines[i].Net) > Math.Abs(lines[largest].Net))
                {
                    largest = i;
                }
            }

            contras[largest] = contras[largest] with { Amount = contras[largest].Amount + difference };
        }

        // A tax line's accounting base is what the G/L holds on its contra lines (their converted nets after the cent), so
        // the return's base equals the ledger, never a separately rounded base × rate.
        var taxLines = new List<PostedBankEntryTaxLine>();
        for (var g = 0; g < groups.Length; g++)
        {
            var group = groups[g];
            var first = group.First().Line;
            var books = first.Treatment is TaxTreatment.Normal or TaxTreatment.ReverseCharge;
            taxLines.Add(new PostedBankEntryTaxLine(
                group.Key.TaxCategory!,
                first.Treatment ?? TaxTreatment.Exempt,
                group.Key.Rate,
                entry.BookingDate,
                -group.Sum(x => x.Line.Net),
                -group.Sum(x => x.Line.Tax),
                group.Sum(x => contras[x.Index].Amount),
                taxAccountings[g],
                books ? first.DeductibleAccount : null,
                books && first.Treatment == TaxTreatment.ReverseCharge ? first.ReverseChargeAccount : null));
        }

        var stored = new BankPostingJournal(entry.EntryId, entry.BookingDate, entry.Currency, [bank, .. contras.Where(l => l.Amount != 0m), .. vatLines], taxLines);
        var journal = new JournalEntry(
            entry.BookingDate,
            stored.Lines.Select(l => new JournalLine(
                l.Account,
                new Money(l.Amount, accounting),
                l.Dimensions,
                SourceAmount: l.SourceAmount is { } s ? new Money(s, currency) : null,
                Description: l.Description)),
            no,
            no);
        return (journal, taxLines, stored);
    }

    private static string Text(decimal amount, int decimals) =>
        amount.ToString("F" + decimals.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
}
