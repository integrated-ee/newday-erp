using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Ledger.Tests.AgentJournalKit;
using static NewDay.Modules.Ledger.Tests.LedgerTestData;

namespace NewDay.Modules.Ledger.Tests;

/// <summary>
/// The property of docs/specs/agent-journals.md (#1105), for random sequences of plans, policy records, approvals and rejections:
/// every journal an agent posted or reversed has an approver who is a person, and every journal sums to zero. On top: whether the
/// person the agent acts for may approve is what decision 3 says, worked out here from the rules, and that person's approval is
/// answered by it; simulate answers as execute; numbers are gapless; replay rebuilds the state.
/// </summary>
public sealed class AgentJournalPropertyTests
{
    private abstract record Act;

    private sealed record Send(int Who, int[] Commands) : Act;

    private sealed record Save(PolicyRule[] Rules) : Act;

    private sealed record Answer(int Who, int Request, bool Approve) : Act;

    private static readonly CommandContext[] Senders = [Bot, Bot, Bot, LoneBot, Ann, Ben, Plugin];

    private static readonly CommandContext[] Answerers = [Ann, Ann, Ben, Bot, Ann with { SignedInAt = null }];

    private static readonly string[] Patterns = ["journal.post", "journal.reverse", "journal.*", "*", "customer.create"];

    private static readonly Gen<PolicyRule[]> GenRules =
        Gen.Select(Gen.Bool, Gen.Int[0, Patterns.Length - 1], Gen.Int[0, 3], Gen.Int[0, 3], (agent, pattern, level, id) => new PolicyRule(
                "r", agent ? ActorKind.Agent : ActorKind.Person, Patterns[pattern], (AutonomyLevel)level, null, id switch { 0 => agent ? "bot" : "ann", 1 => "ben", _ => null }))
            .Array[0, 3].Select(rules => rules.Select((r, i) => r with { Code = "r" + i }).ToArray());

    /// <summary>Commands: 0-5 a journal (5 is a cent off), 6-7 a reversal of a posted journal, 8 a customer.</summary>
    private static readonly Gen<Act> GenAct = Gen.Frequency(
        (5, Gen.Select(Gen.Int[0, Senders.Length - 1], Gen.Int[0, 8].Array[1, 3], (who, commands) => (Act)new Send(who, commands))),
        (1, GenRules.Select(rules => (Act)new Save(rules))),
        (5, Gen.Select(Gen.Int[0, Answerers.Length - 1], Gen.Int[0, 50], Gen.Int[0, 4], (who, request, approve) => (Act)new Answer(who, request, approve > 0))));

    private static bool Matches(string pattern, string name) =>
        pattern == "*" || pattern == name || (pattern.EndsWith(".*", StringComparison.Ordinal) && name.StartsWith(pattern[..^1], StringComparison.Ordinal));

    /// <summary>Policy-engine decision 4: the most specific rules, and of those the most restrictive level.</summary>
    private static AutonomyLevel? RuleLevel(PolicyRule[] rules, Actor actor, string command)
    {
        int Specificity(PolicyRule r) => ((r.Command == "*" ? 0 : r.Command.EndsWith(".*", StringComparison.Ordinal) ? 1 : 2) * 2) + (r.ActorId is null ? 0 : 1);
        var candidates = rules.Where(r => r.ActorKind == actor.Kind && (r.ActorId is null || r.ActorId == actor.Id) && Matches(r.Command, command)).ToArray();
        return candidates.Length == 0 ? null : candidates.Where(r => Specificity(r) == candidates.Max(Specificity)).Min(r => r.Level);
    }

    /// <summary>Decision 3, from the rules in force when the request was made.</summary>
    private static bool MayApproveOwn(PolicyRule[] rules, ApprovalRequested request) =>
        request is { RequestedBy.Kind: ActorKind.Agent, OnBehalfOf: { Kind: ActorKind.Person } person, FollowUps.Count: 0 }
        && request.Steps.All(s => s.Command is "journal.post" or "journal.reverse"
            && RuleLevel(rules, request.RequestedBy, s.Command) != AutonomyLevel.ApprovalRequired
            && RuleLevel(rules, person, s.Command) is not (AutonomyLevel.ApprovalRequired or AutonomyLevel.SuggestOnly));

    private static Command NewCommand(InMemoryKernel kernel, int kind) => kind switch
    {
        5 => J() with { Lines = [L(Expenses, 10.00m), L(Loans, -9.99m)] },
        6 or 7 => new ReverseJournal(Id(), $"GJ-{(kernel.LastSequence(Company, LedgerNumberSeries.Journal) is var last && last > 1 && kind == 7 ? last - 1 : Math.Max(last, 1))}", Nov30),
        8 => NewCustomer() with { CustomerId = Id() },
        _ => J(amount: 10.01m + kind),
    };

    [Fact]
    public void Every_agents_journal_has_a_person_who_approved_it_and_only_the_flag_lets_its_own_person()
    {
        // [PROPERTY] agent-journals; [INVARIANT] balanced, gapless, replay equals state, simulate equals commit.
        var (byOwnPerson, refusedOwnPerson) = (0, 0);
        GenAct.Array[4, 24].Sample(
            acts =>
            {
                var kernel = Start();
                PolicyRule[] rules = [];
                foreach (var act in acts)
                {
                    switch (act)
                    {
                        case Save save:
                            SetPolicy(kernel, save.Rules);
                            rules = save.Rules;
                            break;

                        case Send send:
                            var before = Requests(kernel).Length;
                            _ = Both(kernel, Senders[send.Who], [.. send.Commands.Select(c => NewCommand(kernel, c))]);
                            foreach (var request in Requests(kernel).Skip(before))
                            {
                                Assert.Equal(MayApproveOwn(rules, request), OwnPersonMayApprove(kernel, request.ApprovalId));
                            }

                            break;

                        case Answer answer when Requests(kernel).Where(r => Status(kernel, r.ApprovalId) == ApprovalStatus.Pending).ToArray() is { Length: > 0 } pending:
                            var asked = pending[answer.Request % pending.Length];
                            var who = Answerers[answer.Who];
                            var own = who.Actor == asked.RequestedBy || who.Actor == asked.OnBehalfOf;
                            var result = Both(kernel, who, answer.Approve ? new ApproveApproval(Id(), asked.ApprovalId) : new RejectApproval(Id(), asked.ApprovalId, RejectionReason.NotNeeded));
                            if (!answer.Approve || who.Actor.Kind != ActorKind.Person || !own)
                            {
                                Assert.True(who.Actor.Kind == ActorKind.Person || !result.Committed, "An agent answered a request.");
                                break;
                            }

                            var allowed = asked.OwnPersonMayApprove == true && who.SignedInAt is not null;
                            Assert.True(allowed || !result.Committed, "Somebody approved their own request without the flag.");
                            Assert.Equal(asked.OwnPersonMayApprove != true, result.Errors.Any(e => e.Code == ApprovalErrorCodes.SelfApproval));
                            byOwnPerson += result.Committed ? 1 : 0;
                            refusedOwnPerson += result.Committed ? 0 : 1;
                            break;
                    }
                }

                Assert.All(kernel.Audit.Where(a => a.CommandName is "journal.post" or "journal.reverse" && a.Actor.Kind == ActorKind.Agent), a =>
                    Assert.Contains(a.PolicyDecisions, d => d.Approver?.Kind == ActorKind.Person));
                Assert.Equal(Enumerable.Range(1, Posted(kernel).Length).Select(i => $"GJ-{i}"), Posted(kernel).Select(p => p.No));
                Assert.Equal(Posted(kernel).Length, kernel.LastSequence(Company, LedgerNumberSeries.Journal));
                LedgerAssert.Balanced(kernel);
                ReplayAssert.RebuildsIdenticalState(kernel);
            },
            iter: 60,
            threads: 1,
            print: acts => Json(acts.Select(a => a.ToString()).ToArray()));

        Assert.True(byOwnPerson > 0 && refusedOwnPerson > 0, $"The sequences must reach both answers; approved {byOwnPerson}, refused {refusedOwnPerson}.");
    }

    private static ExecutionResult Both(InMemoryKernel kernel, CommandContext who, params Command[] commands)
    {
        var plan = new CommandPlan(Id(), commands);
        var simulated = kernel.Simulate(who, plan);
        var executed = kernel.Execute(who, plan);
        Assert.Equal(Json(executed.Errors), Json(simulated.Errors));
        Assert.Equal(Json(executed.Policy), Json(simulated.Policy));
        Assert.Equal(Json(executed.JournalEntries), Json(simulated.JournalEntries));
        return executed;
    }
}
