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
using static NewDay.Host.Tests.Identity.ReadSurface;

namespace NewDay.Host.Tests.Identity;

/// <summary>
/// docs/specs/slice-2/identity.md, I61 (erratum of 22 Dec 2026), on the real host with PostgreSQL (needs Docker): who may read an
/// approval or a schedule that carries <c>identity.*</c> or <c>person-data.*</c> commands.
/// </summary>
public sealed class ApprovalHistoryAccessTests(ApprovalHistoryHost given) : IClassFixture<ApprovalHistoryHost>
{
    /// <summary>The records that carry such a command, by the name the fixture gave them.</summary>
    public static TheoryData<string> Guarded() =>
    [
        ApprovalHistoryHost.Pending, ApprovalHistoryHost.Rejected, ApprovalHistoryHost.Approved, ApprovalHistoryHost.PersonData,
        ApprovalHistoryHost.FollowUp, ApprovalHistoryHost.HeldSchedule, ApprovalHistoryHost.Schedule, ApprovalHistoryHost.ChangedSchedule,
    ];

    public static TheoryData<string> Ordinary() =>
        [ApprovalHistoryHost.OrdinaryPending, ApprovalHistoryHost.OrdinaryRejected, ApprovalHistoryHost.OrdinaryApproved, ApprovalHistoryHost.OrdinarySchedule];

    [Theory]
    [MemberData(nameof(Guarded))]
    public async Task I61_who_lacks_identity_admin_gets_the_answer_for_a_record_that_does_not_exist(string record)
    {
        // [SCENARIO] I61: also when free text is asked for.
        foreach (var query in new[] { "", "?includeFreeText=true" })
        {
            await AssertHiddenAsync(given.Accountant, given.PathOf(record), query);
        }
    }

    [Theory]
    [MemberData(nameof(Guarded))]
    public async Task I61_an_administrator_reads_it(string record)
    {
        // [SCENARIO] I61: the control.
        var (status, body) = await given.GetAsync(given.PathOf(record), given.Admin);

        Assert.True(status == HttpStatusCode.OK, $"{(int)status}: {body}");
        Assert.Contains(record == ApprovalHistoryHost.PersonData ? "person-data.export" : ApprovalHistoryHost.Email, body, StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(Guarded))]
    public async Task I61_an_administrator_whose_token_lacks_the_scope_is_answered_as_for_an_identity_record(string record)
    {
        // [SCENARIO] I61: the right is that of the identity record's own history, not that of the role.
        var (own, _) = await given.GetAsync(given.InvitationPath, given.AdminWithoutScope);
        Assert.Equal(HttpStatusCode.NotFound, own);

        await AssertHiddenAsync(given.AdminWithoutScope, given.PathOf(record), "");
    }

    [Theory]
    [MemberData(nameof(Ordinary))]
    public async Task I61_an_ordinary_record_is_read_by_the_accountant(string record)
    {
        // [SCENARIO] I61: pending, rejected, approved, and a schedule.
        var (status, body) = await given.GetAsync(given.PathOf(record), given.Accountant);

        Assert.True(status == HttpStatusCode.OK, $"{(int)status}: {body}");
        Assert.NotEmpty(Arr(JsonNode.Parse(body)!["changes"]));
    }

    [Fact]
    public async Task I61_the_record_of_a_schedule_with_an_identity_step_is_hidden_as_its_history_is()
    {
        // [SCENARIO] I61: the schedule as it is now, read by its code. One whose steps are ordinary now is read by everybody.
        var absent = await given.GetAsync("/records/schedule/no-such-schedule", given.Accountant);
        var (status, body) = await given.GetAsync("/records/schedule/invite", given.Accountant);
        var (adminStatus, adminBody) = await given.GetAsync("/records/schedule/invite", given.Admin);
        foreach (var code in new[] { "rates", "invite-once" })
        {
            Assert.Equal(HttpStatusCode.OK, (await given.GetAsync("/records/schedule/" + code, given.Accountant)).Status);
        }

        Assert.Equal(HttpStatusCode.OK, adminStatus);
        Assert.Contains(ApprovalHistoryHost.Email, adminBody, StringComparison.Ordinal);
        Assert.DoesNotContain(ApprovalHistoryHost.Email, body, StringComparison.Ordinal);
        Assert.Equal(absent.Status, status);
        Assert.Equal(absent.Body.Replace("no-such-schedule", "KEY", StringComparison.Ordinal), body.Replace("invite", "KEY", StringComparison.Ordinal));
    }

    [Theory]
    [MemberData(nameof(Guarded))]
    public async Task I61_get_history_answers_an_agent_as_the_route_does(string record)
    {
        // [SCENARIO] I61: the accountant's agent is refused as for a record that does not exist; the administrator's agent is
        // answered as for an identity record.
        var (category, key) = given.Records[record];
        await using (var mcp = await McpAgentSession.ConnectAsync(given.Host, given.AccountantAgent, DemoId))
        {
            var hidden = await HistoryAsync(mcp, category, key);
            var absent = ApprovalHistoryHost.Absent(category);
            var missing = await HistoryAsync(mcp, category, absent);
            Assert.True(hidden.IsError == true, "The accountant's agent must be refused; got " + McpAgentSession.Text(hidden));
            Assert.True(missing.IsError == true, "A record that does not exist must be answered the same way; got " + McpAgentSession.Text(missing));
            Assert.Equal(
                McpAgentSession.Wire(missing).ToJsonString().Replace(absent, "KEY", StringComparison.Ordinal),
                McpAgentSession.Wire(hidden).ToJsonString().Replace(key, "KEY", StringComparison.Ordinal));
        }

        await using (var mcp = await McpAgentSession.ConnectAsync(given.Host, given.AdminAgent, DemoId))
        {
            var own = await HistoryAsync(mcp, "identity.invitation", given.Invitation.ToString("D"));
            Assert.Equal(own.IsError == true, (await HistoryAsync(mcp, category, key)).IsError == true);
        }
    }

    [Fact]
    public async Task I61_get_history_of_an_ordinary_approval_answers_the_accountants_agent_without_the_reason()
    {
        // [SCENARIO] I61, ADR 0005
        var (category, key) = given.Records[ApprovalHistoryHost.OrdinaryPending];
        await using var mcp = await McpAgentSession.ConnectAsync(given.Host, given.AccountantAgent, DemoId);
        var answer = await HistoryAsync(mcp, category, key);

        Assert.False(answer.IsError == true, McpAgentSession.Text(answer));
        Assert.DoesNotContain(ApprovalHistoryHost.WhyAsked, McpAgentSession.Wire(answer).ToJsonString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(ApprovalHistoryHost.OrdinaryPending)]
    [InlineData(ApprovalHistoryHost.OrdinaryRejected)]
    [InlineData(ApprovalHistoryHost.OrdinaryApproved)]
    public async Task ADR0005_the_reason_the_asker_gave_is_returned_only_when_free_text_is_asked_for(string record)
    {
        // [SCENARIO] ADR 0005 decision 2: the reason is free text.
        var (_, without) = await given.GetAsync(given.PathOf(record), given.Accountant);
        var (_, with) = await given.GetAsync(given.PathOf(record) + "?includeFreeText=true", given.Accountant);

        Assert.Contains(ApprovalHistoryHost.WhyAsked, with, StringComparison.Ordinal);
        Assert.DoesNotContain(ApprovalHistoryHost.WhyAsked, without, StringComparison.Ordinal);
    }

    private static async Task<ModelContextProtocol.Protocol.CallToolResult> HistoryAsync(ModelContextProtocol.Client.McpClient mcp, string category, string key) =>
        await McpAgentSession.CallAsync(mcp, "get_history", new JsonObject { ["category"] = category, ["key"] = key });

    /// <summary>404, and the same in every byte as for a record of the category that does not exist, but for the key asked for.</summary>
    private async Task AssertHiddenAsync(string token, string path, string query)
    {
        var parts = path.Split('/', 4);
        var absent = ApprovalHistoryHost.Absent(parts[2]);
        var (status, body) = await given.GetAsync(path + query, token);
        var (absentStatus, absentBody) = await given.GetAsync($"/history/{parts[2]}/{absent}{query}", token);

        Assert.True(status == HttpStatusCode.NotFound, $"Must be 404; got {(int)status}.");
        Assert.Equal((status, body.Replace(parts[3], "KEY", StringComparison.Ordinal)), (absentStatus, absentBody.Replace(absent, "KEY", StringComparison.Ordinal)));
    }
}

/// <summary>One host and database: approvals and schedules with and without an identity or personal-data command. The tests only read.</summary>
public sealed class ApprovalHistoryHost : IAsyncLifetime
{
    public const string Pending = "mixed plan, pending";
    public const string Rejected = "mixed plan, rejected";
    public const string Approved = "mixed plan, approved";
    public const string PersonData = "plan with person-data.export";
    public const string FollowUp = "plan with an identity follow-up";
    public const string HeldSchedule = "approval of a schedule with an identity step";
    public const string Schedule = "schedule with an identity step";
    public const string ChangedSchedule = "schedule that had an identity step";
    public const string OrdinaryPending = "ordinary, pending";
    public const string OrdinaryRejected = "ordinary, rejected";
    public const string OrdinaryApproved = "ordinary, approved";
    public const string OrdinarySchedule = "ordinary schedule";

    public const string Email = "invited.person@example.com";
    public const string WhyAsked = "Because the asker wrote this";

    private readonly Postgres _postgres = new();
    private readonly Guid _person = Guid.NewGuid();
    private IdentityTestHost? _host;
    private int _names;

    internal IdentityTestHost Host => _host ?? throw new InvalidOperationException("The fixture has not started.");

    public Dictionary<string, (string Category, string Key)> Records { get; } = new(StringComparer.Ordinal);

    public Guid Invitation { get; } = Guid.NewGuid();

    public string InvitationPath => $"/history/identity.invitation/{Invitation:D}";

    public string Accountant { get; private set; } = "";

    public string Admin { get; private set; } = "";

    public string AdminWithoutScope { get; private set; } = "";

    public string AccountantAgent { get; private set; } = "";

    public string AdminAgent { get; private set; } = "";

    public string PathOf(string record) => $"/history/{Records[record].Category}/{Records[record].Key}";

    /// <summary>A key of the category's form that names nothing.</summary>
    public static string Absent(string category) => category == Schedules.Category ? DemoId + ":no-such-schedule" : $"{DemoId}:{Guid.NewGuid():D}";

    public async Task<(HttpStatusCode Status, string Body)> GetAsync(string path, string token)
    {
        using var response = await ReadSurface.GetAsync(Host, path, token, DemoId);
        return (response.StatusCode, await response.Content.ReadAsStringAsync(CancellationToken.None));
    }

    public async ValueTask InitializeAsync()
    {
        await _postgres.InitializeAsync();
        _host = await IdentityTestHost.StartOnDatabaseAsync(await _postgres.CreateDatabaseAsync(), modules: [new PolicyModule(), new SchedulerModule(), new InvitingModule(), .. SalesModules()]);
        var kernel = KernelOf(_host);
        await GivenAsync(kernel, Demo, EstonianDemoCompany.Plan(Demo, 2026));
        await GivenAsync(kernel, Demo, new Modules.Sales.CreateCustomer(Guid.NewGuid(), _person, "Mari Maasikas", EstonianPostingGroups.Domestic, VatTreatment: NewDay.Modules.Finance.PartyVatTreatment.Domestic));

        // Saved before the policy, so nobody has to approve them.
        await CommitAsync(kernel, new InvitePerson(Guid.NewGuid(), Invitation, "somebody.else@example.com", Expires, [new RoleGrant("Accountant")]));
        await ScheduleAsync(kernel, Schedule, "invite", InviteStep());
        await ScheduleAsync(kernel, OrdinarySchedule, "rates", RateStep());
        await ScheduleAsync(kernel, ChangedSchedule, "invite-once", InviteStep());
        await CommitAsync(kernel, new UpdateSchedule(Guid.NewGuid(), "invite-once", "Now ordinary", [RateStep()], Mornings, WhyAsked));

        await CommitAsync(kernel, new UpdatePolicy(Guid.NewGuid(), [new PolicyRule("all-people", ActorKind.Person, "*", AutonomyLevel.ApprovalRequired)]));
        await HoldAsync(kernel, Pending, Rename(), Invite());
        await DecideAsync(kernel, await HoldAsync(kernel, Rejected, Rename(), Invite()), approve: false);
        await DecideAsync(kernel, await HoldAsync(kernel, Approved, Rename(), Invite()), approve: true);
        await HoldAsync(kernel, PersonData, Rename(), new ExportPersonalData(Guid.NewGuid(), [new PersonalDataSubjectRef("customer", _person)]));
        await HoldAsync(kernel, FollowUp, new AskInvitation(Guid.NewGuid()));
        await HoldAsync(kernel, HeldSchedule, new CreateSchedule(Guid.NewGuid(), "invite-later", "Invite later", [InviteStep()], Mornings, Enabled: false, Reason: WhyAsked));
        await HoldAsync(kernel, OrdinaryPending, Rename());
        await DecideAsync(kernel, await HoldAsync(kernel, OrdinaryRejected, Rename()), approve: false);
        await DecideAsync(kernel, await HoldAsync(kernel, OrdinaryApproved, Rename()), approve: true);

        Accountant = (await _host.SignInWebAsync(DevTenant.Accountant, AccountantScopes)).RequireAccessToken();
        Admin = (await _host.SignInWebAsync(DevTenant.Admin, AdminScopes)).RequireAccessToken();
        AdminWithoutScope = (await _host.SignInWebAsync(DevTenant.Admin, "openid customer.write sales.post setup.admin")).RequireAccessToken();
        AccountantAgent = (await _host.SignInMcpAsync(DevTenant.Accountant, AccountantScopes)).RequireAccessToken();
        AdminAgent = (await _host.SignInMcpAsync(DevTenant.Admin, AdminScopes)).RequireAccessToken();
    }

    public async ValueTask DisposeAsync()
    {
        if (_host is not null)
        {
            await _host.DisposeAsync();
        }

        await _postgres.DisposeAsync();
    }

    private static DateOnly Expires => DateOnly.FromDateTime(DateTime.UtcNow.AddDays(5));

    private static Recurrence Mornings => new("0 6 * * *", "Europe/Tallinn");

    private static CommandContext Asker(string id) =>
        Seed(Demo) with { Actor = new Actor(id, ActorKind.Person), SignedInAt = DateTimeOffset.UtcNow, Provenance = new Provenance(WhyAsked) };

    private static InvitePerson Invite() => new(Guid.NewGuid(), Guid.NewGuid(), Email, Expires, [new RoleGrant("Accountant")], "Invited Person");

    private static ScheduledStep InviteStep() => new(
        "identity.invite-person",
        JsonSerializer.SerializeToElement(new { invitationId = Guid.NewGuid(), email = Email, expiresOn = Expires, roles = new[] { new { role = "Accountant" } } }));

    private static ScheduledStep RateStep() => new("currency.set-exchange-rate", JsonElement.Parse("""{"currency":"USD","validFrom":"2026-11-01","rate":0.95}"""));

    /// <summary>The ordinary request. Not <c>customer.create</c>, which this project fakes: the kernel would not store it (<see cref="FakedCommandsTests"/>).</summary>
    private Command Rename() => new Modules.Sales.UpdateCustomer(Guid.NewGuid(), _person, Name: "Klient " + ++_names);

    private static async Task CommitAsync(PostgresKernel kernel, Command command)
    {
        var result = await kernel.ExecuteAsync(Asker("owner"), CommandPlan.Of(command), CancellationToken.None);
        Assert.True(result.Committed && result.Succeeded, $"Test setup: {command.GetType().Name} must commit; got {KernelJson.Canonical(result.Errors)}");
    }

    private async Task ScheduleAsync(PostgresKernel kernel, string name, string code, ScheduledStep step)
    {
        await CommitAsync(kernel, new CreateSchedule(Guid.NewGuid(), code, code, [step], Mornings, Enabled: false, Reason: WhyAsked));
        var stream = Schedules.Record(new CompanyId(Demo), code);
        Records[name] = (stream.Category, stream.Key);
    }

    /// <summary>Asks for the plan; the policy holds it.</summary>
    private async Task<Guid> HoldAsync(PostgresKernel kernel, string name, params Command[] commands)
    {
        var result = await kernel.ExecuteAsync(Asker("asker"), new CommandPlan(Guid.NewGuid(), commands), CancellationToken.None);
        var id = result.Policy?.ApprovalId;
        Assert.True(!result.Committed && id is not null, $"Test setup: '{name}' must wait for approval; got committed {result.Committed}, {KernelJson.Canonical(result.Errors)}");
        var stream = Approvals.Stream(new CompanyId(Demo), id.Value);
        Records[name] = (stream.Category, stream.Key);
        return id.Value;
    }

    private static Task DecideAsync(PostgresKernel kernel, Guid approval, bool approve) =>
        CommitAsync(kernel, approve ? new ApproveApproval(Guid.NewGuid(), approval) : new RejectApproval(Guid.NewGuid(), approval, default));

    /// <summary>A module whose own command is ordinary, and whose reactor invites somebody because of it.</summary>
    private sealed class InvitingModule : IModule, ISyncReactor<InvitationAsked>
    {
        public string Name => "test-inviting";

        public void Register(IModuleBuilder builder) => builder
            .Event<InvitationAsked>()
            .Projection<InvitationAsked>("test.asked", (_, e) => e as InvitationAsked)
            .Handle<AskInvitation>((c, _) => Decision.Emit(StreamId.For("test.asked", c.CommandId.ToString("D")), new InvitationAsked(Derived(c.CommandId))))
            .React(this);

        public IEnumerable<Command> React(InvitationAsked @event, IReadContext reads) =>
            [new InvitePerson(@event.Invitation, @event.Invitation, Email, new DateOnly(2099, 1, 1), [new RoleGrant("Accountant")])];

        private static Guid Derived(Guid id)
        {
            var bytes = id.ToByteArray();
            bytes[0] ^= 0xFF;
            return new Guid(bytes);
        }
    }
}

/// <summary>Test command of <see cref="ApprovalHistoryHost"/>.</summary>
[ContractName("test.ask-invitation")]
public sealed record AskInvitation(Guid CommandId) : Command(CommandId);

/// <summary>Test event of <see cref="ApprovalHistoryHost"/>.</summary>
[ContractName("test.invitation-asked")]
public sealed record InvitationAsked(Guid Invitation) : Event;
