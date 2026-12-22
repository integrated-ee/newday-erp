using System.Net;
using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using NewDay.Contracts.Tests.Toy;
using NewDay.Host;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Contracts.Tests.JsonRead;
using static NewDay.Contracts.Tests.ToyHost;

namespace NewDay.Contracts.Tests;

/// <summary>
/// Spec docs/specs/slice-4/policy-engine.md decision 16, PE97–PE99 (#921): what the gateway asks about the person whose plan
/// approves another approval, when the approver has every right: the scopes stored with a plan asked for before the rule, a
/// person who has left, and an installation that cannot answer.
/// </summary>
public sealed class NestedApprovalAskerTests
{
    private const string DepositMoney = "toy.deposit";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class Askers(TypedError? refusal) : ISchedulePrincipals
    {
        public Task<AccessDecision> AuthorizeAsync(TenantId tenant, CompanyId company, Actor runAs, Actor? onBehalfOf, string contractName, CancellationToken cancellationToken = default) =>
            Task.FromResult(refusal is null ? AccessDecision.Allow(new CommandContext(tenant, company, runAs, OnBehalfOf: onBehalfOf)) : AccessDecision.Deny(AccessDenial.Forbidden, refusal));
    }

    /// <summary>The scope catalog: a deposit needs <c>money.write</c>, nothing else needs any.</summary>
    private sealed class DepositScope : ICommandAccess
    {
        public string? RequiredScope(string contractName) => contractName == DepositMoney ? "money.write" : null;

        public bool IsVisible(ClaimsPrincipal caller, string contractName) => true;

        public Task<AccessDecision> AuthorizeAsync(ClaimsPrincipal caller, string contractName, CompanyId? company, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    private static CommandContext Person(string id) => new(
        FakeCallerContext.Tenant, FakeCallerContext.Company, new Actor(id, ActorKind.Person), Provenance: new Provenance(Payloads.Reason), SignedInAt: DateTimeOffset.UtcNow);

    private static async Task<(WebApplication App, InMemoryKernel Kernel)> StartAsync(ISchedulePrincipals? askers)
    {
        IModule[] modules = [new ToyModule(), new PolicyModule()];
        var kernel = new InMemoryKernel(modules)
            .DefineNumberSeries(new NumberSeriesDefinition(ToyModule.InvoiceSeries, "INV-", 4))
            .Seed(ToyModule.Account("A-1"), new AccountOpened("A-1", "Alice", AccountKind.Current));
        Assert.True(kernel.Execute(Person("owner"), CommandPlan.Of(new UpdatePolicy(Guid.NewGuid(), [new PolicyRule("people", ActorKind.Person, "toy.*", AutonomyLevel.ApprovalRequired)]))).Committed);
        var builder = NewDayHost.CreateBuilder(["--environment=Testing"], modules);
        builder.WebHost.UseTestServer();
        builder.Services.AddSingleton<IKernel>(kernel);
        builder.Services.AddSingleton<ICommandAccess>(new DepositScope());
        builder.Services.AddSingleton<ICommandAccessPolicy>(new AllowOnlyPolicy(["approval.approve", DepositMoney, "toy.open-account"]));
        if (askers is not null)
        {
            builder.Services.AddSingleton(askers);
        }

        builder.Services.AddSingleton<ICallerContext>(new FakeCallerContext(_ => new Caller(Person("y"), FakeCallerContext.Scopes("money.write", "approval.decide"))));
        var app = builder.Build();
        app.MapNewDay();
        await app.StartAsync(Ct);
        return (app, kernel);
    }

    /// <summary>A plan as the kernel stored it, whatever the gateway would say of it today: the kernel does not know which scope a command needs.</summary>
    private static Guid Ask(InMemoryKernel kernel, CommandContext who, params Command[] commands) =>
        kernel.Execute(who, new CommandPlan(Guid.NewGuid(), commands)).Policy?.ApprovalId ?? throw new InvalidOperationException("The plan must wait.");

    private static (Guid Inner, Guid Outer) Wrapped(InMemoryKernel kernel, IReadOnlyCollection<string>? wrapperScopes)
    {
        var inner = Ask(kernel, Person("asker"), new Deposit(Guid.NewGuid(), "A-1", 25m));
        var outer = Ask(kernel, Person("x") with { Scopes = wrapperScopes }, new ApproveApproval(Guid.NewGuid(), inner), new OpenAccount(Guid.NewGuid(), "N-1", "New", AccountKind.Current));
        return (inner, outer);
    }

    private static ApprovalStatus? Status(InMemoryKernel kernel, Guid approval) =>
        ((ApprovalState?)kernel.Load(Approvals.Stream(FakeCallerContext.Company, approval)).State)?.Status;

    /// <summary>The one error the command route answers with, simulated and executed; nothing is written.</summary>
    private static async Task<TypedError> RefusedAsync(WebApplication app, InMemoryKernel kernel, Guid approval)
    {
        using var client = app.GetTestClient();
        var log = kernel.Log.Count;
        TypedError? error = null;
        foreach (var route in new[] { "/commands/approval.approve/simulate", "/commands/approval.approve" })
        {
            using var response = await PostAsync(client, route, new JsonObject { ["commandId"] = Guid.NewGuid(), ["approvalId"] = approval });
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
            error = Assert.Single(JsonSerializer.Deserialize<TypedError[]>(Arr((await BodyAsync(response))["errors"]).ToJsonString(), ContractJson.Options)!);
        }

        Assert.Equal(log, kernel.Log.Count);
        Assert.Equal(ApprovalStatus.Pending, Status(kernel, approval));
        return error!;
    }

    private static async Task ApprovedAsync(WebApplication app, InMemoryKernel kernel, Guid approval)
    {
        using var client = app.GetTestClient();
        using var response = await PostAsync(client, "/commands/approval.approve", new JsonObject { ["commandId"] = Guid.NewGuid(), ["approvalId"] = approval });
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        Assert.Equal(ApprovalStatus.Approved, Status(kernel, approval));
    }

    private static void IsAboutTheAsker(TypedError error, string rule)
    {
        Assert.Equal((AccessErrorCodes.NotPermitted, rule), (error.Code, error.Rule));
        Assert.Equal(DepositMoney, error.Args?["askerCommand"]);
        Assert.DoesNotContain("\"x\"", KernelJson.Canonical(error), StringComparison.Ordinal);
    }

    [Fact]
    public async Task PE97_a_plan_asked_for_before_the_rule_without_the_scope_is_refused()
    {
        // [SCENARIO] PE97: X's token lacked the deposit's scope when X asked for the plan, which nothing checked then.
        var (app, kernel) = await StartAsync(new Askers(null));
        await using var _ = app;
        var (inner, outer) = Wrapped(kernel, ["toy.accounting", "approval.decide"]);

        IsAboutTheAsker(await RefusedAsync(app, kernel, outer), "money.write");

        Assert.Equal(ApprovalStatus.Pending, Status(kernel, inner));
        await ApprovedAsync(app, kernel, inner);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PE97_a_plan_with_the_scope_or_from_before_scopes_were_stored_runs(bool stored)
    {
        // Control: with the scope it runs; a plan without stored scopes has no ceiling from its asker (decision 8), only their role.
        var (app, kernel) = await StartAsync(new Askers(null));
        await using var _ = app;
        var (inner, outer) = Wrapped(kernel, stored ? ["money.write", "approval.decide"] : null);

        await ApprovedAsync(app, kernel, outer);

        Assert.Equal(ApprovalStatus.Approved, Status(kernel, inner));
    }

    [Fact]
    public async Task PE98_an_asker_who_has_left_is_a_missing_role_not_the_approvers_membership()
    {
        // [SCENARIO] PE98
        var (app, kernel) = await StartAsync(new Askers(new TypedError(AccessErrorCodes.NoMembership, "No active membership.")));
        await using var _ = app;

        IsAboutTheAsker(await RefusedAsync(app, kernel, Wrapped(kernel, null).Outer), "role");
    }

    [Fact]
    public async Task PE99_an_installation_that_cannot_check_the_asker_approves_no_nested_approval()
    {
        // [SCENARIO] PE99: fails closed, with one error; an approval with nothing inside it needs no such check.
        var (app, kernel) = await StartAsync(askers: null);
        await using var _ = app;
        var (inner, outer) = Wrapped(kernel, null);
        var around = Ask(kernel, Person("z"), new ApproveApproval(Guid.NewGuid(), outer), new OpenAccount(Guid.NewGuid(), "N-2", "New", AccountKind.Current));

        foreach (var approval in new[] { outer, around })
        {
            var error = await RefusedAsync(app, kernel, approval);
            Assert.Equal((AccessErrorCodes.AskersNotCheckable, "askers-checked"), (error.Code, error.Rule));
        }

        await ApprovedAsync(app, kernel, inner);
    }
}
