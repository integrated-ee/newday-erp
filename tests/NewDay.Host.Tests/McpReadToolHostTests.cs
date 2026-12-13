using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Protocol;
using NewDay.Contracts;
using NewDay.Host.Identity;
using NewDay.Host.Tests.Identity;
using NewDay.Kernel;
using NewDay.Localization.EE;
using static NewDay.Host.Tests.Identity.ReadSurface;
using static NewDay.Host.Tests.McpAgentSession;

namespace NewDay.Host.Tests;

/// <summary>
/// docs/specs/mcp-parity.md decision 4, MP4 and MP20 (#578 increment 2) on the real host with every shipped module,
/// identity and the PostgreSQL kernel (needs Docker). Which tools a caller sees is decided by the same checks as its
/// calls: G (the accountant's agent with its Bookkeeping allow-list, <c>reporting.read</c> and, as a test-only grant,
/// payment files), G-0 (the accountant's agent with no command and no scope: it still reads its company), and the admin's
/// agent with several companies and no <c>X-Company-Id</c>. A company read in a company the caller has no role in is
/// refused exactly as the route refuses it.
/// </summary>
public sealed class McpReadToolHostTests(Postgres postgres) : IClassFixture<Postgres>
{
    private static readonly Guid Acme = new("00000000-0000-4000-8000-00000000c0c1");

    /// <summary>A company of the tenant in which the accountant has no role (company B).</summary>
    private static readonly Guid CompanyB = new("0d000000-0000-4000-8000-0000000005b2");

    private static readonly Guid CompanyBCustomer = new("00000000-0000-4000-8000-0000000005b9");

    /// <summary>The declared tools of member operations, which any member's agent may call (decision 6, ADR 0031).</summary>
    private static readonly string[] MemberOperationTools = ["preview_follow_ups" /* sales-assistant, #582 */, "get_attachment_content", "get_document_status", "get_key_figures", "planning_plan", "get_system_modules"];

    private async Task<IdentityTestHost> StartAsync()
    {
        var host = await IdentityTestHost.StartOnDatabaseAsync(
            await postgres.CreateDatabaseAsync(),
            modules: [.. global::NewDay.Server.Distribution.Modules()],
            settings: ["Storage:BlobRoot=" + Path.Combine(Path.GetTempPath(), "newday-mcp-reads-" + Guid.NewGuid().ToString("N"))]);
        try
        {
            var kernel = KernelOf(host);
            await GivenAsync(kernel, Demo, EstonianDemoCompany.Plan(Demo, 2026));
            await GivenAsync(kernel, Demo, Customer(Acme, "Acme OÜ", "10000001"));
            await GivenAsync(kernel, CompanyB, CompanyPlan(CompanyB, "Beta AS", "87654321"));
            await GivenAsync(kernel, CompanyB, Customer(CompanyBCustomer, "Beta Klient OÜ", "20000001"));
            return host;
        }
        catch
        {
            await host.DisposeAsync();
            throw;
        }
    }

    /// <summary>The declared endpoint tools of the host's catalog, in catalog (module) order.</summary>
    private static string[] CatalogOrder(IdentityTestHost host) =>
        [.. host.App.Services.GetRequiredService<ModuleCatalog>().Endpoints.Select(e => e.Contract.OperationId)];

    [Fact]
    public async Task MP4_G_sees_the_command_tools_the_fixed_tools_its_declared_tools_in_module_order_and_then_the_generic_reads()
    {
        await using var host = await StartAsync();
        await SetAgentCommandsAsync(host, commands => [.. commands, "payment-file.*"]);
        var token = (await host.SignInMcpAsync(DevTenant.Accountant, AccountantScopes + " payment.post reporting.read")).RequireAccessToken();
        await using var mcp = await ConnectAsync(host, token);

        var names = await ToolNamesAsync(mcp);

        var plan = Array.IndexOf(names, "execute_plan");
        Assert.Equal(["simulate", "explain", "execute_plan"], names[(plan - 2)..(plan + 1)]);
        Assert.Equal(GenericReads, names[^GenericReads.Length..]);
        var declared = names[(plan + 1)..^GenericReads.Length];
        var order = CatalogOrder(host).ToList();
        Assert.All(declared, n => Assert.Contains(n, order));
        Assert.Equal(declared.OrderBy(order.IndexOf).ToArray(), declared);
        foreach (var tool in new[] { "download_payment_file", "get_attachment_content", "get_document_status", "list_tax_periods", "run_report", "get_key_figures", "get_system_modules" })
        {
            Assert.Contains(tool, declared);
        }

        Assert.Contains("customer_create", names[..(plan - 2)]);
    }

    [Fact]
    public async Task MP4_G0_sees_exactly_simulate_explain_execute_plan_the_member_operation_tools_and_the_generic_reads()
    {
        await using var host = await StartAsync();
        await SetAgentCommandsAsync(host, _ => []);
        var token = (await host.SignInMcpAsync(DevTenant.Accountant, "openid")).RequireAccessToken();
        await using var mcp = await ConnectAsync(host, token);

        var tools = (await mcp.ListToolsAsync(new ListToolsRequestParams(), Ct)).Tools;

        var order = CatalogOrder(host).ToList();
        string[] memberTools = [.. MemberOperationTools.OrderBy(order.IndexOf)];
        Assert.All(MemberOperationTools, t => Assert.Contains(t, order));
        Assert.Equal(["simulate", "explain", "execute_plan", .. memberTools, .. GenericReads], tools.Select(t => t.Name).ToArray());
        foreach (var name in new[] { "simulate", "execute_plan" })
        {
            var schema = JsonSerializer.SerializeToNode(tools.Single(t => t.Name == name).InputSchema)!;
            var command = schema["properties"]?["steps"]?["items"]?["properties"]?["command"];
            Assert.True(command?["enum"] is null, $"{name}: with no command allowed the enum is left out (an empty enum is not valid for every provider); got {command?.ToJsonString()}");
        }
    }

    [Fact]
    public async Task MP4_a_caller_with_several_companies_and_no_company_header_sees_list_companies_and_no_company_read()
    {
        await using var host = await StartAsync();
        var token = (await host.SignInMcpAsync(DevTenant.Admin, "openid customer.write")).RequireAccessToken();
        await using var mcp = await ConnectAsync(host, token);

        var names = await ToolNamesAsync(mcp);
        var companies = await CallAsync(mcp, "list_companies", new JsonObject());
        using var rest = await GetAsync(host, ReadPaths.Companies, token);

        Assert.Contains("list_companies", names);
        Assert.All(GenericReads.Skip(1), n => Assert.DoesNotContain(n, names));
        Assert.All(MemberOperationTools, n => Assert.DoesNotContain(n, names));
        await AssertSameAsRestAsync(rest, companies, "list_companies for the admin's agent");
        var ids = Assert.IsType<JsonArray>(Structured(companies)["items"]).Select(c => (string?)c?["id"]).ToArray();
        Assert.Contains(DemoId, ids);
        Assert.Contains(CompanyB.ToString("D"), ids);
    }

    [Fact]
    public async Task MP4_the_same_caller_naming_a_company_sees_the_company_reads()
    {
        // The guard for the test above: the admin's agent does see the reads once a company is chosen.
        await using var host = await StartAsync();
        var token = (await host.SignInMcpAsync(DevTenant.Admin, "openid customer.write")).RequireAccessToken();
        await using var mcp = await ConnectAsync(host, token, DemoId);

        var names = await ToolNamesAsync(mcp);

        Assert.Equal(GenericReads, names[^GenericReads.Length..]);
    }

    [Theory]
    [InlineData("query", "/queries/customer.list")]
    [InlineData("get_record", "/records/customer/00000000-0000-4000-8000-0000000005b9")]
    [InlineData("lookup", "/lookup/customer")]
    [InlineData("get_queue", "/queue")]
    public async Task MP20_a_read_in_a_company_without_a_role_there_is_refused_as_the_route_refuses_it(string tool, string path)
    {
        await using var host = await StartAsync();
        var token = (await host.SignInMcpAsync(DevTenant.Accountant, AccountantScopes)).RequireAccessToken();
        var company = CompanyB.ToString("D");
        await using var mcp = await ConnectAsync(host, token, company);
        using var rest = await GetAsync(host, path, token, company);
        Assert.Equal(HttpStatusCode.Forbidden, rest.StatusCode);
        var arguments = tool switch
        {
            "query" => new JsonObject { ["name"] = "customer.list" },
            "get_record" => new JsonObject { ["entity"] = "customer", ["id"] = CompanyBCustomer.ToString("D") },
            "lookup" => new JsonObject { ["entity"] = "customer" },
            _ => new JsonObject(),
        };

        var result = await CallAsync(mcp, tool, arguments);

        await AssertSameRefusalAsync(rest, result, $"{tool} in company B");
        Assert.DoesNotContain("Beta Klient", Text(result), StringComparison.Ordinal);
    }

    [Fact]
    public async Task MP20_G0_reads_its_own_company_with_the_generic_reads_as_REST_answers_it()
    {
        // G-0 has no command and no scope, yet reads need membership only.
        await using var host = await StartAsync();
        await SetAgentCommandsAsync(host, _ => []);
        var token = (await host.SignInMcpAsync(DevTenant.Accountant, "openid")).RequireAccessToken();
        await using var mcp = await ConnectAsync(host, token);
        using var rest = await GetAsync(host, "/queries/customer.list", token);

        var result = await CallAsync(mcp, "query", new JsonObject { ["name"] = "customer.list" });

        await AssertSameAsRestAsync(rest, result, "G-0 query customer.list");
        Assert.Contains(Assert.IsType<JsonArray>(Structured(result)["items"]), r => (string?)r?["id"] == Acme.ToString("D"));
    }
}
