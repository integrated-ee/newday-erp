using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using NewDay.Contracts;
using NewDay.Host.Identity;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using NewDay.Modules.Sales;
using static NewDay.Host.Tests.Identity.ReadSurface;

namespace NewDay.Host.Tests.Identity;

/// <summary>
/// Spec docs/specs/slice-2/identity.md, I61, on the real host, for a plan that carries a command about access: what it answers with, and
/// who approves it when it waits. Whoever ran the plan sees that the step ran, or the code it was refused with; what it contains only
/// who may read that command's own history. On REST and MCP, run and simulated, and the whole answer is searched. Needs Docker.
/// </summary>
public sealed class GuardedPlansTests(GuardedPlansHost given) : IClassFixture<GuardedPlansHost>
{
    private const string Invite = "identity.invite-person";

    public static TheoryData<string> Surfaces() => ["REST", "REST simulate", "MCP", "MCP simulate"];

    [Theory]
    [MemberData(nameof(Surfaces))]
    public async Task I61_a_step_about_access_is_answered_without_its_contents_to_who_may_not_read_them(string surface)
    {
        // [SCENARIO] I61: that the step ran, and what kinds of records it saved, stay.
        var number = given.NextNumber();

        var (answer, body) = await given.AnswerAsync(surface, mayRead: false, number);

        Assert.True(answer.Succeeded, body);
        Assert.DoesNotContain(GuardedPlansHost.Email(number), body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(GuardedPlansHost.Person, body, StringComparison.OrdinalIgnoreCase);
        var step = Assert.Single(answer.Steps, s => s.Command == Invite);
        Assert.True(step.Succeeded, body);
        Assert.Equal(["identity.email", "identity.invitation", "identity.owner"], step.Records.Select(r => r.Record).Distinct().Order(StringComparer.Ordinal));
        Assert.All(step.Records, r => Assert.All(r.Data.EnumerateObject(), m => Assert.Equal(JsonValueKind.Null, m.Value.ValueKind)));
        Assert.All(step.Records, r => Assert.Equal(r.Data.EnumerateObject().Select(m => m.Name), r.Redacted));
    }

    [Theory]
    [MemberData(nameof(Surfaces))]
    public async Task I61_a_refused_step_about_access_is_answered_with_code_field_and_rule_to_who_may_not_read_it(string surface)
    {
        // [SCENARIO] I61: the message, the suggestion and the arguments of an error belong to the contents.
        var (answer, body) = await given.AnswerAsync(surface, mayRead: false, GuardedPlansHost.Known);

        Assert.False(answer.Succeeded, body);
        Assert.DoesNotContain(DevTenant.Admin, body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(DevTenant.AdminPersonId.ToString("D"), body, StringComparison.OrdinalIgnoreCase);
        var expected = new TypedError(IdentityErrors.AlreadyMember, ContractEndpoints.ContentsHiddenMessage, "email", "not-a-member");
        Assert.Equal(expected, Assert.Single(Assert.Single(answer.Steps, s => s.Command == Invite).Errors));
        Assert.Equal(expected, Assert.Single(answer.Errors));
    }

    [Theory]
    [MemberData(nameof(Surfaces))]
    public async Task I61_who_may_read_the_step_is_answered_with_it(string surface)
    {
        // [SCENARIO] I61: the control: the same searches find what they look for.
        var number = given.NextNumber();

        var (accepted, body) = await given.AnswerAsync(surface, mayRead: true, number);
        var (refused, refusal) = await given.AnswerAsync(surface, mayRead: true, GuardedPlansHost.Known);

        Assert.True(accepted.Succeeded, body);
        Assert.Contains(GuardedPlansHost.Email(number), body, StringComparison.Ordinal);
        Assert.False(refused.Succeeded, refusal);
        Assert.Contains(DevTenant.Admin, refusal, StringComparison.Ordinal);
        Assert.Contains(DevTenant.AdminPersonId.ToString("D"), refusal, StringComparison.Ordinal);
        if (surface.StartsWith("REST", StringComparison.Ordinal))
        {
            // Over MCP a person's name is hidden from an agent anyway (spec agent-redaction).
            Assert.Contains(GuardedPlansHost.Person, body, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData(GuardedPlansHost.FollowUp)]
    [InlineData(GuardedPlansHost.HeldSchedule)]
    public async Task I61_a_plan_that_carries_a_guarded_command_is_approved_only_by_who_may_run_it(string plan)
    {
        // [SCENARIO] I61: this person may run every step of the plan, but not what it carries beside them.
        foreach (var simulate in new[] { true, false })
        {
            var (status, body) = await given.DecideAsync("approval.approve", given.AdministratorWithoutScope, plan, simulate);

            Assert.True(status == HttpStatusCode.Forbidden, body);
            var error = Assert.Single(ErrorsOf(body));
            Assert.Equal((AccessErrorCodes.MissingScope, NewDayScopes.IdentityAdmin, Invite), (error.Code, error.Rule, error.Args?["command"]));
        }

        // Still waiting, for somebody with the right to approve it, or for anybody who decides on approvals to reject it.
        var (approved, answer) = await given.DecideAsync("approval.approve", given.Administrator, plan, simulate: true);
        Assert.True(approved == HttpStatusCode.OK, answer);
        var (rejected, rejection) = await given.DecideAsync("approval.reject", given.AdministratorWithoutScope, plan, simulate: true);
        Assert.True(rejected == HttpStatusCode.OK, rejection);
    }

    [Fact]
    public async Task I61_the_right_to_a_guarded_follow_up_is_the_approvers_right_at_that_moment()
    {
        // [SCENARIO] I61: the scope is in the token, and the role was taken away since. The step itself this person may still run.
        var (status, body) = await given.DecideAsync("approval.approve", given.FormerAdministrator, GuardedPlansHost.FollowUp, simulate: true);

        Assert.True(status == HttpStatusCode.Forbidden, body);
        var error = Assert.Single(ErrorsOf(body));
        Assert.Equal((AccessErrorCodes.NotPermitted, "role"), (error.Code, error.Rule));
        Assert.Contains(Invite, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task I61_whoever_made_a_plan_that_approves_another_needs_the_right_to_what_that_one_carries()
    {
        // [SCENARIO] I61, policy-engine decision 16: the approver has every right; the accountant's plan approves the other one.
        var (status, body) = await given.DecideAsync("approval.approve", given.Administrator, GuardedPlansHost.Wrapped, simulate: true);

        Assert.True(status == HttpStatusCode.Forbidden, body);
        var error = Assert.Single(ErrorsOf(body));
        Assert.Equal((ApprovalErrorCodes.AskerNotPermitted, Invite), (error.Code, error.Args?["command"]));

        // The control: the same plan around an ordinary one.
        var (ordinary, answer) = await given.DecideAsync("approval.approve", given.Administrator, GuardedPlansHost.OrdinaryWrapped, simulate: true);
        Assert.True(ordinary == HttpStatusCode.OK, answer);
    }

    [Fact]
    public async Task I61_an_ordinary_follow_up_asks_the_approver_for_no_right_of_its_own()
    {
        // [SCENARIO] I61, policy-engine decision 6: the accountant may not create accounts; the follow-up of the plan does.
        var (status, body) = await given.DecideAsync("approval.approve", given.Accountant, GuardedPlansHost.OrdinaryFollowUp, simulate: true);

        Assert.True(status == HttpStatusCode.OK, body);
        Assert.Contains("account.create", body, StringComparison.Ordinal);
    }

    private static IReadOnlyList<TypedError> ErrorsOf(string body) =>
        (JsonSerializer.Deserialize<ErrorResponse>(body, ContractJson.Options) ?? throw new InvalidOperationException("JSON null body.")).Errors;
}

/// <summary>
/// The real host with identity on PostgreSQL, the demo company, and one more module: its command is about a customer, and its reactor
/// invites somebody or creates an account. The plans of one person, <c>asker</c>, wait for approval, and so does the accountant's change
/// of a customer; nobody else's do.
/// </summary>
public sealed class GuardedPlansHost : IAsyncLifetime
{
    public const string Person = "Invited Person";

    /// <summary>The number that invites somebody who is a member already.</summary>
    public const int Known = 0;

    public const string FollowUp = "a follow-up about access";
    public const string HeldSchedule = "a schedule with a step about access";
    public const string Wrapped = "the accountant's plan, which approves the one with the follow-up about access";
    public const string OrdinaryFollowUp = "an ordinary follow-up";
    public const string OrdinaryWrapped = "the accountant's plan, which approves an ordinary one";

    /// <summary>The number whose follow-up is an ordinary command.</summary>
    private const int CreatesAccount = -1;

    private readonly Postgres _postgres = new();
    private readonly Dictionary<string, Guid> _approvals = new(StringComparer.Ordinal);
    private IdentityTestHost? _host;
    private int _number;

    public string Accountant { get; private set; } = "";

    public string Administrator { get; private set; } = "";

    /// <summary>The administrator, signed in without <c>identity.admin</c>.</summary>
    public string AdministratorWithoutScope { get; private set; } = "";

    /// <summary>The accountant, signed in while they were an administrator too; they are none any more.</summary>
    public string FormerAdministrator { get; private set; } = "";

    private string AccountantAgent { get; set; } = "";

    private string AdministratorAgent { get; set; } = "";

    private IdentityTestHost Host => _host ?? throw new InvalidOperationException("The fixture has not started.");

    public static string Email(int number) => $"invited.person.{number}@example.com";

    /// <summary>A number nobody was invited with yet.</summary>
    public int NextNumber() => Interlocked.Increment(ref _number);

    public async ValueTask InitializeAsync()
    {
        const string Decide = " approval.decide";
        await _postgres.InitializeAsync();
        _host = await IdentityTestHost.StartOnDatabaseAsync(
            await _postgres.CreateDatabaseAsync(), modules: [new PolicyModule(), new SchedulerModule(), new WelcomingModule(), .. SalesModules()]);
        var kernel = KernelOf(_host);
        var acme = Guid.NewGuid();
        await GivenAsync(kernel, Demo, EstonianDemoCompany.Plan(Demo, 2026));
        await GivenAsync(kernel, Demo, Customer(acme, "Acme OÜ", "10000001"));

        var accountant = DevTenant.AccountantPersonId.ToString("D");
        var policy = await kernel.ExecuteAsync(
            PersonOf("owner"),
            CommandPlan.Of(new UpdatePolicy(Guid.NewGuid(),
            [
                new PolicyRule("asker", ActorKind.Person, "*", AutonomyLevel.ApprovalRequired, ActorId: "asker"),
                new PolicyRule("accountant", ActorKind.Person, "customer.update", AutonomyLevel.ApprovalRequired, ActorId: accountant),
            ])),
            Ct);
        Assert.True(policy.Committed, KernelJson.Canonical(policy.Errors));

        Command Rename(string name) => new UpdateCustomer(Guid.NewGuid(), acme, Name: name);
        var asker = PersonOf("asker");
        var bookkeeper = PersonOf(accountant) with { Scopes = [NewDayScopes.ApprovalDecide, NewDayScopes.CustomerWrite] };
        await HoldAsync(kernel, FollowUp, asker, new WelcomeCustomer(Guid.NewGuid(), NextNumber()));
        await HoldAsync(kernel, HeldSchedule, asker, new CreateSchedule(Guid.NewGuid(), "invite-later", "Invite later", [InviteStep()], new Recurrence("0 6 * * *", "Europe/Tallinn"), Enabled: false, Reason: Reason));
        await HoldAsync(kernel, OrdinaryFollowUp, asker, new WelcomeCustomer(Guid.NewGuid(), CreatesAccount));
        await HoldAsync(kernel, "ordinary", asker, Rename("Acme Grupp OÜ"));
        await HoldAsync(kernel, Wrapped, bookkeeper, new ApproveApproval(Guid.NewGuid(), _approvals[FollowUp]), Rename("Acme Kaubandus OÜ"));
        await HoldAsync(kernel, OrdinaryWrapped, bookkeeper, new ApproveApproval(Guid.NewGuid(), _approvals["ordinary"]), Rename("Acme Tootmine OÜ"));

        Accountant = (await _host.SignInWebAsync(DevTenant.Accountant, AccountantScopes + Decide)).RequireAccessToken();
        Administrator = (await _host.SignInWebAsync(DevTenant.Admin, AdminScopes + Decide)).RequireAccessToken();
        AdministratorWithoutScope = (await _host.SignInWebAsync(DevTenant.Admin, "openid customer.write setup.admin" + Decide)).RequireAccessToken();
        AccountantAgent = (await _host.SignInMcpAsync(DevTenant.Accountant, AccountantScopes)).RequireAccessToken();
        AdministratorAgent = (await _host.SignInMcpAsync(DevTenant.Admin, AdminScopes)).RequireAccessToken();
        await GivenAsync(kernel, Guid.Empty, new AssignRole(Guid.NewGuid(), DevTenant.AccountantPersonId, "Admin"));
        FormerAdministrator = (await _host.SignInWebAsync(DevTenant.Accountant, AdminScopes + Decide)).RequireAccessToken();
        await GivenAsync(kernel, Guid.Empty, new RemoveRole(Guid.NewGuid(), DevTenant.AccountantPersonId, "Admin"));
    }

    public async ValueTask DisposeAsync()
    {
        if (_host is not null)
        {
            await _host.DisposeAsync();
        }

        await _postgres.DisposeAsync();
    }

    /// <summary>What <c>customer.welcome</c> answers on a surface, read as the wire record, and everything that was sent.</summary>
    public async Task<(CommandResult Answer, string Body)> AnswerAsync(string surface, bool mayRead, int number)
    {
        const string Welcome = "customer.welcome";
        var input = new JsonObject { ["commandId"] = Guid.NewGuid(), ["number"] = number };
        var simulate = surface.EndsWith(" simulate", StringComparison.Ordinal);
        if (surface.StartsWith("REST", StringComparison.Ordinal))
        {
            var (_, body) = await SendAsync(mayRead ? Administrator : Accountant, Welcome, input, simulate);
            return (Read(body), body);
        }

        await using var mcp = await McpAgentSession.ConnectAsync(Host, mayRead ? AdministratorAgent : AccountantAgent, DemoId);
        var called = simulate
            ? await McpAgentSession.CallAsync(mcp, McpToolSchema.SimulateTool, Because(new JsonObject { ["steps"] = new JsonArray(new JsonObject { ["command"] = Welcome, ["input"] = input }) }))
            : await McpAgentSession.CallAsync(mcp, McpToolSchema.ToolName(Welcome), Because(input));
        return (Read(McpAgentSession.Structured(called).ToJsonString()), McpAgentSession.Wire(called).ToJsonString());
    }

    /// <summary>Approves or rejects a waiting plan over REST.</summary>
    public Task<(HttpStatusCode Status, string Body)> DecideAsync(string command, string token, string plan, bool simulate)
    {
        var input = new JsonObject { ["commandId"] = Guid.NewGuid(), ["approvalId"] = _approvals[plan] };
        if (command == "approval.reject")
        {
            input["reason"] = "not-needed";
        }

        return SendAsync(token, command, input, simulate);
    }

    private async Task<(HttpStatusCode Status, string Body)> SendAsync(string token, string command, JsonObject input, bool simulate)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/commands/{command}" + (simulate ? "/simulate" : ""));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.TryAddWithoutValidation(IdentityPaths.CompanyHeader, DemoId);
        request.Content = new StringContent(Because(input).ToJsonString(), Encoding.UTF8, "application/json");
        using var response = await Host.Client.SendAsync(request, Ct);
        return (response.StatusCode, await response.Content.ReadAsStringAsync(Ct));
    }

    private static CommandResult Read(string body) =>
        JsonSerializer.Deserialize<CommandResult>(body, ContractJson.Options) ?? throw new InvalidOperationException("JSON null body.");

    private static CommandContext PersonOf(string id) =>
        Seed(Demo) with { Actor = new Actor(id, ActorKind.Person), SignedInAt = DateTimeOffset.UtcNow, Provenance = new Provenance(Reason) };

    private static ScheduledStep InviteStep() => new(
        "identity.invite-person",
        JsonSerializer.SerializeToElement(new { invitationId = Guid.NewGuid(), email = "invited.later@example.com", expiresOn = new DateOnly(2099, 1, 1), roles = new[] { new { role = "Accountant" } } }));

    /// <summary>Asks for a plan straight on the kernel, which knows no scopes or roles; the policy holds it.</summary>
    private async Task HoldAsync(PostgresKernel kernel, string name, CommandContext person, params Command[] commands)
    {
        var asked = await kernel.ExecuteAsync(person, new CommandPlan(Guid.NewGuid(), commands), Ct);
        Assert.True(!asked.Committed && asked.Policy?.ApprovalId is not null, $"Test setup: '{name}' must wait for approval; got {KernelJson.Canonical(asked.Errors)}");
        _approvals[name] = asked.Policy!.ApprovalId!.Value;
    }

    /// <summary>A command about a customer, whose reactor invites somebody or creates an account.</summary>
    private sealed class WelcomingModule : IModule, ISyncReactor<CustomerWelcomed>
    {
        public string Name => "test-welcoming";

        public void Register(IModuleBuilder builder) => builder
            .Event<CustomerWelcomed>()
            .Projection<CustomerWelcomed>("test.welcome", (_, e) => e as CustomerWelcomed)
            .Handle<WelcomeCustomer>((c, reads) => Decision.Emit(
                StreamId.For("test.welcome", c.CommandId.ToString("D")),
                new CustomerWelcomed(DerivedIds.For(reads.Context.Tenant, "test-welcome", c.CommandId.ToString("D")), c.Number)))
            .React(this);

        public IEnumerable<Command> React(CustomerWelcomed @event, IReadContext reads) =>
        [
            @event.Number == CreatesAccount
                ? new CreateAccount(@event.FollowUp, "9991", "Welcome gifts", AccountCategory.Expense)
                : new InvitePerson(
                    @event.FollowUp, @event.FollowUp, @event.Number == Known ? DevTenant.Admin : Email(@event.Number), new DateOnly(2099, 1, 1),
                    [new RoleGrant("Accountant", [Demo])], Person),
        ];
    }
}

/// <summary>Test command of <see cref="GuardedPlansHost"/>.</summary>
[ContractName("customer.welcome")]
public sealed record WelcomeCustomer(Guid CommandId, int Number) : Command(CommandId);

/// <summary>Test event of <see cref="GuardedPlansHost"/>.</summary>
[ContractName("test.customer-welcomed")]
public sealed record CustomerWelcomed(Guid FollowUp, int Number) : Event;
