using System.Text.RegularExpressions;

namespace NewDay.Kernel;

/// <summary>
/// A refusal with a stable, machine-readable shape, so agents and UIs can react without parsing text.
/// Handlers, validators and the kernel return these instead of throwing; an exception from a handler
/// is a bug, a <see cref="TypedError"/> is a business outcome.
/// </summary>
public sealed partial record TypedError
{
    /// <summary>Creates a typed error.</summary>
    /// <param name="code">
    /// Stable code, lowercase dotted, owned by the module that raises it, e.g. <c>sales.customer-blocked</c>.
    /// Never reuse or rename a shipped code.
    /// </param>
    /// <param name="message">Human-readable explanation in English; may change between versions.</param>
    /// <param name="field">JSON path of the offending field in the command, e.g. <c>lines[1].quantity</c>; null when the error is not about one field.</param>
    /// <param name="rule">The rule that was broken, e.g. <c>credit-limit</c> or <c>period-open</c>; null when the code says it all.</param>
    /// <param name="suggestion">The command a caller could run next to resolve the error; null when there is none.</param>
    /// <param name="args">
    /// The error's values by name as invariant text (dates <c>yyyy-MM-dd</c>, decimals with a dot, contract and scope
    /// names), which the localized texts of the code name as placeholders (spec <c>docs/specs/explain-palette-et.md</c>
    /// decision 5); null or empty when the error names no value.
    /// </param>
    /// <exception cref="ArgumentException">The code is malformed or the message is empty.</exception>
    public TypedError(string code, string message, string? field = null, string? rule = null, SuggestedCommand? suggestion = null, IReadOnlyDictionary<string, string>? args = null)
    {
        if (code is null || !CodePattern().IsMatch(code))
        {
            throw new ArgumentException($"Error code '{code}' must be lowercase dot-separated segments, e.g. 'sales.customer-blocked'.", nameof(code));
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(message);
        Code = code;
        Message = message;
        Field = field;
        Rule = rule;
        Suggestion = suggestion;
        Args = args is { Count: > 0 } ? new SortedDictionary<string, string>(args.ToDictionary(), StringComparer.Ordinal) : null;
    }

    /// <summary>Stable machine-readable code.</summary>
    public string Code { get; }

    /// <summary>Human-readable explanation.</summary>
    [AgentVisible("a module's own text; a message that quotes an outside file is marked QuotesOutsideText and hidden from redacted readers")]
    public string Message { get; }

    /// <summary>JSON path of the offending field, or null.</summary>
    public string? Field { get; }

    /// <summary>The rule that was broken, or null.</summary>
    public string? Rule { get; }

    /// <summary>A command that could resolve the error, or null.</summary>
    /// <remarks>
    /// Agent-visible (spec currencies §8.7, AR3): a live error's suggestion is the command and reason the raising module
    /// builds. The reason may quote an identifier read from a parsed file (e.g. a statement's IBAN, checked to be one
    /// before it is quoted), which the same answer also shows elsewhere; a partner plugin's reason is passed through as
    /// the plugin gives it. A schedule's run record stored before #741 keeps its suggestion in
    /// <see cref="ScheduleRunError.Suggestion"/>, which is <see cref="UntrustedTextAttribute">untrusted</see> instead.
    /// </remarks>
    [AgentVisible("built by the raising module; its reason may quote an identifier from a parsed file that the same answer also shows")]
    public SuggestedCommand? Suggestion { get; }

    /// <summary>The error's values by name as invariant text, sorted by name; null when it names none.</summary>
    public IReadOnlyDictionary<string, string>? Args { get; }

    /// <summary>
    /// True when the message quotes text from an outside file (<see cref="UntrustedErrors.QuotesOutsideText"/>): the
    /// Contracts error writers then show a reader that does not see untrusted text the code's catalog message instead
    /// (spec docs/specs/agent-redaction.md decision 8). Never serialized, not part of equality.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool QuotesOutside { get; init; }

    /// <summary>Equal when every member is, the arguments compared by content.</summary>
    /// <param name="other">The other error.</param>
    public bool Equals(TypedError? other) =>
        other is not null
        && Code == other.Code
        && Message == other.Message
        && Field == other.Field
        && Rule == other.Rule
        && Equals(Suggestion, other.Suggestion)
        && (Args ?? Empty).OrderBy(a => a.Key, StringComparer.Ordinal).SequenceEqual((other.Args ?? Empty).OrderBy(a => a.Key, StringComparer.Ordinal));

    /// <inheritdoc />
    public override int GetHashCode()
    {
        var hash = HashCode.Combine(Code, Message, Field, Rule, Suggestion);
        foreach (var (name, value) in Args ?? Empty)
        {
            hash = HashCode.Combine(hash, name, value);
        }

        return hash;
    }

    private static readonly IReadOnlyDictionary<string, string> Empty = new Dictionary<string, string>();

    [GeneratedRegex("^[a-z][a-z0-9-]*(\\.[a-z0-9][a-z0-9-]*)+$", RegexOptions.CultureInvariant)]
    private static partial Regex CodePattern();
}

/// <summary>Builds the named arguments of a <see cref="TypedError"/>.</summary>
public static class ErrorArgs
{
    /// <summary>
    /// The arguments with a value, by name; a null or blank value is left out, so a text's optional part that names
    /// it (<c>[ {account}]</c>) is not shown. Null when none has a value.
    /// </summary>
    /// <param name="args">The names and invariant values (dates <c>yyyy-MM-dd</c>, decimals with a dot).</param>
    public static IReadOnlyDictionary<string, string>? Of(params (string Name, string? Value)[] args)
    {
        ArgumentNullException.ThrowIfNull(args);
        var named = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (name, value) in args)
        {
            if (!string.IsNullOrWhiteSpace(value))
            {
                named[name] = value;
            }
        }

        return named.Count > 0 ? named : null;
    }

    /// <summary>A date as an argument value: <c>yyyy-MM-dd</c>.</summary>
    /// <param name="date">The date.</param>
    public static string Date(DateOnly date) => date.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
}

/// <summary>A command a caller could run next, offered with a <see cref="TypedError"/>.</summary>
/// <param name="Command">The contract name of the suggested command, e.g. <c>finance.open-period</c>.</param>
/// <param name="Reason">Why it would help, in one sentence.</param>
public sealed record SuggestedCommand(string Command, [AgentVisible(TrustReasons.CompanyText)] string Reason);

/// <summary>Error codes raised by the kernel itself. Module codes start with the module's name instead.</summary>
public static class KernelErrorCodes
{
    /// <summary>No handler is registered for the command's type.</summary>
    [Text("en", "There is no such command.")]
    [Text("et", "Sellist käsku pole.")]
    public const string UnknownCommand = "kernel.unknown-command";

    /// <summary>The command id was already used for a different payload.</summary>
    [Text("en", "This command id was already used for another command.")]
    [Text("et", "Seda käsu tunnust on juba kasutatud teise käsu jaoks.")]
    public const string CommandIdReused = "kernel.command-id-reused";

    /// <summary>A journal entry does not balance, is empty, or mixes accounting currencies.</summary>
    [Text("en", "The journal entry does not balance.")]
    [Text("et", "Kanne ei ole tasakaalus.")]
    public const string UnbalancedEntry = "kernel.unbalanced-entry";

    /// <summary>
    /// A command posted an entry marked closing without being registered as a closing command (rule <c>closing-command</c>),
    /// or a closing entry holds a line of a parallel ledger (rule <c>closing-primary-ledger</c>); arg <c>command</c> is the
    /// command's contract name (docs/specs/year-end-close.md decisions 4 and 6).
    /// </summary>
    [Text("en", "{command} may not post a closing entry.")]
    [Text("et", "{command} ei tohi sulgemiskannet postitada.")]
    [NextStep("en", "Close the year with the year-end close, or post this entry without the closing mark.")]
    [NextStep("et", "Sulge aasta aastalõpu sulgemisega või postita see kanne ilma sulgemismärgita.")]
    public const string ClosingEntryNotAllowed = "kernel.closing-entry-not-allowed";

    /// <summary>A handler emitted an event type that no module registered.</summary>
    [Text("en", "A module produced an event that is not registered.")]
    [Text("et", "Moodul tekitas registreerimata sündmuse.")]
    public const string UnknownEvent = "kernel.unknown-event";

    /// <summary>A handler requested a number from a series that does not exist.</summary>
    [Text("en", "The number series does not exist.")]
    [Text("et", "Sellist numbriseeriat pole.")]
    public const string UnknownNumberSeries = "kernel.unknown-number-series";

    /// <summary>A plan was empty, too long, or reactors produced too many follow-up commands.</summary>
    [Text("en", "The plan is empty or too long.")]
    [Text("et", "Plaan on tühi või liiga pikk.")]
    public const string InvalidPlan = "kernel.invalid-plan";

    /// <summary>
    /// A plan touches more distinct names (streams read or written, records, synchronous rows, number series, the period
    /// calendar) than the kernel's plan footprint limit (docs/specs/slice-4/period-close.md decision 17, #318). Field
    /// null, rule <c>plan-footprint</c>, no suggestion; args <c>limit</c> and <c>command</c> (the refused step's contract
    /// name). Nothing of the plan is written; the simulation gives the same refusal.
    /// </summary>
    [Text("en", "{command} needs more than {limit} records at once, the most one plan may touch. Nothing was saved.")]
    [Text("et", "{command} vajab korraga rohkem kui {limit} kirjet, rohkem kui üks plaan tohib puudutada. Midagi ei salvestatud.")]
    [NextStep("en", "Ask an administrator about the plan footprint limit (Kernel:MaxPlanFootprint).")]
    [NextStep("et", "Palu administraatoril plaani mahupiirang (Kernel:MaxPlanFootprint) üle vaadata.")]
    public const string PlanTooLarge = "kernel.plan-too-large";

    /// <summary>
    /// The database's shared lock table could not hold the plan's locks at that moment (SQLSTATE 53200 where the plan's
    /// advisory locks are taken; docs/specs/slice-4/period-close.md decision 18, #318). Field null, rule
    /// <c>lock-table-full</c>, no suggestion; args <c>command</c> (the plan's first step's contract name) and <c>locks</c>
    /// (the locks the plan needed). Nothing was written; not stored as the plan's result, so a retry runs it again.
    /// </summary>
    [Text("en", "The database could not lock everything {command} needs at this moment. Nothing was saved.")]
    [Text("et", "Andmebaas ei saanud praegu lukustada kõike, mida {command} vajab. Midagi ei salvestatud.")]
    [NextStep("en", "Try again with the same command id; if it keeps failing, ask an administrator.")]
    [NextStep("et", "Proovi sama käsutunnusega uuesti; kui see ikka ei õnnestu, pöördu administraatori poole.")]
    public const string LocksExhausted = "kernel.locks-exhausted";

    /// <summary>A command needs a provider slot that no installed module fills.</summary>
    [Text("en", "No installed module provides what this command needs.")]
    [Text("et", "Ükski paigaldatud moodul ei paku seda, mida see käsk vajab.")]
    public const string NoProvider = "kernel.no-provider";

    /// <summary>
    /// The derived policy facts of a command could not be computed: its derivation threw (spec
    /// docs/specs/policy-order-totals.md decision 3). Rule <c>policy-facts-derivable</c>; arguments <c>command</c> and
    /// <c>facts</c> (the facts record's contract name). Nothing of the plan is written.
    /// </summary>
    [Text("en", "The policy figures of {command:command} could not be computed ({facts}). Nothing was saved.")]
    [Text("et", "Käsu {command:command} poliitika näitajaid ei õnnestunud arvutada ({facts}). Midagi ei salvestatud.")]
    public const string PolicyFactsFailed = "kernel.policy-facts-failed";

    /// <summary>
    /// A module's handler or a contributor emitted an event into a stream the kernel owns (a period
    /// calendar, a number series definition); only the kernel's own commands change those.
    /// </summary>
    [Text("en", "Only the system's own commands may change this data.")]
    [Text("et", "Neid andmeid saavad muuta ainult süsteemi enda käsud.")]
    public const string ReservedStream = "kernel.reserved-stream";

    /// <summary>
    /// A decision wrote a stream the wrong way: an event into a versioned record or a synchronous
    /// projection's category, or a record save into a category that is not a record category.
    /// </summary>
    [Text("en", "A module tried to save data the wrong way.")]
    [Text("et", "Moodul püüdis andmeid valel viisil salvestada.")]
    public const string WrongStreamKind = "kernel.wrong-stream-kind";

    /// <summary>
    /// An event would fold into a synchronous projection row whose key is not a valid stream key
    /// (empty, or containing '/'), e.g. a document number from another module.
    /// </summary>
    [Text("en", "A module tried to save a row under an invalid key.")]
    [Text("et", "Moodul püüdis salvestada rida vigase võtmega.")]
    public const string InvalidProjectionKey = "kernel.invalid-projection-key";

    /// <summary>
    /// A state would be listed in a list index under an invalid entry: an empty partition or sort key, a NUL character
    /// in either, or two entries of one state with the same partition and sort key (docs/specs/paged-read-models.md L8).
    /// </summary>
    [Text("en", "A module tried to list a record under an invalid key.")]
    [Text("et", "Moodul püüdis kirje loendisse lisada vigase võtmega.")]
    public const string InvalidIndexKey = "kernel.invalid-index-key";

    /// <summary>
    /// A client sent a command or plan id that is a UUID version 8: the kernel derives its own ids (schedule
    /// occurrences, pack steps, seeds) as version 8, so the gateway refuses them from clients (spec currencies X28).
    /// </summary>
    [Text("en", "This id is reserved for the system.")]
    [Text("et", "See tunnus on süsteemi jaoks reserveeritud.")]
    public const string ReservedId = "kernel.reserved-id";

    /// <summary>
    /// A person ran a command marked <see cref="RequiresRecentSignInAttribute"/> without a sign-in within
    /// <see cref="RequiresRecentSignInAttribute.Window"/> of the kernel's clock (or with no known sign-in time): sign in
    /// again and retry (step-up; spec docs/specs/slice-3/bank.md B60, B92). Rule <c>recent-sign-in</c>.
    /// </summary>
    [Text("en", "This action needs a recent sign-in.")]
    [Text("et", "See toiming nõuab hiljutist sisselogimist.")]
    public const string RecentSignInRequired = "kernel.recent-sign-in-required";

    /// <summary>
    /// A sync reactor returned a command marked <see cref="RequiresRecentSignInAttribute"/> as a follow-up: a step-up
    /// command only ever runs when its caller asked for it (spec docs/specs/slice-3/bank.md B93, #223 review).
    /// </summary>
    [Text("en", "This action needs a recent sign-in and cannot run as a follow-up of another command.")]
    [Text("et", "See toiming nõuab hiljutist sisselogimist ega saa käivituda teise käsu järeltoiminguna.")]
    public const string StepUpInFollowUp = "kernel.step-up-in-follow-up";

    /// <summary>
    /// A sync reactor returned a governance command (<c>policy.update</c>, <c>policy.set-second-person</c>, <c>approval.approve</c>, <c>approval.reject</c>,
    /// <c>notice.dismiss</c> or <c>approval.request</c>) as a follow-up: those run only when someone asks for them (spec
    /// docs/specs/reactor-follow-up-policy.md decision 2). Rule <c>governance-not-follow-up</c>; argument <c>command</c>.
    /// </summary>
    [Text("en", "{command:command} runs only when a person asks for it, never as a command that another command adds.")]
    [Text("et", "{command:command} käivitub ainult siis, kui inimene seda palub, mitte kunagi teise käsu lisatud käsuna.")]
    public const string GovernanceNotFollowUp = "kernel.governance-not-follow-up";

    /// <summary>
    /// A command marked <see cref="RequiresSignedInPersonAttribute"/> without its own code was run by someone other than a
    /// person signed in now (an agent, a plugin, the system, or a person whose sign-in time is not known, as a schedule's
    /// run). No field, rule <c>signed-in-person</c>, no arguments (#813).
    /// </summary>
    [Text("en", "Only a person who is signed in can do this.")]
    [Text("et", "Seda saab teha ainult sisse loginud inimene.")]
    public const string SignedInPersonRequired = "kernel.signed-in-person-required";

    /// <summary>
    /// A sync reactor returned a command marked <see cref="RequiresSignedInPersonAttribute"/> as a follow-up, at any depth:
    /// such a command only runs when a signed-in person asks for it (#813). Nothing of the plan is written. Rule
    /// <c>person-only-not-follow-up</c>, no arguments.
    /// </summary>
    [Text("en", "Only a signed-in person can do this, so it cannot run as a follow-up of another command.")]
    [Text("et", "Seda saab teha ainult sisse loginud inimene, seega ei saa see käivituda teise käsu järeltoiminguna.")]
    public const string PersonOnlyInFollowUp = "kernel.person-only-in-follow-up";

    /// <summary>
    /// A reason is required and was not given: the actor is an agent (rule <c>agent-reason</c>), or the command is marked
    /// <see cref="RequiresReasonAttribute"/> (rule <c>requires-reason</c>). An error of an execution, a warning of a
    /// simulation; field <c>provenance.reason</c> or the command's reason member (spec
    /// docs/specs/provenance-and-activity-log.md PV20, PV43).
    /// </summary>
    [Text("en", "A reason is required: say why this is done.")]
    [Text("et", "Põhjus on kohustuslik: kirjuta, miks seda tehakse.")]
    [NextStep("en", "Run it again with a reason: say why in the Reason field.")]
    [NextStep("et", "Käivita uuesti koos põhjusega: kirjuta väljale Põhjus, miks seda teed.")]
    public const string ReasonRequired = "kernel.reason-required";

    /// <summary>
    /// The reason member of a command marked <see cref="RequiresReasonAttribute"/> holds text the rules of
    /// <c>provenance.reason</c> do not take: over 1000 characters (rule <c>max-length</c>) or not plain text, a U+0000
    /// included (rule <c>plain-text</c>). Refused in execute and simulate before the step's hooks, at the member's field,
    /// as the member becomes the audit's reason (#201). The same code as the envelope's and a schedule's refusal.
    /// </summary>
    [Text("en", "The reason must be plain text of at most 1000 characters.")]
    [Text("et", "Põhjus peab olema lihttekst ja kuni 1000 märki pikk.")]
    public const string ReasonInvalid = "provenance.invalid-reason";

    /// <summary>
    /// A later step of an add-only plan (<see cref="CommandPlan.AddOnly"/>) would change data that existed when the plan
    /// started (an event or record into a stream whose version was above 0), post a journal entry or draw a number (spec
    /// docs/specs/auto-pack-updates.md section 5). Field: the step's command contract name; rule <c>add-only</c>; arg
    /// <c>stream</c> when a stream is the cause.
    /// </summary>
    [Text("en", "An automatic update may only add records; this step would change existing data, post or draw a number.")]
    [Text("et", "Automaatne uuendus tohib ainult kirjeid lisada; see samm muudaks olemasolevaid andmeid, kirjendaks või võtaks numbri.")]
    public const string AddOnlyViolation = "kernel.add-only-violation";

    /// <summary>
    /// A command marked <see cref="AddOnlyPlanAttribute"/> anywhere except as the first step of an add-only plan
    /// (spec docs/specs/auto-pack-updates.md section 5). Field <c>steps[i]</c>, rule <c>add-only-plan</c>.
    /// </summary>
    [Text("en", "This command runs only as the first step of an add-only plan.")]
    [Text("et", "See käsk käivitub vaid lisamisplaani esimese sammuna.")]
    public const string AddOnlyPlanRequired = "kernel.add-only-plan-required";

    /// <summary>
    /// An add-only plan whose first command is not marked <see cref="AddOnlyPlanAttribute"/> (spec
    /// docs/specs/auto-pack-updates.md section 5). Field <c>steps[0]</c>, rule <c>add-only-first-step</c>.
    /// </summary>
    [Text("en", "An add-only plan must start with a command made for it.")]
    [Text("et", "Lisamisplaan peab algama selleks mõeldud käsuga.")]
    public const string AddOnlyPlanInvalid = "kernel.add-only-plan-invalid";

    // Rule bindings (docs/specs/rule-bindings.md §5, #549).

    /// <summary>A rule's request names another company than the context's. Rule <c>rule-own-company</c>; args <c>slot</c>, <c>company</c>.</summary>
    [Text("en", "A decision rule was asked for another company than this one.")]
    [Text("et", "Otsustusreeglit küsiti teise ettevõtte kohta kui see.")]
    public const string RuleCompanyMismatch = "kernel.rule-company-mismatch";

    /// <summary>The company's binding names a provider that is not installed. Rule <c>bound-provider-installed</c>; args <c>slot</c>, <c>provider</c>.</summary>
    [Text("en", "The company's rule {slot} is answered by {provider}, which is not installed.")]
    [Text("et", "Ettevõtte reeglile {slot} vastab {provider}, mis pole paigaldatud.")]
    [NextStep("en", "Choose another provider or the built-in rule.")]
    [NextStep("et", "Vali teine pakkuja või sisseehitatud reegel.")]
    public const string RuleProviderMissing = "kernel.rule-provider-missing";

    /// <summary>A rule provider or refinement threw. Rule <c>provider-total</c>; args <c>slot</c>, <c>provider</c>.</summary>
    [Text("en", "The company's rule {slot} could not be answered: {provider} failed.")]
    [Text("et", "Ettevõtte reeglile {slot} ei saadud vastust: {provider} ebaõnnestus.")]
    [NextStep("en", "Choose another provider or the built-in rule.")]
    [NextStep("et", "Vali teine pakkuja või sisseehitatud reegel.")]
    public const string RuleProviderFailed = "kernel.rule-provider-failed";

    /// <summary>A provider step's result failed the slot's check. Rule <c>rule-result-valid</c>; args <c>slot</c>, <c>provider</c>, <c>problem</c>.</summary>
    [Text("en", "The company's rule {slot} got an answer from {provider} that is not valid: {problem}")]
    [Text("et", "Ettevõtte reegel {slot} sai pakkujalt {provider} vigase vastuse: {problem}")]
    [NextStep("en", "Choose another provider or the built-in rule.")]
    [NextStep("et", "Vali teine pakkuja või sisseehitatud reegel.")]
    public const string RuleResultInvalid = "kernel.rule-result-invalid";

    /// <summary>
    /// A provider of a chained slot dropped or weakened what a provider before it answered, in a slot whose answers must be
    /// kept (<see cref="ProviderSlot{TRequest, TResult}.KeepsEarlierAnswers"/>; spec docs/specs/slice-4/period-close.md
    /// erratum #909). No field; rule <c>earlier-answers-kept</c>; args <c>slot</c>, <c>provider</c> (the module), <c>problem</c>.
    /// </summary>
    [Text("en", "The module {provider} removed or weakened what another module reported ({slot}): {problem}")]
    [Text("et", "Moodul {provider} eemaldas või nõrgendas teise mooduli teadet ({slot}): {problem}")]
    [NextStep("en", "Update or remove the module {provider}.")]
    [NextStep("et", "Uuenda moodulit {provider} või eemalda see.")]
    public const string ProviderDroppedAnswer = "kernel.provider-dropped-answer";

    /// <summary>
    /// A provider of such a slot gave an answer from which what later providers must keep cannot be told, e.g. a list with nothing
    /// in one place (spec docs/specs/slice-4/period-close.md erratum #909, PC106). No field; rule <c>provider-answer-valid</c>;
    /// args <c>slot</c>, <c>provider</c> (the module).
    /// </summary>
    [Text("en", "The module {provider} gave an answer that cannot be used ({slot}).")]
    [Text("et", "Mooduli {provider} vastust ei saa kasutada ({slot}).")]
    [NextStep("en", "Update or remove the module {provider}.")]
    [NextStep("et", "Uuenda moodulit {provider} või eemalda see.")]
    public const string ProviderAnswerInvalid = "kernel.provider-answer-invalid";

    /// <summary>A read-side computation's providers read more streams than the cap. Rule <c>provider-reads-bounded</c>; args <c>slot</c>, <c>provider</c>, <c>max</c>.</summary>
    [Text("en", "Answering the rule {slot} would read more than {max:number} records ({provider} reads too much).")]
    [Text("et", "Reeglile {slot} vastamine loeks rohkem kui {max:number} kirjet ({provider} loeb liiga palju).")]
    [NextStep("en", "Choose another provider or the built-in rule.")]
    [NextStep("et", "Vali teine pakkuja või sisseehitatud reegel.")]
    public const string RuleReadsExceeded = "kernel.rule-reads-exceeded";
}
