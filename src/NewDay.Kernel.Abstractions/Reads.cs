namespace NewDay.Kernel;

/// <summary>
/// Everything a handler, validator, defaulter, contributor or provider may know: the command's
/// context and the state it reads. It is the "state in" of a pure handler (design rule 2): there is
/// no clock, no randomness and no I/O besides these reads.
/// <para>
/// Every read is recorded in the read set. The kernel runs the handler on a snapshot (phase 1), then
/// in the commit transaction checks that nothing it read has changed (phase 2) and reruns the command
/// if something did. Two kinds of read exist:
/// </para>
/// <list type="bullet">
/// <item><see cref="Get{TState}"/> records the stream's version: any later event in the stream
/// invalidates the read. Use it for the rows a command decides on (customer, item, stock).</item>
/// <item><see cref="Use{TState, TValue}"/> records only the value selected from the state: a change
/// elsewhere in the stream does not invalidate it. Use it for read-mostly data (exchange rates,
/// periods, settings), so that, for example, a rate import reruns only commands whose rate changed.</item>
/// </list>
/// </summary>
public interface IReadContext
{
    /// <summary>Tenant, company and actor of the command.</summary>
    CommandContext Context { get; }

    /// <summary>
    /// The contract name of the command that opens the periods a date needs, to suggest with <c>period.not-open</c>:
    /// the one a module named with <see cref="IModuleBuilder.PeriodOpener{TCommand}"/> (e.g. finance's fiscal year),
    /// else the kernel's <c>period.open</c>. Part of the catalog, not of the state: reading it records nothing.
    /// </summary>
    string PeriodOpenerCommand => ContractNameAttribute.Of(typeof(OpenPeriod))!;

    /// <summary>
    /// Reads the current state of a stream, as folded by the projection registered for its category,
    /// and records the stream version. Returns null when the stream has no events; that absence is
    /// recorded too, so a concurrent creation invalidates the read.
    /// </summary>
    /// <typeparam name="TState">The state type registered for the stream's category.</typeparam>
    /// <param name="stream">The stream.</param>
    /// <exception cref="InvalidOperationException">No projection is registered for the category, or it has another state type.</exception>
    TState? Get<TState>(StreamId stream)
        where TState : class;

    /// <summary>
    /// A hint that the code is about to read these streams, so that a store which pays a round trip per read loads them
    /// together (docs/adr/0047-prefetch-hint.md). It changes how fast the reads are, never what they answer: nothing is
    /// recorded, nothing counts towards the plan's footprint, and a stream named here and not read has no effect, whatever
    /// it holds. Reads with or without the hint give the same state, read set, conflicts and outcome. Name the streams that
    /// will nearly always be read; more than <see cref="MaxPrefetch"/> are paged by the caller, since only the first
    /// <see cref="MaxPrefetch"/> distinct ones are loaded. A context that has nothing to gain (the in-memory kernel, a test
    /// double) ignores it, which is what this default does.
    /// </summary>
    /// <param name="streams">The streams, in any order; duplicates and streams already read cost nothing. Not null.</param>
    /// <exception cref="ArgumentNullException"><paramref name="streams"/> is null (the kernels' contexts).</exception>
    void Prefetch(IReadOnlyCollection<StreamId> streams)
    {
    }

    /// <summary>The most distinct streams one <see cref="Prefetch"/> loads; the rest of the list is read one by one as without it.</summary>
    const int MaxPrefetch = 1000;

    /// <summary>
    /// Reads a stream's state as <see cref="Get{TState}"/> does, and records the read the same way, with the stream's
    /// version: the number of events it holds, or saves for a record (0 when it has none), as this command sees it. For a command that checks
    /// an earlier read of the stream is still current (e.g. a saved planning proposal that changes a draft order, #610)
    /// without folding a counter into the state, which states stored before the counter existed would lack.
    /// </summary>
    /// <typeparam name="TState">The state type registered for the stream's category.</typeparam>
    /// <param name="stream">The stream.</param>
    /// <exception cref="InvalidOperationException">No projection is registered for the category, or it has another state type.</exception>
    /// <exception cref="NotSupportedException">This read context reads no stream versions.</exception>
    (TState? State, long Version) GetWithVersion<TState>(StreamId stream)
        where TState : class =>
        throw new NotSupportedException("This read context reads no stream versions.");

    /// <summary>
    /// Reads an earlier version of a versioned master-data record (<see cref="IModuleBuilder.Record{TState}"/>),
    /// e.g. to set it back. Returns null when the record has no such version. Records the record's
    /// current version, like <see cref="Get{TState}"/>: versions up to it never change, so a decision
    /// on them stays valid while the record does not move.
    /// </summary>
    /// <typeparam name="TState">The state type registered for the record's category.</typeparam>
    /// <param name="record">The record.</param>
    /// <param name="version">The version, from 1.</param>
    /// <exception cref="InvalidOperationException">The category is not a record category, or it has another state type.</exception>
    TState? GetVersion<TState>(StreamId record, long version)
        where TState : class;

    /// <summary>
    /// Reads a value derived from a stream's state and records only that value. In phase 2 the kernel
    /// applies <paramref name="select"/> to the current state again and compares the results with
    /// <see cref="EqualityComparer{T}.Default"/>, so <typeparamref name="TValue"/> must have value
    /// equality (a primitive, a record without collections, or a tuple of those) and
    /// <paramref name="select"/> must be pure.
    /// </summary>
    /// <typeparam name="TState">The state type registered for the stream's category.</typeparam>
    /// <typeparam name="TValue">The type of the value used.</typeparam>
    /// <param name="stream">The stream.</param>
    /// <param name="select">A pure function from the state (null when the stream is empty) to the value used.</param>
    TValue Use<TState, TValue>(StreamId stream, Func<TState?, TValue> select)
        where TState : class;

    /// <summary>
    /// True when <paramref name="stream"/> has a state as this command sees it, earlier steps of the plan included: a
    /// record or document exists once its stream has folded state, also when that state says it is archived or removed
    /// (#407). Needs no state type. Recorded as a predicate, a <see cref="ValueRead"/> of "exists" as
    /// <see cref="Use{TState, TValue}"/> records one, not as the stream's version: a later event in the stream or a new
    /// version of the record leaves the decision valid; only the stream appearing or disappearing invalidates it. A stream
    /// an earlier step of the plan changed is recorded at its committed version instead, as <see cref="Use{TState, TValue}"/>
    /// does (that step's own write depends on the same version). The kernel's contexts answer false for a category no
    /// installed module stores state under, and record nothing; a context that does not implement it reads through
    /// <see cref="Use{TState, TValue}"/>.
    /// <para>
    /// It says that a stream has state, not which command created it. A command that names a record an earlier step of
    /// its plan creates is safe only when the caller chose the record's key (the id of a customer, vendor, project
    /// entry or inbound e-invoice). When the key is a number that a posting draws, the caller can only name the number
    /// it expects. If another plan takes that number before this plan commits, the plan is decided again, its posting
    /// draws the next number, and the stream the command names exists: it is the other plan's record, and this read
    /// cannot tell (file-upload decision 4).
    /// </para>
    /// </summary>
    /// <param name="stream">The stream.</param>
    bool Exists(StreamId stream) => Use<object, bool>(stream, static state => state is not null);

    /// <summary>
    /// Asks the providers registered for <paramref name="slot"/> for a result: the one provider of an
    /// exclusive slot, or every provider of a chained slot in registration order. Providers read
    /// through this same context, so their reads are recorded with the handler's.
    /// </summary>
    /// <typeparam name="TRequest">The slot's request type.</typeparam>
    /// <typeparam name="TResult">The slot's result type.</typeparam>
    /// <param name="slot">The slot.</param>
    /// <param name="request">The request.</param>
    /// <exception cref="InvalidOperationException">An exclusive slot has no provider.</exception>
    TResult Provide<TRequest, TResult>(ProviderSlot<TRequest, TResult> slot, TRequest request);

    /// <summary>
    /// Describes a provider slot from the catalog (docs/specs/rule-bindings.md decision 16): its mode, whether it is a
    /// decision rule and its named rule providers; null for a name no module declares a rule or registers a provider on.
    /// Configuration, not state: reading it records nothing. A context without a catalog knows no slot (null).
    /// </summary>
    /// <param name="name">The slot name, e.g. <c>planning.sourcing</c>.</param>
    SlotDescription? DescribeSlot(string name) => null;

    /// <summary>
    /// True when a record read of an installed module shows attachments on records of <paramref name="category"/>
    /// (<see cref="RecordReadDefinition.Attachments"/>): the records a file may be attached to (#407). Each module says it
    /// for its own record types; there is no list in the core. Part of the catalog, not of the state: reading it records
    /// nothing.
    /// </summary>
    /// <param name="category">A stream category, e.g. the category of a record read's <c>stream</c>.</param>
    /// <exception cref="NotSupportedException">This read context knows no record reads (it has no catalog).</exception>
    bool TakesAttachments(string category) =>
        throw new NotSupportedException("This read context knows no record reads.");

    /// <summary>
    /// True when the actor is a person who signed in within <see cref="RequiresRecentSignInAttribute.Window"/> of the
    /// kernel's clock: the rule of <see cref="RequiresRecentSignInAttribute"/>, for a handler whose step-up depends on
    /// what the command changes (spec seller-master-data decision 12), which refuses with
    /// <see cref="RequiresRecentSignInAttribute.Refusal"/>. The kernel computes it once per plan from its clock, so the
    /// handler stays pure (no clock); simulate and execute see the same value. Part of the context, not of the state:
    /// reading it records nothing. False outside the kernel's pipeline and for non-persons.
    /// </summary>
    bool RecentSignIn => false;

    /// <summary>
    /// The net per (account, global slots 1–4) of the company's primary ledger over [<paramref name="from"/>,
    /// <paramref name="to"/>], earlier steps of the plan included, non-zero keys only, sorted by account and then the
    /// slots (null first, then ordinal) (docs/specs/year-end-close.md decision 18). Recorded as a
    /// <see cref="LedgerBalanceRead"/>, which phase 2 re-queries under the company's period calendar held exclusively.
    /// </summary>
    /// <param name="from">The first posting date.</param>
    /// <param name="to">The last posting date; not before <paramref name="from"/>.</param>
    /// <param name="closingEntries">Which entries count by their closing mark.</param>
    /// <exception cref="ArgumentException"><paramref name="from"/> is after <paramref name="to"/> (a bug in the handler).</exception>
    /// <exception cref="NotSupportedException">The read context reads no ledger (a test double); the kernels' contexts do.</exception>
    LedgerBalanceRows LedgerBalances(DateOnly from, DateOnly to, ClosingEntries closingEntries) =>
        throw new NotSupportedException("This read context reads no ledger balances.");
}

/// <summary>
/// Pure reads over committed state outside a command (spec seller-master-data decision 14): a worker that renders
/// committed documents runs the same read code a handler would (slots included), on one consistent snapshot. Nothing is
/// recorded or written.
/// </summary>
public interface ICommittedReads
{
    /// <summary>Runs <paramref name="read"/> with a read context over committed state.</summary>
    /// <typeparam name="T">The result type.</typeparam>
    /// <param name="context">The tenant, company and actor the reads run as.</param>
    /// <param name="read">A pure function of the read context.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    Task<T> ReadCommittedAsync<T>(CommandContext context, Func<IReadContext, T> read, CancellationToken cancellationToken = default);
}

/// <summary>
/// One entry of a command's read set, as recorded by <see cref="IReadContext"/>. Every entry is
/// relative to the committed state the plan was decided on, even when an earlier step of the same
/// plan changed the stream, so the kernel can validate a whole plan in one pass.
/// </summary>
public abstract class RecordedRead
{
    private protected RecordedRead(StreamId stream) => Stream = stream;

    /// <summary>The stream that was read.</summary>
    public StreamId Stream { get; }
}

/// <summary>A <see cref="IReadContext.Get{TState}"/> read: valid while the stream is still at <see cref="Version"/>.</summary>
public sealed class VersionRead : RecordedRead
{
    /// <summary>Records a version read of committed state (no earlier step of the plan changed the stream).</summary>
    /// <param name="stream">The stream.</param>
    /// <param name="version">The version read; 0 means the stream had no events.</param>
    public VersionRead(StreamId stream, long version)
        : this(stream, version, version, null)
    {
    }

    /// <summary>Records a version read of a stream that an earlier step of the same plan may have changed (#252).</summary>
    /// <param name="stream">The stream.</param>
    /// <param name="version">The committed version the plan was decided on; 0 means the stream had no events.</param>
    /// <param name="observedVersion">The version the handler saw, earlier steps of the plan included.</param>
    /// <param name="planStep">The last earlier step (from 0) of the plan that appended to the stream, or null.</param>
    public VersionRead(StreamId stream, long version, long observedVersion, int? planStep)
        : base(stream)
    {
        Version = version;
        ObservedVersion = observedVersion;
        PlanStep = planStep;
    }

    /// <summary>The committed version the plan was decided on; 0 means the stream had no events. Phase 2 checks this one.</summary>
    public long Version { get; }

    /// <summary>The version the handler saw: <see cref="Version"/> plus the events earlier steps of the plan appended. The audit records it.</summary>
    public long ObservedVersion { get; }

    /// <summary>The last earlier step (from 0) of the plan that appended to the stream; null when none did.</summary>
    public int? PlanStep { get; }

    /// <inheritdoc />
    public override string ToString() => FormattableString.Invariant($"{Stream}@{Version}");
}

/// <summary>A <see cref="IReadContext.Use{TState, TValue}"/> read: valid while the selected value is unchanged.</summary>
public sealed class ValueRead : RecordedRead
{
    private readonly Func<object?, object?> _reselect;

    /// <summary>Records a value read.</summary>
    /// <param name="stream">The stream.</param>
    /// <param name="value">The value the handler used.</param>
    /// <param name="reselect">Applies the handler's selector to a state; the kernel calls it in phase 2.</param>
    public ValueRead(StreamId stream, object? value, Func<object?, object?> reselect)
        : base(stream)
    {
        Value = value;
        _reselect = reselect ?? throw new ArgumentNullException(nameof(reselect));
    }

    /// <summary>The value the handler used.</summary>
    public object? Value { get; }

    /// <summary>True when selecting from <paramref name="currentState"/> still gives <see cref="Value"/>.</summary>
    /// <param name="currentState">The stream's current state, or null when it has no events.</param>
    public bool StillHolds(object? currentState) => Equals(Value, _reselect(currentState));

    /// <inheritdoc />
    public override string ToString() => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{Stream}={Value}");
}

/// <summary>
/// A number draw: the decision used the number after <see cref="LastSequence"/> in <see cref="Series"/>.
/// Valid while the series' last committed sequence is unchanged; phase 2 checks it under the series lock.
/// </summary>
public sealed class NumberRead : RecordedRead
{
    /// <summary>The stream category under which number series appear in read sets.</summary>
    public const string Category = "number-series";

    /// <summary>Records a number draw.</summary>
    /// <param name="series">The series code.</param>
    /// <param name="lastSequence">The last committed sequence the draw started from.</param>
    public NumberRead(string series, long lastSequence)
        : base(StreamId.For(Category, series))
    {
        Series = series;
        LastSequence = lastSequence;
    }

    /// <summary>The series code.</summary>
    public string Series { get; }

    /// <summary>The last committed sequence the draw started from.</summary>
    public long LastSequence { get; }

    /// <inheritdoc />
    public override string ToString() => FormattableString.Invariant($"{Stream}#{LastSequence}");
}
