using NewDay.Kernel;

namespace NewDay.Modules.SalesAssistant;

// Reads of docs/specs/sales-assistant.md (#582), "Reads". Stubs of increment A, tests first. The spec names the reads and
// the list row; how a read learns the reader's person, permits and language is not in the spec, so the in-process reads
// below take them explicitly (FollowUpReader) and the registered query and endpoint fill them from the caller.

/// <summary>The names of the sales assistant's reads.</summary>
public static class SalesAssistantReadNames
{
    /// <summary>The day's list (query).</summary>
    public const string FollowUpList = "follow-up.list";

    /// <summary>A target's follow-ups of any status (query; a related list on the customer record).</summary>
    public const string FollowUpHistory = "follow-up.history";

    /// <summary>What a record would do for a day (module endpoint, MCP read tool).</summary>
    public const string FollowUpPreview = "follow-up.preview";

    /// <summary>The sales accounts (query, filter <c>customerId</c>).</summary>
    public const string SalesAccountList = "sales-account.list";

    /// <summary>The read-side operation that sees and acts on every salesperson's follow-ups (scope <c>crm.manage</c>).</summary>
    public const string ManageAll = "follow-up.manage-all";

    /// <summary>The activity read model (version 1).</summary>
    public const string Activity = "sales-assistant.activity";
}

/// <summary>Who reads: the person <c>$me</c> stands for, what they are permitted, and their language.</summary>
/// <param name="PersonId">The person (an agent's on-behalf-of), or null for an in-process read.</param>
/// <param name="Permits">Whether the reader is permitted a route operation; null permits everything.</param>
/// <param name="Language">The reader's language, <c>en</c> or <c>et</c>.</param>
public sealed record FollowUpReader(string? PersonId, Func<string, bool>? Permits, string Language = "en");

/// <summary>A row of <c>follow-up.list</c>.</summary>
/// <param name="Id">The follow-up.</param>
/// <param name="TargetKind">Customer or contact.</param>
/// <param name="TargetId">The target.</param>
/// <param name="TargetName">The target's name, read at read time.</param>
/// <param name="OwnerId">The owner, or null.</param>
/// <param name="OwnerName">The owner's name, or null.</param>
/// <param name="Kind">The kind.</param>
/// <param name="Reason">The reason built from the facts in the reader's language, day counts to the read's today.</param>
/// <param name="Score">The follow-up's score.</param>
/// <param name="RowScore">The highest score of the target's rows on the same owner's list plus 10 for each other one.</param>
/// <param name="AsOf">The day of its last record.</param>
/// <param name="TargetFollowUpIds">The ids of the target's rows on the same owner's list (open, not snoozed).</param>
public sealed record FollowUpListRow(
    Guid Id,
    TargetKind TargetKind,
    Guid TargetId,
    string TargetName,
    string? OwnerId,
    string? OwnerName,
    FollowUpKind Kind,
    string Reason,
    int Score,
    int RowScore,
    DateOnly AsOf,
    IReadOnlyList<Guid> TargetFollowUpIds);

/// <summary>A row of <c>follow-up.history</c>.</summary>
/// <param name="Id">The follow-up.</param>
/// <param name="TargetKind">Customer or contact.</param>
/// <param name="TargetId">The target.</param>
/// <param name="OwnerId">The owner, or null.</param>
/// <param name="Kind">The kind.</param>
/// <param name="Status">The status.</param>
/// <param name="OpenedOn">The day it was opened.</param>
/// <param name="ClosedOn">The day it was closed, or null.</param>
/// <param name="CloseReason">Why it was closed, or null.</param>
/// <param name="Reason">The reason text, as in the list.</param>
public sealed record FollowUpHistoryRow(
    Guid Id,
    TargetKind TargetKind,
    Guid TargetId,
    string? OwnerId,
    FollowUpKind Kind,
    FollowUpStatus Status,
    DateOnly OpenedOn,
    DateOnly? ClosedOn,
    FollowUpCloseReason? CloseReason,
    string Reason);

/// <summary>The request of <c>follow-up.preview</c>.</summary>
/// <param name="AsOf">The day; null for the read's today.</param>
/// <param name="Settings">Unsaved settings to try; null for the stored ones (enabled or not).</param>
public sealed record FollowUpPreviewRequest(DateOnly? AsOf, FollowUpSettings? Settings);

/// <summary>What a record would do with a signal.</summary>
public enum FollowUpPreviewAction
{
    /// <summary>Open a new follow-up.</summary>
    Open,

    /// <summary>Refresh the open follow-up of its key.</summary>
    Refresh,

    /// <summary>Leave the open follow-up of its key as it is.</summary>
    Unchanged,
}

/// <summary>A signal of the preview and what a record would do with it.</summary>
/// <param name="Signal">The signal.</param>
/// <param name="Action">Open, refresh or unchanged.</param>
/// <param name="FollowUpId">The open follow-up it refreshes or leaves; null for open.</param>
public sealed record FollowUpPreviewSignal(FollowUpSignal Signal, FollowUpPreviewAction Action, Guid? FollowUpId);

/// <summary>The answer of <c>follow-up.preview</c>. Writes nothing.</summary>
/// <param name="AsOf">The evaluated day.</param>
/// <param name="Signals">The signals <c>follow-up.record</c> would be given, each with its action.</param>
/// <param name="WouldResolve">The open follow-ups the record would resolve.</param>
public sealed record FollowUpPreviewResult(DateOnly AsOf, IReadOnlyList<FollowUpPreviewSignal> Signals, IReadOnlyList<Guid> WouldResolve);

/// <summary>The sales assistant's reads, in process. Pure reads: never write.</summary>
public static class FollowUpReads
{
    /// <summary>
    /// <c>follow-up.list</c>: one row per open follow-up not snoozed past the read's today, in the list's order. Filters
    /// <c>ownerId</c> (<c>$me</c>, <c>$unassigned</c>), <c>targetId</c>, <c>kind</c>. Without <c>follow-up.manage-all</c>
    /// the rows are the reader's own. More than 5000 open follow-ups is refused <c>follow-up.list-too-large</c>
    /// (<see cref="QueryRefusedException"/>).
    /// </summary>
    /// <param name="scope">The read scope; its <c>Today</c> is the read's today.</param>
    /// <param name="reader">Who reads.</param>
    /// <param name="filters">The filters, or null.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    public static Task<IReadOnlyList<FollowUpListRow>> ListAsync(ReadScope scope, FollowUpReader reader, IReadOnlyDictionary<string, string>? filters = null, CancellationToken cancellationToken = default) =>
        throw new NotImplementedException();

    /// <summary><c>follow-up.history</c>: the follow-ups of a target, any status, newest first, filtered like the list.</summary>
    /// <param name="scope">The read scope.</param>
    /// <param name="reader">Who reads.</param>
    /// <param name="filters">The filters (<c>targetId</c>, <c>ownerId</c>, <c>kind</c>), or null.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    public static Task<IReadOnlyList<FollowUpHistoryRow>> HistoryAsync(ReadScope scope, FollowUpReader reader, IReadOnlyDictionary<string, string>? filters = null, CancellationToken cancellationToken = default) =>
        throw new NotImplementedException();

    /// <summary>
    /// <c>follow-up.preview</c>: the signals <c>follow-up.record</c> would be given for the day and what it would do,
    /// filtered like the list. Works while the feature is off. Writes nothing. Refused
    /// <c>follow-up.activity-not-ready</c> when the activity read model has a fold error or another version.
    /// </summary>
    /// <param name="scope">The read scope; its <c>Rules</c> answer <c>follow-up.signals</c>.</param>
    /// <param name="reader">Who reads.</param>
    /// <param name="request">The day and the settings.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    public static Task<FollowUpPreviewResult> PreviewAsync(ReadScope scope, FollowUpReader reader, FollowUpPreviewRequest request, CancellationToken cancellationToken = default) =>
        throw new NotImplementedException();
}

/// <summary>
/// The scheduler's input of <c>follow-up.record</c> (decision 12): fills <c>asOf</c> (the occurrence's date), the signals
/// of the company's <c>follow-up.signals</c> binding and source <c>built-in</c>, naming a bound provider in the provenance
/// sources. Returns nothing to run (skipped) with <c>follow-up.disabled</c>, <c>follow-up.outside-source</c>,
/// <c>follow-up.activity-not-ready</c> or <c>follow-up.too-many-signals</c>.
/// </summary>
/// <param name="readScope">The read scope of an occurrence's company (the host builds it from its kernel).</param>
public sealed class FollowUpRecordInput(Func<ScheduledInputRequest, ReadScope> readScope) : IScheduledInput
{
    private readonly Func<ScheduledInputRequest, ReadScope> _readScope = readScope ?? throw new ArgumentNullException(nameof(readScope));

    /// <inheritdoc />
    public string Command => "follow-up.record";

    /// <inheritdoc />
    public Task<ScheduledInputResult> PrepareAsync(ScheduledInputRequest request, CancellationToken cancellationToken = default)
    {
        _ = _readScope;
        throw new NotImplementedException();
    }
}
