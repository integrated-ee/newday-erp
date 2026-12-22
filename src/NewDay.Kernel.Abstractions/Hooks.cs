namespace NewDay.Kernel;

/// <summary>
/// Decides a command. A handler is a pure function (design rule 2): the command and what it reads
/// through the <see cref="IReadContext"/> in, a <see cref="Decision"/> out. No I/O, no clock, no randomness,
/// no static mutable state. The kernel may run it more than once for one command (simulation, rerun
/// after a read-set conflict) and relies on getting the same decision from the same reads.
/// <para>Runs as: defaulters → validators → handler → number draw → contributors.</para>
/// </summary>
/// <typeparam name="TCommand">The command type.</typeparam>
public interface ICommandHandler<in TCommand>
    where TCommand : Command
{
    /// <summary>Decides the command.</summary>
    /// <param name="command">The command, after defaulters ran.</param>
    /// <param name="reads">The read context.</param>
    Decision Handle(TCommand command, IReadContext reads);
}

/// <summary>
/// Fills in defaults before validation, e.g. a payment term from the customer card. Pure; returns
/// the command unchanged or a copy (<c>command with { ... }</c>). Defaulters must not change the
/// <see cref="Command.CommandId"/>. Every registered defaulter runs, in registration order.
/// </summary>
/// <typeparam name="TCommand">The command type.</typeparam>
public interface ICommandDefaulter<TCommand>
    where TCommand : Command
{
    /// <summary>Returns the command with defaults applied.</summary>
    /// <param name="command">The command so far.</param>
    /// <param name="reads">The read context.</param>
    TCommand Default(TCommand command, IReadContext reads);
}

/// <summary>Whether a command validator refuses the command on failure or only attaches warnings (spec docs/specs/wasm-plugin-host.md).</summary>
public enum ValidatorMode
{
    /// <summary>Any returned error (or plugin failure) refuses the command before the handler runs.</summary>
    Enforcing,

    /// <summary>Returned errors (or plugin failures) are attached to the step as warnings and do not refuse the command.</summary>
    Advisory,
}

/// <summary>
/// Thrown by a hook (such as a WebAssembly defaulter, provider or sync reactor) to refuse the current command with a
/// typed error (e.g. <c>plugin.fuel-exhausted</c>, <c>plugin.trap</c>), and by the kernel for a provider that did not keep
/// the earlier answers (<see cref="KernelErrorCodes.ProviderDroppedAnswer"/>). The kernel catches it in <c>PlanRunner</c>
/// and refuses the step while keeping its recorded reads.
/// </summary>
public sealed class HookRefusedException : Exception
{
    /// <summary>Creates the exception.</summary>
    public HookRefusedException() => Error = new TypedError("plugin.failed", "A hook refused the command.");

    /// <summary>Creates the exception with a message.</summary>
    /// <param name="message">The message.</param>
    public HookRefusedException(string message)
        : base(message) => Error = new TypedError("plugin.failed", message);

    /// <summary>Creates the exception with a message and an inner exception.</summary>
    /// <param name="message">The message.</param>
    /// <param name="innerException">The cause.</param>
    public HookRefusedException(string message, Exception innerException)
        : base(message, innerException) => Error = new TypedError("plugin.failed", message);

    /// <summary>Creates the exception carrying <paramref name="error"/>.</summary>
    /// <param name="error">The typed refusal error.</param>
    public HookRefusedException(TypedError error)
        : base((error ?? throw new ArgumentNullException(nameof(error))).Message) => Error = error;

    /// <summary>The typed refusal error.</summary>
    public TypedError Error { get; }
}

/// <summary>
/// Checks a command before the handler runs and returns every problem found. Pure. Every
/// registered validator runs; if any returns an error the handler does not run and the command is
/// refused with all errors.
/// </summary>
/// <typeparam name="TCommand">The command type.</typeparam>
public interface ICommandValidator<in TCommand>
    where TCommand : Command
{
    /// <summary>Validates the command; an empty result means valid.</summary>
    /// <param name="command">The command, after defaulters ran.</param>
    /// <param name="reads">The read context.</param>
    IEnumerable<TypedError> Validate(TCommand command, IReadContext reads);
}

/// <summary>
/// Adds to a handler's accepted decision, e.g. a localization module adding a country-specific event
/// or an extra journal entry. Pure. Runs after the number draw, so it sees document numbers.
/// Contributors can add or refuse, never remove what the handler decided.
/// </summary>
/// <typeparam name="TCommand">The command type.</typeparam>
public interface IContributor<in TCommand>
    where TCommand : Command
{
    /// <summary>Returns what to add to the decision.</summary>
    /// <param name="command">The command.</param>
    /// <param name="decision">The handler's final decision (and earlier contributions).</param>
    /// <param name="reads">The read context.</param>
    Contribution Contribute(TCommand command, Decision decision, IReadContext reads);
}

/// <summary>What a contributor adds: events, journal entries, record versions, or errors that refuse the command.</summary>
/// <param name="Events">Events to append after the handler's.</param>
/// <param name="JournalEntries">Entries to post after the handler's.</param>
/// <param name="Errors">Errors; any error refuses the whole command.</param>
public sealed record Contribution(
    IReadOnlyList<EmittedEvent> Events,
    IReadOnlyList<JournalEntry> JournalEntries,
    IReadOnlyList<TypedError> Errors)
{
    /// <summary>Adds nothing.</summary>
    public static Contribution None { get; } = new([], [], []);

    /// <summary>
    /// Versions of the contributing module's own records to save after the handler's (e.g. Manufacturing's production
    /// movement row of a subcontract receipt, docs/specs/manufacturing.md M4). The kernel checks them as it checks a
    /// handler's: only into registered record categories, never the kernel's.
    /// </summary>
    public IReadOnlyList<RecordWrite> Records { get; init; } = [];
}

/// <summary>How a provider slot combines its providers.</summary>
public enum SlotMode
{
    /// <summary>Exactly one provider answers, e.g. the tax engine of the company's country. Two providers is a configuration error.</summary>
    Exclusive,

    /// <summary>Every provider runs in registration order, each refining the previous result, starting from the slot's initial value.</summary>
    Chained,
}

/// <summary>
/// A named extension point where the core asks installed modules for a value it must not decide
/// itself, e.g. the VAT treatment of a line or the e-invoice format. This is how a country-neutral
/// core gets country behaviour: the core declares the slot, a localization module fills it.
/// Declare a slot once as a static field of the module that owns it.
/// </summary>
/// <typeparam name="TRequest">What the caller passes.</typeparam>
/// <typeparam name="TResult">What the providers return.</typeparam>
public sealed class ProviderSlot<TRequest, TResult>
{
    private readonly Func<TRequest, TResult>? _initial;

    // The result check of a decision rule (docs/specs/rule-bindings.md decision 7); null when none is declared.
    private readonly Func<TRequest, TResult, string?>? _check;

    // What every later provider must keep of an answer (docs/specs/slice-4/period-close.md erratum #909); null when a
    // provider may replace the whole answer.
    private readonly Func<TResult, IEnumerable<KeptAnswer>>? _keeps;

    private ProviderSlot(string name, SlotMode mode, Func<TRequest, TResult>? initial, Func<TRequest, TResult, string?>? check, Func<TResult, IEnumerable<KeptAnswer>>? keeps)
    {
        _keeps = keeps;
        _check = check;
        if (!ContractNameAttribute.IsValid(name))
        {
            throw new ArgumentException($"Slot name '{name}' must look like a contract name, e.g. 'finance.vat-treatment'.", nameof(name));
        }

        Name = name;
        Mode = mode;
        _initial = initial;
    }

    /// <summary>The slot's stable name, e.g. <c>finance.vat-treatment</c>.</summary>
    public string Name { get; }

    /// <summary>How providers combine.</summary>
    public SlotMode Mode { get; }

    internal static ProviderSlot<TRequest, TResult> Create(string name, SlotMode mode, Func<TRequest, TResult>? initial, Func<TRequest, TResult, string?>? check = null, Func<TResult, IEnumerable<KeptAnswer>>? keeps = null) =>
        new(name, mode, initial, check, keeps);

    /// <summary>
    /// Checks a provider's result (docs/specs/rule-bindings.md decision 7): null when no check is declared or the result
    /// passes, otherwise the problem in English. Never applied to the initial value.
    /// </summary>
    /// <param name="request">The request.</param>
    /// <param name="result">A provider step's result.</param>
    public string? Check(TRequest request, TResult result) => _check?.Invoke(request, result);

    /// <summary>True when a provider of this chained slot must keep what the providers before it answered.</summary>
    public bool KeepsEarlierAnswers => _keeps is not null;

    /// <summary>
    /// Compares a provider step's result with the answer it was given: null when the slot has no such rule or everything
    /// is kept, otherwise what is missing or weaker, in English. Applied after every provider's step.
    /// </summary>
    /// <param name="previous">The answer the provider was given.</param>
    /// <param name="result">The provider's result.</param>
    public string? CheckKept(TResult previous, TResult result) => Dropped(KeptOf(previous), result);

    /// <summary>
    /// What the later providers must keep of <paramref name="answer"/>, copied out of it: the kernel takes it before a
    /// provider's step, so it is still there when the provider changes the answer in place. None for null.
    /// </summary>
    internal IReadOnlyList<KeptAnswer> KeptOf(TResult answer) => _keeps is null || answer is null ? [] : [.. _keeps(answer)];

    /// <summary><see cref="CheckKept"/> with what was to be kept taken before the step.</summary>
    internal string? Dropped(IReadOnlyList<KeptAnswer> kept, TResult result) => kept.Count == 0 ? null : KeptAnswer.Problem(kept, KeptOf(result));

    /// <summary>The starting value of a chained slot.</summary>
    /// <param name="request">The request.</param>
    public TResult Initial(TRequest request) =>
        _initial is null ? throw new InvalidOperationException($"Slot '{Name}' is exclusive and has no initial value.") : _initial(request);

    /// <inheritdoc />
    public override string ToString() => Name;
}

/// <summary>
/// One thing an answer of a chained slot reports that no later provider may take back (<see cref="ProviderSlot.Chained"/>),
/// e.g. a close blocker. Several with one name are several.
/// </summary>
/// <param name="Name">What is reported, in English: the refusal names it.</param>
/// <param name="Weight">How strong it is, where a report can be weakened (a hard blocker made a warning); a higher one is stronger.</param>
public sealed record KeptAnswer(string Name, int Weight = 0)
{
    /// <summary>The most missing or weaker answers a refusal names.</summary>
    private const int MaxNamed = 5;

    /// <summary>Errors that must stay, each by its code and field; the text may change.</summary>
    /// <param name="errors">The errors; null for none.</param>
    public static IEnumerable<KeptAnswer> OfErrors(IEnumerable<TypedError>? errors) =>
        (errors ?? []).Select(e => new KeptAnswer(e.Field is null ? e.Code : $"{e.Code} ({e.Field})"));

    /// <summary>What of <paramref name="kept"/> is missing or weaker in <paramref name="now"/>, in English; null when nothing is.</summary>
    internal static string? Problem(IReadOnlyList<KeptAnswer> kept, IReadOnlyList<KeptAnswer> now)
    {
        // Of one name there must be as many as before, each at least as strong: the strongest is compared with the strongest.
        var left = now
            .GroupBy(a => a.Name, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => new Queue<int>(g.Select(a => a.Weight).OrderDescending()), StringComparer.Ordinal);
        var problems = new List<string>();
        foreach (var answer in kept.OrderByDescending(a => a.Weight))
        {
            if (!left.TryGetValue(answer.Name, out var weights) || !weights.TryDequeue(out var weight))
            {
                problems.Add(answer.Name + " is missing");
            }
            else if (weight < answer.Weight)
            {
                problems.Add(answer.Name + " is weaker");
            }
        }

        return problems.Count == 0 ? null
            : string.Join(", ", problems.Take(MaxNamed)) + (problems.Count > MaxNamed ? FormattableString.Invariant($" and {problems.Count - MaxNamed} more") : "") + ".";
    }
}

/// <summary>Declares provider slots.</summary>
public static class ProviderSlot
{
    /// <summary>Declares a slot exactly one provider fills.</summary>
    /// <typeparam name="TRequest">What the caller passes.</typeparam>
    /// <typeparam name="TResult">What the provider returns.</typeparam>
    /// <param name="name">The slot name, e.g. <c>finance.vat-treatment</c>.</param>
    public static ProviderSlot<TRequest, TResult> Exclusive<TRequest, TResult>(string name) =>
        ProviderSlot<TRequest, TResult>.Create(name, SlotMode.Exclusive, null);

    /// <summary>Declares a slot every provider refines in turn, starting from <paramref name="initial"/>.</summary>
    /// <typeparam name="TRequest">What the caller passes.</typeparam>
    /// <typeparam name="TResult">What the providers return.</typeparam>
    /// <param name="name">The slot name.</param>
    /// <param name="initial">The value before any provider ran; also the result when none is installed.</param>
    /// <param name="check">
    /// Optional check of every provider step's result (docs/specs/rule-bindings.md decision 7): null when acceptable,
    /// otherwise the problem in English. Never applied to <paramref name="initial"/>.
    /// </param>
    /// <param name="keeps">
    /// Optional, for a slot whose answers protect something: what an answer reports that every later provider must keep. The
    /// kernel compares it after each provider's step and refuses with <see cref="KernelErrorCodes.ProviderDroppedAnswer"/>
    /// when something is missing or weaker. Left out, a provider may replace the answer.
    /// </param>
    public static ProviderSlot<TRequest, TResult> Chained<TRequest, TResult>(string name, Func<TRequest, TResult> initial, Func<TRequest, TResult, string?>? check = null, Func<TResult, IEnumerable<KeptAnswer>>? keeps = null) =>
        ProviderSlot<TRequest, TResult>.Create(name, SlotMode.Chained, initial ?? throw new ArgumentNullException(nameof(initial)), check, keeps);
}

/// <summary>Fills an exclusive <see cref="ProviderSlot{TRequest, TResult}"/>. Pure.</summary>
/// <typeparam name="TRequest">The slot's request type.</typeparam>
/// <typeparam name="TResult">The slot's result type.</typeparam>
public interface IProvider<in TRequest, out TResult>
{
    /// <summary>Answers the request.</summary>
    /// <param name="request">The request.</param>
    /// <param name="reads">The read context of the command being decided.</param>
    TResult Provide(TRequest request, IReadContext reads);
}

/// <summary>One step of a chained <see cref="ProviderSlot{TRequest, TResult}"/>. Pure.</summary>
/// <typeparam name="TRequest">The slot's request type.</typeparam>
/// <typeparam name="TResult">The slot's result type.</typeparam>
public interface IChainedProvider<in TRequest, TResult>
{
    /// <summary>
    /// Refines the result so far. In a slot that keeps the earlier answers
    /// (<see cref="ProviderSlot{TRequest, TResult}.KeepsEarlierAnswers"/>) the result has everything
    /// <paramref name="previous"/> reports; otherwise the kernel refuses the command.
    /// </summary>
    /// <param name="request">The request.</param>
    /// <param name="previous">The result of the previous provider, or the slot's initial value.</param>
    /// <param name="reads">The read context of the command being decided.</param>
    TResult Provide(TRequest request, TResult previous, IReadContext reads);
}

/// <summary>Thrown by <see cref="IReadContext.Provide{TRequest, TResult}"/> when an exclusive slot has no provider; the kernel turns it into <see cref="KernelErrorCodes.NoProvider"/>.</summary>
public sealed class MissingProviderException : Exception
{
    /// <summary>Creates the exception.</summary>
    public MissingProviderException()
    {
    }

    /// <summary>Creates the exception for a slot.</summary>
    /// <param name="message">The message, naming the slot.</param>
    public MissingProviderException(string message)
        : base(message)
    {
    }

    /// <summary>Creates the exception with an inner exception.</summary>
    /// <param name="message">The message.</param>
    /// <param name="innerException">The cause.</param>
    public MissingProviderException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>
/// Reacts to an event inside the same transaction by returning follow-up commands, which the kernel
/// runs as further steps of the same atomic unit (e.g. an invoice posting that also applies an
/// open prepayment). Pure. Simulation runs sync reactors too, so a simulation shows the follow-ups.
/// </summary>
/// <typeparam name="TEvent">The event type.</typeparam>
public interface ISyncReactor<in TEvent>
    where TEvent : Event
{
    /// <summary>Returns follow-up commands; their ids must be derived deterministically from the event (e.g. a name-based GUID).</summary>
    /// <param name="event">The event just decided.</param>
    /// <param name="reads">A read context that sees the state including the event.</param>
    IEnumerable<Command> React(TEvent @event, IReadContext reads);
}

/// <summary>
/// Reacts to a committed event after its transaction, e.g. sending an e-invoice or notifying an agent.
/// It may do I/O. It is delivered at least once, in commit order for events of a common stream, and
/// must be idempotent: any command it issues uses an id derived from the event, so a redelivery is
/// recognised as a duplicate. Not run during simulation.
/// </summary>
/// <typeparam name="TEvent">The event type.</typeparam>
public interface IAsyncReactor<TEvent>
    where TEvent : Event
{
    /// <summary>Handles one committed event.</summary>
    /// <param name="event">The event.</param>
    /// <param name="recorded">Where and when it was committed.</param>
    /// <param name="kernel">The kernel, for follow-up commands.</param>
    /// <param name="cancellationToken">Cancels the reaction.</param>
    Task ReactAsync(TEvent @event, RecordedEvent recorded, IKernel kernel, CancellationToken cancellationToken);
}
