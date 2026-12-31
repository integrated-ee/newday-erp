using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NewDay.Kernel;

namespace NewDay.Contracts;

/// <summary>The read of one request that waits, or waited, for a person (spec <c>docs/specs/approval-review-card.md</c>, increment A1).</summary>
internal static partial class ReadEndpoints
{
    /// <summary>
    /// One request of the caller's company, waiting or answered, for whoever may read the company's books (decision 4). It
    /// only reads. An unknown id, one that is not a UUID and another company's request get the same answer, so the answer
    /// does not tell that another company has it.
    /// </summary>
    private static async Task<IResult> ApprovalAsync(HttpContext http, string approvalId)
    {
        if (await ContractEndpoints.CallerAsync(http).ConfigureAwait(false) is not { } caller)
        {
            return ContractEndpoints.Unauthenticated();
        }

        if (ExplainEndpoints.ReadRefusal(http, caller) is { } refusal)
        {
            return refusal;
        }

        var services = http.RequestServices;
        if ((services.GetService<IStateStore>() ?? services.GetService<IKernel>() as IStateStore) is not { } states)
        {
            return Unavailable();
        }

        var context = caller.Context;
        var isId = Guid.TryParse(approvalId, out var id);
        var record = Approvals.Stream(context.Company, id);
        if (!isId || (await states.GetStateAsync(context.Tenant, record, http.RequestAborted).ConfigureAwait(false))?.State is not ApprovalState approval)
        {
            return ExplainEndpoints.Refused(StatusCodes.Status404NotFound, new TypedError(
                ApprovalErrorCodes.NotFound, "There is no such approval in this company.", "approvalId", "approval-exists"));
        }

        // Its row in the queue stays after the answer and says when it was asked for, so this is the time GET /queue shows.
        // The history has the time of the commit, which is a second reading of the clock.
        var row = await states.GetStateAsync(
            context.Tenant, StreamId.For(PolicyIndexes.QueueCategory, record.Key), http.RequestAborted).ConfigureAwait(false);

        // Whether one's own request is one's own to approve, now (spec second-person-setting decisions 5 and 9).
        var setting = await states.GetStateAsync(context.Tenant, SecondPerson.Record(context.Company), http.RequestAborted).ConfigureAwait(false);
        var catalog = services.GetRequiredService<ModuleCatalog>();
        var reads = services.GetRequiredService<IReadAccessPolicy>();

        // Asked about one command at a time: the others stay readable, and the answer says of which one the content is missing.
        var shown = new StoredCommands(caller, catalog, step => reads.CheckContents(caller, record, [step]) is null);
        return ContractEndpoints.ReadJson(http, caller, new ApprovalResponse(
            id.ToString("D"),
            approval.Status,
            RequestTitles.Of(catalog, [.. approval.Steps.Select(s => s.Command)]),
            (row?.State as QueueItemState)?.OpenedAt,
            ActorOf(approval.RequestedBy),
            approval.OnBehalfOf is { } person ? ActorOf(person) : null,
            Own: Approvals.IsOwn(approval, context.Actor),
            [.. approval.Steps.Select(shown.Step)],
            approval.FollowUps is { } along ? [.. along.Select(shown.FollowUp)] : null,
            new ApprovalPolicyResponse(approval.Decision.Rule, approval.Decision.PolicyVersion, approval.Decision.ConsequenceClass, approval.Decision.FollowUp),
            approval.Provenance?.Reason,
            [.. (approval.Provenance?.Sources ?? []).Select(s => new ApprovalSourceResponse(s.Kind, SourceIds.Shown(s.Kind, s.Id), s.Label))],
            approval.Provenance?.Vouched ?? false,
            approval.DecidedBy is { } decider ? ActorOf(decider) : null,
            approval.Reason,
            approval.Note,
            OwnMayApprove: Approvals.OwnMayApprove(approval, context.Actor, SecondPerson.IsRequired(setting?.State as SecondPersonState))));
    }

    private static ApprovalActor ActorOf(Actor actor) => new(actor.Kind, actor.Id);

    /// <summary>The commands a request holds, as one reader may see them.</summary>
    /// <param name="caller">The reader.</param>
    /// <param name="catalog">The installed modules.</param>
    /// <param name="readable">Whether the reader may see what this command contains (<see cref="IReadAccessPolicy.CheckContents"/>).</param>
    private sealed class StoredCommands(Caller caller, ModuleCatalog catalog, Func<ProposedStep, bool> readable)
    {
        internal ApprovalStepResponse Step(ProposedStep step)
        {
            var (input, withheld, redacted) = Shown(step);
            return new ApprovalStepResponse(
                step.Command,
                withheld == WithheldReason.NotPermitted ? null : CommandId(step),
                RequestTitles.Label(catalog, step.Command),
                PartnerModule(step),
                input,
                withheld is not null,
                withheld,
                redacted);
        }

        internal ApprovalFollowUpResponse FollowUp(ProposedStep step)
        {
            var (input, withheld, redacted) = Shown(step);
            return new ApprovalFollowUpResponse(
                step.Command, RequestTitles.Label(catalog, step.Command), PartnerModule(step), input, withheld is not null, withheld, redacted);
        }

        private static Guid? CommandId(ProposedStep step) =>
            Member(step.Input, "commandId", JsonValueKind.String) is { } id && id.TryGetGuid(out var given) ? given : null;

        private string? PartnerModule(ProposedStep step) =>
            catalog.PartnerCommands.FirstOrDefault(c => string.Equals(c.Name, step.Command, StringComparison.Ordinal))?.Module;

        /// <summary>
        /// The input as stored; for a reader that does not see text from outside, without that text and with the paths that
        /// were hidden (RVA2); or nothing, withheld.
        /// </summary>
        private (JsonElement? Input, WithheldReason? Withheld, IReadOnlyList<string>? Redacted) Shown(ProposedStep step)
        {
            // Which commands are for whom is the read policy's to say, for the history of the same request too (RVA4).
            if (!readable(step))
            {
                return (null, WithheldReason.NotPermitted, null);
            }

            if (caller.SeesUntrustedText)
            {
                return (ContractForm(step), null, null);
            }

            // Where nothing says which of its texts came from outside, this reader gets none of the input (spec agent-redaction
            // decision 6) and is told so (RVA8).
            return JsonSerializer.SerializeToNode(step.Input, ContractJson.Options) is { } input
                && ReadRedaction.ApplyStored(input, step.Command, catalog.CommandType) is { } redacted
                    ? (JsonSerializer.SerializeToElement(input, ContractJson.Options), null, redacted.Count > 0 ? redacted : null)
                    : (null, WithheldReason.OutsideTextUnknown, null);
        }

        /// <summary>
        /// The input as the command's contract describes it. The kernel stores a partner module's command as an envelope
        /// (<see cref="PartnerCommand"/>) with the input as its payload, and the contract describes the payload (RVA9). The envelope
        /// tells what it is, so that also holds for a module that is gone.
        /// </summary>
        private static JsonElement ContractForm(ProposedStep step) =>
            Member(step.Input, "contractName", JsonValueKind.String) is { } name && name.ValueEquals(step.Command)
            && Member(step.Input, "payload", JsonValueKind.Object) is { } payload
                ? payload
                : step.Input;

        /// <summary>A member of stored JSON; null when the JSON is no object, or has no such member of that kind.</summary>
        private static JsonElement? Member(JsonElement json, string name, JsonValueKind kind) =>
            json.ValueKind == JsonValueKind.Object && json.TryGetProperty(name, out var member) && member.ValueKind == kind ? member : null;
    }
}
