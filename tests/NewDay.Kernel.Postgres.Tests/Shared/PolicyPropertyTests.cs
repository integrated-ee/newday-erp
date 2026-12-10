using CsCheck;
using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;
using static NewDay.Kernel.Postgres.Tests.PolicyKit;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>
/// Spec docs/specs/slice-4/policy-engine.md invariants PE-P1, PE-P2, PE-P3 and PE-P4, for random rule sets, plans,
/// actors (agents, a plugin, the system), provenance (none, a document, unvouched, vouched) and decisions, on both
/// kernels. The expected ladder level is computed here, independently, from the spec's decision 4 (most specific,
/// then most restrictive) and decision 7 (bank account data fails closed for agents and plugins; other classes need a
/// document source).
/// </summary>
public abstract class PolicyProperties(IKernelFactory factory, PolicyClock clock, long iterations)
{
    private static readonly string[] Patterns = ["*", "pay-test.*", "pay-test.pay", "pay-test.note", "pay-test.change-bank", "pay-test.change-address", "memo-test.write"];

    private static readonly string?[] Conditions = [null, "payload.amount < 2000.0", "payload.amount >= 2000.0", "payload.account == 'A'"];

    private static readonly decimal[] Amounts = [10m, 1999.99m, 2000m, 5000m];

    private static readonly ActorKind[] Kinds = [ActorKind.Agent, ActorKind.Agent, ActorKind.Plugin, ActorKind.Person];

    private static readonly string?[] ActorIds = [null, null, "agent-1", "agent-2"];

    /// <summary>The actors that submit plans: Bot (for Ann), Bot2 (for Ben), a plugin and the system. Cy approves.</summary>
    private static CommandContext Submitter(int index) => index switch
    {
        0 => Bot,
        1 => Bot2,
        2 => Plug,
        _ => Sys,
    };

    /// <summary>
    /// Provenance: 0 none (an agent: its reason only, unvouched and without sources, as MCP and REST give it since #368),
    /// 1 an email, 2 an unvouched event, 3 a vouched event, 4 a vouched email.
    /// </summary>
    private static CommandContext WithProvenance(CommandContext context, int provenance) => provenance switch
    {
        0 => context with { Provenance = context.Actor.Kind == ActorKind.Agent ? new Provenance(NewDay.Kernel.Testing.TestContexts.Reason) : null },
        1 => context.From("email"),
        2 => context.From("event"),
        3 => context.Vouched("event"),
        _ => context.Vouched("email"),
    };

    // --- The oracle ---------------------------------------------------------------------------------------------------

    private static bool Matches(string pattern, string name) =>
        pattern == "*" || pattern == name || (pattern.EndsWith(".*", StringComparison.Ordinal) && name.StartsWith(pattern[..^1], StringComparison.Ordinal));

    private static int Specificity(PolicyRule rule) =>
        (rule.Command == "*" ? 0 : rule.Command.EndsWith(".*", StringComparison.Ordinal) ? 1 : 2) * 2 + (rule.ActorId is null ? 0 : 1);

    private static bool Holds(string? condition, Command command) => condition switch
    {
        null => true,
        "payload.amount < 2000.0" => command is Pay p && p.Amount < 2000m,
        "payload.amount >= 2000.0" => command is Pay p && p.Amount >= 2000m,
        "payload.account == 'A'" => command is Pay p && p.Account == "A",
        _ => throw new ArgumentOutOfRangeException(nameof(condition)),
    };

    /// <summary>The rule level of one command for an actor, or null when no rule matches (decision 4).</summary>
    public static AutonomyLevel? RuleLevel(IReadOnlyList<PolicyRule> rules, Actor actor, Command command)
    {
        var name = ContractNameAttribute.Of(command.GetType())!;
        var candidates = rules
            .Where(r => r.ActorKind == actor.Kind && (r.ActorId is null || r.ActorId == actor.Id) && Matches(r.Command, name) && Holds(r.Condition, command))
            .ToArray();
        if (candidates.Length == 0)
        {
            return null;
        }

        var best = candidates.Max(Specificity);
        return candidates.Where(r => Specificity(r) == best).Min(r => r.Level);
    }

    private static bool NamesDocument(Provenance? provenance) =>
        provenance?.Sources.Any(s => ConsequenceClasses.DocumentSourceKinds.Contains(s.Kind)) == true;

    /// <summary>Decision 7 a: marked bank account and (if it has one) a non-empty bankAccounts member. The test commands have none.</summary>
    private static bool CarriesBankAccount(Command command) => ConsequenceClasses.Of(command.GetType()).Contains(ConsequenceClass.BankAccount);

    /// <summary>Decision 7: whether a consequence class raises this command to approval required.</summary>
    public static bool Raised(Actor actor, Provenance? provenance, Command command) =>
        ConsequenceClasses.Of(command.GetType()).Count > 0
        && actor.Kind switch
        {
            ActorKind.Agent or ActorKind.Plugin when CarriesBankAccount(command) => !(provenance is { Vouched: true } && !NamesDocument(provenance)),
            ActorKind.Agent or ActorKind.Plugin => NamesDocument(provenance),
            ActorKind.System => NamesDocument(provenance),
            _ => false,
        };

    /// <summary>One command's level, or null when neither a rule nor a consequence class applies.</summary>
    public static AutonomyLevel? Level(IReadOnlyList<PolicyRule> rules, Actor actor, Provenance? provenance, Command command)
    {
        var rule = RuleLevel(rules, actor, command);
        return Raised(actor, provenance, command)
            ? (AutonomyLevel)Math.Min((int)(rule ?? AutonomyLevel.AutoRunSilent), (int)AutonomyLevel.ApprovalRequired)
            : rule;
    }

    /// <summary>The plan's level: the most restrictive of its commands, unmatched ones counting as auto-run silent; null when none applied.</summary>
    public static AutonomyLevel? PlanLevel(IReadOnlyList<PolicyRule> rules, CommandContext context, IReadOnlyList<Command> commands)
    {
        var levels = commands.Select(c => Level(rules, context.Actor, context.Provenance, c)).ToArray();
        return levels.All(l => l is null) ? null : levels.Min(l => l ?? AutonomyLevel.AutoRunSilent);
    }

    // --- Generators ---------------------------------------------------------------------------------------------------

    private static readonly Gen<PolicyRule> GenRule =
        Gen.Select(Gen.Int[0, Kinds.Length - 1], Gen.Int[0, Patterns.Length - 1], Gen.Int[0, 3], Gen.Int[0, Conditions.Length - 1], Gen.Int[0, ActorIds.Length - 1], (k, c, l, cond, a) =>
            new PolicyRule(
                "r",
                Kinds[k],
                Patterns[c],
                (AutonomyLevel)l,
                Patterns[c] == "pay-test.pay" ? Conditions[cond] : null,
                Kinds[k] == ActorKind.Agent ? ActorIds[a] : null));

    private static readonly Gen<PolicyRule[]> GenRules =
        GenRule.Array[0, 6].Select(rules => rules.Select((r, i) => r with { Code = "r" + i }).ToArray());

    /// <summary>A command: kind 0 pay (amount index, account 0 = A, 1 = B), 1 note, 2 memo, 3 bank change, 4 address change.</summary>
    private static readonly Gen<(int Kind, int Amount, int Account)> GenCommand =
        Gen.Select(Gen.Int[0, 4], Gen.Int[0, Amounts.Length - 1], Gen.Int[0, 1]);

    private static Command Make((int Kind, int Amount, int Account) c) => c.Kind switch
    {
        0 => new Pay(Id(), c.Account == 0 ? "A" : "B", Amounts[c.Amount]),
        1 => new WriteNote(Id(), "n", "x"),
        2 => new WriteMemo(Id(), "m", "x"),
        3 => new ChangeBank(Id(), c.Account == 0 ? "V" : "W", "EE382200221020145685"),
        _ => new ChangeAddress(Id(), c.Account == 0 ? "V" : "W", "Riia 1, Tartu"),
    };

    /// <summary>A plan: its submitter, its provenance, 1–2 commands, and what Cy then does if it waits (0 nothing, 1 approve, 2 reject).</summary>
    private static readonly Gen<(int Actor, int Provenance, (int Kind, int Amount, int Account)[] Commands, int Then)> GenPlan =
        Gen.Select(Gen.Int[0, 3], Gen.Int[0, 4], GenCommand.Array[1, 2], Gen.Int[0, 2]);

    private async Task<IKernelUnderTest> StartAsync(PolicyRule[] rules)
    {
        clock.Now = At;
        var kernel = await factory.StartPolicyKernelAsync();
        await kernel.SetPolicyAsync(rules);
        return kernel;
    }

    /// <summary>The audit records of every module command that committed, from the log.</summary>
    private static async Task<IReadOnlyList<AuditRecord>> ModuleAuditAsync(IKernelUnderTest kernel)
    {
        var ids = (await kernel.LogAsync())
            .Where(e => e.ContractName.StartsWith("pay-test.", StringComparison.Ordinal) || e.ContractName.StartsWith("memo-test.", StringComparison.Ordinal))
            .Select(e => e.CommandId)
            .Distinct()
            .ToArray();
        return ids.Length == 0 ? [] : await kernel.History.FindAuditAsync(Ctx.Tenant, ids, Ct);
    }

    private static async Task AssertReplayAsync(IKernelUnderTest kernel)
    {
        static string Of(IReadOnlyDictionary<StreamId, StreamSnapshot> streams) => Canon.Streams(streams
            .Where(s => s.Key.Category is Approvals.Category or Notices.Category || s.Key.Category.StartsWith("pay-test.", StringComparison.Ordinal) || s.Key.Category.StartsWith("memo-test.", StringComparison.Ordinal))
            .ToDictionary(s => s.Key, s => s.Value));
        Assert.Equal(Of(await kernel.StreamsAsync()), Of(await kernel.ReplayAsync()));
    }

    // --- Properties ---------------------------------------------------------------------------------------------------

    [Fact]
    public Task PE_P1_and_PE_P3_no_command_commits_above_its_ladder_level_and_simulate_decides_as_commit() =>
        Gen.Select(GenRules, GenPlan.Array[1, 6]).SampleAsync(
            async sample =>
            {
                // [INVARIANT] PE-P1, PE-P3, PE-P4
                var (rules, plans) = sample;
                await using var kernel = await StartAsync(rules);
                var approvedPlans = new HashSet<Guid>();
                foreach (var (actorIndex, provenance, descriptors, then) in plans)
                {
                    var context = WithProvenance(Submitter(actorIndex), provenance);
                    var commands = descriptors.Select(Make).ToArray();
                    var plan = CommandPlan.Of(commands);
                    var expected = PlanLevel(rules, context, commands);

                    var simulated = await kernel.Kernel.SimulateAsync(context, plan, Ct);
                    var executed = await kernel.Kernel.ExecuteAsync(context, plan, Ct);

                    var what = $"{context.Actor.Id} with provenance {provenance}: [{string.Join(", ", commands.Select(c => ContractNameAttribute.Of(c.GetType())))}]";
                    Assert.True(Decision(executed.Policy) == Decision(simulated.Policy), $"{what}: simulate {Decision(simulated.Policy)}, execute {Decision(executed.Policy)}");
                    Assert.Equal(Canon.Steps(executed), Canon.Steps(simulated));
                    Assert.True(expected == executed.Policy?.Level, $"{what}: expected {expected?.ToString() ?? "no decision"}, got {executed.Policy?.Level.ToString() ?? "no decision"} {Canon.Json(executed.Errors)}");
                    Assert.Equal(expected is null or AutonomyLevel.AutoRunSilent or AutonomyLevel.AutoRunWithNotice, executed.Committed);
                    Assert.Equal(expected == AutonomyLevel.AutoRunWithNotice, executed.Policy?.NoticeId is not null);
                    Assert.Equal(expected == AutonomyLevel.ApprovalRequired, executed.Policy?.ApprovalId is not null);

                    if (executed.Policy?.ApprovalId is { } approvalId && then > 0)
                    {
                        var decide = then == 1 ? (Command)new ApproveApproval(Id(), approvalId) : new RejectApproval(Id(), approvalId, RejectionReason.NotNeeded);
                        var decided = await kernel.Kernel.ExecuteAsync(Cy, CommandPlan.Of(decide), Ct);
                        Assert.True(decided.Committed, Canon.Json(decided.Errors));
                        if (then == 1)
                        {
                            approvedPlans.Add(plan.PlanId);
                        }
                    }
                }

                // Every module command that committed for a non-person either had an auto-run level, or waited for
                // approval and was approved by a person; nothing suggest-only ever committed.
                var requested = (await kernel.LogAsync()).Where(e => e.Event is ApprovalRequested).Select(e => (ApprovalRequested)e.Event).ToArray();
                var audits = await ModuleAuditAsync(kernel);
                foreach (var audit in audits.Where(a => a.Actor.Kind is not ActorKind.Person))
                {
                    var given = audit.Provenance.Sources.Count == 0 && audit.Provenance.Reason is null && !audit.Provenance.Vouched ? null : audit.Provenance;
                    var level = Level(rules, audit.Actor, given, audit.Command) ?? AutonomyLevel.AutoRunSilent;
                    Assert.NotEqual(AutonomyLevel.SuggestOnly, level);
                    if (audit.PolicyDecisions.Any(d => d.Outcome == PolicyOutcome.RequireApproval))
                    {
                        // Ran through an approval Cy gave, of a stored plan approved in this run, keeping its on-behalf-of.
                        var request = Assert.Single(requested, r => r.Steps.Any(s => s.Input.GetProperty("commandId").GetGuid() == audit.CommandId));
                        Assert.Contains(request.PlanId, approvedPlans);
                        Assert.Equal(request.OnBehalfOf, audit.OnBehalfOf);
                        Assert.Contains(audit.PolicyDecisions, d => d.Approver == CyActor);
                    }
                    else
                    {
                        Assert.True(
                            level is AutonomyLevel.AutoRunSilent or AutonomyLevel.AutoRunWithNotice,
                            $"{audit.CommandName} by {audit.Actor.Id} committed at level {level} without an approval.");
                    }
                }

                // Every approved plan's commands committed (once), every other stored plan's never.
                foreach (var request in requested)
                {
                    var ids = request.Steps.Select(s => s.Input.GetProperty("commandId").GetGuid()).ToHashSet();
                    Assert.Equal(approvedPlans.Contains(request.PlanId) ? ids.Count : 0, audits.Count(a => ids.Contains(a.CommandId)));
                }

                await AssertReplayAsync(kernel);
            },
            iter: iterations,
            threads: 1);

    [Fact]
    public Task PE_P2_an_approval_runs_exactly_the_stored_plan_once_whatever_people_and_agents_do()
    {
        // [INVARIANT] PE-P2: random sequences of approve and reject by Ann (for whom the agent works), Ben, Cy and the
        // agents, and retries of the original plan. The two stored commands commit at most once, only after
        // approval.approved, with exactly the stored payloads and ids, never after approval.rejected, never by Ann's
        // approval, and the receipt series has no gap.
        CommandContext[] deciders = [Ann, Ben, Cy, Bot, Bot2];
        return Gen.Select(Gen.Int[0, deciders.Length - 1], Gen.Int[0, 2]).Array[1, 10].SampleAsync(
            async actions =>
            {
                await using var kernel = await StartAsync([Rule("approve", ActorKind.Agent, "*", AutonomyLevel.ApprovalRequired)]);
                var pay = new Pay(Id(), "A", 42m, "INV-1");
                var memo = new WriteMemo(Id(), "m", "for INV-1");
                var plan = CommandPlan.Of(pay, memo);
                var first = await kernel.Kernel.ExecuteAsync(Bot, plan, Ct);
                var approvalId = first.Policy?.ApprovalId ?? throw new InvalidOperationException(Canon.Json(first.Errors));

                foreach (var (who, what) in actions)
                {
                    var context = deciders[who];
                    var result = what switch
                    {
                        0 => await kernel.Kernel.ExecuteAsync(context, CommandPlan.Of(new ApproveApproval(Id(), approvalId)), Ct),
                        1 => await kernel.Kernel.ExecuteAsync(context, CommandPlan.Of(new RejectApproval(Id(), approvalId, RejectionReason.Suspicious)), Ct),
                        _ => await kernel.Kernel.ExecuteAsync(Bot, plan, Ct),
                    };
                    Assert.True(result.Errors.All(e => !e.Code.StartsWith("kernel.", StringComparison.Ordinal)), Canon.Json(result.Errors));
                    if (what == 0 && context.Actor == AnnActor)
                    {
                        Assert.False(result.Committed && !result.Duplicate, "Ann approved her own agent's request.");
                    }
                }

                var log = (await kernel.LogAsync()).ToList();
                var approvedAt = log.FindIndex(e => e.Event is ApprovalApproved);
                var rejectedAt = log.FindIndex(e => e.Event is ApprovalRejected);
                var paid = log.Where(e => e.Event is Paid).ToArray();
                var memos = log.Where(e => e.Event is MemoWritten).ToArray();
                Assert.True(approvedAt < 0 || rejectedAt < 0, "An approval is approved or rejected, never both.");
                Assert.Single(log, e => e.Event is ApprovalRequested);
                if (approvedAt >= 0)
                {
                    Assert.NotEqual(AnnActor, ((ApprovalApproved)log[approvedAt].Event).Approver);
                    var p = Assert.Single(paid);
                    var m = Assert.Single(memos);
                    Assert.Equal((pay.CommandId, memo.CommandId), (p.CommandId, m.CommandId));
                    Assert.Equal(Canon.Json(new Paid("A", 42m, "R-1", "INV-1")), Canon.Json(p.Event));
                    Assert.Equal(Canon.Json(new MemoWritten("m", "for INV-1")), Canon.Json(m.Event));
                    Assert.True(log.IndexOf(p) > approvedAt, "The stored commands commit after approval.approved.");
                    Assert.Equal(1L, await kernel.LastSequenceAsync(Ctx.Company, PayTestModule.ReceiptSeries));
                    Assert.Single(await kernel.History.FindAuditAsync(Ctx.Tenant, [pay.CommandId], Ct));
                }
                else
                {
                    Assert.Empty(paid);
                    Assert.Empty(memos);
                    Assert.Equal(0L, await kernel.LastSequenceAsync(Ctx.Company, PayTestModule.ReceiptSeries));
                }

                await AssertReplayAsync(kernel);
            },
            iter: iterations,
            threads: 1);
    }
}

public sealed class InMemoryPolicyProperties() : PolicyProperties(Build(out var clock), clock, 150)
{
    private static InMemoryKernelFactory Build(out PolicyClock clock)
    {
        clock = new PolicyClock();
        return new InMemoryKernelFactory(clock);
    }
}

[Collection(PostgresCollectionDefinition.Name)]
public sealed class PostgresPolicyProperties(PostgresServer server) : PolicyProperties(Build(server, out var clock), clock, 12)
{
    private static PostgresKernelFactory Build(PostgresServer server, out PolicyClock clock)
    {
        clock = new PolicyClock();
        return new PostgresKernelFactory(server, new PostgresKernelOptions { Time = clock });
    }
}
