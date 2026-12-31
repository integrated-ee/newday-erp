using System.Collections.Frozen;
using System.Globalization;
using System.Text.Json;

namespace NewDay.Kernel;

/// <summary>
/// The pure decision path every kernel shares: it runs a plan's commands through defaulters,
/// validators, the handler, the number draw and contributors, folds accepted events into an overlay
/// so later steps see them, and runs sync reactors. It does no I/O and commits nothing: the caller
/// (a kernel store) commits a <see cref="PlanOutcome"/> or discards it. Simulate and execute both
/// call <see cref="Run"/>, which is what makes them the same code path (design rule 3).
/// </summary>
public sealed class PlanRunner
{
    private readonly ModuleCatalog _catalog;
    private readonly int _maxSteps;
    private readonly TimeProvider _time;
    private readonly bool _hasErasureLog;
    private readonly int _maxPlanFootprint;

    /// <summary>Creates a runner.</summary>
    /// <param name="catalog">The installed modules.</param>
    /// <param name="maxSteps">Most steps a plan may take including reactor follow-ups; guards against reactor loops.</param>
    /// <param name="time">
    /// The kernel's clock, read once per plan for the step-up check of commands marked
    /// <see cref="RequiresRecentSignInAttribute"/> (handlers never see it); the system clock when null.
    /// </param>
    /// <param name="hasErasureLog">
    /// True when the kernel has an erasure log (spec personal-data decision 7); without one <c>person-data.erase</c> is
    /// refused <see cref="PersonalDataErrorCodes.ErasureLogMissing"/>.
    /// </param>
    /// <param name="maxPlanFootprint">
    /// The most distinct names a plan may touch (docs/specs/slice-4/period-close.md decision 17, #318); a plan over it is
    /// refused <see cref="KernelErrorCodes.PlanTooLarge"/> at the step where it first goes over, in simulate as in execute.
    /// </param>
    public PlanRunner(ModuleCatalog catalog, int maxSteps = CommandPlan.DefaultMaxSteps, TimeProvider? time = null, bool hasErasureLog = false, int maxPlanFootprint = CommandPlan.DefaultMaxPlanFootprint)
    {
        _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        ArgumentOutOfRangeException.ThrowIfLessThan(maxSteps, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxPlanFootprint, 1);
        _maxPlanFootprint = maxPlanFootprint;
        _maxSteps = maxSteps;
        _time = time ?? TimeProvider.System;
        _hasErasureLog = hasErasureLog;
    }

    /// <summary>Decides a plan against <paramref name="state"/>. Stops at the first refused step.</summary>
    /// <param name="context">Tenant, company and actor.</param>
    /// <param name="plan">The plan.</param>
    /// <param name="state">Committed state as of the decision (a snapshot).</param>
    /// <param name="numbers">Number series and their last committed sequences.</param>
    /// <param name="mode">
    /// Simulation or execution. The one difference (spec provenance-and-activity-log decision 1, PV20, PV21, PV43): a
    /// reason that is required and missing refuses an execution before any hook runs, and is a warning of a simulation,
    /// which runs exactly as with a reason.
    /// </param>
    public PlanOutcome Run(CommandContext context, CommandPlan plan, IStateView state, INumberSeriesView numbers, ExecutionMode mode = ExecutionMode.Execute)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(numbers);

        // An agent always says why (spec provenance-and-activity-log section 2): checked on the context alone, before any
        // hook of the plan and before the policy, so a refused plan reads nothing, draws nothing and waits for nobody.
        var agentWithoutReason = plan.Commands.Count > 0 ? ReasonRules.AgentWithoutReason(context, plan.Commands[0]) : null;
        if (agentWithoutReason is not null && mode == ExecutionMode.Execute)
        {
            return new PlanOutcome([Refused(plan.Commands[0], [], agentWithoutReason)], [], new Dictionary<string, NumberSeriesAdvance>());
        }

        // The company's policy decides what becomes of the plan (spec policy-engine decisions 4-7); the plan itself is
        // decided by the same steps whatever the policy says, so simulate and execute stay one path.
        // The queue lists items by when they were raised, by the kernel's clock at PostgreSQL's precision (microseconds).
        var utc = _time.GetUtcNow().ToUniversalTime();
        var now = new DateTimeOffset(utc.Ticks - (utc.Ticks % 10), TimeSpan.Zero);
        // The second-person setting changes alone (spec second-person-setting decision 3): refused before the policy and any hook,
        // so it never waits inside another plan's approval and never lets a later step of its own plan through.
        if (plan.Commands.Count > 1 && plan.Commands.FirstOrDefault(c => c is SetSecondPerson) is { } alone)
        {
            return new PlanOutcome(
                [Refused(alone, [], new TypedError(
                    KernelErrorCodes.InvalidPlan,
                    $"{ContractNameAttribute.Of(typeof(SetSecondPerson))} runs alone; send the other commands in a plan of their own.",
                    rule: "second-person-alone"))],
                [],
                new Dictionary<string, NumberSeriesAdvance>());
        }

        var outcome = PlanPolicy.Apply(_catalog, context, plan, state, now, _maxSteps, wanted => Decide(context, plan, state, numbers, mode, checkMarked: agentWithoutReason is null, wanted));

        // What the policy adds after the steps (its reads, the approval request and notice) counts too (decision 17): a
        // plan the policy takes over the limit is refused the same way, at its last step.
        if (outcome.Succeeded && outcome.Steps.Count > 0 && PlanFootprint.Names(outcome, context.Company).Count > _maxPlanFootprint)
        {
            var last = outcome.Steps[^1];
            outcome = new PlanOutcome([.. outcome.Steps.Take(outcome.Steps.Count - 1), Refused(last.Command, [], PlanTooLarge(last.Command))], [], new Dictionary<string, NumberSeriesAdvance>())
            {
                Origins = outcome.Origins,
                Lineage = outcome.Lineage,
            };
        }

        return agentWithoutReason is null ? outcome : WithFirstStepWarning(outcome, agentWithoutReason);
    }

    /// <summary>
    /// The refusal of a step that takes its plan over the footprint limit (docs/specs/slice-4/period-close.md decision 17):
    /// field null, rule <c>plan-footprint</c>, no suggestion, args <c>command</c> and <c>limit</c>.
    /// </summary>
    private TypedError PlanTooLarge(Command command)
    {
        var name = _catalog.CommandNameOf(command) ?? command.GetType().Name;
        var limit = _maxPlanFootprint.ToString(CultureInfo.InvariantCulture);
        return new TypedError(
            KernelErrorCodes.PlanTooLarge,
            $"{name} needs more than {limit} records at once, the most one plan may touch. Nothing was saved.",
            rule: "plan-footprint",
            args: ErrorArgs.Of(("command", name), ("limit", limit)));
    }

    /// <summary>The outcome with <paramref name="warning"/> added to the first step it shows (and the first step it commits).</summary>
    private static PlanOutcome WithFirstStepWarning(PlanOutcome outcome, TypedError warning)
    {
        static IReadOnlyList<StepResult> Warned(IReadOnlyList<StepResult> steps, TypedError warning) =>
            steps.Count == 0 ? steps : [steps[0] with { Warnings = [warning, .. steps[0].Warnings] }, .. steps.Skip(1)];

        return outcome with
        {
            Steps = Warned(outcome.Steps, warning),
            ResultSteps = outcome.ResultSteps is { } shown ? Warned(shown, warning) : null,
        };
    }

    /// <summary>Decides a plan's commands, without the policy.</summary>
    /// <param name="context">The plan's context.</param>
    /// <param name="plan">The plan.</param>
    /// <param name="state">Committed state.</param>
    /// <param name="numbers">Number series.</param>
    /// <param name="mode">Simulation (a missing reason warns) or execution (it refuses the step).</param>
    /// <param name="checkMarked">False when the agent rule already covers the plan: one missing reason, one message (PV45).</param>
    /// <param name="wanted">The contract names whose policy facts the policy wants (spec policy-order-totals decision 3).</param>
    private PlanOutcome Decide(CommandContext context, CommandPlan plan, IStateView state, INumberSeriesView numbers, ExecutionMode mode, bool checkMarked, IReadOnlySet<string> wanted)
    {
        // The reason rule of marked commands reads the context's reason before it is taken away below.
        var reasonContext = context;

        // Provenance (an agent's reason, labels of emails and files) is evidence for the audit trail,
        // never input to a decision (design rule 7), so handlers and hooks do not see it.
        context = context.Provenance is null ? context : context with { Provenance = null };
        var overlay = new OverlayStateView(state, _catalog);

        // One footprint counter for the whole plan (decision 17), shared by every read context below.
        var footprint = new PlanFootprint(_maxPlanFootprint, context.Company);
        var drawn = new Dictionary<string, long>(StringComparer.Ordinal);
        var queue = new List<Command>(plan.Commands);
        var seenIds = new HashSet<Guid>();
        var steps = new List<StepResult>();
        var now = _time.GetUtcNow();
        var today = DateOnly.FromDateTime(now.UtcDateTime);

        // Where each queued command comes from (spec docs/specs/reactor-follow-up-policy.md decision 4): its root, whether a
        // sync reactor added it, the approvals whose run it belongs to and the nearest reason member up its chain. A
        // submitted command has none; the policy judges the plan's steps by the lineage this builds.
        var placements = new Dictionary<Command, Placement>(ReferenceEqualityComparer.Instance);
        var lineage = new List<StepLineage>();

        // Per approval the plan runs, the follow-ups it stores and how far its run has matched them (decision 8).
        var comparisons = new List<FollowUpComparison>();

        // Per approval the plan runs, its approve step and the policy facts it stores (spec policy-order-totals decision 8).
        var storedFacts = new Dictionary<Guid, (int Step, IReadOnlyList<PolicyFactsEntry> Facts)>();

        // Commands an approval runs (and their follow-ups) run as the stored actor on behalf of the person it worked for; their
        // step-up is the approver's (spec policy-engine decision 8).
        var approved = new Dictionary<Command, ApprovedStep>(ReferenceEqualityComparer.Instance);
        var origins = new Dictionary<Guid, StepOrigin>();

        // The add-only plan (spec docs/specs/auto-pack-updates.md section 5): where an [AddOnlyPlan] command may run is
        // checked before any step runs, so a misplaced one refuses the plan having read and written nothing.
        if (AddOnlyPlanProblem(plan) is { } misplaced)
        {
            return new PlanOutcome([Refused(plan.Commands[misplaced.Step], [], misplaced.Error)], [], new Dictionary<string, NumberSeriesAdvance>())
            {
                Lineage = [new StepLineage(plan.Commands[misplaced.Step], 0, FollowUp: false, ApprovalId: null)],
            };
        }

        // Refuses the approve step of an approval whose run no longer matches its stored follow-ups: the steps of its run
        // are dropped, so the refusal comes before the differing follow-up's hooks (decision 8).
        void RefuseApproval(FollowUpComparison comparison, string command, string change) =>
            RefuseApprove(comparison.Step, FollowUpsChanged(command, change));

        void RefuseApprove(int at, TypedError error)
        {
            var approve = steps[at];
            var entry = lineage[at];
            steps.RemoveRange(at, steps.Count - at);
            lineage.RemoveRange(at, lineage.Count - at);
            steps.Add(Refused(approve.Command, approve.Reads, error));
            lineage.Add(entry);
        }

        // The run of an approval ends with the first step outside it: a stored follow-up not derived by then was removed.
        bool EndRuns(IReadOnlyList<Guid> within)
        {
            foreach (var comparison in comparisons.Where(c => c.Started && !c.Finished && !within.Contains(c.ApprovalId)))
            {
                comparison.Finished = true;
                if (comparison.Cursor < comparison.Stored.Count)
                {
                    RefuseApproval(comparison, comparison.Stored[comparison.Cursor].Command, "removed");
                    return false;
                }
            }

            return true;
        }

        var completed = true;
        for (var i = 0; i < queue.Count; i++)
        {
            var command = queue[i];
            var stepIndex = steps.Count;
            try
            {
                var placement = placements.GetValueOrDefault(command) ?? Placement.Submitted;
                if (!EndRuns(placement.Approvals))
                {
                    completed = false;
                    break;
                }

                var root = placement.Root < 0 ? steps.Count : placement.Root;
                var approvalId = placement.Approvals.Count > 0 ? placement.Approvals[^1] : (Guid?)null;
                foreach (var comparison in comparisons.Where(c => placement.Approvals.Contains(c.ApprovalId)))
                {
                    comparison.Started = true;
                }

                lineage.Add(new StepLineage(command, root, placement.FollowUp, approvalId));
                completed = false;
                if (steps.Count >= _maxSteps || !seenIds.Add(command.CommandId))
                {
                    var why = steps.Count >= _maxSteps
                        ? string.Create(CultureInfo.InvariantCulture, $"The plan exceeded {_maxSteps} steps; a sync reactor may loop.")
                        : "Two steps of the plan share a command id.";
                    steps.Add(Refused(command, [], new TypedError(KernelErrorCodes.InvalidPlan, why)));
                    break;
                }

                if (placement.FollowUp && PlanPolicy.GovernanceName(_catalog, command) is { } governance)
                {
                    // A governance command is never a follow-up (spec reactor-follow-up-policy decision 2): refused before any
                    // hook, and before the step-up rule, so a reactor never approves, rejects or changes the policy.
                    steps.Add(Refused(command, [], new TypedError(
                        KernelErrorCodes.GovernanceNotFollowUp,
                        $"{governance} runs only when a person asks for it, never as a command that another command adds.",
                        rule: "governance-not-follow-up",
                        args: ErrorArgs.Of(("command", governance)))));
                    break;
                }

                if (i > 0 && AddOnlyPlanAttribute.IsOn(command.GetType()))
                {
                    // A follow-up a reactor added: an [AddOnlyPlan] command runs only as the plan's first step.
                    steps.Add(Refused(command, [], AddOnlyPlanRequired(command, i)));
                    break;
                }

                var origin = approved.GetValueOrDefault(command);
                var stepContext = origin?.Run ?? context;
                if (StepUp(origin?.Approver ?? context, command, placement.FollowUp, now) is { } stepUp)
                {
                    steps.Add(Refused(command, [], stepUp));
                    break;
                }

                // A command only a person signed in now may run (#813), after the step-up rule and before the reason checks
                // and the step's hooks, in simulate as in execute: never a follow-up, and otherwise only for a person whose
                // sign-in time is known (for a command an approval runs: asked for by one and approved by one).
                if (PersonOnly(context, command, placement.FollowUp, origin) is { } personOnly)
                {
                    steps.Add(Refused(command, [], personOnly));
                    break;
                }

                // A marked command's reason member becomes the audit's reason (PV46), so it follows the rules of provenance.reason
                // (#201): refused in execute and simulate alike, before the hooks, as no run could keep it. Every step, follow-ups
                // and approval runs included.
                if (ReasonRules.MemberReasonProblem(command) is { } invalidReason)
                {
                    steps.Add(Refused(command, [], invalidReason));
                    break;
                }

                // A marked command needs a reason (spec provenance-and-activity-log section 3), checked per step before its
                // hooks. Not for a sync reactor's follow-up (module code decided it, open question 5) nor for a command an
                // approval runs (its request was checked when it was made).
                var missingReason = checkMarked && origin is null && !placement.FollowUp
                    ? ReasonRules.MarkedWithoutReason(reasonContext, command, _catalog.CommandType, _catalog.PartnerRequiresReason)
                    : null;
                if (missingReason is not null && mode == ExecutionMode.Execute)
                {
                    steps.Add(Refused(command, [], missingReason));
                    break;
                }

                // A command only a person commits in some cases (IPersonCommitRule, numbering-rules decision 26), checked for
                // the step's run context: the plan's, or the requester's for a command an approval runs, never the approver's.
                // Unlike the reason rule it holds for approval runs and sync-reactor follow-ups too. Execute refuses the step
                // before any hook; simulate runs it as for a person and appends the error to its warnings.
                var needsPerson = PersonCommitRequired(stepContext, command);
                if (needsPerson is not null && mode == ExecutionMode.Execute)
                {
                    steps.Add(Refused(command, [], needsPerson));
                    break;
                }

                // A follow-up of an approval's run is compared, as decided, with the next follow-up the approval stores, before
                // its hooks run (decision 8).
                var comparing = placement.FollowUp && approvalId is { } runOf
                    ? comparisons.LastOrDefault(c => c.ApprovalId == runOf && !c.Finished)
                    : null;
                (string Command, string Change)? difference = null;
                Func<Command, TypedError?>? compare = comparing is null
                    ? null
                    : decided =>
                    {
                        difference = comparing.Match(_catalog, decided);
                        return difference is { } d ? FollowUpsChanged(d.Command, d.Change) : null;
                    };

                // A schedule keeps the reason it was saved with, so each occurrence is audited with it (review M3 of #368).
                // A schedule an approval runs keeps the approval's stored reason.
                var run = ReasonRules.WithScheduleReason(origin?.Origin.Context ?? reasonContext, command) is { } withReason ? withReason : command;
                var step = RunStep(stepContext, run, overlay, numbers, drawn, today, RequiresRecentSignInAttribute.IsRecent(origin?.Approver ?? context, now), footprint, compare, fromStoredPlan: origin is not null);
                if (difference is { } changed)
                {
                    RefuseApproval(comparing!, changed.Command, changed.Change);
                    break;
                }

                if (missingReason is not null)
                {
                    step = step with { Warnings = [.. step.Warnings, missingReason] };
                }

                // The reason member is checked again on the command as decided, should a defaulter have changed it (#201).
                if (step.Succeeded && !ReferenceEquals(step.Command, run) && ReasonRules.MemberReasonProblem(step.Command) is { } decidedInvalidReason)
                {
                    steps.Add(Refused(command, [], decidedInvalidReason));
                    break;
                }

                // The rule is checked again on the command as decided: a defaulter or a decision rule may have changed it
                // (review minor 2). Nothing changes a define today; this keeps a later defaulter from making an agent's plain
                // define a member after the check.
                if (needsPerson is null && step.Succeeded && !ReferenceEquals(step.Command, run)
                    && PersonCommitRequired(stepContext, step.Command) is { } decidedNeedsPerson)
                {
                    if (mode == ExecutionMode.Execute)
                    {
                        steps.Add(Refused(command, [], decidedNeedsPerson));
                        break;
                    }

                    needsPerson = decidedNeedsPerson;
                }

                if (needsPerson is not null)
                {
                    step = step with { Warnings = [.. step.Warnings, needsPerson] };
                }

                if (!step.Succeeded)
                {
                    steps.Add(step);
                    break;
                }

                if (plan.AddOnly && i > 0 && AddOnlyViolation(step, overlay) is { } violation)
                {
                    // After the step's decision (contributors and defaulters included), before anything of it is folded.
                    steps.Add(Refused(step.Command, step.Reads, violation));
                    break;
                }

                // Spec personal-data decisions 3 and 6: a step that seals for or posts to a subject reads the subject's
                // stream (so an erasure committed meanwhile conflicts), and is refused when the subject is erased or a ledger
                // text would hold personal data.
                var subjectReads = new RecordingReadContext(stepContext, overlay, _catalog) { HasErasureLog = _hasErasureLog, Footprint = footprint };
                var personal = PersonalDataRules.CheckStep(step, subjectReads);
                var newReads = subjectReads.Reads.Where(r => !step.Reads.Any(s => s is VersionRead && s.Stream == r.Stream)).ToArray();
                if (newReads.Length > 0)
                {
                    step = step with { Reads = [.. step.Reads, .. newReads] };
                }

                if (personal is not null)
                {
                    steps.Add(Refused(step.Command, step.Reads, personal));
                    break;
                }

                // Spec policy-order-totals decisions 3 and 8: the policy facts of a wanted judged command, or of a command an
                // approval runs whose facts it stores, derived from the decided command on the overlay as its handler saw it,
                // before the step's own events are folded. The reads join the step's.
                FactsOutcome? facts = null;
                if (approvalId is null)
                {
                    if (wanted.Count > 0 && _catalog.CommandNameOf(step.Command) is { } judgedName && wanted.Contains(judgedName)
                        && _catalog.PolicyFacts(step.Command.GetType()) is { Count: > 0 } declarations)
                    {
                        facts = DeriveFacts(stepContext, step.Command, overlay, declarations, null, footprint);
                    }
                }
                else if (storedFacts.TryGetValue(approvalId.Value, out var held) && held.Facts.Any(f => f.CommandId == step.Command.CommandId))
                {
                    facts = DeriveFacts(stepContext, step.Command, overlay, _catalog.PolicyFacts(step.Command.GetType()), [.. held.Facts.Where(f => f.CommandId == step.Command.CommandId)], footprint);
                }

                if (facts is { Reads.Count: > 0 })
                {
                    var factReads = facts.Reads.Where(r => r is VersionRead ? !step.Reads.Any(s => s is VersionRead && s.Stream == r.Stream) : !step.Reads.Contains(r)).ToArray();
                    if (factReads.Length > 0)
                    {
                        step = step with { Reads = [.. step.Reads, .. factReads] };
                    }
                }

                // The rows the step folds that are known already are loaded together, not one round trip each (#786).
                overlay.PrefetchWrites(step);

                // A stream written without being read still depends on its committed version: record it,
                // so two plans appending to the same stream concurrently conflict in phase 2. The same goes
                // for records saved. Synchronous projection rows the events change are not recorded: the
                // store locks them exclusively and folds the events into the row as committed, so a blind
                // fold (a counter, a total) never conflicts; a decision that read the row has a version read.
                var writeReads = step.Events
                    .Select(e => e.Stream)
                    .Concat(step.Records.Select(r => r.Record))
                    .Distinct()
                    .Where(stream => !step.Reads.OfType<VersionRead>().Any(r => r.Stream == stream))
                    .Select(stream => (RecordedRead)new VersionRead(stream, overlay.BaseVersion(stream), overlay.Load(stream).Version, overlay.LastStep(stream)))
                    .ToArray();

                var eventRows = new List<StreamId>();
                foreach (var emitted in step.Events)
                {
                    overlay.Append(emitted.Stream, emitted.Event, command.CommandId, steps.Count, eventRows);
                }

                // Later steps' ledger balance reads include this step's entries (docs/specs/year-end-close.md decision 18).
                overlay.Post(step.JournalEntries);

                var recordRows = new List<StreamId>();
                if (step.Records.Count > 0)
                {
                    // The step carries the writes as decided; saving gives each its version.
                    step = step with { Records = step.Records.Select(r => overlay.Save(r.Record, r.State, command.CommandId, steps.Count, recordRows)).Select(p => new SavedRecord(p.Record, p.Version, p.State)).ToArray() };
                }

                // The step's writes count once it has decided (decision 17): its streams, records and the rows they fold, and
                // the period calendar when it posts. A step whose writes take the plan over the limit is refused.
                if (!footprint.TryWrite(step.Events.Select(e => e.Stream)
                    .Concat(step.Records.Select(r => r.Record))
                    .Concat(eventRows)
                    .Concat(recordRows)
                    .Concat(step.JournalEntries.Count > 0 ? [Periods.Calendar(context.Company)] : [])))
                {
                    steps.Add(Refused(command, [], PlanTooLarge(command)));
                    break;
                }

                if (InvalidListIndexEntry(step, eventRows, overlay) is { } invalid)
                {
                    // The commit would store the state's list index entries; one that cannot be stored refuses the step,
                    // in simulate as in execute, so nothing of the plan is written (docs/specs/paged-read-models.md L8).
                    steps.Add(Refused(step.Command, step.Reads, invalid));
                    break;
                }

                if (facts?.Failure is { } factsFailure)
                {
                    // A derivation that throws refuses the step (kernel.policy-facts-failed, or a rule's own refusal).
                    steps.Add(Refused(step.Command, [.. step.Reads, .. writeReads], factsFailure));
                    break;
                }

                if (facts?.Changed is { } changedFact)
                {
                    // The facts an approval stores no longer hold: its approve step is refused, nothing of it runs.
                    RefuseApprove(storedFacts[approvalId!.Value].Step, FactsChanged(_catalog.CommandNameOf(step.Command) ?? step.Command.GetType().Name, changedFact));
                    break;
                }

                if (step.JournalEntries.Count > 0 && _catalog.AccountNames is not null)
                {
                    // Names as the plan stands now, earlier steps included, so simulate names a line as execute does (ADR 0013).
                    step = step with { AccountNames = _catalog.NameAccounts(context.Company, step.JournalEntries.SelectMany(e => e.Lines).Select(l => l.Account), overlay) };
                }

                var reactorReads = new RecordingReadContext(stepContext, overlay, _catalog) { HasErasureLog = _hasErasureLog, Footprint = footprint };
                List<Command> reactions;
                TypedError? reactorRefusal = null;
                try
                {
                    reactions = step.Events
                        .SelectMany(e => (e.Event is PartnerEvent pe
                            ? _catalog.PartnerSyncReactors(pe.EventType)
                            : _catalog.SyncReactors(e.Event.GetType())).SelectMany(react => react(e.Event, reactorReads)))
                        .ToList();
                }
                catch (MissingProviderException e)
                {
                    reactions = [];
                    reactorRefusal = new TypedError(KernelErrorCodes.NoProvider, e.Message, rule: "provider-installed");
                }
                catch (RuleRefusedException e)
                {
                    // A decision rule asked by a sync reactor refused (docs/specs/invoice-line-person-names.md decision 8, M1):
                    // the triggering step is refused with the rule's error and keeps the reactor's reads with its own, so a
                    // conflict on any of them decides the plan again. Other exceptions from reactors escape as before.
                    reactions = [];
                    reactorRefusal = e.Error;
                }
                catch (HookRefusedException e)
                {
                    // A sandboxed sync reactor (e.g. Wasm plugin, #35) failed with a typed error.
                    reactions = [];
                    reactorRefusal = e.Error;
                }

                if (reactorRefusal is not null)
                {
                    steps.Add(Refused(step.Command, [.. step.Reads, .. writeReads, .. reactorReads.Reads], reactorRefusal));
                    break;
                }

                if (facts?.Entries is { } entries && approvalId is null)
                {
                    // Only a step that ran has facts; one its sync reactor refused has none (POTE11).
                    lineage[^1] = lineage[^1] with { Facts = entries };
                }

                steps.Add(writeReads.Length + reactorReads.Reads.Count == 0 ? step : step with { Reads = [.. step.Reads, .. writeReads, .. reactorReads.Reads] });

                // A follow-up's reason member, or the nearest one up its chain, is what its marked follow-ups are audited with
                // when the plan's context gives none (spec reactor-follow-up-policy decision 11; YE50, YEE26 at every depth).
                var chainReason = origin is null ? ReasonRules.MemberReason(step.Command) ?? placement.ChainReason : null;
                foreach (var reaction in reactions)
                {
                    placements[reaction] = new Placement(root, FollowUp: true, placement.Approvals, chainReason);
                }

                if (chainReason is not null)
                {
                    // A follow-up that needs a reason of its own is audited with the context's reason when it has one (it wins,
                    // PV46), else its own reason member (the audit trail reads it), else the nearest one up its chain.
                    var provenance = reasonContext.Provenance;
                    var stepReason = provenance?.Reason is { } contextReason && !string.IsNullOrWhiteSpace(contextReason) ? contextReason : chainReason;
                    foreach (var reaction in reactions.Where(r => ReasonRules.IsMarked(r.GetType()) && ReasonRules.MemberReason(r) is null))
                    {
                        origins[reaction.CommandId] = new StepOrigin(
                            reasonContext with { Provenance = new Provenance(stepReason, provenance?.Sources) { Vouched = provenance?.Vouched ?? false } },
                            []);
                    }
                }

                if (origin is not null)
                {
                    // A follow-up of an approved command is part of it: same actor, same approver.
                    foreach (var reaction in reactions)
                    {
                        approved[reaction] = origin;
                        origins[reaction.CommandId] = origin.Origin with { Submitted = null };
                    }
                }

                queue.InsertRange(i + 1, reactions);
                if (step.Command is ApproveApproval approve)
                {
                    // The approval runs exactly the stored commands, with their ids, right after it in this plan. When an
                    // approval's plan approves this one, the step ran as whoever asked for that plan (stepContext), within the
                    // scopes everyone so far agreed to; whoever approves now answers for it too (decision 16).
                    var settingReads = new RecordingReadContext(stepContext, overlay, _catalog) { HasErasureLog = _hasErasureLog, Footprint = footprint };
                    var (stored, storedFollowUps, problem, storedFactsOf) = StoredCommands(origin?.Approver ?? context, stepContext.Scopes, origin?.Askers ?? [], nested: origin is not null, approve.ApprovalId, overlay, settingReads);
                    if (settingReads.Reads.Where(r => !steps[^1].Reads.Any(s => s.Stream == r.Stream)).ToArray() is { Length: > 0 } settingRead)
                    {
                        steps[^1] = steps[^1] with { Reads = [.. steps[^1].Reads, .. settingRead] };
                    }

                    if (problem is not null)
                    {
                        steps[^1] = Refused(step.Command, [.. step.Reads, .. settingReads.Reads], problem);
                        break;
                    }

                    IReadOnlyList<Guid> runs = [.. placement.Approvals, approve.ApprovalId];
                    foreach (var (storedCommand, storedStep) in stored)
                    {
                        approved[storedCommand] = storedStep;
                        origins[storedCommand.CommandId] = storedStep.Origin;
                        placements[storedCommand] = new Placement(-1, FollowUp: false, runs, null);
                    }

                    if (storedFollowUps is not null)
                    {
                        // An approval stored before follow-ups were recorded runs its follow-ups as derived now.
                        comparisons.Add(new FollowUpComparison(approve.ApprovalId, storedFollowUps, steps.Count - 1));
                    }

                    if (storedFactsOf is { Count: > 0 })
                    {
                        // An approval stored before facts were recorded, or with none, compares none (POT34, POT35).
                        storedFacts[approve.ApprovalId] = (steps.Count - 1, storedFactsOf);
                    }

                    queue.InsertRange(i + 1 + reactions.Count, stored.Select(s => s.Command));
                }

                completed = true;
            }
            catch (PlanFootprintExceededException)
            {
                // A read would have taken the plan over its footprint limit and was not served (decision 17): the step is
                // refused with no reads, the plan stops there and nothing of it is written.
                steps.RemoveRange(stepIndex, steps.Count - stepIndex);
                steps.Add(Refused(command, [], PlanTooLarge(command)));
                completed = false;
                break;
            }
        }

        if (completed && !EndRuns([]))
        {
            completed = false;
        }

        var succeeded = steps.All(s => s.Succeeded);
        return new PlanOutcome(
            steps,
            succeeded ? overlay.Pending : [],
            succeeded
                ? drawn.ToDictionary(d => d.Key, d => new NumberSeriesAdvance(numbers.LastSequence(d.Key), numbers.LastSequence(d.Key) + d.Value), StringComparer.Ordinal)
                : new Dictionary<string, NumberSeriesAdvance>())
        {
            Records = succeeded ? overlay.PendingRecords : [],
            Projections = succeeded ? overlay.Projected : [],
            Origins = origins,
            Lineage = lineage,
        };
    }

    /// <summary>The refusal of an approval whose run would differ from its stored follow-ups (decision 8).</summary>
    private static TypedError FollowUpsChanged(string command, string change) => new(
        ApprovalErrorCodes.FollowUpsChanged,
        $"The commands this approval would run are no longer the ones you saw: {command} {change}. Reject this approval and ask for a new one.",
        "approvalId",
        "approved-follow-ups-unchanged",
        suggestion: new SuggestedCommand("approval.reject", "The approval can no longer run as approved; a new plan shows the commands as they are now."),
        args: ErrorArgs.Of(("command", command), ("change", change)));

    /// <summary>The refusal of an approval whose stored policy facts no longer hold (spec policy-order-totals decision 8).</summary>
    private static TypedError FactsChanged(string command, string fact) => new(
        ApprovalErrorCodes.FactsChanged,
        $"The figures this approval was asked for have changed: {fact} of {command} is no longer what you saw. Reject this approval and ask for a new one.",
        "approvalId",
        "approved-facts-unchanged",
        suggestion: new SuggestedCommand("approval.reject", "The approval can no longer run as approved; a new plan shows the figures as they are now."),
        args: ErrorArgs.Of(("command", command), ("fact", fact)));

    /// <summary>
    /// What deriving a step's policy facts gave (spec policy-order-totals decisions 3 and 8): the entries, the refusal of
    /// the step when a derivation threw, or the first fact that differs from what an approval stores; and the reads.
    /// </summary>
    private sealed record FactsOutcome(IReadOnlyList<PolicyFactsEntry>? Entries, TypedError? Failure, string? Changed, IReadOnlyList<RecordedRead> Reads);

    /// <summary>
    /// Derives the policy facts of a decided command on <paramref name="state"/>: every declaration on it, or, when
    /// <paramref name="stored"/> is given (an approval's run), the declarations its stored entries name, compared with them.
    /// Pure: each derivation reads only through its read context. A rule slot asked inside a derivation refuses as it does
    /// inside a handler; the faults of the platform (<see cref="PlatformFaults"/>, #1049) escape (rule-bindings decision 11).
    /// </summary>
    private FactsOutcome DeriveFacts(CommandContext context, Command command, IStateView state, IReadOnlyList<RegisteredPolicyFacts> declarations, IReadOnlyList<PolicyFactsEntry>? stored, PlanFootprint footprint)
    {
        var reads = new RecordingReadContext(context, state, _catalog) { HasErasureLog = _hasErasureLog, Footprint = footprint };
        var name = _catalog.CommandNameOf(command) ?? command.GetType().Name;
        var entries = new List<PolicyFactsEntry>();
        IEnumerable<(RegisteredPolicyFacts? Declaration, PolicyFactsEntry? Stored)> work = stored is null
            ? declarations.Select(d => ((RegisteredPolicyFacts?)d, (PolicyFactsEntry?)null))
            : stored.Select(s => (declarations.FirstOrDefault(d => string.Equals(d.ContractName, s.Facts, StringComparison.Ordinal)), (PolicyFactsEntry?)s));
        foreach (var (declaration, before) in work)
        {
            if (declaration is null)
            {
                // The stored entry's facts record is no longer declared on the command: fails closed (review M4).
                return new FactsOutcome(null, null, before!.Facts, reads.Reads);
            }

            object value;
            try
            {
                value = declaration.Derive(command, reads) ?? throw new InvalidOperationException($"The derivation of {declaration.ContractName} returned null.");
            }
            catch (RuleRefusedException e)
            {
                return new FactsOutcome(null, e.Error, null, reads.Reads);
            }
            catch (HookRefusedException e)
            {
                return new FactsOutcome(null, e.Error, null, reads.Reads);
            }
            catch (MissingProviderException e)
            {
                return new FactsOutcome(null, new TypedError(KernelErrorCodes.NoProvider, e.Message, rule: "provider-installed"), null, reads.Reads);
            }
            catch (Exception e) when (!PlatformFaults.Is(e) && e is not OutOfMemoryException)
            {
                // The exception goes to the trace only, never into the refusal (as RuleEngine, RB43).
                System.Diagnostics.Activity.Current?.AddException(e);
                return new FactsOutcome(
                    null,
                    new TypedError(
                        KernelErrorCodes.PolicyFactsFailed,
                        $"The policy figures of {name} could not be computed ({declaration.ContractName}). Nothing was saved.",
                        rule: "policy-facts-derivable",
                        args: ErrorArgs.Of(("command", name), ("facts", declaration.ContractName))),
                    null,
                    reads.Reads);
            }

            var values = ModuleCatalog.FactsJson(value);
            if (before is not null && FirstDifference(declaration.Members, before.Values, values) is { } fact)
            {
                return new FactsOutcome(null, null, fact, reads.Reads);
            }

            entries.Add(new PolicyFactsEntry(command.CommandId, name, declaration.ContractName, values));
        }

        return new FactsOutcome(entries, null, null, reads.Reads);
    }

    /// <summary>
    /// The first fact in which the facts derived now differ from the stored ones: an extra member (declared now, not
    /// stored) in declaration order, then a missing one (stored, no longer declared), then the first member whose value
    /// differs in declaration order (numbers compared as decimals, a null fact equal to a null one). Null when equal.
    /// </summary>
    private static string? FirstDifference(IReadOnlyList<string> members, JsonElement stored, JsonElement now)
    {
        var storedNames = stored.ValueKind == JsonValueKind.Object ? stored.EnumerateObject().Select(p => p.Name).ToList() : [];
        if (members.FirstOrDefault(m => !storedNames.Contains(m, StringComparer.Ordinal)) is { } extra)
        {
            return extra;
        }

        if (storedNames.FirstOrDefault(n => !members.Contains(n, StringComparer.Ordinal)) is { } missing)
        {
            return missing;
        }

        foreach (var member in members)
        {
            if (!SameFact(stored.GetProperty(member), now.TryGetProperty(member, out var value) ? value : default))
            {
                return member;
            }
        }

        return null;
    }

    private static bool SameFact(JsonElement a, JsonElement b)
    {
        static bool IsNull(JsonElement e) => e.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined;
        if (IsNull(a) || IsNull(b))
        {
            return IsNull(a) && IsNull(b);
        }

        if (a.ValueKind != b.ValueKind)
        {
            return false;
        }

        return a.ValueKind switch
        {
            JsonValueKind.Number => a.TryGetDecimal(out var x) && b.TryGetDecimal(out var y) ? x == y : a.GetRawText() == b.GetRawText(),
            JsonValueKind.String => string.Equals(a.GetString(), b.GetString(), StringComparison.Ordinal),
            _ => a.GetRawText() == b.GetRawText(),
        };
    }

    /// <summary>
    /// Where a queued command comes from: the step index of its root (-1 for itself), whether a sync reactor added it, the
    /// approvals whose run it belongs to (outermost first) and the nearest reason member up its chain.
    /// </summary>
    private sealed record Placement(int Root, bool FollowUp, IReadOnlyList<Guid> Approvals, string? ChainReason)
    {
        public static Placement Submitted { get; } = new(-1, FollowUp: false, [], null);
    }

    /// <summary>The stored follow-ups of one approval the plan runs, and how far its run has matched them (decision 8).</summary>
    private sealed class FollowUpComparison(Guid approvalId, IReadOnlyList<ProposedStep> stored, int step)
    {
        public Guid ApprovalId { get; } = approvalId;

        public IReadOnlyList<ProposedStep> Stored { get; } = stored;

        /// <summary>The index of the approve step.</summary>
        public int Step { get; } = step;

        public int Cursor { get; private set; }

        public bool Started { get; set; }

        public bool Finished { get; set; }

        /// <summary>
        /// Compares a derived follow-up, as decided, with the next stored one: the contract name and the canonical input,
        /// command id included. Null and the cursor moved on when they are the same; otherwise the difference.
        /// </summary>
        public (string Command, string Change)? Match(ModuleCatalog catalog, Command decided)
        {
            var name = catalog.CommandNameOf(decided) ?? decided.GetType().Name;
            if (Cursor >= Stored.Count)
            {
                return (name, "added");
            }

            var stored = Stored[Cursor];
            if (!string.Equals(stored.Command, name, StringComparison.Ordinal))
            {
                return (name, "changed");
            }

            try
            {
                if (KernelJson.Canonical(stored.Input.Deserialize(decided.GetType(), KernelJson.Options)) != KernelJson.Canonical(decided))
                {
                    return (name, "changed");
                }
            }
            catch (Exception e) when (e is JsonException or NotSupportedException or InvalidOperationException or ArgumentException or FormatException)
            {
                // A stored input that no longer reads as its command counts as changed.
                return (name, "changed");
            }

            Cursor++;
            return null;
        }
    }

    /// <summary>
    /// The commands an approval stores, read as their types, each with the context it runs in: the requesting actor and
    /// the person it acted for, with the stored provenance and correlation id and the scopes its token and
    /// <paramref name="ceiling"/> allow (spec policy-engine decisions 8 and 16: the approver's, and in a nested approval those
    /// of everyone whose plan approves it); the approver's context checks the step-up. Also the follow-ups it stores (null for an
    /// approval stored before they were recorded). The problem when a stored command can no longer be read. <paramref name="askers"/>
    /// are those whose stored plans approve this one, outermost first; <paramref name="reads"/> records the second-person setting
    /// when the answer rests on it.
    /// </summary>
    private (IReadOnlyList<(Command Command, ApprovedStep Step)> Commands, IReadOnlyList<ProposedStep>? FollowUps, TypedError? Problem, IReadOnlyList<PolicyFactsEntry>? Facts) StoredCommands(
        CommandContext approver, IReadOnlyCollection<string>? ceiling, IReadOnlyList<Asker> askers, bool nested, Guid approvalId, OverlayStateView state, RecordingReadContext reads)
    {
        if (state.Load(Approvals.Stream(approver.Company, approvalId)).State is not ApprovalState approval)
        {
            return ([], null, new TypedError(ApprovalErrorCodes.NotFound, "There is no such approval in this company.", "approvalId", "approval-exists"), null);
        }

        // A schedule never decides on an approval (decision 17), also not in an occurrence that waited for this approval.
        if (approval.Steps.Any(s => s.Command == ContractNameAttribute.Of(typeof(RecordScheduleRun)))
            && approval.Steps.Select(s => ScheduleHandlers.ApprovalStep(s.Command, "approvalId")).FirstOrDefault(e => e is not null) is { } scheduled)
        {
            return ([], null, new TypedError(scheduled.Code, scheduled.Message, "approvalId", scheduled.Rule), null);
        }

        // The step itself checked four eyes for the actor it ran as; in a nested approval that is not the person approving now, and
        // the person an agent acts for never approves its request this way (spec agent-journals decision 5). Everybody whose plan
        // leads to this approval is held to it too: a plan somebody made while no second person was needed must not approve their
        // own request once one is needed again, whoever approves that plan (spec second-person-setting decisions 5 and 6).
        if (nested)
        {
            Asker now = new(approver.Actor, RequiresSignedInPersonAttribute.IsSignedInPerson(approver));
            foreach (var who in askers.Prepend(now))
            {
                if (PolicyHandlers.SelfApproval(approval, who.Actor, who.SignedIn, atOnce: false, () => SecondPerson.IsRequired(reads, approver.Company), approvesNow: who.Actor == approver.Actor) is { } own)
                {
                    return ([], null, own, null);
                }
            }
        }

        // The original actor and the person it acted for (the approver is recorded in the policy decision), with the
        // scopes the requester's token and everyone who approves it allow; null on one side sets no ceiling from it.
        IReadOnlyCollection<string>? scopes = (approval.Scopes, ceiling) switch
        {
            (null, null) => null,
            (null, { } theirs) => [.. theirs.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)],
            ({ } stored, null) => stored,
            ({ } stored, { } theirs) => [.. stored.Intersect(theirs, StringComparer.Ordinal).Order(StringComparer.Ordinal)],
        };
        var audit = new CommandContext(
            approver.Tenant,
            approver.Company,
            approval.RequestedBy,
            approval.CorrelationId,
            approval.OnBehalfOf,
            approval.Provenance,
            approver.AuthenticationMethods,
            scopes,
            approver.SignedInAt);
        IReadOnlyList<PolicyDecisionRecord> decisions =
            [new PolicyDecisionRecord(approval.Decision.Rule ?? Policies.ConsequenceClassRule, PolicyOutcome.RequireApproval, Approver: approver.Actor)];
        var signedInAsker = approval.RequestedBySignedInPerson == true;
        IReadOnlyList<Asker> chain = [.. askers, new Asker(approval.RequestedBy, signedInAsker)];
        var commands = new List<(Command, ApprovedStep)>();
        foreach (var stored in approval.Steps)
        {
            if (_catalog.CommandTypeOrPartner(stored.Command) is not { } type)
            {
                return ([], null, new TypedError(KernelErrorCodes.UnknownCommand, $"The approval stores {stored.Command}, which no installed module handles any more."), null);
            }

            Command? command;
            try
            {
                command = stored.Input.Deserialize(type, KernelJson.Options) as Command;
            }
            catch (Exception e) when (e is JsonException or NotSupportedException or InvalidOperationException or ArgumentException or FormatException)
            {
                return ([], null, new TypedError(KernelErrorCodes.InvalidPlan, $"The stored {stored.Command} no longer reads as the command: {e.Message}"), null);
            }

            if (command is null)
            {
                return ([], null, new TypedError(KernelErrorCodes.InvalidPlan, $"The stored {stored.Command} is empty."), null);
            }

            commands.Add((command, new ApprovedStep(audit with { Provenance = null }, approver, new StepOrigin(audit, decisions, command), signedInAsker, chain)));
        }

        return (commands, approval.FollowUps, null, approval.Facts);
    }

    /// <summary>
    /// Where the plan's own commands break the add-only rules (spec docs/specs/auto-pack-updates.md section 5): an
    /// add-only plan must start with an <see cref="AddOnlyPlanAttribute"/> command, and such a command runs nowhere but
    /// there. The step index and the error; null when the plan is well formed.
    /// </summary>
    private static (int Step, TypedError Error)? AddOnlyPlanProblem(CommandPlan plan)
    {
        if (plan.AddOnly && !AddOnlyPlanAttribute.IsOn(plan.Commands[0].GetType()))
        {
            var name = ContractNameAttribute.Of(plan.Commands[0].GetType()) ?? plan.Commands[0].GetType().Name;
            return (0, new TypedError(
                KernelErrorCodes.AddOnlyPlanInvalid,
                $"An add-only plan must start with a command marked for it; it starts with {name}.",
                "steps[0]",
                "add-only-first-step"));
        }

        for (var i = 0; i < plan.Commands.Count; i++)
        {
            if (AddOnlyPlanAttribute.IsOn(plan.Commands[i].GetType()) && (i > 0 || !plan.AddOnly))
            {
                return (i, AddOnlyPlanRequired(plan.Commands[i], i));
            }
        }

        return null;
    }

    private static TypedError AddOnlyPlanRequired(Command command, int step)
    {
        var name = ContractNameAttribute.Of(command.GetType()) ?? command.GetType().Name;
        return new TypedError(
            KernelErrorCodes.AddOnlyPlanRequired,
            $"{name} runs only as the first step of an add-only plan.",
            string.Create(CultureInfo.InvariantCulture, $"steps[{step}]"),
            "add-only-plan");
    }

    /// <summary>
    /// The refusal of a later step of an add-only plan whose decision writes an event or record into a stream that existed
    /// when the plan started, posts a journal entry or draws a number; null when it only creates. What the kernel folds
    /// from the decision (synchronous projection rows, list indexes, record sinks, the audit) is not a decision write, and
    /// neither is a save of the kernel's own internal index records (<c>number-series.prefixes/{company}</c>, which every
    /// <c>number-series.define</c> extends with the series it creates; #549): the kernel keeps them consistent with what
    /// the step creates, no module or person writes them.
    /// </summary>
    private static TypedError? AddOnlyViolation(StepResult step, OverlayStateView overlay)
    {
        var name = ContractNameAttribute.Of(step.Command.GetType()) ?? step.Command.GetType().Name;
        var existing = step.Events.Select(e => e.Stream)
            .Concat(step.Records.Select(r => r.Record).Where(r => !IsExemptSave(step.Command, r.Category)))
            .Where(stream => overlay.BaseVersion(stream) > 0)
            .Select(stream => (StreamId?)stream)
            .FirstOrDefault();
        if (existing is { } stream)
        {
            return new TypedError(
                KernelErrorCodes.AddOnlyViolation,
                $"{name} would change {stream}, which existed before this add-only plan started.",
                name,
                "add-only",
                args: new Dictionary<string, string>(StringComparer.Ordinal) { ["stream"] = stream.ToString() });
        }

        if (step.JournalEntries.Count > 0)
        {
            return new TypedError(KernelErrorCodes.AddOnlyViolation, $"{name} would post a journal entry; an add-only plan posts nothing.", name, "add-only");
        }

        return step.Numbers.Count > 0
            ? new TypedError(KernelErrorCodes.AddOnlyViolation, $"{name} would draw a number; an add-only plan draws none.", name, "add-only")
            : null;
    }

    /// <summary>
    /// The records an add-only plan may extend although they existed when it started (docs/specs/auto-pack-updates.md
    /// section 5, erratum of #549), and only the save of the command that appends to each. Only records the kernel owns and
    /// derives belong here, and each must be: written only by kernel handlers (no person or module writes it), derived
    /// only from what committed commands created, and free of company data (it lists what exists elsewhere); its versions
    /// are in the record change log, which replay restores like any record's. Today that is only the company's number
    /// series index <c>number-series.prefixes/{company}</c>, and only <c>number-series.define</c>'s save of it, which
    /// appends the one series the step creates (it never rewrites an entry or changes <c>Indexed</c>). Every other existing
    /// record, kernel-internal ones included, and every other command's save of a listed record (e.g.
    /// <c>number-series.index-prefixes</c>) is still an add-only violation.
    /// </summary>
    internal static readonly FrozenSet<string> AddOnlyExemptRecords = FrozenSet.ToFrozenSet([Numbering.PrefixesCategory], StringComparer.Ordinal);

    // The listed record's save is exempt only from the command that appends to it (see above).
    private static bool IsExemptSave(Command command, string category) =>
        AddOnlyExemptRecords.Contains(category) && command is DefineNumberSeries;

    /// <summary>
    /// How a command an approval runs is run: its context, the approver's context for the step-up and the person-only
    /// rule, its audit origin, and whether a person signed in asked for it (#813; false for an approval stored before
    /// the flag was recorded). <paramref name="Askers"/> are those who asked for the plans it runs in, outermost first.
    /// </summary>
    private sealed record ApprovedStep(CommandContext Run, CommandContext Approver, StepOrigin Origin, bool RequestedBySignedInPerson, IReadOnlyList<Asker> Askers);

    /// <summary>Who asked for a stored plan, and whether they were a person signed in when they did.</summary>
    private sealed record Asker(Actor Actor, bool SignedIn);

    private static StepResult Refused(Command command, IReadOnlyList<RecordedRead> reads, params TypedError[] errors) =>
        new(command, [], [], [], errors, reads);

    /// <summary>
    /// The refusal of the first state the step changed whose list index entries are invalid; null when none is. The rows are
    /// those the step's events folded (<paramref name="eventRows"/>, keyed with the streams' states, decision 20).
    /// </summary>
    private TypedError? InvalidListIndexEntry(StepResult step, IReadOnlyList<StreamId> eventRows, OverlayStateView overlay)
    {
        var changed = step.Events
            .Select(e => e.Stream)
            .Concat(eventRows)
            .Concat(step.Records.Select(r => r.Record))
            .Where(s => _catalog.HasListIndexes(s.Category))
            .Distinct();
        Func<StreamId, TextCollation>? collations = null;
        foreach (var stream in changed)
        {
            // The entries as the commit writes them: collated indexes in the company's collation, read on the overlay.
            collations ??= _catalog.Collations(overlay);
            if (_catalog.CheckListIndexEntries(stream, overlay.Load(stream).State, collations) is { } error)
            {
                return error;
            }
        }

        return null;
    }

    /// <summary>
    /// The refusal of a command only a person commits (<see cref="IPersonCommitRule"/>) when the step runs as an agent or a
    /// plugin, else null. System and person actors are never checked (numbering-rules decision 26).
    /// </summary>
    private static TypedError? PersonCommitRequired(CommandContext run, Command command) =>
        run.Actor.Kind is ActorKind.Agent or ActorKind.Plugin && command is IPersonCommitRule rule
            ? rule.PersonRequired()
            : null;

    /// <summary>
    /// The step-up rule (spec docs/specs/slice-3/bank.md open question 8, B60, B92, B93), checked before any hook runs:
    /// a command marked <see cref="RequiresRecentSignInAttribute"/> never runs as a sync reactor's follow-up, and a person
    /// runs it only with a sign-in at most <see cref="RequiresRecentSignInAttribute.Window"/> before the kernel's clock.
    /// Non-persons are left to the command's own rules. Null when the command may run.
    /// </summary>
    private static TypedError? StepUp(CommandContext context, Command command, bool followUp, DateTimeOffset now)
    {
        if (!RequiresRecentSignInAttribute.IsOn(command.GetType()))
        {
            return null;
        }

        var name = ContractNameAttribute.Of(command.GetType()) ?? command.GetType().Name;
        if (followUp)
        {
            return new TypedError(
                KernelErrorCodes.StepUpInFollowUp,
                $"{name} needs a recent sign-in and runs only when a caller asks for it, never as a follow-up of another command.",
                rule: "step-up-not-follow-up");
        }

        // A sign-in time ahead of the kernel's clock by up to MaxClockSkew counts as now; further ahead it is refused.
        return context.Actor.Kind != ActorKind.Person || RequiresRecentSignInAttribute.IsRecent(context, now)
            ? null
            : RequiresRecentSignInAttribute.Refusal(name, context);
    }

    /// <summary>
    /// The person-only rule (#813), checked before any hook runs: a command marked <see cref="RequiresSignedInPersonAttribute"/>
    /// never runs as a sync reactor's follow-up (<see cref="KernelErrorCodes.PersonOnlyInFollowUp"/>), and otherwise only
    /// for a person signed in now (<see cref="RequiresSignedInPersonAttribute.IsSignedInPerson"/>); anyone else is refused
    /// with the command's own code. A command an approval runs needs a request a person signed in made (the stored flag)
    /// and an approver signed in now. Null when the command may run.
    /// </summary>
    private TypedError? PersonOnly(CommandContext context, Command command, bool followUp, ApprovedStep? origin)
    {
        if (_catalog.PersonOnly(command.GetType()) is not { } declaration)
        {
            return null;
        }

        var name = _catalog.CommandNameOf(command) ?? ContractNameAttribute.Of(command.GetType()) ?? command.GetType().Name;
        if (followUp)
        {
            return RequiresSignedInPersonAttribute.FollowUpRefusal(name);
        }

        var signedIn = origin is null
            ? RequiresSignedInPersonAttribute.IsSignedInPerson(context)
            : origin.RequestedBySignedInPerson && RequiresSignedInPersonAttribute.IsSignedInPerson(origin.Approver);
        return signedIn ? null : declaration.Refusal(name);
    }

    /// <summary>
    /// Whether the command approves or rejects an approval that waits in this company for exactly <c>company.unarchive</c>
    /// (spec company-archive erratum #885): otherwise a company whose policy holds that command stays archived for good.
    /// </summary>
    private static bool AnswersUnarchiveRequest(RecordingReadContext reads, Command command)
    {
        Guid? approvalId = command switch
        {
            ApproveApproval approve => approve.ApprovalId,
            RejectApproval reject => reject.ApprovalId,
            _ => null,
        };
        return approvalId is { } id && reads.Use<ApprovalState, bool>(
            Approvals.Stream(reads.Context.Company, id),
            s => s is { Status: ApprovalStatus.Pending, Steps: [{ Command: var only }] } && only == ContractNameAttribute.Of(typeof(UnarchiveCompany)));
    }

    private StepResult RunStep(
        CommandContext context, Command original, IStateView state, INumberSeriesView numbers, Dictionary<string, long> drawn, DateOnly today, bool recentSignIn, PlanFootprint footprint, Func<Command, TypedError?>? compare = null, bool fromStoredPlan = false)
    {
        var reads = new RecordingReadContext(context, state, _catalog, recentSignIn) { HasErasureLog = _hasErasureLog, Footprint = footprint, FromStoredPlan = fromStoredPlan };
        var type = original.GetType();
        var partnerName = original is PartnerCommand partnerCmd ? partnerCmd.ContractName : null;
        var found = partnerName is not null
            ? _catalog.TryGetPartnerHandler(partnerName, out var handler)
            : _catalog.TryGetHandler(type, out handler);
        if (!found)
        {
            return Refused(original, [], new TypedError(KernelErrorCodes.UnknownCommand, $"No installed module handles {partnerName ?? type.Name}."));
        }

        if (partnerName is null && _catalog.FeatureOf(type) is { } feature && !FeatureFlags.IsEnabled(reads, feature))
        {
            // The gate (spec feature-flags FF13-FF22) runs before any hook, for every actor and every way in. The flag is a
            // value read, so a decision that passed it reruns when the feature is switched off before commit.
            return Refused(original, reads.Reads, FeatureFlags.NotEnabledError(feature, handler.ContractName));
        }

        if (context.Company.Value != Guid.Empty
            && context.Actor.Kind != ActorKind.System
            && !AllowedInArchivedCompanyAttribute.IsOn(type)
            && CompanyArchive.IsArchived(reads, context.Company)
            && !AnswersUnarchiveRequest(reads, original))
        {
            // The archive gate (spec company-archive, Model and §2) beside the feature gate, before any hook, for every way
            // in: no command of a person, an agent or a plugin in an archived company. A context with no company (a
            // tenant-level command), the exempt kernel commands, the system actor (decision 3) and the answer to a waiting
            // request to unarchive (erratum #885) pass. The record is a value read, so a decision that passed it reruns when
            // the company is archived before commit (CA19).
            return Refused(original, reads.Reads, CompanyArchive.ArchivedError(handler.ContractName));
        }

        // [ClockDate] members carry the kernel's date, whatever the caller sent (spec personal-data PD23).
        original = partnerName is null ? PersonalDataRules.ApplyClockDates(original, today) : original;
        var command = original;
        try
        {
            var defaulters = partnerName is not null ? _catalog.PartnerDefaulters(partnerName) : _catalog.Defaulters(type);
            foreach (var defaulter in defaulters)
            {
                command = defaulter(command, reads);
                if (command is null
                    || command.GetType() != type
                    || command.CommandId != original.CommandId
                    || (original is PartnerCommand origPc && (command is not PartnerCommand curPc || !string.Equals(curPc.ContractName, origPc.ContractName, StringComparison.Ordinal))))
                {
                    throw new InvalidOperationException($"A defaulter of {handler.ContractName} returned another command type or changed the command id.");
                }

                // The catalog refuses such a defaulter when it is built (decision 18); nothing of the plan runs if one gets here.
                if (!command.Equals(original) && Policies.ExemptCommands.Contains(handler.ContractName, StringComparer.Ordinal))
                {
                    throw new InvalidOperationException($"A defaulter changed {handler.ContractName}, which runs exactly as it was sent.");
                }
            }

            // Custom field values (spec docs/specs/slice-4/custom-fields.md): checked against the company's field set in
            // force, read through the read context so a concurrent schema change reruns the command (CF39), before any
            // validator or the handler; the handler gets the values as checked, defaults filled on a full slot.
            if (partnerName is null && CustomFieldSlot.Of(type) is { } slot)
            {
                var fieldSet = reads.Get<CustomFieldSet>(CustomFields.Record(context.Company, slot.Entity));
                var given = slot.ValuesOf(command);
                var (values, invalid) = CustomFieldRules.CheckValues(fieldSet, given, slot.Partial);
                if (invalid.Count > 0)
                {
                    return Refused(command, reads.Reads, [.. invalid]);
                }

                if (!ReferenceEquals(values, given))
                {
                    command = slot.With(command, values);
                }
            }

            // The command as decided, before any validator or the handler: an approval's follow-up is compared with what
            // the approval stores here (spec reactor-follow-up-policy decision 8).
            if (compare?.Invoke(command) is { } difference)
            {
                return Refused(command, reads.Reads, difference);
            }

            var validators = partnerName is not null ? _catalog.PartnerValidators(partnerName) : _catalog.Validators(type);
            var errors = validators.SelectMany(validate => validate(command, reads)).ToArray();
            if (errors.Length > 0)
            {
                return Refused(command, reads.Reads, errors);
            }

            // Advisory validators never refuse the command; their findings join the step's warnings (spec wasm-plugin-host WPH23).
            var advisoryValidators = partnerName is not null ? _catalog.PartnerAdvisoryValidators(partnerName) : _catalog.AdvisoryValidators(type);
            var advisoryWarnings = advisoryValidators.SelectMany(validate => validate(command, reads)).ToArray();

            var decision = handler.Handle(command, reads) ?? throw new InvalidOperationException($"The handler of {handler.ContractName} returned null.");
            var numbersDrawn = new List<DrawnNumber>();
            if (decision.NeedsNumbers)
            {
                foreach (var request in decision.NumberRequests)
                {
                    // Counted before the series is looked up or its last sequence read, so the draw that would take the
                    // plan over its footprint limit is not served (decision 17).
                    reads.CountSeries(request.Series);
                    var series = numbers.Find(request.Series);
                    if (series is null)
                    {
                        return Refused(command, reads.Reads, new TypedError(
                            KernelErrorCodes.UnknownNumberSeries, $"Number series '{request.Series}' does not exist.", rule: "number-series-exists"));
                    }

                    var last = numbers.LastSequence(series.Code);
                    var sequence = last + drawn.GetValueOrDefault(series.Code) + 1;
                    drawn[series.Code] = drawn.GetValueOrDefault(series.Code) + 1;
                    numbersDrawn.Add(new DrawnNumber(series.Code, sequence, series.Format(sequence)));
                    reads.RecordNumber(series.Code, last);
                }

                decision = decision.Resolve(numbersDrawn);
            }

            if (decision.IsRefused)
            {
                return Refused(command, reads.Reads, [.. decision.Errors]);
            }

            var handlerEvents = decision.Events.Count;
            var handlerRecords = decision.Records.Count;
            var eventModules = new List<string>(Enumerable.Repeat(handler.Module, handlerEvents));
            var recordModules = new List<string>(Enumerable.Repeat(handler.Module, handlerRecords));
            var contributors = partnerName is not null ? _catalog.PartnerContributors(partnerName) : _catalog.Contributors(type);
            foreach (var registered in contributors)
            {
                var contribution = registered.Contribute(command, decision, reads) ?? Contribution.None;
                if (contribution.Errors.Count > 0)
                {
                    return Refused(command, reads.Reads, [.. contribution.Errors]);
                }

                foreach (var e in contribution.Events)
                {
                    decision = decision.AndEmit(e.Stream, e.Event);
                    eventModules.Add(registered.Module);
                }

                decision = contribution.JournalEntries.Aggregate(decision, (d, entry) => d.AndPost(entry));
                foreach (var write in contribution.Records ?? [])
                {
                    decision = decision.AndSave(write.Record, write.State);
                    recordModules.Add(registered.Module);
                }
            }

            var problems = CheckDecision(decision, handler.Module, handlerEvents, handlerRecords, eventModules, recordModules, state);
            if (problems.Length == 0)
            {
                problems = CheckClosing(type, handler.ContractName, decision.JournalEntries);
            }

            if (problems.Length == 0)
            {
                problems = CheckPeriods(context, handler.ContractName, decision.JournalEntries, state, reads);
            }

            // Versions are given when the runner saves the records into the overlay (see Run).
            return problems.Length > 0
                ? Refused(command, reads.Reads, problems)
                : new StepResult(command, decision.Events, decision.JournalEntries, numbersDrawn, [], reads.Reads)
                {
                    Records = decision.Records.Select(r => new SavedRecord(r.Record, 0, r.State)).ToArray(),
                    Warnings = advisoryWarnings.Length == 0 ? decision.Warnings : [.. advisoryWarnings, .. decision.Warnings],
                };
        }
        catch (MissingProviderException e)
        {
            return Refused(command, reads.Reads, new TypedError(KernelErrorCodes.NoProvider, e.Message, rule: "provider-installed"));
        }
        catch (RuleRefusedException e)
        {
            // A decision rule refused (docs/specs/rule-bindings.md §2): the kernel.rule-* error refuses the command.
            return Refused(command, reads.Reads, e.Error);
        }
        catch (HookRefusedException e)
        {
            // A sandboxed hook (e.g. Wasm defaulter, provider or contributor, #35) refused with a typed error.
            return Refused(command, reads.Reads, e.Error);
        }
        catch (UnbalancedEntryException e)
        {
            // A posting rule built lines that do not balance: a bug in the module, refused like an unbalanced decision.
            return Refused(command, reads.Reads, new TypedError(KernelErrorCodes.UnbalancedEntry, e.Message, rule: "entry-balances"));
        }
    }

    /// <summary>
    /// The closing rule (docs/specs/year-end-close.md decisions 4 and 6): an entry marked <see cref="JournalEntry.Closing"/>
    /// comes only from a command registered with <see cref="IModuleBuilder.ClosingEntries{TCommand}"/>, and only with lines
    /// of the primary ledger.
    /// </summary>
    private TypedError[] CheckClosing(Type commandType, string commandName, IReadOnlyList<JournalEntry> entries)
    {
        var closing = entries.Where(e => e.Closing).ToArray();
        if (closing.Length == 0)
        {
            return [];
        }

        var rule = !_catalog.IsClosingCommand(commandType) ? "closing-command"
            : closing.Any(e => e.Lines.Any(l => l.Ledger is not null)) ? "closing-primary-ledger"
            : null;
        return rule is null
            ? []
            : [new TypedError(
                KernelErrorCodes.ClosingEntryNotAllowed,
                rule == "closing-command"
                    ? $"{commandName} is not a closing command; only a command a module registers as one may post a closing entry."
                    : $"A closing entry of {commandName} has a line on a parallel ledger; closing entries are of the primary ledger only.",
                rule: rule,
                args: new Dictionary<string, string>(StringComparer.Ordinal) { ["command"] = commandName })];
    }

    /// <summary>
    /// The period rule: every entry's posting date must lie in an open period of the company, or in a
    /// soft-closed one that lists the command. A company with no periods has no restriction; that
    /// absence is not recorded as a read (a kernel store must check it itself under its calendar lock),
    /// so module read sets stay unchanged until a company defines its first period. The verdict is a
    /// value read: only a change of the posting date's own period invalidates the decision.
    /// </summary>
    private TypedError[] CheckPeriods(CommandContext context, string commandName, IReadOnlyList<JournalEntry> entries, IStateView state, RecordingReadContext reads)
    {
        if (entries.Count == 0)
        {
            return [];
        }

        var calendar = Periods.Calendar(context.Company);
        if (state.Load(calendar).Version == 0)
        {
            return [];
        }

        var errors = new List<TypedError>();
        foreach (var date in entries.Select(e => e.PostingDate).Distinct())
        {
            var verdict = reads.Use<PeriodCalendar, PeriodVerdict>(calendar, c => PeriodCalendar.Check(c, date, commandName));
            if (!verdict.Allowed)
            {
                errors.Add(PeriodRefusal(date, verdict, _catalog.PeriodOpenerCommand));
            }
        }

        return [.. errors];
    }

    private static TypedError PeriodRefusal(DateOnly date, PeriodVerdict verdict, string opener) =>
        PeriodRefusals.Of(date, verdict, opener);

    /// <summary>
    /// Checks a final decision. Streams of the kernel's own categories (period calendars, number
    /// series definitions, schedules and their runs) may be written only by the kernel's handlers, not by other modules' handlers
    /// or by contributors: the kernel's commands carry the checks (no overlapping periods, a series is
    /// defined once) that a direct write would bypass.
    /// </summary>
    private TypedError[] CheckDecision(
        Decision decision,
        string handlerModule,
        int handlerEvents,
        int handlerRecords,
        List<string> eventModules,
        List<string> recordModules,
        IStateView state)
    {
        var errors = new List<TypedError>();

        // The appended streams' states as the decision's events fold them, so a projection keyed by the states before and
        // after an event (decision 20, ADR 0045) is checked with the keys the commit gives it. Only an event such a
        // projection folds needs them: the other events of its stream wait in `unfolded` until one does, so a decision
        // without one folds nothing here (the overlay folds every event when the step is appended).
        var folded = new Dictionary<StreamId, object?>();
        var unfolded = new Dictionary<StreamId, List<Event>>();
        for (var i = 0; i < decision.Events.Count; i++)
        {
            var emitted = decision.Events[i];
            var emitterModule = i < eventModules.Count ? eventModules[i] : handlerModule;
            var emitterIsPartner = _catalog.IsPartnerModule(emitterModule);
            var categoryOwner = _catalog.CategoryOwner(emitted.Stream.Category);
            if (KernelModule.OwnsCategory(emitted.Stream.Category) && (handlerModule != KernelModule.ModuleName || i >= handlerEvents))
            {
                errors.Add(new TypedError(
                    KernelErrorCodes.ReservedStream,
                    $"Stream {emitted.Stream} belongs to the kernel; change it with the kernel's commands (period.*, number-series.define).",
                    rule: "kernel-streams-by-kernel-commands"));
            }
            else if (emitterIsPartner && !string.Equals(categoryOwner, emitterModule, StringComparison.Ordinal))
            {
                errors.Add(new TypedError(
                    KernelErrorCodes.ReservedStream,
                    $"Partner module '{emitterModule}' may only emit events into its own categories, not '{emitted.Stream.Category}'.",
                    rule: "partner-owns-category"));
            }
            else if (categoryOwner is not null && _catalog.IsPartnerModule(categoryOwner) && !string.Equals(categoryOwner, emitterModule, StringComparison.Ordinal))
            {
                errors.Add(new TypedError(
                    KernelErrorCodes.ReservedStream,
                    $"Stream category '{emitted.Stream.Category}' belongs to partner module '{categoryOwner}'; '{emitterModule}' cannot write to it.",
                    rule: "partner-owns-category"));
            }
            else if (_catalog.IsRecord(emitted.Stream.Category) || _catalog.IsSyncProjection(emitted.Stream.Category))
            {
                errors.Add(new TypedError(
                    KernelErrorCodes.WrongStreamKind,
                    _catalog.IsRecord(emitted.Stream.Category)
                        ? $"{emitted.Stream} is a versioned master-data record; save a new version with Decision.Save instead of appending an event."
                        : $"{emitted.Stream} is a synchronous projection row; the kernel folds it from events, nothing appends to it.",
                    rule: "events-only-into-event-streams"));
            }
            else if (_catalog.EventNameOf(emitted.Event) is null)
            {
                var evLabel = emitted.Event is PartnerEvent pe ? pe.EventType : emitted.Event.GetType().Name;
                errors.Add(new TypedError(KernelErrorCodes.UnknownEvent, $"Event {evLabel} is not registered by any module."));
            }
            else if (emitted.Event is PartnerEvent partnerEv && !string.Equals(_catalog.EventOwner(partnerEv.EventType), emitterModule, StringComparison.Ordinal))
            {
                errors.Add(new TypedError(
                    KernelErrorCodes.ReservedStream,
                    $"Partner event '{partnerEv.EventType}' belongs to '{_catalog.EventOwner(partnerEv.EventType)}'; '{emitterModule}' cannot emit it.",
                    rule: "partner-owns-event"));
            }
            else if (emitterIsPartner && emitted.Event is not PartnerEvent)
            {
                errors.Add(new TypedError(
                    KernelErrorCodes.ReservedStream,
                    $"Partner module '{emitterModule}' may only emit its own partner events, not '{_catalog.EventNameOf(emitted.Event)}'.",
                    rule: "partner-owns-event"));
            }
            else if (_catalog.StateType(emitted.Stream.Category) is null)
            {
                errors.Add(new TypedError(KernelErrorCodes.UnknownEvent, $"No projection is registered for stream category '{emitted.Stream.Category}'."));
            }
            else
            {
                var stream = emitted.Stream;
                Func<IEnumerable<StreamId>> rows;
                if (_catalog.KeysReadStates(emitted.Event))
                {
                    var before = folded.TryGetValue(stream, out var seen) ? seen : state.Load(stream).State;
                    if (unfolded.Remove(stream, out var earlier))
                    {
                        before = earlier.Aggregate(before, (s, e) => _catalog.Apply(stream, s, e));
                    }

                    var after = _catalog.Apply(stream, before, emitted.Event);
                    folded[stream] = after;
                    rows = () => _catalog.SyncProjectionRowsOf(stream, emitted.Event, before, after);
                }
                else
                {
                    (unfolded.TryGetValue(stream, out var waiting) ? waiting : unfolded[stream] = []).Add(emitted.Event);
                    rows = () => _catalog.SyncProjectionRowsOf(stream, emitted.Event);
                }

                try
                {
                    _ = rows();
                }
                catch (ArgumentException e)
                {
                    // A synchronous projection keys its row by event data another module chose (a
                    // customer number with '/', an empty code): refuse rather than fail the request.
                    errors.Add(new TypedError(
                        KernelErrorCodes.InvalidProjectionKey,
                        $"Event {_catalog.EventNameOf(emitted.Event)} gives a synchronous projection an invalid row key: {e.Message}",
                        rule: "projection-key-valid"));
                }
            }
        }

        for (var i = 0; i < decision.Records.Count; i++)
        {
            var write = decision.Records[i];
            var writerModule = i < recordModules.Count ? recordModules[i] : handlerModule;
            var writerIsPartner = _catalog.IsPartnerModule(writerModule);
            var categoryOwner = _catalog.CategoryOwner(write.Record.Category);
            var type = _catalog.IsRecord(write.Record.Category) ? _catalog.StateType(write.Record.Category) : null;

            // A contributed record (after the handler's) never goes into a kernel category, even on a kernel command (#523).
            if (KernelModule.OwnsCategory(write.Record.Category) && (handlerModule != KernelModule.ModuleName || i >= handlerRecords))
            {
                errors.Add(new TypedError(
                    KernelErrorCodes.ReservedStream,
                    $"Record {write.Record} belongs to the kernel; change it with the kernel's commands (schedule.*).",
                    rule: "kernel-streams-by-kernel-commands"));
            }
            else if (writerIsPartner && !string.Equals(categoryOwner, writerModule, StringComparison.Ordinal))
            {
                errors.Add(new TypedError(
                    KernelErrorCodes.ReservedStream,
                    $"Partner module '{writerModule}' may only save records into its own categories, not '{write.Record.Category}'.",
                    rule: "partner-owns-category"));
            }
            else if (categoryOwner is not null && _catalog.IsPartnerModule(categoryOwner) && !string.Equals(categoryOwner, writerModule, StringComparison.Ordinal))
            {
                errors.Add(new TypedError(
                    KernelErrorCodes.ReservedStream,
                    $"Record category '{write.Record.Category}' belongs to partner module '{categoryOwner}'; '{writerModule}' cannot write to it.",
                    rule: "partner-owns-category"));
            }
            else if (type is null || !type.IsInstanceOfType(write.State))
            {
                errors.Add(new TypedError(
                    KernelErrorCodes.WrongStreamKind,
                    type is null
                        ? $"{write.Record} is not a versioned master-data record category; register it with IModuleBuilder.Record."
                        : $"{write.Record} holds {type.Name}, not {write.State.GetType().Name}.",
                    rule: "records-only-into-record-categories"));
            }
        }

        foreach (var entry in decision.JournalEntries)
        {
            if (JournalEntry.Check(entry.Lines) is { } problem)
            {
                errors.Add(new TypedError(KernelErrorCodes.UnbalancedEntry, problem, rule: "entry-balances"));
            }
        }

        return [.. errors];
    }
}

/// <summary>
/// What a plan decided: the step results and, when every step succeeded, what to commit.
/// <para>
/// Every read in every step (including reads of streams the plan itself wrote, writes without a
/// read, and number draws) is recorded against the <b>committed</b> state the plan was decided on,
/// so phase 2 validates the whole plan with one <see cref="ReadSet.FindChanged"/> call against the
/// locked committed state. Numbers are previewed in phase 1; a <see cref="NumberRead"/> makes the
/// plan rerun if another commit drew from the series first. Because rerunning is pure and in memory,
/// a kernel that finds only number reads changed can rerun the plan inside phase 2 under the series
/// lock, without another round trip.
/// </para>
/// </summary>
/// <param name="Steps">One result per step that ran.</param>
/// <param name="Events">Events to append, with their stream versions; empty when refused.</param>
/// <param name="NumberSeries">For each series drawn from, the expected and the new last sequence (compare and set); empty when refused.</param>
public sealed record PlanOutcome(
    IReadOnlyList<StepResult> Steps,
    IReadOnlyList<PendingEvent> Events,
    IReadOnlyDictionary<string, NumberSeriesAdvance> NumberSeries)
{
    /// <summary>True when every step was accepted.</summary>
    public bool Succeeded => Steps.All(s => s.Succeeded);

    /// <summary>Master-data record versions to save, in order, with their versions; empty when refused.</summary>
    public IReadOnlyList<PendingRecord> Records { get; init; } = [];

    /// <summary>The final state of every synchronous projection row the events change; empty when refused.</summary>
    public IReadOnlyList<ProjectedRow> Projections { get; init; } = [];

    /// <summary>What the company's policy decided (spec policy-engine decision 12); null when no rule matched and no consequence class applied.</summary>
    public PolicyDecision? Policy { get; init; }

    /// <summary>
    /// The steps the result shows when they are not <see cref="Steps"/>: for a plan stored for approval the proposal (the
    /// plan as decided, numbers previewed), while <see cref="Steps"/> holds the kernel's <c>approval.request</c> that commits.
    /// </summary>
    public IReadOnlyList<StepResult>? ResultSteps { get; init; }

    /// <summary>
    /// When set, the kernel commits <see cref="Steps"/> as this plan (its own idempotency key and audit) and reports the
    /// submitted plan as not committed: the approval request of a plan that waits for a person.
    /// </summary>
    public CommandPlan? CommitsAs { get; init; }

    /// <summary>True when nothing is refused and nothing is to commit: a retry of a plan that waits for approval.</summary>
    public bool Waiting { get; init; }

    /// <summary>Where a step came from when its audit differs from the plan's context or carries policy decisions, by command id.</summary>
    public IReadOnlyDictionary<Guid, StepOrigin> Origins { get; init; } = new Dictionary<Guid, StepOrigin>();

    /// <summary>
    /// Where each step of the decided plan comes from, in step order (spec reactor-follow-up-policy decision 4): what the
    /// policy judges. Internal: not on the result or the wire.
    /// </summary>
    internal IReadOnlyList<StepLineage> Lineage { get; init; } = [];

    /// <summary>
    /// The ids of the steps an approval runs (its stored commands and their follow-ups, spec reactor-follow-up-policy
    /// decision 5), in step order: a kernel refuses such a step whose id an earlier plan committed instead of failing.
    /// </summary>
    internal IEnumerable<Guid> ApprovalRunIds => Lineage.Count == Steps.Count
        ? Steps.Where((_, i) => Lineage[i].ApprovalId is not null).Select(s => s.Command.CommandId)
        : [];

    /// <summary>True when the kernel has something to commit: every step succeeded and the plan does not wait.</summary>
    public bool Commits => Succeeded && !Waiting;

    /// <summary>The result of the submitted plan.</summary>
    /// <param name="planId">The submitted plan's id.</param>
    /// <param name="mode">Simulation or execution.</param>
    /// <param name="committed">True when the kernel committed the outcome.</param>
    public ExecutionResult ToResult(Guid planId, ExecutionMode mode, bool committed) =>
        new(planId, mode, committed && CommitsAs is null, Duplicate: false, ResultSteps ?? Steps) { Policy = Policy };
}

/// <summary>
/// The audit origin of a step (spec policy-engine decisions 8, 12): the context it ran in when not the plan's (a command
/// an approval ran: the stored actor on behalf of the person it worked for, with the stored provenance), the policy decisions that
/// let it run, and the command as stored when it is not one of the plan's own (for its idempotency key).
/// </summary>
/// <param name="Context">The context, with provenance; null for the plan's.</param>
/// <param name="PolicyDecisions">The policy decisions.</param>
/// <param name="Submitted">The command as stored, before defaulters, or null.</param>
public sealed record StepOrigin(CommandContext? Context, IReadOnlyList<PolicyDecisionRecord> PolicyDecisions, Command? Submitted = null);

/// <summary>
/// One step of a decided plan as the policy judges it (spec docs/specs/reactor-follow-up-policy.md decision 4).
/// </summary>
/// <param name="Command">The submitted command, or the follow-up as its reactor returned it (before defaulters).</param>
/// <param name="Root">The step index of its root: itself for a submitted command or a command an approval runs.</param>
/// <param name="FollowUp">True when a sync reactor added it.</param>
/// <param name="ApprovalId">The innermost approval whose run it belongs to; null when it is none's.</param>
internal sealed record StepLineage(Command Command, int Root, bool FollowUp, Guid? ApprovalId)
{
    /// <summary>
    /// The step's derived policy facts, one entry per facts record the command declares (spec
    /// docs/specs/policy-order-totals.md decision 3); null when none were derived (not wanted, refused, or not reached).
    /// </summary>
    public IReadOnlyList<PolicyFactsEntry>? Facts { get; init; }
}

/// <summary>How a plan moves a number series: from the last sequence it saw to the last one it drew.</summary>
/// <param name="Expected">The last committed sequence when the plan was decided; the store must still find it.</param>
/// <param name="New">The last sequence the plan drew; the store sets it.</param>
public sealed record NumberSeriesAdvance(long Expected, long New);
