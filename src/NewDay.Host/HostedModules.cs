using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using NewDay.Host.Identity;
using NewDay.Kernel;

namespace NewDay.Host;

/// <summary>
/// A module's server edge (#263, spec <c>docs/specs/platform-hooks-invites.md</c> section 1): the services,
/// hosted workers and HTTP routes it brings, so the host never references a business module. The host calls
/// it for every installed module that implements it: <see cref="AddServices"/> from
/// <see cref="NewDayHost.CreateBuilder"/> after the host's own services, <see cref="MapRoutes"/> from
/// <see cref="NewDayHost.MapNewDay"/> after the host's own routes, each once and in module order.
/// </summary>
public interface IHostedModule : IModule
{
    /// <summary>Adds the module's services, hosted workers and scheduled inputs.</summary>
    /// <param name="services">The host's service collection; the host's own services are already registered.</param>
    /// <param name="context">The host's configuration, environment and installed modules.</param>
    void AddServices(IServiceCollection services, HostedModuleContext context);

    /// <summary>
    /// Maps the module's HTTP routes. The host maps them into a group that tags each endpoint with
    /// <see cref="ModuleRouteMetadata"/> and requires an authenticated caller unless a route opts out with
    /// <c>AllowAnonymous()</c>.
    /// </summary>
    /// <param name="routes">Where to map the routes.</param>
    void MapRoutes(IEndpointRouteBuilder routes);
}

/// <summary>What a hosted module learns about the host it runs in.</summary>
/// <param name="Configuration">The host's configuration.</param>
/// <param name="Environment">The host's environment.</param>
/// <param name="Modules">The installed modules, in order: the caller's list plus the modules the host adds (identity).</param>
/// <param name="HasDatabase">True when <c>ConnectionStrings:newday</c> is set.</param>
public sealed record HostedModuleContext(IConfiguration Configuration, IHostEnvironment Environment, IReadOnlyList<IModule> Modules, bool HasDatabase);

/// <summary>Endpoint metadata: the module that mapped the route (<see cref="IHostedModule.MapRoutes"/>).</summary>
/// <param name="Module">The module's name.</param>
public sealed record ModuleRouteMetadata(string Module);

/// <summary>The host's side of <see cref="IHostedModule"/>: calls the hooks in module order and guards the routes.</summary>
internal static partial class HostedModules
{
    /// <summary>The owner named for one of the host's own routes in a duplicate-route refusal.</summary>
    internal const string HostOwner = "host";

    /// <summary>Calls <see cref="IHostedModule.AddServices"/> of every installed hosted module, once each, in order.</summary>
    internal static void AddServices(WebApplicationBuilder builder, IReadOnlyList<IModule> installed, bool hasDatabase)
    {
        var hosted = installed.OfType<IHostedModule>().ToArray();
        builder.Services.AddSingleton(new Installed(hosted));
        var context = new HostedModuleContext(builder.Configuration, builder.Environment, installed, hasDatabase);
        foreach (var module in hosted)
        {
            module.AddServices(builder.Services, context);
        }
    }

    /// <summary>
    /// Calls <see cref="IHostedModule.MapRoutes"/> of every hosted module, once each, in order, each into its own group
    /// that tags the routes with the module and requires a signed-in caller; then refuses two routes with the same
    /// method and template (parameter names ignored) when a module owns either of them.
    /// </summary>
    /// <exception cref="InvalidOperationException">Two routes collide.</exception>
    internal static void MapRoutes(WebApplication app)
    {
        foreach (var module in app.Services.GetService<Installed>()?.Modules ?? [])
        {
            var group = app.MapGroup("").WithMetadata(new ModuleRouteMetadata(module.Name));
            group.RequireNewDayAuthentication(app);
            module.MapRoutes(group);
        }

        RefuseDuplicateRoutes(app);
    }

    private static void RefuseDuplicateRoutes(IEndpointRouteBuilder app)
    {
        var routes = app.DataSources
            .SelectMany(s => s.Endpoints)
            .OfType<RouteEndpoint>()
            .Select(e => (
                Template: Normalize(e.RoutePattern.RawText ?? ""),
                Raw: e.RoutePattern.RawText ?? "",
                Methods: e.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods,
                Owner: e.Metadata.GetMetadata<ModuleRouteMetadata>()?.Module))
            .ToArray();
        for (var i = 0; i < routes.Length; i++)
        {
            for (var j = i + 1; j < routes.Length; j++)
            {
                var (a, b) = (routes[i], routes[j]);
                if ((a.Owner is null && b.Owner is null) || a.Template != b.Template || !Overlap(a.Methods, b.Methods))
                {
                    continue;
                }

                var method = a.Methods is { Count: > 0 } ? string.Join(",", b.Methods is { Count: > 0 } ? a.Methods.Intersect(b.Methods, StringComparer.OrdinalIgnoreCase) : a.Methods) : "*";
                throw new InvalidOperationException(
                    $"Two routes answer {method} {a.Template}: '{a.Raw}' of {a.Owner ?? HostOwner} and '{b.Raw}' of {b.Owner ?? HostOwner}. " +
                    "A module may not map a route the host or another module maps; change one of the templates.");
            }
        }
    }

    /// <summary>True when two method lists share a method; no list (any method) overlaps everything.</summary>
    private static bool Overlap(IReadOnlyList<string>? a, IReadOnlyList<string>? b) =>
        a is not { Count: > 0 } || b is not { Count: > 0 } || a.Intersect(b, StringComparer.OrdinalIgnoreCase).Any();

    /// <summary>A template with a leading slash, lower-cased, every parameter written <c>{}</c>: <c>/toy/{id}</c> → <c>/toy/{}</c>.</summary>
    private static string Normalize(string template)
    {
        var path = Parameter().Replace(template, "{}").ToLowerInvariant();
        return "/" + path.Trim('/');
    }

    [GeneratedRegex(@"\{[^}]*\}", RegexOptions.CultureInvariant)]
    private static partial Regex Parameter();

    /// <summary>The installed hosted modules, in module order, for <see cref="MapRoutes"/>.</summary>
    /// <param name="Modules">The modules.</param>
    internal sealed record Installed(IReadOnlyList<IHostedModule> Modules);
}
