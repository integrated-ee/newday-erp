using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using NewDay.Kernel;
using NewDay.Localization.EE;
using NewDay.Localization.EU;
using NewDay.Modules.Documents;
using NewDay.Modules.Finance;
using NewDay.Modules.Sales;

namespace NewDay.Host.Tests.ModuleHooks;

/// <summary>
/// docs/specs/platform-hooks-invites.md W8, W9 (#263): the documents module's routes, services and render worker
/// come through its own <see cref="IHostedModule"/>, not through code in the host. The approved documents host tests
/// (W11) prove they still work end to end; these prove where they come from. No Docker: the host is built against an
/// unreachable database and never started.
/// </summary>
public sealed class DocumentsHookTests
{
    private const string NoDatabase = "Host=127.0.0.1;Port=1;Database=none;Username=x;Password=y;Timeout=2";

    /// <summary>The documents module's routes, as method and normalized template.</summary>
    private static readonly (string Method, string Template)[] DocumentRoutes =
    [
        ("GET", "/documents/{}/{}"),
        ("POST", "/documents/{}/{}/preview"),
        ("GET", "/attachments/{}/content"),
    ];

    private static (WebApplicationBuilder Builder, WebApplication App) Build(IEnumerable<IModule> modules)
    {
        var builder = NewDayHost.CreateBuilder(
            ["--environment=Testing", $"--ConnectionStrings:{NewDayHost.DatabaseName}={NoDatabase}", $"--Storage:BlobRoot={Path.Combine(Path.GetTempPath(), "newday-hook-" + Guid.NewGuid().ToString("N"))}"],
            modules);
        var app = builder.Build();
        app.MapNewDay();
        return (builder, app);
    }

    private static IEnumerable<Type> HostedServiceTypes(WebApplicationBuilder builder) =>
        builder.Services
            .Where(d => d.ServiceType == typeof(IHostedService))
            .Select(d => d.ImplementationType ?? d.ImplementationInstance?.GetType())
            .OfType<Type>();

    [Fact]
    public void W8_the_documents_module_is_a_hosted_module() =>
        Assert.IsAssignableFrom<IHostedModule>(new DocumentsModule());

    [Fact]
    public async Task W8_the_documents_routes_are_mapped_by_the_documents_module()
    {
        var (_, app) = Build([new FinanceModule(), new SalesModule(), new DocumentsModule(), new EuLocalizationModule(), new EstonianLocalizationModule()]);
        await using var disposeApp = app;

        var endpoints = Endpoints.Of(app);

        foreach (var (method, template) in DocumentRoutes)
        {
            var route = endpoints.SingleOrDefault(e => e.Template == template && e.Methods.Split(',').Contains(method));
            Assert.True(route.Endpoint is not null, $"{method} {template} must be mapped; mapped: {string.Join(" | ", endpoints.Select(e => e.Methods + " " + e.Template))}");
            Assert.Equal("documents", route.Module);
        }
    }

    [Fact]
    public async Task W8_the_render_worker_is_registered_by_the_documents_module()
    {
        var (builder, app) = Build([new FinanceModule(), new SalesModule(), new DocumentsModule(), new EuLocalizationModule(), new EstonianLocalizationModule()]);
        await using var disposeApp = app;

        var fromDocuments = HostedServiceTypes(builder).Where(t => t.Assembly == typeof(DocumentsModule).Assembly).ToArray();
        var fromHost = HostedServiceTypes(builder).Where(t => t.Assembly == typeof(NewDayHost).Assembly && t.Name.Contains("Document", StringComparison.OrdinalIgnoreCase)).ToArray();

        Assert.True(fromDocuments.Length == 1, "Exactly one hosted service (the render worker) must come from the documents module; found: " + string.Join(", ", fromDocuments.Select(t => t.FullName)));
        Assert.Empty(fromHost);
        Assert.Contains(builder.Services, d => d.ServiceType == typeof(ContentStore));
    }

    [Fact]
    public async Task W9_without_the_documents_module_there_are_no_documents_routes_worker_or_content_store()
    {
        var (builder, app) = Build([new FinanceModule(), new SalesModule()]);
        await using var disposeApp = app;

        var endpoints = Endpoints.Of(app);

        Assert.DoesNotContain(endpoints, e => e.Template.StartsWith("/documents/", StringComparison.Ordinal) || e.Template.StartsWith("/attachments/", StringComparison.Ordinal));
        Assert.DoesNotContain(HostedServiceTypes(builder), t => t.Assembly == typeof(DocumentsModule).Assembly || t.Name.Contains("Document", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(builder.Services, d => d.ServiceType == typeof(ContentStore));
    }
}
