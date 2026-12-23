using NewDay.Kernel;

namespace NewDay.Modules.SalesAssistant;

// The model of docs/specs/sales-assistant.md (#582), section "Model": targets, kinds, facts, signals and the states of
// the module's records and streams.

/// <summary>What a follow-up is about: a customer, or (for an opportunity of a prospect) a contact.</summary>
public enum TargetKind
{
    /// <summary>A customer.</summary>
    Customer,

    /// <summary>A contact linked to no customer (a prospect).</summary>
    Contact,
}

/// <summary>The kinds of follow-up (spec "Kinds"); JSON in kebab case, e.g. <c>quote-follow-up</c>.</summary>
public enum FollowUpKind
{
    /// <summary>A sent quote with no contact since; subject the quote.</summary>
    QuoteFollowUp,

    /// <summary>A sent quote close to its validity end; subject the quote.</summary>
    QuoteExpiring,

    /// <summary>An open opportunity past its expected close date; subject the opportunity.</summary>
    OpportunityOverdue,

    /// <summary>An open opportunity with no contact for a while; subject the opportunity.</summary>
    OpportunityIdle,

    /// <summary>A customer silent for longer than its ordering rhythm; no subject.</summary>
    OrderRhythm,

    /// <summary>A customer whose quarterly turnover fell on a year earlier; no subject.</summary>
    TurnoverDrop,

    /// <summary>A customer that stopped buying a product posting group; subject key the group code.</summary>
    ProductGroupLost,

    /// <summary>A key customer with no meeting for a while; no subject.</summary>
    KeyCustomerNoMeeting,

    /// <summary>A seasonal reminder; subject key <c>{code}:{year}</c>.</summary>
    Seasonal,
}

/// <summary>Where an ordering rhythm comes from (setting <c>rhythmBasis</c>, decision 6).</summary>
public enum RhythmBasis
{
    /// <summary>Orders when the customer has one in the 365 days up to <c>asOf</c>, else invoices.</summary>
    Auto,

    /// <summary>Sales order dates.</summary>
    Orders,

    /// <summary>Posted invoices' posting dates.</summary>
    Invoices,
}

/// <summary>The status of a follow-up. A snoozed follow-up is <see cref="Open"/> with a snooze date.</summary>
public enum FollowUpStatus
{
    /// <summary>On the list (unless snoozed).</summary>
    Open,

    /// <summary>Done: closed with an interaction.</summary>
    Completed,

    /// <summary>Not relevant: closed with a reason code.</summary>
    Dismissed,

    /// <summary>Its reason went away.</summary>
    Resolved,
}

/// <summary>Why a follow-up was closed.</summary>
public enum FollowUpCloseReason
{
    /// <summary>Done.</summary>
    Done,

    /// <summary>Not relevant.</summary>
    NotRelevant,

    /// <summary>The condition went away.</summary>
    ConditionGone,
}

/// <summary>The reason code of a "not relevant" (decision 16: a code, never free text).</summary>
public enum DismissReason
{
    /// <summary>Not interested now.</summary>
    NotInterested,

    /// <summary>Seasonal.</summary>
    Seasonal,

    /// <summary>Wrong contact.</summary>
    WrongContact,

    /// <summary>No longer a customer.</summary>
    NoLongerCustomer,

    /// <summary>Already handled.</summary>
    AlreadyHandled,

    /// <summary>Other.</summary>
    Other,
}

/// <summary>The target of a follow-up.</summary>
/// <param name="Kind">Customer or contact.</param>
/// <param name="Id">The customer's or contact's id.</param>
public sealed record FollowUpTarget(TargetKind Kind, Guid Id);

/// <summary>
/// The facts of a follow-up (spec "Kinds"): each kind fills only its own members. Dates, never day counts; amounts in the
/// base currency.
/// </summary>
/// <param name="QuoteId">Quote kinds: the quote.</param>
/// <param name="QuoteNo">Quote kinds: the quote's number.</param>
/// <param name="QuoteDate"><c>quote-follow-up</c>: the issued revision's quote date.</param>
/// <param name="ValidUntil">Quote kinds: valid until.</param>
/// <param name="LastContactOn">
/// <c>quote-follow-up</c>, <c>opportunity-idle</c>: the last contact; <c>key-customer-no-meeting</c>: the last meeting.
/// </param>
/// <param name="OpportunityId">Opportunity kinds: the opportunity.</param>
/// <param name="ExpectedCloseDate"><c>opportunity-overdue</c>: the expected close date.</param>
/// <param name="CreatedOn"><c>opportunity-idle</c>: the day it was opened.</param>
/// <param name="LastOrderOn"><c>order-rhythm</c>: the last date of the basis.</param>
/// <param name="UsualIntervalDays"><c>order-rhythm</c>: the usual interval in days.</param>
/// <param name="Basis"><c>order-rhythm</c>: orders or invoices.</param>
/// <param name="QuarterStart"><c>turnover-drop</c>: the first day of the quarter compared.</param>
/// <param name="NetNow"><c>turnover-drop</c>: that quarter's net.</param>
/// <param name="NetYearBefore"><c>turnover-drop</c>: the same quarter a year earlier.</param>
/// <param name="DropPercent"><c>turnover-drop</c>: the drop in percent, one decimal.</param>
/// <param name="ProductGroup"><c>product-group-lost</c>: the product posting group code.</param>
/// <param name="LastInvoicedOn"><c>product-group-lost</c>: its last invoice date.</param>
/// <param name="ReminderCode"><c>seasonal</c>: the reminder's code.</param>
/// <param name="DueOn"><c>seasonal</c>: the reminder's day.</param>
public sealed record FollowUpFacts(
    Guid? QuoteId = null,
    string? QuoteNo = null,
    DateOnly? QuoteDate = null,
    DateOnly? ValidUntil = null,
    DateOnly? LastContactOn = null,
    Guid? OpportunityId = null,
    DateOnly? ExpectedCloseDate = null,
    DateOnly? CreatedOn = null,
    DateOnly? LastOrderOn = null,
    int? UsualIntervalDays = null,
    RhythmBasis? Basis = null,
    DateOnly? QuarterStart = null,
    decimal? NetNow = null,
    decimal? NetYearBefore = null,
    decimal? DropPercent = null,
    string? ProductGroup = null,
    DateOnly? LastInvoicedOn = null,
    string? ReminderCode = null,
    DateOnly? DueOn = null);

/// <summary>One signal: a reason to contact a target today.</summary>
/// <param name="Target">The target.</param>
/// <param name="Kind">The kind.</param>
/// <param name="SubjectId">The quote or opportunity, for the kinds that have one.</param>
/// <param name="SubjectKey">The product posting group code or <c>{reminder code}:{year}</c>, for the kinds that have one.</param>
/// <param name="OwnerId">Whose list it is on; null for unassigned.</param>
/// <param name="Score">0 to 1000.</param>
/// <param name="Facts">The kind's facts.</param>
public sealed record FollowUpSignal(FollowUpTarget Target, FollowUpKind Kind, Guid? SubjectId, string? SubjectKey, string? OwnerId, int Score, FollowUpFacts Facts);

/// <summary>The state of a follow-up (stream <c>sales-assistant.follow-up/{company}:{id}</c>).</summary>
/// <param name="FollowUpId">The follow-up.</param>
/// <param name="KeyId">Its key.</param>
/// <param name="Target">The target.</param>
/// <param name="Kind">The kind.</param>
/// <param name="SubjectId">The subject id, or null.</param>
/// <param name="SubjectKey">The subject key, or null.</param>
/// <param name="OwnerId">The owner, or null.</param>
/// <param name="Status">The status.</param>
/// <param name="OpenedOn">The day it was opened.</param>
/// <param name="AsOf">The day of its last record.</param>
/// <param name="Score">The score.</param>
/// <param name="Facts">The facts.</param>
/// <param name="SnoozedUntil">Hidden until this day, or null.</param>
/// <param name="ClosedOn">When it was closed, or null.</param>
/// <param name="CloseReason">Why it was closed, or null.</param>
/// <param name="DismissReason">The not-relevant code, or null.</param>
/// <param name="InteractionId">The interaction it was done with, or null.</param>
/// <param name="Source">The source that opened it.</param>
public sealed record FollowUpState(
    Guid FollowUpId,
    Guid KeyId,
    FollowUpTarget Target,
    FollowUpKind Kind,
    Guid? SubjectId,
    string? SubjectKey,
    string? OwnerId,
    FollowUpStatus Status,
    DateOnly OpenedOn,
    DateOnly AsOf,
    int Score,
    FollowUpFacts Facts,
    DateOnly? SnoozedUntil,
    DateOnly? ClosedOn,
    FollowUpCloseReason? CloseReason,
    DismissReason? DismissReason,
    Guid? InteractionId,
    string Source);

/// <summary>The sales account of a customer (record <c>sales-assistant.account/{company:D}:{customer:D}</c>, decision 2).</summary>
/// <param name="OwnerId">The salesperson, or null.</param>
/// <param name="Key">True when the sales manager made the customer key.</param>
[Label("en", "Customer in the sales assistant"), Label("et", "Klient müügiabis")]
public sealed record SalesAccountState(string? OwnerId, bool Key);

/// <summary>The last run (record <c>sales-assistant.run/{company:D}</c>); saved only when it changes.</summary>
/// <param name="AsOf">The last recorded day.</param>
/// <param name="Source">The source that recorded it.</param>
/// <param name="ExternalRef">The outside app's reference, or null.</param>
[Label("en", "Last follow-up run"), Label("et", "Järelkontaktide viimane koostamine")]
public sealed record FollowUpRunState(DateOnly AsOf, string Source, string? ExternalRef);

/// <summary>A key's bookkeeping (record <c>sales-assistant.key/{company}:{keyId}</c>).</summary>
/// <param name="OpenId">The key's open follow-up, or null.</param>
/// <param name="LatestId">The key's newest follow-up; only it can be reopened.</param>
/// <param name="Episodes">How many follow-ups the key has opened.</param>
/// <param name="LastDoneOn">The day its newest follow-up was done, or null.</param>
/// <param name="LastDismissedOn">The day its newest follow-up was dismissed, or null.</param>
[Label("en", "Earlier follow-ups"), Label("et", "Varasemad järelkontaktid")]
public sealed record FollowUpKeyState(Guid? OpenId, Guid LatestId, int Episodes, DateOnly? LastDoneOn, DateOnly? LastDismissedOn);

/// <summary>One "not relevant" of a target and kind.</summary>
/// <param name="FollowUpId">The dismissed follow-up.</param>
/// <param name="SubjectId">Its subject id, or null.</param>
/// <param name="SubjectKey">Its subject key, or null.</param>
/// <param name="DismissedOn">The day.</param>
public sealed record DismissalEntry(Guid FollowUpId, Guid? SubjectId, string? SubjectKey, DateOnly DismissedOn);

/// <summary>The dismissals of a target and kind (record <c>sales-assistant.feedback/{company}:{targetId}:{kind}</c>).</summary>
/// <param name="Dismissals">The dismissals in the 365 days up to the last writing command's date.</param>
[Label("en", "Follow-ups not relevant"), Label("et", "Mitteasjakohased järelkontaktid")]
public sealed record FollowUpFeedbackState(IReadOnlyList<DismissalEntry> Dismissals);

/// <summary>An open follow-up of an open-set bucket.</summary>
/// <param name="KeyId">Its key.</param>
/// <param name="FollowUpId">The follow-up.</param>
public sealed record OpenEntry(Guid KeyId, Guid FollowUpId);

/// <summary>One of the 16 open-set buckets of a company (record <c>sales-assistant.open/{company}:{bucket}</c>).</summary>
/// <param name="Open">The open follow-ups whose key id's <c>D</c> form starts with the bucket's hex digit.</param>
[Label("en", "Open follow-ups"), Label("et", "Avatud järelkontaktid")]
public sealed record OpenFollowUpsState(IReadOnlyList<OpenEntry> Open);
