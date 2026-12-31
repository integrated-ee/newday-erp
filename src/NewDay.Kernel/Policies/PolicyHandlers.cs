using System.Globalization;
using System.Text.RegularExpressions;

namespace NewDay.Kernel;

/// <summary>
/// The kernel's handlers of policies, approvals and notices (spec docs/specs/slice-4/policy-engine.md decisions 1, 2,
/// 8, 9 and 11) and the folds of the approval and notice streams. Pure: state in, a decision out.
/// </summary>
internal sealed partial class PolicyHandlers(ModuleCatalog catalog)
{
    private const int MaxCodeLength = 50;

    private const int MaxNoteLength = 500;

    /// <summary>The fold of an approval stream.</summary>
    public static ApprovalState? ApplyApproval(ApprovalState? state, Event e) => e switch
    {
        ApprovalRequested r => new ApprovalState(
            r.ApprovalId, r.PlanId, r.Steps, r.RequestedBy, r.OnBehalfOf, r.CorrelationId, r.Provenance, r.Decision, ApprovalStatus.Pending, null, null, null, r.Scopes, r.ProvenanceSealedFor, r.FollowUps, r.Facts, r.RequestedBySignedInPerson, r.OwnPersonMayApprove),
        ApprovalApproved a when state is not null => state with { Status = ApprovalStatus.Approved, DecidedBy = a.Approver },
        ApprovalRejected r when state is not null => state with { Status = ApprovalStatus.Rejected, DecidedBy = r.RejectedBy, Reason = r.Reason, Note = r.Note },
        _ => state,
    };

    /// <summary>The fold of a notice stream.</summary>
    public static NoticeState? ApplyNotice(NoticeState? state, Event e) => e switch
    {
        NoticeRaised r => new NoticeState(r.NoticeId, r.PlanId, r.Commands, r.Actor, r.OnBehalfOf, r.Rule, Open: true, DismissedBy: null),
        NoticeDismissed d when state is not null => state with { Open = false, DismissedBy = d.DismissedBy },
        _ => state,
    };

    /// <summary>The contract names a rule may name exactly or by prefix: every installed command but the kernel's internal ones.</summary>
    private IEnumerable<string> InstalledCommands =>
        catalog.Commands.Values
            .Concat(catalog.KernelCommands.Values)
            .Concat(catalog.PartnerCommands.Select(c => c.Name))
            .Where(n => n != Name<RequestApproval>());

    /// <summary><c>policy.update</c>: a person replaces the company's rules (decisions 1, 2). The kernel checks the step-up first.</summary>
    public Decision Update(UpdatePolicy c, IReadContext reads)
    {
        if (reads.Context.Actor.Kind != ActorKind.Person)
        {
            return Decision.Refuse(new TypedError(
                PolicyErrorCodes.PersonRequired, "Only a person can change the policy.", rule: "person-required"));
        }

        var rules = c.Rules ?? [];
        var errors = new List<TypedError>();
        var codes = new HashSet<string>(StringComparer.Ordinal);
        var installed = InstalledCommands.ToHashSet(StringComparer.Ordinal);
        for (var i = 0; i < rules.Count; i++)
        {
            var rule = rules[i];
            string Field(string member) => string.Create(CultureInfo.InvariantCulture, $"rules[{i}].{member}");
            if (rule is null)
            {
                errors.Add(new TypedError(PolicyErrorCodes.RuleCodeInvalid, "A rule is missing.", string.Create(CultureInfo.InvariantCulture, $"rules[{i}]"), "rule-code-valid"));
                continue;
            }

            if (rule.Code is null || !CodePattern().IsMatch(rule.Code))
            {
                errors.Add(new TypedError(
                    PolicyErrorCodes.RuleCodeInvalid,
                    $"Rule code '{rule.Code}' must be lowercase letters, digits and hyphens, at most {MaxCodeLength}.",
                    Field("code"),
                    "rule-code-valid"));
            }
            else if (!codes.Add(rule.Code))
            {
                errors.Add(new TypedError(PolicyErrorCodes.RuleDuplicate, $"Two rules have the code '{rule.Code}'.", Field("code"), "rule-code-unique"));
            }

            if (rule.ActorKind is not (ActorKind.Person or ActorKind.Agent or ActorKind.Plugin))
            {
                errors.Add(new TypedError(
                    PolicyErrorCodes.ActorKindInvalid, "A rule applies to people, agents or plugins, never to the system.", Field("actorKind"), "actor-kind-person-agent-or-plugin"));
            }

            var command = rule.Command ?? "";
            var exact = command != "*" && !command.EndsWith(".*", StringComparison.Ordinal);
            if (Policies.ExemptCommands.Contains(command, StringComparer.Ordinal))
            {
                errors.Add(new TypedError(
                    PolicyErrorCodes.CommandExempt,
                    $"Policies do not apply to {command}: it is how a policy is changed or its approvals decided.",
                    Field("command"),
                    "governance-commands-exempt",
                    args: ErrorArgs.Of(("command", command))));
                continue;
            }

            var known = command == "*"
                || (exact ? installed.Contains(command) : command.Length > 2 && installed.Any(n => n.StartsWith(command[..^1], StringComparison.Ordinal)));
            if (!known)
            {
                errors.Add(new TypedError(
                    PolicyErrorCodes.CommandUnknown,
                    $"No installed command matches '{command}'; name a command, a module followed by .*, or *.",
                    Field("command"),
                    "command-installed",
                    args: ErrorArgs.Of(("command", command))));
                continue;
            }

            if (rule.Condition is null)
            {
                continue;
            }

            if (!exact)
            {
                errors.Add(new TypedError(
                    PolicyErrorCodes.ConditionNeedsCommand, "A condition needs a rule that names one command.", Field("condition"), "condition-on-one-command"));
            }
            else if (PolicyConditions.NotAllowed(rule.Condition) is { } notAllowed)
            {
                errors.Add(new TypedError(PolicyErrorCodes.ConditionNotAllowed, notAllowed.Message, Field("condition"), notAllowed.Rule));
            }
            else if (rule.Level is AutonomyLevel.AutoRunSilent or AutonomyLevel.AutoRunWithNotice && PolicyConditions.NamesClaimedSources(rule.Condition))
            {
                // A caller's claims may tighten a decision, never let a command run on its own (review M1 of #368, PV92).
                errors.Add(new TypedError(
                    PolicyErrorCodes.ConditionNotAllowed,
                    "claimedSources are sources no one vouches for (a caller's claims); a rule on them may only make a command wait or stop, so give it the level approval required or suggest only. A claim never makes a command run on its own, whatever the condition says.",
                    Field("condition"),
                    "claimed-sources-tighten-only"));
            }
            else if (catalog.CommandType(command) is { } type
                && PolicyConditions.Check(reads.Context.Tenant, type, [.. catalog.PolicyFacts(type).Select(f => f.FactsType)], rule.Condition) is { } problem)
            {
                errors.Add(new TypedError(
                    PolicyErrorCodes.ConditionInvalid,
                    $"The condition is not valid for {command}: {problem}",
                    Field("condition"),
                    "condition-type-checks"));
            }
        }

        return errors.Count > 0
            ? Decision.Refuse(errors)
            : Decision.Save(Policies.Record(reads.Context.Company), new PolicyState([.. rules]));
    }

    /// <summary>
    /// <c>policy.set-second-person</c> (spec docs/specs/second-person-setting.md decisions 2, 3 and 8). The kernel lets only a person
    /// who signed in recently get here, with a reason, and only with nothing else in the plan. The value the company has saves
    /// nothing.
    /// </summary>
    public static Decision SetSecondPerson(SetSecondPerson c, IReadContext reads)
    {
        var company = reads.Context.Company;
        if (SecondPerson.IsRequired(reads, company) == c.Required)
        {
            return Decision.None;
        }

        var decision = Decision.Save(SecondPerson.Record(company), new SecondPersonState(c.Required));
        return c.Required
            ? decision
            : decision.AndWarn(new TypedError(
                PolicyErrorCodes.SecondPersonOff,
                "One person can now approve their own requests and confirm a vendor's new bank account alone. Keep calling the vendor on the number you have on file."));
    }

    /// <summary><c>approval.request</c> is the kernel's own: a caller who submits it is refused.</summary>
    public static Decision RefuseRequest(RequestApproval c, IReadContext reads) => Decision.Refuse(new TypedError(
        KernelErrorCodes.InvalidPlan,
        "approval.request is issued by the kernel when a policy requires approval; submit the plan itself.",
        rule: "kernel-internal-command"));

    /// <summary><c>approval.approve</c> (decision 8): emits the approval; the kernel then runs the stored commands in the same plan.</summary>
    public static Decision Approve(ApproveApproval c, IReadContext reads)
    {
        var actor = reads.Context.Actor;
        if (actor.Kind != ActorKind.Person)
        {
            return Decision.Refuse(new TypedError(ApprovalErrorCodes.PersonRequired, "Only a person can approve.", rule: "person-required"));
        }

        var (approval, error) = Pending(c.ApprovalId, reads);
        if (error is not null)
        {
            return Decision.Refuse(error);
        }

        var stream = Approvals.Stream(reads.Context.Company, c.ApprovalId);

        // A step of a stored plan runs as whoever asked for that plan, who was signed in when they asked (checked then, and by the
        // kernel from what it stored); whoever approves now is held to it as well (PlanRunner.StoredCommands).
        var stored = reads is RecordingReadContext { FromStoredPlan: true };
        var signedIn = stored || RequiresSignedInPersonAttribute.IsSignedInPerson(reads.Context);
        return SelfApproval(approval!, actor, signedIn, atOnce: !stored, () => SecondPerson.IsRequired(reads, reads.Context.Company), approvesNow: !stored) is { } own
            ? Decision.Refuse(own)
            : Decision.Emit(stream, new ApprovalApproved(c.ApprovalId, actor));
    }

    /// <summary>
    /// Four eyes (decision 8), the only place that decides it: neither the requester nor the person it acted for approves the
    /// request. The refusal, or null. The kernel asks it again for whoever approves now when an approval's plan approves
    /// another approval (decision 16), since that step runs as the person who asked for the plan.
    /// <para>
    /// The one exception (spec agent-journals decisions 3 to 5): the person an agent acts for, when the request says so
    /// (<see cref="Approvals.OwnPersonMayApprove"/>), the approval runs at once and that person is signed in now.
    /// </para>
    /// <para>
    /// And the setting (spec second-person-setting decisions 5 and 6): while the company needs no second person, a person signed
    /// in now approves any request of their own or their agent's, at every level.
    /// </para>
    /// </summary>
    /// <param name="approval">The request.</param>
    /// <param name="approver">Who approves it.</param>
    /// <param name="signedIn">Whether the approver is a person signed in now; for whoever asked for a stored plan, when they asked.</param>
    /// <param name="atOnce">False for a step of a stored plan, for whoever approves such a plan, and for a plan that would itself have to wait.</param>
    /// <param name="secondPersonRequired">
    /// Reads whether the company needs a second person, and records the read. Asked only when the answer depends on it, so nobody
    /// else's approval gains a read.
    /// </param>
    /// <param name="approvesNow">
    /// False when <paramref name="approver"/> only asked for the stored plan that approves the request: whoever approves that plan
    /// now gets the refusal, so it speaks of the asker, and the plan can only be rejected.
    /// </param>
    internal static TypedError? SelfApproval(ApprovalState approval, Actor approver, bool signedIn, bool atOnce, Func<bool> secondPersonRequired, bool approvesNow = true)
    {
        if (!Approvals.IsOwn(approval, approver))
        {
            return null;
        }

        if (!(atOnce && Approvals.OwnPersonMayApprove(approval, approver)) && secondPersonRequired())
        {
            if (!approvesNow)
            {
                return new TypedError(
                    ApprovalErrorCodes.SelfApproval,
                    "This plan approves a request of the person who asked for the plan, or one their agent made for them; another person has to approve that request itself.",
                    "approvalId",
                    "four-eyes",
                    new SuggestedCommand(Name<RejectApproval>(), "Reject this plan; what else it holds can be asked for again without that request."));
            }

            return new TypedError(
                ApprovalErrorCodes.SelfApproval,
                "You cannot approve your own request, nor one your agent made for you; another person has to.",
                "approvalId",
                "four-eyes");
        }

        // Signing in again is what helps, not another person.
        return signedIn
            ? null
            : new RequiresSignedInPersonAttribute().Refusal(Name<ApproveApproval>());
    }

    /// <summary><c>approval.reject</c> (decision 9): nothing of the plan ever runs. The requester may withdraw its own.</summary>
    public static Decision Reject(RejectApproval c, IReadContext reads)
    {
        var actor = reads.Context.Actor;
        if (actor.Kind != ActorKind.Person)
        {
            return Decision.Refuse(new TypedError(ApprovalErrorCodes.PersonRequired, "Only a person can reject.", rule: "person-required"));
        }

        if (Pending(c.ApprovalId, reads) is { Error: { } error })
        {
            return Decision.Refuse(error);
        }

        if (c.Reason == RejectionReason.Other && string.IsNullOrWhiteSpace(c.Note))
        {
            return Decision.Refuse(new TypedError(ApprovalErrorCodes.NoteRequired, "Say in the note why the proposal is rejected.", "note", "note-for-other"));
        }

        if (c.Note is { Length: > MaxNoteLength })
        {
            return Decision.Refuse(new TypedError(
                ApprovalErrorCodes.NoteTooLong,
                string.Create(CultureInfo.InvariantCulture, $"The note may be at most {MaxNoteLength} characters."),
                "note",
                "note-length"));
        }

        return Decision.Emit(
            Approvals.Stream(reads.Context.Company, c.ApprovalId),
            new ApprovalRejected(c.ApprovalId, actor, c.Reason, string.IsNullOrWhiteSpace(c.Note) ? null : c.Note));
    }

    /// <summary><c>notice.dismiss</c> (decision 11).</summary>
    public static Decision Dismiss(DismissNotice c, IReadContext reads)
    {
        var actor = reads.Context.Actor;
        if (actor.Kind != ActorKind.Person)
        {
            return Decision.Refuse(new TypedError(NoticeErrorCodes.PersonRequired, "Only a person can dismiss a notice.", rule: "person-required"));
        }

        var stream = Notices.Stream(reads.Context.Company, c.NoticeId);
        return reads.Get<NoticeState>(stream) switch
        {
            null => Decision.Refuse(new TypedError(NoticeErrorCodes.NotFound, "There is no such notice in this company.", "noticeId", "notice-exists")),
            { Open: false } => Decision.Refuse(new TypedError(NoticeErrorCodes.NotOpen, "This notice is already dismissed.", "noticeId", "notice-open")),
            _ => Decision.Emit(stream, new NoticeDismissed(c.NoticeId, actor)),
        };
    }

    /// <summary>The approval when it exists and is pending, else the refusal.</summary>
    private static (ApprovalState? Approval, TypedError? Error) Pending(Guid approvalId, IReadContext reads)
    {
        var approval = reads.Get<ApprovalState>(Approvals.Stream(reads.Context.Company, approvalId));
        if (approval is null)
        {
            return (null, new TypedError(ApprovalErrorCodes.NotFound, "There is no such approval in this company.", "approvalId", "approval-exists"));
        }

        if (approval.Status != ApprovalStatus.Pending)
        {
            var status = KernelJson.Serialize(approval.Status).Trim('"');
            return (approval, new TypedError(
                ApprovalErrorCodes.NotPending,
                $"This approval is no longer waiting: it was {status}.",
                "approvalId",
                "approval-pending",
                args: ErrorArgs.Of(("status", status))));
        }

        return (approval, null);
    }

    private static string Name<T>() => ContractNameAttribute.Of(typeof(T))!;

    [GeneratedRegex("^[a-z0-9][a-z0-9-]{0,49}$", RegexOptions.CultureInvariant)]
    private static partial Regex CodePattern();
}
