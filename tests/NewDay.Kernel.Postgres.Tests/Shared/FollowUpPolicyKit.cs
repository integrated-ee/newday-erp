using System.Text.Json;
using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;
using static NewDay.Kernel.Postgres.Tests.PolicyKit;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>
/// Givens and helpers of spec docs/specs/reactor-follow-up-policy.md (#562), shared by its scenario, property and
/// PostgreSQL tests. The new error codes are written out as the spec gives them, so these tests do not depend on where
/// the implementation declares their constants.
/// </summary>
public static class FollowUpPolicyKit
{
    /// <summary>Spec error codes: <c>approval.follow-ups-changed</c> and its rule.</summary>
    public const string FollowUpsChanged = "approval.follow-ups-changed";

    public const string FollowUpsUnchangedRule = "approved-follow-ups-unchanged";

    /// <summary>Spec error code <c>kernel.governance-not-follow-up</c> and its rule.</summary>
    public const string GovernanceNotFollowUp = "kernel.governance-not-follow-up";

    public const string GovernanceNotFollowUpRule = "governance-not-follow-up";

    /// <summary>The category of the pending-command rows (policy-engine decision 10: <c>approval-command/{company}:{id}</c>).</summary>
    public const string PendingCommandCategory = "approval-command";

    /// <summary>The spec's test IBAN.</summary>
    public const string TestIban = "XX00 TEST 0000 0001";

    /// <summary>A fresh kernel with the pay-test module and its G-PAY follow-ups, the memo module and the receipt series.</summary>
    public static async Task<IKernelUnderTest> StartFollowUpKernelAsync(this IKernelFactory factory)
    {
        var kernel = await factory.StartAsync(new PayTestModule(followUps: true), new MemoTestModule());
        await kernel.GivenAsync(ReceiptSeries());
        return kernel;
    }

    public static BatchEntry E(string account, decimal amount, string? reference = null) => new(account, amount, reference);

    public static PayBatch Batch(params BatchEntry[] entries) => new(Id(), entries);

    /// <summary>The derived id of a batch's payment for entry <paramref name="index"/> in the default tenant.</summary>
    public static Guid PayId(PayBatch batch, int index) => PayFollowUps.PaymentId(Ctx.Tenant, batch.CommandId, index);

    public static Guid PayId(Guid batchId, int index) => PayFollowUps.PaymentId(Ctx.Tenant, batchId, index);

    /// <summary>The id of the batch a relay adds.</summary>
    public static Guid RelayBatch(Relay relay) => PayFollowUps.RelayBatchId(Ctx.Tenant, relay.CommandId, relay.BatchKey);

    public static Guid ApprovalOf(Guid planId) => Approvals.Id(Ctx.Tenant, Ctx.Company, planId);

    /// <summary>Ann with no provenance at all: no reason.</summary>
    public static CommandContext AnnNoReason => Ann with { Provenance = null };

    /// <summary>The whole policy decision without the proposal, <c>FollowUp</c> included, as canonical JSON.</summary>
    public static string FullDecision(PolicyDecision? decision) => decision is null
        ? "null"
        : Canon.Json(new { decision.Level, decision.Rule, decision.PolicyVersion, decision.ConsequenceClass, decision.ApprovalId, decision.NoticeId, decision.FollowUp });

    /// <summary>The decision the spec expects, <c>FollowUp</c> included.</summary>
    public static PolicyDecision Expected(AutonomyLevel level, string? rule, long? version, bool consequenceClass, Guid? approvalId, Guid? noticeId, PolicyFollowUp? followUp) =>
        new(level, rule, version, consequenceClass, approvalId, noticeId) { FollowUp = followUp };

    /// <summary>The step of a result that runs <paramref name="commandId"/>.</summary>
    public static StepResult StepOf(ExecutionResult result, Guid commandId) =>
        Assert.Single(result.Steps, s => s.Command.CommandId == commandId);

    /// <summary>The single error of a result and the command id of the step that carries it.</summary>
    public static (TypedError Error, Guid StepCommandId) SingleError(ExecutionResult result)
    {
        Assert.False(result.Committed, "The plan must not commit.");
        var step = Assert.Single(result.Steps, s => s.Errors.Count > 0);
        return (Assert.Single(step.Errors), step.Command.CommandId);
    }

    public static string? Arg(TypedError error, string name) => error.Args is { } args && args.TryGetValue(name, out var value) ? value : null;

    /// <summary>Asserts a stored step is exactly this payment (contract name, id, account, amount, reference).</summary>
    public static void AssertPayment(ProposedStep step, Guid id, string account, decimal amount, string? reference = null)
    {
        Assert.Equal("pay-test.pay", step.Command);
        Assert.Equal(id, step.Input.GetProperty("commandId").GetGuid());
        Assert.Equal(account, step.Input.GetProperty("account").GetString());
        Assert.Equal(amount, step.Input.GetProperty("amount").GetDecimal());
        var stored = step.Input.TryGetProperty("reference", out var r) && r.ValueKind != JsonValueKind.Null ? r.GetString() : null;
        Assert.Equal(reference, stored);
    }

    /// <summary>The stored command as the catalog reads it, canonical: for comparing with a command that ran.</summary>
    public static string CanonicalInput(ModuleCatalog catalog, ProposedStep step)
    {
        var type = catalog.CommandType(step.Command) ?? throw new InvalidOperationException("Unknown command " + step.Command);
        return Canon.Json(step.Input.Deserialize(type, KernelJson.Options));
    }

    public static async Task<ApprovalState> ApprovalAsync(this IKernelUnderTest kernel, Guid approvalId) =>
        await kernel.StateAsync<ApprovalState>(Approvals.Stream(Ctx.Company, approvalId)) ?? throw new InvalidOperationException("No approval " + approvalId);

    public static async Task<Paid[]> PaidAsync(this IKernelUnderTest kernel) =>
        [.. (await kernel.EventsOfAsync<Paid>()).Select(e => (Paid)e.Event)];

    /// <summary>Everything the kernel committed, the receipt series included.</summary>
    public static Task<string> WrittenAsync(this IKernelUnderTest kernel) =>
        Canon.StateAsync(kernel, (Ctx.Company, PayTestModule.ReceiptSeries));

    public static Task<ExecutionResult> ApproveAsync(this IKernelUnderTest kernel, CommandContext approver, Guid approvalId) =>
        kernel.Kernel.ExecuteAsync(approver, CommandPlan.Of(new ApproveApproval(Id(), approvalId)), Ct);

    /// <summary>Asserts an approval run was refused <c>approval.follow-ups-changed</c> on its approve step, and nothing ran.</summary>
    public static async Task AssertFollowUpsChangedAsync(IKernelUnderTest kernel, ExecutionResult result, Guid approvalId, string change, string command = "pay-test.pay")
    {
        Assert.False(result.Committed, "An approval whose follow-ups changed must not commit.");
        var (error, stepId) = SingleError(result);
        Assert.Equal((FollowUpsChanged, "approvalId", FollowUpsUnchangedRule), (error.Code, error.Field, error.Rule));
        Assert.Equal((command, change), (Arg(error, "command"), Arg(error, "change")));
        Assert.IsType<ApproveApproval>(Assert.Single(result.Steps, s => s.Command.CommandId == stepId).Command);
        Assert.Equal(ApprovalStatus.Pending, (await kernel.ApprovalAsync(approvalId)).Status);
        Assert.Empty(await kernel.EventsOfAsync<ApprovalApproved>());
    }
}
