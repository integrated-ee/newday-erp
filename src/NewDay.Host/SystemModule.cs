using System.Reflection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using NewDay.Contracts;
using NewDay.Host.Identity;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;

namespace NewDay.Host;

/// <summary>
/// The System and modules read (spec <c>docs/specs/system-modules.md</c>, #408): declares and serves
/// <c>GET /system/modules</c> (agent-readable, member operation <c>system.read</c>) and the Setup page view
/// <c>system.modules</c>. Country-neutral: everything it shows comes from the modules' own declarations
/// (<see cref="SystemOverview"/>).
/// </summary>
public sealed class SystemModule : IHostedModule
{
    /// <summary>The module's name.</summary>
    public const string ModuleName = "system";

    /// <summary>The route's path.</summary>
    public const string Path = "/system/modules";

    /// <summary>The route's operation id and MCP read tool name.</summary>
    public const string OperationId = "get_system_modules";

    /// <summary>The route operation: a member operation (spec system-modules §3).</summary>
    public const string Operation = MemberOperations.SystemRead;

    /// <summary>The id of the Setup page view.</summary>
    public const string ViewId = "system.modules";

    /// <summary>The Setup page view (spec system-modules §5): every member sees it, so it names no scope.</summary>
    internal const string View = """
        {
          "id": "system.modules",
          "version": 1,
          "kind": "page",
          "title": { "en": "System and modules", "et": "Süsteem ja moodulid" },
          "page": "system-modules",
          "section": { "id": "setup", "title": { "en": "Setup", "et": "Seadistus" }, "order": 90 },
          "navOrder": 120,
          "keywords": {
            "en": ["system", "modules", "version", "localization", "country pack", "extension point"],
            "et": ["süsteem", "moodulid", "versioon", "lokaliseering", "riigipakett", "laienduspunkt"]
          }
        }
        """;

    /// <summary><c>GET /system/modules</c> (spec system-modules §2).</summary>
    public static readonly EndpointContract Endpoint = new(
        "GET",
        Path,
        OperationId,
        "System and modules",
        "Shows the core's version, commit, kernel schema and contract version, the installed modules and localizations with their versions and the "
            + "extension points they provide, and for the caller's company its country, active localizations, country packs (applied against latest), "
            + "which extension points are provided or missing, and whether the company needs a second person.",
        null,
        typeof(SystemModulesResponse),
        "The core, the installed modules and extension points, and the company's localization.",
        [],
        [
            new EndpointRefusal(400, $"The company is not named in the {IdentityPaths.CompanyHeader} header ({AccessErrorCodes.CompanyRequired})."),
            new EndpointRefusal(401, $"Not signed in ({AccessErrorCodes.Unauthenticated})."),
            new EndpointRefusal(403, $"The caller has no membership ({AccessErrorCodes.NoMembership}) or no role in the company ({AccessErrorCodes.NotPermitted})."),
        ])
    {
        Operation = Operation,
        AgentReadable = true,
    };

    /// <inheritdoc />
    public string Name => ModuleName;

    /// <inheritdoc />
    public void Register(IModuleBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder
            .About(ModuleTexts.About(
                null,
                "System and modules",
                "Süsteem ja moodulid",
                "Shows the core version, the installed modules and localizations, and what each company's localization provides.",
                "Näitab tuuma versiooni, paigaldatud mooduleid ja lokaliseeringuid ning mida iga ettevõtte lokaliseering pakub."))
            .Endpoint(Endpoint)
            .View(View)
            // The kernel's rule-binding.set on the surfaces: Setup's Decision rules table changes a binding with it
            // (docs/specs/rule-bindings.md §4 and §6).
            .Surface<SetRuleBinding>();
    }

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, HostedModuleContext context)
    {
        // The answer reads the host's catalog, contract set and kernel; the module adds no services of its own.
    }

    /// <inheritdoc />
    public void MapRoutes(IEndpointRouteBuilder routes) => routes.MapContract(Endpoint, (Delegate)ReadAsync);

    /// <summary>
    /// The answer for the caller's company (the route operation <c>system.read</c> was checked before the handler ran):
    /// composed by <see cref="SystemOverview.Build(SystemCoreInfo, ModuleCatalog, CompanyCountryPacks?, IReadOnlyCollection{RuleBindingVersion}, bool)"/>
    /// from the catalog, what the company reader reads and the company's rule binding records.
    /// </summary>
    private static async Task<IResult> ReadAsync(HttpContext http)
    {
        var (caller, refusal) = await ContractEndpoints.ReadCallerAsync(http).ConfigureAwait(false);
        if (caller is null)
        {
            return refusal!;
        }

        var services = http.RequestServices;
        var catalog = services.GetRequiredService<ModuleCatalog>();
        var contracts = services.GetRequiredService<ContractSet>();
        CompanyCountryPacks? company = null;
        var bindings = new List<RuleBindingVersion>();
        var secondPersonRequired = true;
        if (await ContractEndpoints.ReadScopeOfAsync(http, caller).ConfigureAwait(false) is { } scope)
        {
            if (catalog.CompanyCountryPacks is { } reader)
            {
                company = await reader.ReadAsync(scope, http.RequestAborted).ConfigureAwait(false);
            }

            if (scope.Company.Value != Guid.Empty)
            {
                // Spec second-person-setting decision 9: required unless the company's record says otherwise.
                var setting = await scope.State.GetStateAsync(scope.Tenant, SecondPerson.Record(scope.Company), http.RequestAborted).ConfigureAwait(false);
                secondPersonRequired = SecondPerson.IsRequired(setting?.State as SecondPersonState);

                // The company's binding record of each decision rule (docs/specs/rule-bindings.md §6); none means built-in.
                foreach (var rule in catalog.DecisionRules)
                {
                    var row = await scope.State.GetStateAsync(scope.Tenant, RuleBindings.RecordOf(scope.Company, rule.Point.Code), http.RequestAborted).ConfigureAwait(false);
                    if (row is { State: RuleBindingState state })
                    {
                        bindings.Add(new RuleBindingVersion(state.Slot, state.Provider, row.Version));
                    }
                }
            }
        }

        var core = SystemOverview.Core(CoreVersion, KernelSchema.CurrentVersion, contracts.Version);
        var demoData = services.GetService<DemoDataAllowance>()?.Allowed ?? false;
        return Results.Json(SystemOverview.Build(core, catalog, company, bindings, demoData) with { SecondPersonRequired = secondPersonRequired }, ContractJson.Options);
    }

    /// <summary>The <c>NewDay.Kernel</c> assembly's informational version, e.g. <c>1.0.0+3f2a9c1</c>.</summary>
    private static string CoreVersion { get; } =
        typeof(ModuleCatalog).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            ?? typeof(ModuleCatalog).Assembly.GetName().Version?.ToString(3)
            ?? "0.0.0";
}
