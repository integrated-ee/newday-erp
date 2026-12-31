using CsCheck;
using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;
using static NewDay.Kernel.Postgres.Tests.PolicyKit;
using static NewDay.Kernel.Postgres.Tests.SecondPersonKit;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>
/// The two properties of docs/specs/second-person-setting.md (#1107) on requests, on both kernels: random requests by people and their
/// agents, plans around them, approvals and, for the second, changes of the setting. A model says for every step whether it may
/// happen, so a kernel that is too strict fails as well. The properties on bank accounts are in <c>VendorSecondPersonTests</c>.
/// </summary>
public abstract class SecondPersonPropertyTests(IKernelFactory factory, PolicyClock clock, PropertyBudget budget)
{
    private const int Depth = 3;

    private sealed record Step(int Kind, int Who, int Pick, bool SignedIn);

    /// <summary>A request as the model knows it.</summary>
    /// <param name="Id">The approval.</param>
    /// <param name="Command">The command it runs that is no approval.</param>
    /// <param name="Asker">Who asked.</param>
    /// <param name="Person">The person who asked or whom the agent acts for.</param>
    /// <param name="Inner">The request its plan approves, or null.</param>
    /// <param name="Journal">Whether it is one journal of an agent, which its person may approve anyway (agent-journals decision 3).</param>
    private sealed record Request(Guid Id, Command Command, Actor Asker, Actor Person, Request? Inner, bool Journal)
    {
        public bool Pending { get; set; } = true;

        public IEnumerable<Request> Levels => Inner is null ? [this] : Inner.Levels.Prepend(this);

        /// <summary>Whether a plan in it approves a request of its own asker.</summary>
        public bool WrapsItsOwn => Levels.Any(l => l.Inner is { } inner && inner.Levels.Any(i => i.Person == l.Person));
    }

    private static readonly CommandContext[] People = [Ann, Ben, Cy];

    /// <summary>Whether <paramref name="who"/> may approve the request: every level still waits, and the levels that are theirs ask for more.</summary>
    private static bool MayApprove(Request request, CommandContext who, bool required)
    {
        var levels = request.Levels.ToArray();
        if (who.Actor.Kind != ActorKind.Person || levels.Any(l => !l.Pending))
        {
            return false;
        }

        // A plan in it approves a request of its own asker: only while no second person is needed, whoever approves the plan.
        if (required && request.WrapsItsOwn)
        {
            return false;
        }

        var own = levels.Any(l => l.Person == who.Actor);
        return !own || (who.SignedInAt is not null && (!required || (request is { Journal: true, Inner: null })));
    }

    private static Gen<Step[]> Steps(bool toggles, int max) => Gen.Select(
        toggles
            ? Gen.Frequency((3, Gen.Const(0)), (2, Gen.Const(1)), (3, Gen.Const(2)), (7, Gen.Const(3)), (2, Gen.Const(4)))
            : Gen.Frequency((3, Gen.Const(0)), (2, Gen.Const(1)), (3, Gen.Const(2)), (7, Gen.Const(3))),
        Gen.Int[0, 4], Gen.Int[0, 5], Gen.Frequency((4, Gen.Const(true)), (1, Gen.Const(false))),
        (kind, who, pick, signedIn) => new Step(kind, who, pick, signedIn)).Array[4, max];

    [Fact]
    public Task Without_a_record_nobody_approves_what_they_or_their_agent_asked_for() => CheckAsync(toggles: false);

    [Fact]
    public Task On_or_off_every_approver_is_a_person_and_the_setting_of_that_moment_decides() => CheckAsync(toggles: true);

    private async Task CheckAsync(bool toggles)
    {
        // [INVARIANT] Properties 1 (no record) and 2 (on or off).
        int approved = 0, alone = 0, refusedAsOwn = 0;
        await Check.SampleAsync(Steps(toggles, budget.MaxLength), async steps =>
        {
            clock.Now = At;
            await using var kernel = await factory.StartAsync(Modules());
            await kernel.GivenAsync(JournalSeries());
            await kernel.SetPolicyAsync(HoldMemos, Rule("agents", ActorKind.Agent, "memo-test.write", AutonomyLevel.ApprovalRequired));
            var required = true;
            var requests = new List<Request>();
            var trace = new List<string>();

            foreach (var step in steps)
            {
                var person = People[step.Who % 3];
                switch (step.Kind)
                {
                    case 0:
                    {
                        // A person, or an agent acting for one, asks for a memo.
                        var who = step.Who switch { 3 => Bot, 4 => Bot2, _ => person };
                        var memo = Memo("m" + requests.Count);
                        requests.Add(new Request(await kernel.Kernel.AskAsync(who, memo), memo, who.Actor, who.OnBehalfOf ?? who.Actor, null, false));
                        break;
                    }

                    case 1:
                    {
                        var who = step.Who % 2 == 0 ? Bot : Bot2;
                        var journal = new PostManual(Id(), "accrual");
                        requests.Add(new Request(await kernel.Kernel.AskAsync(who, journal), journal, who.Actor, who.OnBehalfOf!, null, true));
                        break;
                    }

                    case 2 when requests.Count > 0:
                    {
                        // A person's plan around a request, which has to wait itself.
                        var inner = requests[^(1 + (step.Pick % requests.Count))];
                        if (inner.Levels.Count() >= Depth)
                        {
                            break;
                        }

                        var memo = Memo("m" + requests.Count);
                        var asked = await kernel.Kernel.ExecuteAsync(person, new CommandPlan(Id(), [Approve(inner.Id), memo]), Ct);
                        // Its flag never counts in a plan that waits (agent-journals decision 5), so the journal is as any other here.
                        var may = MayApprove(inner with { Journal = false }, person, required);
                        trace.Add($"{person.Actor.Id} wraps {inner.Id}: {asked.Policy?.ApprovalId}");
                        Assert.False(asked.Committed);
                        Assert.True(may == asked.Policy?.ApprovalId is not null, $"Asking must be {(may ? "possible" : "refused")}: {Canon.Json(asked.Errors)}\n{string.Join("\n", trace)}");
                        if (may)
                        {
                            requests.Add(new Request(asked.Policy!.ApprovalId!.Value, memo, person.Actor, person.Actor, inner, false));
                        }

                        break;
                    }

                    case 3 when requests.Count > 0:
                    {
                        var request = requests[^(1 + (step.Pick % requests.Count))];
                        var who = step.Who switch { 3 => Bot, 4 => Bot2, _ => step.SignedIn ? person : person with { SignedInAt = null } };
                        var may = MayApprove(request, who, required);
                        var result = await kernel.ApproveAsync(who, request.Id);
                        trace.Add($"{who.Actor.Id} (signed in: {who.SignedInAt is not null}, required: {required}) approves {request.Id}: {result.Committed}");
                        Assert.True(may == result.Committed, $"Approving must be {(may ? "possible" : "refused")}: {Canon.Json(result.Errors)}\n{string.Join("\n", trace)}");
                        if (!may)
                        {
                            refusedAsOwn += result.Errors.Count(e => e.Code == ApprovalErrorCodes.SelfApproval);
                            break;
                        }

                        approved++;
                        foreach (var level in request.Levels)
                        {
                            level.Pending = false;
                            var audit = Assert.Single(await kernel.History.FindAuditAsync(Ctx.Tenant, [level.Command.CommandId], Ct));
                            var approver = Assert.Single(audit.PolicyDecisions).Approver!;
                            Assert.Equal((level.Asker, who.Actor, ActorKind.Person), (audit.Actor, approver, approver.Kind));
                            if (approver == audit.Actor || approver == audit.OnBehalfOf)
                            {
                                alone++;
                                Assert.True(!required || level.Journal, "Nobody approves their own while a second person is needed, but a journal of their agent.");
                            }
                        }

                        break;
                    }

                    case 4:
                        required = !required;
                        trace.Add("second person required: " + required);
                        await kernel.Kernel.SetSecondPersonAsync(required);
                        break;

                    default:
                        break;
                }
            }

            foreach (var request in requests)
            {
                Assert.Equal(request.Pending ? ApprovalStatus.Pending : ApprovalStatus.Approved, (await kernel.ApprovalAsync(request.Id)).Status);
            }

            Assert.All(await kernel.EventsOfAsync<ApprovalApproved>(), e => Assert.Equal(ActorKind.Person, ((ApprovalApproved)e.Event).Approver.Kind));
            if (!toggles)
            {
                Assert.Null(await kernel.StateAsync<SecondPersonState>(TheRecord));
            }
        }, iter: budget.Iterations, threads: 1);

        Assert.True(approved > 0 && alone > 0 && refusedAsOwn > 0, $"The samples must meet every case: approved {approved}, alone {alone}, refused as one's own {refusedAsOwn}.");
    }
}

public sealed class InMemorySecondPersonPropertyTests() : SecondPersonPropertyTests(Build(out var clock), clock, new PropertyBudget(Iterations: 300, MaxLength: 25, Threads: 1))
{
    private static InMemoryKernelFactory Build(out PolicyClock clock)
    {
        clock = new PolicyClock();
        return new InMemoryKernelFactory(clock);
    }
}

// 80 samples: the rarest case (approved alone, without a change of the setting) is in about one of five, so 12 samples missed one
// of the cases in every seventh run or so.
[Collection(PostgresCollectionDefinition.Name)]
public sealed class PostgresSecondPersonPropertyTests(PostgresServer server)
    : SecondPersonPropertyTests(Build(server, out var clock), clock, new PropertyBudget(Iterations: 80, MaxLength: 25, Threads: 1))
{
    private static PostgresKernelFactory Build(PostgresServer server, out PolicyClock clock)
    {
        clock = new PolicyClock();
        return new PostgresKernelFactory(server, new PostgresKernelOptions { Time = clock });
    }
}
