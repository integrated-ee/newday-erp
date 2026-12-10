namespace NewDay.Kernel;

/// <summary>
/// The kernel's synchronous indexes of approvals and notices (spec docs/specs/slice-4/policy-engine.md decisions 10 and
/// 13, review 2 Dec): one queue row per open approval or notice, listed newest first by the list index
/// <see cref="QueueIndex"/> partitioned by company, so <c>GET /queue</c> reads its open items only and recording one item
/// never rewrites another; and the approval each stored command id waits in, so a command id waits in one pending
/// approval at most.
/// </summary>
public static class PolicyIndexes
{
    /// <summary>The category of the queue rows, one per approval or notice: <c>queue-item/{company}:{id}</c>.</summary>
    public const string QueueCategory = "queue-item";

    /// <summary>The list index of the open queue rows, partitioned by company, sorted by when each was raised.</summary>
    public const string QueueIndex = "approval.queue";

    /// <summary>The category of the stored command rows: <c>approval-command/{company}:{commandId}</c>.</summary>
    public const string PendingCommandCategory = "approval-command";

    /// <summary>The events that change a queue row.</summary>
    public static IReadOnlyCollection<Type> QueueEvents { get; } =
        [typeof(QueueItemOpened), typeof(ApprovalApproved), typeof(ApprovalRejected), typeof(NoticeDismissed)];

    /// <summary>The row naming the approval a command id was stored in.</summary>
    /// <param name="company">The company.</param>
    /// <param name="commandId">The stored command's id.</param>
    public static StreamId PendingCommand(CompanyId company, Guid commandId) => StreamId.For(PendingCommandCategory, $"{company}:{commandId:D}");

    /// <summary>The queue row of an approval or notice stream: the same key, <c>{company}:{id}</c>.</summary>
    internal static string? QueueKey(StreamId stream, Event e) => stream.Key;

    /// <summary>The queue row's fold: opened when the item is raised, closed when it is decided or dismissed.</summary>
    internal static QueueItemState? ApplyQueue(QueueItemState? item, SyncFoldInput input) => input.Event switch
    {
        QueueItemOpened o => new QueueItemState(o.Id, o.Status, o.Commands, o.Actor, o.OpenedAt, Open: true),
        ApprovalApproved or ApprovalRejected or NoticeDismissed when item is not null => item with { Open = false },
        _ => item,
    };

    /// <summary>An open queue row's entry: in its company's partition, by when it was raised.</summary>
    internal static IReadOnlyList<ListIndexEntry> QueueEntries(StreamId row, QueueItemState item) =>
        item.Open ? [new ListIndexEntry(ListKeys.Company(row), ListKeys.Moment(item.OpenedAt))] : [];

    /// <summary>The stored command rows an approval request writes: one per stored command id.</summary>
    internal static IReadOnlyList<string> PendingCommandKeys(StreamId stream, ApprovalRequested requested) =>
        CompanyOf(stream) is { } company
            ? [.. requested.Steps.Select(s => s.Input.TryGetProperty("commandId", out var id) && id.TryGetGuid(out var guid) ? $"{company}:{guid:D}" : null).OfType<string>()]
            : [];

    /// <summary>The company of an approval or notice stream key, <c>{company}:{id}</c>.</summary>
    private static string? CompanyOf(StreamId stream)
    {
        var colon = stream.Key.IndexOf(':', StringComparison.Ordinal);
        return colon > 0 ? stream.Key[..colon] : null;
    }
}

/// <summary>
/// An approval or notice joined its company's queue (in the approval's or notice's own stream, after
/// <see cref="ApprovalRequested"/> or <see cref="NoticeRaised"/>). The kernel writes it with its clock, so the queue lists
/// items newest first; it is bookkeeping of the kernel, not shown in a plan's steps.
/// </summary>
/// <param name="Id">The approval or notice id.</param>
/// <param name="Status"><see cref="QueueItemState.Waiting"/> for an approval, <see cref="QueueItemState.Notice"/> for a notice.</param>
/// <param name="Commands">The plan's contract names, in order.</param>
/// <param name="Actor">The actor that submitted or ran the plan.</param>
/// <param name="OpenedAt">When it was raised (UTC), by the kernel's clock.</param>
/// <param name="Decision">The plan's policy decision, so a retry of a committed plan returns it as the first execution did.</param>
[ContractName("queue.item-opened")]
[Label("en", "Queue item opened")]
[Label("et", "Järjekorda lisatud")]
public sealed record QueueItemOpened(Guid Id, string Status, IReadOnlyList<string> Commands, Actor Actor, DateTimeOffset OpenedAt, PolicyDecision? Decision = null) : Event;

/// <summary>A queue row: one approval or notice of a company.</summary>
/// <param name="Id">The approval or notice id.</param>
/// <param name="Status"><see cref="Waiting"/> for an approval, <see cref="Notice"/> for a notice.</param>
/// <param name="Commands">The plan's contract names, in order.</param>
/// <param name="Actor">The actor that submitted or ran the plan.</param>
/// <param name="OpenedAt">When it was raised (UTC).</param>
/// <param name="Open">False once decided or dismissed.</param>
public sealed record QueueItemState(Guid Id, string Status, IReadOnlyList<string> Commands, Actor Actor, DateTimeOffset OpenedAt, bool Open)
{
    /// <summary>The status of a pending approval.</summary>
    public const string Waiting = "waiting";

    /// <summary>The status of an open notice.</summary>
    public const string Notice = "notice";
}

/// <summary>The approval a stored command id was last stored in.</summary>
/// <param name="ApprovalId">The approval.</param>
public sealed record PendingCommand(Guid ApprovalId);
