using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using NewDay.Host.Identity;
using NewDay.Host.Scheduling;
using NewDay.Kernel;

namespace NewDay.Host.Tests.Identity;

/// <summary>
/// Spec docs/specs/slice-2/currencies.md X23: the server runs the scheduler (a hosted worker) and authorizes a
/// schedule's principal at run time with the token rules, over the identity store. Needs Docker.
/// </summary>
public sealed class ScheduleHostTests(Postgres postgres) : IClassFixture<Postgres>
{
    private static readonly TenantId Tenant = new(DevTenant.TenantId);

    private static readonly CompanyId Demo = new(DevTenant.DemoCompanyId);

    private static readonly Actor Admin = new(DevTenant.AdminPersonId.ToString("D"), ActorKind.Person);

    private static readonly Actor Accountant = new(DevTenant.AccountantPersonId.ToString("D"), ActorKind.Person);

    private static readonly Actor McpAgent = new(DevTenant.McpAgentId.ToString("D"), ActorKind.Agent);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task X23_the_host_runs_a_schedule_worker_and_checks_principals_against_identity()
    {
        await using var host = await IdentityTestHost.StartAsync(postgres);

        Assert.Single(host.App.Services.GetServices<IHostedService>().OfType<ScheduleWorker>());
        Assert.IsType<IdentitySchedulePrincipals>(host.App.Services.GetRequiredService<ISchedulePrincipals>());
    }

    [Fact]
    public async Task X23_a_person_whose_role_allows_the_command_runs_it_in_the_schedules_company_as_themself()
    {
        await using var host = await IdentityTestHost.StartAsync(postgres);
        var principals = host.App.Services.GetRequiredService<ISchedulePrincipals>();

        var decision = await principals.AuthorizeAsync(Tenant, Demo, Admin, null, "currency.import-rates", Ct);

        Assert.True(decision.Allowed, decision.Error?.Code);
        Assert.NotNull(decision.Context);
        Assert.Equal((Tenant, Demo, Admin, (Actor?)null), (decision.Context.Tenant, decision.Context.Company, decision.Context.Actor, decision.Context.OnBehalfOf));
    }

    [Fact]
    public async Task X23_a_person_without_the_setup_role_is_refused_not_permitted()
    {
        // [SCENARIO] X15 in the real host: permissions are checked when the occurrence runs, not only when the schedule
        // was saved. The accountant has no setup.admin role, as a person who lost it after saving would not.
        await using var host = await IdentityTestHost.StartAsync(postgres);
        var principals = host.App.Services.GetRequiredService<ISchedulePrincipals>();

        var decision = await principals.AuthorizeAsync(Tenant, Demo, Accountant, null, "currency.import-rates", Ct);

        Assert.False(decision.Allowed);
        Assert.Equal(AccessErrorCodes.NotPermitted, decision.Error?.Code);
    }

    [Fact]
    public async Task X23_an_agents_schedule_runs_as_the_agent_for_its_person_within_both_their_permissions()
    {
        await using var host = await IdentityTestHost.StartAsync(postgres);
        var principals = host.App.Services.GetRequiredService<ISchedulePrincipals>();

        var allowed = await principals.AuthorizeAsync(Tenant, Demo, McpAgent, Accountant, "customer.create", Ct);
        var beyondOwner = await principals.AuthorizeAsync(Tenant, Demo, McpAgent, Accountant, "currency.import-rates", Ct);

        Assert.True(allowed.Allowed, allowed.Error?.Code);
        Assert.Equal((McpAgent, (Actor?)Accountant), (allowed.Context!.Actor, allowed.Context.OnBehalfOf));
        Assert.False(beyondOwner.Allowed, "The agent's owner may not import rates, so neither may the agent.");
    }

    [Fact]
    public async Task X23_a_company_the_principal_is_not_a_member_of_is_refused()
    {
        await using var host = await IdentityTestHost.StartAsync(postgres);
        var principals = host.App.Services.GetRequiredService<ISchedulePrincipals>();

        var decision = await principals.AuthorizeAsync(Tenant, new CompanyId(Guid.NewGuid()), Admin, null, "currency.import-rates", Ct);

        Assert.False(decision.Allowed);
        Assert.NotNull(decision.Error);
    }
}

/// <summary>Spec §1: the schedule commands are setup work. No Docker.</summary>
public sealed class ScheduleScopeTests
{
    [Theory]
    [InlineData("schedule.create")]
    [InlineData("schedule.update")]
    [InlineData("schedule.pause")]
    [InlineData("schedule.resume")]
    [InlineData("currency.import-rates")]
    public void The_schedule_commands_and_the_rate_import_need_the_setup_scope(string contractName) =>
        Assert.Equal(NewDayScopes.SetupAdmin, ScopeCatalog.Default.ScopeFor(contractName));
}
