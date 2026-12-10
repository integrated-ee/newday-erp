using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using NewDay.Contracts;
using NewDay.Host;
using NewDay.Host.Identity;
using NewDay.Host.Tests.Identity;
using NewDay.Kernel;

namespace NewDay.DemoData.Tests;

/// <summary>
/// The <c>api</c> target (docs/specs/demo-data.md 1.2–1.4, 2.6, 9): its guard (DD3, DD4, DD6, DD18), token scopes and
/// per-company commands (DD7), the owner's token alone (DD9) and approvals (DD25). Each test has its own host and
/// database. Needs Docker.
/// </summary>
public sealed class ApiTargetTests(DemoPostgres postgres) : IClassFixture<DemoPostgres>
{
    private static readonly string[] GuardCodes = ["demo.target-not-test", "demo.production-refused", "demo.real-company-present", "demo.today-in-future"];

    [Fact]
    public async Task DD3_a_host_that_answers_demoDataAllowed_false_is_refused_after_one_request()
    {
        // [SCENARIO] DD3, first case: the host's own rule says no (the shared DemoDataAllowance, as a Production host has it).
        await using var api = await ApiHost.StartAsync(postgres, s => s.AddSingleton(new DemoDataAllowance(false)));
        using var proxy = api.Proxy();
        using var target = ApiHost.Target(proxy);

        var run = await TargetRun.RunAsync(ApiHost.SmallRun(), target, Demo.Settings(environment: await api.TokensAsync()));

        var error = run.AssertRefusedBeforeAnyPlan("demo.production-refused");
        Assert.Equal("server-refuses", error.Rule);
        Assert.All(proxy.Requests, r => Assert.Equal(("GET", "/system/modules"), (r.Method, r.Path)));
        Assert.NotEmpty(proxy.Requests);
    }

    [Fact]
    public async Task DD3_a_host_whose_answer_lacks_demoDataAllowed_is_refused()
    {
        // [SCENARIO] DD3, second case: an older server that does not answer the field (the proxy removes it).
        await using var api = await ApiHost.StartAsync(postgres);
        using var proxy = new Proxy(new WithoutDemoDataAllowed(api.Host.App.GetTestServer().CreateHandler()));
        using var target = ApiHost.Target(proxy);

        var run = await TargetRun.RunAsync(ApiHost.SmallRun(), target, Demo.Settings(environment: await api.TokensAsync()));

        Assert.Equal("server-refuses", run.AssertRefusedBeforeAnyPlan("demo.production-refused").Rule);
        Assert.DoesNotContain(proxy.Requests, r => r.Method == "POST");
    }

    [Fact]
    public async Task The_shipped_Testing_host_answers_demoDataAllowed_true_so_its_guard_passes()
    {
        // The other half of DD3: the same host without the override passes the server check (cancelled after the first plan).
        await using var api = await ApiHost.StartAsync(postgres);
        using var proxy = api.Proxy();
        using var target = ApiHost.Target(proxy);

        var run = await TargetRun.RunAsync(ApiHost.SmallRun(), target, Demo.Settings(environment: await api.TokensAsync()), TodayTests.CancelAfterFirstPlan(out var cancel), cancel.Token);

        Assert.DoesNotContain(run.Report.Error?.Code, GuardCodes);
        Assert.Contains(proxy.Requests, r => r.Path == "/system/modules");
        Assert.Contains(proxy.Plans, r => r.Committed == true);
    }

    [Theory]
    [InlineData("https://erp.example.com/")]
    [InlineData("https://latest.example.com/")]
    [InlineData("https://contest.example.com/")]
    [InlineData("https://devops-prod.example.com/")]
    [InlineData("https://staging-prod.example.com/")]
    [InlineData("https://prod-test.example.com/")]
    [InlineData("https://testing.example.com/")]
    public async Task DD4_a_url_whose_first_label_has_no_whole_test_token_or_has_prod_is_refused_before_any_request(string url)
    {
        // [SCENARIO] DD4, first five; "prod-test" has prod, "testing" is not the whole token "test".
        using var network = new NoNetwork();
        using var target = new ApiTarget(new Uri(url), network);

        var run = await TargetRun.RunAsync(ApiHost.SmallRun(url), target, Demo.Settings(environment: new Dictionary<string, string> { ["NEWDAY_TOKEN"] = "not-a-real-token" }));

        Assert.Equal("--url", run.AssertRefusedBeforeAnyPlan("demo.target-not-test").Field);
        Assert.Equal(0, network.Calls);
    }

    [Theory]
    [InlineData("http://staging-erp.example.com/")]
    [InlineData("http://qa.example.com:8080/")]
    public async Task A_test_host_over_plain_http_that_is_not_loopback_is_refused_before_any_request(string url)
    {
        // Review of PR #510, minor 8: the tokens would cross the network in clear text. Only loopback may use http.
        using var network = new NoNetwork();
        using var target = new ApiTarget(new Uri(url), network);

        var run = await TargetRun.RunAsync(ApiHost.SmallRun(url), target, Demo.Settings(environment: new Dictionary<string, string> { ["NEWDAY_TOKEN"] = "not-a-real-token" }));

        Assert.Equal("--url", run.AssertRefusedBeforeAnyPlan("demo.target-not-test").Field);
        Assert.Equal(0, network.Calls);
    }

    [Theory]
    [InlineData("https://staging-erp.example.com/")]
    [InlineData("https://erp-dev.example.com/")]
    [InlineData("https://qa.example.com/")]
    [InlineData("https://demo-sandbox-preview.example.com/")]
    [InlineData("http://127.0.0.1:5199/")]
    [InlineData("http://localhost:5199/")]
    public async Task DD4_a_test_label_or_a_loopback_host_passes_the_url_check(string url)
    {
        // The guard's URL rule alone: these pass it, so the refusal is not target-not-test (the network answers 502).
        using var network = new NoNetwork();
        using var target = new ApiTarget(new Uri(url), network);

        var run = await TargetRun.RunAsync(ApiHost.SmallRun(url), target, Demo.Settings(environment: new Dictionary<string, string> { ["NEWDAY_TOKEN"] = "not-a-real-token" }));

        Assert.NotEqual("demo.target-not-test", run.Report.Error?.Code);
        Assert.True(network.Calls > 0, "The generator made no request, so the URL check refused it.");
    }

    [Fact]
    public async Task DD4_staging_erp_against_a_Staging_host_with_Seed_DemoData_passes_the_guard()
    {
        // [SCENARIO] DD4, last case: a Staging host with Seed:DemoData=true (password sign-in for admin@dev, Key Vault keys).
        const string password = "Test-Only-Admin-Pw-4d1e";
        await using var host = await ConfiguredHost.StartAsync(
        [
            "--environment=Staging",
            $"--ConnectionStrings:{NewDayHost.DatabaseName}={await postgres.CreateDatabaseAsync()}",
            .. TestKeys.A.ToArgs(),
            $"--Secrets:identity-dev-password-admin={password}",
            "--Identity:DevPasswordSignIn=true",
            "--Seed:DemoData=true",
            "--ExchangeRates:UseFixed=true",
            "--" + ApiHost.PeriodEndPassOff,
        ], ConfiguredHost.Https, [.. global::NewDay.Server.Distribution.Modules()]);
        var owner = (await PasswordFlow.SignInWebAsync(host, DevTenant.Admin, password, ApiHost.AllScopes)).RequireAccessToken();
        using var proxy = new Proxy(host.App.GetTestServer().CreateHandler(), upstream: ConfiguredHost.Https);
        using var target = new ApiTarget(new Uri("https://staging-erp.example.com/"), proxy);

        var run = await TargetRun.RunAsync(
            ApiHost.SmallRun("https://staging-erp.example.com/"),
            target,
            Demo.Settings(environment: new Dictionary<string, string> { ["NEWDAY_TOKEN"] = owner }),
            TodayTests.CancelAfterFirstPlan(out var cancel),
            cancel.Token);

        Assert.DoesNotContain(run.Report.Error?.Code, GuardCodes);
        Assert.True(proxy.Plans.Any(r => r.Committed == true), $"No plan committed; {proxy.Requests.Count} requests ({string.Join(", ", proxy.Requests.Select(r => $"{r.Method} {r.Path} {r.Status}").Distinct())}); error: {Demo.Canonical(run.Report.Error)}");
    }

    [Fact]
    public async Task DD6_on_api_a_company_outside_the_fake_range_is_refused_and_no_plan_is_posted()
    {
        // [SCENARIO] DD6 over api: the tenant holds a company with registration number 10000000.
        await using var api = await ApiHost.StartAsync(postgres);
        var real = Guid.NewGuid();
        await DevDatabase.AddCompanyAsync(api.Host.App.Services, real, "Päris Firma AS", "10000000");
        using var proxy = api.Proxy();
        using var target = ApiHost.Target(proxy);

        var run = await TargetRun.RunAsync(ApiHost.SmallRun(), target, Demo.Settings(environment: await api.TokensAsync()));

        var error = run.AssertRefusedBeforeAnyPlan("demo.real-company-present");
        var named = error.Args?["company"] ?? "";
        Assert.True(named.Contains(real.ToString("D"), StringComparison.OrdinalIgnoreCase) || named.Contains("Päris Firma AS", StringComparison.Ordinal), named);
        Assert.Empty(proxy.Plans);
    }

    [Fact]
    public async Task DD18_on_api_a_Today_after_the_system_date_is_refused_and_no_plan_is_posted()
    {
        await using var api = await ApiHost.StartAsync(postgres);
        using var proxy = api.Proxy();
        using var target = ApiHost.Target(proxy);

        var run = await TargetRun.RunAsync(ApiHost.SmallRun(), target, Demo.Settings(Demo.Today.AddDays(-1), await api.TokensAsync()));

        Assert.Equal("--today", run.AssertRefusedBeforeAnyPlan("demo.today-in-future").Field);
        Assert.DoesNotContain(proxy.Requests, r => r.Method == "POST");
    }

    [Fact]
    public async Task DD7_an_agent_token_without_the_scope_of_bank_statement_import_is_refused_before_the_first_plan()
    {
        // [SCENARIO] DD7, first case: the agent token lacks payment.post (the scope of bank-statement.import).
        await using var api = await ApiHost.StartAsync(postgres);
        var tokens = await api.TokensAsync(agent: false);
        var lacking = string.Join(' ', ApiHost.AllScopes.Split(' ').Where(s => s != ScopeCatalog.Default.ScopeFor("bank-statement.import")));
        Assert.DoesNotContain(" payment.post ", " " + lacking + " ", StringComparison.Ordinal);
        tokens["NEWDAY_AGENT_TOKEN"] = await api.AgentTokenAsync(lacking);
        using var proxy = api.Proxy();
        using var target = ApiHost.Target(proxy);

        var run = await TargetRun.RunAsync(ApiHost.SmallRun(), target, Demo.Settings(environment: tokens));

        var error = run.AssertRefusedBeforeAnyPlan("demo.not-permitted");
        var actor = error.Args?["actor"] ?? "";
        Assert.True(
            actor.Contains(DevTenant.DemoDataAgentId.ToString("D"), StringComparison.OrdinalIgnoreCase) || actor.Contains("agent", StringComparison.OrdinalIgnoreCase),
            $"The error names the actor '{actor}', not the agent.");
        Assert.Contains("bank-statement.import", error.Args?["commands"] ?? "", StringComparison.Ordinal);
        Assert.DoesNotContain("customer.create", error.Args?["commands"] ?? "", StringComparison.Ordinal);
        Assert.Empty(proxy.Plans);
    }

    [Fact]
    public async Task DD7_an_accountant_whose_role_does_not_cover_the_new_company_stops_the_run_before_any_business_data()
    {
        // [SCENARIO] DD7, second case: the accountant's grant lists Demo OÜ only, and the owner's token may not grant
        // roles (no identity.admin). The company commits; then GET /me/commands for the accountant lacks the per-company
        // commands, and nothing of the business is written.
        await using var api = await ApiHost.StartAsync(postgres);
        await api.Host.UpdateIdentityAsync(async db =>
        {
            foreach (var grant in db.RoleAssignments.Where(r => r.PrincipalId == DevTenant.AccountantPersonId))
            {
                grant.Companies = [DevTenant.DemoCompanyId];
            }

            await Task.CompletedTask;
        });
        var tokens = await api.TokensAsync();
        tokens["NEWDAY_TOKEN"] = await api.OwnerTokenAsync(string.Join(' ', ApiHost.AllScopes.Split(' ').Where(s => s != NewDayScopes.IdentityAdmin)));
        tokens.Remove("NEWDAY_REFRESH_TOKEN"); // the full-scope sign-in's refresh token would bring identity.admin back
        using var proxy = api.Proxy();
        using var target = ApiHost.Target(proxy);

        var run = await TargetRun.RunAsync(ApiHost.SmallRun(), target, Demo.Settings(environment: tokens));

        Assert.Equal(DemoRunStatus.Failed, run.Report.Status);
        var error = run.Report.Error!;
        Assert.Equal("demo.not-permitted", error.Code);
        var actor = error.Args?["actor"] ?? "";
        Assert.True(
            actor.Contains(DevTenant.AccountantPersonId.ToString("D"), StringComparison.OrdinalIgnoreCase) || actor.Contains("accountant", StringComparison.OrdinalIgnoreCase),
            $"The error names the actor '{actor}', not the accountant.");
        Assert.False(string.IsNullOrWhiteSpace(error.Args?["commands"]));
        Assert.Contains(run.Committed, s => s.Plan.Plan.Commands.Any(c => Demo.ContractName(c) == "company.create"));
        string[] business = ["customer.create", "vendor.create", "resource.create", "project.create", "journal.post", "contract.create"];
        Assert.DoesNotContain(run.Executions, s => s.Plan.Plan.Commands.Any(c => business.Contains(Demo.ContractName(c))));
        Assert.Contains(proxy.Requests, r => r.Method == "GET" && r.Path.StartsWith("/me/commands", StringComparison.Ordinal));
    }

    [Fact]
    public async Task DD9_with_the_owner_s_token_only_the_run_completes_as_the_owner_and_lists_the_pending_bank_accounts()
    {
        // [SCENARIO] DD9: NEWDAY_TOKEN only. Every row is the owner's; the four-eyes vendor bank accounts stay pending.
        await using var api = await ApiHost.StartAsync(postgres);
        using var proxy = api.Proxy();
        using var target = ApiHost.Target(proxy);

        var run = (await TargetRun.RunAsync(ApiHost.SmallRun(), target, Demo.Settings(environment: await api.TokensAsync(accountant: false, agent: false)))).AssertComplete();

        var commandIds = run.Plans.SelectMany(p => p.Plan.Commands).Select(c => c.CommandId).ToArray();
        var audit = await api.History.FindAuditAsync(new TenantId(DevTenant.TenantId), commandIds, Demo.Ct);
        Assert.Equal(commandIds.Length, audit.Count);
        Assert.All(audit, a => Assert.Equal(new Actor(DevTenant.AdminPersonId.ToString("D"), ActorKind.Person), a.Actor));
        Assert.Contains(audit, a => ActorTable.RoleOf(a.CommandName) == DemoActorRole.Agent);
        Assert.Contains(audit, a => ActorTable.RoleOf(a.CommandName) == DemoActorRole.Accountant);

        var vendors = run.Log.CommandsNamed("vendor.request-bank-account-change").Select(c => c.Id("vendorId")).Distinct().Order().ToArray();
        Assert.NotEmpty(vendors);
        Assert.Equal(vendors, run.Report.PendingVendorBankAccounts.Distinct().Order().ToArray());
        Assert.Empty(run.Log.CommandsNamed("vendor.confirm-bank-account-change"));
        Assert.Contains(run.Report.Substitutions, s => s.Contains("accountant", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(run.Report.Substitutions, s => s.Contains("agent", StringComparison.OrdinalIgnoreCase));
        Assert.Contains("Substitutions", run.Report.ToJson(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task DD25_plans_the_policy_stores_for_approval_are_approved_by_the_owner_and_the_run_continues()
    {
        // [SCENARIO] DD25: once the company exists, its owner sets a policy that stores every agent purchase invoice for
        // approval (see SCENARIOS.md, choice 6, for the threshold). The engine has the owner approve each one.
        await using var api = await ApiHost.StartAsync(postgres);
        var tokens = await api.TokensAsync();
        using var proxy = api.Proxy();
        using var target = ApiHost.Target(proxy);
        var policySet = 0;
        DemoPlanInterceptor setPolicy = async (plan, mode, next, ct) =>
        {
            if (plan.Stage != DemoStage.Setup && Interlocked.Exchange(ref policySet, 1) == 0)
            {
                await SetPolicyAsync(api, tokens["NEWDAY_TOKEN"], DemoIds.Company(Demo.CompanyName));
            }

            return await next(plan, mode, ct);
        };

        var run = (await TargetRun.RunAsync(ApiHost.SmallRun(), target, Demo.Settings(environment: tokens), setPolicy)).AssertComplete();

        var invoices = run.Plans.Where(p => p.Plan.Commands.Any(c => Demo.ContractName(c) == "purchase.post-invoice") && p.Stage != DemoStage.Setup).ToArray();
        Assert.NotEmpty(invoices);
        var approvals = run.Log.CommandsNamed("approval.approve");
        Assert.True(approvals.Count >= 1, "No approval.approve was sent.");
        Assert.All(run.Plans.Where(p => p.Plan.Commands.Any(c => Demo.ContractName(c) == "approval.approve")), p => Assert.Equal(DemoActorRole.Owner, p.Actor));

        // The activity log shows the request and the approval by the owner; every agent purchase invoice committed once.
        var ids = run.Plans.SelectMany(p => p.Plan.Commands).Select(c => c.CommandId).ToArray();
        var audit = await api.History.FindAuditAsync(new TenantId(DevTenant.TenantId), ids, Demo.Ct);
        var approveRows = audit.Where(a => a.CommandName == "approval.approve").ToArray();
        Assert.NotEmpty(approveRows);
        Assert.All(approveRows, a => Assert.Equal(new Actor(DevTenant.AdminPersonId.ToString("D"), ActorKind.Person), a.Actor));
        var invoiceRows = audit.Where(a => a.CommandName == "purchase.post-invoice" && a.Actor.Kind == ActorKind.Agent).ToArray();
        Assert.Equal(invoiceRows.Length, invoiceRows.Select(a => a.CommandId).Distinct().Count());
        Assert.Contains(invoiceRows, a => a.PolicyDecisions.Count > 0);
        Assert.Equal(
            run.Log.CommandsNamed("purchase.post-invoice").Count,
            audit.Count(a => a.CommandName == "purchase.post-invoice"));
    }

    /// <summary>The owner replaces the company's policy over REST: agent purchase invoices need approval.</summary>
    private static async Task SetPolicyAsync(ApiHost api, string ownerToken, Guid company)
    {
        var command = new UpdatePolicy(Guid.NewGuid(), [new PolicyRule("big-purchases", ActorKind.Agent, "purchase.post-invoice", AutonomyLevel.ApprovalRequired)]);
        var body = JsonSerializer.SerializeToNode(command, ContractJson.Options)!.AsObject();
        body["provenance"] = new JsonObject { ["reason"] = "Large purchases need the owner's approval" };
        using var response = await api.Host.PostCommandAsync("/commands/policy.update", ownerToken, company.ToString("D"), body.ToJsonString());
        var text = await response.Content.ReadAsStringAsync(Demo.Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"policy.update must commit (test setup); got {response.StatusCode}: {text}");
    }

    /// <summary>A server that does not answer <c>demoDataAllowed</c>: the field is removed from <c>GET /system/modules</c>.</summary>
    private sealed class WithoutDemoDataAllowed(HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var response = await base.SendAsync(request, cancellationToken);
            if (request.RequestUri!.AbsolutePath == "/system/modules" && response.IsSuccessStatusCode)
            {
                var json = JsonNode.Parse(await response.Content.ReadAsStringAsync(cancellationToken))!.AsObject();
                Assert.True(json.Remove("demoDataAllowed"), "The server does not answer demoDataAllowed (section 10).");
                response.Content = new StringContent(json.ToJsonString(), Encoding.UTF8, "application/json");
            }

            return response;
        }
    }
}
