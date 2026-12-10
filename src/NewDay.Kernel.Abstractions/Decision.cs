namespace NewDay.Kernel;

/// <summary>An event a handler wants appended to a stream.</summary>
/// <param name="Stream">The stream to append to.</param>
/// <param name="Event">The event.</param>
public sealed record EmittedEvent(StreamId Stream, Event Event);

/// <summary>A request for the next number of a number series (e.g. the invoice number).</summary>
/// <param name="Series">The series code.</param>
public sealed record NumberRequest(string Series);

/// <summary>
/// A number the kernel drew from a series. The kernel previews the next number when it decides the
/// command and records the draw in the read set (<see cref="NumberRead"/>); the commit checks the
/// series under its lock and reruns the (pure) decision if another commit drew first. So numbers are
/// gapless and unique per series, and a simulation shows the number the next commit would get
/// without consuming it.
/// </summary>
/// <param name="Series">The series code.</param>
/// <param name="Sequence">The position in the series, starting at 1.</param>
/// <param name="Value">The formatted number, e.g. <c>SI-000042</c>.</param>
public sealed record DrawnNumber(string Series, long Sequence, string Value);

/// <summary>
/// What a handler decided: events to append, master-data records to save and journal entries to
/// post, or typed errors. A handler
/// that needs a document number returns <see cref="WithNumber(ChosenSeries, Func{DrawnNumber, Decision})"/>, a pure continuation the kernel calls
/// with the drawn number. The continuation may run more than once (a rerun after another commit drew
/// from the series), so it must be pure like the handler.
/// <code>
/// return Decision.WithNumber(reads.SeriesFor(request), no =>
///     Decision.Emit(stream, new InvoicePosted(no.Value, ...))
///             .AndPost(entryWithDocumentNo(no.Value)));
/// </code>
/// A decision is immutable; every method returns a new one.
/// </summary>
public sealed class Decision
{
    private readonly Func<IReadOnlyList<DrawnNumber>, Decision>? _continuation;

    private Decision(
        IReadOnlyList<EmittedEvent> events,
        IReadOnlyList<JournalEntry> journalEntries,
        IReadOnlyList<TypedError> errors,
        IReadOnlyList<NumberRequest> numberRequests,
        Func<IReadOnlyList<DrawnNumber>, Decision>? continuation,
        IReadOnlyList<RecordWrite>? records = null,
        IReadOnlyList<TypedError>? warnings = null)
    {
        Events = events;
        Records = records ?? [];
        Warnings = warnings ?? [];
        JournalEntries = journalEntries;
        Errors = errors;
        NumberRequests = numberRequests;
        _continuation = continuation;
    }

    /// <summary>A decision to do nothing (no events, no entries, no errors).</summary>
    public static Decision None { get; } = new([], [], [], [], null);

    /// <summary>Events to append, in order.</summary>
    public IReadOnlyList<EmittedEvent> Events { get; }

    /// <summary>Journal entries to post, in order.</summary>
    public IReadOnlyList<JournalEntry> JournalEntries { get; }

    /// <summary>Versioned master-data records to save, in order; each save becomes a new version.</summary>
    public IReadOnlyList<RecordWrite> Records { get; }

    /// <summary>Errors; when any exist the command is refused and nothing else in the decision applies.</summary>
    public IReadOnlyList<TypedError> Errors { get; }

    /// <summary>
    /// Warnings: advice the command is accepted with, typed like errors (code, message, field, rule, args; no suggestion
    /// needed), e.g. a VAT number another customer already has (spec docs/specs/slice-4/parties.md decision 4). A warning
    /// never refuses and never changes what is saved, except that the kernel refuses a step whose warning repeats a
    /// personal text the step seals (<see cref="PersonalDataErrorCodes.InWarning"/>); simulate returns the same warnings as
    /// execute; a refused decision has none. Stored with the commit on the audit record, so a retry returns them (spec
    /// docs/specs/command-warnings.md). A warning names parties and people by kind, id and number only.
    /// </summary>
    public IReadOnlyList<TypedError> Warnings { get; }

    /// <summary>Numbers the decision waits for; non-empty only for a <see cref="WithNumber(ChosenSeries, Func{DrawnNumber, Decision})"/> decision.</summary>
    public IReadOnlyList<NumberRequest> NumberRequests { get; }

    /// <summary>True when the command is refused.</summary>
    public bool IsRefused => Errors.Count > 0;

    /// <summary>True when the decision waits for numbers; see <see cref="Resolve"/>.</summary>
    public bool NeedsNumbers => NumberRequests.Count > 0;

    /// <summary>A decision that appends one event.</summary>
    /// <param name="stream">The stream.</param>
    /// <param name="event">The event.</param>
    public static Decision Emit(StreamId stream, Event @event) => None.AndEmit(stream, @event);

    /// <summary>A decision that saves a new version of a master-data record.</summary>
    /// <typeparam name="TState">The record's state type, as registered with <see cref="IModuleBuilder.Record{TState}"/>.</typeparam>
    /// <param name="record">The record.</param>
    /// <param name="state">The whole new state.</param>
    public static Decision Save<TState>(StreamId record, TState state)
        where TState : class => None.AndSave(record, state);

    /// <summary>A decision that posts one entry.</summary>
    /// <param name="entry">The entry.</param>
    public static Decision Post(JournalEntry entry) => None.AndPost(entry);

    /// <summary>A refusal.</summary>
    /// <param name="error">The first error.</param>
    /// <param name="more">Further errors.</param>
    public static Decision Refuse(TypedError error, params TypedError[] more)
    {
        ArgumentNullException.ThrowIfNull(error);
        ArgumentNullException.ThrowIfNull(more);
        return new([], [], [error, .. more], [], null);
    }

    /// <summary>A refusal with every error in <paramref name="errors"/>, which must not be empty.</summary>
    /// <param name="errors">The errors.</param>
    public static Decision Refuse(IEnumerable<TypedError> errors)
    {
        ArgumentNullException.ThrowIfNull(errors);
        var list = errors.ToArray();
        if (list.Length == 0)
        {
            throw new ArgumentException("A refusal needs at least one error.", nameof(errors));
        }

        return new([], [], list, [], null);
    }

    /// <summary>
    /// A decision that needs the next number of <paramref name="series"/>, which <see cref="Numbering.SeriesFor"/> chose by
    /// the company's rule <c>numbering.series</c>; <paramref name="then"/> decides once it is drawn.
    /// </summary>
    /// <param name="series">The series, from <see cref="Numbering.SeriesFor"/>.</param>
    /// <param name="then">A pure function from the drawn number to the final decision.</param>
    public static Decision WithNumber(ChosenSeries series, Func<DrawnNumber, Decision> then) => WithNumber(Code(series), then);

    /// <summary>A decision that needs one number from each of <paramref name="series"/>, drawn in that order.</summary>
    /// <param name="series">The series, each from <see cref="Numbering.SeriesFor"/>.</param>
    /// <param name="then">A pure function from the drawn numbers (same order) to the final decision.</param>
    public static Decision WithNumbers(IReadOnlyList<ChosenSeries> series, Func<IReadOnlyList<DrawnNumber>, Decision> then)
    {
        ArgumentNullException.ThrowIfNull(series);
        return WithNumbers([.. series.Select(Code)], then);
    }

    // default(ChosenSeries) did not come from Numbering.SeriesFor: refuse it here, not as a null code at the draw.
    private static string Code(ChosenSeries series) =>
        series.Code ?? throw new ArgumentException("The series must come from Numbering.SeriesFor; default(ChosenSeries) has none.", nameof(series));

    /// <summary>
    /// A decision that needs the next number of the series named <paramref name="series"/>, asking no rule. Internal: only
    /// the kernel and its test kit name a series by its code (docs/specs/reservation-due-date-numbering-rules.md RDN95).
    /// </summary>
    /// <param name="series">The series code.</param>
    /// <param name="then">A pure function from the drawn number to the final decision.</param>
    internal static Decision WithNumber(string series, Func<DrawnNumber, Decision> then)
    {
        ArgumentNullException.ThrowIfNull(then);
        return WithNumbers([series], numbers => then(numbers[0]));
    }

    /// <summary>A decision that needs one number from each of the series named <paramref name="series"/>, asking no rule. Internal (RDN95).</summary>
    /// <param name="series">The series codes.</param>
    /// <param name="then">A pure function from the drawn numbers (same order) to the final decision.</param>
    internal static Decision WithNumbers(IReadOnlyList<string> series, Func<IReadOnlyList<DrawnNumber>, Decision> then)
    {
        ArgumentNullException.ThrowIfNull(series);
        ArgumentNullException.ThrowIfNull(then);
        if (series.Count == 0 || series.Any(string.IsNullOrWhiteSpace))
        {
            throw new ArgumentException("Name at least one number series.", nameof(series));
        }

        return new([], [], [], series.Select(s => new NumberRequest(s)).ToArray(), then);
    }

    /// <summary>This decision with one more event.</summary>
    /// <param name="stream">The stream.</param>
    /// <param name="event">The event.</param>
    public Decision AndEmit(StreamId stream, Event @event)
    {
        ArgumentNullException.ThrowIfNull(@event);
        EnsureFinal();
        return new([.. Events, new EmittedEvent(stream, @event)], JournalEntries, Errors, [], null, Records, Warnings);
    }

    /// <summary>This decision with one more warning (spec docs/specs/slice-4/parties.md decision 4).</summary>
    /// <param name="warning">The warning; not null.</param>
    /// <exception cref="InvalidOperationException">The decision is refused or still waits for numbers (add warnings inside the continuation).</exception>
    public Decision AndWarn(TypedError warning)
    {
        ArgumentNullException.ThrowIfNull(warning);
        EnsureFinal();
        return new(Events, JournalEntries, Errors, [], null, Records, [.. Warnings, warning]);
    }

    /// <summary>This decision with one more record version to save.</summary>
    /// <typeparam name="TState">The record's state type.</typeparam>
    /// <param name="record">The record.</param>
    /// <param name="state">The whole new state; not null.</param>
    public Decision AndSave<TState>(StreamId record, TState state)
        where TState : class
    {
        ArgumentNullException.ThrowIfNull(state);
        EnsureFinal();
        return new(Events, JournalEntries, Errors, [], null, [.. Records, new RecordWrite(record, state)], Warnings);
    }

    /// <summary>This decision with one more journal entry.</summary>
    /// <param name="entry">The entry.</param>
    public Decision AndPost(JournalEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        EnsureFinal();
        return new(Events, [.. JournalEntries, entry], Errors, [], null, Records, Warnings);
    }

    /// <summary>
    /// Called by the kernel: runs the continuation of a <see cref="WithNumber(ChosenSeries, Func{DrawnNumber, Decision})"/> decision with the
    /// drawn numbers. The result must not need numbers again.
    /// </summary>
    /// <param name="numbers">One drawn number per <see cref="NumberRequests"/> entry, in order.</param>
    /// <exception cref="InvalidOperationException">The decision does not need numbers, or the continuation asked for more.</exception>
    public Decision Resolve(IReadOnlyList<DrawnNumber> numbers)
    {
        ArgumentNullException.ThrowIfNull(numbers);
        if (_continuation is null)
        {
            throw new InvalidOperationException("This decision does not wait for numbers.");
        }

        if (numbers.Count != NumberRequests.Count)
        {
            throw new ArgumentException($"Expected {NumberRequests.Count} numbers, got {numbers.Count}.", nameof(numbers));
        }

        var result = _continuation(numbers) ?? throw new InvalidOperationException("A number continuation returned null.");
        if (result.NeedsNumbers)
        {
            throw new InvalidOperationException("A number continuation may not ask for more numbers; request every series in one WithNumbers call.");
        }

        return result;
    }

    private void EnsureFinal()
    {
        if (NeedsNumbers)
        {
            throw new InvalidOperationException("Add events and entries inside the WithNumber continuation, not to the pending decision.");
        }

        if (IsRefused)
        {
            throw new InvalidOperationException("A refused decision cannot emit events or post entries.");
        }
    }
}
