using System.Text.Json.Nodes;
using NewDay.Host.Identity;
using NewDay.Kernel;
using NewDay.Modules.TaxReturns;

namespace NewDay.Contracts.Tests;

/// <summary>
/// docs/specs/standard-reports.md section 3 ("Reads", "Errors") and "API and MCP parity" for the VAT reconciliation (#95,
/// increment F): the shipped distribution generates one contract from the C# records — the route
/// <c>GET /vat/reconciliation/{returnCode}?from&amp;to</c> with its typed refusals, the read tool
/// <c>get_vat_reconciliation</c>, an answer with exactly the spec's members, both new refusals' texts, and the texts of the
/// warnings that say why a report does not reconcile (SRE9) and of the refusal of one too many at once (SRE11). That the
/// checked-in files equal the generated ones is <see cref="ContractDriftTests"/>. No Docker.
/// </summary>
public sealed class VatReconciliationContractTests
{
    private const string RoutePath = "/vat/reconciliation/{returnCode}";

    private const string ToolName = "get_vat_reconciliation";

    private static readonly Lazy<ContractSet> Shipped = new(() =>
        ContractSet.Generate(ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules()))
            .WithCommandScopes(ScopeCatalog.Default.ScopeFor, ScopeCatalog.Default.Labels));

    private static JsonObject Obj(JsonNode? node, string what) =>
        node as JsonObject ?? throw new Xunit.Sdk.XunitException($"{what} must be a JSON object; got {node?.ToJsonString() ?? "nothing"}");

    private static JsonArray Arr(JsonNode? node, string what) =>
        node as JsonArray ?? throw new Xunit.Sdk.XunitException($"{what} must be a JSON array; got {node?.ToJsonString() ?? "nothing"}");

    private static string Str(JsonNode? node) => node?.GetValue<string>() ?? string.Empty;

    private static JsonObject Operation()
    {
        var item = Obj(Shipped.Value.ToOpenApi()["paths"]?[RoutePath], "paths." + RoutePath);
        Assert.Equal(["get"], item.Select(p => p.Key));
        return Obj(item["get"], $"paths.{RoutePath}.get");
    }

    // ---- The route ---------------------------------------------------------------------------------------------------

    [Fact]
    public void The_tax_returns_module_declares_the_route_with_the_return_in_the_path_and_two_required_dates()
    {
        var declared = Assert.Single(ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules()).Endpoints, e => e.Contract.Path == RoutePath);
        Assert.Equal(("tax-returns", "GET", ToolName, true), (declared.Module, declared.Contract.Method, declared.Contract.OperationId, declared.Contract.AgentReadable));
        Assert.Equal(typeof(VatReconciliationReport), declared.Contract.Response);

        var operation = Operation();
        Assert.Equal((ToolName, "reporting.read"), (Str(operation["operationId"]), Str(operation["x-operation"])));
        Assert.False(string.IsNullOrWhiteSpace(Str(operation["summary"])), "The route needs a summary.");
        Assert.Null(operation["requestBody"]);
        Assert.Equal(
            ["path returnCode string required", "query from date required", "query to date required"],
            Arr(operation["parameters"], "parameters").Select(p => Obj(p, "parameter")).Select(p =>
                $"{Str(p["in"])} {Str(p["name"])} {(p["schema"]?["format"] ?? p["schema"]?["type"])?.GetValue<string>()} {(p["required"]?.GetValue<bool>() == true ? "required" : "optional")}"));
    }

    [Theory]
    [InlineData("400", "vat.reconciliation-range-invalid", "vat.reconciliation-range-too-long")]
    [InlineData("401", "auth.unauthenticated")]
    [InlineData("403", "auth.missing-scope")]
    [InlineData("404", "vat.return-unknown", "company.not-found")]
    [InlineData("500", "read.too-many-rows")]
    [InlineData("503", "read.not-available", "vat.reconciliation-busy")]
    public void The_route_declares_every_refusal_of_the_spec_as_typed_errors_and_names_its_codes(string status, params string[] codes)
    {
        var response = Obj(Operation()["responses"]?[status], "responses." + status);

        Assert.Equal("#/components/schemas/ErrorResponse", Str(response["content"]?["application/json"]?["schema"]?["$ref"]));
        Assert.All(codes, code => Assert.Contains(code, Str(response["description"]), StringComparison.Ordinal));
    }

    // ---- The answer --------------------------------------------------------------------------------------------------

    /// <summary>
    /// The members of a record's schema in their order, each with its JSON type; "?" marks one that may be null.
    /// </summary>
    private static string[] Members(JsonNode? schema, string what) =>
    [
        .. Obj(Obj(schema, what)["properties"], what + ".properties").Select(p =>
        {
            var member = Obj(p.Value, $"{what}.{p.Key}");
            string[] types = member["type"] switch
            {
                JsonArray many => [.. many.Select(t => t!.GetValue<string>())],
                JsonValue one => [one.GetValue<string>()],
                _ => member["enum"] is JsonArray values ? [string.Join("|", values.Select(v => v?.GetValue<string>() ?? "null"))] : [member.ToJsonString()],
            };
            var type = member["format"]?.GetValue<string>() ?? types.First(t => t != "null");
            return $"{p.Key} {type}{(types.Contains("null") ? "?" : "")}";
        }),
    ];

    [Fact]
    public void The_answer_has_exactly_the_members_of_the_spec_and_only_what_can_be_unknown_is_nullable()
    {
        // Section 3: "The member names are binding; the implementer may add documentation, not members." Nullable are filed
        // (no counting filing) and every figure that needs the ledger scan (over the cap); never the others.
        Assert.Equal("#/components/schemas/VatReconciliationReport", Str(Operation()["responses"]?["200"]?["content"]?["application/json"]?["schema"]?["$ref"]));
        var report = Obj(Shipped.Value.ToOpenApi()["components"]?["schemas"]?["VatReconciliationReport"], "VatReconciliationReport");
        JsonNode? Items(JsonNode? schema, string member) => schema?["properties"]?[member]?["items"];

        Assert.Equal(
            [
                "returnCode string", "returnLabels object", "from date", "to date", "periods array", "totals array", "accounts array",
                "reconciles boolean", "warnings array",
            ],
            Members(report, "report"));
        var period = Items(report, "periods");
        Assert.Equal(["start date", "end date", "status open|filed|amended", "next none|file|amend", "checks array"], Members(period, "period"));
        Assert.Equal(
            [
                "code string", "labels object", "declared number", "filed number?", "booked number", "ledger number?", "boxDifference number",
                "ledgerDifference number?", "allowance number", "reconciles boolean",
            ],
            Members(Items(period, "checks"), "check"));
        Assert.Equal(["code string", "declared number", "filed number", "booked number", "ledger number?"], Members(Items(report, "totals"), "total"));
        Assert.Equal(
            [
                "code string", "accounts array", "sign number", "opening number", "movement number?", "settlements number?", "closing number",
                "ledger number?", "taxDateDifference number?",
            ],
            Members(Items(report, "accounts"), "accounts"));
    }

    // ---- The tool ----------------------------------------------------------------------------------------------------

    [Fact]
    public void Agents_read_it_through_a_read_only_tool_that_takes_the_routes_parameters_and_nothing_else()
    {
        var tool = Assert.Single(Arr(Shipped.Value.ToMcpTools()["tools"], "tools").Select(t => Obj(t, "tool")), t => Str(t["name"]) == ToolName);
        var input = Obj(tool["inputSchema"], "inputSchema");

        Assert.Equal(["returnCode", "from", "to"], Obj(input["properties"], "properties").Select(p => p.Key));
        Assert.Equal(["from", "returnCode", "to"], Arr(input["required"], "required").Select(Str).Order(StringComparer.Ordinal));
        Assert.False(input["additionalProperties"]?.GetValue<bool>() ?? true, "Unknown arguments are refused.");
        Assert.True(tool["annotations"]?["readOnlyHint"]?.GetValue<bool>(), "It only reads.");
        Assert.False(tool["annotations"]?["destructiveHint"]?.GetValue<bool>() ?? true, "It destroys nothing.");
        ProviderSchema.AssertSafe(input, ToolName);
    }

    // ---- The errors --------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("vat.reconciliation-range-invalid")]
    [InlineData("vat.reconciliation-range-too-long")]
    public void Each_new_refusal_has_an_English_and_an_Estonian_text(string code)
    {
        // Section 3, "Errors": each error has en and et texts.
        var message = Obj(Shipped.Value.ToUiMetadata()["messages"]?["errors"]?[code]?["message"], $"messages.errors.{code}.message");

        Assert.False(string.IsNullOrWhiteSpace(Str(message["en"])), $"{code} has no English text.");
        Assert.False(string.IsNullOrWhiteSpace(Str(message["et"])), $"{code} has no Estonian text.");
        Assert.NotEqual(Str(message["en"]), Str(message["et"]));
    }

    [Theory]
    [InlineData(
        "vat.reconciliation-no-period",
        "No period of this return starts in the range, so nothing was compared.",
        "Ükski selle deklaratsiooni periood ei alga selles vahemikus, seega ei võrreldud midagi.",
        "Choose a range that holds the first day of a period.",
        "Vali vahemik, millesse jääb mõne perioodi esimene päev.")]
    [InlineData(
        "vat.reconciliation-no-checks",
        "This return has no checks against the tax accounts, so nothing was compared.",
        "Sellel deklaratsioonil pole kontrolle, mis võrdleksid seda maksukontodega, seega ei võrreldud midagi.",
        null,
        null)]
    [InlineData(
        "vat.reconciliation-filed-differs",
        "The {returnCode} return filed for the period from {periodStart:date} differs from what the books declare now.",
        "Perioodi kohta alates {periodStart:date} esitatud deklaratsioon {returnCode} erineb sellest, mis raamatupidamise järgi praegu deklareeritaks.",
        "Amend the return for this period.",
        "Esita selle perioodi kohta parandusdeklaratsioon.")]
    [InlineData(
        "vat.reconciliation-busy",
        "The server is already reading as many VAT reconciliations as it can at once.",
        "Server loeb juba nii palju käibemaksu võrdlusi, kui korraga saab.",
        "Try again in a moment.",
        "Proovi hetke pärast uuesti.")]
    public void SRE9_and_SRE11_each_new_code_has_the_texts_of_the_spec(string code, string en, string et, string? nextEn, string? nextEt)
    {
        var texts = Obj(Shipped.Value.ToUiMetadata()["messages"]?["errors"]?[code], $"messages.errors.{code}");

        Assert.Equal((en, et), (Str(texts["message"]?["en"]), Str(texts["message"]?["et"])));
        Assert.Equal((nextEn, nextEt), (texts["nextStep"]?["en"]?.GetValue<string>(), texts["nextStep"]?["et"]?.GetValue<string>()));
    }
}
