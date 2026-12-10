using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using NewDay.Contracts;
using NewDay.Host.Identity;
using NewDay.Host.Tests.ModuleHooks;
using NewDay.Kernel;
using NewDay.Modules.Finance;

namespace NewDay.Host.Tests;

/// <summary>
/// Review findings on docs/specs/mcp-parity.md increment 1 (#578): a route authorized by a command and mapped by hand is
/// unchecked like one authorized by an operation (GR29 with decision 8); a look-alike contract with a tool's operation id
/// that checks less is no MCP counterpart; and the fake Entra allow-list entries name the routes the fake maps. No Docker.
/// </summary>
public sealed class McpParityReviewTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static EndpointContract Get(string path, string operationId) =>
        new("GET", path, operationId, "Toy", "A toy route.", null, null, "Mapped.", [], []);

    private static async Task<WebApplication> StartAsync(IModule[] baseModules, params IModule[] modules)
    {
        var builder = NewDayHost.CreateBuilder(["--environment=Testing"], [.. baseModules, .. modules]);
        builder.WebHost.UseTestServer();
        var app = builder.Build();
        app.MapNewDay();
        await app.StartAsync(Ct);
        return app;
    }

    private static IReadOnlyList<ModuleRouteProblem> DriftOf(WebApplication app) =>
        ModuleRouteContracts.Problems(app, app.Services.GetRequiredService<ModuleCatalog>());

    // ---- GR29 for a command-authorized declaration ------------------------------------------------------------------------

    [Fact]
    public async Task GR29_a_declared_route_with_a_command_mapped_by_hand_is_unchecked()
    {
        // MapGet(...).WithMetadata(contract) carries the right contract at the right path, but nothing checks company.create.
        var contract = Get("/toy/by-command", "get_toy_by_command") with { Command = "company.create" };
        await using var app = await StartAsync([new FinanceModule()], new DriftModule("toy.command", [contract], routes => routes.MapGet("/toy/by-command", () => "hi").WithMetadata(contract)));

        Assert.Equal([new ModuleRouteProblem(ModuleRouteProblemKind.Unchecked, "toy.command", "GET", "/toy/by-command")], DriftOf(app));
        var error = Assert.Throws<ContractGenerationException>(() => ModuleRouteContracts.Verify(app, app.Services.GetRequiredService<ModuleCatalog>()));
        Assert.Contains(error.Problems, p => p.Contains("/toy/by-command", StringComparison.Ordinal) && p.Contains("command", StringComparison.Ordinal));
    }

    [Fact]
    public async Task GR29_the_same_command_route_with_MapContract_is_checked()
    {
        var contract = Get("/toy/by-command", "get_toy_by_command") with { Command = "company.create" };
        await using var app = await StartAsync([new FinanceModule()], new DriftModule("toy.command", [contract], routes => routes.MapContract(contract, () => Results.Text("hi"))));

        Assert.Empty(DriftOf(app));
    }

    // ---- A look-alike contract is no MCP counterpart ----------------------------------------------------------------------

    [Fact]
    public async Task A_route_carrying_a_look_alike_of_a_tools_contract_without_its_operation_has_no_MCP_counterpart()
    {
        // The module declares get_toy_report as an agent-readable tool authorized by toy.read, but maps a contract with the
        // same operation id, method and path and no operation: MapContract checks nothing on it.
        var declared = Get("/toy/report", "get_toy_report") with { Operation = "toy.read", AgentReadable = true };
        var lookAlike = declared with { Operation = null };
        await using var app = await StartAsync([.. global::NewDay.Server.Distribution.Modules()], new DriftModule("toy.report", [declared], routes => routes.MapContract(lookAlike, () => Results.Text("report"))));

        var problems = McpParity.Check(McpParityTests.RoutesOf(app), app.Services.GetRequiredService<ContractSet>(), [McpParityHost.Always]);

        var problem = Assert.Single(problems);
        Assert.Equal((McpParityProblemKind.NoCounterpart, "GET", "/toy/report"), (problem.Kind, problem.Method, problem.Path));
        Assert.Contains(DriftOf(app), p => p.Kind == ModuleRouteProblemKind.Unmapped && p.Path == "/toy/report");
    }

    [Fact]
    public void SameEndpoint_compares_operation_id_method_path_operation_and_command()
    {
        var a = Get("/toy/a", "get_toy_a") with { Operation = "toy.read" };

        Assert.True(McpParity.SameEndpoint(a, a with { Path = "/TOY/A" }));
        Assert.False(McpParity.SameEndpoint(a, a with { Operation = null }));
        Assert.False(McpParity.SameEndpoint(a, a with { Operation = null, Command = "company.create" }));
        Assert.False(McpParity.SameEndpoint(a, a with { Method = "POST" }));
        Assert.False(McpParity.SameEndpoint(a, a with { Path = "/toy/b" }));
        Assert.False(McpParity.SameEndpoint(a, a with { OperationId = "get_toy_b" }));
    }

    // ---- Development entries name the fake Entra's routes -----------------------------------------------------------------

    [Fact]
    public async Task Every_development_entry_matches_a_route_the_fake_Entra_maps_and_every_fake_route_has_an_entry()
    {
        // The Development entries are never stale-checked by the host tests (no host here serves the fake), so map the fake
        // alone on a bare application. FakeEntraServer is internal to the host: it is created by reflection.
        var options = new FakeEntraOptions();
        options.Tenants.Add(new FakeEntraTenant { Id = Guid.NewGuid(), Name = "Toy" });
        var type = typeof(FakeEntraOptions).Assembly.GetType("NewDay.Host.Identity.FakeEntraServer", throwOnError: true)!;
        using var fake = (IDisposable)Activator.CreateInstance(type, options, new Uri("http://localhost"), "toy-client", TimeProvider.System)!;
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        await using var app = builder.Build();
        type.GetMethod("Map")!.Invoke(fake, [app]);

        IEndpointRouteBuilder routes = app;
        var served = routes.DataSources.SelectMany(s => s.Endpoints).OfType<RouteEndpoint>()
            .SelectMany(r => (r.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods ?? []).Select(m => (Method: m.ToUpperInvariant(), Path: r.RoutePattern.RawText ?? "")))
            .ToHashSet();
        var entries = McpParity.AllowList.Where(e => e.MappedIn == McpParityHost.Development).Select(e => (e.Method, e.Path)).ToHashSet();

        Assert.NotEmpty(entries);
        Assert.Equal(served.Order().ToArray(), entries.Order().ToArray());
    }
}
