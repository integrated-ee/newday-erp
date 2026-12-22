using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using NewDay.Contracts.Tests.Toy;
using NewDay.Host;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Contracts.Tests.ToyHost;

namespace NewDay.Contracts.Tests;

/// <summary>
/// Spec docs/specs/slice-2/identity.md, I61, with docs/specs/slice-4/policy-engine.md, decision 13, at the gateway: what the person who
/// approves must be allowed to run. Every step of the approval; a command the policy calls guarded wherever the approval carries it; no
/// other follow-up and no other step of a schedule. With real people and roles: <c>GuardedPlansTests</c>.
/// </summary>
public sealed class GuardedApprovalTests
{
    private const string Open = "toy.open-account";

    private const string DepositMoney = "toy.deposit";

    private const string Issue = "toy.issue-invoice";

    private static readonly TypedError Hidden = new("test.hidden", "Hidden by the test policy.");

    public static TheoryData<string, string, string> Refusals() => new()
    {
        // What the policy calls guarded, what the approver may run, and what they are refused for.
        { DepositMoney, Open, DepositMoney },
        { $"{Issue} {DepositMoney}", Open, $"{DepositMoney} {Issue}" },
        { $"{Issue} {DepositMoney}", $"{Open} {DepositMoney}", Issue },
        { $"{Issue} {DepositMoney} {Open}", "", $"{Open} {DepositMoney} {Issue}" },
        { "", "", Open },
        { "", Open, "" },
        { $"{Issue} {DepositMoney}", $"{Open} {DepositMoney} {Issue}", "" },
    };

    [Theory]
    [MemberData(nameof(Refusals))]
    public async Task I61_the_approver_needs_the_right_to_every_step_and_to_the_guarded_follow_ups(string guarded, string allowed, string refused)
    {
        // [SCENARIO] I61: one refusal a command, first the steps in their order, then what is carried beside them by name.
        var approval = Approval([Step(Open)], [Step(Issue), Step(DepositMoney), Step(DepositMoney)]);

        Assert.Equal(Words(refused), await RefusedForAsync(approval, Words(guarded), Words(allowed)));
    }

    [Theory]
    [InlineData("schedule.create")]
    [InlineData("schedule.update")]
    public async Task I61_the_approver_needs_the_right_to_a_guarded_step_of_the_schedule_that_is_saved(string command)
    {
        // [SCENARIO] I61: in the plan itself and in a follow-up of it; the same schedule with nothing guarded is the control.
        var schedule = Schedule(command, """[{"command":"toy.open-account","arguments":{}},{"command":"toy.deposit","arguments":{}}]""");

        foreach (var approval in new[] { Approval([schedule], []), Approval([Step(Issue)], [schedule]) })
        {
            Assert.Equal([DepositMoney], await RefusedForAsync(approval, [DepositMoney], [command, Issue]));
            Assert.Empty(await RefusedForAsync(approval, [], [command, Issue]));
            Assert.Empty(await RefusedForAsync(approval, [DepositMoney], [command, Issue, DepositMoney]));
        }
    }

    [Fact]
    public async Task I61_an_approval_whose_commands_cannot_be_told_is_approved_only_by_who_may_see_it()
    {
        // [SCENARIO] I61: the schedule it saves no longer reads, so nobody can say that nothing guarded is in it.
        var approval = Approval([Schedule("schedule.create", "7")], []);

        Assert.Equal([Hidden.Code], await RefusedForAsync(approval, [], ["schedule.create"], Hidden));
        Assert.Empty(await RefusedForAsync(approval, [], ["schedule.create"]));

        // Of one that reads nothing is asked: what it carries is checked by name.
        Assert.Empty(await RefusedForAsync(Approval([Step(Open)], [Step(Issue)]), [], [Open], Hidden));
    }

    private static string[] Words(string text) => text.Split(' ', StringSplitOptions.RemoveEmptyEntries);

    private static ProposedStep Step(string command) => new(command, JsonElement.Parse("{}"));

    /// <summary>A stored command that saves a schedule with these steps, as JSON.</summary>
    private static ProposedStep Schedule(string command, string steps) => new(command, JsonElement.Parse(
        """{"commandId":"00000000-0000-4000-8000-000000000001","code":"s","name":"S","steps":STEPS,"recurrence":{"cron":"0 6 * * *"}}""".Replace("STEPS", steps, StringComparison.Ordinal)));

    private static ApprovalRequested Approval(ProposedStep[] steps, ProposedStep[] followUps) => new(
        Guid.NewGuid(), Guid.NewGuid(), steps, new Actor("asker", ActorKind.Person), null, null, null,
        new PolicyDecision(AutonomyLevel.ApprovalRequired, "test", 1, false, null, null), FollowUps: followUps);

    /// <summary>
    /// The commands (or codes) the approver is refused for, simulated and executed; none when the gateway lets the approval through to
    /// the kernel, whatever that says of these stored steps, which have no input.
    /// </summary>
    private static async Task<string[]> RefusedForAsync(ApprovalRequested approval, string[] guarded, string[] allowed, TypedError? hidden = null)
    {
        IModule[] modules = [new ToyModule(), new PolicyModule(), new SchedulerModule()];
        var kernel = new InMemoryKernel(modules).Seed(Approvals.Stream(FakeCallerContext.Company, approval.ApprovalId), approval);
        var policy = new Policy([.. allowed, "approval.approve"], guarded, hidden);
        var approver = new CommandContext(
            FakeCallerContext.Tenant, FakeCallerContext.Company, new Actor("approver", ActorKind.Person), Provenance: new Provenance(Payloads.Reason), SignedInAt: DateTimeOffset.UtcNow);
        var builder = NewDayHost.CreateBuilder(["--environment=Testing"], modules);
        builder.WebHost.UseTestServer();
        builder.Services.AddSingleton<IKernel>(kernel);
        builder.Services.AddSingleton<ICommandAccessPolicy>(policy);
        builder.Services.AddSingleton<IReadAccessPolicy>(policy);
        builder.Services.AddSingleton<ICallerContext>(new FakeCallerContext(_ => new Caller(approver, FakeCallerContext.Scopes("toy.accounting", "approval.decide"))));
        await using var app = builder.Build();
        app.MapNewDay();
        await app.StartAsync(Ct);
        using var client = app.GetTestClient();
        var log = kernel.Log.Count;
        var answers = new List<string[]>();
        foreach (var simulate in new[] { "/simulate", "" })
        {
            using var response = await PostAsync(client, "/commands/approval.approve" + simulate, new JsonObject { ["commandId"] = Guid.NewGuid(), ["approvalId"] = approval.ApprovalId });
            var body = await response.Content.ReadAsStringAsync(Ct);
            if (response.StatusCode != HttpStatusCode.Forbidden)
            {
                Assert.True(response.StatusCode is HttpStatusCode.OK or HttpStatusCode.UnprocessableEntity, body);
                answers.Add([]);
                continue;
            }

            var errors = (JsonSerializer.Deserialize<ErrorResponse>(body, ContractJson.Options) ?? throw new InvalidOperationException("JSON null body.")).Errors;
            answers.Add([.. errors.Select(e => e.Rule?.StartsWith("scope:", StringComparison.Ordinal) == true ? e.Rule["scope:".Length..] : e.Code)]);
            Assert.Equal(log, kernel.Log.Count);
        }

        Assert.Equal(answers[0], answers[1]);
        return answers[0];
    }

    /// <summary>What the approver may run, what is guarded, and what they are told when they may not see an approval; null: they may.</summary>
    private sealed class Policy(string[] allowed, string[] guarded, TypedError? hidden) : ICommandAccessPolicy, IReadAccessPolicy
    {
        public TypedError? Check(Caller caller, CommandContract command) =>
            allowed.Contains(command.Name, StringComparer.Ordinal) ? null : AllowOnlyPolicy.Refusal(command.Name);

        public bool IsGuarded(string command) => guarded.Contains(command, StringComparer.Ordinal);

        public TypedError? CheckRead(Caller caller) => null;

        public TypedError? CheckContents(Caller caller, StreamId record, IReadOnlyCollection<object> states) => hidden;
    }
}
