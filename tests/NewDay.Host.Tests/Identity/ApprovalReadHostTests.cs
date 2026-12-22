using System.Net;
using System.Text.Json.Nodes;
using NewDay.Host.Identity;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Localization.EE;
using NewDay.Modules.Sales;
using static NewDay.Host.Tests.Identity.ReadSurface;

namespace NewDay.Host.Tests.Identity;

/// <summary>
/// Spec docs/specs/approval-review-card.md, increment A1 (#116): <c>GET /approvals/{approvalId}</c> with real tokens, roles
/// and companies on PostgreSQL (needs Docker): RV1's instant and stored input, RV3's 403 and RV5 with the shipped commands.
/// </summary>
public sealed class ApprovalReadHostTests(Postgres postgres) : IClassFixture<Postgres>
{
    /// <summary>A company where the accountant is given a role, and one where they have none.</summary>
    private static readonly Guid Second = new("0d000000-0000-4000-8000-0000000011b2");

    private static readonly Guid Third = new("0d000000-0000-4000-8000-0000000011b3");

    private static readonly Guid Acme = new("00000000-0000-4000-8000-0000000011c1");

    private static CommandContext PersonOf(string id) =>
        Seed(Demo) with { Actor = new Actor(id, ActorKind.Person), SignedInAt = DateTimeOffset.UtcNow, Provenance = new Provenance(Reason) };

    private async Task<(IdentityTestHost Host, PostgresKernel Kernel)> StartAsync()
    {
        var host = await IdentityTestHost.StartOnDatabaseAsync(await postgres.CreateDatabaseAsync(), modules: [new PolicyModule(), .. SalesModules()]);
        try
        {
            var kernel = KernelOf(host);
            await GivenAsync(kernel, Demo, EstonianDemoCompany.Plan(Demo, 2026));
            await GivenAsync(kernel, Demo, Customer(Acme, "Põhja Kohvik OÜ", "10000001"));
            var saved = await kernel.ExecuteAsync(PersonOf("owner"), CommandPlan.Of(new UpdatePolicy(Guid.NewGuid(),
            [
                new PolicyRule("agent-invoices", ActorKind.Agent, "sales.post-standalone-credit-memo", AutonomyLevel.ApprovalRequired),
                new PolicyRule("people", ActorKind.Person, "customer.update", AutonomyLevel.ApprovalRequired),
            ])), Ct);
            Assert.True(saved.Committed, KernelJson.Canonical(saved.Errors));
            return (host, kernel);
        }
        catch
        {
            await host.DisposeAsync();
            throw;
        }
    }

    private static async Task<Guid> AskAsync(PostgresKernel kernel, CommandContext who, params Command[] commands)
    {
        var asked = await kernel.ExecuteAsync(who, new CommandPlan(Guid.NewGuid(), commands), Ct);
        Assert.False(asked.Committed);
        return asked.Policy?.ApprovalId ?? throw new InvalidOperationException("Test setup: the plan must wait for approval; got " + KernelJson.Canonical(asked.Errors));
    }

    private static CommandContext AgentForAdmin(params SourceReference[] sources) => Seed(Demo) with
    {
        Actor = new Actor(DevTenant.McpAgentId.ToString("D"), ActorKind.Agent),
        OnBehalfOf = new Actor(DevTenant.AdminPersonId.ToString("D"), ActorKind.Person),
        Provenance = new Provenance("Monthly fee for December", sources),
    };

    [Fact]
    public async Task RV1_RV2_a_waiting_invoice_is_read_as_stored_by_the_approver_and_by_its_own_person()
    {
        // [SCENARIO] RV1, RV2: Mari is the admin, Peeter the accountant.
        var (host, kernel) = await StartAsync();
        await using var _ = host;
        var invoice = new PostStandaloneSalesCreditMemo(Guid.NewGuid(), Acme, new DateOnly(2026, 12, 22), "2025-0142", [Line(1m, 100.00m)]);
        var before = DateTimeOffset.UtcNow.AddSeconds(-1);
        var approval = await AskAsync(kernel, AgentForAdmin(new SourceReference("customer", Acme.ToString("D"), Label: "Põhja Kohvik OÜ")), invoice);
        var after = DateTimeOffset.UtcNow.AddSeconds(1);
        var path = "/approvals/" + approval.ToString("D");
        var peeter = (await host.SignInWebAsync(DevTenant.Accountant, AccountantScopes)).RequireAccessToken();
        var mari = (await host.SignInWebAsync(DevTenant.Admin, "openid customer.write")).RequireAccessToken();

        var body = Obj(await OkAsync(host, path, peeter, DemoId));

        Assert.Equal("pending", (string?)body["status"]);
        Assert.Equal(("Post credit memo with lines", "agent-invoices", false), ((string?)body["labels"]!["en"], (string?)body["policy"]!["rule"], (bool)body["own"]!));
        Assert.InRange(DateTimeOffset.Parse((string)body["openedAt"]!, System.Globalization.CultureInfo.InvariantCulture), before, after);
        Assert.Equal((DevTenant.McpAgentId.ToString("D"), DevTenant.AdminPersonId.ToString("D")), ((string?)body["requestedBy"]!["id"], (string?)body["onBehalfOf"]!["id"]));
        Assert.Equal("Monthly fee for December", (string?)body["reason"]);
        Assert.Equal("Põhja Kohvik OÜ", (string?)Assert.Single(Arr(body["sources"]))!["label"]);
        var step = Obj(Assert.Single(Arr(body["steps"])));
        Assert.Equal((invoice.CommandId.ToString("D"), Acme.ToString("D")), ((string?)step["commandId"], (string?)step["input"]!["customerId"]));
        Assert.Equal(100.00m, (decimal)Assert.Single(Arr(step["input"]!["lines"]))!["unitPrice"]!);

        Assert.True((bool)Obj(await OkAsync(host, path, mari, DemoId))["own"]!);
        using var anonymous = await GetAsync(host, path, token: null, DemoId);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
    }

    [Fact]
    public async Task RV3_a_request_of_another_company_is_not_found_where_the_caller_has_a_role_and_forbidden_where_not()
    {
        // [SCENARIO] RV3
        var (host, kernel) = await StartAsync();
        await using var _ = host;
        await GivenAsync(kernel, Second, CompanyPlan(Second, "Second AS", "87654321"));
        await GivenAsync(kernel, Third, CompanyPlan(Third, "Third AS", "87654322"));
        await GivenAsync(kernel, Guid.Empty, new AssignRole(Guid.NewGuid(), DevTenant.AccountantPersonId, "Admin", [Second]));
        var approval = await AskAsync(kernel, PersonOf("asker"), new UpdateCustomer(Guid.NewGuid(), Acme, Name: "Acme OÜ"));
        var path = "/approvals/" + approval.ToString("D");
        var token = (await host.SignInWebAsync(DevTenant.Accountant, AccountantScopes)).RequireAccessToken();
        async Task<string> NotFoundAsync(string at)
        {
            using var response = await GetAsync(host, at, token, Second.ToString("D"));
            var text = await response.Content.ReadAsStringAsync(Ct);
            Assert.True(response.StatusCode == HttpStatusCode.NotFound, $"{at}: {(int)response.StatusCode} {text}");
            return text;
        }

        await OkAsync(host, path, token, DemoId);
        var unknown = await NotFoundAsync("/approvals/" + Guid.NewGuid().ToString("D"));

        Assert.Contains(ApprovalErrorCodes.NotFound, unknown, StringComparison.Ordinal);
        Assert.Equal(unknown, await NotFoundAsync("/approvals/abc"));
        Assert.Equal(unknown, await NotFoundAsync(path));
        Assert.Equal("auth.company-required", (await RefusedAsync(host, path, token, company: null, HttpStatusCode.BadRequest)).Code);
        Assert.Equal("auth.not-permitted", (await RefusedAsync(host, path, token, Third.ToString("D"), HttpStatusCode.Forbidden)).Code);
    }

    [Fact]
    public async Task RV5_an_invitation_in_a_request_is_withheld_from_whoever_lacks_identity_admin_now()
    {
        // [SCENARIO] RV5 with the shipped commands: the right is the scope in the token and the role together.
        var (host, kernel) = await StartAsync();
        await using var _ = host;
        var approval = await AskAsync(
            kernel,
            PersonOf("asker"),
            new UpdateCustomer(Guid.NewGuid(), Acme, Name: "Uus Klient OÜ"),
            new InvitePerson(Guid.NewGuid(), Guid.NewGuid(), "kati@example.com", DateOnly.FromDateTime(DateTime.UtcNow).AddDays(7), [new RoleGrant("Accountant", [Demo])]));
        var path = "/approvals/" + approval.ToString("D");
        async Task<(JsonObject Customer, JsonObject Invitation, string Text)> ReadAsync(string user, string scopes)
        {
            var body = Obj(await OkAsync(host, path, (await host.SignInWebAsync(user, scopes)).RequireAccessToken(), DemoId));
            var steps = Arr(body["steps"]);
            Assert.Equal(2, steps.Count);
            return (Obj(steps[0]), Obj(steps[1]), body.ToJsonString());
        }

        foreach (var (user, scopes) in new[] { (DevTenant.Accountant, AccountantScopes), (DevTenant.Admin, "openid customer.write") })
        {
            var (customer, invitation, text) = await ReadAsync(user, scopes);
            Assert.Equal((false, "Uus Klient OÜ"), ((bool)customer["withheld"]!, (string?)customer["input"]!["name"]));
            Assert.True((bool)invitation["withheld"]! && invitation["input"] is null, user);
            Assert.Equal(("Invite person", "Kutsu inimene"), ((string?)invitation["labels"]!["en"], (string?)invitation["labels"]!["et"]));
            Assert.DoesNotContain("kati@example.com", text, StringComparison.Ordinal);
        }

        var seen = (await ReadAsync(DevTenant.Admin, AdminScopes)).Invitation;
        Assert.Equal((false, "kati@example.com"), ((bool)seen["withheld"]!, (string?)seen["input"]!["email"]));
    }
}
