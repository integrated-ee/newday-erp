using System.Globalization;

namespace NewDay.Kernel;

/// <summary>A stream's state as folded by its projection, and its version (the number of events; 0 when empty).</summary>
/// <param name="State">The state, or null when the stream is empty.</param>
/// <param name="Version">The stream version.</param>
public readonly record struct StreamSnapshot(object? State, long Version)
{
    /// <summary>The snapshot of a stream with no events.</summary>
    public static StreamSnapshot Empty => default;
}

/// <summary>
/// Read access to stream state, as a kernel store provides it to the pipeline: an in-memory
/// dictionary in tests, a REPEATABLE READ snapshot of the projection tables in PostgreSQL.
/// Reads are synchronous because handlers are synchronous pure functions.
/// </summary>
public interface IStateView
{
    /// <summary>Loads a stream's state and version; <see cref="StreamSnapshot.Empty"/> when it has no events.</summary>
    /// <param name="stream">The stream.</param>
    StreamSnapshot Load(StreamId stream);

    /// <summary>
    /// Loads one committed version of a versioned master-data record; <see cref="StreamSnapshot.Empty"/>
    /// when the record has no such version. Versions never change once committed.
    /// </summary>
    /// <param name="record">The record.</param>
    /// <param name="version">The version, from 1.</param>
    StreamSnapshot LoadVersion(StreamId record, long version);
}

/// <summary>
/// A view that can load several streams in one round trip. It only warms the view's cache: what a later
/// <see cref="IStateView.Load"/> answers does not depend on it, and nothing is recorded as read. A stream prefetched and
/// never loaded has no effect: its state is not even deserialized, so it neither fails nor asks for a personal data key.
/// </summary>
internal interface IPrefetchingView
{
    /// <summary>Loads the streams the view has not loaded yet, together.</summary>
    /// <param name="streams">Streams about to be loaded.</param>
    void Prefetch(IEnumerable<StreamId> streams);
}

/// <summary>
/// A view over another view plus events and record versions not yet committed, folded with the
/// catalog's projections (the event's own stream and every synchronous projection row it touches).
/// Steps of a plan run on it, so a later step sees an earlier step's effects.
/// </summary>
public sealed class OverlayStateView : IStateView, IPrefetchingView
{
    private readonly IStateView _inner;
    private readonly ModuleCatalog _catalog;
    private readonly Dictionary<StreamId, StreamSnapshot> _changed = [];
    private readonly Dictionary<StreamId, StreamSnapshot> _base = [];
    private readonly List<PendingEvent> _pending = [];
    private readonly List<PendingRecord> _records = [];
    private readonly Dictionary<(StreamId Record, long Version), object> _versions = [];
    private readonly List<StreamId> _projected = [];
    private readonly Dictionary<StreamId, int> _lastStep = [];
    private readonly List<JournalEntry> _entries = [];

    /// <summary>Creates an overlay.</summary>
    /// <param name="inner">The committed state.</param>
    /// <param name="catalog">Projections to fold events with.</param>
    public OverlayStateView(IStateView inner, ModuleCatalog catalog)
    {
        _inner = inner ?? throw new ArgumentNullException(nameof(inner));
        _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
    }

    /// <summary>The committed view under this overlay.</summary>
    public IStateView Inner => _inner;

    /// <summary>The journal entries the plan's steps posted so far, in order (docs/specs/year-end-close.md decision 18).</summary>
    public IReadOnlyList<JournalEntry> JournalEntries => _entries;

    /// <summary>Adds a step's journal entries, so later steps' ledger balance reads include them.</summary>
    /// <param name="entries">The entries.</param>
    public void Post(IEnumerable<JournalEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        _entries.AddRange(entries);
    }

    /// <summary>The events appended so far, in order, with their stream versions.</summary>
    public IReadOnlyList<PendingEvent> Pending => _pending;

    /// <summary>The record versions saved so far, in order.</summary>
    public IReadOnlyList<PendingRecord> PendingRecords => _records;

    /// <summary>
    /// The final row of every synchronous projection row the appended events keyed, in order of first fold. A row that did
    /// not exist and that the folds left absent (a fold from nothing to null writes nothing, #627) is listed at version 0
    /// with a null state, so the commit locks it; the commit writes no row for it.
    /// </summary>
    public IReadOnlyList<ProjectedRow> Projected => _projected.Select(s => new ProjectedRow(s, _changed[s].Version, _changed[s].State)).ToArray();

    /// <inheritdoc />
    public StreamSnapshot Load(StreamId stream) => _changed.TryGetValue(stream, out var snapshot) ? snapshot : _inner.Load(stream);

    /// <summary>Passes the hint of <see cref="IReadContext.Prefetch"/> on to the committed view, without the streams the plan itself changed.</summary>
    /// <param name="streams">Streams about to be loaded.</param>
    void IPrefetchingView.Prefetch(IEnumerable<StreamId> streams) =>
        (_inner as IPrefetchingView)?.Prefetch(streams.Where(s => !_changed.ContainsKey(s)));

    /// <summary>
    /// Loads, in one round trip where the store can (<see cref="IPrefetchingView"/>), the committed rows a decided step is
    /// about to fold and that are known before it is folded (#786): the streams it appends to, the records it saves and the
    /// projection rows of its events. The rest load one by one while folding: every projection row of an event that any
    /// state-aware keyed projection folds (ADR 0045; <see cref="ModuleCatalog.KeysReadStates"/> is per event), and the
    /// record directory and record projection rows of <see cref="Save"/>, which depend on the record's state (a directory
    /// row changes only when the record is new).
    /// </summary>
    /// <param name="step">The decided step, before its events are appended.</param>
    internal void PrefetchWrites(StepResult step)
    {
        if (_inner is not IPrefetchingView view)
        {
            return;
        }

        view.Prefetch(step.Events.Select(e => e.Stream)
            .Concat(step.Records.Select(r => r.Record))
            .Concat(step.Events.Where(e => !_catalog.KeysReadStates(e.Event)).SelectMany(e => _catalog.SyncProjectionRowsOf(e.Stream, e.Event)))
            .Where(s => !_changed.ContainsKey(s)));
    }

    /// <inheritdoc />
    public StreamSnapshot LoadVersion(StreamId record, long version) =>
        _versions.TryGetValue((record, version), out var state) ? new StreamSnapshot(state, version) : _inner.LoadVersion(record, version);

    /// <summary>The committed snapshot of a stream this overlay has appended to; false when it has not.</summary>
    /// <param name="stream">The stream.</param>
    /// <param name="committed">The snapshot before the overlay's first append.</param>
    public bool TryGetBase(StreamId stream, out StreamSnapshot committed) => _base.TryGetValue(stream, out committed);

    /// <summary>
    /// The last step (from 0) of the plan that changed <paramref name="stream"/> in this overlay (appended to it, saved
    /// it, or folded an event into it as a projection row); null when no step did, or none was given (#252).
    /// </summary>
    /// <param name="stream">The stream, record or projection row.</param>
    public int? LastStep(StreamId stream) => _lastStep.TryGetValue(stream, out var step) ? step : null;

    /// <summary>The committed version of a stream, ignoring this overlay's own events.</summary>
    /// <param name="stream">The stream.</param>
    public long BaseVersion(StreamId stream) => TryGetBase(stream, out var committed) ? committed.Version : _inner.Load(stream).Version;

    /// <summary>Appends an event: folds it into the stream's state and bumps the version.</summary>
    /// <param name="stream">The stream.</param>
    /// <param name="event">The event; its type must be registered.</param>
    /// <param name="commandId">The command that produced it.</param>
    /// <param name="step">The plan step (from 0) that produced it, for <see cref="LastStep"/>; null when not in a plan.</param>
    /// <param name="rows">When given, receives the synchronous projection rows the event keyed (with the stream's states, decision 20).</param>
    public PendingEvent Append(StreamId stream, Event @event, Guid commandId, int? step = null, ICollection<StreamId>? rows = null)
    {
        ArgumentNullException.ThrowIfNull(@event);
        var name = _catalog.EventNameOf(@event)
            ?? throw new InvalidOperationException($"Event {(@event is PartnerEvent pe ? pe.EventType : @event.GetType().Name)} is not registered.");
        var current = Load(stream);
        _base.TryAdd(stream, current);
        var next = new StreamSnapshot(_catalog.Apply(stream, current.State, @event), current.Version + 1);
        _changed[stream] = next;
        var pending = new PendingEvent(stream, next.Version, name, @event, commandId);
        _pending.Add(pending);
        MarkStep(stream, step);
        foreach (var (row, apply) in _catalog.SyncProjectionsOf(stream, @event, current.State, next.State))
        {
            rows?.Add(row);
            var before = Load(row);
            if (_base.TryAdd(row, before))
            {
                // Listed even when it stays absent (version 0, null state), so the commit locks it (#627).
                _projected.Add(row);
            }

            if (ModuleCatalog.FoldRow(before, apply) is { } folded)
            {
                _changed[row] = folded;
                MarkStep(row, step);
            }
            else
            {
                // Nothing to null: the row stays absent and no step changed it (docs/specs/kernel-ids-audit.md 3a).
                _changed[row] = before;
            }
        }

        return pending;
    }

    /// <summary>Saves a new version of a versioned master-data record: the whole new state, version plus one.</summary>
    /// <param name="record">The record; its category must be a record category.</param>
    /// <param name="state">The new state; not null.</param>
    /// <param name="commandId">The command that saved it.</param>
    /// <param name="step">The plan step (from 0) that saved it, for <see cref="LastStep"/>; null when not in a plan.</param>
    /// <param name="rows">When given, receives the record directory and record projection rows the save changed.</param>
    public PendingRecord Save(StreamId record, object state, Guid commandId, int? step = null, ICollection<StreamId>? rows = null)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (!_catalog.IsRecord(record.Category))
        {
            throw new InvalidOperationException($"Category '{record.Category}' is not a record category.");
        }

        var current = Load(record);
        _base.TryAdd(record, current);
        var next = new StreamSnapshot(state, current.Version + 1);
        _changed[record] = next;
        _versions[(record, next.Version)] = state;
        var pending = new PendingRecord(record, next.Version, state, commandId);
        _records.Add(pending);
        MarkStep(record, step);
        if (current.Version == 0)
        {
            // A new record: the directories that list its category list its key (ADR 0022).
            foreach (var row in _catalog.RecordDirectoryRowsOf(record))
            {
                rows?.Add(row);
                var before = Load(row);
                if (_base.TryAdd(row, before))
                {
                    _projected.Add(row);
                }

                _changed[row] = new StreamSnapshot(RecordKeys.Add(before.State as RecordKeys, record.Key), before.Version + 1);
                MarkStep(row, step);
            }
        }

        // Rows folded from record saves (ADR 0023): visible to the plan's later steps, committed with the record.
        foreach (var (row, apply) in _catalog.RecordProjectionsOf(record, current.State, state))
        {
            rows?.Add(row);
            var before = Load(row);
            if (_base.TryAdd(row, before))
            {
                _projected.Add(row);
            }

            _changed[row] = new StreamSnapshot(apply(before.State), before.Version + 1);
            MarkStep(row, step);
        }

        return pending;
    }

    private void MarkStep(StreamId stream, int? step)
    {
        if (step is { } index)
        {
            _lastStep[stream] = index;
        }
    }
}

/// <summary>An event decided but not yet committed, with the stream version it will have.</summary>
/// <param name="Stream">The stream.</param>
/// <param name="Version">Its version in the stream.</param>
/// <param name="ContractName">The event's contract name.</param>
/// <param name="Event">The event.</param>
/// <param name="CommandId">The command that produced it.</param>
public sealed record PendingEvent(StreamId Stream, long Version, string ContractName, Event Event, Guid CommandId);

/// <summary>A record version decided but not yet committed.</summary>
/// <param name="Record">The record.</param>
/// <param name="Version">The version it will have.</param>
/// <param name="State">Its state.</param>
/// <param name="CommandId">The command that saved it.</param>
public sealed record PendingRecord(StreamId Record, long Version, object State, Guid CommandId);

/// <summary>A synchronous projection row as a plan leaves it.</summary>
/// <param name="Row">The row, <c>{category}/{key}</c>.</param>
/// <param name="Version">The row's version: the number of events folded into it since it first existed; 0 for a row that did not
/// exist and that the plan's events keyed but left absent (listed so the commit locks it, #627).</param>
/// <param name="State">The row's state; null when the fold returned null, or (at version 0) when the row stays absent.</param>
public sealed record ProjectedRow(StreamId Row, long Version, object? State);

/// <summary>How a number series formats its numbers. Series are per company master data.</summary>
/// <param name="Code">The series code handlers request, e.g. <c>sales-invoice</c>.</param>
/// <param name="Prefix">Text before the sequence, e.g. <c>SI-</c>.</param>
/// <param name="Width">Minimum digits; the sequence is zero-padded to it. 0 means no padding.</param>
public sealed record NumberSeriesDefinition(string Code, string Prefix, int Width)
{
    /// <summary>The series code; non-empty and without '/', because it keys the series in read sets.</summary>
    public string Code { get; init; } = !string.IsNullOrWhiteSpace(Code) && !Code.Contains('/', StringComparison.Ordinal)
        ? Code
        : throw new ArgumentException($"Number series code '{Code}' must be non-empty and contain no '/'.", nameof(Code));

    /// <summary>Formats a sequence number.</summary>
    /// <param name="sequence">The sequence, from 1.</param>
    public string Format(long sequence) => NumberSeries.Format(Prefix, Width, sequence);
}

/// <summary>Read access to number series: definitions and the last sequence committed per series.</summary>
public interface INumberSeriesView
{
    /// <summary>The definition of a series, or null when it does not exist.</summary>
    /// <param name="code">The series code.</param>
    NumberSeriesDefinition? Find(string code);

    /// <summary>The last sequence committed in the series; 0 when none.</summary>
    /// <param name="code">The series code.</param>
    long LastSequence(string code);
}

/// <summary>Checks a read set against current state: phase 2 of the two-phase commit.</summary>
public static class ReadSet
{
    /// <summary>
    /// Returns the reads that no longer hold: a <see cref="VersionRead"/> whose stream moved, a
    /// <see cref="ValueRead"/> whose selected value changed, a <see cref="NumberRead"/> whose series moved, or a
    /// <see cref="LedgerBalanceRead"/> whose committed rows differ when queried again (<paramref name="current"/> must then
    /// be an <see cref="ILedgerBalanceView"/>). Empty means the decision is still valid.
    /// </summary>
    /// <param name="reads">The recorded reads.</param>
    /// <param name="current">The current committed state, without the plan's own events: every read is recorded against committed state.</param>
    /// <param name="numbers">The current number series; required when the reads include a <see cref="NumberRead"/>.</param>
    public static IReadOnlyList<RecordedRead> FindChanged(IEnumerable<RecordedRead> reads, IStateView current, INumberSeriesView? numbers = null)
    {
        ArgumentNullException.ThrowIfNull(reads);
        ArgumentNullException.ThrowIfNull(current);
        return reads.Where(read => read switch
        {
            VersionRead v => current.Load(v.Stream).Version != v.Version,
            ValueRead v => !v.StillHolds(current.Load(v.Stream).State),
            NumberRead n => (numbers ?? throw new ArgumentException("Number reads need the number series view.", nameof(numbers))).LastSequence(n.Series) != n.LastSequence,
            LedgerBalanceRead l => !(current as ILedgerBalanceView ?? throw new ArgumentException("Ledger balance reads need a view that reads the ledger.", nameof(current)))
                .LedgerBalances(l.Company, l.From, l.To, l.Mode).Equals(l.CommittedRows),
            _ => throw new InvalidOperationException($"Unknown read kind {read.GetType().Name}."),
        }).ToArray();
    }
}

/// <summary>
/// Committed ledger balances as a kernel store's view provides them to <see cref="IReadContext.LedgerBalances"/> and to
/// phase 2 (docs/specs/year-end-close.md decision 18): the PostgreSQL view reads them in its transaction, the in-memory
/// kernel from its journal. Without the plan's own entries; <see cref="OverlayStateView"/> adds those.
/// </summary>
public interface ILedgerBalanceView
{
    /// <summary>
    /// The net per (account, global slots 1–4) of the company's committed primary-ledger lines posted in
    /// [<paramref name="from"/>, <paramref name="to"/>] and counted by <paramref name="mode"/>; non-zero keys only, in the
    /// read's order (<see cref="LedgerBalanceSums.Order"/>).
    /// </summary>
    /// <param name="company">The company.</param>
    /// <param name="from">The first posting date.</param>
    /// <param name="to">The last posting date.</param>
    /// <param name="mode">Which entries count by their closing mark.</param>
    LedgerBalanceRows LedgerBalances(CompanyId company, DateOnly from, DateOnly to, ClosingEntries mode);
}

/// <summary>Sums and orders the rows of a ledger balance read (docs/specs/year-end-close.md decision 18).</summary>
public static class LedgerBalanceSums
{
    /// <summary>Account (ordinal), then slots 1–4 (null first, then ordinal): the order of a ledger balance read.</summary>
    public static IComparer<LedgerBalanceRow> Order { get; } = Comparer<LedgerBalanceRow>.Create((x, y) =>
    {
        var c = string.CompareOrdinal(x.Account, y.Account);
        c = c != 0 ? c : Slot(x.Global1, y.Global1);
        c = c != 0 ? c : Slot(x.Global2, y.Global2);
        c = c != 0 ? c : Slot(x.Global3, y.Global3);
        return c != 0 ? c : Slot(x.Global4, y.Global4);
    });

    /// <summary>
    /// The rows of <paramref name="rows"/> (possibly several per key) plus the primary-ledger lines of
    /// <paramref name="entries"/> posted in [<paramref name="from"/>, <paramref name="to"/>] and counted by
    /// <paramref name="mode"/>, summed per key; non-zero keys only, in the read's order.
    /// </summary>
    /// <param name="rows">Rows to start from.</param>
    /// <param name="entries">Entries to add.</param>
    /// <param name="from">The first posting date.</param>
    /// <param name="to">The last posting date.</param>
    /// <param name="mode">Which entries count by their closing mark.</param>
    public static LedgerBalanceRows Sum(IEnumerable<LedgerBalanceRow> rows, IEnumerable<JournalEntry> entries, DateOnly from, DateOnly to, ClosingEntries mode)
    {
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(entries);
        var sums = new Dictionary<(string, string?, string?, string?, string?), decimal>();
        foreach (var row in rows)
        {
            var key = (row.Account, row.Global1, row.Global2, row.Global3, row.Global4);
            sums[key] = sums.GetValueOrDefault(key) + row.Net;
        }

        foreach (var entry in entries.Where(e => e.PostingDate >= from && e.PostingDate <= to && mode.Counts(e.Closing)))
        {
            foreach (var line in entry.Lines.Where(l => l.Ledger is null))
            {
                var key = (line.Account, line.Dimensions.Global1, line.Dimensions.Global2, line.Dimensions.Global3, line.Dimensions.Global4);
                sums[key] = sums.GetValueOrDefault(key) + line.Amount.Amount;
            }
        }

        return new LedgerBalanceRows(sums
            .Where(s => s.Value != 0m)
            .Select(s => new LedgerBalanceRow(s.Key.Item1, s.Key.Item2, s.Key.Item3, s.Key.Item4, s.Key.Item5, s.Value))
            .Order(Order));
    }

    private static int Slot(string? a, string? b) => (a, b) switch
    {
        (null, null) => 0,
        (null, _) => -1,
        (_, null) => 1,
        _ => string.CompareOrdinal(a, b),
    };
}

/// <summary>
/// A view over given rows (e.g. the states a commit writes, or every state a rebuild folded) and, for any other stream,
/// an inner view; what the kernel reads the company collation through when it writes list index entries
/// (docs/specs/list-usability-2.md section 7). Earlier record versions come from the inner view.
/// </summary>
internal sealed class RowsStateView : IStateView
{
    private readonly Dictionary<StreamId, StreamSnapshot> _rows = [];
    private readonly IStateView? _inner;

    /// <summary>Creates the view.</summary>
    /// <param name="rows">The rows it answers for; a later row of a stream wins.</param>
    /// <param name="inner">Where other streams come from; null when the rows are every stream there is.</param>
    public RowsStateView(IEnumerable<(StreamId Stream, long Version, object? State)> rows, IStateView? inner)
    {
        ArgumentNullException.ThrowIfNull(rows);
        foreach (var (stream, version, state) in rows)
        {
            _rows[stream] = new StreamSnapshot(state, version);
        }

        _inner = inner;
    }

    /// <inheritdoc />
    public StreamSnapshot Load(StreamId stream) =>
        _rows.TryGetValue(stream, out var row) ? row : _inner?.Load(stream) ?? StreamSnapshot.Empty;

    /// <inheritdoc />
    public StreamSnapshot LoadVersion(StreamId record, long version) => _inner?.LoadVersion(record, version) ?? StreamSnapshot.Empty;
}
