using System.Net;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using NewDay.Contracts;
using NewDay.Host.Identity;
using NewDay.Host.Tests.Identity;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Localization.EE;
using NewDay.Localization.EU;
using static NewDay.Host.Tests.Identity.ReadSurface;

namespace NewDay.Host.Tests;

/// <summary>
/// docs/specs/system-modules.md SM28–SM33 (#408): <c>GET /system/modules</c> on the shipped distribution with identity
/// and the PostgreSQL kernel. The real case (the demo company on EE v11 with the EU plan), a German company with no
/// localization, the pack update preview (simulate writes nothing, execute records what simulate showed), who may read,
/// the MCP read tool and determinism. Each test has its own database. Needs Docker.
/// </summary>
public sealed class SystemModulesHostTests(Postgres postgres) : IClassFixture<Postgres>
{
    private const string Path = "/system/modules";

    private const string AdminWebScopes = "openid customer.write sales.post setup.admin identity.admin";

    /// <summary>The shipped decision rules (planning-extensions X1, #549): always provided, by the built-in rule. Declared before
    /// <see cref="ShippedPoints"/>, which spreads it (static initializers run in text order).</summary>
    private static readonly string[] DecisionRulePoints =
        ["planning.demand-order", "planning.supply-order", "planning.sourcing-choice", "planning.lot-size", "planning.cut-candidate-order", "planning.draft-order-join", "projects.invoice-line-text", "sales.price", "purchase.price", "bank.entry-proposal", "manufacturing.reserve-material", "finance.due-date", "numbering.series", "reporting.annual-report-line", "follow-up.signals"]; // sales-assistant (#582); #508; price-rules PR1 (#549); bank-entry-rules BER1 (#549); reservation-due-date-numbering-rules RDN1 (#549); planning C1 (#610, PX109); the annual report (#89, docs/specs/annual-report.md)

    /// <summary>
    /// The extension points the shipped modules declare: the eight of spec §4 and the four planning decision rules of
    /// planning-extensions X1 (#549).
    /// </summary>
    private static readonly string[] ShippedPoints =
    [
        "finance.setup-pack", "finance.public-holidays", "finance.exchange-rates", "tax-returns.vat-return",
        "tax-returns.filing-channel", "payments.reference", "bank.file-format", "e-invoicing.format",
        .. DecisionRulePoints,
    ];

    private static TenantId Tenant => new(DevTenant.TenantId);

    /// <summary>The shipped host; with <paramref name="demo"/> the demo company as the dev seed leaves it: EE pack (v11) and the EU plan applied.</summary>
    private async Task<IdentityTestHost> StartAsync(bool demo = true)
    {
        var host = await IdentityTestHost.StartOnDatabaseAsync(await postgres.CreateDatabaseAsync(), modules: [.. global::NewDay.Server.Distribution.Modules()]);
        try
        {
            if (demo)
            {
                var kernel = KernelOf(host);
                await GivenAsync(kernel, Demo, EstonianDemoCompany.Plan(Tenant, Demo, 2026));
                await GivenAsAdminAsync(kernel, Demo, EstonianDemoCompany.EuPackPlan(Tenant, Demo));
            }

            return host;
        }
        catch
        {
            await host.DisposeAsync();
            throw;
        }
    }

    /// <summary>As the dev seed runs the EU plan: admin@dev with <c>setup.admin</c> and a reason (its schedule runs as the person who saved it).</summary>
    private static async Task GivenAsAdminAsync(PostgresKernel kernel, Guid company, CommandPlan plan)
    {
        var admin = Seed(company) with
        {
            Actor = new Actor(DevTenant.AdminPersonId.ToString("D"), ActorKind.Person),
            Provenance = new Provenance("Test seed of the demo company."),
            Scopes = [NewDayScopes.SetupAdmin],
        };
        var result = await kernel.ExecuteAsync(admin, plan, Ct);
        Assert.True(result.Committed && result.Succeeded, "Test setup must commit; got " + KernelJson.Canonical(result.Errors));
    }

    /// <summary>admin@dev creates a company of <paramref name="country"/> over REST (no pack applied).</summary>
    private static async Task<string> CreateCompanyAsync(IdentityTestHost host, string adminToken, string country, string name)
    {
        var companyId = Guid.NewGuid();
        _ = await PostCommandAsync(host, adminToken, "company.create", new JsonObject
        {
            ["commandId"] = Guid.NewGuid(),
            ["companyId"] = companyId,
            ["name"] = name,
            ["registrationNo"] = "HRB 12345",
            ["baseCurrency"] = "EUR",
            ["country"] = country,
            ["fiscalYearStart"] = "2026-01-01",
            ["baseCurrencyDecimals"] = 2,
        });
        return companyId.ToString("D");
    }

    private static async Task<JsonObject> ReadAsync(IdentityTestHost host, string token, string company) =>
        Obj(await OkAsync(host, Path, token, company));

    private static async Task<(HttpStatusCode Status, string Body)> PostAsync(IdentityTestHost host, string path, JsonObject body, string token, string company)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json") };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.TryAddWithoutValidation(IdentityPaths.CompanyHeader, company);
        using var response = await host.Client.SendAsync(request, Ct);
        return (response.StatusCode, await response.Content.ReadAsStringAsync(Ct));
    }

    private static JsonObject Pack(JsonObject answer, string code) => Find(Obj(answer["company"])["packs"], "code", code);

    private static JsonObject Point(JsonObject answer, string code) => Find(Obj(answer["company"])["extensionPoints"], "point", code);

    private static string?[] Providers(JsonObject point) => Column(point["providers"], "module");

    private static string? ProviderTitle(JsonObject point, string module) => Str(Find(point["providers"], "module", module)["title"]?["en"]);

    private static int? Int(JsonNode? node) => node is JsonValue v && v.TryGetValue<int>(out var i) ? i : null;

    private static bool Bool(JsonNode? node) => Assert.IsAssignableFrom<JsonValue>(node).GetValue<bool>();

    private static void AssertPack(JsonObject pack, int? applied, int? latest, bool update, bool forCountry)
    {
        var what = pack.ToJsonString();
        Assert.True(applied == Int(pack["appliedVersion"]), $"appliedVersion {(applied is { } a ? a.ToString(System.Globalization.CultureInfo.InvariantCulture) : "null")} expected: {what}");
        Assert.True(latest == Int(pack["latestVersion"]), $"latestVersion {(latest is { } l ? l.ToString(System.Globalization.CultureInfo.InvariantCulture) : "null")} expected: {what}");
        Assert.True(update == Bool(pack["updateAvailable"]), $"updateAvailable {update} expected: {what}");
        Assert.True(forCountry == Bool(pack["forCountry"]), $"forCountry {forCountry} expected: {what}");
    }

    private static string[] StringsOf(JsonNode? array) => [.. Arr(array).Select(n => Str(n) ?? throw new InvalidOperationException("Expected text, got " + n?.ToJsonString()))];

    // ---- SM28: the real case ---------------------------------------------------------------------------------------------

    [Fact]
    public async Task SM28_the_demo_company_on_EE_11_with_the_EU_plan_shows_its_versions_localizations_and_who_provides_what()
    {
        await using var host = await StartAsync();
        var accountant = (await host.SignInWebAsync(DevTenant.Accountant, AccountantScopes)).RequireAccessToken();

        var answer = await ReadAsync(host, accountant, DemoId);

        // Core: split from the NewDay.Kernel assembly's informational version; the schema and the served contract version.
        var informational = typeof(ModuleCatalog).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion;
        var plus = informational.IndexOf('+', StringComparison.Ordinal);
        var core = Obj(answer["core"]);
        Assert.Equal(plus < 0 ? informational : informational[..plus], Str(core["version"]));
        Assert.Equal(plus < 0 || plus == informational.Length - 1 ? null : informational[(plus + 1)..], Str(core["commit"]));
        Assert.Equal(KernelSchema.CurrentVersion, Int(core["kernelSchemaVersion"]));
        using (var openApi = await GetAsync(host, ContractEndpoints.OpenApiPath, token: null))
        {
            var served = JsonNode.Parse(await openApi.Content.ReadAsStringAsync(Ct));
            Assert.Equal(Str(served?["info"]?["version"]), Str(core["contractVersion"]));
            Assert.False(string.IsNullOrWhiteSpace(Str(core["contractVersion"])), "The contract version is the served info.version.");
        }

        // Modules: the catalog's, in order, the system module among them.
        var catalog = ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules());
        Assert.Equal(catalog.Modules.ToArray(), Column(answer["modules"], "code"));
        Assert.Contains("system", Column(answer["modules"], "code"));
        var ee = Find(answer["modules"], "code", "localization.ee");
        Assert.Equal("localization", Str(ee["kind"]));
        Assert.Equal(["EE"], StringsOf(ee["countryPacks"]));
        Assert.Equal("module", Str(Find(answer["modules"], "code", "finance")["kind"]));

        // Company: Estonia, both localizations active (EU through the EE pack's dependency and its own plan), packs current.
        var company = Obj(answer["company"]);
        Assert.Equal("EE", Str(company["country"]));
        Assert.Equal(["localization.eu", "localization.ee"], StringsOf(company["localizations"]));
        Assert.Equal(["EU", "EE"], Column(company["packs"], "code"));
        AssertPack(Pack(answer, "EU"), applied: EuLocalizationModule.PackVersion, latest: EuLocalizationModule.PackVersion, update: false, forCountry: false);
        AssertPack(Pack(answer, "EE"), applied: EstonianSetup.Version, latest: EstonianSetup.Version, update: false, forCountry: true);
        Assert.Equal(22, Int(Pack(answer, "EE")["appliedVersion"])); // 17: manufacturing M1 (#150), 18: manufacturing M2 (#151), 19: year-end 2990 (#71), 20: press 5 % from 2022-08-01 (#499), 21: planning series PLN (#492), 22: products VAT (#599)
        Assert.Equal("localization.ee", Str(Pack(answer, "EE")["module"]));

        // The KMD is Estonia's, not the core's; e-invoice formats from both localizations, in module order.
        var vat = Point(answer, "tax-returns.vat-return");
        Assert.Equal("provided", Str(vat["status"]));
        Assert.Equal(["localization.ee"], Providers(vat));
        Assert.Contains("KMD", ProviderTitle(vat, "localization.ee"), StringComparison.Ordinal);
        var einvoice = Point(answer, "e-invoicing.format");
        Assert.Equal(["localization.eu", "localization.ee"], Providers(einvoice));
        Assert.Contains("Peppol", ProviderTitle(einvoice, "localization.eu"), StringComparison.Ordinal);
        Assert.Contains("e-arve", ProviderTitle(einvoice, "localization.ee"), StringComparison.Ordinal);
        Assert.Equal(ShippedPoints.Order(StringComparer.Ordinal), Column(company["extensionPoints"], "point").Order(StringComparer.Ordinal));
    }

    // ---- SM29: a German company ------------------------------------------------------------------------------------------

    [Fact]
    public async Task SM29_a_German_company_has_no_pack_no_localization_and_no_VAT_return_provider()
    {
        await using var host = await StartAsync(demo: false);
        var admin = (await host.SignInWebAsync(DevTenant.Admin, AdminWebScopes)).RequireAccessToken();
        var german = await CreateCompanyAsync(host, admin, "DE", "Muster GmbH");

        var answer = await ReadAsync(host, admin, german);

        var company = Obj(answer["company"]);
        Assert.Equal("DE", Str(company["country"]));
        Assert.Empty(Arr(company["packs"]));
        Assert.Empty(Arr(company["localizations"]));
        var vat = Point(answer, "tax-returns.vat-return");
        Assert.Equal("missing", Str(vat["status"]));
        Assert.Empty(Arr(vat["providers"]));
        Assert.Equal(ShippedPoints.Order(StringComparer.Ordinal), Column(company["extensionPoints"], "point").Order(StringComparer.Ordinal));
        Assert.All(Arr(company["extensionPoints"]), p =>
        {
            // A decision rule's point is always provided, because its built-in rule counts (rule-bindings §5); the
            // country points have no provider.
            var rule = DecisionRulePoints.Contains(Str(Obj(p)["point"]));
            Assert.Equal(rule ? "provided" : "missing", Str(Obj(p)["status"]));
            // price-rules PR1 (#549): purchase.price lists Planning's named provider planning.sourcing-price.
            if (Str(Obj(p)["point"]) == "purchase.price")
            {
                Assert.Equal(["planning"], Providers(Obj(p)));
            }
            // reservation-due-date-numbering-rules RDN1 (#549): manufacturing.reserve-material lists Manufacturing's named
            // provider manufacturing.reserve-none.
            else if (Str(Obj(p)["point"]) == "manufacturing.reserve-material")
            {
                Assert.Equal(["manufacturing"], Providers(Obj(p)));
            }
            else
            {
                Assert.Empty(Arr(Obj(p)["providers"]));
            }
        });

        // The installed modules do not change with the company: the German company sees Localization EE installed.
        Assert.Contains("localization.ee", Column(answer["modules"], "code"));
    }

    // ---- SM30: the update preview ----------------------------------------------------------------------------------------

    [Fact]
    public async Task SM30_simulating_the_pack_writes_nothing_and_executing_it_records_the_version_the_simulation_showed()
    {
        await using var host = await StartAsync(demo: false);
        var admin = (await host.SignInWebAsync(DevTenant.Admin, AdminWebScopes)).RequireAccessToken();
        var estonian = await CreateCompanyAsync(host, admin, "EE", "Uus OÜ");

        var first = await ReadAsync(host, admin, estonian);
        AssertPack(Pack(first, "EE"), applied: null, latest: EstonianSetup.Version, update: true, forCountry: true);
        Assert.Equal(22, Int(Pack(first, "EE")["latestVersion"])); // 17: manufacturing M1 (#150), 18: manufacturing M2 (#151), 19: year-end 2990 (#71), 20: press 5 % from 2022-08-01 (#499), 21: planning series PLN (#492), 22: products VAT (#599)
        AssertPack(Pack(first, "EU"), applied: null, latest: EuLocalizationModule.PackVersion, update: true, forCountry: false);
        Assert.Empty(Arr(Obj(first["company"])["localizations"]));
        Assert.Equal("missing", Str(Point(first, "tax-returns.vat-return")["status"]));

        var commandId = Guid.NewGuid();
        var payload = new JsonObject { ["commandId"] = commandId, ["packCode"] = EstonianLocalizationModule.PackCode };
        var (status, body) = await PostAsync(host, "/commands/countrypack.apply/simulate", payload.DeepClone().AsObject(), admin, estonian);
        Assert.True(status == HttpStatusCode.OK, $"The simulation must answer 200; got {(int)status}: {body}");
        var simulated = JsonSerializer.Deserialize<CommandResult>(body, ContractJson.Options) ?? throw new InvalidOperationException("JSON null body.");
        Assert.False(simulated.Committed, "A simulation commits nothing.");
        Assert.True(simulated.Succeeded, "The simulation succeeds: " + body);
        var applied = simulated.Steps[0].Events[0];
        Assert.Equal("countrypack.applied", applied.Type);
        var simulatedVersion = applied.Data.GetProperty("version").GetInt32();
        Assert.Equal(EstonianSetup.Version, simulatedVersion);
        Assert.True(simulated.Steps.Count > 1, "The pack's setup steps follow (what it adds): " + body);

        var afterSimulation = await ReadAsync(host, admin, estonian);
        Assert.True(JsonNode.DeepEquals(first, afterSimulation), $"Simulate writes nothing: the read must not change.\nBefore: {first.ToJsonString()}\nAfter:  {afterSimulation.ToJsonString()}");

        var executed = await PostCommandAsync(host, admin, "countrypack.apply", payload.DeepClone().AsObject(), estonian);
        Assert.Equal(commandId, executed.Steps[0].CommandId);
        Assert.Equal(simulatedVersion, executed.Steps[0].Events[0].Data.GetProperty("version").GetInt32());

        var after = await ReadAsync(host, admin, estonian);
        AssertPack(Pack(after, "EE"), applied: simulatedVersion, latest: EstonianSetup.Version, update: false, forCountry: true);
        Assert.Contains("localization.ee", StringsOf(Obj(after["company"])["localizations"]));
        var vat = Point(after, "tax-returns.vat-return");
        Assert.Equal("provided", Str(vat["status"]));
        Assert.Equal(["localization.ee"], Providers(vat));
    }

    // ---- SM31: who may read ----------------------------------------------------------------------------------------------

    [Fact]
    public async Task SM31_every_member_may_read_but_only_setup_admin_may_apply_the_pack()
    {
        await using var host = await StartAsync();
        var accountant = (await host.SignInWebAsync(DevTenant.Accountant, AccountantScopes)).RequireAccessToken();

        _ = await ReadAsync(host, accountant, DemoId);
        var commands = StringsOf(Obj(await OkAsync(host, ReadPaths.MyCommands, accountant, DemoId))["commands"]);
        Assert.Contains(SystemModule.Operation, commands);
        Assert.DoesNotContain("countrypack.apply", commands);

        var (status, body) = await PostAsync(
            host, "/commands/countrypack.apply", Because(new JsonObject { ["commandId"] = Guid.NewGuid(), ["packCode"] = "EE" }), accountant, DemoId);
        Assert.True(status == HttpStatusCode.Forbidden, $"countrypack.apply must be refused 403; got {(int)status}: {body}");
        var refusal = Assert.Single(JsonSerializer.Deserialize<ErrorResponse>(body, ContractJson.Options)!.Errors);
        Assert.Equal((AccessErrorCodes.MissingScope, NewDayScopes.SetupAdmin), (refusal.Code, refusal.Rule));
    }

    [Fact]
    public async Task SM31_a_company_where_the_caller_has_no_role_is_refused_and_lists_no_system_read()
    {
        await using var host = await StartAsync();
        var accountant = (await host.SignInWebAsync(DevTenant.Accountant, AccountantScopes)).RequireAccessToken();
        var other = new Guid("0d000000-0000-4000-8000-0000000408c2").ToString("D");

        var refused = await RefusedAsync(host, Path, accountant, other, HttpStatusCode.Forbidden);
        // ADR 0031: a member of the tenant without a role in the company is not permitted, rule company-member.
        Assert.Equal((AccessErrorCodes.NotPermitted, "company-member"), (refused.Code, refused.Rule));
        var commands = StringsOf(Obj(await OkAsync(host, ReadPaths.MyCommands, accountant, other))["commands"]);
        Assert.DoesNotContain(SystemModule.Operation, commands);
    }

    [Fact]
    public async Task SM31_without_a_token_is_401_and_without_a_company_is_400()
    {
        await using var host = await StartAsync();
        var admin = (await host.SignInWebAsync(DevTenant.Admin, AdminWebScopes)).RequireAccessToken();

        using (var anonymous = await GetAsync(host, Path, token: null, company: DemoId))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        }

        // admin@dev's role is tenant-wide, so no company can be assumed for her.
        var noCompany = await RefusedAsync(host, Path, admin, company: null, HttpStatusCode.BadRequest);
        Assert.Equal(AccessErrorCodes.CompanyRequired, noCompany.Code);

        // Sanity: the same token with the company reads (the refusals above are about the token and the header only).
        _ = await ReadAsync(host, admin, DemoId);
    }

    // ---- SM32: the MCP read tool -----------------------------------------------------------------------------------------

    [Fact]
    public async Task SM32_the_agent_lists_get_system_modules_as_read_only_and_it_answers_what_the_route_answers()
    {
        await using var host = await StartAsync();
        var accountant = (await host.SignInWebAsync(DevTenant.Accountant, AccountantScopes)).RequireAccessToken();
        await using var mcp = await ConnectAgentAsync(host, AccountantScopes);

        var tools = (await mcp.ListToolsAsync(new ListToolsRequestParams(), Ct)).Tools;
        var tool = Assert.Single(tools, t => t.Name == SystemModule.OperationId);
        Assert.True(tool.Annotations?.ReadOnlyHint, "get_system_modules only reads.");

        var rest = await ReadAsync(host, accountant, DemoId);
        var result = await mcp.CallToolAsync(SystemModule.OperationId, new Dictionary<string, object?>(StringComparer.Ordinal), null, null, Ct);
        var text = string.Join(Environment.NewLine, result.Content.OfType<TextContentBlock>().Select(b => b.Text));
        Assert.False(result.IsError == true, "get_system_modules must answer; got " + text);
        var structured = JsonSerializer.SerializeToNode(result.StructuredContent);
        Assert.True(JsonNode.DeepEquals(rest, structured), $"The tool must answer what the route answers.\nREST: {rest.ToJsonString()}\nMCP:  {structured?.ToJsonString()}");
        Assert.Equal("EE", Str(structured?["company"]?["country"]));
    }

    private static async Task<McpClient> ConnectAgentAsync(IdentityTestHost host, string scopes, string? company = null)
    {
        var token = (await host.SignInMcpAsync(DevTenant.Accountant, scopes)).RequireAccessToken();
        var http = host.App.GetTestClient();
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (company is not null)
        {
            http.DefaultRequestHeaders.TryAddWithoutValidation(IdentityPaths.CompanyHeader, company);
        }

        var transport = new HttpClientTransport(
            new HttpClientTransportOptions
            {
                Endpoint = new Uri(http.BaseAddress!, ContractEndpoints.McpPath),
                TransportMode = HttpTransportMode.StreamableHttp,
            },
            http,
            NullLoggerFactory.Instance,
            ownsHttpClient: true);
        try
        {
            return await McpClient.CreateAsync(transport, McpTestOptions.Client(), null, Ct);
        }
        catch
        {
            await transport.DisposeAsync();
            throw;
        }
    }

    // ---- SM31 (review): a member needs no scope; an agent outside its owner's companies is refused ------------------------

    [Fact]
    public async Task SM31_a_token_with_no_scope_but_a_role_in_the_company_reads_the_page()
    {
        await using var host = await StartAsync();
        var bare = await host.SignInWebAsync(DevTenant.Accountant, "openid");
        Assert.DoesNotContain(bare.Scopes, s => s != "openid");
        var token = bare.RequireAccessToken();

        var answer = await ReadAsync(host, token, DemoId);

        Assert.Equal("EE", Str(Obj(answer["company"])["country"]));
        Assert.Contains(SystemModule.Operation, StringsOf(Obj(await OkAsync(host, ReadPaths.MyCommands, token, DemoId))["commands"]));
    }

    [Fact]
    public async Task SM32_the_agent_in_a_company_where_its_owner_has_no_role_neither_lists_nor_runs_get_system_modules()
    {
        await using var host = await StartAsync();
        var other = new Guid("0d000000-0000-4000-8000-0000000408c3").ToString("D");

        // Control: in the demo company, where the accountant has her role, the same agent lists the tool.
        await using (var home = await ConnectAgentAsync(host, AccountantScopes, DemoId))
        {
            Assert.Contains((await home.ListToolsAsync(new ListToolsRequestParams(), Ct)).Tools, t => t.Name == SystemModule.OperationId);
        }

        await using var mcp = await ConnectAgentAsync(host, AccountantScopes, other);

        var tools = (await mcp.ListToolsAsync(new ListToolsRequestParams(), Ct)).Tools;
        Assert.DoesNotContain(tools, t => t.Name == SystemModule.OperationId);
        var result = await mcp.CallToolAsync(SystemModule.OperationId, new Dictionary<string, object?>(StringComparer.Ordinal), null, null, Ct);
        var text = string.Join(Environment.NewLine, result.Content.OfType<TextContentBlock>().Select(b => b.Text));
        Assert.True(result.IsError == true, "The call must be refused; got " + text);
        var errors = Arr(JsonSerializer.SerializeToNode(result.StructuredContent)?["errors"]);
        var error = Obj(Assert.Single(errors));
        Assert.Equal((AccessErrorCodes.NotPermitted, "company-member"), (Str(error["code"]), Str(error["rule"])));
        Assert.DoesNotContain("\"company\"", text, StringComparison.Ordinal);
    }

    // ---- SM31 (review): access lost after sign-in ------------------------------------------------------------------------

    /// <summary>The member operations' routes and their MCP tools (ADR 0031): System and modules, and the home key figures (#403).</summary>
    public static TheoryData<string, string, string> LostAccessCases() => new()
    {
        { "membership", Path, SystemModule.OperationId },
        { "agent", Path, SystemModule.OperationId },
        { "membership", "/home/key-figures", "get_key_figures" },
        { "agent", "/home/key-figures", "get_key_figures" },
    };

    [Theory]
    [MemberData(nameof(LostAccessCases))]
    public async Task SM31_a_member_operation_is_refused_no_membership_once_access_is_lost_after_sign_in(string lost, string route, string tool)
    {
        await using var host = await StartAsync();
        var person = (await host.SignInWebAsync(DevTenant.Accountant, AccountantScopes)).RequireAccessToken();
        await using var mcp = await ConnectAgentAsync(host, AccountantScopes, DemoId);

        // Control: both surfaces answer before.
        _ = await OkAsync(host, route, person, DemoId);
        var before = await mcp.CallToolAsync(tool, new Dictionary<string, object?>(StringComparer.Ordinal), null, null, Ct);
        Assert.False(before.IsError == true, $"{tool} must answer before access is lost; got {ToolText(before)}");

        await host.UpdateIdentityAsync(async db =>
        {
            if (lost == "membership")
            {
                IQueryable<MembershipRecord> all = db.Memberships;
                foreach (var membership in await all.Where(m => m.TenantId == DevTenant.TenantId && m.PersonId == DevTenant.AccountantPersonId).ToListAsync(Ct))
                {
                    membership.Status = MembershipStatus.Suspended;
                }
            }
            else
            {
                IQueryable<AgentPrincipalRecord> agents = db.AgentPrincipals;
                (await agents.SingleAsync(a => a.Id == DevTenant.McpAgentId, Ct)).Active = false;
            }
        });

        // The tokens already held: the agent is refused either way; the person only when her membership is gone.
        var after = await mcp.CallToolAsync(tool, new Dictionary<string, object?>(StringComparer.Ordinal), null, null, Ct);
        Assert.True(after.IsError == true, $"{tool} must be refused after the {lost} is lost; got {ToolText(after)}");
        var error = Obj(Assert.Single(Arr(JsonSerializer.SerializeToNode(after.StructuredContent)?["errors"])));
        Assert.Equal(AccessErrorCodes.NoMembership, Str(error["code"]));
        if (lost == "membership")
        {
            var refused = await RefusedAsync(host, route, person, DemoId, HttpStatusCode.Forbidden);
            Assert.Equal(AccessErrorCodes.NoMembership, refused.Code);
        }
        else
        {
            _ = await OkAsync(host, route, person, DemoId);
        }
    }

    private static string ToolText(CallToolResult result) =>
        string.Join(Environment.NewLine, result.Content.OfType<TextContentBlock>().Select(b => b.Text));

    // ---- SM33: determinism -----------------------------------------------------------------------------------------------

    [Fact]
    public async Task SM33_reading_twice_gives_the_same_answer()
    {
        await using var host = await StartAsync();
        var accountant = (await host.SignInWebAsync(DevTenant.Accountant, AccountantScopes)).RequireAccessToken();

        using var first = await GetAsync(host, Path, accountant, DemoId);
        var firstBody = await first.Content.ReadAsStringAsync(Ct);
        Assert.True(first.StatusCode == HttpStatusCode.OK, $"GET {Path} must answer 200; got {(int)first.StatusCode}: {firstBody}");
        await Task.Delay(TimeSpan.FromMilliseconds(1100), Ct); // a clock leaking into the answer would show after a second
        using var second = await GetAsync(host, Path, accountant, DemoId);
        var secondBody = await second.Content.ReadAsStringAsync(Ct);

        Assert.Equal(firstBody, secondBody);
        Assert.NotNull(JsonNode.Parse(firstBody)?["company"]);
    }
}

/// <summary>
/// docs/specs/system-modules.md §3 and ADR 0031 (#408, #403): <c>system.read</c> is one of the member operations
/// (<see cref="MemberOperations.All"/>, with <c>home.read</c>), not a scope. No Docker.
/// </summary>
public sealed class SystemModulesMemberOperationTests
{
    [Fact]
    public void SM31_the_member_operations_are_home_read_system_read_and_documents_read_and_no_scope_covers_any()
    {
        Assert.Equal(["documents.read", "home.read", "system.read"], MemberOperations.All.Order(StringComparer.Ordinal).ToArray()); // mcp-parity decision 6 (#578)
        Assert.Contains(SystemModule.Operation, MemberOperations.All);
        Assert.All(MemberOperations.All, operation =>
        {
            Assert.Null(ScopeCatalog.Default.ScopeFor(operation));
            Assert.DoesNotContain(ScopeCatalog.Default.Scopes, s => s.Name == operation);
            Assert.DoesNotContain(ScopeCatalog.Default.Scopes, s => s.Commands.Contains(operation, StringComparer.Ordinal));
        });
    }
}
