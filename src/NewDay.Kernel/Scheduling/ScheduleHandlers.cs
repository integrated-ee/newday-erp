using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;

namespace NewDay.Kernel;

/// <summary>
/// The kernel's handlers of schedules (spec docs/specs/slice-2/currencies.md §1–2): pure functions of the
/// command, the read context and the catalog. A schedule runs as the principal who last saved it, so the
/// saving context's actor (and the person it acts for) is written into the record.
/// </summary>
internal sealed class ScheduleHandlers(ModuleCatalog catalog)
{
    /// <summary>
    /// Options that read a step's arguments into its command type: those every surface reads a command with
    /// (<see cref="KernelJson.InputOptions"/>), but a member of the command itself may be missing, since an <see cref="IScheduledInput"/>
    /// may fill it in; what else must be there is <see cref="Missing"/>'s to say.
    /// </summary>
    private static readonly JsonSerializerOptions ArgumentOptions = CreateArgumentOptions();

    private static readonly string CommandIdMember = JsonNamingPolicy.CamelCase.ConvertName(nameof(Command.CommandId));

    private static string UpdateCommand => ContractNameAttribute.Of(typeof(UpdateSchedule))!;

    private static string CreateCommand => ContractNameAttribute.Of(typeof(CreateSchedule))!;

    /// <summary>
    /// Fills an omitted or blank <see cref="Recurrence.TimeZone"/> of <c>schedule.create</c> with the company's zone
    /// (<see cref="CompanyTime.Zone"/>), so the schedule stores it and keeps it when the company's zone changes later; on
    /// <c>schedule.update</c> with the zone the schedule already has, and the company's only when it has none (spec
    /// company-time-zone Z21–Z25, open question 7). With no zone to take, the recurrence is left as it is and refused
    /// with <see cref="ScheduleErrorCodes.InvalidTimeZone"/>. Pure.
    /// </summary>
    internal sealed class ZoneDefaulter : ICommandDefaulter<CreateSchedule>, ICommandDefaulter<UpdateSchedule>
    {
        public CreateSchedule Default(CreateSchedule command, IReadContext reads)
        {
            ArgumentNullException.ThrowIfNull(command);
            return WithZone(command.Recurrence, null, reads) is { } recurrence ? command with { Recurrence = recurrence } : command;
        }

        public UpdateSchedule Default(UpdateSchedule command, IReadContext reads)
        {
            ArgumentNullException.ThrowIfNull(command);
            ArgumentNullException.ThrowIfNull(reads);
            if (command.Recurrence is null || !string.IsNullOrWhiteSpace(command.Recurrence.TimeZone))
            {
                return command;
            }

            var stored = string.IsNullOrWhiteSpace(command.Code) || reads.Context.Company.Value == Guid.Empty
                ? null
                : reads.Get<ScheduleState>(Schedules.Record(reads.Context.Company, command.Code))?.Recurrence.TimeZone;
            return WithZone(command.Recurrence, stored, reads) is { } recurrence ? command with { Recurrence = recurrence } : command;
        }

        /// <summary>
        /// The recurrence with <paramref name="stored"/> (the schedule's own zone), else with the company's zone; null to
        /// leave the command as it is.
        /// </summary>
        private static Recurrence? WithZone(Recurrence? recurrence, string? stored, IReadContext reads)
        {
            ArgumentNullException.ThrowIfNull(reads);
            if (recurrence is null || !string.IsNullOrWhiteSpace(recurrence.TimeZone))
            {
                return null;
            }

            if (!string.IsNullOrWhiteSpace(stored))
            {
                return recurrence with { TimeZone = stored };
            }

            if (reads.Context.Company.Value == Guid.Empty)
            {
                return null;
            }

            return reads.Provide(CompanyTime.Zone, new CompanyTimeZoneRequest(reads.Context.Company)) is { } zone
                ? recurrence with { TimeZone = zone }
                : null;
        }
    }

    /// <summary>The run stream's fold.</summary>
    /// <remarks>
    /// The last occurrence of a Missed record is its <c>Through</c>: every occurrence up to it is accounted for. The plans
    /// of occurrences awaiting approval are remembered (the most recent <see cref="MaxAwaiting"/>), so their approved run
    /// is accepted later (spec policy-engine decision 14).
    /// </remarks>
    public static ScheduleRunState? ApplyRun(ScheduleRunState? state, Event e)
    {
        if (e is not ScheduleRunRecorded r)
        {
            return state;
        }

        IReadOnlyList<AwaitingRun> awaiting = state?.Awaiting ?? [];
        if (r.Outcome == ScheduleRunOutcome.AwaitingApproval && r.PlanId is { } waiting)
        {
            awaiting = [.. awaiting.Append(new AwaitingRun(waiting, r.Occurrence)).TakeLast(MaxAwaiting)];
        }
        else if (r.PlanId is { } resolved && awaiting.Any(a => a.PlanId == resolved))
        {
            // An awaiting occurrence resolved: approved and run, or rejected. A later occurrence may be recorded since.
            awaiting = [.. awaiting.Where(a => a.PlanId != resolved)];
            if (state is not null && r.Occurrence < state.LastOccurrence)
            {
                // Late-resolved: changes neither the streak nor the stamp (spec currencies §8 decision 6).
                return state with { Recorded = state.Recorded + 1, Awaiting = Awaiting(awaiting) };
            }
        }

        return new ScheduleRunState(r.Code, r.Through ?? r.Occurrence, r.Outcome, r.PlanId, r.Errors, (state?.Recorded ?? 0) + 1, Awaiting(awaiting), r.ScheduleVersion, RefusedSince(state, r));
    }

    /// <summary>
    /// The first refused occurrence of the open streak after <paramref name="r"/> (spec currencies §8 decision 6). A
    /// refusal continues the streak only when its stamp equals the stamp of the streak's refusals; a Missed record keeps
    /// it at that stamp, and with another stamp (the schedule was saved since) ends it. A rejected approval, Succeeded,
    /// Skipped and AwaitingApproval end it. A record stored before #740 has no stamp and opens no streak, so a replay folds
    /// the state the old kernel stored (decision 2); its queue item is created at its occurrence.
    /// </summary>
    private static DateTimeOffset? RefusedSince(ScheduleRunState? state, ScheduleRunRecorded r) => r.Outcome switch
    {
        _ when r.ScheduleVersion is null => null,
        ScheduleRunOutcome.Refused when IsRejection(r.Errors) => null,
        ScheduleRunOutcome.Refused => state is { RefusedSince: { } since } && state.LastScheduleVersion == r.ScheduleVersion ? since : r.Occurrence,
        ScheduleRunOutcome.Missed => state is { RefusedSince: { } kept } && state.LastScheduleVersion == r.ScheduleVersion ? kept : null,
        _ => null,
    };

    /// <summary>True when a Refused record is a rejected approval: a person decided, so it opens no queue item (decision 5).</summary>
    internal static bool IsRejection(IReadOnlyList<ScheduleRunError> errors) =>
        errors.Count > 0 && errors[0].Code == ApprovalErrorCodes.Rejected;

    /// <summary>The most awaiting plans a run stream remembers.</summary>
    private const int MaxAwaiting = 100;

    private static AwaitingRun[]? Awaiting(IEnumerable<AwaitingRun> runs) => runs.ToArray() is { Length: > 0 } list ? list : null;

    /// <summary>The saver's scopes as a schedule stores them: sorted ordinally, without duplicates; null without a token.</summary>
    internal static IReadOnlyList<string>? ScopesOf(CommandContext context) =>
        context.Scopes is null ? null : [.. context.Scopes.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];

    /// <summary>
    /// Reads a step's arguments as its command, as strictly as REST and MCP read a command (X93): the command (with an empty
    /// command id) or the problem, with fields under <paramref name="field"/> (<c>steps[i].arguments</c>). It is asked when the
    /// schedule is saved, and again when the step is due, for a schedule saved earlier. A run keeps no message, so the args name
    /// the command and the members to correct.
    /// </summary>
    /// <param name="commandType">The command type.</param>
    /// <param name="arguments">The arguments.</param>
    /// <param name="filled">
    /// The members the step's scheduled input gives (<see cref="ModuleCatalog.ScheduledInputMembers"/>), so the arguments need not; none
    /// when no input is there to give them.
    /// </param>
    /// <param name="field">The JSON path of the arguments.</param>
    internal static (Command? Command, TypedError? Error) Decode(Type commandType, JsonElement arguments, IReadOnlySet<string> filled, string field)
    {
        var name = ContractNameAttribute.Of(commandType);
        if (arguments.ValueKind != JsonValueKind.Object)
        {
            return Invalid("The arguments must be a JSON object of the command's fields.");
        }

        if (Missing(commandType, arguments, filled) is { Length: > 0 } missing)
        {
            var members = string.Join(", ", missing);
            return (null, new TypedError(
                ScheduleErrorCodes.StepInvalid,
                $"The arguments of '{name}' miss {members}: a scheduled command needs every member it requires, except those its scheduled input fills.",
                field,
                "arguments-complete",
                args: ErrorArgs.Of(("command", name), ("members", members))));
        }

        if (arguments.EnumerateObject().Select(m => m.Name).FirstOrDefault(m => string.Equals(m, CommandIdMember, StringComparison.OrdinalIgnoreCase)) is { } id)
        {
            return Invalid("Leave out commandId: the scheduler derives one for every occurrence.", id);
        }

        // The arguments may name one that the scheduled input gives (spec contracts C60). What they say of it is not read.
        if (ServerFilledMembers.NamedIn(commandType, arguments, filled) is { } serverFilled)
        {
            return Invalid($"{serverFilled} is filled by the server; leave it out.", serverFilled, ServerFilledAttribute.Rule);
        }

        try
        {
            arguments = WithoutServerFilled(commandType, arguments);
            if (arguments.Deserialize(commandType, ArgumentOptions) is not Command command)
            {
                return Invalid("The arguments do not read as the command.");
            }

            return CommandInputChecks.TooPrecise(commandType, arguments).Cast<(string Path, int Scale)?>().FirstOrDefault() is { } number
                ? Invalid(CommandInputChecks.TooManyDecimals(number.Path, number.Scale), number.Path, CommandInputChecks.ScaleRule)
                : (command, null);
        }
        catch (JsonException e)
        {
            // An unknown member that the command does have is written in another casing.
            var member = CommandInputChecks.MemberOf(e);
            return CommandInputChecks.IsUnknownMember(e) && CommandInputChecks.NameOf(commandType, member!) is { } expected && IsFree(member!)
                ? Invalid($"'{member}' of '{name}' must be written '{expected}': a member's name matches exactly.", member, expected: expected)
                : Invalid($"The arguments do not read as the command: {e.Message}", member);
        }
        catch (Exception e) when (e is NotSupportedException or InvalidOperationException or ArgumentException or FormatException)
        {
            return Invalid($"The arguments do not read as the command: {e.Message}");
        }

        // Whether the right name can be written instead: it is not there too, and it is not one that only the server fills.
        bool IsFree(string member) =>
            !ServerFilledMembers.Of(commandType).Any(m => string.Equals(m.JsonName, member, StringComparison.OrdinalIgnoreCase))
            && TypedJson.Walk(commandType, arguments, KernelJson.InputOptions).Count(v => string.Equals(v.Path, member, StringComparison.OrdinalIgnoreCase)) == 1;

        // A name that is not the contract's is in the field alone: a run stores the args.
        (Command?, TypedError?) Invalid(string message, string? member = null, string rule = "arguments-read-as-command", string? expected = null) =>
            (null, new TypedError(
                ScheduleErrorCodes.InvalidArguments,
                message,
                member is null ? field : member.StartsWith('[') ? field + member : field + "." + member,
                rule,
                args: ErrorArgs.Of(("command", name), ("member", member is not null && CommandInputChecks.NameOf(commandType, member) is not null ? member : null), ("expected", expected))));
    }

    /// <summary>The arguments without the members only the server fills: what a step says of one never reaches the command, whatever its scheduled input does.</summary>
    private static JsonElement WithoutServerFilled(Type commandType, JsonElement arguments)
    {
        if (ServerFilledMembers.NamedIn(commandType, arguments) is null)
        {
            return arguments;
        }

        var own = JsonObject.Create(arguments)!;
        foreach (var member in ServerFilledMembers.Of(commandType))
        {
            own.Remove(member.JsonName);
        }

        return JsonSerializer.SerializeToElement(own);
    }

    /// <summary>
    /// The members the command requires, as over REST and MCP, that the arguments do not give: left out, or null where the member
    /// takes none. The scheduler derives the command id, and <paramref name="filled"/> is what the scheduled input fills.
    /// </summary>
    private static string[] Missing(Type commandType, JsonElement arguments, IReadOnlySet<string> filled) =>
        [.. KernelJson.InputOptions.GetTypeInfo(commandType).Properties
            .Where(p => p.IsRequired && p.Name != CommandIdMember && !filled.Contains(p.Name) && !filled.Contains(p.AssociatedParameter?.Name ?? p.Name))
            .Where(p => !arguments.EnumerateObject().Any(a =>
                string.Equals(a.Name, p.Name, StringComparison.OrdinalIgnoreCase) && (p.IsSetNullable || a.Value.ValueKind != JsonValueKind.Null)))
            .Select(p => p.Name)];

    public Decision Create(CreateSchedule c, IReadContext reads)
    {
        var errors = Validate(c.Code, c.Name, c.Steps, c.Recurrence);
        if (ReasonError(c.Reason) is { } invalidReason)
        {
            errors = [.. errors, invalidReason];
        }

        if (errors.Count > 0)
        {
            return Decision.Refuse(errors);
        }

        var record = Schedules.Record(reads.Context.Company, c.Code);
        return reads.Get<ScheduleState>(record) is not null
            ? Decision.Refuse(new TypedError(ScheduleErrorCodes.Duplicate, $"Schedule '{c.Code}' already exists.", "code", "schedule-code-unique",
                new SuggestedCommand(UpdateCommand, $"Change schedule '{c.Code}' instead.")))
            : Decision.Save(record, new ScheduleState(c.Code, c.Name, [.. c.Steps], c.Recurrence, c.Enabled, reads.Context.Actor, reads.Context.OnBehalfOf, ScopesOf(reads.Context), ReasonOf(c.Reason)));
    }

    public Decision Update(UpdateSchedule c, IReadContext reads)
    {
        var errors = Validate(c.Code, c.Name, c.Steps, c.Recurrence);
        if (ReasonError(c.Reason) is { } invalidReason)
        {
            errors = [.. errors, invalidReason];
        }

        if (errors.Count > 0)
        {
            return Decision.Refuse(errors);
        }

        return Change(c.Code, reads, (record, state) =>
            Decision.Save(record, state with
            {
                Name = c.Name,
                Steps = [.. c.Steps],
                Recurrence = c.Recurrence,
                RunAs = reads.Context.Actor,
                RunAsOnBehalfOf = reads.Context.OnBehalfOf,
                Scopes = ScopesOf(reads.Context),
                Reason = ReasonOf(c.Reason),
            }));
    }

    /// <summary>The reason a schedule keeps: normalized as a command's reason, null when it is none.</summary>
    private static string? ReasonOf(string? reason) => ReasonRules.Normalize(reason);

    /// <summary>The refusal of a schedule reason the rules of <c>provenance.reason</c> do not take, or null.</summary>
    private static TypedError? ReasonError(string? reason) =>
        ReasonRules.Normalize(reason) is { } text && ReasonRules.TextProblem(text) is { } problem
            ? new TypedError(ScheduleErrorCodes.ReasonInvalid, problem.Message, "reason", problem.Rule)
            : null;

    public static Decision Pause(PauseSchedule c, IReadContext reads) =>
        Change(c.Code, reads, (record, state) => state.Enabled ? Decision.Save(record, state with { Enabled = false }) : Decision.None);

    /// <summary>
    /// Resumes a paused schedule as the resumer. A schedule saved before one of its commands was declared
    /// <see cref="RequiresSignedInPersonAttribute"/> is refused (#813): resuming it would make it run that command as the
    /// resumer with nobody signed in.
    /// </summary>
    public Decision Resume(ResumeSchedule c, IReadContext reads) =>
        Change(c.Code, reads, (record, state) =>
        {
            if (state.Enabled)
            {
                return Decision.None;
            }

            var byPerson = state.Steps
                .Select((step, i) => PersonProblem(step?.Command, string.Create(CultureInfo.InvariantCulture, $"steps[{i}]")))
                .OfType<TypedError>()
                .ToArray();
            return byPerson.Length > 0
                ? Decision.Refuse(byPerson)
                : Decision.Save(record, state with { Enabled = true, RunAs = reads.Context.Actor, RunAsOnBehalfOf = reads.Context.OnBehalfOf, Scopes = ScopesOf(reads.Context) });
        });

    public static Decision RecordRun(RecordScheduleRun c, IReadContext reads)
    {
        // The scheduler writes no run into an archived company (spec company-archive CA37a), whatever the timing between its
        // tick and the archive: the archive record is a value read, so an archive committed meanwhile reruns this.
        if (CompanyArchive.IsArchived(reads, reads.Context.Company))
        {
            return Decision.None;
        }

        // Only codes are stored (spec currencies §8 decision 1): a record whose error carries a message or a suggestion is
        // refused, so a later change cannot store messages again by mistake.
        var errors = c.Errors ?? [];
        var textual = errors
            .Select((e, i) => (Error: e, Index: i))
            .Where(x => x.Error.Message is not null || x.Error.Suggestion is not null)
            .Select(x => new TypedError(
                ScheduleErrorCodes.ErrorNotStoredAsCode,
                "A run record may hold only error codes, not messages.",
                string.Create(CultureInfo.InvariantCulture, $"errors[{x.Index}]"),
                "errors-stored-as-codes"))
            .ToArray();
        if (textual.Length > 0)
        {
            return Decision.Refuse(textual);
        }

        // Once a run waits for an approval, nobody needs a right to the last step of that approval's plan
        // (ScheduleRunner.LastStepNeedsNoRightAsync), so only a plan with the scheduler's actor writes that it waits (spec
        // policy-engine decision 19).
        if (c.Outcome == ScheduleRunOutcome.AwaitingApproval && reads.Context.Actor != ScheduleRunner.SystemActor)
        {
            return Decision.Refuse(new TypedError(
                KernelErrorCodes.InvalidPlan,
                "Only a plan with the scheduler's actor records that an occurrence waits for approval.",
                "outcome",
                "kernel-internal-command"));
        }

        // The version of the schedule record is stamped on the record; the read is recorded, so a save that races with it
        // conflicts and the record is decided again (spec currencies §8 decision 5).
        var (schedule, scheduleVersion) = Schedules.IsValidCode(c.Code)
            ? reads.GetWithVersion<ScheduleState>(Schedules.Record(reads.Context.Company, c.Code))
            : (null, 0);
        if (schedule is null)
        {
            return Decision.Refuse(NotFound(c.Code));
        }

        // A run prepared before a pause and committed after it aborts with its whole plan (spec X25).
        if (c.Outcome == ScheduleRunOutcome.Succeeded && !schedule.Enabled)
        {
            return Decision.Refuse(new TypedError(
                ScheduleErrorCodes.Paused,
                $"Schedule '{c.Code}' was paused while its occurrence was being prepared; the run is not committed.",
                "code",
                "paused-schedules-do-not-run",
                new SuggestedCommand(ContractNameAttribute.Of(typeof(ResumeSchedule))!, "Resume the schedule; its next occurrence then runs.")));
        }

        var occurrence = c.Occurrence.ToUniversalTime();
        var through = c.Outcome == ScheduleRunOutcome.Missed ? (c.Through ?? c.Occurrence).ToUniversalTime() : (DateTimeOffset?)null;
        var count = c.Outcome == ScheduleRunOutcome.Missed ? c.Count : 1;
        if (through < occurrence || count < 1)
        {
            return Decision.Refuse(new TypedError(
                ScheduleErrorCodes.InvalidArguments,
                "A Missed record covers at least one occurrence, from its occurrence through a later or equal one.",
                "through",
                "missed-range-valid"));
        }

        var runs = Schedules.Runs(reads.Context.Company, c.Code);
        var last = reads.Get<ScheduleRunState>(runs);
        // An occurrence that waited for approval is resolved (spec policy-engine decision 14): approved, its stored
        // Succeeded record runs; rejected, the scheduler records it Refused. Later occurrences may be recorded since.
        var resolves = c.Outcome is ScheduleRunOutcome.Succeeded or ScheduleRunOutcome.Refused
            && c.PlanId is { } planId
            && Waits(last, planId, occurrence);
        if (last is not null && occurrence <= last.LastOccurrence && !resolves)
        {
            return Decision.Refuse(new TypedError(
                ScheduleErrorCodes.OccurrenceAlreadyRecorded,
                $"Schedule '{c.Code}' has recorded occurrences up to {Schedules.OccurrenceKey(last.LastOccurrence)}; {Schedules.OccurrenceKey(occurrence)} is not after it.",
                "occurrence",
                "occurrences-recorded-once-in-order"));
        }

        return Decision.Emit(runs, new ScheduleRunRecorded(c.Code, occurrence, c.Outcome, c.PlanId, [.. errors], count, through, scheduleVersion));
    }

    /// <summary>Whether the schedule's runs say that this occurrence waits for the approval of this plan.</summary>
    internal static bool Waits(ScheduleRunState? runs, Guid planId, DateTimeOffset occurrence) =>
        runs?.Awaiting?.Any(a => a.PlanId == planId && a.Occurrence == occurrence) == true;

    /// <summary>Refuses <c>record.restore-version</c> of a schedule: restoring would make it run as whoever saved the old version.</summary>
    public static Decision RefuseRestore() => Decision.Refuse(new TypedError(
        ScheduleErrorCodes.RestoreNotSupported,
        "A schedule cannot be set back to an earlier version: it would run as whoever saved that version. Change it with schedule.update; it then runs as you.",
        "record",
        "schedule-runs-as-last-saver",
        new SuggestedCommand(UpdateCommand, "Change the schedule to what the earlier version had.")));

    private static Decision Change(string code, IReadContext reads, Func<StreamId, ScheduleState, Decision> change)
    {
        if (!Schedules.IsValidCode(code))
        {
            return Decision.Refuse(NotFound(code));
        }

        var record = Schedules.Record(reads.Context.Company, code);
        return reads.Get<ScheduleState>(record) is { } state ? change(record, state) : Decision.Refuse(NotFound(code));
    }

    private static TypedError NotFound(string? code) => new(
        ScheduleErrorCodes.NotFound,
        $"No schedule has the code '{code}'.",
        "code",
        "schedule-exists",
        new SuggestedCommand(CreateCommand, $"Create schedule '{code}' first."));

    private List<TypedError> Validate(string? code, string? name, IReadOnlyList<ScheduledStep>? steps, Recurrence? recurrence)
    {
        var errors = new List<TypedError>();
        if (!Schedules.IsValidCode(code))
        {
            errors.Add(new TypedError(
                ScheduleErrorCodes.CodeInvalid,
                $"'{code}' is not a schedule code: lowercase letters, digits and hyphens, starting with a letter or digit, at most 50 characters.",
                "code",
                "schedule-code-format"));
        }

        if (string.IsNullOrWhiteSpace(name))
        {
            errors.Add(new TypedError(ScheduleErrorCodes.NameRequired, "The schedule needs a name.", "name", "name-required"));
        }

        if (steps is null || steps.Count == 0)
        {
            errors.Add(new TypedError(ScheduleErrorCodes.NoSteps, "A schedule runs at least one command.", "steps", "steps-required"));
        }
        else
        {
            for (var i = 0; i < steps.Count; i++)
            {
                if (CheckStep(steps[i], string.Create(CultureInfo.InvariantCulture, $"steps[{i}]")) is { } problem)
                {
                    errors.Add(problem);
                }
            }
        }

        errors.AddRange(Recurrences.Validate(recurrence!));
        return errors;
    }

    private TypedError? CheckStep(ScheduledStep? step, string field)
    {
        var name = step?.Command;
        var type = string.IsNullOrEmpty(name) ? null : catalog.CommandType(name);
        if (step is null || type is null)
        {
            return new TypedError(ScheduleErrorCodes.UnknownCommand, $"No installed module has a command named '{name}'.", field + ".command", "command-exists");
        }

        if (InternalCommandAttribute.IsOn(type))
        {
            return InternalStep(step.Command, field);
        }

        if (PersonProblem(step.Command, field) is { } byPerson)
        {
            return byPerson;
        }

        if (!IsSchedulable(type, step.Command))
        {
            return new TypedError(
                ScheduleErrorCodes.CommandNotSchedulable,
                $"'{step.Command}' cannot run on a schedule: only commands on the contract surfaces can, and not the schedule commands or company creation.",
                field + ".command",
                "command-schedulable");
        }

        return Decode(type, step.Arguments, catalog.ScheduledInputMembers(type), field + ".arguments").Error;
    }

    /// <summary>
    /// The refusal of a step whose command only the platform runs (spec internal-commands IC26, IC27): a schedule runs
    /// as a person or an agent, so it never runs an internal command, whatever scope covers it.
    /// </summary>
    internal static TypedError InternalStep(string command, string field) =>
        new(
            ScheduleErrorCodes.CommandNotSchedulable,
            $"'{command}' cannot run on a schedule: only the platform runs it.",
            field + ".command",
            "internal-command");

    /// <summary>
    /// The refusal of a step whose command only a person signed in now may run (<see cref="RequiresSignedInPersonAttribute"/>,
    /// #813): nobody is signed in when a schedule runs, so it never runs such a command, whoever saved it. Code
    /// <see cref="ScheduleErrorCodes.CommandNotSchedulable"/>, field <c>steps[i].command</c>, rule
    /// <see cref="RequiresSignedInPersonAttribute.DefaultRule"/>.
    /// </summary>
    internal static TypedError PersonOnlyStep(string command, string field) =>
        new(
            ScheduleErrorCodes.CommandNotSchedulable,
            $"'{command}' cannot run on a schedule: only a person who is signed in can run it, and nobody is signed in when a schedule runs.",
            field + ".command",
            RequiresSignedInPersonAttribute.DefaultRule);

    /// <summary>
    /// The refusal of a step that decides on an approval (<c>approval.approve</c>, <c>approval.reject</c>), else null: that is
    /// a person's decision at that moment, checked against what they may do then, so a schedule never makes it, whoever saved
    /// it (spec policy-engine decision 17, #921). Code <see cref="ScheduleErrorCodes.CommandNotSchedulable"/>, field
    /// <c>steps[i].command</c>, rule <c>approval-by-person</c>.
    /// </summary>
    internal static TypedError? ApprovalStep(string? command, string field) =>
        command is not null && (command == ContractNameAttribute.Of(typeof(ApproveApproval)) || command == ContractNameAttribute.Of(typeof(RejectApproval)))
            ? new(
                ScheduleErrorCodes.CommandNotSchedulable,
                $"'{command}' cannot run on a schedule: a person decides on an approval at that moment.",
                field + ".command",
                "approval-by-person")
            : null;

    /// <summary>
    /// The refusal of a step that only a person may run then and there: a decision on an approval, or a command declared
    /// <see cref="RequiresSignedInPersonAttribute"/>; else null.
    /// </summary>
    private TypedError? PersonProblem(string? command, string field) =>
        ApprovalStep(command, field)
        ?? (command is not null && catalog.PersonOnly(command) is not null ? PersonOnlyStep(command, field) : null);

    private bool IsSchedulable(Type type, string name) =>
        catalog.IsSurfaced(type)
        && !name.StartsWith(Schedules.Category + ".", StringComparison.Ordinal)
        && !typeof(ICreatesCompany).IsAssignableFrom(type);

    private static JsonSerializerOptions CreateArgumentOptions()
    {
        var options = new JsonSerializerOptions(KernelJson.InputOptions);
        options.TypeInfoResolver = options.TypeInfoResolver!.WithAddedModifier(static info =>
        {
            foreach (var member in typeof(Command).IsAssignableFrom(info.Type) ? info.Properties : [])
            {
                member.IsRequired = false;
            }
        });
        options.MakeReadOnly();
        return options;
    }
}
