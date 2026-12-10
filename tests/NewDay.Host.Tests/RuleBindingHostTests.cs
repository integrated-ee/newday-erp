using System.Net;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using NewDay.Host.Identity;
using NewDay.Host.Tests.Identity;
using NewDay.Kernel;
using NewDay.Kernel.Tests.Toy;
using static NewDay.Host.Tests.Identity.ReadSurface;

namespace NewDay.Host.Tests;

/// <summary>
/// docs/specs/rule-bindings.md on the real host with identity and the PostgreSQL kernel (#549; needs Docker): RB34
/// (<c>rule-binding.set</c> needs <c>setup.admin</c>; committed with it) and RB80 (<c>GET /system/modules</c> shows each
/// company's decision rules and who answers them, read through the host's company state loader). The shipped
/// distribution plus G-TOY. The scope mapping itself is checked without Docker below.
/// </summary>
public sealed class RuleBindingHostTests(Postgres postgres) : IClassFixture<Postgres>
{
    private const string AdminScopes = "openid customer.write sales.post setup.admin identity.admin";

    /// <summary>The accountant's token: no setup.admin.</summary>
    private const string AccountantScopes = "openid customer.write sales.post";

    private static TenantId Tenant => new(DevTenant.TenantId);

    private async Task<IdentityTestHost> StartAsync()
    {
        var host = await IdentityTestHost.StartOnDatabaseAsync(
            await postgres.CreateDatabaseAsync(),
            modules: [.. global::NewDay.Server.Distribution.Modules(), .. RuleToys.Modules(new RuleSpy())]);
        try
        {
            await GivenAsync(KernelOf(host), Demo, global::NewDay.Localization.EE.EstonianDemoCompany.Plan(Tenant, Demo, 2026));
            return host;
        }
        catch
        {
            await host.DisposeAsync();
            throw;
        }
    }

    private static JsonObject Binding(string provider) => new()
    {
        ["commandId"] = Guid.NewGuid(),
        ["slot"] = RuleToys.DiscountSlot,
        ["provider"] = provider,
    };

    private static JsonObject Rule(JsonNode answer, string slot) => Find(Obj(answer["company"])["rules"], "slot", slot);

    [Fact]
    public void RB34_the_scope_catalog_gives_rule_binding_set_to_setup_admin()
    {
        // [SCENARIO] RB34 (scope mapping, no Docker); "Scope catalog: setup.admin gains rule-binding.*".
        Assert.Equal(NewDayScopes.SetupAdmin, ScopeCatalog.Default.ScopeFor("rule-binding.set"));
        Assert.Contains("rule-binding.*", ScopeCatalog.Default.CommandsOf(NewDayScopes.SetupAdmin));
    }

    [Fact]
    public async Task RB34_a_token_without_setup_admin_is_refused_403_and_with_it_the_binding_commits()
    {
        // [SCENARIO] RB34. The host's code for a missing scope is auth.missing-scope (rule = the scope); the spec's
        // auth.not-permitted is erratum RBE10.
        await using var host = await StartAsync();
        var signIn = await host.SignInWebAsync(DevTenant.Accountant, AccountantScopes);
        Assert.DoesNotContain(NewDayScopes.SetupAdmin, signIn.Scopes);

        foreach (var path in new[] { "/commands/rule-binding.set", "/commands/rule-binding.set/simulate" })
        {
            using var response = await host.PostCommandAsync(path, signIn.RequireAccessToken(), companyHeader: DemoId, body: Because(Binding("toy.flat-five")).ToJsonString());
            var error = await ErrorAsync(response, HttpStatusCode.Forbidden);
            Assert.Equal((AccessErrorCodes.MissingScope, NewDayScopes.SetupAdmin), (error.Code, error.Rule));
        }

        var history = Assert.IsAssignableFrom<IKernelHistory>(host.App.Services.GetRequiredService<IKernel>());
        Assert.Empty(await history.ReadRecordVersionsAsync(Tenant, RuleBindings.RecordOf(new CompanyId(Demo), RuleToys.DiscountSlot), Ct));

        var admin = (await host.SignInWebAsync(DevTenant.Admin, AdminScopes)).RequireAccessToken();
        var result = await PostCommandAsync(host, admin, "rule-binding.set", Binding("toy.flat-five"), DemoId);
        Assert.True(result.Committed);
        var versions = await history.ReadRecordVersionsAsync(Tenant, RuleBindings.RecordOf(new CompanyId(Demo), RuleToys.DiscountSlot), Ct);
        Assert.Equal(["toy.flat-five"], versions.Select(v => ((RuleBindingState)v.State).Provider));
    }

    [Fact]
    public async Task RB80_the_system_page_shows_each_companys_binding()
    {
        // [SCENARIO] RB80: A (the demo company) bound to toy.flat-five, B (created over REST) unbound.
        await using var host = await StartAsync();
        var admin = (await host.SignInWebAsync(DevTenant.Admin, AdminScopes)).RequireAccessToken();
        var companyB = Guid.NewGuid();
        _ = await PostCommandAsync(host, admin, "company.create", new JsonObject
        {
            ["commandId"] = Guid.NewGuid(),
            ["companyId"] = companyB,
            ["name"] = "Company B",
            ["registrationNo"] = "HRB 12345",
            ["baseCurrency"] = "EUR",
            ["country"] = "DE",
            ["fiscalYearStart"] = "2026-01-01",
            ["baseCurrencyDecimals"] = 2,
        });
        var before = Rule(await OkAsync(host, "/system/modules", admin, DemoId), RuleToys.DiscountSlot);
        Assert.Equal(RuleBindings.BuiltIn, Str(before["provider"]));

        _ = await PostCommandAsync(host, admin, "rule-binding.set", Binding("toy.flat-five"), DemoId);

        var inA = Rule(await OkAsync(host, "/system/modules", admin, DemoId), RuleToys.DiscountSlot);
        Assert.Equal(("toy.pricing", "toy.flat-five"), (Str(inA["module"]), Str(inA["provider"])));
        Assert.Equal(1m, Dec(inA["bindingVersion"]));
        Assert.False(inA["providerMissing"]!.GetValue<bool>());
        Assert.Equal(["toy.loyalty", "toy.flat-five", "toy.plus-five"], Column(inA["providers"], "name"));
        Assert.Equal(["toy.loyalty", "toy.flat", "toy.flat"], Column(inA["providers"], "module"));

        var inB = Rule(await OkAsync(host, "/system/modules", admin, companyB.ToString("D")), RuleToys.DiscountSlot);
        Assert.Equal(RuleBindings.BuiltIn, Str(inB["provider"]));
        Assert.Null(inB["bindingVersion"]);
    }
}
