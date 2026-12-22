using System.Text.Json.Nodes;
using NewDay.Host.Identity;
using NewDay.Host.Tests.Identity;
using NewDay.Modules.Finance;
using NewDay.Modules.TaxReturns;
using static NewDay.Host.Tests.Identity.ReadSurface;
using NewInvoice = NewDay.Modules.Sales.PostSalesInvoice;

namespace NewDay.Host.Tests;

/// <summary>
/// The VAT reconciliation on the shipped modules, for what changes the books: each test has its own database (needs Docker).
/// A company that is archived is read as before (docs/specs/company-archive.md CA27, decision 12), and a filed month that no
/// longer matches the books says so on the wire (docs/specs/standard-reports.md SRE9a). In both: KMD from November 2026, a
/// sale of 1000.00 in November, November filed by hand, and a sale of 2000.00 in December.
/// </summary>
public sealed class VatReconciliationOwnBooksTests(Postgres postgres) : IClassFixture<Postgres>
{
    private const string Tool = "get_vat_reconciliation";

    private const string Path = "/vat/reconciliation/KMD?from=2026-11-01&to=2026-12-31";

    private static readonly DateOnly November = new(2026, 11, 1);

    private static readonly Guid Acme = new("00000000-0000-4000-8000-00000000c0c1");

    private async Task<IdentityTestHost> BooksAsync()
    {
        var host = await IdentityTestHost.StartOnDatabaseAsync(
            await postgres.CreateDatabaseAsync(),
            modules: [.. global::NewDay.Server.Distribution.Modules()],
            settings: [FinanceServer.CheckIntervalKey + "=00:00:00", "Storage:BlobRoot=" + System.IO.Path.Combine(System.IO.Path.GetTempPath(), "newday-vat-reconciliation-" + Guid.NewGuid().ToString("N"))]);
        try
        {
            var kernel = KernelOf(host);
            await GivenAsync(kernel, Demo, CompanyPlan(Demo, "Näidis OÜ", "12345678"));
            await GivenAsync(kernel, Demo, Customer(Acme, "Acme OÜ", "10000001"));
            await VatReconciliationHost.ByPersonAsync(kernel, new SetTaxFirstPeriod(Guid.NewGuid(), "KMD", November));
            await GivenAsync(kernel, Demo, new NewInvoice(Guid.NewGuid(), Acme, new DateOnly(2026, 11, 10), [Line(1m, 1000.00m)]));
            await VatReconciliationHost.ByPersonAsync(kernel, new FileTaxReturn(Guid.NewGuid(), "KMD", November, "manual"));
            await GivenAsync(kernel, Demo, new NewInvoice(Guid.NewGuid(), Acme, new DateOnly(2026, 12, 5), [Line(1m, 2000.00m)]));
            return host;
        }
        catch
        {
            await host.DisposeAsync();
            throw;
        }
    }

    private static async Task<string> ReaderAsync(IdentityTestHost host) =>
        (await host.SignInWebAsync(DevTenant.Accountant, VatReconciliationHost.ReaderScopes)).RequireAccessToken();

    /// <summary>What the route and the tool answer for November and December, after checking that it is the same.</summary>
    private static async Task<JsonObject> OnBothSurfacesAsync(IdentityTestHost host, string reader)
    {
        using var rest = await GetAsync(host, Path, reader, DemoId);
        await using var mcp = await McpAgentSession.ConnectAsync(host, (await host.SignInMcpAsync(DevTenant.Accountant, VatReconciliationHost.ReaderScopes)).RequireAccessToken());
        var tool = await McpAgentSession.CallAsync(mcp, Tool, new JsonObject { ["returnCode"] = "KMD", ["from"] = "2026-11-01", ["to"] = "2026-12-31" });

        await McpAgentSession.AssertSameAsRestAsync(rest, tool, Tool);
        return McpAgentSession.Structured(tool);
    }

    private static JsonObject[] Checks(JsonObject answer) => [.. Arr(answer["periods"]).SelectMany(p => Arr(Obj(p)["checks"])).Select(Obj)];

    [Fact]
    public async Task CA27_an_archived_companys_reconciliation_answers_as_before_by_route_and_by_tool()
    {
        // [SCENARIO] CA27 for this read.
        await using var host = await BooksAsync();
        var reader = await ReaderAsync(host);
        var admin = (await host.SignInWebAsync(DevTenant.Admin, AdminScopes)).RequireAccessToken();
        var before = Obj(await OkAsync(host, Path, reader, DemoId));

        await PostCommandAsync(host, admin, "company.archive", Because(new JsonObject { ["commandId"] = Guid.NewGuid() }, "Trial copy"), DemoId);
        var archived = Find(await OkAsync(host, "/companies?includeArchived=true", admin), "id", DemoId);
        var after = await OnBothSurfacesAsync(host, reader);

        Assert.True(archived["archived"]!.GetValue<bool>(), "The company must be archived for this test to say anything.");
        Assert.True(JsonNode.DeepEquals(before, after), $"before {before.ToJsonString()}\nafter  {after.ToJsonString()}");
        Assert.Equal([(240.00m, 240.00m), (0m, 0m), (480.00m, 480.00m), (0m, 0m)], Checks(after).Select(c => (Dec(c["declared"]), Dec(c["ledger"]))));
    }

    [Fact]
    public async Task SRE9a_a_sale_that_comes_late_into_the_filed_month_is_named_with_the_next_step_on_both_surfaces()
    {
        // [SCENARIO] SRE9a on the wire, on these books: 500.00 dated 28 November and posted on 10 December.
        await using var host = await BooksAsync();
        var reader = await ReaderAsync(host);
        await GivenAsync(KernelOf(host), Demo, new NewInvoice(Guid.NewGuid(), Acme, new DateOnly(2026, 12, 10), [Line(1m, 500.00m)], DocumentDate: new DateOnly(2026, 11, 28)));

        var answer = await OnBothSurfacesAsync(host, reader);

        Assert.Equal("amend", Str(Obj(Arr(answer["periods"])[0])["next"]));
        Assert.Equal((360.00m, 240.00m), (Dec(Checks(answer)[0]["declared"]), Dec(Checks(answer)[0]["filed"])));
        Assert.All(Checks(answer), c => Assert.True(c["reconciles"]!.GetValue<bool>(), c.ToJsonString()));
        Assert.False(answer["reconciles"]!.GetValue<bool>(), "November was filed with 240.00 and the books declare 360.00.");
        var warning = Obj(Assert.Single(Arr(answer["warnings"])));
        Assert.Equal(("vat.amendment-pending", "periods[0]", "tax-return-amended"), (Str(warning["code"]), Str(warning["field"]), Str(warning["rule"])));
        Assert.Equal(["count=1", "periodStart=2026-11-01", "returnCode=KMD"], Obj(warning["args"]).Select(a => $"{a.Key}={Str(a.Value)}").Order(StringComparer.Ordinal));
        Assert.Equal("vat.amend-return", Str(Obj(warning["suggestion"])["command"]));
    }
}
