using NewDay.Kernel;

namespace NewDay.Modules.SalesAssistant;

// The decision rule follow-up.signals of docs/specs/sales-assistant.md (#582), decision 11 and "The rule's request and
// result". Stubs of increment A, tests first.

/// <summary>
/// The request of <c>follow-up.signals</c>: one target's facts as of <paramref name="AsOf"/>. Owner candidates for the
/// check: <paramref name="AccountOwnerId"/> and the quotes' and opportunities' owners.
/// </summary>
/// <param name="Company">The company.</param>
/// <param name="AsOf">The evaluated day.</param>
/// <param name="Target">The target.</param>
/// <param name="Key">True when the target is a key customer (the flag or the top N).</param>
/// <param name="AccountOwnerId">The customer's sales account owner, or null.</param>
/// <param name="Settings">The settings in effect.</param>
/// <param name="History">The target's ordering, invoicing and contact history.</param>
/// <param name="Quotes">The target's sent quotes.</param>
/// <param name="Opportunities">The target's open opportunities.</param>
/// <param name="Feedback">The target's done and not-relevant closes in the 365 days up to <paramref name="AsOf"/>, not reopened.</param>
[ContractName("follow-up.signals-request")]
public sealed record FollowUpSignalsRequest(
    CompanyId Company,
    DateOnly AsOf,
    FollowUpTarget Target,
    bool Key,
    string? AccountOwnerId,
    FollowUpSettings Settings,
    TargetHistory History,
    IReadOnlyList<QuoteFact> Quotes,
    IReadOnlyList<OpportunityFact> Opportunities,
    IReadOnlyList<FeedbackFact> Feedback) : IRuleRequest;

/// <summary>A target's history.</summary>
/// <param name="OrderDates">The last 13 distinct sales order dates up to <c>asOf</c> (cancelled orders left out).</param>
/// <param name="InvoiceDates">The last 13 distinct posted invoice dates up to <c>asOf</c> (credit memos left out).</param>
/// <param name="Quarters">The nets of the 8 complete quarters before <c>asOf</c>.</param>
/// <param name="ProductGroups">Per product posting group, the nets of the 5 complete quarters before <c>asOf</c>.</param>
/// <param name="LastContactOn">The last call, meeting or email, or null.</param>
/// <param name="LastMeetingOn">The last meeting, or null.</param>
public sealed record TargetHistory(
    IReadOnlyList<DateOnly> OrderDates,
    IReadOnlyList<DateOnly> InvoiceDates,
    IReadOnlyList<QuarterNet> Quarters,
    IReadOnlyList<ProductGroupQuarter> ProductGroups,
    DateOnly? LastContactOn,
    DateOnly? LastMeetingOn);

/// <summary>A quarter's net turnover in the base currency.</summary>
/// <param name="QuarterStart">The quarter's first day.</param>
/// <param name="Net">Invoices minus credit memos, net of tax.</param>
public sealed record QuarterNet(DateOnly QuarterStart, decimal Net);

/// <summary>A product posting group's net in a quarter.</summary>
/// <param name="ProductGroup">The group code.</param>
/// <param name="QuarterStart">The quarter's first day.</param>
/// <param name="Net">The net.</param>
/// <param name="LastInvoicedOn">The group's last invoice date.</param>
public sealed record ProductGroupQuarter(string ProductGroup, DateOnly QuarterStart, decimal Net, DateOnly LastInvoicedOn);

/// <summary>A sent quote of the target.</summary>
/// <param name="QuoteId">The quote.</param>
/// <param name="QuoteNo">Its number.</param>
/// <param name="QuoteDate">The issued revision's quote date.</param>
/// <param name="ValidUntil">Valid until.</param>
/// <param name="OpportunityOwnerId">The owner of the quote's opportunity, or null.</param>
/// <param name="LastContactOn">The last contact on or after the quote date, or null.</param>
public sealed record QuoteFact(Guid QuoteId, string QuoteNo, DateOnly QuoteDate, DateOnly ValidUntil, string? OpportunityOwnerId, DateOnly? LastContactOn);

/// <summary>An open opportunity of the target.</summary>
/// <param name="OpportunityId">The opportunity.</param>
/// <param name="OwnerId">Its owner.</param>
/// <param name="ExpectedCloseDate">The expected close date.</param>
/// <param name="CreatedOn">The day it was opened (commit time in the company's zone).</param>
/// <param name="LastContactOn">The last contact on it or its contact, or null.</param>
public sealed record OpportunityFact(Guid OpportunityId, string OwnerId, DateOnly ExpectedCloseDate, DateOnly CreatedOn, DateOnly? LastContactOn);

/// <summary>A done or not-relevant close of the target.</summary>
/// <param name="Kind">The kind.</param>
/// <param name="SubjectId">The subject id, or null.</param>
/// <param name="SubjectKey">The subject key, or null.</param>
/// <param name="Reason">Done or not relevant.</param>
/// <param name="ClosedOn">The day.</param>
public sealed record FeedbackFact(FollowUpKind Kind, Guid? SubjectId, string? SubjectKey, FollowUpCloseReason Reason, DateOnly ClosedOn);

/// <summary>The result of <c>follow-up.signals</c>: the target's signals.</summary>
/// <param name="Signals">The signals.</param>
[ContractName("follow-up.signals-result")]
public sealed record FollowUpSignalsResult(IReadOnlyList<FollowUpSignal> Signals);

/// <summary>The built-in rule of <c>follow-up.signals</c> (spec section 3) and the slot's check (decision 11). Pure.</summary>
public static class FollowUpRules
{
    /// <summary>The built-in rule: the signals of section 3 for the request's target. Pure and total.</summary>
    /// <param name="request">The request.</param>
    public static FollowUpSignalsResult BuiltIn(FollowUpSignalsRequest request) => throw new NotImplementedException();

    /// <summary>
    /// The slot's check, run on every answer that did not come from the built-in rule: null when it passes, else the
    /// first failure's text.
    /// </summary>
    /// <param name="request">The request.</param>
    /// <param name="result">The answer.</param>
    public static string? Check(FollowUpSignalsRequest request, FollowUpSignalsResult result) => throw new NotImplementedException();
}

/// <summary>The sales assistant's slots.</summary>
public static class FollowUpSlots
{
    /// <summary>The decision rule <c>follow-up.signals</c> (decision 11).</summary>
    public static readonly ProviderSlot<FollowUpSignalsRequest, FollowUpSignalsResult> Signals =
        ProviderSlot.Chained<FollowUpSignalsRequest, FollowUpSignalsResult>("follow-up.signals", FollowUpRules.BuiltIn, FollowUpRules.Check);
}
