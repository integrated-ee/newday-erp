using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NewDay.Kernel;

namespace NewDay.Contracts;

/// <summary>What a surface returns: an HTTP status and a body (<see cref="CommandResult"/> or <see cref="ErrorResponse"/>).</summary>
/// <param name="Status">The HTTP status.</param>
/// <param name="Body">The body.</param>
internal sealed record GatewayOutcome(int Status, object Body)
{
    internal bool IsError => Status != HttpStatus.Ok;

    internal static GatewayOutcome Refused(int status, params TypedError[] errors) => new(status, new ErrorResponse(errors));
}

/// <summary>HTTP status codes the surfaces use.</summary>
internal static class HttpStatus
{
    internal const int Ok = 200;
    internal const int BadRequest = 400;
    internal const int Unauthorized = 401;
    internal const int Forbidden = 403;
    internal const int NotFound = 404;
    internal const int UnsupportedMediaType = 415;
    internal const int Unprocessable = 422;
    internal const int Unavailable = 503;
}

/// <summary>
/// The one path from caller input to the kernel, shared by REST and MCP so both surfaces apply the
/// same checks in the same order: command name, access policy, payload, kernel. The caller is
/// resolved by the surface (it answers 401 its own way). Simulate and execute differ only in the
/// kernel call (design rule 3).
/// </summary>
internal static partial class CommandGateway
{
    /// <summary>Simulates or executes one command given as JSON; <paramref name="input"/> is null when the body was not JSON.</summary>
    internal static async Task<GatewayOutcome> RunCommandAsync(
        IServiceProvider services, Caller caller, string name, JsonElement? input, ExecutionMode mode, CancellationToken cancellationToken)
    {
        // Demo data on a server that takes none: refused before any other check (docs/specs/demo-data.md 1.3, DD5).
        if (DemoSources.Refusal(services, input) is { } demo)
        {
            return GatewayOutcome.Refused(HttpStatus.Forbidden, demo);
        }

        var contracts = await ContractsForAsync(services, caller, cancellationToken).ConfigureAwait(false);
        if (contracts.FindCommand(name) is not { } contract)
        {
            // A command of a feature the tenant has not turned on: refused before its payload is read (spec feature-flags FF31).
            return HiddenByFeature(services, name, field: null) is { } hidden
                ? GatewayOutcome.Refused(HttpStatus.Forbidden, hidden)
                : GatewayOutcome.Refused(HttpStatus.NotFound, UnknownCommand(name, field: null));
        }

        if (services.GetRequiredService<ICommandAccessPolicy>().Check(caller, contract) is { } denied)
        {
            return GatewayOutcome.Refused(AccessRefusalStatus([denied]), denied);
        }

        if (input is null)
        {
            return GatewayOutcome.Refused(HttpStatus.BadRequest, Invalid("The body is not valid JSON.", null, "json"));
        }

        // The reserved envelope member travels in the context, never in the command (spec provenance-and-activity-log PV4).
        var (commandInput, envelope) = ProvenanceEnvelope.Split(input.Value);
        var read = CommandReader.Read(contract, commandInput);
        if (!read.Succeeded)
        {
            return new GatewayOutcome(HttpStatus.BadRequest, new ErrorResponse(read.Errors));
        }

        var (provenance, invalidProvenance) = await ProvenanceAsync(services, caller, contracts, envelope, CommandPlan.Of(read.Command!), cancellationToken).ConfigureAwait(false);
        if (invalidProvenance.Length > 0)
        {
            return GatewayOutcome.Refused(ProvenanceStatus(invalidProvenance), invalidProvenance);
        }

        if (IsReserved(read.Command!.CommandId))
        {
            return GatewayOutcome.Refused(HttpStatus.BadRequest, Reserved("commandId"));
        }

        if (await ApproverCeilingAsync(services, caller, contracts, [read.Command!], cancellationToken).ConfigureAwait(false) is { } ceiling)
        {
            return ceiling;
        }

        return await RunAsync(services, caller, CommandPlan.Of(read.Command!), mode, provenance, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Simulates or executes a plan given as JSON (a <see cref="PlanRequest"/>).</summary>
    internal static async Task<GatewayOutcome> RunPlanAsync(
        IServiceProvider services, Caller caller, JsonElement body, ExecutionMode mode, CancellationToken cancellationToken)
    {
        // Demo data on a server that takes none: refused before any other check (docs/specs/demo-data.md 1.3, DD5, DD76).
        if (DemoSources.Refusal(services, body) is { } demo)
        {
            return GatewayOutcome.Refused(HttpStatus.Forbidden, demo);
        }

        PlanRequest? request;
        try
        {
            request = body.Deserialize<PlanRequest>(ContractJson.Options);
        }
        catch (JsonException e)
        {
            return GatewayOutcome.Refused(HttpStatus.BadRequest, Invalid($"The plan does not match the PlanRequest schema: {e.Message}", FieldOf(e.Path), "schema"));
        }

        if (request is null || request.Steps is null || request.Steps.Count == 0)
        {
            return GatewayOutcome.Refused(HttpStatus.BadRequest, Invalid("A plan needs at least one step.", "steps", "plan-not-empty"));
        }

        if (request.PlanId == Guid.Empty)
        {
            return GatewayOutcome.Refused(HttpStatus.BadRequest, Invalid("planId must be a new UUID, or null to use the first command's id.", "planId", "plan-id-required"));
        }

        if (request.PlanId is { } planId && IsReserved(planId))
        {
            return GatewayOutcome.Refused(HttpStatus.BadRequest, Reserved("planId"));
        }

        var contracts = await ContractsForAsync(services, caller, cancellationToken).ConfigureAwait(false);
        var policy = services.GetRequiredService<ICommandAccessPolicy>();
        var denied = new List<TypedError>();
        var invalid = new List<TypedError>();
        var commands = new List<Command>();
        for (var i = 0; i < request.Steps.Count; i++)
        {
            var step = request.Steps[i];
            var at = string.Create(CultureInfo.InvariantCulture, $"steps[{i}]");
            if (step is null)
            {
                invalid.Add(Invalid("A plan step must be an object with a command and an input.", at, "schema"));
                continue;
            }

            if (contracts.FindCommand(step.Command) is not { } contract)
            {
                if (HiddenByFeature(services, step.Command, at + ".command") is { } hidden)
                {
                    denied.Add(hidden);
                }
                else
                {
                    invalid.Add(UnknownCommand(step.Command, at + ".command"));
                }

                continue;
            }

            if (policy.Check(caller, contract) is { } refusal)
            {
                denied.Add(refusal.Field is null
                    ? new TypedError(refusal.Code, refusal.Message, at + ".command", refusal.Rule, refusal.Suggestion)
                    : refusal);
                continue;
            }

            var read = CommandReader.Read(contract, step.Input, at + ".input");
            if (read.Succeeded && IsReserved(read.Command!.CommandId))
            {
                invalid.Add(Reserved(at + ".input.commandId"));
            }
            else if (read.Succeeded)
            {
                commands.Add(read.Command!);
            }
            else
            {
                invalid.AddRange(read.Errors);
            }
        }

        // A caller learns nothing about the payload of a command it may not use.
        if (denied.Count > 0)
        {
            return GatewayOutcome.Refused(AccessRefusalStatus(denied), [.. denied]);
        }

        if (invalid.Count > 0)
        {
            return GatewayOutcome.Refused(HttpStatus.BadRequest, [.. invalid]);
        }

        if (commands.Select(c => c.CommandId).Distinct().Count() != commands.Count)
        {
            return GatewayOutcome.Refused(HttpStatus.BadRequest, Invalid("Every command in a plan needs its own commandId.", "steps", "command-ids-unique"));
        }

        if (await ApproverCeilingAsync(services, caller, contracts, commands, cancellationToken).ConfigureAwait(false) is { } ceiling)
        {
            return ceiling;
        }

        // One provenance covers the plan (spec provenance-and-activity-log PV6); a step's own is refused by its reader.
        var plan = new CommandPlan(request.PlanId ?? commands[0].CommandId, commands);
        var (provenance, invalidProvenance) = await ProvenanceAsync(services, caller, contracts, request.Provenance, plan, cancellationToken).ConfigureAwait(false);
        if (invalidProvenance.Length > 0)
        {
            return GatewayOutcome.Refused(ProvenanceStatus(invalidProvenance), invalidProvenance);
        }

        return await RunAsync(services, caller, plan, mode, provenance, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// The caller's tenant's contracts, the same set tools/list shows: the static ones through the tenant overlay, then
    /// the tenant's view by its preview features and ring (spec feature-flags §4), read from the tenant's records on
    /// every request.
    /// </summary>
    internal static async ValueTask<ContractSet> ContractsForAsync(IServiceProvider services, Caller caller, CancellationToken cancellationToken)
    {
        var contracts = await services.GetRequiredService<ITenantContractOverlay>()
            .ApplyAsync(caller, services.GetRequiredService<ContractSet>(), cancellationToken).ConfigureAwait(false);
        var (enabled, ring) = await TenantFeaturesAsync(services, caller.Context.Tenant, cancellationToken).ConfigureAwait(false);
        return contracts.ForTenant(enabled, ring);
    }

    /// <summary>
    /// The tenant's enabled features and release ring, read from its committed records (no cache). A server whose kernel
    /// cannot read state has nothing enabled, so a flagged command stays hidden (fails closed).
    /// </summary>
    private static async Task<(IReadOnlyList<string> Enabled, ReleaseRing Ring)> TenantFeaturesAsync(IServiceProvider services, TenantId tenant, CancellationToken cancellationToken)
    {
        if ((services.GetService<IStateStore>() ?? services.GetService<IKernel>() as IStateStore) is not { } state)
        {
            return ([], ReleaseRing.General);
        }

        var features = await state.GetStateAsync(tenant, FeatureFlags.RecordOf(tenant), cancellationToken).ConfigureAwait(false);
        var ring = await state.GetStateAsync(tenant, FeatureFlags.RingRecordOf(tenant), cancellationToken).ConfigureAwait(false);
        return (
            (features?.State as FeatureSetState)?.Enabled ?? [],
            (ring?.State as ReleaseRingState)?.Ring ?? ReleaseRing.General);
    }

    /// <summary>The refusal of a command the static contracts have but the tenant's view hides by its feature; null otherwise.</summary>
    private static TypedError? HiddenByFeature(IServiceProvider services, string? name, string? field) =>
        name is not null && services.GetRequiredService<ContractSet>().FindCommand(name) is { Feature: { } feature } contract
            ? FeatureFlags.NotEnabledError(feature, contract.Name, field)
            : null;

    /// <summary>
    /// The caller's provenance envelope read and checked (shape, reason, sources and that each source exists in the
    /// caller's company, spec provenance-and-activity-log section 1), or its refusal. Never vouched: only in-process code
    /// vouches for its sources.
    /// </summary>
    /// <remarks>
    /// Sources are records of the company the plan works in, checked in the caller's company: a plan that creates a
    /// company (its context moves to the new one) or a call without a company names none (review of #368).
    /// </remarks>
    /// <summary>The status of a refused envelope: 403 for a demo source where the server takes none, 503 when nothing can be read, else 400.</summary>
    private static int ProvenanceStatus(TypedError[] errors) =>
        errors.Any(e => e.Code == DemoSources.NotAllowed) ? HttpStatus.Forbidden
        : errors.Any(e => e.Code == ContractErrorCodes.ReadUnavailable) ? HttpStatus.Unavailable
        : HttpStatus.BadRequest;

    private static async Task<(Provenance? Provenance, TypedError[] Errors)> ProvenanceAsync(
        IServiceProvider services, Caller caller, ContractSet contracts, JsonElement? envelope, CommandPlan plan, CancellationToken cancellationToken)
    {
        if (envelope is null)
        {
            return (null, []);
        }

        var demoAllowed = DemoSources.Allowed(services);
        var (read, errors) = ProvenanceEnvelope.Read(envelope, contracts.SourceKinds, demoAllowed);
        if (errors.Length > 0 || read is null || read.Sources.Count == 0)
        {
            return (read, errors);
        }

        var ownCompany = caller.Context.Company.Value != Guid.Empty && ContextFor(caller.Context, plan).Company == caller.Context.Company;
        var scope = ownCompany ? await ReadEndpoints.ScopeOfAsync(services, caller, caller.Context.Company, cancellationToken).ConfigureAwait(false) : null;
        if (ownCompany && scope is null)
        {
            // The company could not be read, so nobody looked for the sources: the answer of any read, never that they are unknown (#1062).
            return (null, [ReadEndpoints.UnavailableError()]);
        }

        return await ProvenanceEnvelope.ReadAsync(envelope, contracts, scope, services.GetRequiredService<ModuleCatalog>(), demoAllowed, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<GatewayOutcome> RunAsync(IServiceProvider services, Caller caller, CommandPlan plan, ExecutionMode mode, Provenance? provenance, CancellationToken cancellationToken)
    {
        if (services.GetService<IKernel>() is not { } kernel)
        {
            return GatewayOutcome.Refused(HttpStatus.Unavailable, new TypedError(
                ContractErrorCodes.KernelUnavailable, "No kernel is configured on this server.", rule: "kernel-configured"));
        }

        // A plan made only of tenant-level commands runs with no company, whatever company the caller names (spec
        // company-archive decision 5, CA22), as the host's command routes run it (identity ADR 0003). Decided on the
        // caller's own context, before a company.create moves the context to its new company (CA22a).
        var tenantLevel = services.GetService<ICommandAccessPolicy>() is { } policy
            && plan.Commands.All(c => ContractNameAttribute.Of(c.GetType()) is { } name && policy.RunsWithoutCompany(name));
        var context = ContextFor(tenantLevel ? caller.Context with { Company = new CompanyId(Guid.Empty) } : caller.Context, plan);

        if (provenance is not null)
        {
            // The caller's reason and sources reach the audit trail; a caller never vouches for them.
            context = context with { Provenance = new Provenance(provenance.Reason, provenance.Sources) };
        }

        if (services.GetService<ICommandAccess>() is { } access)
        {
            // The token's granted scopes travel with the command (never from the payload); a schedule stores them and
            // may not hold a step its saver's token could not run itself (currencies spec X7, decision 14).
            context = context with { Scopes = [.. caller.Scopes.Order(StringComparer.Ordinal)] };
            if (OutOfScopeSteps(plan, access, caller.Scopes) is { Length: > 0 } outOfScope)
            {
                return GatewayOutcome.Refused(HttpStatus.Forbidden, outOfScope);
            }
        }

        var result = mode == ExecutionMode.Simulate
            ? await kernel.SimulateAsync(context, plan, cancellationToken).ConfigureAwait(false)
            : await kernel.ExecuteAsync(context, plan, cancellationToken).ConfigureAwait(false);
        var logger = services.GetService<ILoggerFactory>()?.CreateLogger("NewDay.Contracts.CommandGateway");
        var reads = services.GetRequiredService<IReadAccessPolicy>();
        var approval = Approvals.Stream(context.Company, Approvals.Id(context.Tenant, context.Company, result.PlanId));
        var body = CommandResult.From(result, services.GetRequiredService<ModuleCatalog>(), context, e =>
        {
            if (logger is not null)
            {
                LogPartyNameFailed(logger, e, result.PlanId);
            }
        }, redact: !caller.SeesUntrustedText, readable: (record, shown) => reads.CheckContents(caller, record ?? approval, [shown]) is null);
        return new GatewayOutcome(body.Succeeded ? HttpStatus.Ok : HttpStatus.Unprocessable, body);
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "A line explainer failed naming a journal line's party in the result of plan {PlanId}; the line shows its stored text.")]
    private static partial void LogPartyNameFailed(ILogger logger, Exception exception, Guid planId);

    /// <summary>
    /// The status of an access refusal: 400 when every refusal is for want of a company (<c>auth.company-required</c>, the
    /// request is incomplete, as a command route answers it; spec company-archive CA7), otherwise 403.
    /// </summary>
    internal static int AccessRefusalStatus(IReadOnlyCollection<TypedError> denied) =>
        denied.Count > 0 && denied.All(e => e.Code == AccessErrorCodes.CompanyRequired) ? HttpStatus.BadRequest : HttpStatus.Forbidden;

    /// <summary>
    /// The context a plan runs in. A plan made of one command that creates a company runs in the new company's own
    /// context (decision #194 item 15): the command was authorized tenant-wide, and in its own company finance's
    /// <c>company.create</c> opens the first fiscal year in the same plan. Any longer plan keeps the caller's context,
    /// because its other steps were authorized for the caller's company only.
    /// </summary>
    internal static CommandContext ContextFor(CommandContext context, CommandPlan plan) =>
        plan.Commands is [ICreatesCompany { CompanyId: var company }] && company != Guid.Empty
            ? context with { Company = new CompanyId(company) }
            : context;

    /// <summary>
    /// True for a UUID version 8: the kernel and the modules derive their own ids (scheduled occurrences, pack steps,
    /// seeds) as version 8, so a client may not send one and claim such an id first (currencies spec X28).
    /// </summary>
    internal static bool IsReserved(Guid id) => DerivedIds.IsReserved(id);

    internal static TypedError Reserved(string field) => new(
        KernelErrorCodes.ReservedId,
        "UUID version 8 ids are reserved for ids the server derives; generate a version 4 or 7 id.",
        field,
        "client-ids-not-version-8");

    /// <summary>
    /// A person approves only what they may run themselves (spec policy-engine decision 13, PE56): every command an
    /// approval in the plan would run is checked with the same access policy as a command call, and its refusal is
    /// returned before the kernel runs anything. A stored <c>approval.approve</c> is followed into the approval it names, to
    /// any depth (decision 16, #921); what that one runs, everyone whose waiting plan approves it must be allowed too, now.
    /// An internal command that declares an approver operation (the operation of the route that runs it) is checked against
    /// that operation, for the caller and the askers alike; every other internal command is refused, as when it is sent. A
    /// guarded command counts wherever an approval carries it: also among its follow-ups and in a schedule it saves (spec
    /// identity I61). One refusal per command, in the order they would run. Each approval is followed once, whatever its
    /// status, because a command sent again answers with the stored result; the kernel refuses one that is answered. A
    /// missing one is refused here, so the kernel never runs an approval that was not checked. Null when nothing is refused.
    /// </summary>
    private static async Task<GatewayOutcome?> ApproverCeilingAsync(
        IServiceProvider services, Caller caller, ContractSet contracts, IReadOnlyList<Command> commands, CancellationToken cancellationToken)
    {
        var approvals = commands.OfType<ApproveApproval>().ToArray();
        var kernel = services.GetService<IKernel>();
        if (approvals.Length == 0 || (services.GetService<IStateStore>() ?? kernel as IStateStore) is not { } state)
        {
            return null;
        }

        var policy = services.GetRequiredService<ICommandAccessPolicy>();
        var reads = services.GetRequiredService<IReadAccessPolicy>();
        var missing = false;
        var approveName = ContractNameAttribute.Of(typeof(ApproveApproval));
        var errors = new List<TypedError>();
        var refused = new HashSet<string>(StringComparer.Ordinal);
        var followed = new HashSet<Guid>();
        var askers = new Dictionary<(string Command, Actor Asker, Actor? OnBehalfOf), TypedError?>();

        // Depth first, as the kernel runs them: an approval's commands come right after the step that approves it. A stack of
        // its own, so that no depth of approvals exhausts the thread's.
        var steps = new Stack<StoredStep>();
        foreach (var approve in approvals)
        {
            await FollowAsync(approve.ApprovalId, []).ConfigureAwait(false);
            while (steps.TryPop(out var next))
            {
                var name = next.Step.Command;
                if (!refused.Contains(name) && await RefusalAsync(name, next.Through).ConfigureAwait(false) is { } refusal)
                {
                    refused.Add(name);
                    if (refusal.Code != AccessErrorCodes.AskersNotCheckable || errors.TrueForAll(e => e.Code != refusal.Code))
                    {
                        errors.Add(refusal);
                    }
                }

                if (name == approveName && ApprovalOf(next.Step) is { } inner)
                {
                    await FollowAsync(inner, next.Through.Add(next.Approval)).ConfigureAwait(false);
                }
            }
        }

        return errors.Count > 0 ? GatewayOutcome.Refused(HttpStatus.Forbidden, [.. errors])
            : missing ? GatewayOutcome.Refused(HttpStatus.Unprocessable, new TypedError(
                ApprovalErrorCodes.NotFound, "There is no such approval in this company.", "approvalId", "approval-exists"))
            : null;

        async Task FollowAsync(Guid approvalId, ImmutableList<ApprovalState> through)
        {
            if (!followed.Add(approvalId))
            {
                return;
            }

            var stream = Approvals.Stream(caller.Context.Company, approvalId);
            var row = await state.GetStateAsync(caller.Context.Tenant, stream, cancellationToken).ConfigureAwait(false);
            if (row?.State is not ApprovalState approval)
            {
                missing = true;
                return;
            }

            // The guarded commands it carries beside its steps come after them, by name; only the name of such a step is used.
            // When what it carries cannot be told, whoever may not see it does not approve it.
            if (CarriedCommands.Of(approval) is { } carried)
            {
                foreach (var name in carried.Where(policy.IsGuarded).Except(approval.Steps.Select(s => s.Command), StringComparer.Ordinal).OrderDescending(StringComparer.Ordinal))
                {
                    steps.Push(new StoredStep(approval, new ProposedStep(name, default), through));
                }
            }
            else if (reads.CheckContents(caller, stream, [approval]) is { } hidden)
            {
                errors.Add(hidden);
            }

            // The plan of a scheduled run that waits ends with the scheduler's own record of it: nobody needs a right to that (decision 19).
            var free = await ScheduleRunner.LastStepNeedsNoRightAsync(state, caller.Context.Tenant, caller.Context.Company, approval, cancellationToken).ConfigureAwait(false);
            foreach (var step in approval.Steps.SkipLast(free ? 1 : 0).Reverse())
            {
                steps.Push(new StoredStep(approval, step, through));
            }
        }

        async Task<TypedError?> RefusalAsync(string command, ImmutableList<ApprovalState> through)
        {
            if (contracts.FindCommand(command) is not { } contract)
            {
                return new TypedError(
                    ContractErrorCodes.UnknownCommand,
                    $"The approval runs {command}, which no surface offers, so you cannot run it yourself.",
                    rule: "approver-may-run-the-commands");
            }

            // Nobody sends an internal command, whatever the policy says of its name, so nobody approves one either, unless a
            // route runs it for its caller: then the right is that route's operation (#503).
            var own = contract.ApproverOperation is { } operation
                ? policy.CheckOperation(caller, operation)
                : policy.Check(caller, contract) ?? (contract.Internal
                    ? new TypedError(
                        AccessErrorCodes.InternalCommand,
                        $"The command '{contract.Name}' is issued only by the platform itself, never over REST or MCP.",
                        rule: "internal-command")
                    : null);
            if (own is not null)
            {
                return own;
            }

            foreach (var outer in through.Where(o => o.Status == ApprovalStatus.Pending))
            {
                if (await AskerRefusalAsync(command, contract.ApproverOperation ?? command, outer).ConfigureAwait(false) is { } theirs)
                {
                    return theirs;
                }
            }

            return null;
        }

        // The plan of an outer approval approves the inner one in its asker's name: with the scopes their token had then and
        // the role they have now. The right is the command, or the operation its approver needs. The refusal says what is missing, not who lacks it.
        async Task<TypedError?> AskerRefusalAsync(string command, string right, ApprovalState outer)
        {
            if (services.GetService<ISchedulePrincipals>() is not { } principals)
            {
                // Nobody here knows the asker's role now, so the plan is not approved in their name.
                return new TypedError(
                    AccessErrorCodes.AskersNotCheckable,
                    "The plan approves an approval that approves another one, and this installation cannot check what the people who asked for those plans may do now. Approve the inner approval on its own.",
                    rule: "askers-checked");
            }

            // A plan stored without its asker's scopes cannot show that they had this one, so it counts as missing.
            if (services.GetService<ICommandAccess>()?.RequiredScope(right) is { } scope
                && outer.Scopes?.Contains(scope, StringComparer.Ordinal) != true)
            {
                return AskerMayNot(command);
            }

            var key = (command, outer.RequestedBy, outer.OnBehalfOf);
            if (!askers.TryGetValue(key, out var refusal))
            {
                refusal = await principals.RefusalOfAsync(
                    caller.Context.Tenant, caller.Context.Company, outer.RequestedBy, outer.OnBehalfOf, right, cancellationToken).ConfigureAwait(false) is null
                        ? null
                        : AskerMayNot(command);
                askers[key] = refusal;
            }

            return refusal;
        }
    }

    private static TypedError AskerMayNot(string command) => new(
        ApprovalErrorCodes.AskerNotPermitted,
        $"Someone who asked for a plan in this approval may no longer run '{command}'. Reject this approval and ask for a new one.",
        rule: "asker-may-run-the-commands",
        suggestion: new SuggestedCommand("approval.reject", "The plan can no longer be approved in its asker's name; a new plan is asked for by someone who may run it."),
        args: ErrorArgs.Of(("command", command)));

    /// <summary>
    /// A step an approval stores, or a guarded command it carries otherwise (its name, without the input), and the approvals
    /// around that approval whose plans approve it, outermost first.
    /// </summary>
    private sealed record StoredStep(ApprovalState Approval, ProposedStep Step, ImmutableList<ApprovalState> Through);

    /// <summary>The approval a stored <c>approval.approve</c> names, or null when it no longer reads (the kernel refuses it).</summary>
    private static Guid? ApprovalOf(ProposedStep step)
    {
        try
        {
            return step.Input.Deserialize<ApproveApproval>(KernelJson.Options)?.ApprovalId;
        }
        catch (Exception e) when (e is JsonException or NotSupportedException or InvalidOperationException or ArgumentException or FormatException)
        {
            return null;
        }
    }

    /// <summary>The steps of schedules saved in the plan whose command needs a scope the caller's token was not granted.</summary>
    private static TypedError[] OutOfScopeSteps(CommandPlan plan, ICommandAccess access, IReadOnlySet<string> granted)
    {
        var errors = new List<TypedError>();
        foreach (var command in plan.Commands)
        {
            var steps = command switch
            {
                CreateSchedule create => create.Steps,
                UpdateSchedule update => update.Steps,
                _ => null,
            };
            for (var i = 0; i < (steps?.Count ?? 0); i++)
            {
                var name = steps![i]?.Command;
                if (string.IsNullOrEmpty(name) || access.RequiredScope(name) is not { } scope || granted.Contains(scope))
                {
                    continue;
                }

                errors.Add(new TypedError(
                    ScheduleErrorCodes.ScopeNotGranted,
                    $"'{name}' needs the scope '{scope}', which your token was not granted, so a schedule saved with it may not run it.",
                    string.Create(CultureInfo.InvariantCulture, $"steps[{i}].command"),
                    scope));
            }
        }

        return [.. errors];
    }

    internal static TypedError Invalid(string message, string? field, string rule) =>
        new(ContractErrorCodes.InvalidPayload, message, field, rule);

    private static TypedError UnknownCommand(string? name, string? field) =>
        new(ContractErrorCodes.UnknownCommand, $"No installed module has a command named '{name}'.", field, "command-exists");

    internal static string? FieldOf(string? path) =>
        path is null || path == "$" ? null : path.StartsWith("$.", StringComparison.Ordinal) ? path[2..] : path.TrimStart('$');
}
