using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using NewDay.Host.Identity;
using NewDay.Host.Tests.Identity;
using NewDay.Kernel;
using NewDay.Modules.Finance;

namespace NewDay.Host.Tests.ModuleHooks;

/// <summary>What the toy hosted modules saw, in the order the host called them.</summary>
public sealed class HookLog
{
    private readonly List<string> _calls = [];
    private readonly Dictionary<string, HostedModuleContext> _contexts = [];
    private readonly Dictionary<string, bool> _kernelRegistered = [];

    public IReadOnlyList<string> Calls
    {
        get
        {
            lock (_calls)
            {
                return [.. _calls];
            }
        }
    }

    public HostedModuleContext Context(string module) => _contexts[module];

    public bool KernelWasRegistered(string module) => _kernelRegistered[module];

    internal void Services(string module, IServiceCollection services, HostedModuleContext context)
    {
        lock (_calls)
        {
            _calls.Add(module + ".services");
            _contexts[module] = context;
            _kernelRegistered[module] = services.Any(d => d.ServiceType == typeof(IKernel));
        }
    }

    internal void Routes(string module)
    {
        lock (_calls)
        {
            _calls.Add(module + ".routes");
        }
    }
}

/// <summary>A hosted test module: no commands, just the hook, recording each call.</summary>
public sealed class ToyHostedModule(string name, HookLog log) : IHostedModule
{
    public string Name => name;

    /// <summary>Routes the module maps, if any.</summary>
    public Action<IEndpointRouteBuilder>? Routes { get; init; }

    /// <summary>Services the module adds, if any.</summary>
    public Action<IServiceCollection, HostedModuleContext>? Services { get; init; }

    public void Register(IModuleBuilder builder)
    {
    }

    public void AddServices(IServiceCollection services, HostedModuleContext context)
    {
        log.Services(name, services, context);
        Services?.Invoke(services, context);
    }

    public void MapRoutes(IEndpointRouteBuilder routes)
    {
        log.Routes(name);
        Routes?.Invoke(routes);
    }
}

/// <summary>A module without the hook.</summary>
public sealed class PlainModule(string name) : IModule
{
    public string Name => name;

    public void Register(IModuleBuilder builder)
    {
    }
}

/// <summary>Signals when the toy worker ran, and what it resolved from the host's container.</summary>
public sealed class ToyWorkerProbe
{
    private readonly TaskCompletionSource<IKernel?> _ran = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _runs;

    public int Runs => Volatile.Read(ref _runs);

    public Task<IKernel?> Ran => _ran.Task;

    public void Record(IKernel? kernel)
    {
        Interlocked.Increment(ref _runs);
        _ran.TrySetResult(kernel);
    }
}

/// <summary>A hosted worker a toy module registers through <see cref="IHostedModule.AddServices"/>.</summary>
public sealed class ToyWorker(IServiceProvider services, ToyWorkerProbe probe) : BackgroundService
{
    protected override Task ExecuteAsync(CancellationToken stoppingToken)
    {
        probe.Record(services.GetService<IKernel>());
        return Task.CompletedTask;
    }
}

/// <summary>Endpoints of a built host, with their normalized templates.</summary>
internal static class Endpoints
{
    /// <summary>Every route endpoint: methods, the template with parameter names dropped (<c>/toy/{}</c>), the module that mapped it.</summary>
    public static IReadOnlyList<(string Methods, string Template, string? Module, RouteEndpoint Endpoint)> Of(WebApplication app)
    {
        IEndpointRouteBuilder routes = app;
        return routes.DataSources
            .SelectMany(s => s.Endpoints)
            .OfType<RouteEndpoint>()
            .Select(e => (
                Methods: string.Join(",", e.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? ["*"]),
                Template: Normalize(e.RoutePattern.RawText ?? ""),
                Module: e.Metadata.GetMetadata<ModuleRouteMetadata>()?.Module,
                Endpoint: e))
            .ToArray();
    }

    /// <summary>The template with a leading slash and every parameter written <c>{}</c>.</summary>
    public static string Normalize(string template)
    {
        var path = System.Text.RegularExpressions.Regex.Replace(template, @"\{[^}]*\}", "{}");
        return path.StartsWith('/') ? path : "/" + path;
    }
}

/// <summary>
/// docs/specs/platform-hooks-invites.md W3, W5, W7 (#263): a module brings its own services, workers and routes
/// through <see cref="IHostedModule"/>; the host calls the hook in module order, once, and tags and guards the routes.
/// No Docker.
/// </summary>
public sealed class HostedModuleTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private const string NoDatabase = "Host=127.0.0.1;Port=1;Database=none;Username=x;Password=y;Timeout=2";

    /// <summary>A <c>newday</c> connection string that is never opened (nothing here starts the host).</summary>
    private static readonly string WithDatabase = $"--ConnectionStrings:{NewDayHost.DatabaseName}={NoDatabase}";

    private static async Task<WebApplication> StartAsync(IEnumerable<IModule> modules, params string[] args)
    {
        var builder = NewDayHost.CreateBuilder(["--environment=Testing", .. args], modules);
        builder.WebHost.UseTestServer();
        var app = builder.Build();
        app.MapNewDay();
        await app.StartAsync(Ct);
        return app;
    }

    /// <summary>The toy.hello module: an anonymous greeting from its configuration (as given to AddServices), plus a worker.</summary>
    internal static ToyHostedModule Hello(HookLog log, ToyWorkerProbe? probe = null)
    {
        string? greeting = null;
        return new ToyHostedModule("toy.hello", log)
        {
            Services = (services, context) =>
            {
                greeting = context.Configuration["Toy:Greeting"];
                if (probe is not null)
                {
                    services.AddSingleton(probe);
                    services.AddHostedService<ToyWorker>();
                }
            },
            Routes = routes => routes.MapGet("/toy/hello", () => greeting ?? "(no greeting)").AllowAnonymous(),
        };
    }

    [Fact]
    public async Task W3_a_hosted_modules_route_is_served_and_tagged_with_its_module()
    {
        var log = new HookLog();
        await using var app = await StartAsync([new FinanceModule(), Hello(log)], "--Toy:Greeting=Tere");
        using var client = app.GetTestClient();

        using var response = await client.GetAsync("/toy/hello", Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Tere", await response.Content.ReadAsStringAsync(Ct));
        var endpoints = Endpoints.Of(app);
        var hello = Assert.Single(endpoints, e => e.Template == "/toy/hello");
        Assert.Equal("toy.hello", hello.Module);
    }

    [Fact]
    public async Task W3_the_hosts_own_routes_carry_no_module()
    {
        var log = new HookLog();
        await using var app = await StartAsync([new FinanceModule(), Hello(log)]);

        var endpoints = Endpoints.Of(app);

        Assert.Contains(endpoints, e => e.Template == "/health");
        Assert.Contains(endpoints, e => e.Template.StartsWith("/commands/", StringComparison.Ordinal));
        Assert.All(endpoints.Where(e => e.Template == "/health" || e.Template.StartsWith("/commands/", StringComparison.Ordinal)), e => Assert.Null(e.Module));
        Assert.All(endpoints.Where(e => e.Module is not null), e => Assert.Equal("toy.hello", e.Module));
    }

    [Fact]
    public async Task W5_the_hook_runs_in_module_order_once_services_at_build_and_routes_at_map()
    {
        var log = new HookLog();
        IModule[] modules = [new ToyHostedModule("toy.a", log), new PlainModule("toy.plain"), new ToyHostedModule("toy.b", log)];

        // The host registers its kernel only with a database (existing behaviour); an unreachable one is enough here.
        var builder = NewDayHost.CreateBuilder(["--environment=Testing", "--Toy:Marker=m1", WithDatabase], modules);

        Assert.Equal(["toy.a.services", "toy.b.services"], log.Calls);
        Assert.True(log.KernelWasRegistered("toy.a"), "AddServices runs after the host's own services: IKernel must already be registered.");
        Assert.True(log.KernelWasRegistered("toy.b"), "AddServices runs after the host's own services: IKernel must already be registered.");

        await using var app = builder.Build();
        Assert.Equal(["toy.a.services", "toy.b.services"], log.Calls);

        app.MapNewDay();
        Assert.Equal(["toy.a.services", "toy.b.services", "toy.a.routes", "toy.b.routes"], log.Calls);
    }

    [Fact]
    public void W5_the_context_names_the_environment_the_configuration_and_every_installed_module()
    {
        var log = new HookLog();
        IModule[] modules = [new ToyHostedModule("toy.a", log), new PlainModule("toy.plain"), new ToyHostedModule("toy.b", log)];

        // The host adds the identity module only with a database (existing behaviour); an unreachable one is enough here.
        _ = NewDayHost.CreateBuilder(["--environment=Testing", "--Toy:Marker=m1", WithDatabase], modules);

        var context = log.Context("toy.a");
        Assert.Equal("Testing", context.Environment.EnvironmentName);
        Assert.Equal("m1", context.Configuration["Toy:Marker"]);
        var names = context.Modules.Select(m => m.Name).ToList();
        Assert.Contains(IdentityModule.ModuleName, names);
        Assert.True(
            names.IndexOf("toy.a") >= 0 && names.IndexOf("toy.a") < names.IndexOf("toy.plain") && names.IndexOf("toy.plain") < names.IndexOf("toy.b"),
            "The context lists the installed modules in order: " + string.Join(", ", names));
        Assert.True(context.HasDatabase);
        Assert.Equal(names, log.Context("toy.b").Modules.Select(m => m.Name).ToList());
    }

    [Fact]
    public void W5_the_context_says_whether_there_is_a_database()
    {
        var without = new HookLog();
        var with = new HookLog();

        _ = NewDayHost.CreateBuilder(["--environment=Testing"], [new ToyHostedModule("toy.a", without)]);
        _ = NewDayHost.CreateBuilder(["--environment=Testing", WithDatabase], [new ToyHostedModule("toy.a", with)]);

        Assert.False(without.Context("toy.a").HasDatabase);
        Assert.DoesNotContain(IdentityModule.ModuleName, without.Context("toy.a").Modules.Select(m => m.Name));
        Assert.False(without.KernelWasRegistered("toy.a"));
        Assert.True(with.Context("toy.a").HasDatabase);
        Assert.Contains(IdentityModule.ModuleName, with.Context("toy.a").Modules.Select(m => m.Name));
        Assert.True(with.KernelWasRegistered("toy.a"));
    }

    [Fact]
    public async Task W5_a_module_without_the_hook_is_left_alone_and_a_host_without_hosted_modules_still_maps()
    {
        var log = new HookLog();
        await using var app = await StartAsync([new FinanceModule(), new PlainModule("toy.plain")]);
        using var client = app.GetTestClient();

        Assert.Empty(log.Calls);
        Assert.DoesNotContain(Endpoints.Of(app), e => e.Module is not null);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health", Ct)).StatusCode);
    }

    [Fact]
    public async Task W7_two_modules_mapping_one_route_refuse_to_start_even_with_other_parameter_names()
    {
        var log = new HookLog();
        IModule[] modules =
        [
            new ToyHostedModule("toy.a", log) { Routes = r => r.MapGet("/toy/{id}", (string id) => id).AllowAnonymous() },
            new ToyHostedModule("toy.b", log) { Routes = r => r.MapGet("/toy/{key}", (string key) => key).AllowAnonymous() },
        ];
        var builder = NewDayHost.CreateBuilder(["--environment=Testing"], modules);
        await using var app = builder.Build();

        var error = Assert.Throws<InvalidOperationException>(() => app.MapNewDay());

        Assert.Contains("/toy/", error.Message, StringComparison.Ordinal);
        Assert.Contains("toy.a", error.Message, StringComparison.Ordinal);
        Assert.Contains("toy.b", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task W7_a_module_mapping_one_of_the_hosts_routes_refuses_to_start_naming_the_host()
    {
        var log = new HookLog();
        IModule[] modules = [new ToyHostedModule("toy.a", log) { Routes = r => r.MapGet("/health", () => "mine").AllowAnonymous() }];
        var builder = NewDayHost.CreateBuilder(["--environment=Testing"], modules);
        await using var app = builder.Build();

        var error = Assert.Throws<InvalidOperationException>(() => app.MapNewDay());

        Assert.Contains("/health", error.Message, StringComparison.Ordinal);
        Assert.Contains("toy.a", error.Message, StringComparison.Ordinal);
        Assert.Contains("host", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task W7_two_methods_on_one_template_are_both_served()
    {
        var log = new HookLog();
        IModule[] modules =
        [
            new ToyHostedModule("toy.a", log) { Routes = r => r.MapGet("/toy/x", () => "get").AllowAnonymous() },
            new ToyHostedModule("toy.b", log) { Routes = r => r.MapPost("/toy/x", () => "post").AllowAnonymous() },
        ];
        await using var app = await StartAsync([new FinanceModule(), .. modules]);
        using var client = app.GetTestClient();

        using var get = await client.GetAsync("/toy/x", Ct);
        using var post = await client.PostAsync("/toy/x", content: null, Ct);

        Assert.Equal("get", await get.Content.ReadAsStringAsync(Ct));
        Assert.Equal("post", await post.Content.ReadAsStringAsync(Ct));
        var owners = Endpoints.Of(app).Where(e => e.Template == "/toy/x").Select(e => (e.Methods, e.Module)).Order().ToArray();
        Assert.Equal([("GET", (string?)"toy.a"), ("POST", "toy.b")], owners);
    }
}

/// <summary>
/// docs/specs/platform-hooks-invites.md W4, W6 (#263): a module's worker runs in the host's container (the host has a
/// kernel only with a database); a module's route requires a signed-in caller unless the module opts out, and anonymous
/// callers get 401, never a redirect to the sign-in page. Needs Docker (PostgreSQL and the token service).
/// </summary>
public sealed class HostedModuleAuthorizationTests(Postgres postgres) : IClassFixture<Postgres>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task W4_a_hosted_modules_worker_runs_once_in_the_hosts_container()
    {
        var log = new HookLog();
        var probe = new ToyWorkerProbe();
        await using var host = await IdentityTestHost.StartOnDatabaseAsync(await postgres.CreateDatabaseAsync(), modules: [new FinanceModule(), HostedModuleTests.Hello(log, probe)]);

        var kernel = await probe.Ran.WaitAsync(TimeSpan.FromSeconds(10), Ct);

        Assert.NotNull(kernel);
        Assert.Same(host.App.Services.GetRequiredService<IKernel>(), kernel);
        Assert.Equal(1, probe.Runs);
    }

    [Fact]
    public async Task W6_a_module_route_needs_a_signed_in_caller_unless_it_opts_out()
    {
        var log = new HookLog();
        var toy = new ToyHostedModule("toy.hello", log)
        {
            Routes = routes =>
            {
                routes.MapGet("/toy/secret", () => "secret");
                routes.MapGet("/toy/open", () => "open").AllowAnonymous();
            },
        };
        await using var host = await IdentityTestHost.StartOnDatabaseAsync(await postgres.CreateDatabaseAsync(), modules: [new FinanceModule(), toy]);
        var token = (await host.SignInWebAsync(DevTenant.Admin, "openid setup.admin")).RequireAccessToken();

        using var anonymous = await host.GetAsync("/toy/secret", accessToken: null);
        using var open = await host.GetAsync("/toy/open", accessToken: null);
        using var signedIn = await host.GetAsync("/toy/secret", token);

        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        Assert.Null(anonymous.Headers.Location);
        Assert.Equal("open", await open.Content.ReadAsStringAsync(Ct));
        Assert.Equal(HttpStatusCode.OK, signedIn.StatusCode);
        Assert.Equal("secret", await signedIn.Content.ReadAsStringAsync(Ct));
    }
}
