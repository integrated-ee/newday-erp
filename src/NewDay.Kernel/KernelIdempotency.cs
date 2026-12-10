using System.Text.Json;

namespace NewDay.Kernel;

/// <summary>
/// The idempotency rules every kernel shares (ADR 0001, point 6): a plan id and every committed
/// command id are keys; resubmitting the same key with the same payload, tenant and company returns
/// the stored result; the same key with a different payload is refused.
/// </summary>
public static class KernelIdempotency
{
    /// <summary>The fingerprint of a plan: tenant, company and the commands as submitted, as canonical JSON.</summary>
    /// <param name="context">The context.</param>
    /// <param name="plan">The plan.</param>
    public static string PlanFingerprint(CommandContext context, CommandPlan plan)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(plan);
        return JsonSerializer.Serialize(new { context.Tenant, context.Company, plan.Commands }, KernelJson.CanonicalOptions);
    }

    /// <summary>
    /// The fingerprint of one command: tenant, company and the command as submitted (a follow-up
    /// command from a sync reactor as decided), as canonical JSON.
    /// </summary>
    /// <param name="context">The context.</param>
    /// <param name="command">The command.</param>
    public static string CommandFingerprint(CommandContext context, Command command)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(command);
        return JsonSerializer.Serialize(new { context.Tenant, context.Company, Command = command }, KernelJson.CanonicalOptions);
    }

    /// <summary>
    /// The refusal of a plan whose decision would commit a step an approval runs (a stored command or one of its
    /// follow-ups) under an id an earlier plan committed, such as the same trigger stored in two approvals and approved
    /// twice (spec docs/specs/reactor-follow-up-policy.md decision 5): the steps up to that step, which carries
    /// <see cref="KernelErrorCodes.CommandIdReused"/>. Nothing commits.
    /// </summary>
    /// <param name="plan">The plan submitted.</param>
    /// <param name="mode">Simulation or execution.</param>
    /// <param name="outcome">The plan's decision.</param>
    /// <param name="id">The id of the step an approval runs, committed earlier.</param>
    public static ExecutionResult ReusedFollowUp(CommandPlan plan, ExecutionMode mode, PlanOutcome outcome, Guid id)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(outcome);
        var steps = outcome.Steps.TakeWhile(s => s.Command.CommandId != id).ToList();
        var reused = outcome.Steps[steps.Count];
        steps.Add(new StepResult(reused.Command, [], [], [], [new TypedError(
            KernelErrorCodes.CommandIdReused,
            $"Id {id} of {(reused.Command is PartnerCommand pc ? pc.ContractName : ContractNameAttribute.Of(reused.Command.GetType()) ?? reused.Command.GetType().Name)} was already committed by another plan, so this plan cannot run it again.",
            field: "commandId",
            rule: "idempotency-key-unique")], reused.Reads));
        return new ExecutionResult(plan.PlanId, mode, Committed: false, Duplicate: false, steps) { Policy = outcome.Policy };
    }

    /// <summary>The refusal for a key that was already used for another payload.</summary>
    /// <param name="plan">The plan submitted.</param>
    /// <param name="mode">Simulation or execution.</param>
    /// <param name="id">The reused key.</param>
    public static ExecutionResult Reused(CommandPlan plan, ExecutionMode mode, Guid id)
    {
        ArgumentNullException.ThrowIfNull(plan);
        return new(plan.PlanId, mode, Committed: false, Duplicate: false,
        [
            new StepResult(plan.Commands[0], [], [], [], [new TypedError(
                KernelErrorCodes.CommandIdReused,
                $"Id {id} was already used for a different command or plan; generate a new id for a new intent.",
                field: "commandId",
                rule: "idempotency-key-unique")], []),
        ]);
    }
}
