namespace NewDay.Kernel;

// Rule bindings (docs/specs/rule-bindings.md, ADR 0041, #549): the public contract of decision rules. The kernel
// implements it in NewDay.Kernel (ModuleCatalog.Rules.cs, RuleEngine.cs, ReadSideRules.cs, RuleBindingHandlers.cs).

/// <summary>The request of a decision rule names its company (docs/specs/rule-bindings.md decision 13).</summary>
public interface IRuleRequest
{
    /// <summary>The company the rule is asked for; must be the context's company.</summary>
    CompanyId Company { get; }
}

/// <summary>
/// A rule provider or refinement that says up front which streams it will read for a request (docs/specs/rule-bindings.md
/// decision 12), so a read-side session loads them in one batch. Pure.
/// </summary>
/// <typeparam name="TRequest">The slot's request type.</typeparam>
public interface IRulePrefetch<in TRequest>
{
    /// <summary>The streams the provider will read for <paramref name="request"/>.</summary>
    /// <param name="request">The request.</param>
    IReadOnlyList<StreamId> Prefetch(TRequest request);
}

/// <summary>When an unnamed step of a decision rule runs (docs/specs/rule-bindings.md decisions 6 and 14).</summary>
public enum Refinement
{
    /// <summary>Before the bound provider, for every company.</summary>
    Ordinary,

    /// <summary>After the bound provider, for every company: law a company's own rule cannot override.</summary>
    Statutory,
}

/// <summary>
/// A read-side view was asked for a stream it has not loaded yet (docs/specs/rule-bindings.md decision 11). The caller
/// loads the stream and runs the pure computation again. Passes through every provider step untouched.
/// </summary>
public class StreamNotLoadedException : Exception
{
    /// <summary>Creates the exception.</summary>
    public StreamNotLoadedException()
    {
    }

    /// <summary>Creates the exception with a message.</summary>
    /// <param name="message">The message.</param>
    public StreamNotLoadedException(string message)
        : base(message)
    {
    }

    /// <summary>Creates the exception with a message and a cause.</summary>
    /// <param name="message">The message.</param>
    /// <param name="innerException">The cause.</param>
    public StreamNotLoadedException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    /// <summary>Creates the exception for a stream.</summary>
    /// <param name="stream">The stream not loaded yet.</param>
    public StreamNotLoadedException(StreamId stream)
        : base($"Stream {stream} is not loaded yet.") => Stream = stream;

    /// <summary>The stream not loaded yet.</summary>
    public StreamId Stream { get; }
}

/// <summary>
/// The kernel's footprint abort (docs/specs/slice-4/period-close.md decision 17, #318): a read would take the plan over
/// its footprint limit, so the read is not served and the plan runner refuses the step <c>kernel.plan-too-large</c>. It
/// passes through every kernel guard untouched (rule providers, the policy facts derivation, the Wasm host), like
/// <see cref="StreamNotLoadedException"/>. Module code never catches it.
/// </summary>
public sealed class PlanFootprintExceededException : Exception
{
    /// <summary>Creates the exception.</summary>
    public PlanFootprintExceededException()
    {
    }

    /// <summary>Creates the exception with a message.</summary>
    /// <param name="message">The message.</param>
    public PlanFootprintExceededException(string message)
        : base(message)
    {
    }

    /// <summary>Creates the exception with a message and a cause.</summary>
    /// <param name="message">The message.</param>
    /// <param name="innerException">The cause.</param>
    public PlanFootprintExceededException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    /// <summary>Creates the exception for a plan whose footprint would exceed <paramref name="limit"/>.</summary>
    /// <param name="limit">The plan footprint limit.</param>
    public PlanFootprintExceededException(int limit)
        : base(FormattableString.Invariant($"The plan would touch more than {limit} names.")) => Limit = limit;

    /// <summary>The plan footprint limit.</summary>
    public int Limit { get; }
}

/// <summary>
/// A read-side rule ask was refused (docs/specs/rule-bindings.md §3): one of the <c>kernel.rule-*</c> errors. Also raised
/// by a nested rule ask on the command side, where it passes through the outer provider step unwrapped (decision 11).
/// </summary>
public sealed class RuleRefusedException : Exception
{
    /// <summary>Creates the exception.</summary>
    public RuleRefusedException()
        : this(new TypedError("kernel.rule-refused", "The rule was refused."))
    {
    }

    /// <summary>Creates the exception with a message.</summary>
    /// <param name="message">The message.</param>
    public RuleRefusedException(string message)
        : this(new TypedError("kernel.rule-refused", message))
    {
    }

    /// <summary>Creates the exception with a message and a cause.</summary>
    /// <param name="message">The message.</param>
    /// <param name="innerException">The cause.</param>
    public RuleRefusedException(string message, Exception innerException)
        : base(message, innerException) => Error = new TypedError("kernel.rule-refused", message);

    /// <summary>Creates the exception for a typed error.</summary>
    /// <param name="error">The refusal.</param>
    public RuleRefusedException(TypedError error)
        : base((error ?? throw new ArgumentNullException(nameof(error))).Message) => Error = error;

    /// <summary>The refusal.</summary>
    public TypedError Error { get; }
}

/// <summary>A named rule provider's name, title and description (docs/specs/rule-bindings.md decision 2).</summary>
/// <param name="Name">Contract-name-shaped, unique per slot, never <c>built-in</c>, e.g. <c>acme.cheapest-vendor</c>.</param>
/// <param name="Title">The provider's display name by language code; <c>en</c> and <c>et</c>.</param>
/// <param name="Description">What it decides, by language code.</param>
public sealed record RuleProviderDefinition(
    string Name, IReadOnlyDictionary<string, string> Title, IReadOnlyDictionary<string, string> Description);

/// <summary>A provider slot as the catalog knows it (docs/specs/rule-bindings.md decision 16).</summary>
/// <param name="Name">The slot name.</param>
/// <param name="Mode">Exclusive or chained.</param>
/// <param name="IsRule">True when a module declared it a decision rule.</param>
/// <param name="RuleProviders">The names of the slot's registered rule providers.</param>
/// <param name="RuleProviderTitles">
/// The titles of those providers by name, each by language code; null when not described. A read that shows who answered
/// a rule shows the provider's title, and its raw name once it is no longer installed (docs/specs/bank-entry-rules.md).
/// </param>
public sealed record SlotDescription(
    string Name,
    SlotMode Mode,
    bool IsRule,
    IReadOnlyList<string> RuleProviders,
    IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>>? RuleProviderTitles = null);

/// <summary>The company setting that binds a decision rule to a provider (docs/specs/rule-bindings.md decision 4).</summary>
public static class RuleBindings
{
    /// <summary>The provider name of the slot's initial function: the built-in rule.</summary>
    public const string BuiltIn = "built-in";

    /// <summary>The kernel record category of bindings.</summary>
    public const string Category = "rule-binding";

    /// <summary>The most characters of <c>rule-binding.set</c>'s optional reason (erratum RBE15 ruling 2).</summary>
    public const int MaxReasonLength = 200;

    /// <summary>The binding record of a company's slot: <c>rule-binding/{company:D}:{slot}</c>.</summary>
    /// <param name="company">The company.</param>
    /// <param name="slot">The slot name.</param>
    public static StreamId RecordOf(CompanyId company, string slot) =>
        StreamId.For(Category, company.Value.ToString("D") + ":" + slot);
}

/// <summary>A version of a binding record.</summary>
/// <param name="Slot">The slot name.</param>
/// <param name="Provider">The bound provider's name, or <c>built-in</c>.</param>
[Label("en", "Rule provider"), Label("et", "Reegli pakkuja")]
public sealed record RuleBindingState(string Slot, string Provider);

/// <summary>
/// Binds a company's decision rule to a provider, or back to the built-in rule (docs/specs/rule-bindings.md §4).
/// Person-only; scope <c>setup.admin</c>.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="Slot">The rule's slot name, e.g. <c>planning.sourcing</c>.</param>
/// <param name="Provider">The provider's name, or <c>built-in</c>.</param>
/// <param name="Reason">Why, at most 200 characters; optional.</param>
[ContractName("rule-binding.set")]
[Label("en", "Choose rule provider"), Label("et", "Vali reegli pakkuja")]
[Hint("en", "Chooses who answers one of the company's decision rules: the built-in rule or an installed provider."), Hint("et", "Valib, kes vastab ettevõtte otsustusreeglile: sisseehitatud reegel või paigaldatud pakkuja.")]
public sealed record SetRuleBinding(
    Guid CommandId,
    [Label("en", "Rule"), Label("et", "Reegel")] string Slot,
    [Label("en", "Provider"), Label("et", "Pakkuja")] string Provider,
    [AgentVisible(TrustReasons.CompanyText)] [Label("en", "Reason"), Label("et", "Põhjus"), MaxTextLength(RuleBindings.MaxReasonLength)] string? Reason = null) : Command(CommandId);

/// <summary>The error codes of <c>rule-binding.set</c> (docs/specs/rule-bindings.md §5).</summary>
public static class RuleBindingErrorCodes
{
    /// <summary>The actor is not a person. Rule <c>person-required</c>.</summary>
    [Text("en", "Only a person can choose who answers a decision rule.")]
    [Text("et", "Otsustusreegli vastajat saab valida ainult inimene.")]
    [NextStep("en", "Ask an administrator to do it.")]
    [NextStep("et", "Palu seda teha administraatoril.")]
    public const string NeedsPerson = "rule-binding.needs-person";

    /// <summary>No module declares or provides the slot. Field <c>slot</c>, rule <c>rule-declared</c>.</summary>
    [Text("en", "No installed module has a rule {slot}.")]
    [Text("et", "Ühelgi paigaldatud moodulil pole reeglit {slot}.")]
    [NextStep("en", "Check the rule name.")]
    [NextStep("et", "Kontrolli reegli nime.")]
    public const string SlotUnknown = "rule-binding.slot-unknown";

    /// <summary>The slot is not a decision rule. Field <c>slot</c>, rule <c>rule-declared</c>.</summary>
    [Text("en", "{slot} is not a decision rule; a company cannot choose who answers it.")]
    [Text("et", "{slot} pole otsustusreegel; ettevõte ei saa selle vastajat valida.")]
    [NextStep("en", "Choose one of the decision rules on the System page.")]
    [NextStep("et", "Vali üks otsustusreeglitest süsteemi lehel.")]
    public const string SlotNotBindable = "rule-binding.slot-not-bindable";

    /// <summary>The provider is neither <c>built-in</c> nor registered on the slot. Field <c>provider</c>, rule <c>provider-registered</c>.</summary>
    [Text("en", "{provider} is not a provider of the rule {slot}.")]
    [Text("et", "{provider} ei ole reegli {slot} pakkuja.")]
    [NextStep("en", "Choose the built-in rule or one of: {known}.")]
    [NextStep("et", "Vali sisseehitatud reegel või üks neist: {known}.")]
    public const string ProviderUnknown = "rule-binding.provider-unknown";

    /// <summary>The reason is longer than 200 characters. Field <c>reason</c>, rule <c>max-length</c>, arg <c>max</c> (erratum RBE15).</summary>
    [Text("en", "The reason may have at most {max:number} characters.")]
    [Text("et", "Põhjuses võib olla kuni {max:number} märki.")]
    [NextStep("en", "Shorten the reason.")]
    [NextStep("et", "Lühenda põhjust.")]
    public const string ReasonTooLong = "rule-binding.reason-too-long";

    /// <summary><c>record.restore-version</c> of a binding. Field <c>record</c>, rule <c>binding-change-by-command</c>.</summary>
    [Text("en", "A rule binding is not set back to an earlier version; choose the provider again instead.")]
    [Text("et", "Reeglisidet ei taastata varasemaks versiooniks; vali pakkuja uuesti.")]
    [NextStep("en", "Choose the provider the earlier version named.")]
    [NextStep("et", "Vali pakkuja, mida varasem versioon nimetas.")]
    public const string RestoreNotSupported = "rule-binding.restore-not-supported";
}

/// <summary>
/// Opens read-side rule sessions over committed state (docs/specs/rule-bindings.md §3). The host gives every
/// <see cref="ReadScope"/> one through <see cref="ReadScope.Rules"/>.
/// </summary>
public interface IReadSideRules
{
    /// <summary>Loads the binding records of the named slots (unknown names are ignored) and opens a session.</summary>
    /// <param name="slots">The slots the computation will ask.</param>
    /// <param name="scaleItems">n of the read cap <c>64 + 2 × n</c>, e.g. the scope's item count.</param>
    /// <param name="cancellationToken">Cancels the reads.</param>
    Task<IRuleSession> OpenAsync(IReadOnlyList<string> slots, int scaleItems, CancellationToken cancellationToken);
}

/// <summary>A read-side computation's asks of decision rules (docs/specs/rule-bindings.md §3).</summary>
public interface IRuleSession
{
    /// <summary>True when the slot has no binding (or <c>built-in</c>) and no refinement is installed.</summary>
    /// <param name="slot">The slot name.</param>
    bool IsBuiltIn(string slot);

    /// <summary>
    /// The provider the company's binding of <paramref name="slot"/> names, as loaded when the session opened; null for no
    /// binding, <c>built-in</c>, a slot not opened and a tenant-wide session. Reads nothing.
    /// </summary>
    /// <param name="slot">The slot name.</param>
    string? BoundProvider(string slot);

    /// <summary>True when a bound provider or refinement of an opened slot has a prefetch.</summary>
    bool NeedsDiscovery { get; }

    /// <summary>Starts a discovery or a real pass.</summary>
    /// <param name="discovery">True for a discovery pass.</param>
    void BeginPass(bool discovery);

    /// <summary>The slot's answer by §2's steps; throws <see cref="StreamNotLoadedException"/> or <see cref="RuleRefusedException"/>.</summary>
    /// <typeparam name="TRequest">The slot's request type.</typeparam>
    /// <typeparam name="TResult">The slot's result type.</typeparam>
    /// <param name="slot">The slot.</param>
    /// <param name="request">The request.</param>
    TResult Provide<TRequest, TResult>(ProviderSlot<TRequest, TResult> slot, TRequest request)
        where TRequest : IRuleRequest;

    /// <summary>Loads the collected or missing streams; refuses <c>kernel.rule-reads-exceeded</c> past the cap.</summary>
    /// <param name="cancellationToken">Cancels the reads.</param>
    Task LoadPendingAsync(CancellationToken cancellationToken);

    /// <summary>
    /// <c>category/key@version</c>, ordinal: the existing bindings of every opened slot and every stream a provider or
    /// refinement read in the last real pass (absent ones at 0).
    /// </summary>
    IReadOnlyList<string> Reads { get; }
}
