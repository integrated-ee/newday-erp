using CsCheck;
using static NewDay.Kernel.Postgres.Tests.FollowUpPolicyKit;
using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;
using static NewDay.Kernel.Postgres.Tests.PolicyFactsKit;
using static NewDay.Kernel.Postgres.Tests.PolicyKit;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>
/// Spec docs/specs/policy-order-totals.md (#566) invariants POT-P2 to POT-P5 on G-PAY, on both kernels (PostgreSQL with
/// fewer iterations). The expected facts are computed here from the G-PAY definition (total = amount + fee, tier = the
/// reference's first three characters), independently of the implementation.
/// </summary>
public abstract class PolicyFactsProperties(IKernelFactory factory, PolicyClock clock, long iterations)
{
    private static readonly decimal[] Amounts = [1m, 50m, 95m, 96m, 100m, 100.01m, 250m];

    private static readonly decimal[] Fees = [0m, 0.01m, 4m, 5m, 60m];

    private static readonly string?[] References = [null, "INV-1", "ORD-2"];

    private static readonly string[] Accounts = ["A", "B"];

    private static readonly string?[] PayloadConditions = [null, "payload.amount > 99.0", "payload.account == 'A'"];

    private async Task<IKernelUnderTest> StartAsync(bool facts = true, params PolicyRule[] rules)
    {
        clock.Now = At;
        var kernel = await factory.StartFactsKernelAsync(facts);
        if (rules.Length > 0)
        {
            await kernel.SetPolicyAsync(rules);
        }

        return kernel;
    }

    /// <summary>A payment or a batch of one or two payments, with fixed ids so two kernels run the very same plan.</summary>
    private static Command MakeCommand((int Kind, int Amount, int Account, int Reference) c) => c.Kind switch
    {
        0 => new Pay(Id(), Accounts[c.Account], Amounts[c.Amount], References[c.Reference]),
        1 => Batch(E(Accounts[c.Account], Amounts[c.Amount], References[c.Reference])),
        _ => Batch(E(Accounts[c.Account], Amounts[c.Amount], References[c.Reference]), E(Accounts[1 - c.Account], Amounts[(c.Amount + 3) % Amounts.Length])),
    };

    private static readonly Gen<(int Kind, int Amount, int Account, int Reference)> GenCommand =
        Gen.Select(Gen.Int[0, 2], Gen.Int[0, Amounts.Length - 1], Gen.Int[0, 1], Gen.Int[0, References.Length - 1]);

    /// <summary>The payments a plan runs, in step order, as the G-PAY batch reactor adds them (no hold, forward or default set).</summary>
    private static Pay[] Payments(IEnumerable<Command> commands) =>
        [.. commands.SelectMany(c => c switch
        {
            Pay p => [p],
            PayBatch b => b.Entries.Select((e, i) => new Pay(PayId(b, i), e.Account, e.Amount, e.Reference)),
            _ => Array.Empty<Pay>(),
        })];

    /// <summary>The facts the spec gives for the payments of a plan, in step order.</summary>
    private static (Guid Id, decimal Total, string? Tier)[] ExpectedFacts(IEnumerable<Command> commands, IReadOnlyDictionary<string, decimal> fees) =>
        [.. Payments(commands).Select(p =>
        {
            var expected = PayFacts.Expected(p.Amount, fees.GetValueOrDefault(p.Account), p.Reference);
            return (p.CommandId, expected.Total, expected.Tier);
        })];

    [Fact]
    public Task POT_P2_with_no_facts_rule_for_the_actor_the_outcome_equals_the_outcome_without_facts() =>
        Gen.Select(Gen.Int[0, 2].Array[0, 3], Gen.Int[0, PayloadConditions.Length - 1].Array[0, 2], Gen.Int[0, 3].Array[0, 2], GenCommand.Array[1, 3].Array[1, 3]).SampleAsync(
            async sample =>
            {
                // [INVARIANT] POT-P2: kernel A declares facts and has the payload rules plus derived rules for other actors
                // (persons, plugins, agent-2); kernel B has no facts declaration and the payload rules only. Every plan of
                // Bot gives the same Policy, steps, events and read sets on both, and no facts are derived on A.
                var (feeIndexes, payloadRules, levels, plans) = sample;
                PolicyRule[] payload = [.. payloadRules.Select((c, i) => Rule("p" + i, ActorKind.Agent, PayName, levels.Length == 0 ? AutonomyLevel.AutoRunSilent : (AutonomyLevel)levels[i % levels.Length], PayloadConditions[c]))];
                PolicyRule[] common = payload.Length == 0 ? [Rule("none", ActorKind.Person, "memo-test.write", AutonomyLevel.AutoRunSilent)] : payload;
                PolicyRule[] others =
                [
                    Rule("d-person", ActorKind.Person, PayName, AutonomyLevel.ApprovalRequired, "derived.total > 0.0"),
                    Rule("d-plugin", ActorKind.Plugin, PayName, AutonomyLevel.SuggestOnly, "derived.tier == 'INV'"),
                    Rule("d-agent-2", ActorKind.Agent, PayName, AutonomyLevel.SuggestOnly, "derived.total > 0.0", "agent-2"),
                ];

                // Each kernel saves its record once, so both decisions read policy version 1.
                await using var a = await StartAsync(true, [.. common, .. others]);
                await using var b = await StartAsync(false, common);
                foreach (var (index, fee) in feeIndexes.Select((f, i) => (i, Fees[f])))
                {
                    var command = SetFee(Accounts[index % 2], fee);
                    await a.GivenAsync(Ann, command);
                    await b.GivenAsync(Ann, command);
                }

                foreach (var descriptors in plans)
                {
                    var plan = CommandPlan.Of([.. descriptors.Select(MakeCommand)]);
                    var ra = await a.Kernel.ExecuteAsync(Bot, plan, Ct);
                    var rb = await b.Kernel.ExecuteAsync(Bot, plan, Ct);

                    Assert.Equal(FullDecision(rb.Policy), FullDecision(ra.Policy));
                    Assert.Equal(Canon.Steps(rb), Canon.Steps(ra));
                    Assert.Equal(rb.Committed, ra.Committed);
                    Assert.Equal(rb.Steps.Select(ReadsOf).Select(r => Canon.Json(r)), ra.Steps.Select(ReadsOf).Select(r => Canon.Json(r)));
                    Assert.All(ra.Steps.Select(s => s.Command).OfType<Pay>(), p => Assert.Equal(0, PayFacts.Derived(p.CommandId)));
                }
            },
            iter: iterations,
            threads: 1);

    [Fact]
    public Task POT_P3_simulate_equals_commit_with_facts() =>
        Gen.Select(Gen.Int[0, Fees.Length - 1].Array[2], Gen.Int[0, 3], GenCommand.Array[1, 3].Array[1, 4]).SampleAsync(
            async sample =>
            {
                // [INVARIANT] POT-P3: random fees and plans under facts rules at random levels: simulate decides as execute
                // (Policy, steps), writes nothing; an approval-required plan stores exactly the facts the spec gives for its
                // pay steps, in step order; an approval's simulate equals its execution.
                var (fees, threshold, plans) = sample;
                var level = (AutonomyLevel)(threshold % 2 == 0 ? 1 : 0);
                await using var kernel = await StartAsync(true, Rule("facts", ActorKind.Agent, PayName, level, "derived.total > 100.0 || derived.tier == 'INV'"));
                var feeOf = new Dictionary<string, decimal>(StringComparer.Ordinal) { ["A"] = Fees[fees[0]], ["B"] = Fees[fees[1]] };
                await kernel.GivenAsync(Ann, SetFee("A", feeOf["A"]), SetFee("B", feeOf["B"]));

                foreach (var descriptors in plans)
                {
                    var commands = descriptors.Select(MakeCommand).ToArray();
                    var before = await kernel.WrittenAsync();
                    var simulated = await kernel.Kernel.SimulateAsync(Bot, CommandPlan.Of(commands), Ct);
                    Assert.Equal(before, await kernel.WrittenAsync());
                    var executed = await kernel.Kernel.ExecuteAsync(Bot, CommandPlan.Of(commands), Ct);

                    Assert.Equal(FullDecision(executed.Policy), FullDecision(simulated.Policy));
                    Assert.Equal(Canon.Steps(executed), Canon.Steps(simulated));
                    var expected = ExpectedFacts(commands, feeOf);
                    var wanted = expected.Any(f => f.Total > 100m || f.Tier == "INV");
                    Assert.Equal(wanted ? level : null, executed.Policy?.Level);
                    if (executed.Policy?.ApprovalId is { } approvalId)
                    {
                        var stored = StoredFactsOf(await kernel.RequestedAsync(approvalId));
                        Assert.Equal(expected.Length, stored.Length);
                        for (var i = 0; i < expected.Length; i++)
                        {
                            AssertPayFacts(stored[i], expected[i].Id, expected[i].Total, expected[i].Tier);
                        }

                        var approve = CommandPlan.Of(new ApproveApproval(Id(), approvalId));
                        var simulatedApproval = await kernel.Kernel.SimulateAsync(Ben, approve, Ct);
                        var approved = await kernel.Kernel.ExecuteAsync(Ben, approve, Ct);
                        Assert.True(approved.Committed, Canon.Json(approved.Errors));
                        Assert.Equal(Canon.Steps(approved), Canon.Steps(simulatedApproval));
                    }
                }
            },
            iter: iterations,
            threads: 1);

    [Fact]
    public Task POT_P4_an_approval_commits_only_the_facts_it_showed() =>
        Gen.Select(Gen.Int[0, Amounts.Length - 1], Gen.Int[0, Fees.Length - 1], Gen.Select(Gen.Int[0, 2], Gen.Int[0, Fees.Length]).Array[0, 4], Gen.Int[0, References.Length - 1]).SampleAsync(
            async sample =>
            {
                // [INVARIANT] POT-P4: Bot's payment from A is held by a facts rule that always matches (it shows the facts).
                // Then random fee changes on A or B (index Fees.Length is -1.00: a derivation that throws), interleaved with
                // approve attempts by Ben. An approve commits exactly when A's fee now gives the stored total; otherwise it is
                // refused (facts-changed, or policy-facts-failed for a negative fee) and writes nothing.
                var (amountIndex, feeIndex, actions, referenceIndex) = sample;
                await using var kernel = await StartAsync(true, Rule("show", ActorKind.Agent, PayName, AutonomyLevel.ApprovalRequired, "derived.total >= 0.0"));
                var feeA = Fees[feeIndex];
                await kernel.GivenAsync(Ann, SetFee("A", feeA));
                var pay = new Pay(Id(), "A", Amounts[amountIndex], References[referenceIndex]);
                var held = await kernel.Kernel.ExecuteAsync(Bot, CommandPlan.Of(pay), Ct);
                var approvalId = held.Policy?.ApprovalId ?? throw new InvalidOperationException(Canon.Json(held.Errors));
                var storedTotal = pay.Amount + feeA;

                var approved = false;
                foreach (var (what, fee) in actions.Append((2, 0)))
                {
                    if (what < 2)
                    {
                        var value = fee == Fees.Length ? -1m : Fees[fee];
                        await kernel.GivenAsync(Ann, SetFee(Accounts[what], value));
                        if (what == 0)
                        {
                            feeA = value;
                        }

                        continue;
                    }

                    var before = await kernel.WrittenAsync();
                    var result = await kernel.ApproveAsync(Ben, approvalId);
                    if (approved)
                    {
                        Assert.False(result.Committed && !result.Duplicate, "An approved approval must not run again.");
                        continue;
                    }

                    if (feeA < 0m)
                    {
                        Assert.False(result.Committed);
                        Assert.Equal(FactsFailed, Assert.Single(result.Errors).Code);
                        Assert.Equal(before, await kernel.WrittenAsync());
                    }
                    else if (pay.Amount + feeA == storedTotal)
                    {
                        Assert.True(result.Committed, Canon.Json(result.Errors));
                        approved = true;
                    }
                    else
                    {
                        Assert.False(result.Committed);
                        var error = Assert.Single(result.Errors);
                        Assert.Equal((FactsChanged, "total"), (error.Code, Arg(error, "fact")));
                        Assert.Equal(before, await kernel.WrittenAsync());
                    }
                }

                var paid = await kernel.EventsOfAsync<Paid>();
                Assert.Equal(approved ? 1 : 0, paid.Count);
                Assert.Equal(approved ? ApprovalStatus.Approved : ApprovalStatus.Pending, (await kernel.ApprovalAsync(approvalId)).Status);
            },
            iter: iterations,
            threads: 1);

    [Fact]
    public Task POT_P5_the_same_plan_on_the_same_state_gives_the_same_facts_policy_and_approval_id_and_replay_rebuilds_them() =>
        Gen.Select(Gen.Int[0, Fees.Length - 1].Array[2], GenCommand.Array[1, 3]).SampleAsync(
            async sample =>
            {
                // [INVARIANT] POT-P5
                var (fees, descriptors) = sample;
                var commands = descriptors.Select(MakeCommand).ToArray();
                var results = new List<(string Decision, string Facts)>();
                for (var run = 0; run < 2; run++)
                {
                    await using var kernel = await StartAsync(true, FeeBig);
                    await kernel.GivenAsync(Ann, SetFee("A", Fees[fees[0]]), SetFee("B", Fees[fees[1]]));
                    var result = await kernel.Kernel.ExecuteAsync(Bot, CommandPlan.Of(commands), Ct);
                    var facts = result.Policy?.ApprovalId is { } id ? Canon.Json(FactsOf(await kernel.RequestedAsync(id))) : "none";
                    results.Add((FullDecision(result.Policy), facts));

                    static string Of(IReadOnlyDictionary<StreamId, StreamSnapshot> streams) => Canon.Streams(streams
                        .Where(s => s.Key.Category == Approvals.Category || s.Key.Category.StartsWith("pay-test.", StringComparison.Ordinal))
                        .ToDictionary(s => s.Key, s => s.Value));
                    Assert.Equal(Of(await kernel.StreamsAsync()), Of(await kernel.ReplayAsync()));
                }

                Assert.Equal(results[0], results[1]);
            },
            iter: iterations,
            threads: 1);
}

public sealed class InMemoryPolicyFactsProperties() : PolicyFactsProperties(Build(out var clock), clock, 60)
{
    private static InMemoryKernelFactory Build(out PolicyClock clock)
    {
        clock = new PolicyClock();
        return new InMemoryKernelFactory(clock);
    }
}

[Collection(PostgresCollectionDefinition.Name)]
public sealed class PostgresPolicyFactsProperties(PostgresServer server) : PolicyFactsProperties(Build(server, out var clock), clock, 5)
{
    private static PostgresKernelFactory Build(PostgresServer server, out PolicyClock clock)
    {
        clock = new PolicyClock();
        return new PostgresKernelFactory(server, new PostgresKernelOptions { Time = clock });
    }
}
