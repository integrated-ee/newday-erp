using NewDay.Kernel;

namespace NewDay.Modules.Finance;

// The due-date rule (docs/specs/reservation-due-date-numbering-rules.md Model §2, #549, ADR 0041 item 6): the decision
// rule finance.due-date, its records and its check. Asked by sales.post-invoice and purchase.post-invoice for an invoice
// posted without a due date.

/// <summary>Which side of the ledger the invoice is on.</summary>
public enum DueDateSide
{
    /// <summary>A sales invoice: the customer owes.</summary>
    Receivable,

    /// <summary>A purchase invoice: the company owes.</summary>
    Payable,
}

/// <summary>The request of <c>finance.due-date</c>: the facts the posting command already read. No name, no amount (decision 14).</summary>
/// <param name="Company">The company.</param>
/// <param name="Side">Receivable for a sales invoice, payable for a purchase invoice.</param>
/// <param name="Party">The customer's or vendor's party.</param>
/// <param name="DocumentDate">Sales: the document date, else the posting date; purchase: the vendor's invoice date.</param>
/// <param name="PostingDate">The posting date.</param>
/// <param name="Currency">The invoice currency as the handler resolved it.</param>
/// <param name="PaymentTermsDays">The party's payment terms in days, from the record the handler read.</param>
/// <param name="Command">The posting command's contract name.</param>
[ContractName("finance.due-date-request")]
public sealed record DueDateRequest(
    CompanyId Company,
    DueDateSide Side,
    PartyRef Party,
    DateOnly DocumentDate,
    DateOnly PostingDate,
    string Currency,
    int PaymentTermsDays,
    string Command) : IRuleRequest;

/// <summary>The result of <c>finance.due-date</c>: one date.</summary>
/// <param name="DueDate">The due date.</param>
[ContractName("finance.due-date-result")]
public sealed record DueDateResult(DateOnly DueDate);

/// <summary>Finance's decision rule slots.</summary>
public static partial class FinanceSlots
{
    /// <summary>
    /// <c>finance.due-date</c> (docs/specs/reservation-due-date-numbering-rules.md Model §2): the due date of a sales or
    /// purchase invoice posted without one. A decision rule; its built-in rule is the document date plus the party's
    /// payment terms. A localization may register a statutory refinement that caps it.
    /// </summary>
    public static readonly ProviderSlot<DueDateRequest, DueDateResult> DueDate =
        ProviderSlot.Chained<DueDateRequest, DueDateResult>("finance.due-date", DueDates.BuiltIn, DueDates.Check);
}

/// <summary>The built-in due-date rule, its check and the marker of the rule that gave a due date. Pure.</summary>
public static class DueDates
{
    /// <summary>The longest payment terms a customer or vendor may have, in days; a rule's answer is at most this far ahead.</summary>
    public const int MaxDays = 999;

    /// <summary>Check 1.</summary>
    public const string BeforeDocumentDate = "The due date must not be before the document date.";

    /// <summary>Check 2.</summary>
    public const string TooFar = "The due date must be at most 999 days after the document date.";

    /// <summary>The built-in rule: the document date plus the party's payment terms.</summary>
    /// <param name="request">The request.</param>
    public static DueDateResult BuiltIn(DueDateRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return new(request.DocumentDate.AddDays(request.PaymentTermsDays));
    }

    /// <summary>The check of a provider's answer: null when acceptable, else the first problem. Never throws.</summary>
    /// <param name="request">The request.</param>
    /// <param name="result">The provider's answer; null fails check 1.</param>
    public static string? Check(DueDateRequest request, DueDateResult result)
    {
        if (request is null || result is null || result.DueDate < request.DocumentDate)
        {
            return BeforeDocumentDate;
        }

        return result.DueDate.DayNumber - request.DocumentDate.DayNumber > MaxDays ? TooFar : null;
    }

    /// <summary>
    /// The marker of an invoice whose due date the rule gave (decision 14): the bound provider's name when the company's
    /// binding names one other than <c>built-in</c>, else null. Reads the binding record, which the rule ask reads anyway.
    /// </summary>
    /// <param name="reads">The command's reads.</param>
    public static string? Bound(IReadContext reads)
    {
        ArgumentNullException.ThrowIfNull(reads);
        var provider = reads.Get<RuleBindingState>(RuleBindings.RecordOf(reads.Context.Company, FinanceSlots.DueDate.Name))?.Provider;
        return provider is null || provider == RuleBindings.BuiltIn ? null : provider;
    }

    /// <summary>
    /// Asks <see cref="FinanceSlots.DueDate"/> for an invoice posted without a due date and returns the date with its
    /// marker; an explicit due date is returned as given and asks nothing (decision 14).
    /// </summary>
    /// <param name="given">The command's due date, or null.</param>
    /// <param name="request">The request, built only when the rule is asked.</param>
    /// <param name="reads">The command's reads.</param>
    public static (DateOnly DueDate, string? Rule) Decide(DateOnly? given, Func<DueDateRequest> request, IReadContext reads)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(reads);
        if (given is { } explicitDate)
        {
            return (explicitDate, null);
        }

        var answer = reads.Provide(FinanceSlots.DueDate, request());
        return (answer.DueDate, Bound(reads));
    }
}
