using Microsoft.AspNetCore.Routing;
using NewDay.Contracts;
using NewDay.Kernel;

namespace NewDay.Host;

/// <summary>What is wrong between a module's routes and its declared endpoint contracts (spec docs/specs/generated-module-routes.md GR15–GR19).</summary>
public enum ModuleRouteProblemKind
{
    /// <summary>A hosted module mapped a route that carries no contract its module declared.</summary>
    Undeclared,

    /// <summary>A declared endpoint that no route carries.</summary>
    Unmapped,

    /// <summary>A route carries a contract whose method or path is not the route's.</summary>
    Mismatch,

    /// <summary>
    /// A route carries its module's declared contract that names an operation or a command, but was not mapped with
    /// <c>MapContract</c>, so nothing checks it (spec generated-module-routes GR29, mcp-parity decision 8).
    /// </summary>
    Unchecked,
}

/// <summary>One problem found by <see cref="ModuleRouteContracts.Problems"/>.</summary>
/// <param name="Kind">What is wrong.</param>
/// <param name="Module">The module that mapped the route or declared the endpoint.</param>
/// <param name="Method">The HTTP method, upper case.</param>
/// <param name="Path">The route template (for <see cref="ModuleRouteProblemKind.Unmapped"/>, the declared path).</param>
public sealed record ModuleRouteProblem(ModuleRouteProblemKind Kind, string Module, string Method, string Path);

/// <summary>
/// The drift check between the routes of a built host and the endpoint contracts its modules declare (spec
/// docs/specs/generated-module-routes.md section 4), so a route cannot be served without being in the generated contracts.
/// </summary>
public static class ModuleRouteContracts
{
    /// <summary>The problems between the routes mapped on <paramref name="routes"/> (after <c>MapNewDay</c>) and <paramref name="catalog"/>'s endpoints.</summary>
    /// <param name="routes">The built host.</param>
    /// <param name="catalog">The host's module catalog.</param>
    public static IReadOnlyList<ModuleRouteProblem> Problems(IEndpointRouteBuilder routes, ModuleCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(routes);
        ArgumentNullException.ThrowIfNull(catalog);
        var mapped = routes.DataSources
            .SelectMany(s => s.Endpoints)
            .OfType<RouteEndpoint>()
            .Select(e => new MappedRoute(
                Template(e.RoutePattern.RawText),
                [.. (e.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods ?? []).Select(m => m.ToUpperInvariant())],
                e.Metadata.GetMetadata<ModuleRouteMetadata>()?.Module,
                e.Metadata.GetMetadata<EndpointContract>(),
                e.Metadata.GetMetadata<ContractRouteMarker>() is not null))
            .ToArray();

        var problems = new List<ModuleRouteProblem>();
        foreach (var route in mapped)
        {
            IReadOnlyList<string> methods = route.Methods.Count > 0 ? route.Methods : ["*"];
            if (route.Contract is { } contract && !route.Serves(contract))
            {
                // The route carries a contract that says another method or path: what the OpenAPI describes is not served.
                var owner = route.Module ?? DeclaringModule(catalog, contract) ?? HostedModules.HostOwner;
                problems.AddRange(methods.Select(m => new ModuleRouteProblem(ModuleRouteProblemKind.Mismatch, owner, m, route.Template)));
                continue;
            }

            if (route.Module is { } module && (route.Contract is null || !Declares(catalog, module, route.Contract)))
            {
                problems.AddRange(methods.Select(m => new ModuleRouteProblem(ModuleRouteProblemKind.Undeclared, module, m, route.Template)));
            }
            else if (route.Module is { } owning && route.Contract is { } declared && (declared.Operation is not null || declared.Command is not null) && !route.Checked)
            {
                // Its module declared it with an operation or a command (mcp-parity decision 8), but it was mapped by hand:
                // nothing checks them (GR29).
                problems.AddRange(methods.Select(m => new ModuleRouteProblem(ModuleRouteProblemKind.Unchecked, owning, m, route.Template)));
            }
        }

        foreach (var (module, contract) in catalog.Endpoints)
        {
            if (!mapped.Any(r => r.Contract is { } carried && SameOperation(carried, contract) && r.Serves(contract)))
            {
                problems.Add(new ModuleRouteProblem(ModuleRouteProblemKind.Unmapped, module, contract.Method, contract.Path));
            }
        }

        return problems;
    }

    /// <summary>Throws <c>ContractGenerationException</c> naming every problem's kind, module, method and path, when there is any.</summary>
    /// <param name="routes">The built host.</param>
    /// <param name="catalog">The host's module catalog.</param>
    /// <exception cref="ContractGenerationException">A route and the declarations disagree.</exception>
    public static void Verify(IEndpointRouteBuilder routes, ModuleCatalog catalog)
    {
        var problems = Problems(routes, catalog);
        if (problems.Count > 0)
        {
            throw new ContractGenerationException([.. problems.Select(Describe)]);
        }
    }

    private static string Describe(ModuleRouteProblem problem) => problem.Kind switch
    {
        ModuleRouteProblemKind.Undeclared =>
            $"Undeclared: module '{problem.Module}' maps {problem.Method} {problem.Path} without declaring it; declare it with IModuleBuilder.Endpoint and map it with MapContract.",
        ModuleRouteProblemKind.Unchecked =>
            $"Unchecked: module '{problem.Module}' maps {problem.Method} {problem.Path}, whose declaration names a route operation or command, without MapContract, so nothing checks the operation or command; map it with MapContract.",
        ModuleRouteProblemKind.Unmapped =>
            $"Unmapped: module '{problem.Module}' declares {problem.Method} {problem.Path}, but no route serves it; map it with MapContract or remove the declaration.",
        _ =>
            $"Mismatch: module '{problem.Module}' maps {problem.Method} {problem.Path} with a contract of another method or path; map it with MapContract.",
    };

    private static bool Declares(ModuleCatalog catalog, string module, EndpointContract contract) =>
        catalog.Endpoints.Any(e => string.Equals(e.Module, module, StringComparison.Ordinal) && SameOperation(e.Contract, contract));

    private static string? DeclaringModule(ModuleCatalog catalog, EndpointContract contract) =>
        catalog.Endpoints.FirstOrDefault(e => SameOperation(e.Contract, contract))?.Module;

    /// <summary>
    /// True when two contracts declare the same endpoint: the same operation id, method, path and authorization, so a
    /// look-alike contract with the same operation id but another (or no) operation or command is not the declared one.
    /// </summary>
    private static bool SameOperation(EndpointContract a, EndpointContract b) => McpParity.SameEndpoint(a, b);

    /// <summary>A route template with a leading slash.</summary>
    private static string Template(string? raw) => raw is { Length: > 0 } text && text[0] == '/' ? text : "/" + raw;

    /// <summary>A mapped route: its template, upper-case methods (none: any), the module that mapped it, the contract it carries and whether MapContract mapped it.</summary>
    private sealed record MappedRoute(string Template, IReadOnlyList<string> Methods, string? Module, EndpointContract? Contract, bool Checked)
    {
        /// <summary>True when the route answers the contract's method at the contract's path (paths compared ignoring case, Q37).</summary>
        public bool Serves(EndpointContract contract) =>
            (Methods.Count == 0 || Methods.Contains(contract.Method, StringComparer.OrdinalIgnoreCase))
            && string.Equals(Template, contract.Path, StringComparison.OrdinalIgnoreCase);
    }
}
