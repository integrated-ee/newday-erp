using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using NewDay.Contracts;
using NewDay.Kernel;
using NewDay.Modules.Finance;

namespace NewDay.Host.Tests.ModuleHooks;

/// <summary>A hosted toy module that declares what it is given and maps routes with whatever it is given.</summary>
public sealed class DriftModule(string name, EndpointContract[] declares, Action<IEndpointRouteBuilder> maps) : IHostedModule
{
    public string Name => name;

    public void Register(IModuleBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        foreach (var endpoint in declares)
        {
            builder.Endpoint(endpoint);
        }
    }

    public void AddServices(IServiceCollection services, HostedModuleContext context)
    {
    }

    public void MapRoutes(IEndpointRouteBuilder routes) => maps(routes);
}

/// <summary>
/// docs/specs/generated-module-routes.md GR15–GR19 (#376): the drift check between the routes a built host serves and
/// the endpoint contracts its modules declare. A module route without a declaration, a declaration without a route, and
/// a route whose contract says another method or path are each named with the module, method and path. No Docker.
/// </summary>
public sealed class ModuleRouteDriftTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static EndpointContract Get(string path, string operationId) =>
        new("GET", path, operationId, "Toy", "A toy route.", null, null, "Mapped.", [], []);

    private static async Task<WebApplication> StartAsync(params IModule[] modules)
    {
        var builder = NewDayHost.CreateBuilder(["--environment=Testing"], [new FinanceModule(), .. modules]);
        builder.WebHost.UseTestServer();
        var app = builder.Build();
        app.MapNewDay(); // GR15: the host starts; the check is a generation step, not a start-up refusal.
        await app.StartAsync(Ct);
        return app;
    }

    private static IReadOnlyList<ModuleRouteProblem> ProblemsOf(WebApplication app) =>
        ModuleRouteContracts.Problems(app, app.Services.GetRequiredService<ModuleCatalog>());

    private static string AllProblems(ContractGenerationException error) => error.Message + "\n" + string.Join("\n", error.Problems);

    // ---- GR15: mapped, not declared -------------------------------------------------------------------------------------

    [Fact]
    public async Task GR15_a_module_route_without_a_declaration_is_undeclared()
    {
        await using var app = await StartAsync(new DriftModule("toy.undeclared", [], routes => routes.MapGet("/toy/undeclared", () => "hi")));

        Assert.Equal([new ModuleRouteProblem(ModuleRouteProblemKind.Undeclared, "toy.undeclared", "GET", "/toy/undeclared")], ProblemsOf(app));
    }

    [Fact]
    public async Task GR15_verify_fails_generation_naming_the_module_method_and_path()
    {
        await using var app = await StartAsync(new DriftModule("toy.undeclared", [], routes => routes.MapGet("/toy/undeclared", () => "hi")));

        var error = Assert.Throws<ContractGenerationException>(() => ModuleRouteContracts.Verify(app, app.Services.GetRequiredService<ModuleCatalog>()));

        Assert.Contains(error.Problems, p => p.Contains("toy.undeclared", StringComparison.Ordinal) && p.Contains("GET", StringComparison.Ordinal) && p.Contains("/toy/undeclared", StringComparison.Ordinal));
        Assert.Contains("/toy/undeclared", AllProblems(error), StringComparison.Ordinal);
    }

    [Fact]
    public async Task GR15_each_method_of_an_undeclared_route_is_a_problem()
    {
        await using var app = await StartAsync(new DriftModule("toy.undeclared", [], routes => routes.MapMethods("/toy/both", ["GET", "POST"], () => "hi")));

        Assert.Equal(
            [("GET", "/toy/both"), ("POST", "/toy/both")],
            ProblemsOf(app).Where(p => p.Kind == ModuleRouteProblemKind.Undeclared).Select(p => (p.Method, p.Path)).Order().ToArray());
    }

    // ---- GR16: declared, not mapped --------------------------------------------------------------------------------------

    [Fact]
    public async Task GR16_a_declaration_without_a_route_is_unmapped()
    {
        await using var app = await StartAsync(new DriftModule("toy.declared-only", [Get("/toy/declared-only", "get_declared_only")], _ => { }));

        Assert.Equal([new ModuleRouteProblem(ModuleRouteProblemKind.Unmapped, "toy.declared-only", "GET", "/toy/declared-only")], ProblemsOf(app));
        var error = Assert.Throws<ContractGenerationException>(() => ModuleRouteContracts.Verify(app, app.Services.GetRequiredService<ModuleCatalog>()));
        Assert.Contains(error.Problems, p => p.Contains("toy.declared-only", StringComparison.Ordinal) && p.Contains("/toy/declared-only", StringComparison.Ordinal));
    }

    // ---- GR17: mapped with a contract the module did not declare --------------------------------------------------------

    [Fact]
    public async Task GR17_a_route_carrying_a_contract_nobody_declared_is_undeclared()
    {
        var borrowed = Get("/toy/borrowed", "get_borrowed");
        await using var app = await StartAsync(new DriftModule("toy.borrowed", [], routes => routes.MapContract(borrowed, () => Results.Text("hi")).AllowAnonymous()));

        Assert.Equal([new ModuleRouteProblem(ModuleRouteProblemKind.Undeclared, "toy.borrowed", "GET", "/toy/borrowed")], ProblemsOf(app));
    }

    [Fact]
    public async Task GR17_a_route_carrying_another_modules_contract_is_undeclared_for_the_module_that_mapped_it()
    {
        var owned = Get("/toy/owned", "get_owned");
        await using var app = await StartAsync(
            new DriftModule("toy.owner", [owned], routes => routes.MapContract(owned, () => Results.Text("owner")).AllowAnonymous()),
            new DriftModule("toy.copier", [], routes => routes.MapMethods("/toy/owned-copy", ["GET"], () => "copy").WithMetadata(owned)));

        var problems = ProblemsOf(app);

        Assert.Contains(problems, p => p.Kind is ModuleRouteProblemKind.Undeclared or ModuleRouteProblemKind.Mismatch && p.Module == "toy.copier");
        Assert.DoesNotContain(problems, p => p.Module == "toy.owner");
    }

    // ---- GR18: a route whose contract says another path ------------------------------------------------------------------

    [Fact]
    public async Task GR18_a_route_at_another_path_than_its_contract_is_a_mismatch_and_the_declaration_unmapped()
    {
        var moved = Get("/toy/moved", "get_moved");
        await using var app = await StartAsync(new DriftModule("toy.moved", [moved], routes => routes.MapGet("/toy/elsewhere", () => "hi").WithMetadata(moved)));

        var problems = ProblemsOf(app);

        Assert.Contains(new ModuleRouteProblem(ModuleRouteProblemKind.Mismatch, "toy.moved", "GET", "/toy/elsewhere"), problems);
        Assert.Contains(new ModuleRouteProblem(ModuleRouteProblemKind.Unmapped, "toy.moved", "GET", "/toy/moved"), problems);
    }

    [Fact]
    public async Task GR18_a_route_with_another_method_than_its_contract_is_a_mismatch()
    {
        var put = new EndpointContract("PUT", "/toy/method", "put_method", "Toy", "A toy route.", null, null, "Mapped.", [], []);
        await using var app = await StartAsync(new DriftModule("toy.method", [put], routes => routes.MapPost("/toy/method", () => "hi").WithMetadata(put)));

        Assert.Contains(ProblemsOf(app), p => p.Kind == ModuleRouteProblemKind.Mismatch && p.Module == "toy.method" && p.Path == "/toy/method");
    }

    // ---- GR19: declared and mapped from the declaration ------------------------------------------------------------------

    [Fact]
    public async Task GR19_routes_mapped_from_their_declarations_have_no_problems()
    {
        var first = Get("/toy/first/{id}", "get_first") with { Parameters = [new EndpointParameter("id", typeof(Guid), "The id.")] };
        var second = new EndpointContract("POST", "/toy/second", "post_second", "Toy", "A toy route.", null, null, "Mapped.", [], []);
        await using var app = await StartAsync(new DriftModule("toy.clean", [first, second], routes =>
        {
            routes.MapContract(first, (string id) => Results.Text(id)).AllowAnonymous();
            routes.MapContract(second, () => Results.Text("ok")).AllowAnonymous();
        }));

        Assert.Empty(ProblemsOf(app));
        ModuleRouteContracts.Verify(app, app.Services.GetRequiredService<ModuleCatalog>());
    }

    // ---- GR29: a declared route with an operation, mapped without MapContract ---------------------------------------------

    [Fact]
    public async Task GR29_a_declared_route_with_an_operation_mapped_by_hand_is_unchecked()
    {
        // MapGet(...).WithMetadata(contract) carries the right contract at the right path, but nothing checks toy.read.
        var contract = Get("/toy/unchecked", "get_toy_unchecked") with { Operation = "toy.read" };
        await using var app = await StartAsync(new DriftModule("toy.unchecked", [contract], routes => routes.MapGet("/toy/unchecked", () => "hi").WithMetadata(contract)));

        Assert.Equal([new ModuleRouteProblem(ModuleRouteProblemKind.Unchecked, "toy.unchecked", "GET", "/toy/unchecked")], ProblemsOf(app));
        var error = Assert.Throws<ContractGenerationException>(() => ModuleRouteContracts.Verify(app, app.Services.GetRequiredService<ModuleCatalog>()));
        Assert.Contains(error.Problems, p => p.Contains("toy.unchecked", StringComparison.Ordinal) && p.Contains("/toy/unchecked", StringComparison.Ordinal));
    }

    [Fact]
    public async Task GR29_the_same_route_with_MapContract_is_checked()
    {
        var contract = Get("/toy/unchecked", "get_toy_unchecked") with { Operation = "toy.read" };
        await using var app = await StartAsync(new DriftModule("toy.unchecked", [contract], routes => routes.MapContract(contract, () => Results.Text("hi"))));

        Assert.Empty(ProblemsOf(app));
    }

    [Fact]
    public async Task GR29_a_contract_without_an_operation_mapped_by_hand_is_no_problem()
    {
        // Its handler authorizes itself (as the invite link's does); there is no operation to skip.
        var contract = Get("/toy/self-checked", "get_toy_self_checked");
        await using var app = await StartAsync(new DriftModule("toy.self", [contract], routes => routes.MapGet("/toy/self-checked", () => "hi").WithMetadata(contract)));

        Assert.Empty(ProblemsOf(app));
    }

    [Fact]
    public async Task GR19_the_hosts_own_routes_are_not_module_routes()
    {
        // /health, /commands/{name}, /records/... are the host's: they carry no ModuleRouteMetadata and are never "undeclared".
        await using var app = await StartAsync();

        Assert.Empty(ProblemsOf(app));
    }
}
