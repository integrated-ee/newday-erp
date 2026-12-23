using System.Security.Cryptography;
using System.Text;
using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;
using static NewDay.Kernel.Postgres.Tests.PolicyKit;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>
/// ADR 0005 decision 2 for what an approval keeps, on both kernels: the reason and the source labels of the plan it holds are
/// free text, so its history has them only when free text is asked for.
/// </summary>
public abstract class ApprovalHistoryTextScenarios(IKernelFactory factory, PolicyClock clock)
{
    private const string Why = "The customer asked for it";

    private const string Label = "A letter from the customer";

    private const string StoredId = "msg-1";

    private static readonly SourceReference Letter = new("email", StoredId, "sha256:9f86d081", Label);

    /// <summary>The letter as every read shows it: an e-mail's id recorded before ids were hashed is given as its hash (spec agent-redaction decision 8, #977).</summary>
    private static readonly SourceReference Shown = Letter with { Id = "sha256:" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(StoredId))) };

    /// <summary>An approval that was asked for with a reason and a labelled source, and then rejected.</summary>
    private async Task<(IKernelUnderTest Kernel, StreamId Approval)> RejectedAsync()
    {
        clock.Now = At;
        var kernel = await factory.StartPolicyKernelAsync();
        await kernel.SetPolicyAsync(Rule("approve", ActorKind.Agent, "pay-test.pay", AutonomyLevel.ApprovalRequired));
        var held = await kernel.Kernel.ExecuteAsync(Bot with { Provenance = new Provenance(Why, [Letter]) { Vouched = true } }, CommandPlan.Of(PayA(10m)), Ct);
        var id = held.Policy?.ApprovalId ?? throw new InvalidOperationException(Canon.Json(held.Errors));
        var rejected = await kernel.Kernel.ExecuteAsync(Ben, CommandPlan.Of(new RejectApproval(Id(), id, RejectionReason.NotNeeded, "Not this month")), Ct);
        Assert.True(rejected.Committed && rejected.Succeeded, Canon.Json(rejected.Errors));
        return (kernel, Approvals.Stream(Ctx.Company, id));
    }

    [Fact]
    public async Task ADR0005_the_reason_and_the_labels_an_approval_keeps_are_left_out_unless_free_text_is_asked_for()
    {
        // [SCENARIO] ADR 0005 decision 2: in every version, in the states and in the changed fields. What was hidden keeps its
        // name (spec agent-redaction decision 6), and everything that is not free text stays.
        var (kernel, approval) = await RejectedAsync();
        await using var _ = kernel;

        var history = await kernel.RecordHistoryAsync(approval);

        Assert.DoesNotContain(Why, Canon.Json(history), StringComparison.Ordinal);
        Assert.DoesNotContain(Label, Canon.Json(history), StringComparison.Ordinal);
        Assert.DoesNotContain(StoredId, Canon.Json(history), StringComparison.Ordinal);
        Assert.Equal(2, history.Changes.Count);
        foreach (var state in history.Changes.SelectMany(c => new[] { c.Before, c.After }).OfType<ApprovalState>())
        {
            var kept = state.Provenance ?? throw new InvalidOperationException("The provenance itself stays.");
            Assert.Null(kept.Reason);
            Assert.True(kept.Vouched);
            Assert.Equal(Shown with { Label = null }, Assert.Single(kept.Sources));
        }

        var asked = history.Changes[0];
        Assert.Null(asked.Before);
        Assert.Equal(new FieldChange("provenance.reason", null, null), Assert.Single(asked.Fields, f => f.Field == "provenance.reason"));
        Assert.Contains("sha256:9f86d081", Assert.Single(asked.Fields, f => f.Field == "provenance.sources").After, StringComparison.Ordinal);
        var decided = history.Changes[1];
        Assert.DoesNotContain(decided.Fields, f => f.Field.StartsWith("provenance", StringComparison.Ordinal));
        Assert.Contains(decided.Fields, f => f is { Field: "status", Before: "pending", After: "rejected" });
    }

    [Fact]
    public async Task ADR0005_with_free_text_the_history_has_them_as_stored()
    {
        // [SCENARIO] ADR 0005 decision 2: the control.
        var (kernel, approval) = await RejectedAsync();
        await using var _ = kernel;

        var history = await kernel.RecordHistoryAsync(approval, includeFreeText: true);

        Assert.DoesNotContain(StoredId, Canon.Json(history), StringComparison.Ordinal);
        foreach (var state in history.Changes.SelectMany(c => new[] { c.Before, c.After }).OfType<ApprovalState>())
        {
            Assert.Equal((Why, true), (state.Provenance?.Reason, state.Provenance?.Vouched));
            Assert.Equal(Shown, Assert.Single(state.Provenance!.Sources));
        }

        Assert.Equal(Why, Assert.Single(history.Changes[0].Fields, f => f.Field == "provenance.reason").After);
        Assert.Contains(Label, Assert.Single(history.Changes[0].Fields, f => f.Field == "provenance.sources").After, StringComparison.Ordinal);
    }
}

public sealed class InMemoryApprovalHistoryTextScenarios() : ApprovalHistoryTextScenarios(Build(out var clock), clock)
{
    private static InMemoryKernelFactory Build(out PolicyClock clock)
    {
        clock = new PolicyClock();
        return new InMemoryKernelFactory(clock);
    }
}

[Collection(PostgresCollectionDefinition.Name)]
public sealed class PostgresApprovalHistoryTextScenarios(PostgresServer server) : ApprovalHistoryTextScenarios(Build(server, out var clock), clock)
{
    private static PostgresKernelFactory Build(PostgresServer server, out PolicyClock clock)
    {
        clock = new PolicyClock();
        return new PostgresKernelFactory(server, new PostgresKernelOptions { Time = clock });
    }
}
