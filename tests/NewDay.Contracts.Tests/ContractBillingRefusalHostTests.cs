using System.Globalization;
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
using NewDay.Modules.Contracts;
using NewDay.Modules.Finance;
using NewDay.Modules.Sales;
using static NewDay.Contracts.Tests.JsonRead;
using static NewDay.Contracts.Tests.ToyHost;

namespace NewDay.Contracts.Tests;

/// <summary>
/// Spec docs/specs/slice-4/contracts.md §9 (#304) on the real host: the contracts module's queue source (decision 7) shows
/// one item per contract with an open billing refusal through <c>GET /queue</c> and the MCP tool <c>get_queue</c> (C54,
/// C58, C64, C68–C70), and REST and MCP refuse a payload that names the server-filled <c>refused</c> (C60 a). The shipped
/// modules under TestServer with the in-memory kernel (read models caught up at commit) and the development caller; the
/// schedule runs through a <see cref="ScheduleRunner"/> with the input built as the server builds it. No Docker.
/// </summary>
public sealed class ContractBillingRefusalHostTests
{
    private static readonly TenantId Tenant = DevelopmentCallerContext.Tenant;
    private static readonly CompanyId Company = DevelopmentCallerContext.Company;
    private static readonly CommandContext Seed = new(Tenant, Company, new Actor("seed", ActorKind.System));
    private static readonly CommandContext Person = new(Tenant, Company, new Actor("test-user", ActorKind.Person), Provenance: new Provenance("test"));

    private static readonly Guid CustomerC = new("00000000-0000-4000-8000-0000000304c1");
    private static readonly Guid CustomerE = new("00000000-0000-4000-8000-0000000304e1");

    private const string Schedule = "contract-billing";
    private const string ItemPrefix = "contract-billing:";

    /// <summary>Saturday 31 Oct 2026, 10:00Z.</summary>
    private static readonly DateTimeOffset Created = new(2026, 10, 31, 10, 0, 0, TimeSpan.Zero);

    private static DateOnly Nov(int day) => new(2026, 11, day);

    /// <summary>06:00 in Tallinn (EET) on the date, plus 30 s: when the tick runs and the occurrence's plan commits.</summary>
    private static DateTimeOffset TickAt(DateOnly date) => new DateTimeOffset(date.Year, date.Month, date.Day, 4, 0, 0, TimeSpan.Zero).AddSeconds(30);

    private sealed class Clock(DateTimeOffset start) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = start;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class Allowing : ISchedulePrincipals
    {
        public Task<AccessDecision> AuthorizeAsync(TenantId tenant, CompanyId company, Actor runAs, Actor? onBehalfOf, string contractName, CancellationToken cancellationToken = default) =>
            Task.FromResult(AccessDecision.Allow(new CommandContext(tenant, company, runAs, OnBehalfOf: onBehalfOf)));
    }

    private static ContractLine Line(string description, decimal quantity, decimal price) =>
        new(description, quantity, price, EstonianPostingGroups.Services, EstonianTaxCategories.Standard);

    private static CreateContract Contract(string code, Guid customer, DateOnly start, decimal price = 10.00m, string? currency = null) =>
        new(Guid.NewGuid(), code, customer, "Contract " + code, start, BillingInterval.Monthly, BillingTiming.InAdvance, [Line("Seat", 1m, price)], Currency: currency);

    private static CreateContract Ct1() => Contract("CT-1", CustomerC, Nov(1), 49.90m);

    private static CreateContract Ct8() => new(Guid.NewGuid(), "CT-8", CustomerE, "Support", Nov(1), BillingInterval.Monthly, BillingTiming.InAdvance, [Line("Support", 1m, 100.00m)]);

    private static UpdateCustomer BlockE() => new(Guid.NewGuid(), CustomerE, Blocked: true);

    private static UpdateCustomer UnblockE() => new(Guid.NewGuid(), CustomerE, Blocked: false);

    private static void Given(InMemoryKernel kernel, CommandContext context, CommandPlan plan)
    {
        var result = kernel.Execute(context, plan);
        Assert.True(result.Committed && result.Succeeded, "Test setup must commit; got " + KernelJson.Canonical(result.Errors));
    }

    private sealed class World(WebApplication app, InMemoryKernel kernel, Clock clock) : IAsyncDisposable
    {
        public WebApplication App { get; } = app;

        public HttpClient Client { get; } = app.GetTestClient();

        public InMemoryKernel Kernel { get; } = kernel;

        public Clock Clock { get; } = clock;

        public void Do(params Command[] commands)
        {
            foreach (var command in commands)
            {
                Given(Kernel, Person, CommandPlan.Of(command));
            }
        }

        /// <summary>Runs the daily schedule's occurrence on <paramref name="date"/> with the input built with a kernel factory.</summary>
        public async Task<ScheduleRunReport> TickAsync(DateOnly date)
        {
            Clock.Now = TickAt(date);
            var runner = new ScheduleRunner(Kernel, Kernel.Catalog, Kernel, Kernel, new Allowing(), Clock, [new ContractBillingInput(() => Kernel)]);
            var reports = await runner.RunDueAsync(Tenant, Ct);
            return Assert.Single(reports, r => r.Code == Schedule && r.Occurrence == TickAt(date).AddSeconds(-30));
        }

        /// <summary>The contract billing items of <c>GET /queue</c>, in the endpoint's order.</summary>
        public async Task<JsonObject[]> ItemsAsync()
        {
            using var response = await Client.GetAsync(new Uri("/queue", UriKind.Relative), Ct);
            var text = await response.Content.ReadAsStringAsync(Ct);
            Assert.True(response.StatusCode == HttpStatusCode.OK, $"GET /queue must answer 200; got {(int)response.StatusCode}: {text}");
            return [.. Arr(JsonNode.Parse(text)).Select(Obj).Where(i => Str(i["id"]).StartsWith(ItemPrefix, StringComparison.Ordinal))];
        }

        public async Task<string[]> ItemIdsAsync() => [.. (await ItemsAsync()).Select(i => Str(i["id"])).Order(StringComparer.Ordinal)];

        /// <summary>The contracts whose billing ledger holds an open refusal.</summary>
        public string[] OpenRefusals(params string[] codes) =>
            [.. codes.Where(c => Kernel.State<ContractBillingState>(ContractStreams.Billing(Company, c))?.Refusal is not null).Select(c => ItemPrefix + c).Order(StringComparer.Ordinal)];

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await App.DisposeAsync();
        }
    }

    private static async Task<World> StartAsync(params Command[] givens)
    {
        var modules = global::NewDay.Server.Distribution.Modules().ToArray();
        var clock = new Clock(Created);
        var kernel = new InMemoryKernel(ModuleCatalog.Build(modules), clock);
        Given(kernel, Seed, EstonianDemoCompany.Plan(Company.Value, 2026));
        Command[] setup =
        [
            new CreateCustomer(Guid.NewGuid(), CustomerC, "Acme OÜ", EstonianPostingGroups.Domestic, 14, VatTreatment: PartyVatTreatment.Domestic),
            new CreateCustomer(Guid.NewGuid(), CustomerE, "Gamma OÜ", EstonianPostingGroups.Domestic, 14, VatTreatment: PartyVatTreatment.Domestic),
            .. givens,
            new CreateSchedule(Guid.NewGuid(), Schedule, "Contract billing", [new ScheduledStep("contract.run-billing", JsonElement.Parse("{}"))], new Recurrence("0 6 * * *", "Europe/Tallinn")),
        ];
        foreach (var command in setup)
        {
            Given(kernel, Person, CommandPlan.Of(command));
        }

        var builder = NewDayHost.CreateBuilder(["--environment=Testing"], modules);
        builder.WebHost.UseTestServer();
        builder.Services.AddSingleton<IKernel>(kernel);
        var app = builder.Build();
        app.MapNewDay();
        await app.StartAsync(Ct);
        return new World(app, kernel, clock);
    }

    /// <summary>C50 done: CT-1 billed and CT-8 refused by the 1 Nov occurrence.</summary>
    private static async Task<World> C50DoneAsync()
    {
        var world = await StartAsync(Ct1(), Ct8(), BlockE());
        Assert.Equal(ScheduleRunOutcome.Succeeded, (await world.TickAsync(Nov(1))).Outcome);
        return world;
    }

    // ---- C68 ----------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task C68_the_queue_has_one_waiting_item_for_ct_8_from_the_system_and_none_for_ct_1()
    {
        // [SCENARIO] C68
        await using var world = await C50DoneAsync();

        var item = Assert.Single(await world.ItemsAsync());

        Assert.Equal("contract-billing:CT-8", Str(item["id"]));
        Assert.Equal("Contract CT-8 not billed: The customer is blocked.", Str(item["title"]));
        Assert.Equal("customer.update", Str(item["command"]));
        Assert.Equal(("system", "Contract billing"), (Str(Obj(item["actor"])["kind"]), Str(Obj(item["actor"])["name"])));
        Assert.Equal(TickAt(Nov(1)), DateTimeOffset.Parse(Str(item["createdAt"]), CultureInfo.InvariantCulture));
        Assert.Equal("waiting", Str(item["status"]));
    }

    [Fact]
    public async Task C68_mcp_get_queue_answers_the_same_item()
    {
        await using var world = await C50DoneAsync();
        var rest = Assert.Single(await world.ItemsAsync());
        await using var mcp = await McpTestClient.ConnectAsync(world.App);

        var result = await mcp.CallAsync("get_queue", new JsonObject());

        Assert.False(result.IsError == true, McpTestClient.Text(result));
        var items = Arr(McpTestClient.Structured(result)["items"]).Select(Obj).Where(i => Str(i["id"]).StartsWith(ItemPrefix, StringComparison.Ordinal)).ToArray();
        Assert.True(JsonNode.DeepEquals(rest, Assert.Single(items)), $"MCP {items[0].ToJsonString()} must equal REST {rest.ToJsonString()}");
    }

    // ---- C54 ----------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task C54_the_queue_title_names_the_missing_rate_with_an_iso_date_and_the_item_goes_once_billed()
    {
        // [SCENARIO] C54: the USD rate 0.9 is valid only from 2 Nov.
        await using var world = await StartAsync(new CreateCurrency(Guid.NewGuid(), "USD", "US dollar", 2), new SetExchangeRate(Guid.NewGuid(), "USD", Nov(2), 0.9m), Ct1(), Contract("CT-5", CustomerC, Nov(1), 100.00m, "USD"));

        await world.TickAsync(Nov(1));

        var item = Assert.Single(await world.ItemsAsync());
        Assert.Equal("contract-billing:CT-5", Str(item["id"]));
        Assert.Equal("Contract CT-5 not billed: Currency USD has no exchange rate valid on 2026-11-01.", Str(item["title"]));
        Assert.Equal("currency.set-exchange-rate", Str(item["command"]));

        Assert.Equal(ScheduleRunOutcome.Succeeded, (await world.TickAsync(Nov(2))).Outcome);

        Assert.Empty(await world.ItemsAsync());
    }

    // ---- C58 ----------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task C58_a_systemic_refusal_refuses_the_occurrence_with_no_queue_item()
    {
        // [SCENARIO] C58, twelve: the occurrence is refused; a refused occurrence's item is #740, not this source's.
        var contracts = Enumerable.Range(1, 12).Select(n => (Command)Contract(FormattableString.Invariant($"CT-E{n:D2}"), CustomerE, Nov(1))).ToArray();
        await using var world = await StartAsync([.. contracts, BlockE()]);

        Assert.Equal(ScheduleRunOutcome.Refused, (await world.TickAsync(Nov(1))).Outcome);

        Assert.Empty(await world.ItemsAsync());
    }

    [Fact]
    public async Task C58_nine_refused_contracts_give_nine_queue_items()
    {
        var codes = Enumerable.Range(1, 9).Select(n => FormattableString.Invariant($"CT-E{n:D2}")).ToArray();
        await using var world = await StartAsync([.. codes.Select(c => (Command)Contract(c, CustomerE, Nov(1))), BlockE()]);

        Assert.Equal(ScheduleRunOutcome.Succeeded, (await world.TickAsync(Nov(1))).Outcome);

        Assert.Equal(codes.Select(c => ItemPrefix + c).Order(StringComparer.Ordinal).ToArray(), await world.ItemIdsAsync());
    }

    // ---- C64, C69, C70 ------------------------------------------------------------------------------------------------

    [Fact]
    public async Task C64_the_item_stays_for_a_description_change_goes_with_a_bill_from_change_and_comes_back_on_1_december()
    {
        // [SCENARIO] C64
        await using var world = await C50DoneAsync();

        world.Do(new UpdateContract(Guid.NewGuid(), "CT-8", Description: "Support plus"));
        Assert.Equal(["contract-billing:CT-8"], await world.ItemIdsAsync());

        world.Do(new UpdateContract(Guid.NewGuid(), "CT-8", BillFrom: Optional.Of((DateOnly?)new DateOnly(2026, 12, 1))));
        Assert.Empty(await world.ItemsAsync());

        Assert.Equal(ScheduleRunOutcome.Succeeded, (await world.TickAsync(new DateOnly(2026, 12, 1))).Outcome);
        var item = Assert.Single(await world.ItemsAsync());
        Assert.Equal("contract-billing:CT-8", Str(item["id"]));
        Assert.Equal(TickAt(new DateOnly(2026, 12, 1)), DateTimeOffset.Parse(Str(item["createdAt"]), CultureInfo.InvariantCulture));
    }

    [Fact]
    public async Task C69_billing_the_refused_period_removes_the_item_with_no_other_command()
    {
        // [SCENARIO] C69
        await using var world = await C50DoneAsync();
        world.Do(UnblockE());
        Assert.Single(await world.ItemsAsync());

        world.Do(new BillContractPeriod(Guid.NewGuid(), "CT-8", Nov(1), Nov(1)));

        Assert.Empty(await world.ItemsAsync());
    }

    [Fact]
    public async Task C70_three_daily_refusals_keep_one_item_created_at_the_first()
    {
        // [SCENARIO] C70
        await using var world = await StartAsync(Ct8(), BlockE());

        foreach (var day in new[] { 1, 2, 3 })
        {
            Assert.Equal(ScheduleRunOutcome.Succeeded, (await world.TickAsync(Nov(day))).Outcome);
        }

        var item = Assert.Single(await world.ItemsAsync());
        Assert.Equal("contract-billing:CT-8", Str(item["id"]));
        Assert.Equal(TickAt(Nov(1)), DateTimeOffset.Parse(Str(item["createdAt"]), CultureInfo.InvariantCulture));
    }

    [Fact]
    public async Task A_contract_has_exactly_one_queue_item_while_it_has_an_open_refusal_and_none_otherwise()
    {
        // Invariant of §9.6 over a scripted life of two refused contracts: after every step the queue's contract items are
        // exactly the contracts with an open refusal on their billing ledger.
        await using var world = await StartAsync(Ct1(), Ct8(), Contract("CT-9", CustomerE, Nov(1)), BlockE());
        string[] codes = ["CT-1", "CT-8", "CT-9"];
        async Task Check(string step)
        {
            var items = await world.ItemIdsAsync();
            var open = world.OpenRefusals(codes);
            Assert.True(open.SequenceEqual(items), $"After {step}: open {string.Join(",", open)}, items {string.Join(",", items)}");
        }

        await Check("start");
        await world.TickAsync(Nov(1));
        Assert.Equal(["contract-billing:CT-8", "contract-billing:CT-9"], await world.ItemIdsAsync());
        await Check("1 Nov");
        await world.TickAsync(Nov(2));
        await Check("2 Nov");
        world.Do(new UpdateContract(Guid.NewGuid(), "CT-9", BillFrom: Optional.Of((DateOnly?)new DateOnly(2026, 12, 1))));
        Assert.Equal(["contract-billing:CT-8"], await world.ItemIdsAsync());
        await Check("CT-9 bills from December");
        world.Do(UnblockE());
        await Check("E unblocked");
        await world.TickAsync(Nov(3));
        Assert.Empty(await world.ItemIdsAsync());
        await Check("3 Nov");
    }

    // ---- C60 (a) ------------------------------------------------------------------------------------------------------

    private static JsonObject RunPayload(JsonNode? refused) =>
        new() { ["commandId"] = Guid.NewGuid(), ["billingDate"] = "2026-11-01", ["refused"] = refused };

    [Theory]
    [InlineData("/commands/contract.run-billing", "[]")]
    [InlineData("/commands/contract.run-billing", "null")]
    [InlineData("/commands/contract.run-billing/simulate", "null")]
    [InlineData("/commands/contract.run-billing", """[{"code":"CT-1","errors":[{"code":"customer.blocked"}]}]""")]
    public async Task C60a_rest_refuses_a_payload_that_names_refused_even_as_null(string path, string refused)
    {
        // [SCENARIO] C60 (a), REST.
        await using var world = await StartAsync(Ct1(), Ct8(), BlockE());
        var log = world.Kernel.Log.Count;

        using var response = await PostAsync(world.Client, path, Payloads.Because(RunPayload(JsonNode.Parse(refused))));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var error = await SingleErrorAsync(response);
        Assert.Equal((ContractErrorCodes.InvalidPayload, "refused", ServerFilledAttribute.Rule), (error.Code, error.Field, error.Rule));
        Assert.Equal(log, world.Kernel.Log.Count);
    }

    [Fact]
    public async Task C60a_mcp_refuses_contract_run_billing_naming_refused_and_its_tool_has_no_refused()
    {
        // [SCENARIO] C60 (a), MCP.
        await using var world = await StartAsync(Ct1(), Ct8(), BlockE());
        await using var mcp = await McpTestClient.ConnectAsync(world.App);
        var tool = Assert.Single(await mcp.ListToolsAsync(), t => t.Name == "contract_run_billing");
        Assert.DoesNotContain("refused", JsonSerializer.Serialize(tool.InputSchema), StringComparison.OrdinalIgnoreCase);
        var log = world.Kernel.Log.Count;

        var result = await mcp.CallAsync("contract_run_billing", Payloads.Because(RunPayload(null)));

        Assert.True(result.IsError == true, McpTestClient.Text(result));
        var error = Obj(Assert.Single(Arr(McpTestClient.Structured(result)["errors"])));
        Assert.Equal((ContractErrorCodes.InvalidPayload, "refused", ServerFilledAttribute.Rule), ((string?)error["code"], (string?)error["field"], (string?)error["rule"]));
        Assert.Equal(log, world.Kernel.Log.Count);
    }
}

/// <summary>A throwaway PostgreSQL 17 server for the shipped-server test (Testcontainers; needs Docker).</summary>
public sealed class ContractBillingServerPostgres : PostgresFixture, IAsyncLifetime;

/// <summary>
/// Spec contracts §9 decision 1 and §9.6 (docs/system/components/Server.md): the shipped server registers
/// <see cref="ContractBillingInput"/> with a kernel factory, so its input pre-checks a run over all contracts. Built with
/// <c>ServerApp.Build</c> on a fresh PostgreSQL database (not started: the development seed does not run). Needs Docker.
/// </summary>
public sealed class ContractBillingServerAppTests(ContractBillingServerPostgres postgres) : IClassFixture<ContractBillingServerPostgres>
{
    private static readonly TenantId Tenant = new(new Guid("00000000-0000-0000-0000-0000000304a1"));
    private static readonly CompanyId Company = new(new Guid("00000000-0000-0000-0000-0000000304c1"));
    private static readonly CommandContext Person = new(Tenant, Company, new Actor("test-user", ActorKind.Person), Provenance: new Provenance("test"));
    private static readonly Guid CustomerC = new("00000000-0000-4000-8000-0000000304c1");
    private static readonly Guid CustomerE = new("00000000-0000-4000-8000-0000000304e1");

    private static ContractLine Line(decimal price) => new("Seat", 1m, price, EstonianPostingGroups.Services, EstonianTaxCategories.Standard);

    [Fact]
    public async Task The_shipped_server_registers_the_contract_billing_input_with_a_kernel_so_it_pre_checks()
    {
        var database = await postgres.CreateDatabaseAsync();
        await using var app = global::NewDay.Server.ServerApp.Build(
            ["--environment=Testing", $"--ConnectionStrings:{NewDayHost.DatabaseName}={database}", "--ExchangeRates:UseFixed=true"]);
        var kernel = app.Services.GetRequiredService<IKernel>();
        var company = await kernel.ExecuteAsync(Person, EstonianDemoCompany.Plan(Tenant, Company.Value, 2026), Ct);
        Assert.True(company.Committed && company.Succeeded, KernelJson.Canonical(company.Errors));
        Command[] givens =
        [
            new CreateCustomer(Guid.NewGuid(), CustomerC, "Acme OÜ", EstonianPostingGroups.Domestic, 14, VatTreatment: PartyVatTreatment.Domestic),
            new CreateCustomer(Guid.NewGuid(), CustomerE, "Gamma OÜ", EstonianPostingGroups.Domestic, 14, VatTreatment: PartyVatTreatment.Domestic),
            new CreateContract(Guid.NewGuid(), "CT-1", CustomerC, "Hosting", new DateOnly(2026, 11, 1), BillingInterval.Monthly, BillingTiming.InAdvance, [Line(49.90m)]),
            new CreateContract(Guid.NewGuid(), "CT-8", CustomerE, "Support", new DateOnly(2026, 11, 1), BillingInterval.Monthly, BillingTiming.InAdvance, [Line(100.00m)]),
            new UpdateCustomer(Guid.NewGuid(), CustomerE, Blocked: true),
        ];
        foreach (var command in givens)
        {
            var result = await kernel.ExecuteAsync(Person, CommandPlan.Of(command), Ct);
            Assert.True(result.Committed && result.Succeeded, $"{ContractNameAttribute.Of(command.GetType())} must commit; got {KernelJson.Canonical(result.Errors)}");
        }

        var input = Assert.Single(app.Services.GetServices<IScheduledInput>().OfType<ContractBillingInput>());
        var step = new RunContractBilling(DerivedIds.For(Tenant, "test-occurrence", "1"), default);

        var prepared = await input.PrepareAsync(
            new ScheduledInputRequest(Person, "contract-billing", 0, new DateTimeOffset(2026, 11, 1, 4, 0, 0, TimeSpan.Zero), new DateOnly(2026, 11, 1), step, (IStateStore)kernel),
            Ct);

        Assert.Empty(prepared.Errors);
        var run = Assert.IsType<RunContractBilling>(prepared.Command);
        Assert.True(run.Refused is { Count: > 0 }, "The shipped input must pre-check a run over all contracts and list CT-8 (registered with a kernel factory).");
        var listed = Assert.Single(run.Refused);
        Assert.Equal("CT-8", listed.Code);
        Assert.Equal((SalesErrors.CustomerBlocked, "customerId"), (Assert.Single(listed.Errors).Code, listed.Errors[0].Field));
    }
}
