using System.Globalization;
using NewDay.Kernel;
using NewDay.Modules.Payments;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Sales;

namespace NewDay.Modules.Banking;

// Bank entry rules (docs/specs/bank-entry-rules.md, #549, ADR 0041): the decision rule bank.entry-proposal, its records,
// the gatherer that turns today's lookups into the request, the built-in rule, the slot's check and the state check.

/// <summary>Where a reference candidate of a bank entry came from.</summary>
public enum BankReferenceSource
{
    /// <summary>The entry's structured reference.</summary>
    Structured,

    /// <summary>A token of the remittance text that passes the check digits of RF or of the company's scheme.</summary>
    Remittance,
}

/// <summary>
/// The request of <c>bank.entry-proposal</c>: one open, non-duplicate bank entry being imported, with the facts of its
/// direction gathered by <see cref="BankProposalFacts.Gather"/>. Typed fields only: never the counterparty name or the
/// remittance text (decision 3).
/// </summary>
/// <param name="Company">The company.</param>
/// <param name="EntryId">The entry.</param>
/// <param name="BankAccount">The bank account's code.</param>
/// <param name="GlAccount">Its G/L account.</param>
/// <param name="BookingDate">The booking date.</param>
/// <param name="ValueDate">The value date, or null.</param>
/// <param name="Amount">Signed: positive for money in, negative for money out; never 0.</param>
/// <param name="Currency">The entry's currency (the bank account's).</param>
/// <param name="AmountDecimals">The currency's precision.</param>
/// <param name="BankReference">The bank's own reference of the line, or null.</param>
/// <param name="EndToEndId">The end-to-end id, or null.</param>
/// <param name="CounterpartyIban">The counterparty IBAN (compact, upper case), or null.</param>
/// <param name="Reference">The structured reference as stored on the entry, or null.</param>
/// <param name="References">Money in: the structured reference first, then the valid remittance tokens in text order; else empty.</param>
/// <param name="EndToEndPayment">Money out: the payment the end-to-end id names, or null.</param>
/// <param name="IbanVendors">Money out: the vendors with the counterparty IBAN in effect, by vendor id; else empty.</param>
[ContractName("bank.entry-proposal-request")]
public sealed record BankEntryProposalRequest(
    CompanyId Company,
    Guid EntryId,
    string BankAccount,
    string GlAccount,
    DateOnly BookingDate,
    DateOnly? ValueDate,
    decimal Amount,
    string Currency,
    int AmountDecimals,
    string? BankReference,
    string? EndToEndId,
    string? CounterpartyIban,
    string? Reference,
    IReadOnlyList<BankReferenceCandidate> References,
    BankPaymentCandidate? EndToEndPayment,
    IReadOnlyList<BankVendorCandidate> IbanVendors) : IRuleRequest;

/// <summary>A reference and the open items issued with it.</summary>
/// <param name="Reference">The reference.</param>
/// <param name="Source">Structured or a remittance token.</param>
/// <param name="Items">The open items (existing, not reversed, something open), in opening order.</param>
public sealed record BankReferenceCandidate(string Reference, BankReferenceSource Source, IReadOnlyList<BankOpenItemCandidate> Items);

/// <summary>An open item as a provider sees it: its party as a reference, never a name.</summary>
/// <param name="DocumentNo">The document number.</param>
/// <param name="Party">The party.</param>
/// <param name="Role">Invoice or credit memo.</param>
/// <param name="Currency">The item's currency.</param>
/// <param name="Remaining">What is open, signed (receivables positive, payables negative).</param>
/// <param name="DocumentDate">The document date.</param>
/// <param name="DueDate">The due date.</param>
public sealed record BankOpenItemCandidate(string DocumentNo, PartyRef Party, OpenItemRole Role, string Currency, decimal Remaining, DateOnly DocumentDate, DateOnly DueDate);

/// <summary>The payment an entry's end-to-end id names.</summary>
/// <param name="PaymentNo">Its number.</param>
/// <param name="Direction">Received or made.</param>
/// <param name="Party">Its party.</param>
/// <param name="Amount">The amount the bank match compares: the bank amount when it has one, else its amount.</param>
/// <param name="Currency">That amount's currency.</param>
/// <param name="PostingDate">Its posting date.</param>
/// <param name="Reversed">True when it was reversed.</param>
/// <param name="Fits">True when direction, amount, date, G/L account and currency fit the entry (B35, FX23).</param>
/// <param name="MatchedEntryId">The entry it is matched to now, or null.</param>
public sealed record BankPaymentCandidate(string PaymentNo, PaymentDirection Direction, PartyRef Party, decimal Amount, string Currency, DateOnly PostingDate, bool Reversed, bool Fits, Guid? MatchedEntryId);

/// <summary>A vendor with the entry's counterparty IBAN in effect, and its open invoice items.</summary>
/// <param name="VendorId">The vendor.</param>
/// <param name="Party">Its party.</param>
/// <param name="OpenItems">Its open items, in opening order.</param>
public sealed record BankVendorCandidate(Guid VendorId, PartyRef Party, IReadOnlyList<BankOpenItemCandidate> OpenItems);

/// <summary>The result of <c>bank.entry-proposal</c>: one match, or none (decision 5).</summary>
/// <param name="Match">The match, or null for no proposal.</param>
[ContractName("bank.entry-proposal-result")]
public sealed record BankEntryProposalResult(BankProposedMatch? Match);

/// <summary>A proposed match, in the shape of a stored proposal without who proposed it.</summary>
/// <param name="Kind">What to run.</param>
/// <param name="Rule">How it was found: a built-in code or <c>custom</c>.</param>
/// <param name="Party">The customer or vendor for a payment to record; null for a link.</param>
/// <param name="PaymentNo">The payment to link; null otherwise.</param>
/// <param name="Applications">The open items to apply, with amounts; empty for a link.</param>
public sealed record BankProposedMatch(BankProposalKind Kind, string Rule, PartyRef? Party, string? PaymentNo, IReadOnlyList<PaymentApplication> Applications);

/// <summary>One failure of the proposal checks.</summary>
/// <param name="Check">The check, 1–6.</param>
/// <param name="Field">The member it names, as the command's field (e.g. <c>applications[0].amount</c>).</param>
/// <param name="Text">The check's text.</param>
public sealed record BankProposalProblem(int Check, string Field, string Text);

/// <summary>The bank module's slots.</summary>
public static class BankSlots
{
    /// <summary>
    /// <c>bank.entry-proposal</c> (docs/specs/bank-entry-rules.md): the match proposed for an open bank entry at import. A
    /// decision rule; its built-in rule is the matcher of slice-3/bank.md §3 over the gathered facts.
    /// </summary>
    public static readonly ProviderSlot<BankEntryProposalRequest, BankEntryProposalResult> EntryProposal =
        ProviderSlot.Chained<BankEntryProposalRequest, BankEntryProposalResult>("bank.entry-proposal", BankProposalRules.BuiltIn, BankProposalRules.Check);
}

/// <summary>The rules that make proposals (spec §3), their codes, the built-in rule and the checks. Pure.</summary>
public static class BankProposalRules
{
    /// <summary>The structured reference names open items (B22).</summary>
    public const string Reference = "reference";

    /// <summary>A token of the remittance text that passes a scheme's check digits names open items (B25, B26).</summary>
    public const string RemittanceReference = "remittance-reference";

    /// <summary>The end-to-end id is a payment made from this account (B27).</summary>
    public const string EndToEndId = "end-to-end-id";

    /// <summary>The counterparty IBAN is in effect for exactly one vendor with exactly one open invoice of that amount (B28).</summary>
    public const string VendorIban = "vendor-iban";

    /// <summary>A bound provider matched its own way; the stored provider says who.</summary>
    public const string Custom = "custom";

    /// <summary>An outside matcher proposed it with <c>bank-entry.propose</c>; no provider may answer it.</summary>
    public const string External = "external";

    /// <summary>The most applications a proposal names.</summary>
    public const int MaxApplications = 100;

    /// <summary>The most characters of a payment number to link.</summary>
    public const int MaxPaymentNo = 50;

    /// <summary>Check 1.</summary>
    public const string KindText = "A payment received needs money in; a payment made needs money out.";

    /// <summary>Check 2.</summary>
    public const string RuleText = "The rule must be one of the built-in rule codes or 'custom'.";

    /// <summary>Check 3.</summary>
    public const string PartyText = "A payment received needs a customer, a payment made a vendor.";

    /// <summary>Check 4.</summary>
    public const string LinkText = "A link names one payment and nothing else; a payment to record names no payment.";

    /// <summary>Check 5.</summary>
    public const string ApplicationsText = "Each application names a different document and a positive amount at the currency's precision, and writes nothing off.";

    /// <summary>Check 6.</summary>
    public const string SumText = "The applications add up to more than the entry.";

    private static readonly HashSet<string> ProviderCodes = new(StringComparer.Ordinal) { Reference, RemittanceReference, EndToEndId, VendorIban, Custom };

    /// <summary>
    /// The built-in rule (today's matcher, slice-3/bank.md §3, over the gathered facts). Money in: the first reference
    /// candidate whose invoices open in the entry's currency belong to one party, applied in opening order up to the
    /// amount. Money out: the end-to-end payment when it is not reversed, fits and is not linked; else the one vendor with
    /// the IBAN whose open items hold exactly one of the amount. Otherwise no match. Pure and total.
    /// </summary>
    /// <param name="request">The request.</param>
    public static BankEntryProposalResult BuiltIn(BankEntryProposalRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return new BankEntryProposalResult(request.Amount > 0m ? MoneyIn(request) : request.Amount < 0m ? MoneyOut(request) : null);
    }

    private static BankProposedMatch? MoneyIn(BankEntryProposalRequest request)
    {
        foreach (var candidate in request.References ?? [])
        {
            var kept = (candidate.Items ?? [])
                .Where(i => i.Remaining > 0m && i.Role == OpenItemRole.Invoice && i.Currency == request.Currency)
                .ToArray();
            if (kept.Length == 0 || kept.Select(i => i.Party).Distinct().Count() != 1)
            {
                continue;
            }

            var left = request.Amount;
            var applications = new List<PaymentApplication>();
            foreach (var item in kept)
            {
                if (left <= 0m)
                {
                    break;
                }

                var part = Math.Min(item.Remaining, left);
                applications.Add(new PaymentApplication(item.DocumentNo, part));
                left -= part;
            }

            var rule = candidate.Source == BankReferenceSource.Structured ? Reference : RemittanceReference;
            return new BankProposedMatch(BankProposalKind.RecordReceived, rule, kept[0].Party, null, applications);
        }

        return null;
    }

    private static BankProposedMatch? MoneyOut(BankEntryProposalRequest request)
    {
        if (request.EndToEndPayment is { Reversed: false, Fits: true, MatchedEntryId: null } payment)
        {
            return new BankProposedMatch(BankProposalKind.LinkPayment, EndToEndId, null, payment.PaymentNo, []);
        }

        if (request.IbanVendors is [var vendor]
            && (vendor.OpenItems ?? []).Where(i => i.Currency == request.Currency && i.Remaining == request.Amount).ToArray() is [var item])
        {
            return new BankProposedMatch(BankProposalKind.RecordMade, VendorIban, vendor.Party, null, [new PaymentApplication(item.DocumentNo, -request.Amount)]);
        }

        return null;
    }

    /// <summary>
    /// The slot's check (rule-bindings decision 7), run on every answer that did not come from the built-in rule: null when
    /// it passes (a null match passes), else the first failure's text.
    /// </summary>
    /// <param name="request">The request.</param>
    /// <param name="result">The answer.</param>
    public static string? Check(BankEntryProposalRequest request, BankEntryProposalResult result)
    {
        ArgumentNullException.ThrowIfNull(request);
        return result?.Match is { } match && Problems(request.Amount, request.AmountDecimals, match) is [var first, ..] ? first.Text : null;
    }

    /// <summary>
    /// Every failure of checks 1–6 (*Model*, Checks) of <paramref name="match"/> for an entry of <paramref name="amount"/>,
    /// in check order: at most one per application for check 5 and one for each other check; check 6 only when check 5
    /// found nothing. Pure.
    /// </summary>
    /// <param name="amount">The entry's signed amount.</param>
    /// <param name="amountDecimals">The currency's precision.</param>
    /// <param name="match">The match.</param>
    public static IReadOnlyList<BankProposalProblem> Problems(decimal amount, int amountDecimals, BankProposedMatch match)
    {
        ArgumentNullException.ThrowIfNull(match);
        var problems = new List<BankProposalProblem>();
        var applications = match.Applications ?? [];
        var record = match.Kind is BankProposalKind.RecordReceived or BankProposalKind.RecordMade;

        // 1. The kind fits the direction.
        if (!Enum.IsDefined(match.Kind) || (match.Kind == BankProposalKind.RecordReceived && amount < 0m) || (match.Kind == BankProposalKind.RecordMade && amount > 0m))
        {
            problems.Add(new(1, "kind", KindText));
        }

        // 2. A closed set of rule codes.
        if (match.Rule is null || !ProviderCodes.Contains(match.Rule))
        {
            problems.Add(new(2, "rule", RuleText));
        }

        // 3. A payment received has a customer, a payment made a vendor.
        if ((match.Kind == BankProposalKind.RecordReceived && match.Party?.Kind != SalesStreams.CustomerPartyKind)
            || (match.Kind == BankProposalKind.RecordMade && match.Party?.Kind != PurchaseStreams.VendorPartyKind))
        {
            problems.Add(new(3, "partyId", PartyText));
        }

        // 4. A link names one payment and nothing else; a payment to record names none.
        if (record && match.PaymentNo is not null)
        {
            problems.Add(new(4, "paymentNo", LinkText));
        }
        else if (match.Kind == BankProposalKind.LinkPayment)
        {
            var field = match.Party is not null ? "partyId"
                : applications.Count > 0 ? "applications"
                : string.IsNullOrWhiteSpace(match.PaymentNo) || match.PaymentNo.Length > MaxPaymentNo ? "paymentNo"
                : null;
            if (field is not null)
            {
                problems.Add(new(4, field, LinkText));
            }
        }

        // 5. Each application: a different document, a positive amount at the currency's precision, no write-off.
        var before = problems.Count;
        if (applications.Count > MaxApplications)
        {
            problems.Add(new(5, "applications", ApplicationsText));
        }
        else
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            for (var i = 0; i < applications.Count; i++)
            {
                var a = applications[i];
                var at = string.Create(CultureInfo.InvariantCulture, $"applications[{i}]");
                if (a is null || string.IsNullOrWhiteSpace(a.DocumentNo) || !seen.Add(a.DocumentNo))
                {
                    problems.Add(new(5, at + ".documentNo", ApplicationsText));
                }
                else if (a.Amount is not { } value || value <= 0m || value > Math.Abs(amount) || decimal.Round(value, Math.Max(0, amountDecimals)) != value)
                {
                    // More than the entry is refused here, before any sum, so no input makes check 6 overflow (BERE2).
                    problems.Add(new(5, at + ".amount", ApplicationsText));
                }
                else if (a.WriteOffRemainder)
                {
                    problems.Add(new(5, at + ".writeOffRemainder", ApplicationsText));
                }
            }
        }

        // 6. The applications add up to at most the entry; only when check 5 found nothing.
        if (problems.Count == before && applications.Sum(a => a.Amount ?? 0m) > Math.Abs(amount))
        {
            problems.Add(new(6, "applications", SumText));
        }

        return problems;
    }
}

/// <summary>
/// The gatherer of <c>bank.entry-proposal</c> (decision 2): today's lookups, eagerly for the entry's direction only
/// (decision 4), into the request. The remittance text is turned into its valid reference tokens here and never passed on
/// (decision 3).
/// </summary>
public static class BankProposalFacts
{
    /// <summary>At most this many distinct tokens of a remittance text are tried, so a long text costs bounded reads.</summary>
    public const int MaxTokens = 20;

    /// <summary>The request for <paramref name="entry"/> of <paramref name="account"/>.</summary>
    /// <param name="entry">The entry being imported.</param>
    /// <param name="account">Its bank account.</param>
    /// <param name="reads">The read context.</param>
    public static BankEntryProposalRequest Gather(BankEntryImported entry, BankAccountState account, IReadContext reads)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(account);
        ArgumentNullException.ThrowIfNull(reads);
        var company = reads.Context.Company;
        var info = BankRules.Company(reads);
        var decimals = info is { } c ? BankRules.Decimals(entry.Currency, c, reads) ?? 2 : 2;
        var references = new List<BankReferenceCandidate>();
        BankPaymentCandidate? payment = null;
        var vendors = new List<BankVendorCandidate>();
        if (entry.Amount > 0m)
        {
            if (entry.Reference is { } reference)
            {
                references.Add(new BankReferenceCandidate(reference, BankReferenceSource.Structured, ItemsWithReference(company, reference, reads)));
            }

            if (entry.RemittanceText is { } text)
            {
                var schemeCode = reads.Get<PaymentSetupState>(PaymentStreams.Setup(company))?.ReferenceScheme ?? PaymentReferences.Rf;
                var scheme = reads.Provide(PaymentReferences.Schemes, new ReferenceSchemeRequest(schemeCode));
                foreach (var token in Tokens(text).Distinct(StringComparer.Ordinal).Take(MaxTokens))
                {
                    if (RfCreditorReference.Scheme.IsValid(token) || (scheme is not null && scheme.IsValid(token)))
                    {
                        references.Add(new BankReferenceCandidate(token, BankReferenceSource.Remittance, ItemsWithReference(company, token, reads)));
                    }
                }
            }
        }
        else if (entry.Amount < 0m)
        {
            if (entry.EndToEndId is { } paymentNo && reads.Get<PaymentState>(PaymentStreams.Payment(company, paymentNo)) is { } state)
            {
                var baseCurrency = info?.BaseCurrency ?? "";
                var p = state.Payment;
                var (amount, currency) = p.BankAmount is { } bankAmount ? (bankAmount, baseCurrency) : (p.Amount, p.Currency);
                var fits = BankMatching.Mismatches(entry, p, account.GlAccount, "paymentNo", baseCurrency).Count == 0;
                payment = new BankPaymentCandidate(p.No, p.Direction, p.Party, amount, currency, p.PostingDate, state.ReversedOn is not null, fits, BankMatching.MatchedEntryOf(paymentNo, reads));
            }

            if (entry.CounterpartyIban is { } iban)
            {
                foreach (var vendor in VendorBankAccountLookups.VendorsWithIbanInEffect(company, iban, reads).OrderBy(v => v.VendorId.ToString("D"), StringComparer.Ordinal))
                {
                    var documents = reads.Get<VendorInvoiceIndex>(BankStreams.VendorInvoices(company, vendor.VendorId))?.DocumentNos ?? [];
                    var items = new List<BankOpenItemCandidate>();
                    foreach (var page in documents.Chunk(IReadContext.MaxPrefetch))
                    {
                        // Each page is read before the next is named: a vendor's documents have no cap, and the plan's
                        // footprint limit stops the reads, so at most one page is ever loaded past it.
                        reads.Prefetch([.. page.Where(no => !string.IsNullOrWhiteSpace(no)).Select(no => PaymentStreams.OpenItem(company, no))]);
                        items.AddRange(page
                            .Select(no => OpenItems.Find(company, no, reads))
                            .OfType<OpenItemState>()
                            .Where(IsOpen)
                            .Select(Candidate));
                    }

                    vendors.Add(new BankVendorCandidate(vendor.VendorId, PurchaseStreams.Party(vendor.VendorId), items));
                }
            }
        }

        return new BankEntryProposalRequest(
            company,
            entry.EntryId,
            account.Code,
            account.GlAccount,
            entry.BookingDate,
            entry.ValueDate,
            entry.Amount,
            entry.Currency,
            decimals,
            entry.BankReference,
            entry.EndToEndId,
            entry.CounterpartyIban,
            entry.Reference,
            references,
            payment,
            vendors);
    }

    /// <summary>
    /// Names, ahead of the lines of a statement being imported (docs/adr/0047-prefetch-hint.md), the rows their own text
    /// leads to whatever the books hold: the bank reference, a credit's structured reference, a debit's payment and the
    /// counterparty's IBAN. What those rows lead to is known only once they are read. Bounded, though every page is named
    /// before any is read: the handler has refused more than <see cref="BankStatementParts.MaxLines"/> (500) lines by then,
    /// and a line names at most three rows.
    /// </summary>
    internal static void Prefetch(string bankAccount, IReadOnlyList<BankStatementLine> lines, IReadContext reads)
    {
        var company = reads.Context.Company;
        var soon = new List<StreamId> { PaymentStreams.Setup(company), RuleBindings.RecordOf(company, BankSlots.EntryProposal.Name) };
        foreach (var line in lines)
        {
            if (!string.IsNullOrWhiteSpace(line.BankReference))
            {
                soon.Add(BankStreams.EntryReference(company, bankAccount, line.BankReference.Trim()));
            }

            if (line.Amount > 0m && line.Reference is { } quoted && PaymentReferences.Normalize(quoted) is var reference && reference.Length > 0 && reference.All(char.IsAsciiLetterOrDigit))
            {
                soon.Add(PaymentStreams.Reference(company, reference));
            }

            if (line.Amount < 0m)
            {
                if (!string.IsNullOrWhiteSpace(line.EndToEndId))
                {
                    soon.Add(PaymentStreams.Payment(company, line.EndToEndId.Trim()));
                }

                if (line.CounterpartyIban is { } iban && Finance.BankIdentifiers.Compact(iban) is var compact && Finance.BankIdentifiers.IsIban(compact))
                {
                    soon.Add(PurchaseStreams.VendorIban(company, compact));
                }
            }
        }

        foreach (var page in soon.Distinct().Chunk(IReadContext.MaxPrefetch))
        {
            reads.Prefetch(page);
        }
    }

    private static BankOpenItemCandidate[] ItemsWithReference(CompanyId company, string reference, IReadContext reads) =>
        [.. OpenItems.FindByReference(company, reference, reads)
            .Select(no => OpenItems.Find(company, no, reads))
            .OfType<OpenItemState>()
            .Where(IsOpen)
            .Select(Candidate)];

    private static bool IsOpen(OpenItemState item) => item.ReversedOn is null && item.Remaining != 0m;

    private static BankOpenItemCandidate Candidate(OpenItemState item) =>
        new(item.Item.DocumentNo, item.Item.Party, item.Item.Role, item.Item.Currency, item.Remaining, item.Item.DocumentDate, item.Item.DueDate);

    /// <summary>The runs of ASCII letters and digits of a text, in upper case.</summary>
    private static IEnumerable<string> Tokens(string text)
    {
        var start = -1;
        for (var i = 0; i <= text.Length; i++)
        {
            var inside = i < text.Length && char.IsAsciiLetterOrDigit(text[i]);
            if (inside && start < 0)
            {
                start = i;
            }
            else if (!inside && start >= 0)
            {
                yield return text[start..i].ToUpperInvariant();
                start = -1;
            }
        }
    }
}

/// <summary>
/// The state check of a proposed match (decision 6): tests it against current state. The import runs it on every answer,
/// the built-in one included; <c>bank-entry.propose</c> runs it on the outside one. Pure: reads only through the context.
/// </summary>
public static class BankProposalValidator
{
    /// <summary>The first error per member of the match; empty when it passes.</summary>
    /// <param name="entry">The entry.</param>
    /// <param name="account">Its bank account.</param>
    /// <param name="match">The match.</param>
    /// <param name="reads">The read context.</param>
    public static IReadOnlyList<TypedError> Check(BankEntryImported entry, BankAccountState account, BankProposedMatch match, IReadContext reads)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(account);
        ArgumentNullException.ThrowIfNull(match);
        ArgumentNullException.ThrowIfNull(reads);
        if (match.Kind == BankProposalKind.LinkPayment)
        {
            // As given, untrimmed, exactly as bank-entry.match-payment checks it (BERE1).
            var link = BankMatching.LinkErrors(entry, match.PaymentNo, () => account.GlAccount, reads, out _).Take(1);
            return [.. link.Select(e => Echoable(match.PaymentNo) ? e : WithoutEcho(e))];
        }

        var company = reads.Context.Company;
        var applications = match.Applications ?? [];
        var errors = new List<TypedError>();
        if (applications.Count == 0)
        {
            if (match.Party is { } party && !PartyExists(company, party, reads))
            {
                var safe = Echoable(party.Id);
                errors.Add(new TypedError(
                    BankErrors.ProposalPartyNotFound,
                    safe ? $"No customer or vendor has the id {party.Id}." : "No customer or vendor has the id.",
                    "partyId",
                    "party-exists",
                    args: safe ? new Dictionary<string, string>(StringComparer.Ordinal) { ["party"] = party.Id } : null));
            }

            return errors;
        }

        var received = match.Kind == BankProposalKind.RecordReceived;
        for (var i = 0; i < applications.Count; i++)
        {
            var application = applications[i];
            var document = application?.DocumentNo ?? "";
            var at = string.Create(CultureInfo.InvariantCulture, $"applications[{i}]");
            var echo = Echoable(document);
            var name = echo ? $"{at} ({document})" : at;
            var args = new Dictionary<string, string>(StringComparer.Ordinal) { ["application"] = at };
            if (echo)
            {
                args["document"] = document;
            }

            var item = OpenItems.Find(company, document, reads);
            if (item is not { ReversedOn: null } || item.Remaining == 0m)
            {
                errors.Add(new TypedError(BankErrors.ProposalDocumentNotOpen, $"{name} is not an open item of this company.", at + ".documentNo", "document-open", args: args));
                continue;
            }

            var mismatch = item.Item.Party != match.Party ? "document-of-party"
                : item.Item.Currency != entry.Currency ? "document-currency"
                : received ? (item.Remaining > 0m ? null : "document-direction")
                : (item.Remaining < 0m ? null : "document-direction");
            if (mismatch is not null)
            {
                errors.Add(new TypedError(
                    BankErrors.ProposalDocumentMismatch,
                    $"{name} belongs to another party, is in another currency, or is on the other side of the entry.",
                    at + ".documentNo",
                    mismatch,
                    args: args));
                continue;
            }

            var open = Math.Abs(item.Remaining);
            if (application!.Amount is { } amount && amount > open)
            {
                var text = BankRules.Text(open);
                errors.Add(new TypedError(
                    BankErrors.ProposalAmountExceedsOpen,
                    $"{name} has only {text} open.",
                    at + ".amount",
                    "amount-within-open",
                    args: new Dictionary<string, string>(args, StringComparer.Ordinal) { ["open"] = text }));
            }
        }

        return errors;
    }

    /// <summary>The most characters of a provider's value a refusal echoes (BERE3).</summary>
    public const int MaxEcho = 50;

    /// <summary>
    /// True when a provider's value may be echoed in a refusal: 1–<see cref="MaxEcho"/> characters of
    /// <c>[A-Za-z0-9._/-]</c> (BERE3). Otherwise the refusal names the member only.
    /// </summary>
    /// <param name="value">The value.</param>
    public static bool Echoable(string? value) =>
        value is { Length: > 0 and <= MaxEcho } && value.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '.' or '_' or '/' or '-');

    /// <summary>A link error with the proposed payment number left out of its text and args (BERE3).</summary>
    private static TypedError WithoutEcho(TypedError error) => new(
        error.Code,
        error.Code == PaymentErrors.PaymentNotFound ? "No payment has the proposed number." : "The proposed payment does not fit this entry.",
        error.Field,
        error.Rule,
        error.Suggestion,
        args: null);

    private static bool PartyExists(CompanyId company, PartyRef party, IReadContext reads)
    {
        if (!Guid.TryParse(party.Id, out var id))
        {
            return false;
        }

        return party.Kind switch
        {
            SalesStreams.CustomerPartyKind => reads.Get<CustomerState>(SalesStreams.Customer(company, id)) is not null,
            PurchaseStreams.VendorPartyKind => reads.Get<VendorState>(PurchaseStreams.Vendor(company, id)) is not null,
            _ => false,
        };
    }
}
