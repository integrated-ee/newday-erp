using System.Text.Json;
using static NewDay.Kernel.Postgres.Tests.FollowUpPolicyKit;
using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;
using static NewDay.Kernel.Postgres.Tests.PolicyKit;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>One stored facts entry of an approval (spec policy-order-totals decision 8: <c>PolicyFactsEntry</c>), as read from the wire.</summary>
/// <param name="CommandId">The judged command's id.</param>
/// <param name="Command">Its contract name.</param>
/// <param name="Facts">The facts record's contract name.</param>
/// <param name="Values">The facts, as JSON.</param>
public sealed record StoredFacts(Guid CommandId, string Command, string Facts, JsonElement Values)
{
    /// <summary>A decimal fact; null when it is null or left out.</summary>
    public decimal? Number(string name) =>
        Values.TryGetProperty(name, out var v) && v.ValueKind != JsonValueKind.Null ? v.GetDecimal() : null;

    /// <summary>A text fact; null when it is null or left out.</summary>
    public string? Text(string name) =>
        Values.TryGetProperty(name, out var v) && v.ValueKind != JsonValueKind.Null ? v.GetString() : null;

    /// <summary>True when the fact is present as a member (null or not).</summary>
    public bool Has(string name) => Values.TryGetProperty(name, out _);

    /// <summary>The member names, in order.</summary>
    public string[] Members => [.. Values.EnumerateObject().Select(p => p.Name)];
}

/// <summary>
/// Givens and helpers of spec docs/specs/policy-order-totals.md (#566) on the pay-test module, shared by its scenario,
/// property and PostgreSQL tests. The new error codes, the approval's <c>facts</c> member and its entries are named by
/// their wire names as the spec gives them, so these tests do not depend on where the implementation declares them.
/// </summary>
public static class PolicyFactsKit
{
    /// <summary>Spec error <c>approval.facts-changed</c>, field <c>approvalId</c>, rule <c>approved-facts-unchanged</c>.</summary>
    public const string FactsChanged = "approval.facts-changed";

    public const string FactsUnchangedRule = "approved-facts-unchanged";

    /// <summary>Spec error <c>kernel.policy-facts-failed</c>, rule <c>policy-facts-derivable</c>.</summary>
    public const string FactsFailed = "kernel.policy-facts-failed";

    public const string FactsDerivableRule = "policy-facts-derivable";

    public const string PayName = "pay-test.pay";

    public const string PayFactsName = "pay-test.facts";

    /// <summary><c>fee-big (agent, pay-test.pay, approval-required, derived.total &gt; 100.0)</c>.</summary>
    public static readonly PolicyRule FeeBig = Rule("fee-big", ActorKind.Agent, PayName, AutonomyLevel.ApprovalRequired, "derived.total > 100.0");

    private static readonly JsonSerializerOptions Wire = new(JsonSerializerDefaults.Web);

    /// <summary>A fresh kernel with the pay-test module (follow-ups, fees and the facts declaration), the memo module and the receipt series.</summary>
    public static async Task<IKernelUnderTest> StartFactsKernelAsync(this IKernelFactory factory, bool facts = true, bool refusingReactor = false)
    {
        var kernel = await factory.StartAsync(FactsModules(facts, refusingReactor));
        await kernel.GivenAsync(ReceiptSeries());
        return kernel;
    }

    /// <summary>
    /// The G-PAY modules of this spec; <paramref name="facts"/> false leaves out only the facts declaration (POT58, POT63,
    /// POT-P2); <paramref name="refusingReactor"/> adds the sync reactor that refuses payments from REFUSE (POTE11).
    /// </summary>
    public static IModule[] FactsModules(bool facts = true, bool refusingReactor = false) =>
        [new PayTestModule(followUps: true, fees: true, facts: facts, refusingReactor: refusingReactor), new MemoTestModule()];

    /// <summary>The G-PAY modules with the upgraded <c>pay-test.facts</c> (one more member).</summary>
    public static IModule[] FactsModulesV2() =>
        [new PayTestModule(followUps: true, fees: true, factsV2: true), new MemoTestModule()];

    public static SetPayFee SetFee(string account, decimal fee) => new(Id(), account, fee);

    /// <summary>The value as plain wire JSON (camelCase, every member), whatever converters the kernel uses.</summary>
    public static JsonElement WireOf(object value) => JsonSerializer.SerializeToElement(value, value.GetType(), Wire);

    /// <summary>The approval's stored <c>facts</c>; null when the member is absent or null.</summary>
    public static StoredFacts[]? FactsOf(object approval)
    {
        var json = WireOf(approval);
        if (!json.TryGetProperty("facts", out var facts) || facts.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        return [.. facts.EnumerateArray().Select(e => new StoredFacts(
            e.GetProperty("commandId").GetGuid(),
            e.GetProperty("command").GetString()!,
            e.GetProperty("facts").GetString()!,
            e.GetProperty("values").Clone()))];
    }

    /// <summary>The single <c>approval.requested</c> of the kernel.</summary>
    public static async Task<ApprovalRequested> RequestedAsync(this IKernelUnderTest kernel) =>
        (ApprovalRequested)Assert.Single(await kernel.EventsOfAsync<ApprovalRequested>()).Event;

    /// <summary>The <c>approval.requested</c> of one approval.</summary>
    public static async Task<ApprovalRequested> RequestedAsync(this IKernelUnderTest kernel, Guid approvalId) =>
        (ApprovalRequested)Assert.Single(await kernel.EventsOfAsync<ApprovalRequested>(), e => ((ApprovalRequested)e.Event).ApprovalId == approvalId).Event;

    /// <summary>The stored facts of an approval's request; fails when the member is absent.</summary>
    public static StoredFacts[] StoredFactsOf(ApprovalRequested requested) =>
        FactsOf(requested) ?? throw new Xunit.Sdk.XunitException("approval.requested has no facts member.");

    /// <summary>Asserts one stored entry is this payment's pay-test.facts with these values.</summary>
    public static void AssertPayFacts(StoredFacts entry, Guid commandId, decimal total, string? tier)
    {
        Assert.Equal((commandId, PayName, PayFactsName), (entry.CommandId, entry.Command, entry.Facts));
        Assert.Equal(total, entry.Number("total"));
        Assert.Equal(tier, entry.Text("tier"));
        Assert.Contains("total", entry.Members);
        Assert.Subset(new HashSet<string>(["tier", "total"], StringComparer.Ordinal), new HashSet<string>(entry.Members, StringComparer.Ordinal));
    }

    /// <summary>The streams of a step's read set, with the version for a version read (null for a value or number read).</summary>
    public static (string Stream, long? Version)[] ReadsOf(StepResult step) =>
        [.. step.Reads.Select(r => (r.Stream.ToString(), r is VersionRead v ? v.Version : (long?)null)).OrderBy(r => r.Item1, StringComparer.Ordinal)];

    /// <summary>Asserts the result was refused <c>approval.facts-changed</c> on its approve step with this fact, and the approval is still pending.</summary>
    public static async Task AssertFactsChangedAsync(IKernelUnderTest kernel, ExecutionResult result, Guid approvalId, string command, string fact)
    {
        Assert.False(result.Committed, "An approval whose facts changed must not commit.");
        var (error, stepId) = SingleError(result);
        Assert.Equal((FactsChanged, "approvalId", FactsUnchangedRule), (error.Code, error.Field, error.Rule));
        Assert.Equal((command, fact), (Arg(error, "command"), Arg(error, "fact")));
        var step = Assert.IsType<ApproveApproval>(Assert.Single(result.Steps, s => s.Command.CommandId == stepId).Command);
        Assert.Equal(approvalId, step.ApprovalId);
        Assert.Equal(ApprovalStatus.Pending, (await kernel.ApprovalAsync(approvalId)).Status);
    }

    /// <summary>Simulates, checks nothing was written and that decision and steps agree with the execution (POT57), then executes.</summary>
    public static async Task<ExecutionResult> RunAsync(IKernelUnderTest kernel, CommandContext context, params Command[] commands)
    {
        var plan = CommandPlan.Of(commands);
        var before = await kernel.WrittenAsync();
        var simulated = await kernel.Kernel.SimulateAsync(context, plan, Ct);
        Assert.Equal(before, await kernel.WrittenAsync());
        var executed = await kernel.Kernel.ExecuteAsync(context, plan, Ct);
        Assert.Equal(FullDecision(executed.Policy), FullDecision(simulated.Policy));
        Assert.Equal(Canon.Steps(executed), Canon.Steps(simulated));
        return executed;
    }
}
