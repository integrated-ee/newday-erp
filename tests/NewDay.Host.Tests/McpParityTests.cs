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

namespace NewDay.Host.Tests;

/// <summary>
/// docs/specs/mcp-parity.md decisions 1 and 9, MP60–MP65 and MP100 (#578 increment 1): every REST route a built host
/// serves is a command route, a fixed tool route, a declared tool route mapped with <c>MapContract</c>, or an entry of
/// <see cref="McpParity.AllowList"/> with a reason; and every entry that should be mapped in a host matches a route
/// there. The shipped host runs in Testing on TestServer with no database (MP60–MP64); the identity host as the
/// identity tests start it, on PostgreSQL (MP65, needs Docker).
/// </summary>
public sealed class McpParityTests
{
    /// <summary>The spec's MP61 message.</summary>
    private const string NoCounterpartMessage =
        "no MCP counterpart; declare it AgentReadable or AgentWritable, or add it to McpParity.AllowList with a reason";

    /// <summary>The prefix of an interim entry's reason: a route a later increment of #578 turns into a tool.</summary>
    private const string InterimPrefix = "#578 increment";

    private static readonly McpParityHost[] Always = [McpParityHost.Always];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>
    /// Interim allow-list entries: none. Increment 2 turned decision 3's generic reads and decision 6's four routes
    /// into tools, increment 3 decision 5's three uploads, so the allow-list is decision 9's permanent list only.
    /// </summary>
    private static readonly (string Method, string Path)[] Interim = [];

    /// <summary>Decision 3's generic read routes (increment 2): tools of <see cref="ReadRoutes"/>, mapped with <c>MapRead</c>.</summary>
    private static readonly (string Method, string Path, string Tool)[] GenericReads =
    [
        ("GET", "/companies", "list_companies"),
        ("GET", "/queue", "get_queue"),
        ("GET", "/queries/{name}", "query"),
        ("GET", "/records/{entity}/{id}", "get_record"),
        ("GET", "/lookup/{entity}", "lookup"),
        ("GET", "/principals/{id}", "get_principal"),
        ("GET", "/history/{category}/{key}", "get_history"),
        ("GET", "/search", "search"), // docs/specs/global-search.md (#122)
        ("GET", "/approvals/{approvalId}", "get_approval"), // docs/specs/approval-review-card.md (#116)
    ];

    /// <summary>Decision 9's permanent entries that every host maps, by method and path.</summary>
    private static readonly (string Method, string Path)[] PermanentAlways =
    [
        ("GET", "/"),
        ("GET", "/openapi/v1.json"),
        ("GET", "/contracts/openapi.json"),
        ("GET", "/contracts"),
        ("GET", "/views"),
        ("GET", "/me/commands"),
        ("GET", "/inbox/{itemId}/content"),
    ];

    /// <summary>Decision 9's OAuth, sign-in and person-only routes that the identity host serves as route endpoints.</summary>
    private static readonly string[] PermanentIdentityPaths =
    [
        "/connect/authorize",
        "/connect/token",
        "/connect/endsession",
        "/.well-known/oauth-protected-resource",
        "/.well-known/oauth-protected-resource/{**resource}",
        "/account/sign-in",
        "/api/identity/me",
        "/api/identity/invitations/{invitationId}/link",
    ];

    /// <summary>Routes that have an MCP counterpart, so none may hide on the allow-list.</summary>
    private static readonly (string Method, string Path)[] WithCounterpart =
    [
        ("POST", "/commands/{name}"),
        ("POST", "/commands/{name}/simulate"),
        ("POST", "/simulate"),
        ("POST", "/plans"),
        ("POST", "/explain"),
        ("POST", "/reports/preview"),
        ("GET", "/vat/periods"),
        ("GET", "/vat/periods/{returnCode}/{periodStart}"),
        ("GET", "/reports/run/{code}"),
        ("GET", "/tax-returns/{returnCode}/first-period-change"),

        // Increment 2: the generic reads and decision 6's file and document routes.
        ("GET", "/companies"),
        ("GET", "/queue"),
        ("GET", "/queries/{name}"),
        ("GET", "/records/{entity}/{id}"),
        ("GET", "/lookup/{entity}"),
        ("GET", "/principals/{id}"),
        ("GET", "/history/{category}/{key}"),
        ("GET", "/search"),
        ("GET", "/approvals/{approvalId}"),
        ("GET", "/bank/payment-files/{fileId}"),
        ("GET", "/attachments/{id}/content"),
        ("POST", "/documents/{documentType}/{number}/preview"),
        ("GET", "/documents/{documentType}/{number}"),

        // Increment 3: the upload tools (decision 5); their interim entries are gone.
        ("POST", "/bank/statements"),
        ("POST", "/files"),
        ("POST", "/attachments/content"),
    ];

    /// <summary>The shipped modules plus <paramref name="extra"/>, in Testing on TestServer with no database.</summary>
    private static async Task<WebApplication> StartShippedAsync(params IModule[] extra)
    {
        var builder = NewDayHost.CreateBuilder(["--environment=Testing"], [.. global::NewDay.Server.Distribution.Modules(), .. extra]);
        builder.WebHost.UseTestServer();
        var app = builder.Build();
        app.MapNewDay();
        await app.StartAsync(Ct);
        return app;
    }

    internal static RouteEndpoint[] RoutesOf(WebApplication app)
    {
        IEndpointRouteBuilder routes = app;
        return [.. routes.DataSources.SelectMany(s => s.Endpoints).OfType<RouteEndpoint>()];
    }

    private static ContractSet ContractsOf(WebApplication app) => app.Services.GetRequiredService<ContractSet>();

    private static IReadOnlyList<McpParityProblem> Check(WebApplication app, IReadOnlyCollection<McpParityHost> hosts) =>
        McpParity.Check(RoutesOf(app), ContractsOf(app), hosts);

    private static string Describe(IEnumerable<McpParityProblem> problems) =>
        string.Join(Environment.NewLine, problems.Select(p => $"{p.Kind} {p.Method} {p.Path}: {p.Message}"));

    private static bool SamePath(string a, string b) =>
        string.Equals(a.TrimEnd('/'), b.TrimEnd('/'), StringComparison.OrdinalIgnoreCase);

    private static EndpointContract Report(bool agentReadable) =>
        new("GET", "/toy/report", "get_toy_report", "Toy report", "A toy report.", null, null, "The report.", [], [])
        {
            Operation = "toy.read",
            AgentReadable = agentReadable,
        };

    // ---- MP60 / MP100: the shipped host has no parity problem ----------------------------------------------------------

    [Fact]
    public async Task MP60_every_route_of_the_shipped_host_has_an_MCP_counterpart_or_an_allow_list_entry()
    {
        await using var app = await StartShippedAsync();

        var problems = Check(app, Always);

        Assert.True(problems.Count == 0, "The shipped host must have no parity problem:" + Environment.NewLine + Describe(problems));
    }

    [Fact]
    public async Task MP60_the_VAT_period_routes_are_declared_agent_readable_and_mapped_with_MapContract()
    {
        // Increment 1: the two VAT period routes become tools, so they need no allow-list entry.
        await using var app = await StartShippedAsync();
        var routes = RoutesOf(app);

        foreach (var (path, operationId) in new[] { ("/vat/periods", "list_tax_periods"), ("/vat/periods/{returnCode}/{periodStart}", "get_tax_period") })
        {
            var route = Assert.Single(routes, r => r.RoutePattern.RawText == path);
            var contract = route.Metadata.GetMetadata<EndpointContract>();
            Assert.True(contract is not null, $"GET {path} must carry its declaration.");
            Assert.Equal((operationId, "reporting.read", true), (contract.OperationId, contract.Operation, contract.AgentReadable));
            Assert.True(route.Metadata.GetMetadata<ContractRouteMarker>() is not null, $"GET {path} must be mapped with MapContract.");
        }
    }

    [Fact]
    public async Task MP60_the_generic_read_routes_are_mapped_with_MapRead_named_by_their_tools_and_carry_no_allow_list_entry()
    {
        // Increment 2: each generic read route is a ReadRoutes route, its route name the tool name (decision 3).
        await using var app = await StartShippedAsync();
        var routes = RoutesOf(app);

        Assert.Equal(GenericReads.Select(r => (r.Method, r.Path, r.Tool)).ToArray(), ReadRoutes.All.Select(r => (r.Method, r.Path, r.ToolName)).ToArray());
        foreach (var (method, path, tool) in GenericReads)
        {
            var route = Assert.Single(routes, r => r.RoutePattern.RawText == path && (r.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods.Contains(method) ?? false));
            Assert.Equal(tool, route.Metadata.GetMetadata<IEndpointNameMetadata>()?.EndpointName);
            Assert.DoesNotContain(McpParity.AllowList, e => e.Method == method && e.Path == path);
        }
    }

    [Theory]
    [InlineData("GET", "/bank/payment-files/{fileId}", "download_payment_file")]
    [InlineData("GET", "/attachments/{id}/content", "get_attachment_content")]
    [InlineData("POST", "/documents/{documentType}/{number}/preview", "preview_document")]
    [InlineData("GET", "/documents/{documentType}/{number}", "get_document_status")]
    public async Task MP60_the_four_file_and_document_routes_are_declared_agent_readable_and_mapped_with_MapContract(string method, string path, string operationId)
    {
        // Increment 2, decision 6: the routes become tools, so they need no allow-list entry.
        await using var app = await StartShippedAsync();

        var route = Assert.Single(RoutesOf(app), r => r.RoutePattern.RawText == path && (r.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods.Contains(method) ?? false));
        var contract = route.Metadata.GetMetadata<EndpointContract>();
        Assert.True(contract is not null, $"{method} {path} must carry its declaration.");
        Assert.Equal((operationId, true), (contract.OperationId, contract.AgentReadable));
        Assert.True(route.Metadata.GetMetadata<ContractRouteMarker>() is not null, $"{method} {path} must be mapped with MapContract.");
        Assert.DoesNotContain(McpParity.AllowList, e => e.Method == method && e.Path == path);
    }

    [Fact]
    public void Decision_9_no_entry_is_left_over_from_increment_2()
    {
        Assert.DoesNotContain(McpParity.AllowList, e => e.Reason.StartsWith("#578 increment 2", StringComparison.Ordinal));
        Assert.All(McpParity.AllowList.Where(e => e.Reason.StartsWith(InterimPrefix, StringComparison.Ordinal)), e => Assert.Contains((e.Method, e.Path), Interim));
    }

    [Fact]
    public void Decision_9_every_permanent_entry_is_on_the_allow_list()
    {
        var list = McpParity.AllowList;

        foreach (var (method, path) in PermanentAlways)
        {
            Assert.True(
                list.Any(e => e.Method == method && e.Path == path && e.MappedIn == McpParityHost.Always),
                $"{method} {path} must be on the allow-list, mapped Always.");
        }

        // Health checks: MapDefaultEndpoints maps them for every method.
        Assert.Contains(list, e => e.Path == "/health" && e.MappedIn == McpParityHost.Always);
        Assert.Contains(list, e => e.Path == "/alive" && e.MappedIn == McpParityHost.Always);

        // The MCP endpoint itself (the stateless transport maps POST; its template may end in a slash).
        Assert.Contains(list, e => e.Method == "POST" && SamePath(e.Path, "/mcp"));

        foreach (var path in PermanentIdentityPaths)
        {
            Assert.True(list.Any(e => e.Path == path && e.MappedIn == McpParityHost.IdentityHost), $"{path} must be on the allow-list, mapped in the identity host.");
        }

        Assert.Contains(list, e => e.Method == "POST" && e.Path == "/api/identity/invitations/{invitationId}/link");
        Assert.Contains(list, e => e.Path.StartsWith("/_fake-entra", StringComparison.Ordinal) && e.MappedIn == McpParityHost.Development);
    }

    [Fact]
    public void Decision_9_every_entry_has_a_reason_and_only_the_interim_routes_have_an_interim_reason()
    {
        var list = McpParity.AllowList;

        Assert.All(list, e => Assert.False(string.IsNullOrWhiteSpace(e.Reason), $"{e.Method} {e.Path} needs a reason."));
        Assert.All(list, e => Assert.Equal(e.Method.ToUpperInvariant(), e.Method));
        foreach (var (method, path) in Interim)
        {
            var entry = list.SingleOrDefault(e => e.Method == method && e.Path == path);
            Assert.True(entry is not null, $"{method} {path} is a tool only from a later increment; until then it is an interim entry.");
            Assert.StartsWith(InterimPrefix, entry.Reason, StringComparison.Ordinal);
        }

        Assert.All(
            list.Where(e => !Interim.Contains((e.Method, e.Path))),
            e => Assert.False(e.Reason.StartsWith(InterimPrefix, StringComparison.Ordinal), $"{e.Method} {e.Path} is permanent; its reason must not be an interim one."));
    }

    [Fact]
    public void Decision_9_no_route_with_an_MCP_counterpart_is_on_the_allow_list()
    {
        var list = McpParity.AllowList;

        foreach (var (method, path) in WithCounterpart)
        {
            Assert.DoesNotContain(list, e => e.Method == method && SamePath(e.Path, path));
        }
    }

    // ---- MP61: a declared route that is no tool and not allow-listed ---------------------------------------------------

    [Fact]
    public async Task MP61_a_MapContract_route_that_is_not_agent_readable_is_one_problem_with_the_spec_message()
    {
        var contract = Report(agentReadable: false);
        await using var app = await StartShippedAsync(new DriftModule("toy.report", [contract], routes => routes.MapContract(contract, () => Results.Text("report"))));

        var problems = Check(app, Always);

        var problem = Assert.Single(problems);
        Assert.Equal((McpParityProblemKind.NoCounterpart, "GET", "/toy/report"), (problem.Kind, problem.Method, problem.Path));
        Assert.Contains(NoCounterpartMessage, problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task MP61_the_same_route_declared_agent_readable_is_no_problem()
    {
        var contract = Report(agentReadable: true);
        await using var app = await StartShippedAsync(new DriftModule("toy.report", [contract], routes => routes.MapContract(contract, () => Results.Text("report"))));

        var problems = Check(app, Always);

        Assert.True(problems.Count == 0, Describe(problems));
    }

    [Fact]
    public async Task MP61_an_agent_writable_POST_and_a_command_authorized_read_mapped_with_MapContract_are_no_problem()
    {
        var write = new EndpointContract("POST", "/toy/report/{id}/approve", "post_toy_report_approval", "Approve", "Approves a toy report.", null, null, "Done.",
            [new EndpointParameter("id", typeof(string), "The id.")], [])
        {
            Operation = "toy.write",
            AgentWritable = true,
        };
        var read = new EndpointContract("GET", "/toy/report/{id}", "get_toy_report_by_command", "Report", "Reads one toy report.", null, null, "The report.",
            [new EndpointParameter("id", typeof(string), "The id.")], [])
        {
            Command = "customer.create",
            AgentReadable = true,
        };
        await using var app = await StartShippedAsync(new DriftModule("toy.report", [write, read], routes =>
        {
            routes.MapContract(write, (string id) => Results.Text(id));
            routes.MapContract(read, (string id) => Results.Text(id));
        }));

        var problems = Check(app, Always);

        Assert.True(problems.Count == 0, Describe(problems));
    }

    // ---- MP62: a route mapped by hand without a declaration ------------------------------------------------------------

    [Fact]
    public async Task MP62_a_route_mapped_with_MapGet_is_a_problem_named_by_its_template_and_the_drift_check_names_it_too()
    {
        await using var app = await StartShippedAsync(new DriftModule("toy.raw", [], routes => routes.MapGet("/toy/raw/{id}", (string id) => id)));

        var problems = Check(app, Always);

        var problem = Assert.Single(problems);
        Assert.Equal((McpParityProblemKind.NoCounterpart, "GET", "/toy/raw/{id}"), (problem.Kind, problem.Method, problem.Path));
        Assert.Contains(
            new ModuleRouteProblem(ModuleRouteProblemKind.Undeclared, "toy.raw", "GET", "/toy/raw/{id}"),
            ModuleRouteContracts.Problems(app, app.Services.GetRequiredService<ModuleCatalog>()));
    }

    [Fact]
    public async Task MP62_each_method_of_an_uncovered_route_is_a_problem_with_its_method_upper_case()
    {
        await using var app = await StartShippedAsync(new DriftModule("toy.raw", [], routes => routes.MapMethods("/toy/both", ["get", "post"], () => "hi")));

        var problems = Check(app, Always);

        Assert.Equal(
            [("GET", "/toy/both"), ("POST", "/toy/both")],
            problems.Select(p => (p.Method, p.Path)).Order().ToArray());
        Assert.All(problems, p => Assert.Equal(McpParityProblemKind.NoCounterpart, p.Kind));
    }

    // ---- MP63: a stale entry and an entry without a reason -------------------------------------------------------------

    [Fact]
    public async Task MP63_a_stale_entry_and_an_entry_without_a_reason_are_one_problem_each()
    {
        await using var app = await StartShippedAsync();
        var allowList = McpParity.AllowList
            .Where(e => !(e.Method == "GET" && e.Path == "/views"))
            .Append(new McpParityEntry("GET", "/views", McpParityHost.Always, ""))
            .Append(new McpParityEntry("GET", "/toy/gone", McpParityHost.Always, "A route that was removed."))
            .ToArray();

        var problems = McpParity.Check(RoutesOf(app), ContractsOf(app), allowList, Always);

        Assert.Equal(
            [(McpParityProblemKind.Stale, "GET", "/toy/gone"), (McpParityProblemKind.ReasonMissing, "GET", "/views")],
            problems.Select(p => (p.Kind, p.Method, p.Path)).OrderBy(p => p.Kind).ToArray());
    }

    [Fact]
    public async Task MP63_an_entry_is_stale_checked_only_in_the_hosts_where_it_is_mapped()
    {
        // GET /toy/gone mapped only in the identity host: checking a host without identity must not call it stale.
        await using var app = await StartShippedAsync();
        var allowList = McpParity.AllowList.Append(new McpParityEntry("GET", "/toy/identity-only", McpParityHost.IdentityHost, "Only with identity.")).ToArray();

        var withoutIdentity = McpParity.Check(RoutesOf(app), ContractsOf(app), allowList, Always);
        var asIfIdentity = McpParity.Check(RoutesOf(app), ContractsOf(app), allowList, [McpParityHost.Always, McpParityHost.IdentityHost]);

        Assert.DoesNotContain(withoutIdentity, p => p.Path == "/toy/identity-only");
        Assert.Contains(asIfIdentity, p => p.Kind == McpParityProblemKind.Stale && p.Method == "GET" && p.Path == "/toy/identity-only");
    }

    [Fact]
    public async Task MP63_an_allow_list_without_an_entry_a_route_needs_reports_that_route()
    {
        // The allow-list is what covers GET /views: take its entry away and the route has no counterpart.
        await using var app = await StartShippedAsync();
        var allowList = McpParity.AllowList.Where(e => !(e.Method == "GET" && e.Path == "/views")).ToArray();

        var problems = McpParity.Check(RoutesOf(app), ContractsOf(app), allowList, Always);

        var problem = Assert.Single(problems);
        Assert.Equal((McpParityProblemKind.NoCounterpart, "GET", "/views"), (problem.Kind, problem.Method, problem.Path));
    }

    // ---- MP64: a tool route mapped by hand -----------------------------------------------------------------------------

    [Fact]
    public async Task MP64_an_agent_readable_route_mapped_by_hand_is_unchecked()
    {
        // GR29's route: the right contract at the right path, but nothing checks its operation (GR30).
        var contract = new EndpointContract("GET", "/toy/unchecked", "get_toy_unchecked", "Toy", "A toy route.", null, null, "Mapped.", [], [])
        {
            Operation = "toy.read",
            AgentReadable = true,
        };
        await using var app = await StartShippedAsync(new DriftModule("toy.unchecked", [contract], routes => routes.MapGet("/toy/unchecked", () => "hi").WithMetadata(contract)));

        var problems = Check(app, Always);

        var problem = Assert.Single(problems);
        Assert.Equal((McpParityProblemKind.Unchecked, "GET", "/toy/unchecked"), (problem.Kind, problem.Method, problem.Path));
    }
}

/// <summary>
/// docs/specs/mcp-parity.md MP65 (#578 increment 1): the identity host, started as the identity tests start it (Testing,
/// its own PostgreSQL database, the dev service client's secret) with the shipped modules, has no parity problem when its
/// <c>IdentityHost</c> entries are checked too, and each of those entries matches a route there. Needs Docker.
/// </summary>
public sealed class McpParityIdentityHostTests(Postgres postgres) : IClassFixture<Postgres>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<WebApplication> StartIdentityHostAsync()
    {
        var database = await postgres.CreateDatabaseAsync();
        var builder = NewDayHost.CreateBuilder(
            [
                "--environment=Testing",
                $"--ConnectionStrings:{NewDayHost.DatabaseName}={database}",
                $"--Secrets:{DevTenant.ServiceClientSecretName}=test-only-service-client-secret-7c41e2",
            ],
            global::NewDay.Server.Distribution.Modules());
        builder.WebHost.UseTestServer();
        var app = builder.Build();
        app.MapNewDay();
        await app.StartAsync(Ct);
        return app;
    }

    [Fact]
    public async Task MP65_the_identity_host_has_no_parity_problem_with_its_identity_entries_checked()
    {
        await using var app = await StartIdentityHostAsync();

        var problems = McpParity.Check(McpParityTests.RoutesOf(app), app.Services.GetRequiredService<ContractSet>(), [McpParityHost.Always, McpParityHost.IdentityHost]);

        Assert.True(problems.Count == 0, "The identity host must have no parity problem:" + Environment.NewLine + string.Join(Environment.NewLine, problems.Select(p => $"{p.Kind} {p.Method} {p.Path}: {p.Message}")));
    }

    [Fact]
    public async Task MP65_every_identity_host_entry_matches_a_route_of_the_identity_host()
    {
        // Independent of Check: an entry for a route the identity host does not serve would hide nothing and rot.
        await using var app = await StartIdentityHostAsync();
        var served = McpParityTests.RoutesOf(app)
            .SelectMany(r => (r.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? []).Select(m => (Method: m.ToUpperInvariant(), Path: r.RoutePattern.RawText ?? "")))
            .ToHashSet();
        var entries = McpParity.AllowList.Where(e => e.MappedIn == McpParityHost.IdentityHost).ToArray();

        Assert.Contains(entries, e => e.Path == "/connect/token");
        Assert.All(entries, e => Assert.True(served.Contains((e.Method, e.Path)), $"{e.Method} {e.Path} is an IdentityHost entry, so the identity host must serve it."));
    }
}
