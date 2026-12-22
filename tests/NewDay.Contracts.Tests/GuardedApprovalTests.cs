using System.Net;
using System.Security.Claims;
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
/// Spec docs/specs/slice-2/identity.md, I61, with docs/specs/slice-4/policy-engine.md, decisions 13 and 16, at the gateway: what the person
/// who approves, and whoever asked for a plan that approves another one, must be allowed to run. Every step of the approval; a command the
/// policy calls guarded wherever the approval carries it; no other follow-up and no other step of a schedule. With real people and roles:
/// <c>GuardedPlansTests</c>.
/// </summary>
public sealed class GuardedApprovalTests
{
    private const string Open = "toy.open-account";

    private const string DepositMoney = "toy.deposit";

    private const string Issue = "toy.issue-invoice";

    /// <summary>A command only a route runs, for a person with the operation <see cref="StampModule.Upload"/>.</summary>
    private const string Stamp = "stamp.set";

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

    [Theory]
    [InlineData("stamp.upload toy.deposit", "stamp.upload toy.deposit", "")]
    [InlineData("toy.deposit", "stamp.upload toy.deposit", "stamp.upload")]
    [InlineData("stamp.upload", "stamp.upload toy.deposit", "toy.deposit")]
    [InlineData("stamp.upload toy.deposit", "toy.deposit", "asker:stamp.set")]
    [InlineData("stamp.upload toy.deposit", "stamp.upload", "asker:toy.deposit")]
    [InlineData("toy.deposit", "stamp.upload", "stamp.upload asker:toy.deposit")]
    [InlineData("", "", "stamp.upload toy.deposit")]
    public async Task I61_PE103_a_routes_command_and_its_guarded_follow_up_are_both_asked_of_the_approver_and_of_the_asker(string approver, string asker, string refused)
    {
        // [SCENARIO] I61 with PE103: the route's command by its operation, the guarded one by its name, also when both are guarded
        // follow-ups. What an asker may not run is named as the command. An asker lacks it by their role now or by their scopes then.
        string[] approverMay = [Open, .. Words(approver)], askerMay = [Open, .. Words(asker)], everything = [Open, StampModule.Upload, DepositMoney];

        foreach (var inner in new[] { Approval([Step(Stamp)], [Step(DepositMoney)]), Approval([Step(Open)], [Step(DepositMoney), Step(Stamp)]) })
        {
            var outer = Approval([new ProposedStep("approval.approve", JsonSerializer.SerializeToElement(new { commandId = Guid.NewGuid(), approvalId = inner.ApprovalId }))], []);
            string[] guarded = [DepositMoney, Stamp];

            Assert.Equal(Words(refused), await RefusedForAsync(outer with { Scopes = everything }, guarded, approverMay, inner: inner, askerMay: askerMay));
            Assert.Equal(Words(refused), await RefusedForAsync(outer with { Scopes = askerMay }, guarded, approverMay, inner: inner, askerMay: everything));
        }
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
    /// What the approver is refused for (<see cref="Named"/>), simulated and executed; nothing when the gateway lets the approval through to
    /// the kernel, whatever that says of these stored steps, which have no input.
    /// </summary>
    private static async Task<string[]> RefusedForAsync(
        ApprovalRequested approval, string[] guarded, string[] allowed, TypedError? hidden = null, ApprovalRequested? inner = null, string[]? askerMay = null)
    {
        IModule[] modules = [new ToyModule(), new PolicyModule(), new SchedulerModule(), new StampModule()];
        var kernel = new InMemoryKernel(modules);
        foreach (var waiting in new[] { approval, inner }.OfType<ApprovalRequested>())
        {
            kernel.Seed(Approvals.Stream(FakeCallerContext.Company, waiting.ApprovalId), waiting);
        }

        var policy = new Policy([.. allowed, "approval.approve"], guarded, hidden);
        var approver = new CommandContext(
            FakeCallerContext.Tenant, FakeCallerContext.Company, new Actor("approver", ActorKind.Person), Provenance: new Provenance(Payloads.Reason), SignedInAt: DateTimeOffset.UtcNow);
        var builder = NewDayHost.CreateBuilder(["--environment=Testing"], modules);
        builder.WebHost.UseTestServer();
        builder.Services.AddSingleton<IKernel>(kernel);
        builder.Services.AddSingleton<ICommandAccessPolicy>(policy);
        builder.Services.AddSingleton<IReadAccessPolicy>(policy);
        builder.Services.AddSingleton<ISchedulePrincipals>(new Askers(askerMay ?? []));
        builder.Services.AddSingleton<ICommandAccess>(new OwnScopes());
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
            answers.Add([.. errors.Select(Named)]);
            Assert.Equal(log, kernel.Log.Count);
        }

        Assert.Equal(answers[0], answers[1]);
        return answers[0];
    }

    /// <summary>The right the approver lacks, the command an asker may not run (<c>asker:</c>), or the code of any other refusal.</summary>
    private static string Named(TypedError error) => error switch
    {
        { Rule: { } rule } when rule.StartsWith("scope:", StringComparison.Ordinal) => rule["scope:".Length..],
        { Code: ApprovalErrorCodes.AskerNotPermitted } => "asker:" + error.Args?["command"],
        _ => error.Code,
    };

    /// <summary>What whoever asked for a plan may run now.</summary>
    private sealed class Askers(string[] allowed) : ISchedulePrincipals
    {
        public Task<AccessDecision> AuthorizeAsync(TenantId tenant, CompanyId company, Actor runAs, Actor? onBehalfOf, string contractName, CancellationToken cancellationToken = default) =>
            Task.FromResult(allowed.Contains(contractName, StringComparer.Ordinal)
                ? AccessDecision.Allow(new CommandContext(tenant, company, runAs, OnBehalfOf: onBehalfOf))
                : AccessDecision.Deny(AccessDenial.Forbidden, AllowOnlyPolicy.Refusal(contractName)));
    }

    /// <summary>Every right is a scope of its own name.</summary>
    private sealed class OwnScopes : ICommandAccess
    {
        public string? RequiredScope(string contractName) => contractName;

        public bool IsVisible(ClaimsPrincipal caller, string contractName) => true;

        public Task<AccessDecision> AuthorizeAsync(ClaimsPrincipal caller, string contractName, CompanyId? company, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    /// <summary>What the approver may run, what is guarded, and what they are told when they may not see an approval; null: they may.</summary>
    private sealed class Policy(string[] allowed, string[] guarded, TypedError? hidden) : ICommandAccessPolicy, IReadAccessPolicy
    {
        public TypedError? Check(Caller caller, CommandContract command) => CheckOperation(caller, command.Name);

        public TypedError? CheckOperation(Caller caller, string operation) =>
            allowed.Contains(operation, StringComparer.Ordinal) ? null : AllowOnlyPolicy.Refusal(operation);

        public bool IsGuarded(string command) => guarded.Contains(command, StringComparer.Ordinal);

        public TypedError? CheckRead(Caller caller) => null;

        public TypedError? CheckContents(Caller caller, StreamId record, IReadOnlyCollection<object> states) => hidden;
    }
}
