using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using NewDay.Contracts;
using NewDay.Host.Identity;
using NewDay.Kernel;
using NewDay.Localization.EE;
using static NewDay.Host.Tests.Identity.ReadSurface;

namespace NewDay.Host.Tests.Identity;

/// <summary>
/// Spec docs/specs/slice-2/identity.md, I61, on the real host: what a command answers with when a step of its plan is about access.
/// Whoever ran the plan sees that the step ran, or the code it was refused with; what it contains only who may read that command's own
/// history. On REST and MCP, run and simulated, and the whole answer is searched. Needs Docker.
/// </summary>
public sealed class GuardedAnswersTests(GuardedAnswersHost given) : IClassFixture<GuardedAnswersHost>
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
        Assert.DoesNotContain(GuardedAnswersHost.Email(number), body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(GuardedAnswersHost.Person, body, StringComparison.OrdinalIgnoreCase);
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
        var (answer, body) = await given.AnswerAsync(surface, mayRead: false, GuardedAnswersHost.Known);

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
        var (refused, refusal) = await given.AnswerAsync(surface, mayRead: true, GuardedAnswersHost.Known);

        Assert.True(accepted.Succeeded, body);
        Assert.Contains(GuardedAnswersHost.Email(number), body, StringComparison.Ordinal);
        Assert.False(refused.Succeeded, refusal);
        Assert.Contains(DevTenant.Admin, refusal, StringComparison.Ordinal);
        Assert.Contains(DevTenant.AdminPersonId.ToString("D"), refusal, StringComparison.Ordinal);
        if (surface.StartsWith("REST", StringComparison.Ordinal))
        {
            // Over MCP a person's name is hidden from an agent anyway (spec agent-redaction).
            Assert.Contains(GuardedAnswersHost.Person, body, StringComparison.Ordinal);
        }
    }
}

/// <summary>
/// The real host with identity on PostgreSQL, the demo company, and one more module: its command is about a customer, and somebody is
/// invited because of it. The accountant and the administrator are signed in on REST and over MCP.
/// </summary>
public sealed class GuardedAnswersHost : IAsyncLifetime
{
    public const string Person = "Invited Person";

    /// <summary>The number that invites somebody who is a member already.</summary>
    public const int Known = 0;

    private readonly Postgres _postgres = new();
    private readonly Dictionary<(bool Mcp, bool MayRead), string> _tokens = [];
    private IdentityTestHost? _host;
    private int _number;

    private IdentityTestHost Host => _host ?? throw new InvalidOperationException("The fixture has not started.");

    public static string Email(int number) => $"invited.person.{number}@example.com";

    /// <summary>A number nobody was invited with yet.</summary>
    public int NextNumber() => Interlocked.Increment(ref _number);

    public async ValueTask InitializeAsync()
    {
        await _postgres.InitializeAsync();
        _host = await IdentityTestHost.StartOnDatabaseAsync(await _postgres.CreateDatabaseAsync(), modules: [new PolicyModule(), new WelcomingModule(), .. SalesModules()]);
        await GivenAsync(KernelOf(_host), Demo, EstonianDemoCompany.Plan(Demo, 2026));
        _tokens[(false, false)] = (await _host.SignInWebAsync(DevTenant.Accountant, AccountantScopes)).RequireAccessToken();
        _tokens[(false, true)] = (await _host.SignInWebAsync(DevTenant.Admin, AdminScopes)).RequireAccessToken();
        _tokens[(true, false)] = (await _host.SignInMcpAsync(DevTenant.Accountant, AccountantScopes)).RequireAccessToken();
        _tokens[(true, true)] = (await _host.SignInMcpAsync(DevTenant.Admin, AdminScopes)).RequireAccessToken();
    }

    public async ValueTask DisposeAsync()
    {
        if (_host is not null)
        {
            await _host.DisposeAsync();
        }

        await _postgres.DisposeAsync();
    }

    /// <summary>What the command answers on a surface, read as the wire record, and everything that was sent.</summary>
    public async Task<(CommandResult Answer, string Body)> AnswerAsync(string surface, bool mayRead, int number)
    {
        var input = new JsonObject { ["commandId"] = Guid.NewGuid(), ["number"] = number };
        var simulate = surface.EndsWith(" simulate", StringComparison.Ordinal);
        var token = _tokens[(surface.StartsWith("MCP", StringComparison.Ordinal), mayRead)];
        if (surface.StartsWith("MCP", StringComparison.Ordinal))
        {
            await using var mcp = await McpAgentSession.ConnectAsync(Host, token, DemoId);
            var called = simulate
                ? await McpAgentSession.CallAsync(mcp, McpToolSchema.SimulateTool, Because(new JsonObject { ["steps"] = new JsonArray(new JsonObject { ["command"] = "customer.welcome", ["input"] = input }) }))
                : await McpAgentSession.CallAsync(mcp, "customer_welcome", Because(input));
            return (Read(McpAgentSession.Structured(called).ToJsonString()), McpAgentSession.Wire(called).ToJsonString());
        }

        using var request = new HttpRequestMessage(HttpMethod.Post, "/commands/customer.welcome" + (simulate ? "/simulate" : ""));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.TryAddWithoutValidation(IdentityPaths.CompanyHeader, DemoId);
        request.Content = new StringContent(Because(input).ToJsonString(), Encoding.UTF8, "application/json");
        using var response = await Host.Client.SendAsync(request, Ct);
        var body = await response.Content.ReadAsStringAsync(Ct);
        return (Read(body), body);
    }

    private static CommandResult Read(string body) =>
        JsonSerializer.Deserialize<CommandResult>(body, ContractJson.Options) ?? throw new InvalidOperationException("JSON null body.");

    /// <summary>A command about a customer, whose reactor invites somebody.</summary>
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
            new InvitePerson(
                @event.Invitation, @event.Invitation, @event.Number == Known ? DevTenant.Admin : Email(@event.Number), new DateOnly(2099, 1, 1),
                [new RoleGrant("Accountant", [Demo])], Person),
        ];
    }
}

/// <summary>Test command of <see cref="GuardedAnswersHost"/>.</summary>
[ContractName("customer.welcome")]
public sealed record WelcomeCustomer(Guid CommandId, int Number) : Command(CommandId);

/// <summary>Test event of <see cref="GuardedAnswersHost"/>.</summary>
[ContractName("test.customer-welcomed")]
public sealed record CustomerWelcomed(Guid Invitation, int Number) : Event;
