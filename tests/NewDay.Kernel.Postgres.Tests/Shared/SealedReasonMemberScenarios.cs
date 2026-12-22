using NewDay.Kernel.Testing;
using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>
/// Spec docs/specs/provenance-shared-key.md PSK27, the reason member (decision 3): the reason member of a command marked
/// <c>[RequiresReason(Member = ...)]</c> becomes the audit's reason (PV46), so it is a typed reason, and one that has a
/// sealed form (<c>pd1:</c> or <c>pd2:</c>) is refused by the shared rule with <c>provenance.invalid-reason</c>, rule
/// <c>plain-text</c>, at the member's field, in simulate and execute, on both kernels: nothing is written. A reason that only
/// starts like the new form ("pd2: see the note") is plain text and is kept as written.
/// </summary>
public abstract class SealedReasonMemberScenarios(IKernelFactory factory)
{
    /// <summary>A valid <c>pd1:</c> value: PD6's first pinned vector (PersonalDataCipherTests).</summary>
    private const string SealedPd1 = "pd1:m:FEz6j3oOJgCWHB-e6MXi64q2QSjRXJiZFbSeB67N_sI";

    /// <summary>A valid <c>pd2:</c> value: vector (a) of the spec, PSK1.</summary>
    private const string SealedPd2 = "pd2:dm:3fm4GjgCCqZvq2EwS6Jle4L5HT1kRTmQHc4laNKDlmSWnU26OLYcokLvJ5-u3n5KxRNCPkfM3SfyvSLSBqe_1A:6KIFg7HveK-CARQE8eDi4QwmUznMb-rPtfrLOH-299VGVv_DyhwDRP5GRrWA_AsWPRZ4mo85bcfpuYctlg_r_j2fr2Nyeaj1OmzgLswXiL4LNDI6eiinjBgBTJmhHctQ";

    /// <summary>A person without a reason in the context: the member is the only reason.</summary>
    private static CommandContext NoReason => TestContexts.WithoutReason();

    /// <summary>A person with a reason in the context: the member is still a typed reason (PV46 keeps it in the command).</summary>
    private static CommandContext WithReason => TestContexts.Default with { Provenance = new Provenance("Customer complaint 7") };

    public static TheoryData<string, bool> SealedCases => new()
    {
        { SealedPd1, false },
        { SealedPd2, false },
        { "  " + SealedPd2 + "  ", false },
        { SealedPd1, true },
        { SealedPd2, true },
    };

    [Theory]
    [MemberData(nameof(SealedCases))]
    public async Task PSK27_a_reason_member_that_has_a_sealed_form_is_refused_in_simulate_and_execute_and_nothing_is_written(string reason, bool contextReason)
    {
        // [SCENARIO] PSK27, a reason member: refused at its own field before any hook; never an exception, nothing stored.
        await using var kernel = await factory.StartAsync(new ReasonTestModule());
        var context = contextReason ? WithReason : NoReason;
        var credit = new CreditThing(Guid.NewGuid(), "k1", reason);
        var log = (await kernel.LogAsync()).Count;

        var simulated = await kernel.Kernel.SimulateAsync(context, CommandPlan.Of(credit), Ct);
        var executed = await kernel.Kernel.ExecuteAsync(context, CommandPlan.Of(credit), Ct);

        foreach (var result in new[] { simulated, executed })
        {
            Assert.False(result.Committed, "A sealed form in the reason member must not commit.");
            var error = Assert.Single(result.Errors);
            Assert.Equal((KernelErrorCodes.ReasonInvalid, "reason", "plain-text"), (error.Code, error.Field, error.Rule));
            Assert.Equal("provenance.invalid-reason", error.Code);
        }

        Assert.Equal(log, (await kernel.LogAsync()).Count);
        Assert.Null(await kernel.StateAsync<ThingDone>(ReasonTestModule.Thing("k1")));
        Assert.Empty(await kernel.History.FindAuditAsync(Ctx.Tenant, [credit.CommandId], Ct));
    }

    [Fact]
    public async Task PSK27_a_reason_member_that_only_starts_like_the_new_form_is_kept_and_becomes_the_audits_reason()
    {
        // [SCENARIO] PSK27: "pd2: see the note" is accepted; as the only reason it is the audit's reason (PV46), read as
        // written (not [erased]: it has no sealed form).
        await using var kernel = await factory.StartAsync(new ReasonTestModule());
        var credit = new CreditThing(Guid.NewGuid(), "k2", "pd2: see the note");

        var simulated = await kernel.Kernel.SimulateAsync(NoReason, CommandPlan.Of(credit), Ct);
        var executed = await kernel.Kernel.ExecuteAsync(NoReason, CommandPlan.Of(credit), Ct);

        Assert.Empty(simulated.Errors);
        Assert.True(executed.Committed, Canon.Json(executed.Errors));
        Assert.Equal("pd2: see the note", (await kernel.StateAsync<ThingDone>(ReasonTestModule.Thing("k2")))?.Reason);
        var audit = Assert.Single(await kernel.History.FindAuditAsync(Ctx.Tenant, [credit.CommandId], Ct));
        Assert.Equal("pd2: see the note", audit.Provenance.Reason);
        Assert.Equal("pd2: see the note", ((CreditThing)audit.Command).Reason);
    }
}

public sealed class InMemorySealedReasonMemberScenarios() : SealedReasonMemberScenarios(new InMemoryKernelFactory());

[Collection(PostgresCollectionDefinition.Name)]
public sealed class PostgresSealedReasonMemberScenarios(PostgresServer server) : SealedReasonMemberScenarios(new PostgresKernelFactory(server));
