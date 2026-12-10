using CsCheck;
using static NewDay.Kernel.Postgres.Tests.FollowUpPolicyKit;
using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;
using static NewDay.Kernel.Postgres.Tests.PolicyKit;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>
/// Spec docs/specs/reactor-follow-up-policy.md invariants FP-P1 to FP-P7 for random rule sets, submitters, provenance
/// and reactor trees of depth 0–3 (pay, note and bank change: 0; batch: 1; relay: 2; relay of a relay: 3), on both
/// kernels. The final plan, each command's ladder level and the follow-up that names the decision are computed here,
/// independently, from the G-PAY reactors and the spec's decisions 1, 3, 6 and 10 (rule matching and consequence classes
/// reuse the policy-engine oracle of <see cref="PolicyProperties"/>).
/// </summary>
public abstract class FollowUpPolicyProperties(IKernelFactory factory, PolicyClock clock, long iterations)
{
    private static readonly string[] Patterns = ["*", "pay-test.*", "pay-test.pay", "pay-test.batch", "pay-test.relay", "pay-test.correct", "pay-test.change-bank", "pay-test.note"];

    // The conditions the policy-engine oracle evaluates (PolicyProperties.Holds), on pay-test.pay only.
    private static readonly string?[] Conditions = [null, "payload.amount < 2000.0", "payload.amount >= 2000.0", "payload.account == 'A'"];

    private static readonly decimal[] Amounts = [10m, 1999.99m, 2000m, 5000m];

    private static readonly ActorKind[] Kinds = [ActorKind.Agent, ActorKind.Agent, ActorKind.Plugin, ActorKind.Person];

    private static readonly string?[] ActorIds = [null, null, "agent-1", "agent-2"];

    private static readonly string[] Governance = ["approval.approve", "approval.reject", "policy.update", "notice.dismiss", "approval.request"];

    private static CommandContext Submitter(int index) => index switch
    {
        0 => Bot,
        1 => Bot2,
        2 => Plug,
        3 => Sys,
        _ => Ann,
    };

    /// <summary>0 none (an agent keeps its reason), 1 an email, 2 an unvouched event, 3 a vouched event, 4 a vouched email.</summary>
    private static CommandContext WithProvenance(CommandContext context, int provenance) => provenance switch
    {
        0 => context with { Provenance = context.Actor.Kind == ActorKind.Agent ? new Provenance(NewDay.Kernel.Testing.TestContexts.Reason) : null },
        1 => context.From("email"),
        2 => context.From("event"),
        3 => context.Vouched("event"),
        _ => context.Vouched("email"),
    };

    // --- The oracle ---------------------------------------------------------------------------------------------------

    /// <summary>A command of the final plan: the command as its reactor returned it, and the submitted command it descends from.</summary>
    private sealed record PlannedStep(Command Command, Command Root, bool FollowUp);

    /// <summary>A command and its follow-ups in step order, exactly as the G-PAY reactors add them with no hold, forward or default set.</summary>
    private static IEnumerable<Command> Expand(Command command)
    {
        yield return command;
        var tenant = Ctx.Tenant;
        IEnumerable<Command> children = command switch
        {
            PayBatch b =>
            [
                .. b.Entries.Select((e, i) => (Command)new Pay(PayFollowUps.PaymentId(tenant, b.CommandId, i), e.Account, e.Amount, e.Reference)),
                .. b.Correct ? [new CorrectBatch(PayFollowUps.CorrectionId(tenant, b.CommandId), "correct-" + b.CommandId.ToString("N"))] : Array.Empty<Command>(),
                .. b.ChangeBankIban is { } iban ? [new ChangeBank(PayFollowUps.BankChangeId(tenant, b.CommandId), b.Entries[0].Account, iban)] : Array.Empty<Command>(),
            ],
            Relay r when r.Hops > 0 => [new Relay(PayFollowUps.RelayHopId(tenant, r.CommandId), r.Account, r.Amount, r.Correct, r.Reason, r.Hops - 1, r.BatchKey)],
            Relay r => [new PayBatch(PayFollowUps.RelayBatchId(tenant, r.CommandId, r.BatchKey), [new BatchEntry(r.Account, r.Amount)], r.Correct)],
            _ => [],
        };
        foreach (var child in children)
        {
            foreach (var c in Expand(child))
            {
                yield return c;
            }
        }
    }

    private static PlannedStep[] FinalPlan(IReadOnlyList<Command> submitted) =>
        [.. submitted.SelectMany(root => Expand(root).Select((c, i) => new PlannedStep(c, root, i > 0)))];

    /// <summary>The plan's level over every command of the final plan (decision 1), and the follow-up that names it (decision 6).</summary>
    private static (AutonomyLevel? Level, PolicyFollowUp? FollowUp) Expect(IReadOnlyList<PolicyRule> rules, CommandContext context, PlannedStep[] plan)
    {
        var levels = plan.Select(s => PolicyProperties.Level(rules, context.Actor, context.Provenance, s.Command)).ToArray();
        if (levels.All(l => l is null))
        {
            return (null, null);
        }

        var level = levels.Min(l => l ?? AutonomyLevel.AutoRunSilent);
        if (plan.Where((s, i) => !s.FollowUp && levels[i] == level).Any())
        {
            return (level, null);
        }

        var first = plan.Where((s, i) => s.FollowUp && levels[i] == level).First();
        return (level, new PolicyFollowUp(Name(first.Command), first.Command.CommandId, Name(first.Root)));
    }

    private static string Name(Command command) => ContractNameAttribute.Of(command.GetType())!;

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

    /// <summary>A command: kind 0 pay, 1 note, 2 batch, 3 relay, 4 bank change; amount and account indexes; two flags.</summary>
    private static readonly Gen<(int Kind, int Amount, int Account, bool One, bool Two)> GenCommand =
        Gen.Select(Gen.Int[0, 4], Gen.Int[0, Amounts.Length - 1], Gen.Int[0, 1], Gen.Bool, Gen.Bool);

    private static Command Make((int Kind, int Amount, int Account, bool One, bool Two) c)
    {
        var account = c.Account == 0 ? "A" : "B";
        var other = c.Account == 0 ? "B" : "A";
        return c.Kind switch
        {
            0 => new Pay(Id(), account, Amounts[c.Amount]),
            1 => new WriteNote(Id(), "n", "x"),
            2 => new PayBatch(Id(), c.Amount % 2 == 0 ? [E(account, Amounts[c.Amount])] : [E(account, Amounts[c.Amount]), E(other, 10m)], c.One, c.Two ? TestIban : null),
            3 => new Relay(Id(), account, Amounts[c.Amount], c.One, "relay", c.Two ? 1 : 0),
            _ => new ChangeBank(Id(), account == "A" ? "V" : "W", TestIban),
        };
    }

    private static readonly Gen<(int Actor, int Provenance, (int, int, int, bool, bool)[] Commands, int Then)> GenPlan =
        Gen.Select(Gen.Int[0, 4], Gen.Int[0, 4], GenCommand.Array[1, 2], Gen.Int[0, 2]);

    private async Task<IKernelUnderTest> StartAsync(params PolicyRule[] rules)
    {
        clock.Now = At;
        var kernel = await factory.StartFollowUpKernelAsync();
        if (rules.Length > 0)
        {
            await kernel.SetPolicyAsync(rules);
        }

        return kernel;
    }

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
            .Where(s => s.Key.Category is Approvals.Category or Notices.Category || s.Key.Category.StartsWith("pay-test.", StringComparison.Ordinal))
            .ToDictionary(s => s.Key, s => s.Value));
        Assert.Equal(Of(await kernel.StreamsAsync()), Of(await kernel.ReplayAsync()));
    }

    /// <summary>A step's reads without the policy's own: the policy record, approvals and pending-command rows.</summary>
    private static string[] ModuleReads(StepResult step) =>
        [.. step.Reads
            .Where(r => r.Stream != Policies.Record(Ctx.Company) && r.Stream.Category is not (Approvals.Category or PendingCommandCategory))
            .Select(r => r.Stream.ToString())
            .Distinct()
            .Order(StringComparer.Ordinal)];

    private static IEnumerable<Guid> StoredIds(ApprovalRequested request) =>
        request.Steps.Concat(request.FollowUps ?? []).Select(s => s.Input.GetProperty("commandId").GetGuid());

    // --- Properties ---------------------------------------------------------------------------------------------------

    [Fact]
    public Task FP_P1_FP_P3_FP_P6_no_command_commits_above_its_level_follow_ups_included_and_simulate_decides_as_commit() =>
        Gen.Select(GenRules, GenPlan.Array[1, 5]).SampleAsync(
            async sample =>
            {
                // [INVARIANT] FP-P1, FP-P3, FP-P6
                var (rules, plans) = sample;
                await using var kernel = await StartAsync(rules);
                var approvedPlans = new HashSet<Guid>();
                foreach (var (actorIndex, provenance, descriptors, then) in plans)
                {
                    var context = WithProvenance(Submitter(actorIndex), provenance);
                    var commands = descriptors.Select(Make).ToArray();
                    var plan = CommandPlan.Of(commands);
                    var final = FinalPlan(commands);
                    var (expected, followUp) = Expect(rules, context, final);

                    var simulated = await kernel.Kernel.SimulateAsync(context, plan, Ct);
                    var executed = await kernel.Kernel.ExecuteAsync(context, plan, Ct);

                    var what = $"{context.Actor.Id} with provenance {provenance}: [{string.Join(", ", final.Select(s => Name(s.Command)))}]";
                    Assert.True(FullDecision(executed.Policy) == FullDecision(simulated.Policy), $"{what}: simulate {FullDecision(simulated.Policy)}, execute {FullDecision(executed.Policy)}");
                    Assert.Equal(Canon.Steps(executed), Canon.Steps(simulated));
                    Assert.True(expected == executed.Policy?.Level, $"{what}: expected {expected?.ToString() ?? "no decision"}, got {executed.Policy?.Level.ToString() ?? "no decision"} {Canon.Json(executed.Errors)}");
                    Assert.True(Equals(followUp, executed.Policy?.FollowUp), $"{what}: expected followUp {Canon.Json(followUp)}, got {Canon.Json(executed.Policy?.FollowUp)}");
                    Assert.Equal(expected is null or AutonomyLevel.AutoRunSilent or AutonomyLevel.AutoRunWithNotice, executed.Committed);
                    Assert.Equal(expected == AutonomyLevel.ApprovalRequired, executed.Policy?.ApprovalId is not null);
                    if (executed.Committed || expected == AutonomyLevel.ApprovalRequired)
                    {
                        Assert.Equal(final.Select(s => s.Command.CommandId), executed.Steps.Select(s => s.Command.CommandId));
                    }

                    if (executed.Policy?.ApprovalId is { } approvalId && then > 0)
                    {
                        var decide = then == 1 ? (Command)new ApproveApproval(Id(), approvalId) : new RejectApproval(Id(), approvalId, RejectionReason.NotNeeded);
                        var decider = context.Actor == CyActor ? Ben : Cy;
                        var simulatedDecision = await kernel.Kernel.SimulateAsync(decider, CommandPlan.Of(decide), Ct);
                        var decided = await kernel.Kernel.ExecuteAsync(decider, CommandPlan.Of(decide), Ct);
                        Assert.True(decided.Committed, Canon.Json(decided.Errors));
                        Assert.Equal(Canon.Steps(decided), Canon.Steps(simulatedDecision));
                        if (then == 1)
                        {
                            approvedPlans.Add(plan.PlanId);
                        }
                    }
                }

                // Every committed module command either ran at an auto-run level (or none), or was an approval-run step
                // of a plan a person approved in this run; nothing at suggest-only ever committed.
                var requested = (await kernel.LogAsync()).Where(e => e.Event is ApprovalRequested).Select(e => (ApprovalRequested)e.Event).ToArray();
                var audits = await ModuleAuditAsync(kernel);
                foreach (var audit in audits)
                {
                    var given = audit.Provenance.Sources.Count == 0 && audit.Provenance.Reason is null && !audit.Provenance.Vouched ? null : audit.Provenance;
                    var level = PolicyProperties.Level(rules, audit.Actor, given, audit.Command) ?? AutonomyLevel.AutoRunSilent;
                    if (audit.PolicyDecisions.Any(d => d.Outcome == PolicyOutcome.RequireApproval))
                    {
                        var request = Assert.Single(requested, r => StoredIds(r).Contains(audit.CommandId));
                        Assert.Contains(request.PlanId, approvedPlans);
                        Assert.Contains(audit.PolicyDecisions, d => d.Approver is { Kind: ActorKind.Person });
                    }
                    else
                    {
                        Assert.True(
                            level is AutonomyLevel.AutoRunSilent or AutonomyLevel.AutoRunWithNotice,
                            $"{audit.CommandName} by {audit.Actor.Id} committed at level {level} without an approval.");
                    }
                }

                // Every approved plan committed exactly its stored steps and follow-ups, once; every other stored plan nothing.
                foreach (var request in requested)
                {
                    var ids = StoredIds(request).ToHashSet();
                    Assert.Equal(approvedPlans.Contains(request.PlanId) ? ids.Count : 0, audits.Count(a => ids.Contains(a.CommandId)));
                }

                await AssertReplayAsync(kernel);
            },
            iter: iterations,
            threads: 1);

    /// <summary>The follow-ups the G-PAY reactor and defaulter derive for batch [A 10, B 20] in a given state.</summary>
    private static (string Account, decimal Amount, string? Reference)[] Derived(string? forwardB, bool holdB, IReadOnlyDictionary<string, string?> defaults)
    {
        var list = new List<(string, decimal, string?)> { ("A", 10m, defaults.GetValueOrDefault("A")) };
        if (!holdB)
        {
            var account = forwardB ?? "B";
            list.Add((account, 20m, defaults.GetValueOrDefault(account)));
        }

        return [.. list];
    }

    [Fact]
    public Task FP_P2_an_approval_commits_exactly_its_stored_follow_ups_or_nothing()
    {
        // [INVARIANT] FP-P2 (and FP-P3 for approve): a random state before the request, then random approvals by Cy or
        // Ann, rejections, retries and state changes (forward B to C, hold B, default references). An approve by Cy
        // commits exactly when the follow-ups derived now equal the stored ones, and then runs exactly those (name, id,
        // canonical decided input, in order); otherwise it is refused approval.follow-ups-changed and writes nothing.
        var genChange = Gen.Select(Gen.Int[0, 2], Gen.Int[0, 3]);
        var genAction = Gen.Select(Gen.Int[0, 6], Gen.Int[0, 3]);
        return Gen.Select(genChange.Array[0, 3], genAction.Array[1, 10]).SampleAsync(
            async sample =>
            {
                var (setup, actions) = sample;
                await using var kernel = await StartAsync(Rule("b-approve", ActorKind.Agent, "pay-test.batch", AutonomyLevel.ApprovalRequired));
                string? forwardB = null;
                var holdB = false;
                var defaults = new Dictionary<string, string?>(StringComparer.Ordinal);
                string?[] references = [null, "INV-1", "INV-2", "REF"];
                string[] accounts = ["A", "B", "C", "A"];

                async Task ChangeAsync(int what, int arg)
                {
                    Command change = what switch
                    {
                        0 => new SetForward(Id(), "B", forwardB is null ? "C" : null),
                        1 => new SetHold(Id(), "B", !holdB),
                        _ => new SetDefaultReference(Id(), accounts[arg], references[arg]),
                    };
                    await kernel.GivenAsync(Ann, change);
                    switch (change)
                    {
                        case SetForward f: forwardB = f.To; break;
                        case SetHold h: holdB = h.Held; break;
                        case SetDefaultReference d: defaults[d.Account] = d.Reference; break;
                    }
                }

                foreach (var (what, arg) in setup)
                {
                    await ChangeAsync(what, arg);
                }

                var batch = Batch(E("A", 10m), E("B", 20m));
                var stored = Derived(forwardB, holdB, defaults);
                var first = await kernel.Kernel.ExecuteAsync(Bot, CommandPlan.Of(batch), Ct);
                var approvalId = first.Policy?.ApprovalId ?? throw new InvalidOperationException(Canon.Json(first.Errors));
                var request = (ApprovalRequested)Assert.Single(await kernel.EventsOfAsync<ApprovalRequested>()).Event;
                Assert.NotNull(request.FollowUps);
                Assert.Equal(stored.Length, request.FollowUps.Count);
                for (var i = 0; i < stored.Length; i++)
                {
                    AssertPayment(request.FollowUps[i], PayId(batch, i == 0 ? 0 : 1), stored[i].Account, stored[i].Amount, stored[i].Reference);
                }

                ExecutionResult? committed = null;
                var status = ApprovalStatus.Pending;
                foreach (var (what, arg) in actions)
                {
                    if (what <= 2)
                    {
                        await ChangeAsync(what, arg);
                        continue;
                    }

                    if (what == 6)
                    {
                        var retry = await kernel.Kernel.ExecuteAsync(Bot, CommandPlan.Of(batch), Ct);
                        Assert.False(retry.Committed && !retry.Duplicate, "A retry of the pending plan must not commit it.");
                        continue;
                    }

                    var context = what == 5 ? Ann : Cy;
                    Command decide = what == 4 ? new RejectApproval(Id(), approvalId, RejectionReason.NotNeeded) : new ApproveApproval(Id(), approvalId);
                    var before = await kernel.WrittenAsync();
                    var simulated = await kernel.Kernel.SimulateAsync(context, CommandPlan.Of(decide), Ct);
                    var result = await kernel.Kernel.ExecuteAsync(context, CommandPlan.Of(decide), Ct);
                    Assert.Equal(Canon.Steps(result), Canon.Steps(simulated));
                    var unchanged = Derived(forwardB, holdB, defaults).SequenceEqual(stored);
                    if (status != ApprovalStatus.Pending || what == 5)
                    {
                        Assert.False(result.Committed && !result.Duplicate, Canon.Json(result.Errors));
                    }
                    else if (what == 4)
                    {
                        Assert.True(result.Committed, Canon.Json(result.Errors));
                        status = ApprovalStatus.Rejected;
                    }
                    else if (unchanged)
                    {
                        Assert.True(result.Committed, Canon.Json(result.Errors));
                        committed = result;
                        status = ApprovalStatus.Approved;
                    }
                    else
                    {
                        Assert.False(result.Committed);
                        Assert.Equal(FollowUpsChanged, Assert.Single(result.Errors).Code);
                        Assert.Equal(before, await kernel.WrittenAsync());
                    }
                }

                Assert.Equal(status, (await kernel.ApprovalAsync(approvalId)).Status);
                var paid = await kernel.EventsOfAsync<Paid>();
                if (committed is null)
                {
                    Assert.Empty(paid);
                    return;
                }

                var ran = committed.Steps.SkipWhile(s => s.Command is ApproveApproval).Skip(1).ToArray();
                Assert.Equal(request.FollowUps.Select(f => f.Command), ran.Select(s => Name(s.Command)));
                Assert.Equal(
                    request.FollowUps.Select(f => CanonicalInput(kernel.Catalog, f)),
                    ran.Select(s => Canon.Json(s.Command)));
                Assert.Equal(request.FollowUps.Select(f => f.Input.GetProperty("commandId").GetGuid()), paid.Select(p => p.CommandId));
            },
            iter: iterations,
            threads: 1);
    }

    [Fact]
    public Task FP_P4_with_no_level_the_outcome_is_the_one_without_a_policy() =>
        Gen.Select(GenRules, GenPlan.Array[1, 4]).SampleAsync(
            async sample =>
            {
                // [INVARIANT] FP-P4: plans whose final plan yields no level run on a kernel with the rules and on one
                // without a policy record: same steps, events and numbers, Policy null; the read sets differ only by the
                // policy's own reads, of which there are none without a record, and pending-command rows are read for
                // submitted commands only (decision 5: follow-up ids are not indexed).
                var (rules, plans) = sample;
                await using var with = await StartAsync(rules);
                await using var without = await StartAsync();
                foreach (var (actorIndex, provenance, descriptors, _) in plans)
                {
                    var context = WithProvenance(Submitter(actorIndex), provenance);
                    var commands = descriptors.Select(Make).ToArray();
                    if (Expect(rules, context, FinalPlan(commands)).Level is not null)
                    {
                        continue;
                    }

                    var plan = CommandPlan.Of(commands);
                    var a = await with.Kernel.ExecuteAsync(context, plan, Ct);
                    var b = await without.Kernel.ExecuteAsync(context, plan, Ct);

                    Assert.True(a.Committed, Canon.Json(a.Errors));
                    Assert.Null(a.Policy);
                    Assert.Null(b.Policy);
                    Assert.Equal(Canon.Steps(b), Canon.Steps(a));
                    for (var i = 0; i < a.Steps.Count; i++)
                    {
                        // With a record, today's reads add the policy record and the decision-10 checks (approval
                        // stream, pending-command rows of the submitted commands); nothing else may differ.
                        Assert.Equal(ModuleReads(b.Steps[i]), ModuleReads(a.Steps[i]));
                        Assert.DoesNotContain(b.Steps[i].Reads, r => r.Stream == Policies.Record(Ctx.Company) || r.Stream.Category is Approvals.Category or PendingCommandCategory);
                    }

                    var pending = a.Steps.SelectMany(s => s.Reads).Where(r => r.Stream.Category == PendingCommandCategory).Select(r => r.Stream.Key).ToHashSet();
                    Assert.Subset(commands.Select(c => $"{Ctx.Company}:{c.CommandId:D}").ToHashSet(), pending);
                }
            },
            iter: iterations,
            threads: 1);

    [Fact]
    public Task FP_P5_deciding_the_same_plan_on_the_same_state_twice_gives_the_same_decision_follow_ups_and_approval() =>
        Gen.Select(GenRules, GenPlan).SampleAsync(
            async sample =>
            {
                // [INVARIANT] FP-P5: the same plan (same ids) on two fresh kernels with the same rules.
                var (rules, (actorIndex, provenance, descriptors, _)) = sample;
                var context = WithProvenance(Submitter(actorIndex), provenance);
                var plan = CommandPlan.Of(descriptors.Select(Make).ToArray());
                await using var one = await StartAsync(rules);
                await using var two = await StartAsync(rules);

                var first = await one.Kernel.ExecuteAsync(context, plan, Ct);
                var second = await two.Kernel.ExecuteAsync(context, plan, Ct);

                Assert.Equal(FullDecision(first.Policy), FullDecision(second.Policy));
                Assert.Equal(Canon.Steps(first), Canon.Steps(second));
                var requests = await Task.WhenAll(one.EventsOfAsync<ApprovalRequested>(), two.EventsOfAsync<ApprovalRequested>());
                Assert.Equal(
                    Canon.Json(requests[0].Select(e => (ApprovalRequested)e.Event).Select(r => new { r.ApprovalId, r.Steps, r.FollowUps, r.Decision })),
                    Canon.Json(requests[1].Select(e => (ApprovalRequested)e.Event).Select(r => new { r.ApprovalId, r.Steps, r.FollowUps, r.Decision })));
            },
            iter: iterations,
            threads: 1);

    [Fact]
    public Task FP_P7_no_governance_command_ever_commits_as_a_follow_up()
    {
        // [INVARIANT] FP-P7: plans of persons, a plugin and the system that mix batches with escalations whose reactors
        // return each governance command, against a real pending approval or an open notice. Every plan with an
        // escalation is refused kernel.governance-not-follow-up naming that command, writes nothing, and no escalation's
        // follow-up id ever reaches the log.
        CommandContext[] submitters = [Ben, Cy, Plug, Sys];
        var genPlan = Gen.Select(Gen.Int[0, submitters.Length - 1], Gen.Int[0, Governance.Length - 1], Gen.Int[0, 2], Gen.Bool);
        return genPlan.Array[1, 6].SampleAsync(
            async plans =>
            {
                await using var kernel = await StartAsync(
                    Rule("memo-approve", ActorKind.Agent, "memo-test.write", AutonomyLevel.ApprovalRequired),
                    Rule("note-notice", ActorKind.Agent, "pay-test.note", AutonomyLevel.AutoRunWithNotice));
                var approvalId = (await kernel.Kernel.ExecuteAsync(Bot, CommandPlan.Of(new WriteMemo(Id(), "m", "x")), Ct)).Policy?.ApprovalId
                    ?? throw new InvalidOperationException("Given: a pending approval.");
                var noticeId = (await kernel.Kernel.ExecuteAsync(Bot, CommandPlan.Of(new WriteNote(Id(), "n", "x")), Ct)).Policy?.NoticeId
                    ?? throw new InvalidOperationException("Given: an open notice.");
                var followUpIds = new List<Guid>();

                foreach (var (who, kind, shape, onNotice) in plans)
                {
                    var kindName = Governance[kind] switch
                    {
                        "approval.approve" => "approve",
                        "approval.reject" => "reject",
                        "policy.update" => "policy",
                        "notice.dismiss" => "dismiss",
                        _ => "request",
                    };
                    var escalate = new Escalate(Id(), onNotice && kindName == "dismiss" ? noticeId : approvalId, kindName);
                    followUpIds.Add(PayFollowUps.EscalationFollowUpId(Ctx.Tenant, escalate.CommandId));
                    Command[] commands = shape switch
                    {
                        0 => [escalate],
                        1 => [Batch(E("A", 10m)), escalate],
                        _ => [escalate, new Relay(Id(), "B", 20m, Reason: "relay")],
                    };
                    var before = await kernel.WrittenAsync();

                    var simulated = await kernel.Kernel.SimulateAsync(submitters[who], CommandPlan.Of(commands), Ct);
                    var result = await kernel.Kernel.ExecuteAsync(submitters[who], CommandPlan.Of(commands), Ct);

                    Assert.False(result.Committed);
                    var error = Assert.Single(result.Errors);
                    Assert.Equal((GovernanceNotFollowUp, Governance[kind]), (error.Code, Arg(error, "command")));
                    Assert.Equal(Canon.Steps(result), Canon.Steps(simulated));
                    Assert.Equal(before, await kernel.WrittenAsync());
                }

                var log = await kernel.LogAsync();
                Assert.DoesNotContain(log, e => followUpIds.Contains(e.CommandId));
                Assert.Equal(ApprovalStatus.Pending, (await kernel.ApprovalAsync(approvalId)).Status);
                Assert.True((await kernel.StateAsync<NoticeState>(Notices.Stream(Ctx.Company, noticeId)))?.Open);
                Assert.Equal(1L, (await kernel.LoadAsync(Policies.Record(Ctx.Company))).Version);
            },
            iter: iterations,
            threads: 1);
    }
}

public sealed class InMemoryFollowUpPolicyProperties() : FollowUpPolicyProperties(Build(out var clock), clock, 100)
{
    private static InMemoryKernelFactory Build(out PolicyClock clock)
    {
        clock = new PolicyClock();
        return new InMemoryKernelFactory(clock);
    }
}

[Collection(PostgresCollectionDefinition.Name)]
public sealed class PostgresFollowUpPolicyProperties(PostgresServer server) : FollowUpPolicyProperties(Build(server, out var clock), clock, 8)
{
    private static PostgresKernelFactory Build(PostgresServer server, out PolicyClock clock)
    {
        clock = new PolicyClock();
        return new PostgresKernelFactory(server, new PostgresKernelOptions { Time = clock });
    }
}
