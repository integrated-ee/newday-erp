using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using NewDay.Host;
using NewDay.Host.Identity;
using NewDay.Kernel;
using NewDay.Localization.EE;
using NewDay.Localization.EU;

namespace NewDay.Contracts.Tests;

/// <summary>
/// docs/specs/system-modules.md SM19–SM27 (#408): the System and modules read is one generated contract
/// (<c>GET /system/modules</c>, MCP read tool <c>get_system_modules</c>) and the shipped modules declare their version,
/// title, description, extension points and what they fill, so the page lists what the modules say and the core names no
/// country. No Docker.
/// </summary>
public sealed partial class SystemModulesContractTests
{
    private const string Path = "/system/modules";

    private static ModuleCatalog Catalog() => ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules());

    private static ContractSet Shipped() =>
        ContractSet.Generate(Catalog()).WithCommandScopes(ScopeCatalog.Default.ScopeFor, ScopeCatalog.Default.Labels);

    private static JsonObject Obj(JsonNode? node, string what) =>
        node as JsonObject ?? throw new InvalidOperationException($"{what} must be a JSON object; got {node?.ToJsonString() ?? "nothing"}");

    private static JsonArray Arr(JsonNode? node, string what) =>
        node as JsonArray ?? throw new InvalidOperationException($"{what} must be a JSON array; got {node?.ToJsonString() ?? "nothing"}");

    private static string? Ref(JsonNode? content) => content?["application/json"]?["schema"]?["$ref"]?.GetValue<string>();

    private static string[] Keys(JsonNode? node) => node is JsonObject o ? [.. o.Select(p => p.Key)] : [];

    private static string[] EnumOf(JsonNode? schema) =>
        schema?["enum"] is JsonArray values ? [.. values.Where(v => v is not null).Select(v => v!.GetValue<string>())] : [];

    private static JsonObject Schema(JsonObject openApi, string name) => Obj(openApi["components"]?["schemas"]?[name], "components.schemas." + name);

    // ---- SM19: the route -------------------------------------------------------------------------------------------------

    [Fact]
    public void SM19_get_system_modules_is_in_the_OpenAPI_as_a_member_operation_without_a_scope()
    {
        var item = Obj(Shipped().ToOpenApi()["paths"]?[Path], "paths." + Path);
        Assert.Equal(["get"], Keys(item));
        var operation = Obj(item["get"], "get");

        Assert.Equal(SystemModule.OperationId, operation["operationId"]?.GetValue<string>());
        Assert.Equal("get_system_modules", SystemModule.OperationId);
        Assert.Equal(["system"], Arr(operation["tags"], "tags").Select(t => t!.GetValue<string>()).ToArray());
        Assert.Equal("system.read", operation["x-operation"]?.GetValue<string>());
        Assert.False(operation.ContainsKey("x-scope"), "system.read is a member operation: no scope (spec §3).");
        Assert.Empty(operation["parameters"] as JsonArray ?? []);
        Assert.False(operation.ContainsKey("requestBody"), "The read takes no body.");
        Assert.False(string.IsNullOrWhiteSpace(operation["summary"]?.GetValue<string>()), "The route needs a summary.");

        var responses = Obj(operation["responses"], "responses");
        Assert.Equal("#/components/schemas/SystemModulesResponse", Ref(responses["200"]?["content"]));
        foreach (var status in new[] { "400", "401", "403" })
        {
            Assert.True(responses.ContainsKey(status), $"{status} must be declared; has {string.Join(", ", responses.Select(r => r.Key))}");
            Assert.Equal("#/components/schemas/ErrorResponse", Ref(responses[status]?["content"]));
        }

        Assert.Contains(AccessErrorCodes.NoMembership, responses["403"]?["description"]?.GetValue<string>() ?? "", StringComparison.Ordinal);
        Assert.Contains("auth.company-required", responses["400"]?["description"]?.GetValue<string>() ?? "", StringComparison.Ordinal);
    }

    // ---- SM20: the answer's records --------------------------------------------------------------------------------------

    /// <summary>
    /// The object schema a nullable or array-typed property stands for: follows a <c>$ref</c>, the non-null alternative of
    /// <c>anyOf</c>/<c>oneOf</c>, and an array's <c>items</c>, until a schema with <c>properties</c> or <c>enum</c>.
    /// </summary>
    private static JsonObject Unwrap(JsonObject openApi, JsonNode? node, string what)
    {
        for (var depth = 0; depth < 8 && node is JsonObject o; depth++)
        {
            if (o.ContainsKey("properties") || o.ContainsKey("enum"))
            {
                return o;
            }

            if (o["$ref"]?.GetValue<string>() is { } reference)
            {
                node = Schema(openApi, reference.Split('/')[^1]);
            }
            else if ((o["anyOf"] ?? o["oneOf"]) is JsonArray alternatives)
            {
                node = alternatives.FirstOrDefault(a => a?["type"]?.ToJsonString() != "\"null\"");
            }
            else if (o["items"] is { } items)
            {
                node = items;
            }
            else
            {
                break;
            }
        }

        throw new InvalidOperationException($"{what} must resolve to an object or enum schema; got {node?.ToJsonString() ?? "nothing"}");
    }

    /// <summary>The schema at a property path under a component schema, nested records read inline (spec SM20).</summary>
    private static JsonObject Inline(JsonObject openApi, string root, params string[] path)
    {
        var schema = Schema(openApi, root);
        var where = root;
        foreach (var property in path)
        {
            where += "." + property;
            schema = Unwrap(openApi, schema["properties"]?[property], where);
        }

        return schema;
    }

    [Fact]
    public void SM20_the_answer_is_generated_from_the_records_with_kebab_case_enums()
    {
        var openApi = Shipped().ToOpenApi();
        const string root = nameof(SystemModulesResponse);

        // Nested records are inlined under the answer's schema, as the endpoint schema generator does (like ReportResult).
        Assert.Equal(["core", "modules", "extensionPoints", "company", "demoDataAllowed", "secondPersonRequired"], Keys(Schema(openApi, root)["properties"]));
        Assert.Equal(["version", "commit", "kernelSchemaVersion", "contractVersion"], Keys(Inline(openApi, root, "core")["properties"]));
        Assert.Equal(["code", "title", "version", "kind", "description", "countryPacks", "provides"], Keys(Inline(openApi, root, "modules")["properties"]));
        Assert.Equal(["point", "title"], Keys(Inline(openApi, root, "modules", "provides")["properties"]));
        Assert.Equal(["code", "module", "title", "description"], Keys(Inline(openApi, root, "extensionPoints")["properties"]));
        // docs/specs/rule-bindings.md §6 (#549): the company part gains its decision rules.
        Assert.Equal(["country", "localizations", "packs", "extensionPoints", "rules"], Keys(Inline(openApi, root, "company")["properties"]));
        Assert.Equal(
            ["slot", "module", "title", "description", "provider", "bindingVersion", "providerMissing", "providers"],
            Keys(Inline(openApi, root, "company", "rules")["properties"]));
        Assert.Equal(["name", "module", "title", "description"], Keys(Inline(openApi, root, "company", "rules", "providers")["properties"]));
        Assert.Equal(
            ["code", "name", "module", "forCountry", "appliedVersion", "latestVersion", "updateAvailable", "status", "autoUpdate"],
            Keys(Inline(openApi, root, "company", "packs")["properties"]));
        // #505 (AP61): the pack's status and the notice of its automatic update.
        Assert.Equal(
            ["up-to-date", "not-applied", "update-available", "needs-confirmation", "update-refused"],
            EnumOf(Inline(openApi, root, "company", "packs", "status")));
        Assert.Equal(
            ["fromVersion", "version", "added", "heldCount", "refused", "acknowledged"],
            Keys(Inline(openApi, root, "company", "packs", "autoUpdate")["properties"]));
        Assert.Equal(["command", "label", "count"], Keys(Inline(openApi, root, "company", "packs", "autoUpdate", "added")["properties"]));
        Assert.Equal(["code", "field", "rule", "stepKey"], Keys(Inline(openApi, root, "company", "packs", "autoUpdate", "refused")["properties"]));
        Assert.Equal(["point", "status", "providers"], Keys(Inline(openApi, root, "company", "extensionPoints")["properties"]));
        Assert.Equal(["module", "title"], Keys(Inline(openApi, root, "company", "extensionPoints", "providers")["properties"]));
        Assert.Equal(["module", "localization", "plugin"], EnumOf(Inline(openApi, root, "modules", "kind")));
        Assert.Equal(["provided", "missing"], EnumOf(Inline(openApi, root, "company", "extensionPoints", "status")));
    }

    // ---- SM21: the MCP read tool -----------------------------------------------------------------------------------------

    [Fact]
    public void SM21_get_system_modules_is_a_read_only_tool_after_explain_with_no_arguments()
    {
        var tools = Arr(Shipped().ToMcpTools()["tools"], "tools").Select(t => Obj(t, "tool")).ToList();
        var names = tools.Select(t => t["name"]!.GetValue<string>()).ToList();

        Assert.True(names.IndexOf("explain") >= 0, "explain must be listed.");
        Assert.True(names.IndexOf(SystemModule.OperationId) > names.IndexOf("explain"), "get_system_modules must follow explain.");
        var tool = tools.Single(t => t["name"]!.GetValue<string>() == SystemModule.OperationId);
        Assert.Empty(Keys(tool["inputSchema"]?["properties"]));
        Assert.Empty(tool["inputSchema"]?["required"] as JsonArray ?? []);
        Assert.True(tool["annotations"]?["readOnlyHint"]?.GetValue<bool>(), "The tool only reads.");
        Assert.False(tool["annotations"]?["destructiveHint"]?.GetValue<bool>() ?? true, "The tool destroys nothing.");
    }

    // ---- SM22: the checked-in contracts ----------------------------------------------------------------------------------

    [Fact]
    public void SM22_the_checked_in_contracts_have_the_route_its_answer_and_the_tool()
    {
        var openApi = JsonNode.Parse(File.ReadAllText(System.IO.Path.Combine(ContractSnapshots.RepoRoot, "contracts", ContractFiles.OpenApi)))!;
        var mcp = JsonNode.Parse(File.ReadAllText(System.IO.Path.Combine(ContractSnapshots.RepoRoot, "contracts", ContractFiles.McpTools)))!;

        Assert.Equal(SystemModule.OperationId, openApi["paths"]?[Path]?["get"]?["operationId"]?.GetValue<string>());
        Assert.NotNull(openApi["components"]?["schemas"]?[nameof(SystemModulesResponse)]);
        Assert.Contains(Arr(mcp["tools"], "tools"), t => t?["name"]?.GetValue<string>() == SystemModule.OperationId);
    }

    // ---- SM23: the system module and its page view -----------------------------------------------------------------------

    [Fact]
    public void SM23_the_system_module_is_shipped_after_identity_with_its_setup_page_view_for_every_member()
    {
        var catalog = Catalog();
        var modules = catalog.Modules.ToList();

        Assert.Contains(SystemModule.ModuleName, modules);
        Assert.True(modules.IndexOf(SystemModule.ModuleName) > modules.IndexOf("identity"), "system is listed after identity.");
        var view = catalog.Views.Select(v => Obj(JsonNode.Parse(v), "view")).Single(v => v["id"]?.GetValue<string>() == SystemModule.ViewId);
        Assert.Equal("page", view["kind"]?.GetValue<string>());
        Assert.Equal("system-modules", view["page"]?.GetValue<string>());
        Assert.Equal("System and modules", view["title"]?["en"]?.GetValue<string>());
        Assert.Equal("Süsteem ja moodulid", view["title"]?["et"]?.GetValue<string>());
        Assert.Equal("setup", view["section"]?["id"]?.GetValue<string>());
        Assert.Equal(90, view["section"]?["order"]?.GetValue<int>());
        Assert.Equal(120, view["navOrder"]?.GetValue<int>()); // last in Setup: schedule.list is 100, activity.list 110
        Assert.False(view.ContainsKey("scope"), "Every member sees the page (spec §3): the view has no scope.");
    }

    // ---- SM31 (review m1): a member operation is never a command ---------------------------------------------------------

    [Fact]
    public void SM31_no_command_of_the_distribution_is_named_like_a_member_operation()
    {
        // A member operation is permitted to any role without a scope (spec §3, ADR 0031). A command with the same contract
        // name would still be decided by the command path with its scope; the remaining risk is that GET /me/commands lists
        // it as permitted to every member. So no shipped command (module or kernel) may carry a member operation's name.
        var catalog = Catalog();
        var members = MemberOperations.All;
        var commands = catalog.Commands.Values.Concat(catalog.KernelCommands.Values).ToHashSet(StringComparer.Ordinal);

        Assert.Contains(SystemModule.Operation, members);
        Assert.True(commands.Count > 50, "precondition: the distribution's commands are listed");
        Assert.DoesNotContain(members, commands.Contains);
        Assert.DoesNotContain(Shipped().Commands, c => members.Contains(c.Name));
        Assert.All(members, m => Assert.Null(ScopeCatalog.Default.ScopeFor(m)));
        // Every member operation is the operation of a declared route, never a free-standing permission.
        Assert.All(members, m => Assert.Contains(catalog.Endpoints, e => e.Contract.Operation == m));
    }

    // ---- SM24: every shipped module says what it is ----------------------------------------------------------------------

    [GeneratedRegex(@"^\d+\.\d+\.\d+(-[0-9A-Za-z.-]+)?(\+[0-9A-Za-z.-]+)?$")]
    private static partial Regex SemVer();

    [Fact]
    public void SM24_every_shipped_module_declares_its_title_and_description_in_english_and_estonian()
    {
        var installed = Catalog().InstalledModules;

        Assert.Equal(Catalog().Modules, installed.Select(m => m.Name).ToArray());
        Assert.All(installed, m =>
        {
            Assert.True(m.Title.TryGetValue("en", out var en) && !string.IsNullOrWhiteSpace(en) && en != m.Name, $"{m.Name} declares an English title (not the fallback).");
            Assert.True(m.Title.TryGetValue("et", out var et) && !string.IsNullOrWhiteSpace(et), $"{m.Name} declares an Estonian title.");
            Assert.True(m.Description.TryGetValue("en", out var den) && !string.IsNullOrWhiteSpace(den), $"{m.Name} declares an English description.");
            Assert.True(m.Description.TryGetValue("et", out var det) && !string.IsNullOrWhiteSpace(det), $"{m.Name} declares an Estonian description.");
            Assert.Matches(SemVer(), m.Version);
        });
    }

    [Fact]
    public void SM24_the_localizations_are_the_modules_that_declare_packs_and_every_other_module_is_a_module()
    {
        var installed = Catalog().InstalledModules;

        var ee = installed.Single(m => m.Name == "localization.ee");
        var eu = installed.Single(m => m.Name == "localization.eu");
        Assert.Equal(ModuleKind.Localization, ee.Kind);
        Assert.Equal([EstonianLocalizationModule.PackCode], ee.CountryPacks);
        Assert.Equal(ModuleKind.Localization, eu.Kind);
        Assert.Equal([EuLocalizationModule.PackCode], eu.CountryPacks);
        Assert.All(installed.Where(m => m.Name is not ("localization.ee" or "localization.eu")), m =>
        {
            Assert.Equal(ModuleKind.Module, m.Kind);
            Assert.Empty(m.CountryPacks);
        });
    }

    // ---- SM25: the shipped extension points ------------------------------------------------------------------------------

    public static TheoryData<string, string, string, string> ShippedPoints() => new()
    {
        { "finance.setup-pack", "finance", "Country setup pack", "Riigipakett" },
        { "finance.public-holidays", "finance", "Public holidays", "Riigipühad" },
        { "finance.exchange-rates", "finance", "Exchange rates", "Valuutakursid" },
        { "tax-returns.vat-return", "tax-returns", "VAT return", "Käibedeklaratsioon" },
        { "tax-returns.filing-channel", "tax-returns", "Tax return filing", "Deklaratsioonide esitamine" },
        { "payments.reference", "payments", "Payment reference", "Viitenumber" },
        { "bank.file-format", "bank", "Bank statement and payment file formats", "Pangaväljavõtete ja maksefailide vormingud" },
        { "e-invoicing.format", "e-invoicing", "E-invoice format", "Elektroonilise arve vorming" },
    };

    [Theory]
    [MemberData(nameof(ShippedPoints))]
    public void SM25_the_core_modules_declare_the_extension_points_localizations_fill(string code, string owner, string en, string et)
    {
        var point = Assert.Single(Catalog().ExtensionPoints, p => p.Point.Code == code);

        Assert.Equal(owner, point.Module);
        Assert.Equal(en, point.Point.Title["en"]);
        Assert.Equal(et, point.Point.Title["et"]);
        Assert.False(string.IsNullOrWhiteSpace(point.Point.Description.GetValueOrDefault("en")), $"{code} has an English description.");
    }

    // ---- SM26: what the localizations fill -------------------------------------------------------------------------------

    public static TheoryData<string, string, string> ShippedProvisions() => new()
    {
        { "localization.ee", "finance.setup-pack", "" },
        { "localization.ee", "finance.public-holidays", "" },
        { "localization.ee", "payments.reference", "7-3-1" },
        { "localization.ee", "tax-returns.vat-return", "KMD" },
        { "localization.ee", "tax-returns.filing-channel", "" },
        { "localization.ee", "e-invoicing.format", "e-arve" },
        { "localization.eu", "finance.setup-pack", "" },
        { "localization.eu", "finance.exchange-rates", "ECB" },
        { "localization.eu", "e-invoicing.format", "Peppol" },
        { "localization.eu", "bank.file-format", "camt.053" },
    };

    [Theory]
    [MemberData(nameof(ShippedProvisions))]
    public void SM26_each_localization_declares_what_it_fills_in_its_own_words(string module, string point, string word)
    {
        var provision = Assert.Single(Catalog().InstalledModules.Single(m => m.Name == module).Provides, p => p.Point == point);

        Assert.Contains(word, provision.Title["en"], StringComparison.Ordinal);
        Assert.False(string.IsNullOrWhiteSpace(provision.Title.GetValueOrDefault("et")), $"{module} names {point} in Estonian.");
    }

    [Fact]
    public void SM26_the_core_modules_fill_none_of_the_country_extension_points_themselves()
    {
        var core = Catalog().InstalledModules.Where(m => m.Kind == ModuleKind.Module);

        Assert.All(core, m => Assert.DoesNotContain(m.Provides, p => p.Point == "tax-returns.vat-return"));
    }

    // ---- SM27: pack versions and the company reader ----------------------------------------------------------------------

    [Fact]
    public void SM27_each_packs_declared_version_is_the_version_its_setup_content_records()
    {
        var packs = Catalog().CountryPacks;

        var ee = Assert.Single(packs, p => p.Code == EstonianLocalizationModule.PackCode);
        var eu = Assert.Single(packs, p => p.Code == EuLocalizationModule.PackCode);
        Assert.Equal(EstonianSetup.Version, ee.Version);
        Assert.Equal(EstonianSetup.Pack.Version, ee.Version);
        Assert.Equal(22, ee.Version); // 13: orders O1, 14: orders O2 (#139), 15: costing part B, series CA (#141), 16: orders O3, series PRT and SRT (#139), 17: manufacturing M1 (#150), 18: manufacturing M2 (#151), 19: year-end result account 2990 (#71, YEE20), 20: KMD correction deadline, press 5 % from 2022-08-01 (#498, #499), 21: planning series PLN (#492), 22: products VAT (#599)
        Assert.Equal(EuLocalizationModule.PackVersion, eu.Version);
        Assert.Equal(EuLocalizationModule.Pack.Version, eu.Version);
    }

    [Fact]
    public void SM27_finance_registers_the_company_country_pack_reader()
    {
        Assert.NotNull(Catalog().CompanyCountryPacks);
    }
}
