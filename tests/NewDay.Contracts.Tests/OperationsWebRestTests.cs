using System.Net;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using NewDay.Host;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using static NewDay.Contracts.Tests.JsonRead;
using static NewDay.Contracts.Tests.ToyHost;

namespace NewDay.Contracts.Tests;

/// <summary>
/// docs/specs/operations-web.md (#504) over REST on the real host with the in-memory kernel and the Estonian demo company:
/// the refusals a person can provoke from the address bar (OW11 sort, OW19a / OW30a the old <c>from</c> / <c>to</c>, OW53
/// the version items without a version, OW94 a garbage cursor), every new list answering 200, and OW59's
/// <c>limits.planMaxSteps</c> from the running kernel (the in-memory kernel's default, <c>CommandPlan.DefaultMaxSteps</c>;
/// the configured PostgreSQL kernel is <c>NewDay.Host.Tests/OperationsWebHostTests</c>).
/// </summary>
public sealed class OperationsWebRestTests : IAsyncLifetime
{
    private WebApplication? _app;
    private HttpClient? _client;

    private HttpClient Client => _client ?? throw new InvalidOperationException("The host is not started.");

    /// <summary>Every list this spec adds or changes.</summary>
    public static TheoryData<string> Lists() =>
    [
        "item.list", "location.list", "stock.document-list", "stock.on-hand", "stock.position", "stock.ledger",
        "cost-version.list", "standard-cost.list", "inventory-posting-setup.list", "order-posting-setup.list",
        "sales.order-list", "sales.shipment-list", "sales.return-list", "purchase.order-list", "purchase.receipt-list", "purchase.return-list",
        "bom.list", "routing.list", "bom.where-used", "work-center.list", "overhead-rule.list",
    ];

    public async ValueTask InitializeAsync()
    {
        var modules = global::NewDay.Server.Distribution.Modules().ToArray();
        var kernel = new InMemoryKernel(modules);
        var context = new CommandContext(DevelopmentCallerContext.Tenant, DevelopmentCallerContext.Company, new Actor("seed", ActorKind.System));
        var result = kernel.Execute(context, EstonianDemoCompany.Plan(DevelopmentCallerContext.Company.Value, 2026));
        Assert.True(result.Committed, "The demo company must be created: " + KernelJson.Canonical(result.Errors));

        var builder = NewDayHost.CreateBuilder(["--environment=Testing"], modules);
        builder.WebHost.UseTestServer();
        builder.Services.AddSingleton<IKernel>(kernel);
        _app = builder.Build();
        _app.MapNewDay();
        await _app.StartAsync(Ct);
        _client = _app.GetTestClient();
    }

    public async ValueTask DisposeAsync()
    {
        _client?.Dispose();
        if (_app is not null)
        {
            await _app.DisposeAsync();
        }
    }

    private async Task<TypedError> RefusedAsync(string path)
    {
        using var response = await Client.GetAsync(path, Ct);
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.BadRequest, $"GET {path} must answer 400; got {(int)response.StatusCode}: {text}");
        return await SingleErrorAsync(response);
    }

    [Theory]
    [MemberData(nameof(Lists))]
    public async Task OW4_OW90_every_list_answers_200_for_the_company(string query)
    {
        // [SCENARIO] OW4 (hiding is navigation only: the read answers), OW90 (company-scoped reads).
        using var response = await Client.GetAsync($"/queries/{query}?limit=5", Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"GET /queries/{query} must answer 200; got {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync(Ct)}");
    }

    [Fact]
    public async Task OW11_item_list_sorts_only_by_its_default_order_and_says_so()
    {
        // [SCENARIO] OW11, decision 6: 400 query.invalid-sort, field sort, the message naming `no`.
        var error = await RefusedAsync("/queries/item.list?sort=description");

        Assert.Equal((ContractErrorCodes.QueryInvalidSort, "sort"), (error.Code, error.Field));
        Assert.Contains("no", error.Message, StringComparison.Ordinal);

        using var reverse = await Client.GetAsync("/queries/item.list?sort=-no", Ct);
        Assert.Equal(HttpStatusCode.OK, reverse.StatusCode);
    }

    [Theory]
    [InlineData("/queries/stock.ledger?from=2026-11-03", "from")]
    [InlineData("/queries/purchase.order-list?from=2026-11-02", "from")]
    [InlineData("/queries/sales.order-list?to=2026-11-04", "to")]
    [InlineData("/queries/purchase.order-list?to=2026-11-04", "to")]
    [InlineData("/queries/sales.order-list?from=2026-11-02", "from")]
    public async Task OW19a_OW30a_the_old_hidden_from_and_to_are_unknown_filters(string path, string field)
    {
        // [SCENARIO] OW19a, OW30a, decision 5: the date range is {date}From / {date}To now.
        var error = await RefusedAsync(path);

        Assert.Equal((ContractErrorCodes.QueryUnknownFilter, field), (error.Code, error.Field));
    }

    [Theory]
    [InlineData("/queries/stock.ledger?postingDateFrom=2026-11-03")]
    [InlineData("/queries/purchase.order-list?orderDateFrom=2026-11-02&vendorId=00000000-0000-4000-8000-0000000000a1")]
    [InlineData("/queries/sales.order-list?orderDateTo=2026-11-04")]
    [InlineData("/queries/stock.document-list?postingDateFrom=2026-11-05&postingDateTo=2026-11-09")]
    [InlineData("/queries/purchase.receipt-list?postingDateFrom=2026-11-02&vendorId=00000000-0000-4000-8000-0000000000a2")]
    [InlineData("/queries/sales.shipment-list?postingDateFrom=2026-11-02")]
    [InlineData("/queries/sales.return-list?postingDateFrom=2026-11-02")]
    [InlineData("/queries/purchase.return-list?postingDateFrom=2026-11-02")]
    public async Task OW14_OW19_OW30_OW32_the_new_ranges_and_vendorId_are_accepted(string path)
    {
        using var response = await Client.GetAsync(path, Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"GET {path} must answer 200; got {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync(Ct)}");
    }

    [Fact]
    public async Task OW53_version_items_without_a_version_is_refused_on_versionCode()
    {
        // [SCENARIO] OW53: 400 query.invalid-filter, field versionCode (QueryRefusedException).
        var error = await RefusedAsync("/queries/standard-cost.version-items");

        Assert.Equal((ContractErrorCodes.QueryInvalidFilter, "versionCode"), (error.Code, error.Field));
    }

    [Theory]
    [MemberData(nameof(Lists))]
    public async Task OW94_a_garbage_cursor_is_invalid_paging(string query)
    {
        // [SCENARIO] OW94
        var error = await RefusedAsync($"/queries/{query}?after=garbage");

        Assert.Equal(ContractErrorCodes.QueryInvalidPaging, error.Code);
    }

    [Fact]
    public async Task OW94_a_garbage_cursor_on_the_version_items_is_invalid_paging()
    {
        var error = await RefusedAsync("/queries/standard-cost.version-items?versionCode=STD-2026&after=garbage");

        Assert.Equal(ContractErrorCodes.QueryInvalidPaging, error.Code);
    }

    [Fact]
    public async Task OW59_the_ui_metadata_carries_the_running_kernels_plan_limit()
    {
        // [SCENARIO] OW59 (in-memory kernel: the default), OW58: the web never copies the number.
        using var response = await Client.GetAsync("/contracts", Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = Obj(JsonNode.Parse(await response.Content.ReadAsStringAsync(Ct)));

        Assert.Equal(CommandPlan.DefaultMaxSteps, (int)Num(Obj(body["limits"])["planMaxSteps"]));
    }

    [Theory]
    [InlineData("sales-return")]
    [InlineData("bom-version")]
    [InlineData("routing-version")]
    public async Task OW38_OW75_the_new_lookups_answer(string entity)
    {
        using var response = await Client.GetAsync($"/lookup/{entity}?q=x", Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"GET /lookup/{entity} must answer 200; got {(int)response.StatusCode}");
    }
}
