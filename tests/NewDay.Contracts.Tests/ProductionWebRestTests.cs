using System.Net;
using System.Text.Json;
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
/// docs/specs/production-web.md (#517) over REST, as OperationsWebRestTests: PW11, PW62, PW95, PW124, the unit costs
/// without an order, and every new list answering 200 for the company. Original summary of the pattern: operations-web.md (#504) over REST on the real host with the in-memory kernel and the Estonian demo company:
/// the refusals a person can provoke from the address bar (OW11 sort, OW19a / OW30a the old <c>from</c> / <c>to</c>, OW53
/// the version items without a version, OW94 a garbage cursor), every new list answering 200, and OW59's
/// <c>limits.planMaxSteps</c> from the running kernel (the in-memory kernel's default, <c>CommandPlan.DefaultMaxSteps</c>;
/// the configured PostgreSQL kernel is <c>NewDay.Host.Tests/OperationsWebHostTests</c>).
/// </summary>
public sealed class ProductionWebRestTests : IAsyncLifetime
{
    private WebApplication? _app;
    private HttpClient? _client;

    private HttpClient Client => _client ?? throw new InvalidOperationException("The host is not started.");

    /// <summary>Every list this spec adds or changes, with the filters it needs.</summary>
    public static TheoryData<string> Lists() =>
    [
        "production.order-list", "production.posting-list", "production.wip", "production.wip?closed=true", "production.wip-reconciliation",
        "production.absorption", "production.unit-costs?orderNo=MO-1", "stock.reservations?itemNo=SCREW", "stock.reservations?orderNo=MO-1",
        "stock.lots?locationCode=MAIN", "stock.lots?itemNo=SCREW",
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

    private static string With(string query, string parameter) => query.Contains('?', StringComparison.Ordinal) ? $"{query}&{parameter}" : $"{query}?{parameter}";

    [Theory]
    [MemberData(nameof(Lists))]
    public async Task PW120_every_new_list_answers_200_for_the_company(string query)
    {
        using var response = await Client.GetAsync($"/queries/{With(query, "limit=5")}", Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"GET /queries/{query} must answer 200; got {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync(Ct)}");
    }

    [Theory]
    [MemberData(nameof(Lists))]
    public async Task PW124_a_garbage_cursor_is_invalid_paging(string query)
    {
        // [SCENARIO] PW124
        var error = await RefusedAsync($"/queries/{With(query, "after=garbage")}");

        Assert.Equal(ContractErrorCodes.QueryInvalidPaging, error.Code);
    }

    [Fact]
    public async Task PW11_the_order_list_has_no_from_and_sorts_only_by_number()
    {
        // [SCENARIO] PW11: ?from=2026-11-02 → query.unknown-filter (from); ?sort=startDate → query.invalid-sort (sort).
        var from = await RefusedAsync("/queries/production.order-list?from=2026-11-02");
        Assert.Equal((ContractErrorCodes.QueryUnknownFilter, "from"), (from.Code, from.Field));

        var sort = await RefusedAsync("/queries/production.order-list?sort=startDate");
        Assert.Equal((ContractErrorCodes.QueryInvalidSort, "sort"), (sort.Code, sort.Field));

        using var range = await Client.GetAsync("/queries/production.order-list?startDateFrom=2026-11-02&startDateTo=2026-11-30", Ct);
        Assert.Equal(HttpStatusCode.OK, range.StatusCode);
    }

    [Fact]
    public async Task PW62_absorption_has_no_from_and_at_most_120_months()
    {
        // [SCENARIO] PW62
        var from = await RefusedAsync("/queries/production.absorption?from=2026-11-01");
        Assert.Equal((ContractErrorCodes.QueryUnknownFilter, "from"), (from.Code, from.Field));

        var tooLong = await RefusedAsync("/queries/production.absorption?periodFrom=2016-01-01&periodTo=2026-12-31");
        Assert.Equal((ContractErrorCodes.QueryInvalidFilter, "periodFrom"), (tooLong.Code, tooLong.Field));

        using var ok = await Client.GetAsync("/queries/production.absorption?periodFrom=2017-01-01&periodTo=2026-12-31", Ct);
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
    }

    [Fact]
    public async Task PW95_lots_need_an_item_or_a_location()
    {
        // [SCENARIO] PW95: neither → 400 query.parameter-required, field itemNo.
        var error = await RefusedAsync("/queries/stock.lots");
        Assert.Equal(("query.parameter-required", "itemNo"), (error.Code, error.Field));
    }

    [Fact]
    public async Task Unit_costs_need_an_order()
    {
        // [SCENARIO] production.unit-costs: "orderNo is required (without it 400 query.parameter-required, field orderNo)".
        var error = await RefusedAsync("/queries/production.unit-costs");
        Assert.Equal(("query.parameter-required", "orderNo"), (error.Code, error.Field));
    }

    [Fact]
    public async Task Issue538_wip_reconciliation_sends_summary_header_and_explain_accepts_withoutCostObject()
    {
        using var response = await Client.GetAsync("/queries/production.wip-reconciliation?limit=5", Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.TryGetValues(ReadPaths.QuerySummaryHeader, out var values));
        using var summary = JsonDocument.Parse(Assert.Single(values));
        Assert.Equal(JsonValueKind.Object, summary.RootElement.ValueKind);
        Assert.True(summary.RootElement.TryGetProperty("accountBalance", out _));
        Assert.True(summary.RootElement.TryGetProperty("referencedLedgerWip", out _));
        Assert.True(summary.RootElement.TryGetProperty("unreferencedDifference", out _));
        var accounts = summary.RootElement.GetProperty("accounts");
        Assert.Equal(JsonValueKind.Array, accounts.ValueKind);
        string targetJson;
        if (accounts.GetArrayLength() > 0)
        {
            var explainTarget = accounts[0].GetProperty("explainUnreferenced");
            Assert.Equal("balance", explainTarget.GetProperty("kind").GetString());
            Assert.True(explainTarget.GetProperty("withoutCostObject").GetBoolean());
            targetJson = explainTarget.GetRawText();
        }
        else
        {
            targetJson = """{"kind":"balance","account":"1520","withoutCostObject":true}""";
        }

        using var explain = await Client.PostAsync(
            ContractEndpoints.ExplainPath,
            new StringContent($$"""{"target":{{targetJson}},"maxEntries":5}""", System.Text.Encoding.UTF8, "application/json"),
            Ct);
        Assert.Equal(HttpStatusCode.OK, explain.StatusCode);
        using var body = JsonDocument.Parse(await explain.Content.ReadAsStringAsync(Ct));
        Assert.True(body.RootElement.GetProperty("target").GetProperty("withoutCostObject").GetBoolean());
    }
}
