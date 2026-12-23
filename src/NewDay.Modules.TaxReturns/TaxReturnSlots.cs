using NewDay.Kernel;

namespace NewDay.Modules.TaxReturns;

/// <summary>What the definitions slot is asked: the company and its country.</summary>
/// <param name="Company">The company.</param>
/// <param name="Country">The company's country code.</param>
public sealed record TaxReturnDefinitionRequest(CompanyId Company, string Country);

/// <summary>What the format slot is asked: a format code.</summary>
/// <param name="Code">The format code.</param>
public sealed record TaxReturnFormatRequest(string Code);

/// <summary>What the channels slot is asked: the company and its country.</summary>
/// <param name="Company">The company.</param>
/// <param name="Country">The company's country code.</param>
public sealed record TaxFilingChannelRequest(CompanyId Company, string Country);

/// <summary>A channel a company may file through (its description; its I/O is an <see cref="ITaxFilingChannel"/>).</summary>
/// <param name="Code">The channel code, e.g. <c>manual</c>.</param>
/// <param name="Electronic">True when the filing worker submits the file through the channel; false when a person files by hand.</param>
/// <param name="Formats">The format codes the channel carries; null for any.</param>
public sealed record TaxFilingChannelInfo(string Code, bool Electronic, IReadOnlyList<string>? Formats);

/// <summary>What a format is given: the definition, the computed return and the filer.</summary>
/// <param name="Definition">The definition.</param>
/// <param name="Return">The computed return.</param>
/// <param name="Filer">The company as filed.</param>
public sealed record TaxReturnFormatInput(TaxReturnDefinition Definition, TaxReturn Return, TaxReturnFiler Filer);

/// <summary>A format's answer: the file, or the errors that keep it from writing one.</summary>
/// <param name="File">The file; null when <paramref name="Errors"/> is not empty.</param>
/// <param name="Errors">Typed errors (e.g. missing company data); empty on success.</param>
public sealed record TaxReturnFormatResult(TaxReturnFile? File, IReadOnlyList<TypedError> Errors);

/// <summary>Writes a computed return as the file a channel carries. Pure and deterministic: the same input gives the same bytes.</summary>
public interface ITaxReturnFormat
{
    /// <summary>The format code.</summary>
    string Code { get; }

    /// <summary>Writes the file.</summary>
    /// <param name="input">The definition, the return and the filer.</param>
    TaxReturnFormatResult Write(TaxReturnFormatInput input);
}

/// <summary>The channel codes the core knows.</summary>
public static class TaxFilingChannels
{
    /// <summary>The person downloads the file and uploads it to the authority; filing records that they did. Always offered.</summary>
    public const string Manual = "manual";
}

/// <summary>The tax return framework's extension points (spec slice-3/tax-returns). All chained.</summary>
public static partial class TaxReturnSlots
{
    /// <summary>The return definitions a company may file; starts empty (the core ships none).</summary>
    public static readonly ProviderSlot<TaxReturnDefinitionRequest, IReadOnlyList<TaxReturnDefinition>> Definitions =
        ProviderSlot.Chained<TaxReturnDefinitionRequest, IReadOnlyList<TaxReturnDefinition>>("tax-returns.definitions", _ => []);

    /// <summary>The format with a code; starts with none.</summary>
    public static readonly ProviderSlot<TaxReturnFormatRequest, ITaxReturnFormat?> Format =
        ProviderSlot.Chained<TaxReturnFormatRequest, ITaxReturnFormat?>("tax-returns.format", _ => null);

    /// <summary>The channels a company may file through; starts with <see cref="TaxFilingChannels.Manual"/> for any format.</summary>
    public static readonly ProviderSlot<TaxFilingChannelRequest, IReadOnlyList<TaxFilingChannelInfo>> Channels =
        ProviderSlot.Chained<TaxFilingChannelRequest, IReadOnlyList<TaxFilingChannelInfo>>(
            "tax-returns.channels", _ => [new TaxFilingChannelInfo(TaxFilingChannels.Manual, false, null)]);

    /// <summary>
    /// The status of one tax period, for rules outside the module that depend on it (e.g. a localization's
    /// reporting-date rule for late purchase invoices, spec K27). Starts from <see cref="TaxPeriodStatus.Open"/>; the
    /// tax returns module answers it from the period's stream (recording the read), so without the module installed
    /// every period is open. A later provider keeps the status or gives a later one (open, filed, amended): a filed period
    /// is not open again (spec period-close erratum #909).
    /// </summary>
    public static readonly ProviderSlot<TaxPeriodStatusRequest, TaxPeriodStatus> PeriodStatus =
        ProviderSlot.Chained<TaxPeriodStatusRequest, TaxPeriodStatus>(
            "tax-returns.period-status", _ => TaxPeriodStatus.Open, keeps: status => [new KeptAnswer("status of the tax period", (int)status)]);

    /// <summary>
    /// How a return's result is posted (spec slice-4/vat-settlement); starts with none: a return without a settlement
    /// setup is filed and nothing is posted.
    /// </summary>
    public static readonly ProviderSlot<TaxSettlementRequest, TaxSettlementSetup?> Settlement =
        ProviderSlot.Chained<TaxSettlementRequest, TaxSettlementSetup?>("tax-returns.settlement", _ => null);
}

/// <summary>What the period-status slot is asked: a company's period of a return.</summary>
/// <param name="Company">The company.</param>
/// <param name="ReturnCode">The return code.</param>
/// <param name="PeriodStart">The period's first day; for the period of a day, ask <c>TaxReturnVersions.PeriodOf</c>.</param>
public sealed record TaxPeriodStatusRequest(CompanyId Company, string ReturnCode, DateOnly PeriodStart);

/// <summary>What an electronic channel is given to submit.</summary>
/// <param name="Tenant">The tenant.</param>
/// <param name="Company">The company.</param>
/// <param name="ReturnCode">The return code.</param>
/// <param name="PeriodStart">The period's first day.</param>
/// <param name="FilingNo">The filing's number in the period.</param>
/// <param name="Kind">Original or amendment.</param>
/// <param name="Filer">The company as filed.</param>
/// <param name="File">The exact file stored with the filing.</param>
public sealed record TaxFilingSubmission(
    TenantId Tenant,
    CompanyId Company,
    string ReturnCode,
    DateOnly PeriodStart,
    int FilingNo,
    TaxFilingKind Kind,
    TaxReturnFiler Filer,
    TaxReturnFile File)
{
    /// <summary>
    /// The submission's idempotency key, derived from the tenant, the company, the period and the filing number (a
    /// reserved, version 8 id). A channel passes it to the authority, so a redelivered filing event that submits again
    /// after a submit whose answer was lost cannot file twice.
    /// </summary>
    public Guid SubmissionId => DerivedIds.For(
        Tenant,
        "tax-filing-submission",
        Company.Value.ToString("D"),
        ReturnCode,
        PeriodStart.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
        FilingNo.ToString(System.Globalization.CultureInfo.InvariantCulture));
}

/// <summary>What the authority answered.</summary>
/// <param name="Outcome">Accepted, rejected or failed.</param>
/// <param name="Reference">The authority's reference of an accepted filing, or null.</param>
/// <param name="Problems">Problem codes of a rejection or failure; empty when accepted.</param>
public sealed record TaxFilingReceipt(TaxFilingOutcome Outcome, string? Reference, IReadOnlyList<string> Problems);

/// <summary>What the authority knows of a submission (<see cref="ITaxFilingChannel.FindAsync"/>, spec durable-filing-answer).</summary>
public enum TaxFilingLookupState
{
    /// <summary>The authority does not know the submission and will never act on it.</summary>
    Unknown,

    /// <summary>The authority received the submission and has not answered yet.</summary>
    InProgress,

    /// <summary>The authority answered the submission.</summary>
    Answered,
}

/// <summary>
/// The answer of <see cref="ITaxFilingChannel.FindAsync"/>: made only through <see cref="Unknown"/>,
/// <see cref="InProgress"/> and <see cref="Answered"/>, so an answered lookup always carries its receipt.
/// </summary>
public sealed record TaxFilingLookup
{
    private TaxFilingLookup(TaxFilingLookupState state, TaxFilingReceipt? receipt)
    {
        State = state;
        Receipt = receipt;
    }

    /// <summary>The authority does not know the submission.</summary>
    public static TaxFilingLookup Unknown { get; } = new(TaxFilingLookupState.Unknown, null);

    /// <summary>The authority received the submission and has not answered yet.</summary>
    public static TaxFilingLookup InProgress { get; } = new(TaxFilingLookupState.InProgress, null);

    /// <summary>Unknown, in progress or answered.</summary>
    public TaxFilingLookupState State { get; }

    /// <summary>The authority's answer when <see cref="TaxFilingLookupState.Answered"/>; otherwise null.</summary>
    public TaxFilingReceipt? Receipt { get; }

    /// <summary>The authority answered the submission with <paramref name="receipt"/>.</summary>
    /// <param name="receipt">The answer.</param>
    public static TaxFilingLookup Answered(TaxFilingReceipt receipt)
    {
        ArgumentNullException.ThrowIfNull(receipt);
        return new(TaxFilingLookupState.Answered, receipt);
    }
}

/// <summary>Whether a submission that failed reached the authority (spec durable-filing-answer, the channel side).</summary>
public enum TaxFilingDelivery
{
    /// <summary>The channel knows for certain the authority did not receive it (nothing was sent).</summary>
    NotReceived,

    /// <summary>The authority may have received it (a timeout, a reset after sending).</summary>
    Unknown,
}

/// <summary>
/// Thrown by <see cref="ITaxFilingChannel.SubmitAsync"/> when a submission fails, with whether it reached the authority.
/// Any other exception of a submission counts as <see cref="TaxFilingDelivery.Unknown"/>.
/// </summary>
public sealed class TaxFilingSubmissionException : Exception
{
    /// <summary>Creates the exception (delivery unknown).</summary>
    public TaxFilingSubmissionException()
    {
    }

    /// <summary>Creates the exception with a message (delivery unknown).</summary>
    /// <param name="message">What failed.</param>
    public TaxFilingSubmissionException(string message)
        : base(message)
    {
    }

    /// <summary>Creates the exception with a message and its cause (delivery unknown).</summary>
    /// <param name="message">What failed.</param>
    /// <param name="innerException">The cause.</param>
    public TaxFilingSubmissionException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    /// <summary>Creates the exception.</summary>
    /// <param name="delivery">Whether the authority may have received the submission.</param>
    /// <param name="message">What failed.</param>
    public TaxFilingSubmissionException(TaxFilingDelivery delivery, string message)
        : base(message) => Delivery = delivery;

    /// <summary>Creates the exception with its cause.</summary>
    /// <param name="delivery">Whether the authority may have received the submission.</param>
    /// <param name="message">What failed.</param>
    /// <param name="innerException">The cause.</param>
    public TaxFilingSubmissionException(TaxFilingDelivery delivery, string message, Exception innerException)
        : base(message, innerException) => Delivery = delivery;

    /// <summary>Whether the authority may have received the submission.</summary>
    public TaxFilingDelivery Delivery { get; } = TaxFilingDelivery.Unknown;
}

/// <summary>Why the filing worker deferred a delivery (<see cref="TaxFilingDeferredException.Reason"/>).</summary>
public enum TaxFilingDeferral
{
    /// <summary>The channel's query failed: the authority cannot be asked.</summary>
    QueryFailed,

    /// <summary>The authority received the submission and has not answered yet.</summary>
    InProgress,

    /// <summary>The submission failed with an unknown delivery and the authority does not know it (yet).</summary>
    UnknownDelivery,
}

/// <summary>
/// Thrown by <see cref="TaxFilingWorker"/> when it defers a delivery (spec durable-filing-answer): the authority could
/// not say what it has of the submission, so nothing was submitted or recorded, the filing stays pending and the
/// subscriber delivers the event again after its back-off.
/// </summary>
public sealed class TaxFilingDeferredException : Exception
{
    /// <summary>Creates the exception.</summary>
    public TaxFilingDeferredException()
    {
    }

    /// <summary>Creates the exception with a message.</summary>
    /// <param name="message">Why the delivery was deferred.</param>
    public TaxFilingDeferredException(string message)
        : base(message)
    {
    }

    /// <summary>Creates the exception with a message and its cause.</summary>
    /// <param name="message">Why the delivery was deferred.</param>
    /// <param name="innerException">The cause.</param>
    public TaxFilingDeferredException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    /// <summary>Creates the exception for a deferred submission.</summary>
    /// <param name="message">Why the delivery was deferred.</param>
    /// <param name="submission">The submission that stays pending.</param>
    /// <param name="reason">Why.</param>
    /// <param name="innerException">The cause, or null.</param>
    public TaxFilingDeferredException(string message, TaxFilingSubmission submission, TaxFilingDeferral reason, Exception? innerException)
        : base(message, innerException)
    {
        Submission = submission;
        Reason = reason;
    }

    /// <summary>The submission that stays pending, or null.</summary>
    public TaxFilingSubmission? Submission { get; }

    /// <summary>Why the delivery was deferred.</summary>
    public TaxFilingDeferral Reason { get; } = TaxFilingDeferral.QueryFailed;
}

/// <summary>
/// The I/O of an electronic filing channel. Only the filing worker calls it, after a filing committed; handlers never
/// do. Registered by the server (a local fake in development).
/// </summary>
public interface ITaxFilingChannel
{
    /// <summary>The channel code, as in <see cref="TaxFilingChannelInfo.Code"/>.</summary>
    string Code { get; }

    /// <summary>
    /// Submits the file and returns the authority's answer. Pass <see cref="TaxFilingSubmission.SubmissionId"/> to the
    /// authority as the idempotency key. On failure throw <see cref="TaxFilingSubmissionException"/> with
    /// <see cref="TaxFilingDelivery.NotReceived"/> only when the authority certainly did not receive it; any other
    /// failure counts as <see cref="TaxFilingDelivery.Unknown"/>.
    /// </summary>
    /// <param name="submission">The filing.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    Task<TaxFilingReceipt> SubmitAsync(TaxFilingSubmission submission, CancellationToken cancellationToken);

    /// <summary>
    /// Asks the authority what it knows of <paramref name="submission"/>: <see cref="TaxFilingLookup.Unknown"/>,
    /// <see cref="TaxFilingLookup.InProgress"/> or <see cref="TaxFilingLookup.Answered"/>. Answers from a submission the
    /// authority holds only when both its <see cref="TaxFilingSubmission.SubmissionId"/> and its exact file hash
    /// (<see cref="TaxReturnFile.Hash"/>) match; otherwise <see cref="TaxFilingLookup.Unknown"/>. Never matches on company
    /// or period (the whole submission is passed for a channel whose query needs the company's codes). Must see every submission the
    /// authority will ever act on. Idempotent; files nothing; throws when the authority cannot be reached. The worker
    /// asks before every submission, so a restart never submits a filing twice (spec durable-filing-answer §2).
    /// </summary>
    /// <param name="submission">The filing, as it would be submitted.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    Task<TaxFilingLookup> FindAsync(TaxFilingSubmission submission, CancellationToken cancellationToken);
}
