using System.Collections.Frozen;
using System.Globalization;
using System.Text.Json;

namespace NewDay.Kernel;

/// <summary>
/// Runs due schedule occurrences (spec docs/specs/slice-2/currencies.md §2). Outside the deterministic
/// core: the host's worker calls <see cref="RunDueAsync"/> on every tick, and the runner decides with
/// the injected clock which occurrences are due, authorizes each for the schedule's principal, lets an
/// <see cref="IScheduledInput"/> prepare I/O-derived fields, and submits plans through the normal
/// <see cref="IKernel"/> with ids derived from tenant, company, code and occurrence (<see cref="Schedules.PlanId(TenantId, CompanyId, string, DateTimeOffset)"/>),
/// so a repeated, late or concurrent tick runs each occurrence at most once and records it exactly once.
/// <list type="bullet">
/// <item>Due: occurrences after the later of the last recorded occurrence (a Missed record's <c>Through</c>) and the
/// commit time of the version that last enabled the schedule or changed its recurrence, up to now.</item>
/// <item>Several due at once: the latest runs; the earlier ones are one <see cref="ScheduleRunOutcome.Missed"/> record
/// (first, last and how many).</item>
/// <item>Success: one plan, the steps followed by <see cref="RecordScheduleRun"/> (Succeeded), in the schedule principal's context
/// without a sign-in time (nobody is signed in when a schedule runs, #813), with provenance source
/// <see cref="Schedules.SourceKind"/> <c>{code}@{occurrence key}</c> plus the inputs' sources.</item>
/// <item>A step whose command is internal (spec IC27) or only a person signed in now may run
/// (<see cref="RequiresSignedInPersonAttribute"/>, #813), as a schedule saved before the command was marked has: refused
/// before the principal is authorised, so no approval is asked for it.</item>
/// <item>Refusal (scope, authorization, input or a step's typed errors): only <see cref="RecordScheduleRun"/> (Refused,
/// with the errors stored as codes, <see cref="ScheduleRunError.Of"/>) commits, as <see cref="SystemActor"/>.</item>
/// <item>A schedule paused while its occurrence was prepared: nothing commits and nothing is recorded.</item>
/// <item>The policy sends the plan to a person: recorded alone as waiting (<see cref="ScheduleRunOutcome.AwaitingApproval"/>).
/// Approved, the stored plan runs with its Succeeded record; rejected, the next tick records it Refused, also when the
/// schedule was paused since (spec policy-engine decisions 14 and 19).</item>
/// <item>A schedule of an archived company is left out: nothing runs and nothing is recorded; after an unarchive only
/// occurrences later than the unarchive's commit time are considered (spec company-archive §4).</item>
/// <item>An exception (not a typed refusal) from an input, the principal check or the kernel: nothing is recorded, the
/// occurrence stays due for the next tick.</item>
/// </list>
/// The runner keeps no state between ticks: what is due comes from the run streams, so a restart or a
/// second worker repeats nothing.
/// </summary>
public sealed class ScheduleRunner
{
    /// <summary>The actor that records the occurrences that did not run: missed, refused, skipped, or waiting for an approval.</summary>
    public static readonly Actor SystemActor = new("scheduler", ActorKind.System);

    private const int PageSize = 200;

    private static readonly string RecordName = ContractNameAttribute.Of(typeof(RecordScheduleRun))!;

    private readonly IKernel _kernel;
    private readonly ModuleCatalog _catalog;
    private readonly IStateStore _states;
    private readonly IKernelHistory _history;
    private readonly ISchedulePrincipals _principals;
    private readonly TimeProvider _time;
    private readonly ICommandAccess? _access;
    private readonly Dictionary<string, IScheduledInput> _inputs = new(StringComparer.Ordinal);

    /// <summary>Creates a runner.</summary>
    /// <param name="kernel">The kernel commands go through.</param>
    /// <param name="catalog">The installed modules (to decode step arguments into command types).</param>
    /// <param name="states">Current state: the schedules and their run streams.</param>
    /// <param name="history">Record versions with their commit times (when a schedule was enabled).</param>
    /// <param name="principals">Authorizes the schedule's principal.</param>
    /// <param name="time">The clock.</param>
    /// <param name="inputs">Preparers of I/O-derived command fields, at most one per command.</param>
    /// <param name="access">
    /// Which scope each command needs (the host's scope catalog). With it, every step's scope must be among the scopes
    /// stored on the schedule (spec X27), and a schedule without stored scopes is refused until it is saved again;
    /// without it (in-process tests) no scope ceiling applies.
    /// </param>
    /// <exception cref="ArgumentException">Two inputs prepare the same command.</exception>
    public ScheduleRunner(
        IKernel kernel,
        ModuleCatalog catalog,
        IStateStore states,
        IKernelHistory history,
        ISchedulePrincipals principals,
        TimeProvider time,
        IEnumerable<IScheduledInput>? inputs = null,
        ICommandAccess? access = null)
    {
        _kernel = kernel ?? throw new ArgumentNullException(nameof(kernel));
        _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        _states = states ?? throw new ArgumentNullException(nameof(states));
        _history = history ?? throw new ArgumentNullException(nameof(history));
        _principals = principals ?? throw new ArgumentNullException(nameof(principals));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _access = access;
        foreach (var input in inputs ?? [])
        {
            ArgumentNullException.ThrowIfNull(input);
            if (!_inputs.TryAdd(input.Command, input))
            {
                throw new ArgumentException($"Two scheduled inputs prepare '{input.Command}'.", nameof(inputs));
            }
        }
    }

    /// <summary>
    /// Whether nobody needs a right to the last step of this approval (spec policy-engine decision 19). So it is when that step
    /// is the scheduler's own record of a run (<see cref="RecordScheduleRun"/>), which no caller sends, and the schedule says that
    /// the occurrence it records waits for this plan. Only a plan with the scheduler's actor (<see cref="SystemActor"/>) writes
    /// that, once the kernel has stored the plan, and a plan id is stored once, so a plan made by hand under a guessed id is
    /// never the one. So it is too for an answered approval that ends in such a record: nothing of it runs again, and the kernel
    /// says so.
    /// </summary>
    /// <param name="states">Current state: approvals and the schedules' runs.</param>
    /// <param name="tenant">The approval's tenant.</param>
    /// <param name="company">The approval's company.</param>
    /// <param name="approval">The approval, as it was read.</param>
    /// <param name="cancellationToken">Cancels the reads.</param>
    public static async Task<bool> LastStepNeedsNoRightAsync(IStateStore states, TenantId tenant, CompanyId company, ApprovalState approval, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(states);
        ArgumentNullException.ThrowIfNull(approval);
        if (approval.Steps is not [.., var last] || RecordOf(last) is not { } record)
        {
            return false;
        }

        if (approval.Status != ApprovalStatus.Pending)
        {
            return true;
        }

        var runs = (await states.GetStateAsync(tenant, Schedules.Runs(company, record.Code), cancellationToken).ConfigureAwait(false))?.State as ScheduleRunState;
        if (ScheduleHandlers.Waits(runs, approval.PlanId, record.Occurrence))
        {
            return true;
        }

        // Somebody may have answered it since it was read, which ends the wait too.
        var now = (await states.GetStateAsync(tenant, Approvals.Stream(company, approval.ApprovalId), cancellationToken).ConfigureAwait(false))?.State;
        return now is ApprovalState { Status: not ApprovalStatus.Pending };
    }

    /// <summary>The run a stored step records; null for any other step, and for one that no longer reads (the kernel refuses it).</summary>
    private static RecordScheduleRun? RecordOf(ProposedStep step)
    {
        try
        {
            return step.Command == RecordName ? step.Input.Deserialize<RecordScheduleRun>(KernelJson.Options) : null;
        }
        catch (Exception e) when (e is JsonException or NotSupportedException or InvalidOperationException or ArgumentException or FormatException)
        {
            return null;
        }
    }

    /// <summary>
    /// Runs every occurrence due now in every company of the tenant and returns what it recorded, in order.
    /// A schedule that fails (an input, the principal check or the kernel throws) does not stop the others and
    /// records nothing; the failures are thrown together at the end with the reports of the schedules that ran
    /// (<see cref="ScheduleRunException"/>), and the failed occurrence stays due for the next tick.
    /// </summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="cancellationToken">Cancels the tick.</param>
    /// <exception cref="ScheduleRunException">One or more schedules failed.</exception>
    public async Task<IReadOnlyList<ScheduleRunReport>> RunDueAsync(TenantId tenant, CancellationToken cancellationToken = default)
    {
        var now = _time.GetUtcNow().ToUniversalTime();
        var reports = new List<ScheduleRunReport>();
        var failures = new List<Exception>();
        var schedules = await SchedulesAsync(tenant, cancellationToken).ConfigureAwait(false);
        if (schedules.Count == 0)
        {
            return reports;
        }

        var archives = await ArchivesAsync(tenant, cancellationToken).ConfigureAwait(false);
        foreach (var row in schedules)
        {
            try
            {
                await RunScheduleAsync(tenant, row, now, archives, reports, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception e) when (!cancellationToken.IsCancellationRequested)
            {
                failures.Add(new InvalidOperationException($"Schedule {row.Stream} failed: {e.Message}", e));
            }
        }

        return failures.Count > 0 ? throw new ScheduleRunException(reports, failures) : reports;
    }

    private async Task<IReadOnlyList<StateRow>> SchedulesAsync(TenantId tenant, CancellationToken cancellationToken)
    {
        var rows = new List<StateRow>();
        string? after = null;
        while (true)
        {
            var page = await _states.ListStatesAsync(tenant, Schedules.Category, string.Empty, after, PageSize, cancellationToken).ConfigureAwait(false);
            rows.AddRange(page);
            if (page.Count < PageSize)
            {
                return rows;
            }

            after = page[^1].Stream.Key;
        }
    }

    /// <summary>
    /// The archive records of the tenant, read once per tick (spec company-archive §4): whether each company that has one is
    /// archived, and the latest unarchive's commit time, read at most once per company per tick and only for a company
    /// whose record exists and is not archived.
    /// </summary>
    private async Task<TickArchives> ArchivesAsync(TenantId tenant, CancellationToken cancellationToken)
    {
        var archived = new Dictionary<CompanyId, bool>();
        string? after = null;
        while (true)
        {
            var page = await _states.ListStatesAsync(tenant, CompanyArchive.Category, string.Empty, after, PageSize, cancellationToken).ConfigureAwait(false);
            foreach (var row in page)
            {
                if (row.State is CompanyArchiveState state && Guid.TryParse(row.Stream.Key, out var id))
                {
                    archived[new CompanyId(id)] = state.Archived;
                }
            }

            if (page.Count < PageSize)
            {
                return new TickArchives(archived);
            }

            after = page[^1].Stream.Key;
        }
    }

    /// <summary>The archive records of one tick; see <see cref="ArchivesAsync"/>.</summary>
    private sealed class TickArchives(Dictionary<CompanyId, bool> archived)
    {
        private readonly Dictionary<CompanyId, DateTimeOffset?> _unarchivedAt = [];

        public bool IsArchived(CompanyId company) => archived.GetValueOrDefault(company);

        public bool HasRecord(CompanyId company) => archived.ContainsKey(company);

        public bool TryGetUnarchivedAt(CompanyId company, out DateTimeOffset? at) => _unarchivedAt.TryGetValue(company, out at);

        public void SetUnarchivedAt(CompanyId company, DateTimeOffset? at) => _unarchivedAt[company] = at;
    }

    private async Task RunScheduleAsync(TenantId tenant, StateRow row, DateTimeOffset now, TickArchives archives, List<ScheduleRunReport> reports, CancellationToken cancellationToken)
    {
        if (row.State is not ScheduleState schedule || CompanyOf(row.Stream) is not { } company)
        {
            return;
        }

        // An archived company's schedules are left out before anything else (spec company-archive §4, CA33): nothing
        // runs and nothing is recorded, not even a rejected approval's outcome.
        if (archives.IsArchived(company))
        {
            return;
        }

        // Also for a schedule that was paused since: the rejection is the answer to a run from before.
        var last = (await _states.GetStateAsync(tenant, Schedules.Runs(company, schedule.Code), cancellationToken).ConfigureAwait(false))?.State as ScheduleRunState;
        await ResolveRejectedAsync(tenant, company, schedule.Code, last, reports, cancellationToken).ConfigureAwait(false);
        if (!schedule.Enabled)
        {
            return;
        }

        var since = await EnabledSinceAsync(tenant, row, cancellationToken).ConfigureAwait(false);
        var from = last is not null && last.LastOccurrence > since ? last.LastOccurrence : since;

        // Occurrences that came due while the company was archived are dropped, not caught up (CA34, CA36, decision 10).
        if (await UnarchivedAtAsync(tenant, company, archives, cancellationToken).ConfigureAwait(false) is { } unarchived && unarchived > from)
        {
            from = unarchived;
        }

        var due = Recurrences.Between(schedule.Recurrence, from, now);
        if (due.Count == 0)
        {
            return;
        }

        if (due.Count > 1)
        {
            var (missed, recorded) = await RecordAloneAsync(tenant, company, schedule.Code, due[0], ScheduleRunOutcome.Missed, [], due.Count - 1, due[^2], cancellationToken).ConfigureAwait(false);
            if (missed is not null)
            {
                reports.Add(missed);
            }

            // Another worker recorded an overlapping range first (its clock was on the other side of an occurrence): what
            // is due is no longer what this tick computed, so this schedule waits for the next tick rather than run an
            // occurrence that may fall after one still to be recorded.
            if (!recorded)
            {
                return;
            }
        }

        if (await RunOccurrenceAsync(tenant, company, schedule, due[^1], cancellationToken).ConfigureAwait(false) is { } ran)
        {
            reports.Add(ran);
        }
    }

    /// <summary>
    /// Records an occurrence that waited for approval as Refused once its approval was rejected, with the rejection
    /// (<c>approval.rejected</c>, argument <c>reason</c>); an approved one recorded itself Succeeded when it ran (spec
    /// policy-engine decision 14).
    /// </summary>
    private async Task ResolveRejectedAsync(TenantId tenant, CompanyId company, string code, ScheduleRunState? last, List<ScheduleRunReport> reports, CancellationToken cancellationToken)
    {
        foreach (var awaiting in last?.Awaiting ?? [])
        {
            var approval = (await _states.GetStateAsync(tenant, Approvals.Stream(company, Approvals.Id(tenant, company, awaiting.PlanId)), cancellationToken).ConfigureAwait(false))?.State as ApprovalState;
            if (approval is not { Status: ApprovalStatus.Rejected })
            {
                continue;
            }

            var reason = KernelJson.Serialize(approval.Reason).Trim('"');
            var error = new TypedError(
                ApprovalErrorCodes.Rejected,
                $"A person rejected the occurrence's plan ({reason}).",
                rule: "rejected-plans-do-not-run",
                args: ErrorArgs.Of(("reason", reason)));
            var id = DerivedIds.For(tenant, "schedule-approval-outcome", company.ToString(), code, Schedules.OccurrenceKey(awaiting.Occurrence));
            var (report, _) = await RecordAloneAsync(tenant, company, code, awaiting.Occurrence, ScheduleRunOutcome.Refused, [error], 1, null, cancellationToken, awaiting.PlanId, id).ConfigureAwait(false);
            if (report is not null)
            {
                reports.Add(report);
            }
        }
    }

    /// <summary>The commit time of the version that last enabled the schedule or changed its recurrence (up to the version listed).</summary>
    private async Task<DateTimeOffset> EnabledSinceAsync(TenantId tenant, StateRow row, CancellationToken cancellationToken)
    {
        var versions = await _history.ReadRecordVersionsAsync(tenant, row.Stream, cancellationToken).ConfigureAwait(false);
        DateTimeOffset? since = null;
        ScheduleState? previous = null;
        foreach (var version in versions.Where(v => v.Version <= row.Version).OrderBy(v => v.Version))
        {
            if (version.State is not ScheduleState state)
            {
                continue;
            }

            if (state.Enabled && (previous is null || !previous.Enabled || previous.Recurrence != state.Recurrence))
            {
                since = version.CommittedAt;
            }

            previous = state;
        }

        // A record without its change log (never expected) runs from now on rather than from the beginning of time.
        return (since ?? _time.GetUtcNow()).ToUniversalTime();
    }

    /// <summary>
    /// The commit time of the company's latest unarchive: the latest version of its archive record that is not archived,
    /// read from the record's versions as <see cref="EnabledSinceAsync"/> reads a schedule's; null when it never was. Read
    /// only for a company that has an archive record, once per tick.
    /// </summary>
    private async Task<DateTimeOffset?> UnarchivedAtAsync(TenantId tenant, CompanyId company, TickArchives archives, CancellationToken cancellationToken)
    {
        if (!archives.HasRecord(company))
        {
            return null;
        }

        if (archives.TryGetUnarchivedAt(company, out var known))
        {
            return known;
        }

        var versions = await _history.ReadRecordVersionsAsync(tenant, CompanyArchive.RecordOf(company), cancellationToken).ConfigureAwait(false);
        var at = versions
            .Where(v => v.State is CompanyArchiveState { Archived: false })
            .OrderByDescending(v => v.Version)
            .Select(v => (DateTimeOffset?)v.CommittedAt.ToUniversalTime())
            .FirstOrDefault();
        archives.SetUnarchivedAt(company, at);
        return at;
    }

    private async Task<ScheduleRunReport?> RunOccurrenceAsync(TenantId tenant, CompanyId company, ScheduleState schedule, DateTimeOffset occurrence, CancellationToken cancellationToken)
    {
        var key = Schedules.OccurrenceKey(occurrence);
        var planId = Schedules.PlanId(tenant, company, schedule.Code, occurrence);
        var commands = new List<Command>();
        var sources = new List<SourceReference> { new(Schedules.SourceKind, $"{schedule.Code}@{key}") };
        CommandContext? context = null;
        for (var i = 0; i < schedule.Steps.Count; i++)
        {
            var step = schedule.Steps[i];
            var field = string.Create(CultureInfo.InvariantCulture, $"steps[{i}]");

            // A schedule saved while its command was public never runs it once the command is internal (spec IC27).
            if (_catalog.CommandType(step.Command) is { } stepType && InternalCommandAttribute.IsOn(stepType))
            {
                return await RefusedAsync(ScheduleHandlers.InternalStep(step.Command, field)).ConfigureAwait(false);
            }

            // Nor one saved before decisions on approvals were kept off schedules (spec policy-engine decision 17, #921).
            if (ScheduleHandlers.ApprovalStep(step.Command, field) is { } approvalStep)
            {
                return await RefusedAsync(approvalStep).ConfigureAwait(false);
            }

            // Nor one saved before its command was declared for a person signed in now (#813), before the principal is
            // authorised: nobody is signed in when a schedule runs, so no approval is asked for it either.
            if (_catalog.PersonOnly(step.Command) is not null)
            {
                return await RefusedAsync(ScheduleHandlers.PersonOnlyStep(step.Command, field)).ConfigureAwait(false);
            }

            if (ScopeRefusal(schedule, step.Command, field) is { } outOfScope)
            {
                return await RefusedAsync(outOfScope).ConfigureAwait(false);
            }

            var decision = await _principals.AuthorizeAsync(tenant, company, schedule.RunAs, schedule.RunAsOnBehalfOf, step.Command, cancellationToken).ConfigureAwait(false);
            if (!decision.Allowed || decision.Context is null)
            {
                return await RefusedAsync(decision.Error ?? new TypedError(AccessErrorCodes.NotPermitted, $"The schedule's principal may not run '{step.Command}'.", field + ".command")).ConfigureAwait(false);
            }

            // Nobody is signed in when a schedule runs (#813): whatever the principal check returns, the run context (and an
            // input's) has no sign-in time, so no step runs as a person signed in now.
            var principal = decision.Context with { SignedInAt = null };
            context ??= principal;
            var stepId = Schedules.StepId(tenant, company, schedule.Code, occurrence, i);
            var type = _catalog.CommandType(step.Command);
            if (type is null)
            {
                return await RefusedAsync(new TypedError(ScheduleErrorCodes.UnknownCommand, $"No installed module has a command named '{step.Command}'.", field + ".command", "command-exists")).ConfigureAwait(false);
            }

            // Without an input nothing gives the members it fills, so the step is held to them like any other.
            _inputs.TryGetValue(step.Command, out var input);
            var (decoded, error) = ScheduleHandlers.Decode(type, step.Arguments, input is null ? FrozenSet<string>.Empty : _catalog.ScheduledInputMembers(type), field + ".arguments");
            if (decoded is null)
            {
                return await RefusedAsync(error!).ConfigureAwait(false);
            }

            var command = decoded with { CommandId = stepId };
            if (input is not null)
            {
                var prepared = await input.PrepareAsync(
                    new ScheduledInputRequest(principal, schedule.Code, i, occurrence, Recurrences.LocalDate(schedule.Recurrence, occurrence), command, _states),
                    cancellationToken).ConfigureAwait(false);
                if (prepared.Errors.Count == 0 && prepared.Command is null && prepared.Skip is { } skip)
                {
                    // Nothing to do this occurrence (docs/specs/planning.md "Changes to other specs", P3): no step runs (a
                    // plan is all or nothing), and the run is recorded Skipped on its own, as Missed is.
                    return (await RecordAloneAsync(tenant, company, schedule.Code, occurrence, ScheduleRunOutcome.Skipped, [skip], 1, null, cancellationToken).ConfigureAwait(false)).Report;
                }

                if (prepared.Errors.Count > 0 || prepared.Command is null)
                {
                    return await RefusedAsync([.. prepared.Errors.DefaultIfEmpty(new TypedError(ScheduleErrorCodes.InvalidArguments, $"The input of '{step.Command}' prepared no command.", field + ".arguments"))]).ConfigureAwait(false);
                }

                var preceding = prepared.Preceding ?? [];
                for (var j = 0; j < preceding.Count; j++)
                {
                    commands.Add(preceding[j] with { CommandId = Schedules.PrecedingStepId(tenant, company, schedule.Code, occurrence, i, j) });
                }

                command = prepared.Command with { CommandId = stepId };
                sources.AddRange(prepared.Sources ?? []);
            }

            commands.Add(command);
        }

        commands.Add(new RecordScheduleRun(Schedules.StepId(tenant, company, schedule.Code, occurrence, schedule.Steps.Count), schedule.Code, occurrence, ScheduleRunOutcome.Succeeded, planId, []));
        // The stored scopes travel with the run, so a schedule the run itself saves (e.g. through a scheduled pack) keeps the ceiling.
        // An occurrence is audited with the reason the schedule was saved with, plus the occurrence (review M3 of #368). A
        // schedule saved without one runs with the occurrence alone, which is no reason for a correction or a setting:
        // a marked step of such a schedule is refused until it is saved again with a reason.
        var runsMarked = schedule.Steps.Any(s => _catalog.CommandType(s.Command) is { } stepType && ReasonRules.IsMarked(stepType));
        var reason = schedule.Reason is { Length: > 0 } saved
            ? $"{saved} (schedule {schedule.Code}, occurrence {key})"
            : runsMarked ? null : $"Schedule {schedule.Code}, occurrence {key}.";
        var runContext = context! with { Scopes = schedule.Scopes, Provenance = new Provenance(reason, sources) };
        var result = await _kernel.ExecuteAsync(runContext, new CommandPlan(planId, commands), cancellationToken).ConfigureAwait(false);
        if (result.Succeeded && !result.Committed && result.Policy?.ApprovalId is not null)
        {
            // The policy sent the plan to a person (spec policy-engine decision 14): recorded once as awaiting approval,
            // so later polls do not decide it again; the approval runs the stored plan, its Succeeded record included.
            return (await RecordAloneAsync(tenant, company, schedule.Code, occurrence, ScheduleRunOutcome.AwaitingApproval, [], 1, null, cancellationToken, planId).ConfigureAwait(false)).Report;
        }

        if (result.Succeeded)
        {
            // A duplicate was run and recorded by another worker (or by this one before a crash).
            return result.Duplicate ? null : new ScheduleRunReport(company, schedule.Code, occurrence, ScheduleRunOutcome.Succeeded, planId, []);
        }

        // Paused while it was prepared (spec X25), or its company archived meanwhile (spec company-archive CA37): nothing
        // commits and nothing is recorded, so no refusal is written into an archived company. A transient answer
        // (kernel.locks-exhausted, period-close decision 18, "as with a conflict") is not stored by the kernel either: the
        // occurrence stays due and the next tick runs it again under the same plan id.
        if (result.IsTransient || result.Errors.Any(e => e.Code is ScheduleErrorCodes.Paused or CompanyArchiveErrorCodes.Archived))
        {
            return null;
        }

        return await RefusedAsync([.. result.Errors]).ConfigureAwait(false);

        async Task<ScheduleRunReport?> RefusedAsync(params TypedError[] errors) =>
            (await RecordAloneAsync(tenant, company, schedule.Code, occurrence, ScheduleRunOutcome.Refused, errors, 1, null, cancellationToken).ConfigureAwait(false)).Report;
    }

    /// <summary>The refusal of a step whose scope the schedule's stored scopes lack (spec X27), or null.</summary>
    private TypedError? ScopeRefusal(ScheduleState schedule, string command, string field)
    {
        if (_access is null)
        {
            return null;
        }

        var scope = _access.RequiredScope(command);
        if (schedule.Scopes is null)
        {
            return new TypedError(
                ScheduleErrorCodes.ScopeNotGranted,
                $"Schedule '{schedule.Code}' was saved without the saver's scopes (before scopes were stored with schedules); save it again (schedule.update or pause and resume) so it runs within your token's scopes.",
                field + ".command",
                scope,
                new SuggestedCommand(ContractNameAttribute.Of(typeof(UpdateSchedule))!, "Save the schedule again with a token that has the scopes its steps need."));
        }

        return scope is not null && schedule.Scopes.Contains(scope, StringComparer.Ordinal)
            ? null
            : new TypedError(
                ScheduleErrorCodes.ScopeNotGranted,
                $"'{command}' needs the scope '{scope}', which the token that saved schedule '{schedule.Code}' was not granted.",
                field + ".command",
                scope,
                new SuggestedCommand(ContractNameAttribute.Of(typeof(UpdateSchedule))!, $"Save the schedule again with a token granted '{scope}'."));
    }

    /// <summary>
    /// Records a refused or missed occurrence on its own, as <see cref="SystemActor"/>, with a derived command id. The
    /// report is null unless this call committed it; <c>Recorded</c> is true when it committed or is a true duplicate (the
    /// same record committed before), false when another record overlapping it was committed first. Throws when the
    /// kernel refuses it for any other reason, so the occurrence stays due and the failure is seen.
    /// </summary>
    private async Task<(ScheduleRunReport? Report, bool Recorded)> RecordAloneAsync(
        TenantId tenant,
        CompanyId company,
        string code,
        DateTimeOffset occurrence,
        ScheduleRunOutcome outcome,
        IReadOnlyList<TypedError> errors,
        int count,
        DateTimeOffset? through,
        CancellationToken cancellationToken,
        Guid? planId = null,
        Guid? commandId = null)
    {
        var record = new RecordScheduleRun(commandId ?? Schedules.RecordId(tenant, company, code, occurrence), code, occurrence, outcome, planId, [.. errors.Select(ScheduleRunError.Of)], count, through);
        var context = new CommandContext(
            tenant,
            company,
            SystemActor,
            Provenance: new Provenance($"Schedule {code}, occurrence {Schedules.OccurrenceKey(occurrence)}.", [new SourceReference(Schedules.SourceKind, $"{code}@{Schedules.OccurrenceKey(occurrence)}")]));
        var result = await _kernel.ExecuteAsync(context, CommandPlan.Of(record), cancellationToken).ConfigureAwait(false);
        if (result.Succeeded)
        {
            return (result.Duplicate ? null : new ScheduleRunReport(company, code, occurrence, outcome, planId, errors), true);
        }

        // Already recorded by another record: in an overlapping range, or under the same id with another range.
        if (result.Errors.All(e => e.Code is ScheduleErrorCodes.OccurrenceAlreadyRecorded or KernelErrorCodes.CommandIdReused))
        {
            return (null, false);
        }

        throw new InvalidOperationException(
            $"Schedule {code}: the {outcome} record of {Schedules.OccurrenceKey(occurrence)} was refused: {string.Join("; ", result.Errors.Select(e => e.Code + " " + e.Message))}");
    }

    /// <summary>The company of a schedule record key (<c>{company}:{code}</c>), or null.</summary>
    private static CompanyId? CompanyOf(StreamId stream)
    {
        var colon = stream.Key.IndexOf(':', StringComparison.Ordinal);
        return colon > 0 && Guid.TryParse(stream.Key.AsSpan(0, colon), out var id) ? new CompanyId(id) : null;
    }
}

/// <summary>One occurrence the runner recorded in a tick.</summary>
/// <param name="Company">The schedule's company.</param>
/// <param name="Code">The schedule code.</param>
/// <param name="Occurrence">The occurrence (UTC); the first skipped one of a Missed record.</param>
/// <param name="Outcome">What happened.</param>
/// <param name="PlanId">The occurrence's plan id, or null when Missed.</param>
/// <param name="Errors">The typed errors of a refused occurrence.</param>
public sealed record ScheduleRunReport(
    CompanyId Company,
    string Code,
    DateTimeOffset Occurrence,
    ScheduleRunOutcome Outcome,
    Guid? PlanId,
    IReadOnlyList<TypedError> Errors);

/// <summary>Some schedules of a tick failed (an exception, not a refusal); <see cref="Reports"/> holds what the others recorded.</summary>
public sealed class ScheduleRunException : AggregateException
{
    /// <summary>Creates the exception.</summary>
    public ScheduleRunException()
    {
        Reports = [];
    }

    /// <summary>Creates the exception with a message.</summary>
    /// <param name="message">The message.</param>
    public ScheduleRunException(string message)
        : base(message)
    {
        Reports = [];
    }

    /// <summary>Creates the exception with a message and a cause.</summary>
    /// <param name="message">The message.</param>
    /// <param name="innerException">The cause.</param>
    public ScheduleRunException(string message, Exception innerException)
        : base(message, innerException)
    {
        Reports = [];
    }

    /// <summary>Creates the exception.</summary>
    /// <param name="reports">What the tick recorded for the schedules that did not fail.</param>
    /// <param name="failures">The failures, one per failed schedule.</param>
    public ScheduleRunException(IReadOnlyList<ScheduleRunReport> reports, IEnumerable<Exception> failures)
        : base("One or more schedules failed; their occurrences stay due.", failures)
    {
        Reports = reports ?? [];
    }

    /// <summary>What the tick recorded for the schedules that did not fail.</summary>
    public IReadOnlyList<ScheduleRunReport> Reports { get; }
}
