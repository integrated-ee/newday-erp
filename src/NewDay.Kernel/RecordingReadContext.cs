using System.Diagnostics;

namespace NewDay.Kernel;

/// <summary>
/// The <see cref="IReadContext"/> the pipeline gives handlers and hooks: reads come from an
/// <see cref="IStateView"/> and every read is recorded for phase-2 validation.
/// </summary>
public sealed class RecordingReadContext : IReadContext
{
    private readonly IStateView _view;
    private readonly ModuleCatalog _catalog;
    private readonly List<RecordedRead> _reads = [];
    private readonly HashSet<StreamId> _versionReads = [];

    /// <summary>Creates a read context.</summary>
    /// <param name="context">The command context.</param>
    /// <param name="view">Where state comes from.</param>
    /// <param name="catalog">Projections and providers.</param>
    /// <param name="recentSignIn">What <see cref="RecentSignIn"/> answers: the kernel's step-up rule applied to its clock.</param>
    public RecordingReadContext(CommandContext context, IStateView view, ModuleCatalog catalog, bool recentSignIn = false)
    {
        RecentSignIn = recentSignIn;
        Context = context ?? throw new ArgumentNullException(nameof(context));
        _view = view ?? throw new ArgumentNullException(nameof(view));
        _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
    }

    /// <summary>The installed modules.</summary>
    internal ModuleCatalog Catalog => _catalog;

    /// <inheritdoc />
    public CommandContext Context { get; }

    /// <summary>
    /// True when the kernel deciding has an erasure log (spec personal-data decision 5): without one it refuses
    /// <c>person-data.erase</c> (<see cref="PersonalDataErrorCodes.ErasureLogMissing"/>). Configuration, not state: reading it records nothing.
    /// </summary>
    public bool HasErasureLog { get; init; }

    /// <summary>
    /// True for a step that an approval runs, not one submitted in the plan itself: an <c>approval.approve</c> in it runs as
    /// whoever asked for the stored plan, not as the person approving now (spec agent-journals decision 5).
    /// </summary>
    internal bool FromStoredPlan { get; init; }

    /// <summary>
    /// The plan's footprint counter (docs/specs/slice-4/period-close.md decision 17, #318), shared by every read context the
    /// runner creates for one plan; null outside a plan (no limit). A read that would take the plan over its limit is not
    /// served: it throws <see cref="PlanFootprintExceededException"/>.
    /// </summary>
    internal PlanFootprint? Footprint { get; init; }

    /// <inheritdoc />
    public bool RecentSignIn { get; }

    /// <inheritdoc />
    public string PeriodOpenerCommand => _catalog.PeriodOpenerCommand;

    /// <summary>
    /// Every read so far, in order, relative to committed state: a stream the plan itself already
    /// changed is recorded at its committed version, with the version the read observed and the earlier step that
    /// changed it (#252). A stream read with <see cref="Get{TState}"/> appears once.
    /// </summary>
    public IReadOnlyList<RecordedRead> Reads => _reads;

    /// <inheritdoc />
    public TState? Get<TState>(StreamId stream)
        where TState : class
    {
        var snapshot = Load<TState>(stream);
        RecordVersion(stream, snapshot);
        return (TState?)snapshot.State;
    }

    /// <inheritdoc />
    /// <remarks>
    /// Records nothing and counts nothing (docs/adr/0047-prefetch-hint.md): it only warms a view that can load streams
    /// together, for the reads that follow.
    /// </remarks>
    public void Prefetch(IReadOnlyCollection<StreamId> streams)
    {
        ArgumentNullException.ThrowIfNull(streams);
        if (_view is IPrefetchingView view)
        {
            view.Prefetch(streams.Where(s => s != default).Distinct().Take(IReadContext.MaxPrefetch));
        }
    }

    /// <inheritdoc />
    public (TState? State, long Version) GetWithVersion<TState>(StreamId stream)
        where TState : class
    {
        var snapshot = Load<TState>(stream);
        RecordVersion(stream, snapshot);
        return ((TState?)snapshot.State, snapshot.Version);
    }

    /// <inheritdoc />
    public TState? GetVersion<TState>(StreamId record, long version)
        where TState : class
    {
        if (!_catalog.IsRecord(record.Category))
        {
            throw new InvalidOperationException($"Category '{record.Category}' is not a versioned record category; GetVersion reads only master-data records.");
        }

        RecordVersion(record, Load<TState>(record));
        return version < 1 ? null : (TState?)_view.LoadVersion(record, version).State;
    }

    /// <inheritdoc />
    public TValue Use<TState, TValue>(StreamId stream, Func<TState?, TValue> select)
        where TState : class
    {
        ArgumentNullException.ThrowIfNull(select);
        var snapshot = Load<TState>(stream);
        var value = select((TState?)snapshot.State);
        if (!HasValueEquality(value?.GetType() ?? typeof(TValue)) || !Equals(value, select((TState?)snapshot.State)))
        {
            // A value compared by reference would never equal the value selected from state loaded
            // again in phase 2, so the command would rerun forever in the PostgreSQL kernel.
            throw new InvalidOperationException(
                $"The value read from {stream} ({typeof(TValue).Name}) has no value equality; Use needs a primitive, a string, an enum, or a record or tuple of those (no collections).");
        }

        if (_view is OverlayStateView overlay && overlay.TryGetBase(stream, out _))
        {
            // The plan itself changed this stream, so the value cannot be checked against committed
            // state; depend on the committed version instead.
            RecordVersion(stream, snapshot);
        }
        else
        {
            _reads.Add(new ValueRead(stream, value, state => select((TState?)state)));
        }

        return value;
    }

    /// <inheritdoc />
    public bool Exists(StreamId stream)
    {
        if (_catalog.StateType(stream.Category) is null)
        {
            // No installed module stores state under the category, so no such stream can exist: configuration, not state.
            return false;
        }

        // The footprint counts the name before the stream is loaded, as for every other read.
        Footprint?.Read(stream);
        var snapshot = _view.Load(stream);
        var exists = snapshot.State is not null;
        if (_view is OverlayStateView overlay && overlay.TryGetBase(stream, out _))
        {
            // An earlier step of the plan changed the stream: what this step saw is not a value of committed state, so
            // depend on the committed version, as Use does.
            RecordVersion(stream, snapshot);
        }
        else
        {
            _reads.Add(new ValueRead(stream, exists, HasState));
        }

        return exists;
    }

    /// <inheritdoc />
    public SlotDescription? DescribeSlot(string name) => _catalog.DescribeSlot(name);

    /// <inheritdoc />
    public bool TakesAttachments(string category) => _catalog.TakesAttachments(category);

    /// <summary>The read-side rule session this context asks rules for, or null on the command side (docs/specs/rule-bindings.md §3).</summary>
    internal IRuleSessionHooks? RuleHooks { get; init; }

    /// <inheritdoc />
    public TResult Provide<TRequest, TResult>(ProviderSlot<TRequest, TResult> slot, TRequest request)
    {
        ArgumentNullException.ThrowIfNull(slot);
        var providers = _catalog.SlotProviders(slot.Name, slot.Mode);
        if (slot.Mode == SlotMode.Exclusive)
        {
            return providers.Count == 0
                ? throw new MissingProviderException($"No installed module provides slot '{slot.Name}'.")
                : ((IProvider<TRequest, TResult>)providers[0]).Provide(request, this);
        }

        if (_catalog.RuleOf(slot.Name) is { } rule)
        {
            // A decision rule (docs/specs/rule-bindings.md §2): the binding is read in the command's read set (version 0
            // when absent); a read-side session answers it from the bindings it loaded.
            return RuleEngine.Provide(
                rule,
                slot,
                request,
                this,
                () => RuleHooks is { } hooks
                    ? hooks.Binding(slot.Name)
                    : Get<RuleBindingState>(RuleBindings.RecordOf(Context.Company, slot.Name))?.Provider,
                RuleHooks);
        }

        var result = slot.Initial(request);

        // What the next provider must keep, taken before its step: it may change the answer it is given in place (period-close
        // erratum #909).
        var kept = slot.KeptOf(result);
        for (var i = 0; i < providers.Count; i++)
        {
            var answer = ((IChainedProvider<TRequest, TResult>)providers[i]).Provide(request, result, this);
            IReadOnlyList<KeptAnswer> now;
            try
            {
                now = slot.KeptOf(answer);
            }
            catch (Exception e) when (!RuleEngine.PassesThrough(e))
            {
                // Its text stays out of the refusal, as a decision rule's does (RBE8): it may hold a provider's internals.
                Activity.Current?.AddException(e);
                throw new HookRefusedException(InvalidAnswer(slot.Name, _catalog.SlotProviderModule(slot.Name, i)));
            }

            if (KeptAnswer.Problem(kept, now) is { } problem)
            {
                throw new HookRefusedException(DroppedAnswer(slot.Name, _catalog.SlotProviderModule(slot.Name, i), problem));
            }

            // In such a slot no answer is the empty one, for the next provider and for whoever asked.
            result = answer is null && slot.KeepsEarlierAnswers ? slot.Initial(request) : answer;
            kept = now;
        }

        return result;
    }

    private static TypedError InvalidAnswer(string slot, string module) => new(
        KernelErrorCodes.ProviderAnswerInvalid,
        $"The module {module} gave an answer that cannot be used ({slot}).",
        rule: "provider-answer-valid",
        args: ErrorArgs.Of(("slot", slot), ("provider", module)));

    private static TypedError DroppedAnswer(string slot, string module, string problem) => new(
        KernelErrorCodes.ProviderDroppedAnswer,
        $"The module {module} removed or weakened what another module reported ({slot}): {problem}",
        rule: "earlier-answers-kept",
        args: ErrorArgs.Of(("slot", slot), ("provider", module), ("problem", problem)));

    /// <inheritdoc />
    /// <remarks>
    /// The committed rows come from the kernel store's view (<see cref="ILedgerBalanceView"/>); the plan's earlier entries
    /// from the overlay are added to them. The read records both, so phase 2 compares the committed rows alone.
    /// </remarks>
    public LedgerBalanceRows LedgerBalances(DateOnly from, DateOnly to, ClosingEntries closingEntries)
    {
        if (from > to)
        {
            throw new ArgumentException(
                FormattableString.Invariant($"A ledger balance read runs from {from:yyyy-MM-dd} to {to:yyyy-MM-dd}; from must not be after to."), nameof(from));
        }

        var overlay = _view as OverlayStateView;
        var ledger = (overlay?.Inner ?? _view) as ILedgerBalanceView
            ?? throw new NotSupportedException("This kernel's state view reads no ledger balances.");
        Footprint?.Read(Periods.Calendar(Context.Company));
        var committed = ledger.LedgerBalances(Context.Company, from, to, closingEntries);
        var rows = overlay is { JournalEntries.Count: > 0 }
            ? LedgerBalanceSums.Sum(committed.Rows, overlay.JournalEntries, from, to, closingEntries)
            : committed;
        _reads.Add(new LedgerBalanceRead(Context.Company, from, to, closingEntries, rows) { CommittedRows = committed });
        return rows;
    }

    /// <summary>
    /// Counts <paramref name="series"/> in the plan's footprint before its definition or last sequence is served; throws
    /// <see cref="PlanFootprintExceededException"/> when that would take the plan over its limit.
    /// </summary>
    internal void CountSeries(string series) => Footprint?.Series(series);

    /// <summary>Records a number draw from <paramref name="series"/>, starting after the committed sequence <paramref name="lastSequence"/>.</summary>
    internal void RecordNumber(string series, long lastSequence)
    {
        if (!_reads.OfType<NumberRead>().Any(r => r.Series == series))
        {
            Footprint?.Series(series);
            _reads.Add(new NumberRead(series, lastSequence));
        }
    }

    /// <summary>
    /// True when values of <paramref name="type"/> compare by value: primitives, strings, enums,
    /// decimals, dates, value types, and types overriding Equals (records) whose public properties are
    /// themselves of such types and not collections.
    /// </summary>
    internal static bool HasValueEquality(Type type) => HasValueEquality(type, 0);

    private static bool HasValueEquality(Type type, int depth)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        if (type.IsPrimitive || type.IsEnum || type == typeof(string) || type == typeof(decimal))
        {
            return true;
        }

        if (depth > 4 || (type != typeof(string) && typeof(System.Collections.IEnumerable).IsAssignableFrom(type)))
        {
            return false;
        }

        if (!type.IsValueType && type.GetMethod(nameof(Equals), [typeof(object)])?.DeclaringType == typeof(object))
        {
            return false;
        }

        if (type.IsValueType && type.Namespace?.StartsWith("System", StringComparison.Ordinal) == true && !type.IsGenericType)
        {
            return true; // DateOnly, Guid, DateTimeOffset, ...
        }

        return type.GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance)
                .Where(p => p.GetIndexParameters().Length == 0 && p.Name != "EqualityContract")
                .All(p => HasValueEquality(p.PropertyType, depth + 1))
            && (!type.IsGenericType || type.GetGenericArguments().All(a => HasValueEquality(a, depth + 1)));
    }

    /// <summary>The predicate of an <see cref="Exists"/> read, applied again in phase 2: the stream has a state.</summary>
    private static object? HasState(object? state) => state is not null;

    private void RecordVersion(StreamId stream, StreamSnapshot snapshot)
    {
        if (_versionReads.Add(stream))
        {
            _reads.Add(_view is OverlayStateView overlay && overlay.TryGetBase(stream, out var committed)
                ? new VersionRead(stream, committed.Version, snapshot.Version, overlay.LastStep(stream))
                : new VersionRead(stream, snapshot.Version));
        }
    }

    private StreamSnapshot Load<TState>(StreamId stream)
    {
        var stateType = _catalog.StateType(stream.Category)
            ?? throw new InvalidOperationException($"No projection is registered for stream category '{stream.Category}'.");
        if (!typeof(TState).IsAssignableFrom(stateType))
        {
            throw new InvalidOperationException($"Stream category '{stream.Category}' holds {stateType.Name}, not {typeof(TState).Name}.");
        }

        // The footprint counts the name before the stream is loaded, so the read that goes over is never served.
        Footprint?.Read(stream);
        return _view.Load(stream);
    }
}
