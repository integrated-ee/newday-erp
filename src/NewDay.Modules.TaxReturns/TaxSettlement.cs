using System.Globalization;
using NewDay.Kernel;
using NewDay.Modules.Finance;

namespace NewDay.Modules.TaxReturns;

/// <summary>What the settlement slot is asked: the company, its country and the return code.</summary>
/// <param name="Company">The company.</param>
/// <param name="Country">The company's country code.</param>
/// <param name="ReturnCode">The return code, e.g. the one a localization's definition has.</param>
public sealed record TaxSettlementRequest(CompanyId Company, string Country, string ReturnCode);

/// <summary>
/// How the result of a filed return is posted (spec slice-4/vat-settlement): the tax booked on the tax accounts by the
/// return's tax lines moves to <paramref name="AuthorityAccount"/>, which receives exactly what the return declares
/// payable (<paramref name="Payable"/>, a sum of boxes); the few cents a formula box rounds differently from the booked
/// tax go to <paramref name="RoundingAccount"/>. Localizations offer it through <see cref="TaxReturnSlots.Settlement"/>.
/// </summary>
/// <param name="AuthorityAccount">The tax authority's account (payable when credited, receivable when debited).</param>
/// <param name="RoundingAccount">The account for the difference between the declared and the booked tax (rounding only).</param>
/// <param name="Payable">The boxes whose sum, each times its factor, is what the return declares payable (negative: refundable).</param>
/// <param name="Reconciliation">How the preview ties boxes to the tax accounts (spec vat-returns-web §4); null for no checks.</param>
public sealed record TaxSettlementSetup(
    string AuthorityAccount,
    string RoundingAccount,
    IReadOnlyList<TaxReturnTerm> Payable,
    IReadOnlyList<TaxReconciliationRule>? Reconciliation = null);

/// <summary>One line of a settlement entry, in the accounting currency.</summary>
/// <param name="Account">The account.</param>
/// <param name="Amount">Debit positive, credit negative; never 0.</param>
public sealed record TaxSettlementLine(string Account, decimal Amount);

/// <summary>
/// A counting filing's result was posted (spec V1–V15): the journal entry's lines, in order: the tax accounts by account
/// number (ordinal), then the rounding account, then the authority account. For an amendment, the difference against
/// what earlier filings of the period have posted and not reversed.
/// </summary>
/// <param name="ReturnCode">The return code.</param>
/// <param name="PeriodStart">The period's first day.</param>
/// <param name="FilingNo">The filing whose result this is.</param>
/// <param name="PostingDate">The entry's posting date: the period's last day, or the first open date after it.</param>
/// <param name="DocumentNo">The entry's document number, <c>{return code}-{yyyy-MM}-{filing no}</c>.</param>
/// <param name="Payable">What this entry adds to the authority account's side: the declared payable (an amendment: its change); negative when refundable.</param>
/// <param name="Lines">The entry's lines.</param>
[ContractName("vat.return-settled")]
[Label("en", "Tax return settled")]
[Label("et", "Maksudeklaratsiooni tulemus kirjendatud")]
public sealed record TaxReturnSettled(
    string ReturnCode,
    DateOnly PeriodStart,
    int FilingNo,
    DateOnly PostingDate,
    string DocumentNo,
    decimal Payable,
    IReadOnlyList<TaxSettlementLine> Lines) : Event;

/// <summary>
/// A filing became void (rejected or failed, spec V20–V25): the entry of its settlement was reversed (same lines,
/// negated, same order and document number).
/// </summary>
/// <param name="ReturnCode">The return code.</param>
/// <param name="PeriodStart">The period's first day.</param>
/// <param name="FilingNo">The void filing.</param>
/// <param name="PostingDate">The reversal's posting date: the settlement's, or the first open date after it.</param>
/// <param name="DocumentNo">The settlement's document number.</param>
/// <param name="Lines">The reversing lines.</param>
[ContractName("vat.settlement-reversed")]
[Label("en", "Tax return settlement reversed")]
[Label("et", "Maksudeklaratsiooni tulemuse kirjendus tühistatud")]
public sealed record TaxSettlementReversed(
    string ReturnCode,
    DateOnly PeriodStart,
    int FilingNo,
    DateOnly PostingDate,
    string DocumentNo,
    IReadOnlyList<TaxSettlementLine> Lines) : Event;

/// <summary>
/// A filing became void (rejected or failed) but its settlement entry has no open date to be reversed on yet (spec
/// durable-filing-answer DF1): the answer was recorded and the reversal waits. It posts as
/// <c>vat.settlement-reversed</c> once a period opens (<see cref="PostTaxSettlementReversal"/>).
/// </summary>
/// <param name="ReturnCode">The return code.</param>
/// <param name="PeriodStart">The period's first day.</param>
/// <param name="FilingNo">The void filing.</param>
/// <param name="DocumentNo">The settlement's document number.</param>
/// <param name="Lines">The reversing lines that will post.</param>
[ContractName("vat.settlement-reversal-pending")]
[Label("en", "Tax return settlement reversal pending")]
[Label("et", "Maksudeklaratsiooni tulemuse kirjenduse tühistamine ootel")]
public sealed record TaxSettlementReversalPending(
    string ReturnCode,
    DateOnly PeriodStart,
    int FilingNo,
    string DocumentNo,
    IReadOnlyList<TaxSettlementLine> Lines) : Event;

/// <summary>
/// Posts the pending reversal of a void filing's settlement (spec durable-filing-answer DF2–DF7) on the first open date
/// on or after the settlement's posting date. Issued by the tax returns module's reactor on <c>period.opened</c> and
/// <c>period.reopened</c>, with a command id derived from the company, the period and the filing. Internal: no scope
/// offers it to people or agents. Refused with <c>vat.reversal-not-pending</c> when the filing has no pending reversal.
/// </summary>
/// <param name="CommandId">The idempotency key (derived).</param>
/// <param name="ReturnCode">The return code.</param>
/// <param name="PeriodStart">The period's first day.</param>
/// <param name="FilingNo">The void filing whose reversal is pending.</param>
[ContractName("vat.post-settlement-reversal")]
[InternalCommand]
[Label("en", "Post settlement reversal")]
[Label("et", "Kirjenda maksudeklaratsiooni tulemuse kirjenduse tühistamine")]
public sealed record PostTaxSettlementReversal(
    Guid CommandId,
    [Label("en", "Return"), Label("et", "Deklaratsioon")] string ReturnCode,
    [Label("en", "Period start"), Label("et", "Perioodi algus")] DateOnly PeriodStart,
    [Label("en", "Filing no."), Label("et", "Esitamise nr")] int FilingNo) : Command(CommandId);

/// <summary>
/// Computes a filing's settlement entry and the reversal of a void filing's (spec slice-4/vat-settlement). Pure: the
/// tax lines and booked tax come from the rows the filing read, earlier settlements from the period's state.
/// </summary>
internal static class TaxSettlements
{
    /// <summary>
    /// The settlement of filing <paramref name="filingNo"/>: the whole return's target per account (the booked tax of
    /// its lines cleared, the authority account minus the declared payable, the rest to rounding) minus what the
    /// period's earlier settlements posted and did not reverse. Returns the decision with the event and its entry
    /// added, the same decision when nothing is posted, or a refusal.
    /// </summary>
    /// <param name="decision">The filing's decision (its filing event).</param>
    /// <param name="stream">The period's stream.</param>
    /// <param name="setup">The settlement setup of the return.</param>
    /// <param name="taxReturn">The whole return as filed.</param>
    /// <param name="booked">The tax the return's lines booked on tax accounts.</param>
    /// <param name="state">The period's state before the filing, or null.</param>
    /// <param name="filingNo">The filing's number.</param>
    /// <param name="commandName">The contract name of the filing command (decides the posting date in a soft-closed period).</param>
    /// <param name="currency">The accounting currency.</param>
    /// <param name="reads">The read context.</param>
    public static Decision Settle(
        Decision decision,
        StreamId stream,
        TaxSettlementSetup setup,
        TaxReturn taxReturn,
        IReadOnlyList<TaxBookedAmount> booked,
        TaxPeriodState? state,
        int filingNo,
        string commandName,
        Currency currency,
        IReadContext reads)
    {
        var declared = Math.Round(
            setup.Payable.Sum(t => t.Factor * (taxReturn.Boxes.FirstOrDefault(b => string.Equals(b.Code, t.Box, StringComparison.Ordinal))?.Amount ?? 0m)),
            currency.Decimals,
            MidpointRounding.AwayFromZero);

        // The whole return: the booked tax cleared, the authority gets minus the declared payable, the cents between
        // the declared boxes and the tax booked per document go to rounding: at most one unit per taxed document line
        // (each rounds its own tax), two for a line of a foreign-currency document (its tax is also converted).
        var bookedNet = booked.Sum(b => b.Amount);
        var rounding = declared + bookedNet;
        // One tax line of one document: the accounts it booked (a deductible and a self-assessed account) count once. A bank
        // posting's reversal is a document of its own kind (TaxDocumentKinds.BankPostingReversal), never merged with it.
        var taxLines = booked.DistinctBy(b => (b.DocumentKind, b.DocumentNo, b.Line)).ToArray();
        var documentLines = taxLines.Sum(b => b.DocumentLines);
        var allowance = Unit(currency) * taxLines.Sum(b => b.DocumentLines * (b.ForeignCurrency ? 2 : 1));
        if (Math.Abs(rounding) > allowance)
        {
            return Decision.Refuse(new TypedError(
                TaxReturnErrors.SettlementDifference,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"The {taxReturn.ReturnCode} return declares {declared} payable, but its {documentLines} taxed document line(s) booked {-bookedNet} net on the tax accounts; the difference {rounding} is more than rounding ({allowance})."),
                "returnCode",
                "declared-equals-booked",
                args: ErrorArgs.Of(
                    ("declared", declared.ToString(CultureInfo.InvariantCulture)),
                    ("booked", (-bookedNet).ToString(CultureInfo.InvariantCulture)),
                    ("difference", rounding.ToString(CultureInfo.InvariantCulture)))));
        }

        var target = new Dictionary<string, decimal>(StringComparer.Ordinal);
        foreach (var b in booked)
        {
            Add(target, b.Account, -b.Amount);
        }

        Add(target, setup.RoundingAccount, rounding);
        Add(target, setup.AuthorityAccount, -declared);

        // Minus what the period's earlier settlements posted and did not reverse: an amendment posts the difference. A
        // reversal that waits for an open period counts as reversed (spec durable-filing-answer).
        var standing = (state?.Settlements ?? []).Where(s => !s.Reversed && !s.ReversalPending).ToArray();
        foreach (var line in standing.SelectMany(s => s.Lines))
        {
            Add(target, line.Account, -line.Amount);
        }

        var settlementLines = Order(target, setup);
        if (settlementLines.Count == 0)
        {
            return decision;
        }

        var company = reads.Context.Company;
        var errors = new[] { setup.AuthorityAccount, setup.RoundingAccount }
            .Distinct(StringComparer.Ordinal)
            .Where(account => settlementLines.Any(l => l.Account == account))
            .Select(account => AccountError(company, account, reads))
            .OfType<TypedError>()
            .ToArray();
        if (errors.Length > 0)
        {
            return Decision.Refuse(errors);
        }

        if (PostingDateOf(company, taxReturn.End, commandName, reads) is not { } postingDate)
        {
            return Decision.Refuse(NoOpenPeriod(taxReturn.ReturnCode, taxReturn.Start, taxReturn.End));
        }

        var documentNo = DocumentNo(taxReturn.ReturnCode, taxReturn.Start, filingNo);
        var payable = declared - standing.Sum(s => s.Payable);
        return decision
            .AndEmit(stream, new TaxReturnSettled(taxReturn.ReturnCode, taxReturn.Start, filingNo, postingDate, documentNo, payable, settlementLines))
            .AndPost(Entry(postingDate, documentNo, settlementLines, currency, taxReturn.ReturnCode, taxReturn.Start, taxReturn.End));
    }

    /// <summary>
    /// Adds the reversal of filing <paramref name="filingNo"/>'s settlement to <paramref name="decision"/> (the event and
    /// <see cref="JournalEntry.Reverse"/> of the settlement entry, on the first date on or after the settlement's that
    /// the command may post on); the same decision when the filing has no settlement left to reverse. When no such date
    /// exists: with <paramref name="deferWhenNoOpenDate"/> the reversal waits (<c>vat.settlement-reversal-pending</c>,
    /// nothing posted, spec durable-filing-answer DF1), otherwise a refusal
    /// (<see cref="TaxReturnErrors.SettlementNoOpenPeriod"/>).
    /// </summary>
    /// <param name="decision">The decision the reversal is added to.</param>
    /// <param name="stream">The period's stream.</param>
    /// <param name="state">The period's state.</param>
    /// <param name="filingNo">The void filing.</param>
    /// <param name="commandName">The contract name of the command that reverses.</param>
    /// <param name="currency">The accounting currency.</param>
    /// <param name="reads">The read context.</param>
    /// <param name="deferWhenNoOpenDate">True to record a pending reversal instead of refusing when no date is open.</param>
    public static Decision Reverse(Decision decision, StreamId stream, TaxPeriodState state, int filingNo, string commandName, Currency currency, IReadContext reads, bool deferWhenNoOpenDate)
    {
        if ((state.Settlements ?? []).FirstOrDefault(s => s.FilingNo == filingNo && !s.Reversed) is not { } settlement)
        {
            return decision;
        }

        TaxSettlementLine[] reversing = [.. settlement.Lines.Select(l => l with { Amount = -l.Amount })];
        if (ReversalDateOf(reads.Context.Company, settlement.PostingDate, commandName, reads) is not { } postingDate)
        {
            return deferWhenNoOpenDate
                ? decision.AndEmit(stream, new TaxSettlementReversalPending(state.ReturnCode, state.Start, filingNo, settlement.DocumentNo, reversing))
                : Decision.Refuse(NoOpenPeriod(state.ReturnCode, state.Start, settlement.PostingDate));
        }

        var original = Entry(settlement.PostingDate, settlement.DocumentNo, settlement.Lines, currency, state.ReturnCode, state.Start, state.End);
        return decision
            .AndEmit(stream, new TaxSettlementReversed(state.ReturnCode, state.Start, filingNo, postingDate, settlement.DocumentNo, reversing))
            .AndPost(original.Reverse(postingDate));
    }

    /// <summary>The document number of a settlement: <c>{return code}-{yyyy-MM}-{filing no}</c>.</summary>
    /// <param name="returnCode">The return code.</param>
    /// <param name="periodStart">The period's first day.</param>
    /// <param name="filingNo">The filing.</param>
    public static string DocumentNo(string returnCode, DateOnly periodStart, int filingNo) =>
        string.Create(CultureInfo.InvariantCulture, $"{returnCode}-{periodStart:yyyy-MM}-{filingNo}");

    /// <summary>The preferred date when the command may post there; otherwise the first open date after it; null when there is none.</summary>
    /// <param name="company">The company.</param>
    /// <param name="preferred">The preferred posting date.</param>
    /// <param name="commandName">The contract name of the posting command (a soft-closed period may allow it).</param>
    /// <param name="reads">The read context.</param>
    public static DateOnly? PostingDateOf(CompanyId company, DateOnly preferred, string commandName, IReadContext reads)
    {
        var verdict = reads.Use<PeriodCalendar, PeriodVerdict>(Periods.Calendar(company), c => PeriodCalendar.Check(c, preferred, commandName));
        return verdict.Allowed ? preferred : verdict.FirstOpenOnOrAfter;
    }

    /// <summary>
    /// The posting date of a settlement reversal (spec durable-filing-answer, "Posting date (one predicate)"): the first
    /// date on or after <paramref name="settled"/> on which <paramref name="commandName"/> may post, in an open period or
    /// in a soft-closed one that lists the command; the date itself when the company has no periods; null when there is
    /// none. The reactor on opened periods and <c>vat.post-settlement-reversal</c> use this one rule, so the reactor
    /// never issues a reversal its handler would refuse for its date.
    /// </summary>
    /// <param name="company">The company.</param>
    /// <param name="settled">The settlement entry's posting date.</param>
    /// <param name="commandName">The contract name of the reversing command.</param>
    /// <param name="reads">The read context (records the date as a value read of the calendar).</param>
    public static DateOnly? ReversalDateOf(CompanyId company, DateOnly settled, string commandName, IReadContext reads)
    {
        ArgumentNullException.ThrowIfNull(reads);
        return reads.Use<PeriodCalendar, DateOnly?>(Periods.Calendar(company), calendar =>
        {
            if (calendar is null || calendar.Periods.Count == 0)
            {
                return settled;
            }

            var first = calendar.Periods
                .Where(p => p.End >= settled
                    && (p.Status == PeriodStatus.Open
                        || (p.Status == PeriodStatus.SoftClosed && p.AllowedCommands.Contains(commandName, StringComparer.Ordinal))))
                .OrderBy(p => p.Start)
                .FirstOrDefault();
            return first is null ? null : first.Start > settled ? first.Start : settled;
        });
    }

    private static TypedError NoOpenPeriod(string returnCode, DateOnly periodStart, DateOnly from) => new(
        TaxReturnErrors.SettlementNoOpenPeriod,
        string.Create(
            CultureInfo.InvariantCulture,
            $"The settlement of the {returnCode} return for the period from {periodStart:yyyy-MM-dd} cannot post on {from:yyyy-MM-dd}, and no open accounting period follows it."),
        "periodStart",
        "settlement-open-period",
        new SuggestedCommand(ContractNameAttribute.Of(typeof(OpenPeriod))!, "Open the next accounting period, then try again."),
        ErrorArgs.Of(("date", from.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture))));

    /// <summary>The non-zero lines: the tax accounts by number (ordinal), then the rounding account, then the authority account.</summary>
    private static List<TaxSettlementLine> Order(Dictionary<string, decimal> amounts, TaxSettlementSetup setup)
    {
        var lines = amounts
            .Where(a => a.Value != 0m && a.Key != setup.RoundingAccount && a.Key != setup.AuthorityAccount)
            .OrderBy(a => a.Key, StringComparer.Ordinal)
            .Select(a => new TaxSettlementLine(a.Key, a.Value))
            .ToList();
        foreach (var account in new[] { setup.RoundingAccount, setup.AuthorityAccount }.Distinct(StringComparer.Ordinal))
        {
            if (amounts.TryGetValue(account, out var amount) && amount != 0m)
            {
                lines.Add(new TaxSettlementLine(account, amount));
            }
        }

        return lines;
    }

    /// <summary>The settlement entry: every line carries the period's last day as tax date, so clearing a period's tax on a later posting date stays that period's tax.</summary>
    private static JournalEntry Entry(DateOnly postingDate, string documentNo, IReadOnlyList<TaxSettlementLine> lines, Currency currency, string returnCode, DateOnly periodStart, DateOnly periodEnd) => new(
        postingDate,
        lines.Select(l => new JournalLine(l.Account, new Money(l.Amount, currency), Dimensions.None, postingDate == periodEnd ? null : periodEnd)),
        documentNo,
        Description(returnCode, periodStart));

    /// <summary>The text of a settlement entry and of its reversal: <c>{return code} {yyyy-MM}</c>.</summary>
    /// <param name="returnCode">The return code.</param>
    /// <param name="periodStart">The period's first day.</param>
    public static string Description(string returnCode, DateOnly periodStart) =>
        string.Create(CultureInfo.InvariantCulture, $"{returnCode} {periodStart:yyyy-MM}");

    /// <summary>
    /// True when <paramref name="text"/> is the <see cref="Description"/> of some month of some return. An entry with such a
    /// text may be a settlement's; only the period states say whether it is.
    /// </summary>
    /// <param name="text">An entry's text.</param>
    public static bool IsDescription(string? text) =>
        text is { Length: > 8 }
        && DateOnly.TryParseExact(text.AsSpan(text.Length - 7), "yyyy-MM", CultureInfo.InvariantCulture, DateTimeStyles.None, out var month)
        && string.Equals(text, Description(text[..^8], month), StringComparison.Ordinal);

    private static TypedError? AccountError(CompanyId company, string account, IReadContext reads)
    {
        var state = FinanceCodes.IsValid(account) ? reads.Get<AccountState>(FinanceStreams.Account(company, account)) : null;
        if (state is null)
        {
            return new TypedError(
                FinanceErrors.AccountNotFound,
                $"Account '{account}' of the tax return's settlement does not exist.",
                rule: "account-exists",
                suggestion: new SuggestedCommand(ContractNameAttribute.Of(typeof(CreateAccount))!, "Create the account first."),
                args: ErrorArgs.Of(("account", account)));
        }

        return state.Blocked
            ? new TypedError(
                FinanceErrors.AccountBlocked,
                $"Account {account} of the tax return's settlement is blocked.",
                rule: "account-not-blocked",
                suggestion: new SuggestedCommand(ContractNameAttribute.Of(typeof(UpdateAccount))!, $"Unblock account {account}."),
                args: ErrorArgs.Of(("account", account)))
            : null;
    }

    private static decimal Unit(Currency currency) => Unit(currency.Decimals);

    /// <summary>The smallest unit of a currency with <paramref name="decimals"/> decimals, e.g. 0.01.</summary>
    /// <param name="decimals">The currency's precision.</param>
    public static decimal Unit(int decimals)
    {
        var unit = 1m;
        for (var i = 0; i < decimals; i++)
        {
            unit /= 10m;
        }

        return unit;
    }

    private static void Add(Dictionary<string, decimal> amounts, string account, decimal amount) =>
        amounts[account] = amounts.GetValueOrDefault(account) + amount;
}
