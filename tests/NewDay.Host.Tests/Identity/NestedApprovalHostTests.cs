using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using NewDay.Host.Identity;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using NewDay.Modules.Sales;
using static NewDay.Host.Tests.Identity.ReadSurface;

namespace NewDay.Host.Tests.Identity;

/// <summary>
/// Spec docs/specs/slice-4/policy-engine.md PE92 (#921) with real tokens, scopes and roles on PostgreSQL (needs Docker): the
/// rights a person needs to approve a plan that approves another approval, and the rights the person who made that plan needs then.
/// </summary>
public sealed class NestedApprovalHostTests(Postgres postgres) : IClassFixture<Postgres>
{
    private static async Task<Guid> AskAsync(PostgresKernel kernel, CommandContext person, params Command[] commands)
    {
        var asked = await kernel.ExecuteAsync(person, new CommandPlan(Guid.NewGuid(), commands), Ct);
        Assert.False(asked.Committed);
        return asked.Policy?.ApprovalId ?? throw new InvalidOperationException("Test setup: the plan must wait for approval; got " + KernelJson.Canonical(asked.Errors));
    }

    private static CommandContext PersonOf(string id) =>
        Seed(Demo) with { Actor = new Actor(id, ActorKind.Person), SignedInAt = DateTimeOffset.UtcNow, Provenance = new Provenance(Reason) };

    private static async Task<HttpResponseMessage> ApproveAsync(IdentityTestHost host, string token, Guid approval, string suffix)
    {
        var body = Because(new JsonObject { ["commandId"] = Guid.NewGuid(), ["approvalId"] = approval });
        using var request = new HttpRequestMessage(HttpMethod.Post, "/commands/approval.approve" + suffix) { Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json") };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.TryAddWithoutValidation(IdentityPaths.CompanyHeader, DemoId);
        return await host.Client.SendAsync(request, Ct);
    }

    [Fact]
    public async Task PE92_the_approver_and_the_wrapper_need_the_role_for_the_command_in_the_inner_approval()
    {
        // [SCENARIO] PE92: a new G/L account (setup.admin) waits; a plan that approves it and changes a customer (customer.write) waits too.
        // The administrator made that plan. The accountant may change customers, not accounts.
        // Not customer.create: ScopedTestModules has a type of its own with that name, and once that is loaded the kernel stores no such command.
        const string Scopes = "openid approval.decide customer.write";
        await using var host = await IdentityTestHost.StartOnDatabaseAsync(await postgres.CreateDatabaseAsync(), modules: [new PolicyModule(), .. SalesModules()]);
        var kernel = KernelOf(host);
        await GivenAsync(kernel, Demo, EstonianDemoCompany.Plan(Demo, 2026));
        var acme = Guid.NewGuid();
        await GivenAsync(kernel, Demo, Customer(acme, "Acme OÜ", "10000001"));
        var policy = await kernel.ExecuteAsync(PersonOf("owner"), CommandPlan.Of(new UpdatePolicy(Guid.NewGuid(),
        [
            new PolicyRule("accounts", ActorKind.Person, "account.create", AutonomyLevel.ApprovalRequired),
            new PolicyRule("customers", ActorKind.Person, "customer.update", AutonomyLevel.ApprovalRequired),
        ])), Ct);
        Assert.True(policy.Committed, KernelJson.Canonical(policy.Errors));
        var account = new CreateAccount(Guid.NewGuid(), "9990", "Nested", AccountCategory.Expense);
        var customer = new UpdateCustomer(Guid.NewGuid(), acme, Name: "Acme Grupp OÜ");
        var inner = await AskAsync(kernel, PersonOf("asker"), account);
        // Stored with the scopes of the administrator's token, as the surface does: without them the plan is refused where scopes are checked.
        var administrator = PersonOf(DevTenant.AdminPersonId.ToString("D")) with { Scopes = [NewDayScopes.SetupAdmin, "customer.write"] };
        var outer = await AskAsync(kernel, administrator, new ApproveApproval(Guid.NewGuid(), inner), customer);

        async Task RefusedAsync(string token, string code, string? rule)
        {
            foreach (var suffix in new[] { "/simulate", "" })
            {
                using var response = await ApproveAsync(host, token, outer, suffix);
                var error = await ErrorAsync(response, HttpStatusCode.Forbidden);
                Assert.Equal(code, error.Code);
                Assert.True(rule is null || rule == error.Rule, error.Rule);
            }

            Assert.Empty(await kernel.FindAuditAsync(new TenantId(DevTenant.TenantId), [account.CommandId, customer.CommandId], Ct));
        }

        // Neither the scope nor the role.
        await RefusedAsync((await host.SignInWebAsync(DevTenant.Accountant, Scopes)).RequireAccessToken(), "auth.missing-scope", NewDayScopes.SetupAdmin);

        // The scope in the token, but the role taken away since: decided with the rights of this moment.
        await GivenAsync(kernel, Guid.Empty, new AssignRole(Guid.NewGuid(), DevTenant.AccountantPersonId, "Admin"));
        var token = (await host.SignInWebAsync(DevTenant.Accountant, Scopes + " setup.admin")).RequireAccessToken();
        await GivenAsync(kernel, Guid.Empty, new RemoveRole(Guid.NewGuid(), DevTenant.AccountantPersonId, "Admin"));
        await RefusedAsync(token, "auth.not-permitted", null);

        // The accountant has both, but the administrator who made the plan has lost the role: said with a code of its own.
        await GivenAsync(kernel, Guid.Empty, new AssignRole(Guid.NewGuid(), DevTenant.AccountantPersonId, "Admin"));
        await GivenAsync(kernel, Guid.Empty, new RemoveRole(Guid.NewGuid(), DevTenant.AdminPersonId, "Admin"));
        await RefusedAsync(token, ApprovalErrorCodes.AskerNotPermitted, "asker-may-run-the-commands");

        // Everyone has what it takes.
        await GivenAsync(kernel, Guid.Empty, new AssignRole(Guid.NewGuid(), DevTenant.AdminPersonId, "Admin"));
        using var approved = await ApproveAsync(host, token, outer, "");
        await OkBodyAsync(approved, "/commands/approval.approve");
        Assert.Equal(2, (await kernel.FindAuditAsync(new TenantId(DevTenant.TenantId), [account.CommandId, customer.CommandId], Ct)).Count);
    }
}
