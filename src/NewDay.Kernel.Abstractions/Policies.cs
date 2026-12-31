using System.Text.Json;

namespace NewDay.Kernel;

/// <summary>
/// The autonomy ladder (design doc "Trust and autonomy"): what the kernel does with a command a policy rule matches.
/// Ordered from the most to the least restrictive; spec docs/specs/slice-4/policy-engine.md decision 5.
/// </summary>
public enum AutonomyLevel
{
    /// <summary>Refused with <see cref="PolicyErrorCodes.SuggestOnly"/>; the result carries the plan as a proposal.</summary>
    SuggestOnly = 0,

    /// <summary>Not committed: stored as a pending approval a person approves or rejects.</summary>
    ApprovalRequired = 1,

    /// <summary>Runs, and leaves a notice in the company's queue.</summary>
    AutoRunWithNotice = 2,

    /// <summary>Runs as if no policy existed.</summary>
    AutoRunSilent = 3,
}

/// <summary>
/// One rule of a company's policy record (spec policy-engine decision 1): for an actor kind (and optionally one
/// principal) and a command pattern, a ladder level, optionally under a CEL condition.
/// </summary>
/// <param name="Code">Unique within the record: lowercase letters, digits and hyphens, at most 50.</param>
/// <param name="ActorKind">The actor kind it applies to: person, agent or plugin (never system).</param>
/// <param name="Command">An installed command's contract name, <c>&lt;prefix&gt;.*</c>, or <c>*</c>.</param>
/// <param name="Level">The ladder level.</param>
/// <param name="Condition">A CEL condition over <c>payload</c>, <c>actor</c> and <c>sources</c>; only on a rule naming one command exactly; null for none.</param>
/// <param name="ActorId">One principal's id (e.g. one agent), or null for every actor of the kind.</param>
[Label("en", "Policy rule")]
[Label("et", "Poliitika reegel")]
public sealed record PolicyRule(
    [Label("en", "Code"), Label("et", "Kood")] string Code,
    [Label("en", "Actor kind"), Label("et", "Tegija liik")] ActorKind ActorKind,
    [Label("en", "Command"), Label("et", "Käsk")] string Command,
    [Label("en", "Level"), Label("et", "Tase")] AutonomyLevel Level,
    [Label("en", "Condition"), Label("et", "Tingimus")] string? Condition = null,
    [Label("en", "Actor"), Label("et", "Tegija")] string? ActorId = null);

/// <summary>
/// Replaces the company's policy rules (a new version of <see cref="Policies.Record"/>). Person-only and needs a recent
/// sign-in (spec policy-engine decision 2).
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="Rules">The whole rule list; empty for none.</param>
[ContractName("policy.update")]
[RequiresReason]
[RequiresRecentSignIn]
[Label("en", "Change policy")]
[Label("et", "Muuda poliitikat")]
public sealed record UpdatePolicy(
    Guid CommandId,
    [Label("en", "Rules"), Label("et", "Reeglid")] IReadOnlyList<PolicyRule> Rules) : Command(CommandId);

/// <summary>The policy record's state.</summary>
/// <param name="Rules">The rules, in the order saved.</param>
[Label("en", "Policy"), Label("et", "Poliitika")]
public sealed record PolicyState(IReadOnlyList<PolicyRule> Rules);

/// <summary>The policy record of a company and the commands no policy ever checks (spec policy-engine decisions 1, 6).</summary>
public static class Policies
{
    /// <summary>The record category of policies.</summary>
    public const string Category = "policy";

    /// <summary>The rule code a decision names when only a consequence class required approval.</summary>
    public const string ConsequenceClassRule = "consequence-class";

    /// <summary>The governance commands no policy checks and no rule may name.</summary>
    public static IReadOnlyList<string> ExemptCommands { get; } = ["policy.update", "policy.set-second-person", "approval.approve", "approval.reject", "notice.dismiss"];

    /// <summary>The policy record of a company.</summary>
    /// <param name="company">The company.</param>
    public static StreamId Record(CompanyId company) => StreamId.For(Category, company.ToString());
}

/// <summary>What the policy decided for a plan (spec policy-engine decision 12). Null on a result when no rule matched and no consequence class applied.</summary>
/// <param name="Level">The plan's level: the most restrictive of its commands.</param>
/// <param name="Rule">The code of the rule that set the level; <see cref="Policies.ConsequenceClassRule"/> when only a consequence class did; null when none.</param>
/// <param name="PolicyVersion">The version of the company's policy record the decision read; null when it has none.</param>
/// <param name="ConsequenceClass">True when a consequence class raised the level to approval required.</param>
/// <param name="ApprovalId">The pending approval (created on execute, previewed on simulate) when approval is required and the proposal succeeds.</param>
/// <param name="NoticeId">The notice (created on execute, previewed on simulate) when the plan auto-runs with notice.</param>
public sealed record PolicyDecision(
    AutonomyLevel Level,
    string? Rule,
    long? PolicyVersion,
    bool ConsequenceClass,
    Guid? ApprovalId,
    Guid? NoticeId)
{
    /// <summary>For a suggest-only refusal, the whole plan as simulated; empty otherwise.</summary>
    [NotPersonalData("only a suggest-only refusal carries the proposal, on its result; a decision the kernel stores (approval, notice, queue item) has none")]
    public IReadOnlyList<StepResult> Proposal { get; init; } = [];

    /// <summary>
    /// The sync-reactor follow-up that set the level (spec docs/specs/reactor-follow-up-policy.md decision 6); null when a
    /// submitted command did. Part of the decision's equality.
    /// </summary>
    public PolicyFollowUp? FollowUp { get; init; }
}

/// <summary>
/// The sync-reactor follow-up that set a plan's policy level (spec docs/specs/reactor-follow-up-policy.md decision 6).
/// </summary>
/// <param name="Command">The follow-up's contract name.</param>
/// <param name="CommandId">The follow-up's command id, as its reactor derived it.</param>
/// <param name="FollowUpOf">The contract name of its root: the submitted command whose chain of reactions added it.</param>
public sealed record PolicyFollowUp(string Command, Guid CommandId, string FollowUpOf);

/// <summary>
/// The consequence classes: changes of the data of design doc "Untrusted input" never auto-run when they come from documents,
/// and an agent's general journal never does (<see cref="ManualJournal"/>).
/// </summary>
public enum ConsequenceClass
{
    /// <summary>A bank account (IBAN) of a party or of the company.</summary>
    BankAccount,

    /// <summary>Payment terms.</summary>
    PaymentTerms,

    /// <summary>A VAT number.</summary>
    VatNumber,

    /// <summary>A price.</summary>
    Price,

    /// <summary>An address.</summary>
    Address,

    /// <summary>
    /// A general journal posted or reversed by hand (spec docs/specs/agent-journals.md decision 1): an agent's command of this
    /// class always waits for a person, whatever its sources and whatever a rule says; nobody else's does. A request that
    /// only this class holds may be approved by the person the agent acts for (decision 3), so a command that does anything
    /// else must not carry it.
    /// </summary>
    ManualJournal,
}

/// <summary>Marks a command type that can change data of a <see cref="Kernel.ConsequenceClass"/> (spec policy-engine decision 7).</summary>
/// <param name="consequenceClass">The class.</param>
[AttributeUsage(AttributeTargets.Class, Inherited = false, AllowMultiple = true)]
public sealed class ConsequenceClassAttribute(ConsequenceClass consequenceClass) : Attribute
{
    /// <summary>The class.</summary>
    public ConsequenceClass Class { get; } = consequenceClass;
}

/// <summary>Reads consequence classes (spec policy-engine decision 7).</summary>
public static class ConsequenceClasses
{
    /// <summary>The provenance source kinds that are documents from outside.</summary>
    public static IReadOnlyList<string> DocumentSourceKinds { get; } = ["email", "e-invoice", "file"];

    /// <summary>The classes a command type is marked with, in declaration order, without repeats.</summary>
    /// <param name="commandType">A command type.</param>
    public static IReadOnlyList<ConsequenceClass> Of(Type commandType)
    {
        ArgumentNullException.ThrowIfNull(commandType);
        return [.. commandType.GetCustomAttributes(typeof(ConsequenceClassAttribute), inherit: false)
            .Cast<ConsequenceClassAttribute>()
            .Select(a => a.Class)
            .Distinct()];
    }
}

/// <summary>Error codes of policies. Stable: never rename a shipped code.</summary>
public static class PolicyErrorCodes
{
    /// <summary>The actor's level for the command is suggest-only. Rule: the rule's code; argument <c>command</c>.</summary>
    [Text("en", "This action is only a suggestion for you ({command:command}); a person has to run it.")]
    [Text("et", "See toiming on sinu jaoks ainult ettepanek ({command:command}); selle peab käivitama inimene.")]
    [NextStep("en", "Show the proposal to a person.")]
    [NextStep("et", "Näita ettepanekut inimesele.")]
    public const string SuggestOnly = "policy.suggest-only";

    /// <summary>A rule's condition failed while being evaluated; the command is denied. Rule: the rule's code.</summary>
    [Text("en", "A policy condition could not be checked, so the action was not run.")]
    [Text("et", "Poliitika tingimust ei õnnestunud kontrollida, seega toimingut ei käivitatud.")]
    [NextStep("en", "Ask an administrator to correct the policy.")]
    [NextStep("et", "Palu administraatoril poliitikat parandada.")]
    public const string ConditionFailed = "policy.condition-failed";

    /// <summary><c>policy.update</c> by anything but a person. Rule <c>person-required</c>.</summary>
    [Text("en", "Only a person can change the policy.")]
    [Text("et", "Poliitikat saab muuta ainult inimene.")]
    [NextStep("en", "Ask a person with company setup rights.")]
    [NextStep("et", "Palu seda inimeselt, kellel on ettevõtte seadistamise õigus.")]
    public const string PersonRequired = "policy.person-required";

    /// <summary>A rule code is not lowercase letters, digits and hyphens (at most 50).</summary>
    [Text("en", "A rule code may have only lowercase letters, digits and hyphens (at most 50).")]
    [Text("et", "Reegli koodis võivad olla ainult väiketähed, numbrid ja sidekriipsud (kuni 50).")]
    [NextStep("en", "Correct the code.")]
    [NextStep("et", "Paranda kood.")]
    public const string RuleCodeInvalid = "policy.rule-code-invalid";

    /// <summary>Two rules have the same code.</summary>
    [Text("en", "Two rules have the same code.")]
    [Text("et", "Kahel reeglil on sama kood.")]
    [NextStep("en", "Give each rule its own code.")]
    [NextStep("et", "Anna igale reeglile oma kood.")]
    public const string RuleDuplicate = "policy.rule-duplicate";

    /// <summary>A rule names the actor kind system.</summary>
    [Text("en", "A rule applies to people, agents or plugins only.")]
    [Text("et", "Reegel saab kehtida ainult inimestele, agentidele või pistikprogrammidele.")]
    [NextStep("en", "Choose person, agent or plugin.")]
    [NextStep("et", "Vali inimene, agent või pistikprogramm.")]
    public const string ActorKindInvalid = "policy.actor-kind-invalid";

    /// <summary>A rule's command pattern names no installed command.</summary>
    [Text("en", "No installed command matches this rule.")]
    [Text("et", "Sellele reeglile ei vasta ükski paigaldatud käsk.")]
    [NextStep("en", "Pick a command from the list, a module followed by .*, or *.")]
    [NextStep("et", "Vali käsk loendist, moodul koos .* või *.")]
    public const string CommandUnknown = "policy.command-unknown";

    /// <summary>A rule names a governance command (<see cref="Policies.ExemptCommands"/>).</summary>
    [Text("en", "Policies do not apply to this command.")]
    [Text("et", "Poliitikad sellele käsule ei kehti.")]
    [NextStep("en", "Remove the rule.")]
    [NextStep("et", "Eemalda reegel.")]
    public const string CommandExempt = "policy.command-exempt";

    /// <summary>A condition on a rule whose command is a pattern.</summary>
    [Text("en", "A condition needs a rule for one command.")]
    [Text("et", "Tingimus nõuab ühe käsu reeglit.")]
    [NextStep("en", "Name one command, or remove the condition.")]
    [NextStep("et", "Nimeta üks käsk või eemalda tingimus.")]
    public const string ConditionNeedsCommand = "policy.condition-needs-command";

    /// <summary>A condition does not parse or type-check against the command.</summary>
    [Text("en", "The condition is not valid for this command.")]
    [Text("et", "Tingimus ei sobi selle käsuga.")]
    [NextStep("en", "Correct the condition; write amounts with a decimal point, e.g. 2000.0.")]
    [NextStep("et", "Paranda tingimus; kirjuta summad punktiga, nt 2000.0.")]
    public const string ConditionInvalid = "policy.condition-invalid";

    /// <summary>The generic record set-back named the policy record or the company's second-person record; it suggests the record's own command.</summary>
    [Text("en", "This setting is set back by changing it again.")]
    [Text("et", "See säte taastatakse seda uuesti muutes.")]
    [NextStep("en", "Change it again to what it was before.")]
    [NextStep("et", "Muuda see uuesti selliseks, nagu see varem oli.")]
    public const string RestoreThroughUpdate = "policy.restore-through-update";

    /// <summary>
    /// A condition uses what the engine does not allow: a comprehension (<c>all</c>, <c>exists</c>, <c>exists_one</c>,
    /// <c>map</c>, <c>filter</c>), <c>matches()</c>, or more than 1,000 characters, so its cost stays bounded. Field
    /// <c>rules[i].condition</c>; rule <c>no-comprehensions</c>, <c>no-regex</c> or <c>max-length</c>.
    /// </summary>
    [Text("en", "This condition uses something policies do not allow.")]
    [Text("et", "See tingimus kasutab midagi, mida poliitikad ei luba.")]
    [NextStep("en", "Compare fields directly, without lists, regular expressions or very long conditions.")]
    [NextStep("et", "Võrdle välju otse, ilma loendite, regulaaravaldiste ja väga pikkade tingimusteta.")]
    public const string ConditionNotAllowed = "policy.condition-not-allowed";

    /// <summary>A warning of <c>policy.set-second-person</c> that turns the second person off (spec second-person-setting decision 8). No args.</summary>
    [Text("en", "One person can now approve their own requests and confirm a vendor's new bank account alone. Keep calling the vendor on the number you have on file.")]
    [Text("et", "Nüüd saab üks inimene oma taotlusi ise kinnitada ja hankija uue pangakonto üksi kinnitada. Helista hankijale alati numbril, mis sul juba on.")]
    public const string SecondPersonOff = "policy.second-person-off";
}

/// <summary>Pending approvals (spec policy-engine decisions 5, 8–10): one event stream per approval.</summary>
public static class Approvals
{
    /// <summary>The stream category of approvals.</summary>
    public const string Category = "approval";

    /// <summary>The stream of an approval.</summary>
    /// <param name="company">The company.</param>
    /// <param name="approvalId">The approval id.</param>
    public static StreamId Stream(CompanyId company, Guid approvalId) => StreamId.For(Category, $"{company}:{approvalId:D}");

    /// <summary>The id of the approval a plan needs: a UUID version 8 derived from tenant, company and plan id.</summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="company">The company.</param>
    /// <param name="planId">The plan id.</param>
    public static Guid Id(TenantId tenant, CompanyId company, Guid planId) =>
        DerivedIds.For(tenant, "approval", company.ToString(), planId.ToString("D"));

    /// <summary>The command id of the kernel's <see cref="RequestApproval"/> for a plan (also the plan id it commits under).</summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="company">The company.</param>
    /// <param name="planId">The plan id.</param>
    public static Guid RequestId(TenantId tenant, CompanyId company, Guid planId) =>
        DerivedIds.For(tenant, "approval-request", company.ToString(), planId.ToString("D"));

    /// <summary>
    /// Whether <paramref name="actor"/> is the person the asking agent acts for and may approve the waiting request themselves
    /// (spec docs/specs/agent-journals.md decisions 3 and 6). For everybody else four eyes says who may.
    /// </summary>
    /// <param name="approval">The request.</param>
    /// <param name="actor">Who reads or approves it.</param>
    public static bool OwnPersonMayApprove(ApprovalState approval, Actor actor)
    {
        ArgumentNullException.ThrowIfNull(approval);
        ArgumentNullException.ThrowIfNull(actor);
        return approval is { Status: ApprovalStatus.Pending, OwnPersonMayApprove: true }
            && actor.Kind == ActorKind.Person
            && approval.OnBehalfOf == actor;
    }

    /// <summary>
    /// Whether <paramref name="actor"/> may approve the waiting request although it is their own or their agent's: always when
    /// the request itself says so (<see cref="OwnPersonMayApprove(ApprovalState, Actor)"/>), else only while the company needs no
    /// second person (spec docs/specs/second-person-setting.md decision 9). Only a person may. False for anybody else's request.
    /// </summary>
    /// <param name="approval">The request.</param>
    /// <param name="actor">Who reads it.</param>
    /// <param name="secondPersonRequired">Whether the company needs a second person (<see cref="SecondPerson.IsRequired(IReadContext, CompanyId)"/>).</param>
    public static bool OwnMayApprove(ApprovalState approval, Actor actor, bool secondPersonRequired) =>
        OwnPersonMayApprove(approval, actor)
        || (!secondPersonRequired && approval.Status == ApprovalStatus.Pending && actor.Kind == ActorKind.Person && IsOwn(approval, actor));

    /// <summary>Whether <paramref name="actor"/> asked for the request or is the person it was made for.</summary>
    /// <param name="approval">The request.</param>
    /// <param name="actor">The actor.</param>
    public static bool IsOwn(ApprovalState approval, Actor actor)
    {
        ArgumentNullException.ThrowIfNull(approval);
        ArgumentNullException.ThrowIfNull(actor);
        return approval.RequestedBy == actor || approval.OnBehalfOf == actor;
    }
}

/// <summary>Notices of auto-run work (spec policy-engine decisions 5, 11): one event stream per notice.</summary>
public static class Notices
{
    /// <summary>The stream category of notices.</summary>
    public const string Category = "notice";

    /// <summary>The stream of a notice.</summary>
    /// <param name="company">The company.</param>
    /// <param name="noticeId">The notice id.</param>
    public static StreamId Stream(CompanyId company, Guid noticeId) => StreamId.For(Category, $"{company}:{noticeId:D}");

    /// <summary>The id of the notice a plan raises: a UUID version 8 derived from tenant, company and plan id.</summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="company">The company.</param>
    /// <param name="planId">The plan id.</param>
    public static Guid Id(TenantId tenant, CompanyId company, Guid planId) =>
        DerivedIds.For(tenant, "notice", company.ToString(), planId.ToString("D"));
}

/// <summary>One stored command of a pending approval, as its contract name and its input with the original command id.</summary>
/// <param name="Command">The contract name.</param>
/// <param name="Input">
/// The command as JSON (contract form, <c>commandId</c> included). The kernel reads it as the command <paramref name="Command"/>
/// names, so its personal members are sealed with their subjects' keys like the command's own (spec personal-data
/// decision 12 (v)).
/// </param>
public sealed record ProposedStep(
    string Command,
    [AgentVisible("a stored command, redacted by its own command type for a redacted reader (agent-redaction decision 6)")] [PersonalDataCommand(nameof(Command))]
    [UnattributedPersonalData("a stored command of a pending approval, as free JSON (spec personal-data PD62): the inventory reads it as the command its sibling Command names and seals that command's personal members (decision 12 (v), PD70-PD74); only the JSON of a command no installed module registers stays unattributed")]
    JsonElement Input);

/// <summary>
/// The derived policy facts of one judged command, as an approval stores them (spec docs/specs/policy-order-totals.md
/// decision 8): what the approver saw, compared again when the approval runs.
/// </summary>
/// <param name="CommandId">The judged command's id (a follow-up's derived id).</param>
/// <param name="Command">The command's contract name.</param>
/// <param name="Facts">The facts record's contract name.</param>
/// <param name="Values">The facts, as JSON (every member, null ones as <c>null</c>).</param>
public sealed record PolicyFactsEntry(
    Guid CommandId,
    string Command,
    string Facts,
    [NotPersonalData("policy facts are scalars whose strings are codes (spec policy-order-totals decision 1): the catalog refuses a facts record with free text or personal data")]
    JsonElement Values);

/// <summary>Where an approval stands.</summary>
public enum ApprovalStatus
{
    /// <summary>Waiting for a person.</summary>
    Pending,

    /// <summary>Approved: its commands committed.</summary>
    Approved,

    /// <summary>Rejected: its commands never run.</summary>
    Rejected,
}

/// <summary>Why a person rejected a proposal (design doc "Against rubber-stamping": rejections need a typed reason).</summary>
public enum RejectionReason
{
    /// <summary>The proposal is wrong (amount, party, account).</summary>
    Incorrect,

    /// <summary>It was already done.</summary>
    Duplicate,

    /// <summary>It is not needed.</summary>
    NotNeeded,

    /// <summary>It looks like fraud or an injected instruction.</summary>
    Suspicious,

    /// <summary>Something else; the note says what.</summary>
    Other,
}

/// <summary>A plan was stored for approval (stream <see cref="Approvals.Stream"/>).</summary>
/// <param name="ApprovalId">The approval id.</param>
/// <param name="PlanId">The plan's id.</param>
/// <param name="Steps">The plan's commands, in order.</param>
/// <param name="RequestedBy">The actor that submitted the plan.</param>
/// <param name="OnBehalfOf">The person it acted for, or null.</param>
/// <param name="CorrelationId">The plan's correlation id, or null.</param>
/// <param name="Provenance">The plan's provenance, or null.</param>
/// <param name="Decision">The policy decision (level approval required; no proposal).</param>
/// <param name="Scopes">The requester's token scopes (<see cref="CommandContext.Scopes"/>), sorted; null without a token. The approved commands run with the intersection of these and the approver's (decision 8).</param>
/// <param name="ProvenanceSealedFor">
/// The subjects (and key kinds) the provenance's reason and labels are sealed for: those the proposed steps name, with the
/// key kind of the data they seal (spec provenance-and-activity-log section 7, PV93); null or empty: none.
/// </param>
/// <param name="FollowUps">
/// The sync-reactor follow-ups of the proposal in step order, each as decided (after its defaulters, with its derived id):
/// what the approver saw and what approving it runs (spec reactor-follow-up-policy decisions 7 and 8). Empty when it has
/// none; null only on an approval stored before follow-ups were recorded.
/// </param>
/// <param name="Facts">
/// The derived policy facts of the judged commands whose facts were derived while the proposal was decided, in step order
/// (spec policy-order-totals decision 8): approving refuses when they changed. Empty when none; null only on an approval
/// stored before facts were recorded.
/// </param>
/// <param name="RequestedBySignedInPerson">
/// True when a person signed in now asked for the approval (#813), false when anyone else did (an agent, a plugin, the
/// system, or a person whose sign-in time was not known): only an approval asked for by a person signed in may run a
/// command marked <see cref="RequiresSignedInPersonAttribute"/>. Null on an approval stored before the flag was recorded.
/// </param>
/// <param name="OwnPersonMayApprove">
/// True when the person the asking agent acts for may approve the request (spec docs/specs/agent-journals.md decision 3):
/// nothing but the class manual-journal holds it. Worked out when the request is made. Null, on a request stored before the
/// flag was recorded, means no.
/// </param>
[ContractName("approval.requested")]
[Label("en", "Approval requested")]
[Label("et", "Kinnitust taotletud")]
public sealed record ApprovalRequested(
    Guid ApprovalId,
    Guid PlanId,
    IReadOnlyList<ProposedStep> Steps,
    Actor RequestedBy,
    Actor? OnBehalfOf,
    Guid? CorrelationId,
    Provenance? Provenance,
    PolicyDecision Decision,
    IReadOnlyList<string>? Scopes = null,
    IReadOnlyList<ProvenanceSeal>? ProvenanceSealedFor = null,
    IReadOnlyList<ProposedStep>? FollowUps = null,
    IReadOnlyList<PolicyFactsEntry>? Facts = null,
    bool? RequestedBySignedInPerson = null,
    [Label("en", "The person the agent acts for may approve"), Label("et", "Inimene, kelle nimel agent tegutseb, võib kinnitada")] bool? OwnPersonMayApprove = null) : Event, IProvenanceCarrier;

/// <summary>A person approved; the stored commands follow in the same plan.</summary>
/// <param name="ApprovalId">The approval id.</param>
/// <param name="Approver">The approving person.</param>
[ContractName("approval.approved")]
[Label("en", "Approved")]
[Label("et", "Kinnitatud")]
public sealed record ApprovalApproved(Guid ApprovalId, Actor Approver) : Event;

/// <summary>A person rejected; the stored commands never run.</summary>
/// <param name="ApprovalId">The approval id.</param>
/// <param name="RejectedBy">The rejecting person.</param>
/// <param name="Reason">The typed reason.</param>
/// <param name="Note">The note, or null.</param>
[ContractName("approval.rejected")]
[Label("en", "Rejected")]
[Label("et", "Tagasi lükatud")]
public sealed record ApprovalRejected(Guid ApprovalId, Actor RejectedBy, RejectionReason Reason, [AgentVisible(TrustReasons.CompanyText)] string? Note) : Event;

/// <summary>An approval's state.</summary>
/// <param name="ApprovalId">The approval id.</param>
/// <param name="PlanId">The plan's id.</param>
/// <param name="Steps">The stored commands.</param>
/// <param name="RequestedBy">The requesting actor.</param>
/// <param name="OnBehalfOf">The person it acted for, or null.</param>
/// <param name="CorrelationId">The correlation id, or null.</param>
/// <param name="Provenance">The provenance, or null.</param>
/// <param name="Decision">The policy decision.</param>
/// <param name="Status">Where it stands.</param>
/// <param name="DecidedBy">The person who approved or rejected it, or null while pending.</param>
/// <param name="Reason">The rejection reason, or null.</param>
/// <param name="Note">The rejection note, or null.</param>
/// <param name="Scopes">The requester's token scopes, sorted; null without a token.</param>
/// <param name="ProvenanceSealedFor">
/// The subjects (and key kinds) the provenance's reason and labels are sealed for: those the proposed steps name, with the
/// key kind of the data they seal (spec provenance-and-activity-log section 7, PV93); null or empty: none.
/// </param>
/// <param name="FollowUps">
/// The stored sync-reactor follow-ups, as the approver saw them (spec reactor-follow-up-policy decision 7); null only for
/// an approval stored before follow-ups were recorded.
/// </param>
/// <param name="Facts">The stored derived policy facts (spec policy-order-totals decision 8); null only for an approval stored before facts were recorded.</param>
/// <param name="RequestedBySignedInPerson">
/// Whether a person signed in asked for it (<see cref="ApprovalRequested.RequestedBySignedInPerson"/>, #813); null only
/// for an approval stored before the flag was recorded, which never runs a command marked
/// <see cref="RequiresSignedInPersonAttribute"/>.
/// </param>
/// <param name="OwnPersonMayApprove">Whether the person the asking agent acts for may approve it (<see cref="ApprovalRequested.OwnPersonMayApprove"/>); null means no.</param>
public sealed record ApprovalState(
    Guid ApprovalId,
    Guid PlanId,
    IReadOnlyList<ProposedStep> Steps,
    Actor RequestedBy,
    Actor? OnBehalfOf,
    Guid? CorrelationId,
    Provenance? Provenance,
    PolicyDecision Decision,
    ApprovalStatus Status,
    Actor? DecidedBy,
    RejectionReason? Reason,
    [AgentVisible(TrustReasons.CompanyText)] string? Note,
    IReadOnlyList<string>? Scopes = null,
    IReadOnlyList<ProvenanceSeal>? ProvenanceSealedFor = null,
    IReadOnlyList<ProposedStep>? FollowUps = null,
    IReadOnlyList<PolicyFactsEntry>? Facts = null,
    bool? RequestedBySignedInPerson = null,
    bool? OwnPersonMayApprove = null) : IProvenanceCarrier;

/// <summary>
/// The kernel's internal command that stores a plan for approval (spec policy-engine decision 5): the kernel commits it
/// itself, as the requesting actor, when the policy requires approval, so the request has its own audit record. No
/// surface offers it, and the kernel refuses it when a caller submits it.
/// </summary>
/// <param name="CommandId">Derived from the plan (<see cref="Approvals.RequestId"/>).</param>
/// <param name="ApprovalId">The approval id.</param>
/// <param name="PlanId">The plan's id.</param>
/// <param name="Steps">The plan's commands, in order.</param>
/// <param name="RequestedBy">The actor that submitted the plan.</param>
/// <param name="OnBehalfOf">The person it acted for, or null.</param>
/// <param name="CorrelationId">The plan's correlation id, or null.</param>
/// <param name="Provenance">The plan's provenance, or null.</param>
/// <param name="Decision">The policy decision.</param>
/// <param name="Scopes">The requester's token scopes, sorted; null without a token.</param>
/// <param name="ProvenanceSealedFor">
/// The subjects (and key kinds) the provenance's reason and labels are sealed for: those the proposed steps name, with the
/// key kind of the data they seal (spec provenance-and-activity-log section 7, PV93); null or empty: none.
/// </param>
/// <param name="FollowUps">The proposal's sync-reactor follow-ups as decided, in step order; empty when none.</param>
/// <param name="Facts">The derived policy facts of the judged commands, in step order; empty when none.</param>
[ContractName("approval.request")]
[Label("en", "Request approval")]
[Label("et", "Taotle kinnitust")]
public sealed record RequestApproval(
    Guid CommandId,
    Guid ApprovalId,
    Guid PlanId,
    IReadOnlyList<ProposedStep> Steps,
    Actor RequestedBy,
    Actor? OnBehalfOf,
    Guid? CorrelationId,
    Provenance? Provenance,
    PolicyDecision Decision,
    IReadOnlyList<string>? Scopes = null,
    IReadOnlyList<ProvenanceSeal>? ProvenanceSealedFor = null,
    IReadOnlyList<ProposedStep>? FollowUps = null,
    IReadOnlyList<PolicyFactsEntry>? Facts = null) : Command(CommandId), IProvenanceCarrier;

/// <summary>Approves a pending approval: runs its stored commands as their original actor, on behalf of the person that actor worked for.</summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="ApprovalId">The approval.</param>
[ContractName("approval.approve")]
[Label("en", "Approve")]
[Label("et", "Kinnita")]
public sealed record ApproveApproval(
    Guid CommandId,
    [Label("en", "Approval"), Label("et", "Kinnitus")] Guid ApprovalId) : Command(CommandId);

/// <summary>Rejects a pending approval with a typed reason.</summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="ApprovalId">The approval.</param>
/// <param name="Reason">Why.</param>
/// <param name="Note">A note, at most 500 characters; required for <see cref="RejectionReason.Other"/>.</param>
[ContractName("approval.reject")]
[Label("en", "Reject")]
[Label("et", "Lükka tagasi")]
public sealed record RejectApproval(
    Guid CommandId,
    [Label("en", "Approval"), Label("et", "Kinnitus")] Guid ApprovalId,
    [Label("en", "Reason"), Label("et", "Põhjus"),
     Option("incorrect", "en", "It is wrong"), Option("incorrect", "et", "See on vale"),
     Option("duplicate", "en", "It was already done"), Option("duplicate", "et", "See on juba tehtud"),
     Option("not-needed", "en", "It is not needed"), Option("not-needed", "et", "Seda pole vaja"),
     Option("suspicious", "en", "It looks suspicious"), Option("suspicious", "et", "See tundub kahtlane"),
     Option("other", "en", "Another reason"), Option("other", "et", "Muu põhjus")] RejectionReason Reason,
    [AgentVisible(TrustReasons.CompanyText)] [Label("en", "Note"), Label("et", "Märkus")] string? Note = null) : Command(CommandId);

/// <summary>Error codes of approvals. Stable: never rename a shipped code.</summary>
public static class ApprovalErrorCodes
{
    /// <summary>No approval has this id in the company. Field <c>approvalId</c>.</summary>
    [Text("en", "There is no such approval.")]
    [Text("et", "Sellist kinnitust pole.")]
    public const string NotFound = "approval.not-found";

    /// <summary>The approval was already approved or rejected. Field <c>approvalId</c>; argument <c>status</c>.</summary>
    [Text("en", "This approval is no longer waiting ({status}).")]
    [Text("et", "See kinnitus ei oota enam ({status}).")]
    public const string NotPending = "approval.not-pending";

    /// <summary>Approving or rejecting by anything but a person. Rule <c>person-required</c>.</summary>
    [Text("en", "Only a person can approve or reject.")]
    [Text("et", "Kinnitada või tagasi lükata saab ainult inimene.")]
    public const string PersonRequired = "approval.person-required";

    /// <summary>The actor that requested the approval tried to approve it. Rule <c>four-eyes</c>.</summary>
    [Text("en", "You cannot approve your own request.")]
    [Text("et", "Oma taotlust ei saa ise kinnitada.")]
    [NextStep("en", "Ask another person to approve it.")]
    [NextStep("et", "Palu kinnitust teiselt inimeselt.")]
    public const string SelfApproval = "approval.self-approval";

    /// <summary>A retry of a plan whose approval was rejected. Argument <c>reason</c>.</summary>
    [Text("en", "This plan was rejected ({reason}).")]
    [Text("et", "See plaan lükati tagasi ({reason}).")]
    [NextStep("en", "Make a new plan.")]
    [NextStep("et", "Koosta uus plaan.")]
    public const string Rejected = "approval.rejected";

    /// <summary>The reason <c>other</c> without a note. Field <c>note</c>.</summary>
    [Text("en", "Say why in the note.")]
    [Text("et", "Kirjuta põhjus märkusesse.")]
    public const string NoteRequired = "approval.note-required";

    /// <summary>The note is longer than 500 characters. Field <c>note</c>.</summary>
    [Text("en", "The note may be at most 500 characters.")]
    [Text("et", "Märkus võib olla kuni 500 märki.")]
    public const string NoteTooLong = "approval.note-too-long";

    /// <summary>
    /// A command of the plan already waits in another pending approval (same command id). Field <c>commandId</c> of the
    /// step; argument <c>approvalId</c>, the approval that holds it.
    /// </summary>
    [Text("en", "This action already waits for approval ({approvalId}).")]
    [Text("et", "See toiming ootab juba kinnitamist ({approvalId}).")]
    [NextStep("en", "Wait for the approval, or give the action a new id.")]
    [NextStep("et", "Oota kinnitamist või anna toimingule uus tunnus.")]
    public const string CommandAlreadyPending = "approval.command-already-pending";

    /// <summary>
    /// The plan approves another approval in the name of whoever asked for the plan, and they may not run a command of that
    /// approval now: no role, a token without the scope, or no longer a member (spec policy-engine decision 16). Rule
    /// <c>asker-may-run-the-commands</c>; argument <c>command</c>. HTTP 403.
    /// </summary>
    [Text("en", "Someone who asked for a plan in this approval may no longer run {command:command}.")]
    [Text("et", "Keegi, kes palus selles kinnituses olevat plaani, ei tohi enam käivitada käsku {command:command}.")]
    [NextStep("en", "Reject this approval and ask for a new one.")]
    [NextStep("et", "Lükka see kinnitus tagasi ja palu uut.")]
    public const string AskerNotPermitted = "approval.asker-not-permitted";

    /// <summary>
    /// Approving would run sync-reactor follow-ups other than the ones the approval stores (spec reactor-follow-up-policy
    /// decision 8). Field <c>approvalId</c>; rule <c>approved-follow-ups-unchanged</c>; arguments <c>command</c> (the
    /// derived follow-up's contract name, for <c>removed</c> the stored one) and <c>change</c> (<c>added</c>,
    /// <c>removed</c> or <c>changed</c>).
    /// </summary>
    [Text("en", "The commands this approval would run are no longer the ones you saw: {command:command} ({change}).")]
    [Text("et", "Käsud, mida see kinnitus käivitaks, ei ole enam need, mida nägid: {command:command} ({change}).")]
    [NextStep("en", "Reject this approval and ask for a new one.")]
    [NextStep("et", "Lükka see kinnitus tagasi ja palu uut.")]
    public const string FollowUpsChanged = "approval.follow-ups-changed";

    /// <summary>
    /// Approving would run a command whose derived policy facts differ from the ones the approval stores (spec
    /// docs/specs/policy-order-totals.md decision 8), or whose stored facts can no longer be derived. Field
    /// <c>approvalId</c>; rule <c>approved-facts-unchanged</c>; arguments <c>command</c> (the command's contract name) and
    /// <c>fact</c> (the first differing, missing or extra member in declaration order, or the facts record's contract name
    /// when the command no longer declares it).
    /// </summary>
    [Text("en", "The figures this approval was asked for have changed: {fact} of {command:command} is no longer what you saw.")]
    [Text("et", "Selle kinnitamise aluseks olnud näitajad on muutunud: käsu {command:command} {fact} ei ole enam see, mida nägid.")]
    [NextStep("en", "Reject this approval and ask for a new one.")]
    [NextStep("et", "Lükka kinnitamine tagasi ja küsi uus.")]
    public const string FactsChanged = "approval.facts-changed";
}

/// <summary>A plan auto-ran with notice (stream <see cref="Notices.Stream"/>).</summary>
/// <param name="NoticeId">The notice id.</param>
/// <param name="PlanId">The plan's id.</param>
/// <param name="Commands">The plan's contract names, in order.</param>
/// <param name="Actor">The actor that ran it.</param>
/// <param name="OnBehalfOf">The person it acted for, or null.</param>
/// <param name="Rule">The rule's code.</param>
[ContractName("notice.raised")]
[Label("en", "Notice")]
[Label("et", "Teade")]
public sealed record NoticeRaised(Guid NoticeId, Guid PlanId, IReadOnlyList<string> Commands, Actor Actor, Actor? OnBehalfOf, string Rule) : Event;

/// <summary>A person dismissed a notice.</summary>
/// <param name="NoticeId">The notice id.</param>
/// <param name="DismissedBy">The person.</param>
[ContractName("notice.dismissed")]
[Label("en", "Notice dismissed")]
[Label("et", "Teade suletud")]
public sealed record NoticeDismissed(Guid NoticeId, Actor DismissedBy) : Event;

/// <summary>A notice's state.</summary>
/// <param name="NoticeId">The notice id.</param>
/// <param name="PlanId">The plan's id.</param>
/// <param name="Commands">The plan's contract names.</param>
/// <param name="Actor">The actor that ran it.</param>
/// <param name="OnBehalfOf">The person it acted for, or null.</param>
/// <param name="Rule">The rule's code.</param>
/// <param name="Open">False once dismissed.</param>
/// <param name="DismissedBy">The person who dismissed it, or null.</param>
public sealed record NoticeState(Guid NoticeId, Guid PlanId, IReadOnlyList<string> Commands, Actor Actor, Actor? OnBehalfOf, string Rule, bool Open, Actor? DismissedBy);

/// <summary>Dismisses an open notice.</summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="NoticeId">The notice.</param>
[ContractName("notice.dismiss")]
[Label("en", "Dismiss notice")]
[Label("et", "Sulge teade")]
public sealed record DismissNotice(
    Guid CommandId,
    [Label("en", "Notice"), Label("et", "Teade")] Guid NoticeId) : Command(CommandId);

/// <summary>Error codes of notices. Stable: never rename a shipped code.</summary>
public static class NoticeErrorCodes
{
    /// <summary>No notice has this id in the company. Field <c>noticeId</c>.</summary>
    [Text("en", "There is no such notice.")]
    [Text("et", "Sellist teadet pole.")]
    public const string NotFound = "notice.not-found";

    /// <summary>The notice was already dismissed. Field <c>noticeId</c>.</summary>
    [Text("en", "This notice is already dismissed.")]
    [Text("et", "See teade on juba suletud.")]
    public const string NotOpen = "notice.not-open";

    /// <summary>Dismissing by anything but a person. Rule <c>person-required</c>.</summary>
    [Text("en", "Only a person can dismiss a notice.")]
    [Text("et", "Teadet saab sulgeda ainult inimene.")]
    public const string PersonRequired = "notice.person-required";
}
