using System.Text.Json;
using System.Text.Json.Nodes;
using NewDay.Contracts;
using NewDay.Kernel;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Sales;
using static NewDay.Modules.TaxReturns.Tests.TaxReturnTestData;
using static NewDay.Modules.TaxReturns.Tests.VatReturnsWeb.VatReturnsWebTestData;

namespace NewDay.Modules.TaxReturns.Tests.VatReturnsWeb;

/// <summary>
/// Spec docs/specs/vat-returns-web.md §5 (VR40, VR42, VR43): the page view in the Finance section, the JSON the web
/// fixtures are written against, and the texts of the new error codes. No Docker.
/// </summary>
public sealed class VatReturnsSurfaceTests
{
    [Fact]
    public void VR40_the_VAT_returns_page_is_in_Finance_after_Reports()
    {
        // [SCENARIO] VR40 (#365's page views: section finance, order 30; navOrder 45 between Reports 40 and Currencies 50).
        // The core view names no country's return (design rule 8; review m1): only the core modules here.
        var catalog = ModuleCatalog.Build([new FinanceModule(), new SalesModule(), new PurchasingModule(), new TaxReturnsModule()]);

        var view = catalog.Views.Select(v => JsonNode.Parse(v)!).SingleOrDefault(v => (string?)v["id"] == "tax-returns.vat-returns");

        Assert.NotNull(view);
        var expected = JsonNode.Parse("""
            {
              "id": "tax-returns.vat-returns",
              "version": 1,
              "kind": "page",
              "title": { "en": "VAT returns", "et": "Käibemaksudeklaratsioonid" },
              "page": "vat-returns",
              "section": { "id": "finance", "title": { "en": "Finance", "et": "Finants" }, "order": 30 },
              "navOrder": 45,
              "scope": "reporting.read",
              "keywords": {
                "en": ["vat", "vat return", "tax return"],
                "et": ["käibemaks", "käibedeklaratsioon", "maksudeklaratsioon"]
              }
            }
            """);
        Assert.True(JsonNode.DeepEquals(expected, view), $"The view is {view!.ToJsonString()}.");
    }

    [Fact]
    public void VR40_the_Estonian_pack_adds_the_KMD_and_VD_keywords_to_the_page()
    {
        // [SCENARIO] VR40 (review m1): the return codes come from Localization.EE; the page stays one navigation entry.
        var catalog = ModuleCatalog.Build(TaxReturnTestData.Modules());

        var pages = catalog.Views.Select(v => JsonNode.Parse(v)!).Where(v => (string?)v["page"] == "vat-returns").ToArray();

        var view = Assert.Single(pages);
        Assert.Equal("tax-returns.vat-returns", (string?)view["id"]);
        string[] Words(string language) => [.. view["keywords"]![language]!.AsArray().Select(k => (string?)k ?? "")];
        Assert.Superset(new HashSet<string>(["vat", "vat return", "tax return", "kmd", "vd", "eu sales list"]), new HashSet<string>(Words("en")));
        Assert.Superset(new HashSet<string>(["käibemaks", "käibedeklaratsioon", "maksudeklaratsioon", "kmd", "vd", "ühendusesisene käive"]), new HashSet<string>(Words("et")));
    }

    [Fact]
    public async Task VR42_the_period_detail_serializes_as_the_web_reads_it()
    {
        // [SCENARIO] VR42: ContractJson (camelCase, kebab-case enums, dates yyyy-MM-dd).
        var kernel = KmdNovember();
        var kmd = JsonNode.Parse(JsonSerializer.Serialize(await DetailAsync(kernel, Kmd, November), ContractJson.Options))!;
        var vd = JsonNode.Parse(JsonSerializer.Serialize(await DetailAsync(kernel, VdReturn.Code, November), ContractJson.Options))!;
        var list = JsonNode.Parse(JsonSerializer.Serialize(await PeriodsAsync(kernel), ContractJson.Options))!.AsArray();

        Assert.Equal(("KMD", "2026-11-01", "2026-11-30", "2026-12-20", "open"), ((string?)kmd["returnCode"], (string?)kmd["start"], (string?)kmd["end"], (string?)kmd["dueDate"], (string?)kmd["status"]));
        Assert.Equal((true, false, true, true), ((bool?)kmd["overdue"], (bool?)kmd["filingPending"], (bool?)kmd["required"], (bool?)kmd["ended"]));
        Assert.Equal("VAT return (KMD) with annex INF", (string?)kmd["returnLabels"]!["en"]);
        Assert.Equal("file", (string?)kmd["preview"]!["next"]);
        Assert.Equal("KMD-12345678-2026-11.xml", (string?)kmd["preview"]!["file"]!["fileName"]);
        Assert.Equal("per-document", (string?)kmd["layout"]!["annexes"]![0]!["grouping"]);
        var box4 = kmd["layout"]!["boxes"]!.AsArray().Single(b => (string?)b!["code"] == "4")!;
        Assert.Equal(("1", 0.24m), ((string?)box4["formula"]![0]!["box"], (decimal)box4["formula"]![0]!["factor"]!));
        Assert.Equal("positive-part", (string?)kmd["layout"]!["boxes"]!.AsArray().Single(b => (string?)b!["code"] == "12")!["clamp"]);
        var box1 = kmd["preview"]!["return"]!["boxes"]![0]!;
        Assert.Equal(("1", 3700.00m), ((string?)box1["code"], (decimal)box1["amount"]!));
        Assert.Equal(("purchase-invoice", "PI-3", 200.00m), ((string?)box1["sources"]![0]!["documentKind"], (string?)box1["sources"]![0]!["documentNo"], (decimal)box1["sources"]![0]!["amount"]!));
        var output = kmd["preview"]!["reconciliation"]![0]!;
        Assert.Equal(("output-vat", true, 897.00m), ((string?)output["code"], (bool?)output["reconciles"], (decimal)output["ledger"]!));
        Assert.Equal(["manual", "emta"], kmd["preview"]!["channels"]!.AsArray().Select(c => (string?)c!["code"]));

        Assert.Equal("per-party", (string?)vd["layout"]!["annexes"]![0]!["grouping"]);
        Assert.Equal("GOODS", (string?)vd["layout"]!["annexes"]![0]!["columns"]![0]!["code"]);
        var row = vd["preview"]!["return"]!["annexes"]![0]!["partyRows"]![0]!;
        Assert.Equal(("SE556677889901", "Nordic Design AB"), ((string?)row["vatNumber"], (string?)row["partyName"]));
        Assert.Equal(("SERVICES", 300.00m, "SI-4"), ((string?)row["amounts"]![2]!["column"], (decimal)row["amounts"]![2]!["amount"]!, (string?)row["amounts"]![2]!["sources"]![0]!["documentNo"]));

        var first = list[0]!;
        Assert.Equal(("KMD", "2027-01-01", "open", false), ((string?)first["returnCode"], (string?)first["start"], (string?)first["status"], (bool?)first["overdue"]));
        Assert.True(first.AsObject().ContainsKey("lastFiling"), "lastFiling is always written (null when there is none).");
    }

    [Theory]
    [InlineData("vat.reconciliation-box-differs")]
    [InlineData("vat.reconciliation-ledger-differs")]
    [InlineData("localization.ee.vd-buyer-vat-number-required")]
    [InlineData("localization.ee.vd-buyer-vat-number-invalid")]
    [InlineData("vat.reconciliation-unavailable")]
    public void VR43_the_new_error_codes_have_English_and_Estonian_texts_and_next_steps(string code)
    {
        // [SCENARIO] VR43: the generated UI metadata carries them (web messages for warnings and refusals).
        var ui = JsonNode.Parse(System.IO.File.ReadAllText(Path.Combine(RepoRoot(), "contracts", "ui-metadata.json")))!;

        var error = ui["messages"]!["errors"]![code];

        Assert.NotNull(error);
        Assert.False(string.IsNullOrWhiteSpace((string?)error!["message"]!["en"]));
        Assert.False(string.IsNullOrWhiteSpace((string?)error["message"]!["et"]));
        Assert.NotNull(error["nextStep"]);
    }

    [Theory]
    [InlineData("vat.reconciliation-box-differs", new[] { "declared", "booked", "difference" })]
    [InlineData("vat.reconciliation-ledger-differs", new[] { "ledger", "booked", "difference" })]
    public void VR43_the_amounts_of_the_warnings_are_formatted_for_the_language(string code, string[] amounts)
    {
        // [SCENARIO] VR43 (review m10): each amount placeholder is typed :amount, so Estonian shows 947,00.
        var ui = JsonNode.Parse(System.IO.File.ReadAllText(Path.Combine(RepoRoot(), "contracts", "ui-metadata.json")))!;

        foreach (var language in new[] { "en", "et" })
        {
            var text = (string?)ui["messages"]!["errors"]![code]!["message"]![language] ?? "";
            Assert.All(amounts, a => Assert.Contains("{" + a + ":amount}", text, StringComparison.Ordinal));
        }
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "contracts")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new Xunit.Sdk.XunitException("The repository root (with contracts/) was not found.");
    }
}
