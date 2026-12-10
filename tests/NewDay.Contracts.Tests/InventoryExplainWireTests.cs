using System.Net;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using NewDay.Host;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Localization.EU;
using NewDay.Modules.Finance;
using NewDay.Modules.Inventory;
using NewDay.Modules.Ledger;
using NewDay.Modules.Payments;
using static NewDay.Contracts.Tests.JsonRead;
using static NewDay.Contracts.Tests.ToyHost;

namespace NewDay.Contracts.Tests;

/// <summary>
/// INV94 over the wire (review of PR #457): <c>POST /explain</c> of account 1500 through the real host carries each line's
/// stock reference (<c>stock</c>: item and location, null on an unreferenced line), explains one stock's part with a
/// balance target that has a <c>stock</c>, and answers the account's by-stock summary with the unreferenced part
/// (<c>stockBalances</c>: <c>account</c>, <c>byStock[]</c> of <c>stock</c> and <c>amount</c>, <c>unreferenced</c>).
/// The assumed wire shape is in tests/NewDay.Modules.Inventory.Tests/PUBLIC_SURFACE.md.
/// <para>
/// Books: company with the Estonian pack, item WIDGET, location SHOP. An opening receipt of 10 × 12.50 (1500 +125.00 on
/// WIDGET/SHOP, 1500 −125.00 unreferenced) and a receipt of 4 × 10.00 against 4000 (1500 +40.00 on WIDGET/SHOP). Account
/// 1500: balance 40.00, WIDGET/SHOP 165.00, unreferenced −125.00.
/// </para>
/// </summary>
public sealed class InventoryExplainWireTests
{
    private static readonly CommandContext Seed = new(FakeCallerContext.Tenant, FakeCallerContext.Company, new Actor("seed", ActorKind.System));

    private static IModule[] Modules() =>
        [new FinanceModule(), new LedgerModule(), new PaymentsModule(), new InventoryModule(), new EuLocalizationModule(), new EstonianLocalizationModule()];

    private static InMemoryKernel Books()
    {
        var kernel = new InMemoryKernel(ModuleCatalog.Build(Modules()));
        Command[] commands =
        [
            new CreateCompany(Guid.NewGuid(), FakeCallerContext.Company.Value, "Demo OÜ", "12345678", "EUR", EstonianLocalizationModule.PackCode, new DateOnly(2026, 1, 1)),
            new ApplyCountryPack(Guid.NewGuid(), EstonianLocalizationModule.PackCode),
            new CreateItem(Guid.NewGuid(), "WIDGET", "Widget", "PCS", "GOODS"),
            new CreateLocation(Guid.NewGuid(), "SHOP", "Shop"),
            new PostStockReceipt(Guid.NewGuid(), new DateOnly(2026, 11, 2), "SHOP", [new StockReceiptLine("WIDGET", 10m, 12.50m)], Opening: true),
            new PostStockReceipt(Guid.NewGuid(), new DateOnly(2026, 11, 3), "SHOP", [new StockReceiptLine("WIDGET", 4m, 10.00m)]),
        ];
        foreach (var command in commands)
        {
            var result = kernel.Execute(Seed, CommandPlan.Of(command));
            Assert.True(result.Committed && result.Succeeded, $"{ContractNameAttribute.Of(command.GetType())}: {KernelJson.Canonical(result.Errors)}");
        }

        return kernel;
    }

    private static async Task<WebApplication> StartAsync(IKernel kernel)
    {
        var builder = NewDayHost.CreateBuilder(["--environment=Testing"], Modules());
        builder.WebHost.UseTestServer();
        builder.Services.AddSingleton(kernel);
        builder.Services.AddSingleton<ICallerContext>(new FakeCallerContext(_ => ExplainBooks.PersonCaller));
        var app = builder.Build();
        app.MapNewDay();
        await app.StartAsync(Ct);
        return app;
    }

    private static JsonObject Balance(string account, JsonObject? stock = null)
    {
        var target = new JsonObject { ["kind"] = "balance", ["account"] = account };
        if (stock is not null)
        {
            target["stock"] = stock;
        }

        return target;
    }

    private static async Task<JsonObject> ExplainAsync(HttpClient client, JsonObject target)
    {
        using var response = await PostAsync(client, ContractEndpoints.ExplainPath, new JsonObject { ["target"] = target });
        var body = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{(int)response.StatusCode}: {body}");
        return Obj(JsonNode.Parse(body));
    }

    private static (string Item, string Location)? StockOf(JsonObject line) =>
        line["stock"] is JsonObject stock ? (Str(stock["item"]), Str(stock["location"])) : null;

    [Fact]
    public async Task INV94_wire_every_line_of_1500_carries_its_stock_reference_and_an_unreferenced_line_carries_none()
    {
        var kernel = Books();
        await using var app = await StartAsync(kernel);
        using var client = app.GetTestClient();

        var body = await ExplainAsync(client, Balance("1500"));

        Assert.Equal(40.00m, Num(body["amount"]));
        var lines = Arr(body["entries"]).Select(Obj).SelectMany(e => Arr(e["lines"]).Select(Obj)).ToArray();
        Assert.Equal(3, lines.Length);
        Assert.Equal(
            new[] { (-125.00m, ((string, string)?)null), (40.00m, ("WIDGET", "SHOP")), (125.00m, ("WIDGET", "SHOP")) },
            lines.Select(l => (Num(l["amount"]), StockOf(l))).OrderBy(l => l.Item1).ToArray());

        // The wire agrees with the kernel's own explanation line by line.
        var expected = await kernel.Explainer().ExplainAsync(ExplainBooks.PersonContext, new ExplainRequest(new BalanceTarget("1500")), Ct);
        Assert.Equal(
            expected!.Entries.SelectMany(e => e.Lines).Select(l => (l.Line.Amount.Amount, l.Line.Stock is { } s ? (s.Item, s.Location) : ((string, string)?)null)).OrderBy(l => l.Amount).ToArray(),
            lines.Select(l => (Num(l["amount"]), StockOf(l))).OrderBy(l => l.Item1).ToArray());

        // The inventory facts travel too.
        Assert.All(lines.Where(l => StockOf(l) is not null), l =>
            Assert.Contains(Arr(l["facts"]).Select(Obj), f => Str(f["code"]) == InventoryLineFacts.Item && Str(f["value"]) == "WIDGET"));
    }

    [Fact]
    public async Task INV94_wire_a_balance_target_with_a_stock_explains_only_that_stocks_lines()
    {
        await using var app = await StartAsync(Books());
        using var client = app.GetTestClient();

        var body = await ExplainAsync(client, Balance("1500", new JsonObject { ["item"] = "WIDGET", ["location"] = "SHOP" }));

        Assert.Equal(165.00m, Num(body["amount"]));
        Assert.Equal(2m, Num(body["entryCount"]));
        var lines = Arr(body["entries"]).Select(Obj).SelectMany(e => Arr(e["lines"]).Select(Obj)).ToArray();
        Assert.All(lines, l => Assert.Equal(("WIDGET", "SHOP"), StockOf(l)));
        Assert.Equal(new[] { 40.00m, 125.00m }, lines.Select(l => Num(l["amount"])).Order().ToArray());
        Assert.Equal("WIDGET", Str(Obj(Obj(body["target"])["stock"])["item"]));
    }

    [Fact]
    public async Task INV94_wire_the_balance_explanation_of_1500_has_the_by_stock_summary_with_the_unreferenced_part()
    {
        await using var app = await StartAsync(Books());
        using var client = app.GetTestClient();

        var body = await ExplainAsync(client, Balance("1500"));

        var summary = Obj(body["stockBalances"]);
        Assert.Equal("1500", Str(summary["account"]));
        var byStock = Arr(summary["byStock"]).Select(Obj).ToArray();
        var only = Assert.Single(byStock);
        Assert.Equal(("WIDGET", "SHOP"), (Str(Obj(only["stock"])["item"]), Str(Obj(only["stock"])["location"])));
        Assert.Equal(165.00m, Num(only["amount"]));
        Assert.Equal(-125.00m, Num(summary["unreferenced"]));
        Assert.Equal(Num(body["amount"]), Num(summary["unreferenced"]) + byStock.Sum(b => Num(b["amount"])));
    }
}
