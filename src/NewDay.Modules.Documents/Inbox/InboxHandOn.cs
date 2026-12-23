using NewDay.Kernel;

namespace NewDay.Modules.Documents.Inbox;

/// <summary>One error of a refused hand-on, as recorded on the item: code, field and rule only, never a message (spec IN63).</summary>
/// <param name="Code">The error's stable code.</param>
/// <param name="Field">The field it names, or null.</param>
/// <param name="Rule">The rule it names, or null.</param>
public sealed record InboxHandOnError(
    [Label("en", "Code"), Label("et", "Kood")] string Code,
    [Label("en", "Field"), Label("et", "Väli")] string? Field,
    [Label("en", "Rule"), Label("et", "Reegel")] string? Rule);

/// <summary>Why an item could not be handed on (spec IN89): the refused command's name and its errors.</summary>
/// <param name="Target">The contract name of the refused command (e.g. <c>e-invoice.receive</c>).</param>
/// <param name="Errors">The errors, at most the first 50 (spec IN99).</param>
/// <param name="ErrorCount">The number of errors the refused command had; null on a refusal recorded without it.</param>
public sealed record InboxHandOnRefusal(string Target, IReadOnlyList<InboxHandOnError> Errors, int? ErrorCount = null);

/// <summary>
/// Records on an inbox item that handing it on was refused (spec docs/specs/slice-4/inbox-hand-on.md IN63, IN90). Internal:
/// run by the hand-on workers only. The item stays <see cref="InboxItemStatus.New"/>.
/// </summary>
/// <param name="CommandId">The idempotency key (<see cref="InboxIds.HandOnRefusalCommandId"/>).</param>
/// <param name="ItemId">The item.</param>
/// <param name="Target">The contract name of the refused command.</param>
/// <param name="Errors">The refusal's errors; at least one, at most the first 50 (spec IN99).</param>
/// <param name="ErrorCount">The number of errors the refused command had (at least the number recorded), or null.</param>
[ContractName("inbox.record-hand-on-refusal")]
[InternalCommand]
[Label("en", "Record hand-on refusal")]
[Label("et", "Salvesta edasisaatmise keeldumine")]
public sealed record RecordInboxHandOnRefusal(
    Guid CommandId,
    [Label("en", "Inbox item"), Label("et", "Sisendkausta kirje")] Guid ItemId,
    [Label("en", "Command"), Label("et", "Käsk")] string Target,
    [Label("en", "Errors"), Label("et", "Vead")] IReadOnlyList<InboxHandOnError> Errors,
    [Label("en", "Number of errors"), Label("et", "Vigade arv")] int? ErrorCount = null) : Command(CommandId);

/// <summary>Handing an inbox item on was refused; the item stays new (stream <see cref="InboxStreams.Item"/>).</summary>
/// <param name="ItemId">The item.</param>
/// <param name="Target">The contract name of the refused command.</param>
/// <param name="Errors">The errors, at most the first 50 (spec IN99).</param>
/// <param name="ErrorCount">The number of errors the refused command had, or null.</param>
[ContractName("inbox.hand-on-refused")]
[Label("en", "Inbox item hand-on refused")]
[Label("et", "Sisendkausta kirje edasisaatmisest keelduti")]
public sealed record InboxHandOnRefused(Guid ItemId, string Target, IReadOnlyList<InboxHandOnError> Errors, int? ErrorCount = null) : Event;

/// <summary>What a hand-on worker did with one event (spec "How it fits together").</summary>
public enum InboxHandOnOutcomeKind
{
    /// <summary>Not an <c>inbox.item-received</c> or <c>inbox.item-reopened</c>, or an item of a kind this worker does not hand on; nothing done.</summary>
    Ignored,

    /// <summary>An e-invoice was received from the item and the item completed, in one commit.</summary>
    HandedOn,

    /// <summary>A bank import proposal was recorded from the item and the item completed, in one commit.</summary>
    Proposed,

    /// <summary>The item is done or dismissed; nothing read or written.</summary>
    NotNew,

    /// <summary>The hand-on command was a retry (the kernel's duplicate, or its derived id was used); nothing written.</summary>
    AlreadyHandedOn,

    /// <summary>The hand-on was refused and the refusal recorded on the item.</summary>
    Refused,

    /// <summary>The item has a recorded refusal; nothing read or written.</summary>
    AlreadyRefused,
}

/// <summary>The result of one hand-on step.</summary>
/// <param name="Kind">What happened.</param>
/// <param name="ItemId">The item, when the event was an item's.</param>
/// <param name="Record">The record the item became (<c>category/{company}:…</c>), when handed on or proposed.</param>
/// <param name="Errors">The refusal's errors, when refused.</param>
public sealed record InboxHandOnOutcome(
    InboxHandOnOutcomeKind Kind,
    Guid? ItemId = null,
    string? Record = null,
    IReadOnlyList<TypedError>? Errors = null);

/// <summary>
/// The hand-on of inbox items (spec docs/specs/slice-4/inbox-hand-on.md): the pure check a target module's hand-on
/// command runs on the item it names, the handler of <see cref="RecordInboxHandOnRefusal"/>, and names shared by the
/// workers (spec "Provenance").
/// </summary>
public static class InboxHandOn
{
    /// <summary>The provenance source kind naming an inbox item (id: the item id "D").</summary>
    public const string ItemSource = "inbox-item";

    /// <summary>The reason a hand-on worker's commands carry in their provenance.</summary>
    public const string Reason = "Hand on an inbox item";

    /// <summary>The field of a hand-on command that names the item.</summary>
    private const string ItemField = "inboxItemId";

    private static readonly string ReopenCommand = ContractNameAttribute.Of(typeof(ReopenInboxItem))!;

    /// <summary>
    /// The pure check of a hand-on command naming an item (spec "One commit hands on and completes"), in this order: the
    /// item exists in the company (<see cref="InboxErrors.ItemNotFound"/>, <c>inboxItemId</c>), it is new and was never
    /// completed before, by a hand-on or by a person (<see cref="InboxErrors.ItemNotNew"/>, <c>inboxItemId</c>: an item
    /// completed and reopened is new for people but not for a hand-on, spec IN106), and it is the file the command carries and of
    /// <paramref name="kind"/> (<see cref="InboxErrors.HandOnMismatch"/>, <c>contentSha256</c>). Null when it may be handed on.
    /// </summary>
    /// <param name="reads">The handler's read context.</param>
    /// <param name="itemId">The item the command names.</param>
    /// <param name="contentSha256">The SHA-256 of the file the command carries.</param>
    /// <param name="kind">The kind the target module hands on (<see cref="InboundKinds"/>).</param>
    public static TypedError? Check(IReadContext reads, Guid itemId, string? contentSha256, string kind)
    {
        ArgumentNullException.ThrowIfNull(reads);
        if (reads.Get<InboxItemState>(InboxStreams.Item(reads.Context.Company, itemId)) is not { } item)
        {
            return new TypedError(InboxErrors.ItemNotFound, $"This company has no inbox item {itemId:D}.", ItemField, "item-exists");
        }

        if (item.Status != InboxItemStatus.New)
        {
            return new TypedError(
                InboxErrors.ItemNotNew,
                $"Inbox item {itemId:D} has been handled already.",
                ItemField,
                "item-new",
                new SuggestedCommand(ReopenCommand, "Reopen the item first, then handle it again."));
        }

        // Completed once (by a hand-on or a person) and reopened: a person is working it, never handed on (IN97, IN106).
        if (item.CompletedBefore)
        {
            return new TypedError(
                InboxErrors.ItemNotNew,
                $"Inbox item {itemId:D} was completed before; a person handles it now.",
                ItemField,
                "item-never-completed");
        }

        return item.ContentSha256 != contentSha256 || item.Kind != kind
            ? Mismatch("contentSha256", $"Inbox item {itemId:D} is not this file, or not of kind {kind}.")
            : null;
    }

    /// <summary>
    /// <see cref="Check(IReadContext, Guid, string?, string)"/>, then that the command reads the file in the item's
    /// recorded <paramref name="format"/> (<see cref="InboxErrors.HandOnMismatch"/>, <c>format</c>, spec IN100).
    /// </summary>
    /// <param name="reads">The handler's read context.</param>
    /// <param name="itemId">The item the command names.</param>
    /// <param name="contentSha256">The SHA-256 of the file the command carries.</param>
    /// <param name="kind">The kind the target module hands on (<see cref="InboundKinds"/>).</param>
    /// <param name="format">The format the command read the file in.</param>
    public static TypedError? Check(IReadContext reads, Guid itemId, string? contentSha256, string kind, string? format)
    {
        if (Check(reads, itemId, contentSha256, kind) is { } error)
        {
            return error;
        }

        var item = reads.Get<InboxItemState>(InboxStreams.Item(reads.Context.Company, itemId))!;
        return item.Format != format
            ? Mismatch("format", $"Inbox item {itemId:D} was recorded in the format '{item.Format}', not '{format}'.")
            : null;
    }

    /// <summary>The most errors a recorded hand-on refusal keeps (spec IN99); the refusal also records how many there were.</summary>
    public const int MaxRecordedErrors = 50;

    /// <summary>The kinds of items that are handed on (spec "How it fits together").</summary>
    public static IReadOnlyList<string> HandedOnKinds { get; } = [InboundKinds.EInvoice, InboundKinds.BankStatement];

    /// <summary>
    /// Whether the item's sender counts as authenticated (spec IN98, IN107): a mail whose DMARC result is <c>pass</c>
    /// (SPF and DKIM do not matter), or an upload or file drop recorded by a person. An upload or drop by an agent, a
    /// plugin or the system, or one whose recording actor's kind is unknown, does not count.
    /// </summary>
    /// <param name="item">The item.</param>
    public static bool SenderAuthenticated(InboxItemState item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return item.Provenance.Channel == InboundChannel.Mailbox
            ? item.Provenance.Authentication?.Dmarc == MailAuthResult.Pass
            : item.Provenance.ReceivedByKind == ActorKind.Person;
    }

    /// <summary>The event that completes an item in the hand-on's commit, naming the record it became.</summary>
    /// <param name="company">The company.</param>
    /// <param name="itemId">The item.</param>
    /// <param name="record">The record (stream) the item became.</param>
    public static EmittedEvent Completion(CompanyId company, Guid itemId, StreamId record) =>
        new(InboxStreams.Item(company, itemId), new InboxItemCompleted(itemId, record.ToString()));

    /// <summary>A hand-on mismatch on <paramref name="field"/> (spec IN67, IN79).</summary>
    /// <param name="field">The field that does not fit the item.</param>
    /// <param name="message">Why.</param>
    public static TypedError Mismatch(string field, string message) => new(InboxErrors.HandOnMismatch, message, field, "hand-on-fits-item");

    /// <summary>The handler of <see cref="RecordInboxHandOnRefusal"/> (spec IN90).</summary>
    /// <param name="command">The command.</param>
    /// <param name="reads">The read context.</param>
    internal static Decision RecordRefusal(RecordInboxHandOnRefusal command, IReadContext reads)
    {
        var stream = InboxStreams.Item(reads.Context.Company, command.ItemId);
        if (reads.Get<InboxItemState>(stream) is not { } item)
        {
            return Decision.Refuse(new TypedError(InboxErrors.ItemNotFound, $"This company has no inbox item {command.ItemId:D}.", "itemId", "item-exists"));
        }

        if (item.Status != InboxItemStatus.New)
        {
            return Decision.Refuse(new TypedError(InboxErrors.ItemNotNew, $"Inbox item {command.ItemId:D} has been handled already.", "itemId", "item-new"));
        }

        var errors = new List<TypedError>();
        if (string.IsNullOrWhiteSpace(command.Target))
        {
            errors.Add(new TypedError(InboxErrors.HandOnInvalid, "Name the refused command.", "target", "hand-on-refusal-names-command"));
        }

        if (command.Errors is not { Count: > 0 } || command.Errors.Any(e => e is null || string.IsNullOrWhiteSpace(e.Code)))
        {
            errors.Add(new TypedError(InboxErrors.HandOnInvalid, "Give at least one error, each with its code.", "errors", "hand-on-refusal-names-errors"));
        }
        else if (command.Errors.Count > MaxRecordedErrors)
        {
            errors.Add(new TypedError(
                InboxErrors.HandOnInvalid,
                $"Record at most the first {MaxRecordedErrors} errors and give their number in errorCount.",
                "errors",
                "hand-on-refusal-errors-capped"));
        }
        else if (command.ErrorCount is { } count && count < command.Errors.Count)
        {
            errors.Add(new TypedError(
                InboxErrors.HandOnInvalid, "The number of errors cannot be below the number of errors listed.", "errorCount", "hand-on-refusal-error-count"));
        }

        return errors.Count > 0
            ? Decision.Refuse(errors)
            : Decision.Emit(stream, new InboxHandOnRefused(command.ItemId, command.Target.Trim(), [.. command.Errors!], command.ErrorCount));
    }
}

/// <summary>What a hand-on worker read for one item: the company, the item and its stored bytes.</summary>
/// <param name="Company">The company.</param>
/// <param name="Item">The item, new and without a recorded refusal.</param>
/// <param name="Content">The item's bytes from the content store; only typed fields are read from them.</param>
public sealed record InboxHandOnInput(CompanyId Company, InboxItemState Item, byte[] Content);

/// <summary>What a hand-on worker issues for one item: a command and the record it makes, or the errors that refuse it.</summary>
public sealed record InboxHandOnStep
{
    private InboxHandOnStep(Command? command, StreamId? record, IReadOnlyList<TypedError>? errors)
    {
        Command = command;
        Record = record;
        Errors = errors;
    }

    /// <summary>The hand-on command, or null when refused before one could be made.</summary>
    public Command? Command { get; }

    /// <summary>The record the item becomes, with <see cref="Command"/>.</summary>
    public StreamId? Record { get; }

    /// <summary>Why no command could be made (an unreadable file), or null.</summary>
    public IReadOnlyList<TypedError>? Errors { get; }

    /// <summary>Hand the item on with <paramref name="command"/>, which completes it naming <paramref name="record"/>.</summary>
    /// <param name="command">The command.</param>
    /// <param name="record">The record.</param>
    public static InboxHandOnStep Run(Command command, StreamId record) => new(command ?? throw new ArgumentNullException(nameof(command)), record, null);

    /// <summary>The item cannot be handed on: the errors are recorded on it.</summary>
    /// <param name="errors">The errors; at least one.</param>
    public static InboxHandOnStep Refuse(IReadOnlyList<TypedError> errors) =>
        errors is { Count: > 0 } ? new(null, null, errors) : throw new ArgumentException("A refusal needs at least one error.", nameof(errors));
}

/// <summary>
/// The I/O steps every hand-on worker shares (spec "How it fits together", §4): reacts to a committed
/// <c>inbox.item-received</c> or <c>inbox.item-reopened</c> of an item of one kind only (the item's recorded kind
/// decides, design rule 7), reads the item (not new: nothing; a recorded refusal: nothing; completed once and reopened:
/// nothing, IN97), reads its stored bytes (missing or damaged: a refusal, IN88, IN93), lets the target module build its
/// command, executes it as the worker's system actor with the item, file and mail as provenance, and records a refusal
/// on the item (<c>inbox.record-hand-on-refusal</c>, derived id, at most 50 errors and their number) unless the command
/// was a retry or the item was handled meanwhile. A refusal is never retried automatically; any other failure is thrown
/// for the subscriber to retry (IN94).
/// </summary>
public sealed class InboxHandOnRunner
{
    private readonly IKernel _kernel;
    private readonly IStateStore _state;
    private readonly ContentStore _content;
    private readonly TenantId _tenant;
    private readonly Actor _actor;
    private readonly string _kind;
    private readonly string _target;
    private readonly InboxHandOnOutcomeKind _success;
    private readonly Func<CompanyId, Guid, StreamId> _record;

    /// <summary>Creates the runner of one worker.</summary>
    /// <param name="kernel">The kernel.</param>
    /// <param name="state">The state store (items, and the records items become).</param>
    /// <param name="content">The content store holding the items' bytes.</param>
    /// <param name="tenant">The tenant.</param>
    /// <param name="actor">The worker's system actor.</param>
    /// <param name="kind">The kind of items the worker hands on (<see cref="InboundKinds"/>).</param>
    /// <param name="target">The contract name of the hand-on command, as a refusal records it.</param>
    /// <param name="success">The outcome of a committed hand-on.</param>
    /// <param name="record">The record (stream) the hand-on of an item makes, from the company and item id; it exists once the item was handed on.</param>
    public InboxHandOnRunner(
        IKernel kernel,
        IStateStore state,
        ContentStore content,
        TenantId tenant,
        Actor actor,
        string kind,
        string target,
        InboxHandOnOutcomeKind success,
        Func<CompanyId, Guid, StreamId> record)
    {
        _kernel = kernel ?? throw new ArgumentNullException(nameof(kernel));
        _state = state ?? throw new ArgumentNullException(nameof(state));
        _content = content ?? throw new ArgumentNullException(nameof(content));
        _tenant = tenant;
        _actor = actor ?? throw new ArgumentNullException(nameof(actor));
        _kind = kind ?? throw new ArgumentNullException(nameof(kind));
        _target = target ?? throw new ArgumentNullException(nameof(target));
        _success = success;
        _record = record ?? throw new ArgumentNullException(nameof(record));
    }

    /// <summary>
    /// The company and item of an event a hand-on worker reacts to (<c>inbox.item-received</c> or
    /// <c>inbox.item-reopened</c> on an item stream, spec IN96), or null for any other event.
    /// </summary>
    /// <param name="recorded">The event as committed.</param>
    public static (CompanyId Company, Guid ItemId)? ItemOf(RecordedEvent recorded)
    {
        ArgumentNullException.ThrowIfNull(recorded);
        if (recorded.Stream.Category != InboxStreams.ItemCategory || DocumentStreams.CompanyOf(recorded.Stream.Key) is not { } company)
        {
            return null;
        }

        return recorded.Event switch
        {
            InboxItemReceived r => (company, r.ItemId),
            InboxItemReopened r => (company, r.ItemId),
            _ => null,
        };
    }

    /// <summary>Handles one committed event.</summary>
    /// <param name="recorded">The event as committed.</param>
    /// <param name="build">Builds the hand-on command from the item and its bytes (typed fields only), or refuses.</param>
    /// <param name="beforeStep">
    /// Asked once before the hand-on command, or before the refusal of an item for which none could be built; everything is read
    /// by then. What it throws ends the step as it is, and nothing is recorded. Not asked between a refused command and the
    /// record of its refusal. A host that runs the worker under a lease asks here whether it still has the lease (#906). Null
    /// asks nothing.
    /// </param>
    /// <param name="cancellationToken">Cancels the step.</param>
    public async Task<InboxHandOnOutcome> HandleAsync(
        RecordedEvent recorded,
        Func<InboxHandOnInput, CancellationToken, Task<InboxHandOnStep>> build,
        Func<CancellationToken, Task>? beforeStep,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(recorded);
        ArgumentNullException.ThrowIfNull(build);

        // A received item's kind is on its event; a reopened item's is read from the item (the recorded kind decides).
        if (ItemOf(recorded) is not { } found || (recorded.Event is InboxItemReceived received && received.Kind != _kind))
        {
            return new InboxHandOnOutcome(InboxHandOnOutcomeKind.Ignored);
        }

        var (company, itemId) = found;

        // Before anything, the item as it stands now: handled or refused before means nothing is read or written.
        if ((await _state.GetStateAsync(_tenant, InboxStreams.Item(company, itemId), cancellationToken).ConfigureAwait(false))?.State is not InboxItemState item
            || item.Kind != _kind)
        {
            return new InboxHandOnOutcome(InboxHandOnOutcomeKind.Ignored, itemId);
        }

        if (item.Status != InboxItemStatus.New)
        {
            return new InboxHandOnOutcome(InboxHandOnOutcomeKind.NotNew, itemId);
        }

        if (item.HandOnRefusal is not null)
        {
            return new InboxHandOnOutcome(InboxHandOnOutcomeKind.AlreadyRefused, itemId);
        }

        // Completed once and reopened (spec IN97): handed on before, the hand-on would be a retry; completed by a person,
        // the person is working the item and a hand-on could duplicate what they entered. Either way nothing is done.
        if (item.CompletedBefore)
        {
            return await _state.GetStateAsync(_tenant, _record(company, itemId), cancellationToken).ConfigureAwait(false) is not null
                ? new InboxHandOnOutcome(InboxHandOnOutcomeKind.AlreadyHandedOn, itemId)
                : new InboxHandOnOutcome(InboxHandOnOutcomeKind.NotNew, itemId);
        }

        // The content store is write-once: bytes that are missing now will not appear, and bytes that no longer hash to
        // the item's will not heal, so both are refusals (open question 10, IN93). Any other failure is thrown (IN94).
        var context = Context(company, item);
        byte[]? bytes = null;
        var unusable = new TypedError(
            InboxErrors.ContentMissing, $"The file {item.ContentSha256} of inbox item {itemId:D} is not in the content store.", "contentSha256", "content-stored");
        try
        {
            bytes = await _content.ReadAsync(_tenant, company, item.ContentSha256, cancellationToken).ConfigureAwait(false);
        }
        catch (ContentIntegrityException)
        {
            unusable = new TypedError(
                InboxErrors.ContentDamaged, $"The stored file {item.ContentSha256} of inbox item {itemId:D} does not match its hash.", "contentSha256", "content-intact");
        }

        var step = bytes is null
            ? InboxHandOnStep.Refuse([unusable])
            : await build(new InboxHandOnInput(company, item, bytes), cancellationToken).ConfigureAwait(false);
        await AskAsync(beforeStep, cancellationToken).ConfigureAwait(false);
        if (step.Command is not { } command)
        {
            return await RecordRefusalAsync(context, company, itemId, step.Errors!, cancellationToken).ConfigureAwait(false);
        }

        var result = await _kernel.ExecuteAsync(context, CommandPlan.Of(command), cancellationToken).ConfigureAwait(false);

        // kernel.locks-exhausted is of the moment, as a conflict is (period-close decision 18, IN94): not recorded on the
        // item; thrown for the subscriber to deliver the event again.
        TransientResultException.ThrowIfTransient(result);
        if (result.Duplicate)
        {
            return new InboxHandOnOutcome(InboxHandOnOutcomeKind.AlreadyHandedOn, itemId);
        }

        if (result.Committed && result.Succeeded)
        {
            return new InboxHandOnOutcome(_success, itemId, step.Record!.Value.ToString());
        }

        if (result.Errors.Any(e => e.Code == InboxErrors.ItemNotNew))
        {
            return new InboxHandOnOutcome(InboxHandOnOutcomeKind.NotNew, itemId);
        }

        return result.Errors.Any(e => e.Code == KernelErrorCodes.CommandIdReused)
            ? new InboxHandOnOutcome(InboxHandOnOutcomeKind.AlreadyHandedOn, itemId)
            : await RecordRefusalAsync(context, company, itemId, result.Errors, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Records on the item of <paramref name="recorded"/> that handing it on kept failing (<see cref="InboxErrors.HandOnFailed"/>,
    /// no field; spec IN95), as the worker's <paramref name="actor"/> with the item's derived refusal id, so nothing is
    /// left new without a sign. Nothing is done for an event that is not an item's, an item of another kind, or an item
    /// that is no longer new or has a refusal already. Returns the kernel's result, or null when nothing was issued.
    /// </summary>
    /// <param name="kernel">The kernel.</param>
    /// <param name="state">The state store (items).</param>
    /// <param name="tenant">The tenant.</param>
    /// <param name="actor">The worker's system actor.</param>
    /// <param name="kind">The kind of items the worker hands on.</param>
    /// <param name="target">The contract name of the worker's hand-on command.</param>
    /// <param name="recorded">The event whose hand-on kept failing.</param>
    /// <param name="beforeStep">Asked before the command, once the item was read; what it throws ends the call as it is. Null asks nothing.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    public static async Task<ExecutionResult?> RecordFailureAsync(
        IKernel kernel,
        IStateStore state,
        TenantId tenant,
        Actor actor,
        string kind,
        string target,
        RecordedEvent recorded,
        Func<CancellationToken, Task>? beforeStep,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(kernel);
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(actor);
        if (ItemOf(recorded) is not { } found)
        {
            return null;
        }

        var (company, itemId) = found;
        if ((await state.GetStateAsync(tenant, InboxStreams.Item(company, itemId), cancellationToken).ConfigureAwait(false))?.State is not InboxItemState item
            || item.Kind != kind
            || item.Status != InboxItemStatus.New
            || item.HandOnRefusal is not null)
        {
            return null;
        }

        var command = new RecordInboxHandOnRefusal(
            InboxIds.HandOnRefusalCommandId(tenant, company, itemId), itemId, target, [new InboxHandOnError(InboxErrors.HandOnFailed, null, "hand-on-completes")], 1);
        await AskAsync(beforeStep, cancellationToken).ConfigureAwait(false);
        return await kernel.ExecuteAsync(Context(tenant, company, actor, item), CommandPlan.Of(command), cancellationToken).ConfigureAwait(false);
    }

    private static Task AskAsync(Func<CancellationToken, Task>? beforeStep, CancellationToken cancellationToken) =>
        beforeStep?.Invoke(cancellationToken) ?? Task.CompletedTask;

    /// <summary>
    /// Records the refusal on the item: codes, fields and rules only, so no received text is copied; at most the first
    /// <see cref="InboxHandOn.MaxRecordedErrors"/> errors and their number (spec IN99).
    /// </summary>
    private async Task<InboxHandOnOutcome> RecordRefusalAsync(CommandContext context, CompanyId company, Guid itemId, IReadOnlyList<TypedError> errors, CancellationToken cancellationToken)
    {
        var command = new RecordInboxHandOnRefusal(
            InboxIds.HandOnRefusalCommandId(_tenant, company, itemId),
            itemId,
            _target,
            [.. errors.Take(InboxHandOn.MaxRecordedErrors).Select(e => new InboxHandOnError(e.Code, e.Field, e.Rule))],
            errors.Count);
        var result = await _kernel.ExecuteAsync(context, CommandPlan.Of(command), cancellationToken).ConfigureAwait(false);
        TransientResultException.ThrowIfTransient(result);
        if (result.Duplicate || result.Errors.Any(e => e.Code == KernelErrorCodes.CommandIdReused))
        {
            return new InboxHandOnOutcome(InboxHandOnOutcomeKind.AlreadyRefused, itemId);
        }

        if (result.Committed && result.Succeeded)
        {
            return new InboxHandOnOutcome(InboxHandOnOutcomeKind.Refused, itemId, Errors: errors);
        }

        return result.Errors.Any(e => e.Code == InboxErrors.ItemNotNew)
            ? new InboxHandOnOutcome(InboxHandOnOutcomeKind.NotNew, itemId)
            : throw new InvalidOperationException(
                $"Recording the refused hand-on of inbox item {itemId:D} was refused: {string.Join("; ", result.Errors.Select(e => e.Code))}");
    }

    private CommandContext Context(CompanyId company, InboxItemState item) => Context(_tenant, company, _actor, item);

    /// <summary>The worker's context: its actor, the reason, and the item, its file and (for a mail) the message as sources.</summary>
    private static CommandContext Context(TenantId tenant, CompanyId company, Actor actor, InboxItemState item)
    {
        var p = item.Provenance;
        List<SourceReference> sources =
        [
            new(InboxHandOn.ItemSource, item.ItemId.ToString("D")),
            new("file", item.ContentSha256, "sha256:" + item.ContentSha256, item.FileName),
        ];
        if (p.Channel == InboundChannel.Mailbox && p.MessageSha256 is { } raw)
        {
            sources.Add(new SourceReference(SourceIds.Email, SourceIds.OfEmail(p.MessageId, raw), "sha256:" + raw));
        }

        return new CommandContext(tenant, company, actor, Provenance: new Provenance(InboxHandOn.Reason, sources) { Vouched = true });
    }
}
