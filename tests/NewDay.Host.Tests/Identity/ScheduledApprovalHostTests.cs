using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using NewDay.Contracts;
using NewDay.Host.Identity;
using NewDay.Host.Scheduling;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using static NewDay.Host.Tests.Identity.ReadSurface;

namespace NewDay.Host.Tests.Identity;

/// <summary>
/// Spec docs/specs/slice-4/policy-engine.md decision 19, PE114 and PE117 (#940), with real tokens, scopes and roles on PostgreSQL (needs
/// Docker): a run that the server's own scheduler started waits for a person, and somebody else who may run its step approves it over
/// REST. A run with a step about access never gets that far.
/// </summary>
public sealed class ScheduledApprovalHostTests(Postgres postgres) : IClassFixture<Postgres>
{
    private const string Code = "usd-rate";

    private const string SetRate = "currency.set-exchange-rate";

    private const string Invite = "identity.invite-person";

    private static readonly TenantId Tenant = new(DevTenant.TenantId);

    private static readonly CompanyId Company = new(Demo);

    private static readonly DateOnly RateDate = new(2026, 11, 1);

    [Fact]
    public async Task PE114_a_run_of_the_servers_scheduler_is_approved_by_somebody_else_who_may_run_its_step()
    {
        // [SCENARIO] PE114: the administrator's schedule sets the USD rate, and the policy sends a person's rates to approval.
        var clock = new JumpClock();
        await using var host = await StartAsync(clock, SetRate);
        var kernel = KernelOf(host);

        // Everyone signs in before the clock is moved. The accountant is an administrator too; one of the tokens does not say so.
        await GivenAsync(kernel, Guid.Empty, new AssignRole(Guid.NewGuid(), DevTenant.AccountantPersonId, "Admin"));
        await McpAgentSession.SetAgentCommandsAsync(host, commands => [.. commands, SetRate]);
        var administrator = (await host.SignInWebAsync(DevTenant.Admin, "openid setup.admin")).RequireAccessToken();
        var narrow = (await host.SignInWebAsync(DevTenant.Accountant, "openid approval.decide")).RequireAccessToken();
        var full = (await host.SignInWebAsync(DevTenant.Accountant, "openid approval.decide setup.admin")).RequireAccessToken();
        var agent = (await host.SignInMcpAsync(DevTenant.Accountant, "openid approval.decide setup.admin")).RequireAccessToken();

        await ScheduleAsync(host, clock, administrator, Code, SetRate, new JsonObject { ["currency"] = "USD", ["validFrom"] = "2026-11-01", ["rate"] = 0.95m });

        var waiting = Assert.Single(await RunsAsync(kernel, Code, atLeast: 1));
        Assert.Equal(ScheduleRunOutcome.AwaitingApproval, waiting.Outcome);
        var approval = Approvals.Id(Tenant, Company, waiting.PlanId!.Value);

        // Without the scope of the step: what is missing, and nothing of the scheduler's own record.
        foreach (var simulate in new[] { true, false })
        {
            using var refused = await ApproveAsync(host, narrow, approval, Guid.NewGuid(), simulate);
            var error = await ErrorAsync(refused, HttpStatusCode.Forbidden);
            Assert.Equal((AccessErrorCodes.MissingScope, NewDayScopes.SetupAdmin), (error.Code, error.Rule));
        }

        // Over MCP it is the accountant's agent, and no agent approves, whatever it may run.
        await using (var mcp = await McpAgentSession.ConnectAsync(host, agent, DemoId))
        {
            var answer = await McpAgentSession.CallAsync(
                mcp, McpToolSchema.ToolName("approval.approve"), Because(new JsonObject { ["commandId"] = Guid.NewGuid(), ["approvalId"] = approval }));
            var error = Obj(Assert.Single(Arr(McpAgentSession.Structured(answer)["errors"])));
            Assert.Equal(ApprovalErrorCodes.PersonRequired, Str(error["code"]));
        }

        Assert.False(await RateIsSetAsync(kernel));

        // The accountant with both scopes: simulated, executed, and the same request again.
        var commandId = Guid.NewGuid();
        Assert.Equal((false, false), await ApprovedAsync(host, full, approval, commandId, simulate: true));
        Assert.False(await RateIsSetAsync(kernel));
        Assert.Equal((true, false), await ApprovedAsync(host, full, approval, commandId));
        Assert.Equal((true, true), await ApprovedAsync(host, full, approval, commandId));

        // Recorded once, also when the scheduler looks again.
        await Assert.Single(host.App.Services.GetServices<IHostedService>().OfType<ScheduleWorker>()).TickAsync(Ct);
        Assert.True(await RateIsSetAsync(kernel));
        Assert.Equal(
            [(waiting.Occurrence, ScheduleRunOutcome.AwaitingApproval), (waiting.Occurrence, ScheduleRunOutcome.Succeeded)],
            (await RunsAsync(kernel, Code, atLeast: 2)).Select(r => (r.Occurrence, r.Outcome)));
    }

    [Fact]
    public async Task PE117_a_run_that_invites_a_person_is_refused_so_nobody_is_asked_to_approve_it()
    {
        // [SCENARIO] PE117: the administrator may invite people, and the policy sends a person's invitation to approval. A schedule
        // runs in one company, though, and who has access is the tenant's.
        const string Invitation = "invite-later";
        var clock = new JumpClock();
        await using var host = await StartAsync(clock, Invite);
        var kernel = KernelOf(host);
        var administrator = (await host.SignInWebAsync(DevTenant.Admin, "openid setup.admin identity.admin")).RequireAccessToken();

        await ScheduleAsync(host, clock, administrator, Invitation, Invite, new JsonObject
        {
            ["invitationId"] = Guid.NewGuid(),
            ["email"] = "invited.later@example.com",
            ["expiresOn"] = "2099-01-01",
            ["roles"] = new JsonArray(new JsonObject { ["role"] = "Accountant" }),
        });

        var run = Assert.Single(await RunsAsync(kernel, Invitation, atLeast: 1));
        Assert.Equal((ScheduleRunOutcome.Refused, AccessErrorCodes.NotPermitted), (run.Outcome, Assert.Single(run.Errors).Code));
        var approval = Approvals.Id(Tenant, Company, Schedules.PlanId(Tenant, Company, Invitation, run.Occurrence));
        Assert.Null(await kernel.GetStateAsync(Tenant, Approvals.Stream(Company, approval), Ct));
    }

    /// <summary>The demo company on the real server, whose scheduler looks every second. The policy sends this command of a person to approval.</summary>
    private async Task<IdentityTestHost> StartAsync(JumpClock clock, string needsApproval)
    {
        var host = await IdentityTestHost.StartOnDatabaseAsync(
            await postgres.CreateDatabaseAsync(),
            modules: [new PolicyModule(), new SchedulerModule(), .. SalesModules()],
            settings: [$"{ScheduleWorker.TickSecondsKey}=1"],
            services: services => services.AddSingleton<TimeProvider>(clock));
        var kernel = KernelOf(host);
        await GivenAsync(kernel, Demo, EstonianDemoCompany.Plan(Demo, 2026));
        await GivenAsync(kernel, Demo, EstonianDemoCompany.DemoDataPlan(Demo));
        var owner = Seed(Demo) with { Actor = new Actor("owner", ActorKind.Person), SignedInAt = clock.GetUtcNow(), Provenance = new Provenance(Reason) };
        var policy = await kernel.ExecuteAsync(owner, CommandPlan.Of(new UpdatePolicy(Guid.NewGuid(), [new PolicyRule("asks", ActorKind.Person, needsApproval, AutonomyLevel.ApprovalRequired)])), Ct);
        Assert.True(policy.Committed, KernelJson.Canonical(policy.Errors));
        return host;
    }

    /// <summary>Saves a schedule with one step over REST, due in two minutes, and moves the clock past that.</summary>
    private static async Task ScheduleAsync(IdentityTestHost host, JumpClock clock, string token, string code, string command, JsonObject arguments)
    {
        var due = clock.GetUtcNow().AddMinutes(2);
        _ = await PostCommandAsync(host, token, "schedule.create", new JsonObject
        {
            ["commandId"] = Guid.NewGuid(),
            ["code"] = code,
            ["name"] = code,
            ["steps"] = new JsonArray(new JsonObject { ["command"] = command, ["arguments"] = arguments }),
            ["recurrence"] = new JsonObject { ["cron"] = string.Create(CultureInfo.InvariantCulture, $"{due.Minute} {due.Hour} * * *"), ["timeZone"] = "UTC" },
        }, DemoId);
        clock.Jump(TimeSpan.FromMinutes(3));
    }

    private static async Task<HttpResponseMessage> ApproveAsync(IdentityTestHost host, string token, Guid approval, Guid commandId, bool simulate = false)
    {
        var body = Because(new JsonObject { ["commandId"] = commandId, ["approvalId"] = approval });
        using var request = new HttpRequestMessage(HttpMethod.Post, "/commands/approval.approve" + (simulate ? "/simulate" : "")) { Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json") };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.TryAddWithoutValidation(IdentityPaths.CompanyHeader, DemoId);
        return await host.Client.SendAsync(request, Ct);
    }

    private static async Task<(bool Committed, bool Duplicate)> ApprovedAsync(IdentityTestHost host, string token, Guid approval, Guid commandId, bool simulate = false)
    {
        using var response = await ApproveAsync(host, token, approval, commandId, simulate);
        var body = Obj(await OkBodyAsync(response, "/commands/approval.approve"));
        return (body["committed"]!.GetValue<bool>(), body["duplicate"]!.GetValue<bool>());
    }

    private static async Task<bool> RateIsSetAsync(PostgresKernel kernel) =>
        Assert.IsType<CurrencyState>((await kernel.GetStateAsync(Tenant, FinanceStreams.Currency(Company, "USD"), Ct))?.State).Rates.Any(r => r.ValidFrom == RateDate && r.Rate == 0.95m);

    /// <summary>The records of the schedule's runs, once there are so many. The server's scheduler looks every second.</summary>
    private static async Task<ScheduleRunRecorded[]> RunsAsync(PostgresKernel kernel, string code, int atLeast)
    {
        var until = DateTimeOffset.UtcNow.AddSeconds(60);
        while (true)
        {
            ScheduleRunRecorded[] runs = [.. (await kernel.ReadStreamAsync(Tenant, Schedules.Runs(Company, code), Ct)).Select(e => e.Event).OfType<ScheduleRunRecorded>()];
            if (runs.Length >= atLeast || DateTimeOffset.UtcNow > until)
            {
                return runs;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(250), Ct);
        }
    }

    /// <summary>The real clock and what the test moved it by, for the kernel, the tokens and the scheduler alike.</summary>
    private sealed class JumpClock : TimeProvider
    {
        private long _by;

        public void Jump(TimeSpan by) => Interlocked.Add(ref _by, by.Ticks);

        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UtcNow.AddTicks(Interlocked.Read(ref _by));
    }
}
