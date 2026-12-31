using System.Text.Json;

namespace NewDay.Kernel;

/// <summary>
/// Applies the company's policy to a plan before anything of it commits (spec docs/specs/slice-4/policy-engine.md
/// decisions 4–7, 10, 12). Pure: it reads the policy record and the plan's approval from the state view, decides the
/// plan through the runner exactly as without a policy, and turns that decision into what the ladder level allows:
/// <list type="bullet">
/// <item>auto-run silent: the decision as it is, with the policy decision recorded;</item>
/// <item>auto-run with notice: the decision plus a <see cref="NoticeRaised"/> in the same commit;</item>
/// <item>approval required: the kernel's <see cref="RequestApproval"/> instead, while the result shows the proposal;</item>
/// <item>suggest-only: a refusal that carries the proposal.</item>
/// </list>
/// Without a policy record and without a consequence class the plan runs exactly as before.
/// </summary>
internal static class PlanPolicy
{
    /// <summary>Decides a plan under the company's policy.</summary>
    /// <param name="catalog">The catalog.</param>
    /// <param name="context">The plan's context, provenance included.</param>
    /// <param name="plan">The plan.</param>
    /// <param name="state">Committed state as of the decision.</param>
    /// <param name="now">The kernel's clock, for when an approval or a notice joins the queue.</param>
    /// <param name="maxSteps">The kernel's step cap: a plan stored for approval must still run with its approve step.</param>
    /// <param name="decide">
    /// Decides the plan's commands (the same for every level), deriving the policy facts of the judged commands whose
    /// contract name it is given (spec policy-order-totals decision 3).
    /// </param>
    public static PlanOutcome Apply(ModuleCatalog catalog, CommandContext context, CommandPlan plan, IStateView state, DateTimeOffset now, int maxSteps, Func<IReadOnlySet<string>, PlanOutcome> decide)
    {
        // Spec reactor-follow-up-policy decision 4: follow-ups exist only once the plan is decided, so the policy judges
        // the decided plan. Deciding is pure; nothing of it commits unless the policy lets it. The policy record is looked
        // up first, on the same view, only to know which commands a facts rule wants (spec policy-order-totals decision
        // 3); nothing of that look-up is recorded: the record's read is recorded below, as before.
        var outcome = decide(WantedCommands(context, state));

        // Decision 1: every command the plan runs is judged, sync-reactor follow-ups at any depth included, except the
        // governance commands (policy-engine decision 6: a bad rule can always be undone) and the commands an approval
        // runs (the plan a person approved is not judged again).
        // A submitted command after a refused step was not reached, but is judged all the same, as a submitted command
        // after the reached steps in plan order, so its policy refusal still comes before the plan's own (decisions 6, 9).
        var reached = outcome.Lineage.Select(l => l.Command.CommandId).ToHashSet();
        var judged = outcome.Lineage
            .Select((entry, step) => new Judged(step, entry))
            .Concat(plan.Commands
                .Where(c => !reached.Contains(c.CommandId))
                .Select((c, k) => new Judged(outcome.Lineage.Count + k, new StepLineage(c, outcome.Lineage.Count + k, FollowUp: false, ApprovalId: null))))
            .Where(j => j.Entry.ApprovalId is null && GovernanceName(catalog, j.Entry.Command) is null)
            .ToArray();
        if (judged.Length == 0)
        {
            return outcome;
        }

        // Decision 7: which commands a consequence class raises to approval required. Sources no one vouches for (a
        // caller's claims) may raise a command, never lower it, and reach conditions only as claimedSources; conditions'
        // sources are the vouched ones, the kernel's and its trusted workers' (review M1 of #368, PV90-PV92).
        var kinds = context.Provenance?.Sources.Select(s => s.Kind).ToArray() ?? [];
        var vouched = context.Provenance is { Vouched: true };
        IReadOnlyList<string> sources = vouched ? kinds : [];
        string[] claimedSources = vouched ? [] : kinds;
        var namesDocument = kinds.Any(k => ConsequenceClasses.DocumentSourceKinds.Contains(k, StringComparer.Ordinal));
        var raisedBy = judged.ToDictionary(j => j.Step, j => Raised(context.Actor.Kind, context.Provenance, namesDocument, j.Entry.Command));
        var markedJudged = judged.Where(j => raisedBy[j.Step] != RaisedBy.Nothing).ToArray();
        var marked = markedJudged.Select(j => j.Step).ToHashSet();
        var rulesApply = context.Actor.Kind != ActorKind.System;
        if (!rulesApply && marked.Count == 0)
        {
            return outcome;
        }

        // Without a policy record (and no consequence class) the plan runs as it always did, and nothing more is read:
        // no approval can exist for it. A record saved concurrently with such a plan applies from the next plan on, but for a
        // command of the class manual-journal (below).
        var record = Policies.Record(context.Company);
        var policy = rulesApply ? state.Load(record) : StreamSnapshot.Empty;
        if (policy.Version == 0 && marked.Count == 0)
        {
            return outcome;
        }

        var reads = new List<RecordedRead>();
        if (policy.Version > 0)
        {
            reads.Add(new VersionRead(record, policy.Version));
        }
        else if (raisedBy.ContainsValue(RaisedBy.ManualJournal))
        {
            // That there is no record is what lets the person the agent acts for approve (spec agent-journals decision 3), and it
            // is stored with the request: a first policy saved before the commit decides the plan again. Other plans' reads stay
            // as they are.
            reads.Add(new VersionRead(record, 0));
        }

        var rules = (policy.State as PolicyState)?.Rules ?? [];

        // Decision 10: a retry of a plan that waits returns the same decision; one that was rejected is refused; the
        // plan id with other commands or by another actor is a reused id.
        var approvalId = Approvals.Id(context.Tenant, context.Company, plan.PlanId);
        var approvalStream = Approvals.Stream(context.Company, approvalId);
        var existing = state.Load(approvalStream);
        if (existing.State is ApprovalState approval)
        {
            return Retried(catalog, context, plan, approval, new VersionRead(approvalStream, existing.Version), outcome);
        }

        if (policy.Version == 0 && !markedJudged.Any(j => !j.Entry.FollowUp))
        {
            // Only a follow-up's consequence class yields a level (spec reactor-follow-up-policy decision 4): the checks of
            // decision 10 run on the state the plan was decided on, and their reads are the plan's, so a retry of a plan
            // that already waits decides again and finds its approval (FP36b).
            reads.Add(new VersionRead(approvalStream, existing.Version));
        }

        // Decision 10: a command id waits in one pending approval at most. Only submitted commands are indexed (spec
        // reactor-follow-up-policy decision 5).
        foreach (var command in plan.Commands)
        {
            var row = PolicyIndexes.PendingCommand(context.Company, command.CommandId);
            var stored = state.Load(row);
            reads.Add(new VersionRead(row, stored.Version));
            if (stored.State is not PendingCommand pending || pending.ApprovalId == approvalId)
            {
                continue;
            }

            var other = Approvals.Stream(context.Company, pending.ApprovalId);
            var held = state.Load(other);
            reads.Add(new VersionRead(other, held.Version));
            if (held.State is ApprovalState { Status: ApprovalStatus.Pending })
            {
                return Refusal(command, reads, new TypedError(
                    ApprovalErrorCodes.CommandAlreadyPending,
                    $"Command {command.CommandId} already waits for approval {pending.ApprovalId}; wait for it, or give the action a new id.",
                    "commandId",
                    "one-pending-approval-per-command",
                    args: ErrorArgs.Of(("approvalId", pending.ApprovalId.ToString("D")))));
            }
        }

        // Each judged command's level, in final-plan order. A condition that cannot be evaluated denies: the first such
        // command refuses the plan before any level is compared (spec reactor-follow-up-policy decision 4), and nothing runs.
        var levels = new List<CommandLevel>();
        var ruleHolds = false;
        foreach (var j in judged)
        {
            var command = j.Entry.Command;
            var (match, failed) = StricterMatchOf(catalog, context.Tenant, rules, context.Actor, command, j.Entry.Facts, sources, claimedSources);
            if (failed is { } failure)
            {
                return Refusal(command, reads, OfFollowUp(failure, catalog, outcome, j));
            }

            ruleHolds |= match is { Level: AutonomyLevel.ApprovalRequired };

            // A consequence class names the decision whenever it applies and no rule is stricter: a rule that only requires
            // approval as well (e.g. a module prefix a stricter rule's unmet condition fell back to) does not hide it (PV90).
            // The class manual-journal gives way to such a rule, which says that another person is needed (spec agent-journals
            // decision 3).
            var level = match?.Level ?? AutonomyLevel.AutoRunSilent;
            var raised = raisedBy[j.Step] switch
            {
                RaisedBy.Nothing => false,
                RaisedBy.ManualJournal => level > AutonomyLevel.ApprovalRequired,
                _ => level >= AutonomyLevel.ApprovalRequired,
            };
            if (match is null && !raised)
            {
                continue;
            }

            levels.Add(raised
                ? new CommandLevel(j, AutonomyLevel.ApprovalRequired, Policies.ConsequenceClassRule, Raised: true)
                : new CommandLevel(j, match!.Level, match.Rule, Raised: false));
        }

        if (levels.Count == 0)
        {
            return WithReads(outcome, reads);
        }

        // Decision 5: the plan's level is the most restrictive of its commands'. On a tie a submitted command names it before
        // any follow-up, in plan order, then the follow-ups in step order (spec reactor-follow-up-policy decision 6).
        var setter = levels.OrderBy(l => l.Level).ThenBy(l => l.Judged.Entry.FollowUp).ThenBy(l => l.Judged.Step).First();
        var followUp = setter.Judged.Entry.FollowUp
            ? new PolicyFollowUp(NameOf(catalog, setter.Command), setter.Command.CommandId, RootName(catalog, outcome, setter.Judged))
            : null;
        var decision = new PolicyDecision(setter.Level, setter.Rule, policy.Version > 0 ? policy.Version : null, setter.Raised, null, null) { FollowUp = followUp };
        switch (setter.Level)
        {
            case AutonomyLevel.SuggestOnly:
                var name = NameOf(catalog, setter.Command);
                var refusal = followUp is null
                    ? new TypedError(
                        PolicyErrorCodes.SuggestOnly,
                        $"For this actor, {name} is a suggestion only (rule {setter.Rule}); a person has to run it.",
                        rule: setter.Rule,
                        args: ErrorArgs.Of(("command", name)))
                    : new TypedError(
                        PolicyErrorCodes.SuggestOnly,
                        $"For this actor, {name} is a suggestion only (rule {setter.Rule}). {followUp.FollowUpOf} adds it, so "
                        + $"{followUp.FollowUpOf} cannot run either. Someone whom the rules allow has to run these commands, or an admin changes the rule.",
                        rule: setter.Rule,
                        args: ErrorArgs.Of(("command", name), ("followUpOf", followUp.FollowUpOf)));
                return Refusal(setter.Command, reads, refusal) with { Policy = decision with { Proposal = outcome.Steps } };

            // Spec agent-journals decision 5: approving one's own agent's request counts only when it runs at once, so a plan
            // that would wait with it is refused now; nobody could approve it as that person later.
            case AutonomyLevel.ApprovalRequired when outcome.Succeeded && OwnApproval(context, plan, state, reads) is { } own:
                return Refusal(own.Approve, reads, own.Error) with { Policy = decision };

            case AutonomyLevel.ApprovalRequired when outcome.Succeeded && outcome.Steps.Count + 1 > maxSteps:
                // Running the approval adds its approve step: a proposal that could not run then is not stored (spec
                // reactor-follow-up-policy decision 7).
                return Refusal(plan.Commands[0], reads, new TypedError(
                    KernelErrorCodes.InvalidPlan,
                    string.Create(
                        System.Globalization.CultureInfo.InvariantCulture,
                        $"This plan needs approval, and approving it would run {outcome.Steps.Count + 1} steps, more than the {maxSteps} a plan may take; split it into smaller plans."))) with
                {
                    Policy = decision,
                };

            case AutonomyLevel.ApprovalRequired when outcome.Succeeded:
                var ownPersonMayApprove = !ruleHolds && OwnPersonMayApprove(catalog, context, plan, outcome, judged, rules, sources, claimedSources);
                return Requested(catalog, context, plan, outcome, decision with { ApprovalId = approvalId }, ownPersonMayApprove, approvalStream, state, reads, now);

            case AutonomyLevel.AutoRunWithNotice when outcome.Succeeded:
                var noticeId = Notices.Id(context.Tenant, context.Company, plan.PlanId);
                return Allowed(WithNotice(catalog, context, plan, WithReads(outcome, reads), decision with { NoticeId = noticeId }, setter.Rule!, state, now), levels) with
                {
                    Policy = decision with { NoticeId = noticeId },
                };

            case AutonomyLevel.AutoRunSilent:
                return Allowed(WithReads(outcome, reads), levels) with { Policy = decision };

            default:
                // The proposal itself is refused by its own rules: that refusal, and nothing is stored (PE29).
                return WithReads(outcome, reads) with { Policy = decision };
        }
    }

    /// <summary>
    /// Whether the person the asking agent acts for may approve the request (spec docs/specs/agent-journals.md decision 3), when
    /// no rule for the agent holds any of its commands (the caller's to check): the asker is an agent acting for a person,
    /// every submitted command carries only the class manual-journal, no follow-up was added, and the company's rules would
    /// let that person run each command alone. A condition that cannot be evaluated means no. The rules are those the plan's
    /// decision read; their read is recorded with it, also when the company has no policy record.
    /// </summary>
    private static bool OwnPersonMayApprove(
        ModuleCatalog catalog, CommandContext context, CommandPlan plan, PlanOutcome outcome, IReadOnlyList<Judged> judged, IReadOnlyList<PolicyRule> rules, IReadOnlyList<string> sources, IReadOnlyList<string> claimedSources)
    {
        if (context.Actor.Kind != ActorKind.Agent
            || context.OnBehalfOf is not { Kind: ActorKind.Person } person
            || outcome.Lineage.Any(l => l.FollowUp)
            || !plan.Commands.All(c => ConsequenceClasses.Of(c.GetType()) is [ConsequenceClass.ManualJournal]))
        {
            return false;
        }

        return judged.All(j => RunsAlone(j.Entry));

        bool RunsAlone(StepLineage entry)
        {
            // The facts of a command are derived for the rules of the asking agent. A rule of the person that reads facts nobody
            // derived cannot be evaluated here.
            var name = catalog.CommandNameOf(entry.Command) ?? "";
            if (entry.Facts is null && rules.Any(r => IsFor(r, person) && Weight(r, name) is not null && r.Condition is { } condition && PolicyConditions.NamesDerived(condition)))
            {
                return false;
            }

            var (match, failure) = StricterMatchOf(catalog, context.Tenant, rules, person, entry.Command, entry.Facts, sources, claimedSources);
            return failure is null && (match is null || match.Level > AutonomyLevel.ApprovalRequired);
        }
    }

    /// <summary>
    /// The first approval among the plan's commands that only a plan which runs at once may give (<see cref="PolicyHandlers.SelfApproval"/>),
    /// with its refusal; null when there is none. While the company needs no second person there is none (spec
    /// second-person-setting decision 6). What the answer rests on joins <paramref name="reads"/>, also when it is null: the
    /// request is stored on it.
    /// </summary>
    private static (Command Approve, TypedError Error)? OwnApproval(CommandContext context, CommandPlan plan, IStateView state, List<RecordedRead> reads)
    {
        bool SecondPersonRequired()
        {
            var record = SecondPerson.Record(context.Company);
            var setting = state.Load(record);
            if (!reads.Any(r => r.Stream == record))
            {
                reads.Add(new VersionRead(record, setting.Version));
            }

            return SecondPerson.IsRequired(setting.State as SecondPersonState);
        }

        var signedIn = RequiresSignedInPersonAttribute.IsSignedInPerson(context);
        foreach (var approve in plan.Commands.OfType<ApproveApproval>())
        {
            var stream = Approvals.Stream(context.Company, approve.ApprovalId);
            var stored = state.Load(stream);
            if (stored.State is ApprovalState approval && PolicyHandlers.SelfApproval(approval, context.Actor, signedIn, atOnce: false, SecondPersonRequired) is { } error)
            {
                reads.Add(new VersionRead(stream, stored.Version));
                return (approve, error);
            }
        }

        return null;
    }

    /// <summary>
    /// The wanted commands (spec policy-order-totals <i>Terms</i>): the contract names that a facts rule (a condition that
    /// reads <c>derived</c>) names exactly, for the actor's kind and, when the rule names one, its id. Empty for the system
    /// and without a policy record.
    /// </summary>
    private static IReadOnlySet<string> WantedCommands(CommandContext context, IStateView state)
    {
        if (context.Actor.Kind == ActorKind.System || state.Load(Policies.Record(context.Company)).State is not PolicyState { Rules.Count: > 0 } policy)
        {
            return NoneWanted;
        }

        var wanted = policy.Rules
            .Where(r => r.Condition is not null
                && IsFor(r, context.Actor)
                && PolicyConditions.NamesDerived(r.Condition))
            .Select(r => r.Command)
            .ToHashSet(StringComparer.Ordinal);
        return wanted.Count == 0 ? NoneWanted : wanted;
    }

    private static readonly IReadOnlySet<string> NoneWanted = new HashSet<string>(StringComparer.Ordinal);

    /// <summary>
    /// The contract name of a governance command (policy-engine decision 6 and the kernel's <c>approval.request</c>): no
    /// policy judges one, and none runs as a sync reactor's follow-up (spec reactor-follow-up-policy decision 2). Null for
    /// any other command.
    /// </summary>
    /// <param name="catalog">The catalog.</param>
    /// <param name="command">The command.</param>
    internal static string? GovernanceName(ModuleCatalog catalog, Command command)
    {
        var name = catalog.CommandNameOf(command) ?? ContractNameAttribute.Of(command.GetType());
        return command is RequestApproval || (name is not null && Policies.ExemptCommands.Contains(name, StringComparer.Ordinal)) ? name : null;
    }

    private static string NameOf(ModuleCatalog catalog, Command command) => catalog.CommandNameOf(command) ?? command.GetType().Name;

    /// <summary>The contract name of a judged command's root, the submitted command whose chain of reactions added it.</summary>
    private static string RootName(ModuleCatalog catalog, PlanOutcome outcome, Judged judged) =>
        NameOf(catalog, outcome.Lineage[judged.Entry.Root].Command);

    /// <summary>A policy refusal about a follow-up, with argument <c>followUpOf</c> naming its root (decision 9).</summary>
    private static TypedError OfFollowUp(TypedError error, ModuleCatalog catalog, PlanOutcome outcome, Judged judged)
    {
        if (!judged.Entry.FollowUp)
        {
            return error;
        }

        var args = new Dictionary<string, string>(error.Args ?? new Dictionary<string, string>(), StringComparer.Ordinal)
        {
            ["followUpOf"] = RootName(catalog, outcome, judged),
        };
        return new TypedError(error.Code, error.Message, error.Field, error.Rule, error.Suggestion, args);
    }

    /// <summary>
    /// What raises a command to approval required (decision 7): for an agent or a plugin, bank account data unless a vouched
    /// provenance names no document (a), any other class of data only with a document source (b); for the system only with a
    /// document source; never for a person. The class manual-journal raises an agent's command whatever its sources, and
    /// nobody else's (spec agent-journals decision 1).
    /// </summary>
    private static RaisedBy Raised(ActorKind kind, Provenance? provenance, bool namesDocument, Command command)
    {
        var classes = ConsequenceClasses.Of(command.GetType());
        if (classes.Any(c => c != ConsequenceClass.ManualJournal) && DataRaised(classes, kind, provenance, namesDocument, command))
        {
            return RaisedBy.Data;
        }

        return kind == ActorKind.Agent && classes.Contains(ConsequenceClass.ManualJournal) ? RaisedBy.ManualJournal : RaisedBy.Nothing;
    }

    private static bool DataRaised(IReadOnlyList<ConsequenceClass> classes, ActorKind kind, Provenance? provenance, bool namesDocument, Command command) =>
        kind switch
        {
            // Only a provenance the server vouches for lowers it; a caller never vouches (PE35).
            ActorKind.Agent or ActorKind.Plugin when classes.Contains(ConsequenceClass.BankAccount) && CarriesBankAccounts(command) =>
                !(provenance is { Vouched: true } && !namesDocument),
            ActorKind.Agent or ActorKind.Plugin or ActorKind.System => namesDocument,
            _ => false,
        };

    /// <summary>The consequence class that raises a command, by how it behaves beside a rule.</summary>
    private enum RaisedBy
    {
        /// <summary>None applies.</summary>
        Nothing,

        /// <summary>The class manual-journal: a rule at approval required names the decision.</summary>
        ManualJournal,

        /// <summary>A class of data (bank account, terms, VAT number, price, address): it names the decision itself.</summary>
        Data,
    }

    /// <summary>Decision 7 a: a command marked bank account carries bank account data unless its top-level <c>bankAccounts</c> member is empty.</summary>
    private static bool CarriesBankAccounts(Command command)
    {
        var json = JsonSerializer.SerializeToElement(command, command.GetType(), KernelJson.Options);
        var member = KernelJson.Options.GetTypeInfo(command.GetType()).Properties
            .FirstOrDefault(p => string.Equals(p.Name, "bankAccounts", StringComparison.Ordinal));
        if (member is null)
        {
            return true;
        }

        return json.TryGetProperty(member.Name, out var value) && value.ValueKind switch
        {
            JsonValueKind.Array => value.GetArrayLength() > 0,
            JsonValueKind.Null or JsonValueKind.Undefined => false,
            _ => true,
        };
    }

    /// <summary>
    /// The rule that applies to one command of <paramref name="actor"/>. Claims may only tighten (review of #368): with
    /// claimed sources it is decided once without them too, and the stricter decision holds, whatever the conditions say
    /// (a negation, a fallback to a less specific rule).
    /// </summary>
    private static (Match? Match, TypedError? Failure) StricterMatchOf(
        ModuleCatalog catalog,
        TenantId tenant,
        IReadOnlyList<PolicyRule> rules,
        Actor actor,
        Command command,
        IReadOnlyList<PolicyFactsEntry>? facts,
        IReadOnlyList<string> sources,
        IReadOnlyList<string> claimedSources)
    {
        if (rules.Count == 0)
        {
            return (null, null);
        }

        var claimed = MatchOf(catalog, tenant, rules, actor, command, facts, sources, claimedSources);
        if (claimed.Failure is not null || claimedSources.Count == 0)
        {
            return claimed;
        }

        var unclaimed = MatchOf(catalog, tenant, rules, actor, command, facts, sources, []);
        return unclaimed.Failure is not null ? unclaimed : (Stricter(claimed.Match, unclaimed.Match), null);
    }

    /// <summary>
    /// The rule that applies to one command (decision 4): of the rules for the actor's kind (and its id, when a rule names
    /// one) whose pattern matches and whose condition holds, the most specific (exact command, then module prefix, then
    /// <c>*</c>; at the same command specificity a rule naming the actor), and of those the most restrictive. Null when
    /// none applies; the failure when a condition cannot be evaluated. A facts rule is not a candidate for a step whose
    /// command declares facts but has none, refused or not reached (spec policy-order-totals decision 3, POTE10).
    /// </summary>
    private static (Match? Match, TypedError? Failure) MatchOf(
        ModuleCatalog catalog,
        TenantId tenant,
        IReadOnlyList<PolicyRule> rules,
        Actor actor,
        Command command,
        IReadOnlyList<PolicyFactsEntry>? facts,
        IReadOnlyList<string> sources,
        IReadOnlyList<string> claimedSources)
    {
        var name = catalog.CommandNameOf(command) ?? "";
        var candidates = new List<(PolicyRule Rule, int Weight)>();
        IReadOnlyList<Type>? factsTypes = null;
        Dictionary<string, JsonElement>? derived = null;
        foreach (var rule in rules)
        {
            if (!IsFor(rule, actor) || Weight(rule, name) is not { } weight)
            {
                continue;
            }

            if (rule.Condition is not null)
            {
                factsTypes ??= [.. catalog.PolicyFacts(command.GetType()).Select(f => f.FactsType)];
                if (facts is null && factsTypes.Count > 0 && PolicyConditions.NamesDerived(rule.Condition))
                {
                    // A step of a command that declares facts but has none (refused or not reached) is not a candidate;
                    // without a declaration the condition is evaluated and fails closed (POTE10).
                    continue;
                }

                derived ??= Derived(facts);
                var (holds, failure) = PolicyConditions.Evaluate(tenant, command, factsTypes, derived, rule.Condition, actor, sources, claimedSources);
                if (failure is not null)
                {
                    return (null, new TypedError(
                        PolicyErrorCodes.ConditionFailed,
                        $"The condition of rule {rule.Code} could not be checked for {name}: {failure}",
                        rule: rule.Code));
                }

                if (!holds)
                {
                    continue;
                }
            }

            candidates.Add((rule, weight));
        }

        if (candidates.Count == 0)
        {
            return (null, null);
        }

        var best = candidates.Max(c => c.Weight);
        var winner = candidates.Where(c => c.Weight == best).OrderBy(c => c.Rule.Level).First().Rule;
        return (new Match(winner.Level, winner.Code), null);
    }

    /// <summary>Whether a rule is for the actor: of its kind and, when the rule names one, its id (decision 4).</summary>
    private static bool IsFor(PolicyRule rule, Actor actor) =>
        rule.ActorKind == actor.Kind && (rule.ActorId is null || string.Equals(rule.ActorId, actor.Id, StringComparison.Ordinal));

    /// <summary>The derived facts of a command by member name, across its facts records; null when none were derived.</summary>
    private static Dictionary<string, JsonElement>? Derived(IReadOnlyList<PolicyFactsEntry>? facts)
    {
        if (facts is null)
        {
            return null;
        }

        var derived = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var property in facts.SelectMany(f => f.Values.EnumerateObject()))
        {
            derived[property.Name] = property.Value;
        }

        return derived;
    }

    /// <summary>
    /// How specific a rule is for a command (decision 4): first its command pattern, then whether it names the actor. Null when
    /// the pattern does not match the command.
    /// </summary>
    internal static int? Weight(PolicyRule rule, string command) =>
        CommandSpecificity(rule.Command, command) is { } specificity ? (specificity * 2) + (rule.ActorId is null ? 0 : 1) : null;

    /// <summary>2 for the exact command, 1 for a matching <c>&lt;prefix&gt;.*</c>, 0 for <c>*</c>; null when the pattern does not match.</summary>
    private static int? CommandSpecificity(string pattern, string name) => pattern switch
    {
        "*" => 0,
        _ when string.Equals(pattern, name, StringComparison.Ordinal) => 2,
        _ when pattern.Length > 2 && pattern.EndsWith(".*", StringComparison.Ordinal) && name.StartsWith(pattern[..^1], StringComparison.Ordinal) => 1,
        _ => null,
    };

    /// <summary>
    /// A retry of a plan that has an approval (decision 10): the same plan by the same actor waits or is refused as
    /// rejected; the plan id with other commands or by another actor is a reused id.
    /// </summary>
    private static PlanOutcome Retried(ModuleCatalog catalog, CommandContext context, CommandPlan plan, ApprovalState approval, VersionRead read, PlanOutcome proposal)
    {
        if (!SamePlan(catalog, context, plan, approval) || approval.Status == ApprovalStatus.Approved)
        {
            // Approved with the same commands: they committed, so their retry returns them before the policy runs.
            return Refusal(plan.Commands[0], [read], new TypedError(
                KernelErrorCodes.CommandIdReused,
                $"Plan id {plan.PlanId} already names another plan waiting for or decided by a person; generate a new id for a new intent.",
                "commandId",
                "idempotency-key-unique"));
        }

        if (approval.Status == ApprovalStatus.Pending)
        {
            // The same decision and approval id, the proposal decided again for display; nothing is stored.
            return new PlanOutcome([], [], new Dictionary<string, NumberSeriesAdvance>())
            {
                Waiting = true,
                ResultSteps = WithReads(proposal, [read]).Steps,
                Policy = approval.Decision,
            };
        }

        var reason = KernelJson.Serialize(approval.Reason).Trim('"');
        return Refusal(plan.Commands[0], [read], new TypedError(
            ApprovalErrorCodes.Rejected,
            $"This plan was rejected ({reason}); make a new plan with a new id.",
            rule: "rejected-plans-do-not-run",
            args: ErrorArgs.Of(("reason", reason)))) with
        {
            Policy = approval.Decision,
        };
    }

    /// <summary>True when the plan is the stored one: the same actor and the same commands (compared canonically).</summary>
    private static bool SamePlan(ModuleCatalog catalog, CommandContext context, CommandPlan plan, ApprovalState approval)
    {
        if (approval.RequestedBy.Kind != context.Actor.Kind
            || !string.Equals(approval.RequestedBy.Id, context.Actor.Id, StringComparison.Ordinal)
            || approval.Steps.Count != plan.Commands.Count)
        {
            return false;
        }

        for (var i = 0; i < plan.Commands.Count; i++)
        {
            var command = plan.Commands[i];
            var stored = approval.Steps[i];
            if (!string.Equals(catalog.CommandNameOf(command), stored.Command, StringComparison.Ordinal))
            {
                return false;
            }

            try
            {
                if (KernelJson.Canonical(stored.Input.Deserialize(command.GetType(), KernelJson.Options)) != KernelJson.Canonical(command))
                {
                    return false;
                }
            }
            catch (Exception e) when (e is JsonException or NotSupportedException or InvalidOperationException or ArgumentException or FormatException)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// The contract name a step of an approval is stored under. Its input is sealed, read, erased and exported as the type
    /// the process-wide registry resolves that name to (<see cref="PersonalDataInventory"/>, spec personal-data decision
    /// 12 (v)); when the registry does not resolve it to exactly the step's own type (two catalogs built in this process
    /// register the name for different types), the input would be stored unwalked, in plaintext, or read as the wrong
    /// type. Fails loudly instead, in simulate and execute alike, before anything of the approval is stored (decision
    /// 12 (z), PD80).
    /// </summary>
    /// <exception cref="InvalidOperationException">The name does not resolve to exactly the command's type.</exception>
    private static string StoredCommandName(ModuleCatalog catalog, Command command)
    {
        if (command is PartnerCommand pc)
        {
            return catalog.CommandNameOf(pc)
                ?? throw new InvalidOperationException($"Cannot store partner command '{pc.ContractName}' for approval: it is not registered.");
        }

        var type = command.GetType();
        var name = catalog.CommandName(type)!;
        if (PersonalDataInventory.CommandType(name) != type)
        {
            throw new InvalidOperationException(
                $"Cannot store {type.FullName} for approval: its contract name '{name}' is registered in this process for "
                + "another type as well, so its stored input could not be sealed and read as its own type (spec personal-data "
                + "decision 12 (z)). Contract names must be unique per installation; nothing of the approval was stored.");
        }

        return name;
    }

    /// <summary>
    /// The plan stored for approval (decision 5): the kernel's <c>approval.request</c> by the requesting actor, deciding on
    /// everything the proposal read, commits <see cref="ApprovalRequested"/> (with the requester's scopes, decision 8);
    /// the result shows the proposal.
    /// </summary>
    private static PlanOutcome Requested(
        ModuleCatalog catalog, CommandContext context, CommandPlan plan, PlanOutcome proposal, PolicyDecision decision, bool ownPersonMayApprove, StreamId stream, IStateView state, IReadOnlyList<RecordedRead> policyReads, DateTimeOffset now)
    {
        IReadOnlyList<ProposedStep> steps =
        [
            .. plan.Commands.Select(c => new ProposedStep(
                StoredCommandName(catalog, c),
                JsonSerializer.SerializeToElement(c, c.GetType(), KernelJson.Options))),
        ];

        // The follow-ups as decided, what the result shows the approver and what approving runs (spec
        // reactor-follow-up-policy decision 7); [] when there are none. Those of an approval this plan itself runs are that
        // approval's, compared with what it stores.
        IReadOnlyList<ProposedStep> followUps =
        [
            .. proposal.Lineage
                .Select((entry, i) => (Entry: entry, Step: proposal.Steps[i]))
                .Where(x => x.Entry.FollowUp && x.Entry.ApprovalId is null)
                .Select(x => new ProposedStep(
                    StoredCommandName(catalog, x.Step.Command),
                    JsonSerializer.SerializeToElement(x.Step.Command, x.Step.Command.GetType(), KernelJson.Options))),
        ];
        IReadOnlyList<string>? scopes = context.Scopes is null ? null : [.. context.Scopes.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];

        // The derived facts of the judged commands, in step order: what the approver sees and approves (spec
        // policy-order-totals decision 8); [] when none were derived.
        IReadOnlyList<PolicyFactsEntry> facts = [.. proposal.Lineage.Where(l => l.ApprovalId is null && l.Facts is not null).SelectMany(l => l.Facts!)];

        // The reason and labels may name a person: the request, its event and the approval's state seal them for the
        // subjects the proposal names, with the key kind of the data it seals for them (review M2 of #368, PV93). A text
        // that already has a sealed form is stored as [erased] (spec provenance-shared-key decision 3).
        var stored = context.Provenance is { } given ? ProvenanceSealing.WithoutSealedForms(given) : null;
        IReadOnlyList<ProvenanceSeal> sealedFor = stored is null ? [] : ProvenanceSealing.SealsOf(proposal.Steps);
        var request = new RequestApproval(
            Approvals.RequestId(context.Tenant, context.Company, plan.PlanId),
            decision.ApprovalId!.Value,
            plan.PlanId,
            steps,
            context.Actor,
            context.OnBehalfOf,
            context.CorrelationId,
            stored,
            decision,
            scopes,
            sealedFor,
            followUps,
            facts);
        // Whether a person signed in asked (#813): only then may approving it run a command only such a person may run. And
        // whether the person the agent acts for may approve it, judged now and not again (spec agent-journals decision 3).
        var requested = new ApprovalRequested(
            request.ApprovalId, plan.PlanId, steps, context.Actor, context.OnBehalfOf, context.CorrelationId, stored, decision, scopes, sealedFor, followUps, facts,
            RequiresSignedInPersonAttribute.IsSignedInPerson(context),
            ownPersonMayApprove);

        // Through an overlay, so the queue and stored command rows the events change are locked and written with them. The
        // queue entry is the kernel's bookkeeping: committed, not shown as an event of the step.
        var overlay = new OverlayStateView(state, catalog);
        var version = state.Load(stream).Version;
        overlay.Append(stream, requested, request.CommandId, 0);
        overlay.Append(stream, new QueueItemOpened(request.ApprovalId, QueueItemState.Waiting, [.. steps.Select(s => s.Command)], context.Actor, now, decision), request.CommandId, 0);
        IReadOnlyList<RecordedRead> reads =
        [
            .. policyReads,
            .. proposal.Steps.SelectMany(s => s.Reads),
            new VersionRead(stream, version),
        ];

        // The request is made despite the proposal's warnings: its audit record keeps them, every proposed step's in step
        // order (spec command-warnings decision 15); the commands an approval runs are decided again and store their own.
        var step = new StepResult(request, [new EmittedEvent(stream, requested)], [], [], [], reads)
        {
            Warnings = [.. proposal.Steps.SelectMany(s => s.Warnings)],
        };
        return new PlanOutcome([step], overlay.Pending, new Dictionary<string, NumberSeriesAdvance>())
        {
            Projections = overlay.Projected,
            Policy = decision,
            ResultSteps = WithReads(proposal, [.. policyReads]).Steps,
            CommitsAs = CommandPlan.Of(request),
        };
    }

    /// <summary>The plan with its notice (decision 5): <see cref="NoticeRaised"/> in the notice's stream, an event of the plan's last step.</summary>
    private static PlanOutcome WithNotice(ModuleCatalog catalog, CommandContext context, CommandPlan plan, PlanOutcome outcome, PolicyDecision decision, string rule, IStateView state, DateTimeOffset now)
    {
        var noticeId = decision.NoticeId!.Value;
        var stream = Notices.Stream(context.Company, noticeId);
        var version = state.Load(stream).Version;
        var raised = new NoticeRaised(
            noticeId, plan.PlanId, [.. plan.Commands.Select(c => catalog.CommandNameOf(c)!)], context.Actor, context.OnBehalfOf, rule);
        var last = outcome.Steps[^1];

        // Through an overlay on the plan's own projected rows, so the queue row the notice changes is locked and written.
        var overlay = new OverlayStateView(new Projected(state, outcome.Projections), catalog);
        overlay.Append(stream, raised, last.Command.CommandId, outcome.Steps.Count - 1);
        overlay.Append(stream, new QueueItemOpened(noticeId, QueueItemState.Notice, raised.Commands, context.Actor, now, decision), last.Command.CommandId, outcome.Steps.Count - 1);
        var changed = overlay.Projected.Select(p => p.Row).ToHashSet();
        var steps = outcome.Steps.ToArray();
        steps[^1] = last with
        {
            Events = [.. last.Events, new EmittedEvent(stream, raised)],
            Reads = [.. last.Reads, new VersionRead(stream, version)],
        };
        return outcome with
        {
            Steps = steps,
            Events = [.. outcome.Events, .. overlay.Pending],
            Projections = [.. outcome.Projections.Where(p => !changed.Contains(p.Row)), .. overlay.Projected],
        };
    }

    /// <summary>The outcome with each command a rule let run carrying its decision (<c>Allow</c>) for the audit record.</summary>
    private static PlanOutcome Allowed(PlanOutcome outcome, IReadOnlyList<CommandLevel> levels)
    {
        var origins = new Dictionary<Guid, StepOrigin>(outcome.Origins);
        foreach (var level in levels.Where(l => !l.Raised))
        {
            // A step's own context (a follow-up audited with its command's reason) stays; the rule's decision is added.
            origins[level.Command.CommandId] = new StepOrigin(origins.GetValueOrDefault(level.Command.CommandId)?.Context, [new PolicyDecisionRecord(level.Rule!, PolicyOutcome.Allow)]);
        }

        return outcome with { Origins = origins };
    }

    /// <summary>
    /// The outcome with the policy's reads (the policy record and the stored command rows, so a change before the commit
    /// decides again) on its first step. A refused outcome commits nothing, so it keeps only what its own steps read: a
    /// step the kernel refused before any hook (e.g. numbering-rules decision 26's person rule) shows no reads.
    /// </summary>
    private static PlanOutcome WithReads(PlanOutcome outcome, List<RecordedRead> reads)
    {
        if (reads.Count == 0 || outcome.Steps.Count == 0 || !outcome.Succeeded)
        {
            return outcome;
        }

        var steps = outcome.Steps.ToArray();
        steps[0] = steps[0] with { Reads = [.. reads, .. steps[0].Reads] };
        return outcome with { Steps = steps };
    }

    /// <summary>A refusal of the plan on one command, with what it read.</summary>
    private static PlanOutcome Refusal(Command command, IReadOnlyList<RecordedRead> reads, TypedError error) =>
        new([new StepResult(command, [], [], [], [error], [.. reads])], [], new Dictionary<string, NumberSeriesAdvance>());

    private sealed record Match(AutonomyLevel Level, string Rule);

    /// <summary>The stricter of two matches (a lower ladder level); a rule that matches is stricter than none; the first on a tie.</summary>
    private static Match? Stricter(Match? first, Match? second) =>
        first is null ? second
        : second is null ? first
        : second.Level < first.Level ? second : first;

    private sealed record CommandLevel(Judged Judged, AutonomyLevel Level, string? Rule, bool Raised)
    {
        public Command Command => Judged.Entry.Command;
    }

    /// <summary>A step the policy judges: its index and where it comes from.</summary>
    private sealed record Judged(int Step, StepLineage Entry);

    /// <summary>A state view with a plan's projected rows over committed state.</summary>
    private sealed class Projected(IStateView inner, IReadOnlyList<ProjectedRow> rows) : IStateView
    {
        public StreamSnapshot Load(StreamId stream) =>
            rows.FirstOrDefault(r => r.Row == stream) is { } row ? new StreamSnapshot(row.State, row.Version) : inner.Load(stream);

        public StreamSnapshot LoadVersion(StreamId record, long version) => inner.LoadVersion(record, version);
    }
}
