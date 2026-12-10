using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.TestHost;
using NewDay.Contracts.Tests.Toy;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Contracts.Tests.JsonRead;
using static NewDay.Contracts.Tests.ToyHost;

namespace NewDay.Contracts.Tests;

/// <summary>
/// Spec currencies X28 (decision 15): ids the kernel derives are UUID version 8, and the gateway refuses version 8
/// command and plan ids from clients with <c>kernel.reserved-id</c>, on REST and MCP, before anything reaches the
/// kernel. Otherwise a client could send a command under a scheduled occurrence's plan id first and block that
/// occurrence for good. Clients use version 4 or 7.
/// </summary>
public sealed class ReservedIdTests
{
    private const string Code = "nightly-deposit";

    private static readonly DateTimeOffset Monday10 = new(2026, 11, 9, 10, 0, 0, TimeSpan.Zero);

    private static readonly DateTimeOffset Occurrence = new(2026, 11, 9, 16, 0, 0, TimeSpan.Zero);

    /// <summary>A UUID version 8 (RFC 9562 variant) that no kernel derivation produced.</summary>
    private static Guid Version8()
    {
        var bytes = Guid.NewGuid().ToByteArray(bigEndian: true);
        bytes[6] = (byte)((bytes[6] & 0x0F) | 0x80);
        bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80);
        var id = new Guid(bytes, bigEndian: true);
        Assert.Equal(8, id.Version);
        return id;
    }

    private static async Task<TypedError> ReservedAsync(HttpResponseMessage response)
    {
        Assert.NotEqual(System.Net.HttpStatusCode.OK, response.StatusCode);
        var body = JsonSerializer.Deserialize<ErrorResponse>(await response.Content.ReadAsStringAsync(Ct), ContractJson.Options);
        Assert.NotNull(body);
        return Assert.Single(body.Errors, e => e.Code == KernelErrorCodes.ReservedId);
    }

    [Fact]
    public async Task X28_a_command_with_a_version_8_command_id_is_refused_and_never_reaches_the_kernel()
    {
        var inner = ToyKernel();
        var spy = new SpyKernel(inner);
        var log = inner.Log.Count;
        await using var app = await StartAsync(spy);
        using var client = app.GetTestClient();

        using var response = await PostAsync(client, "/commands/toy.deposit", Payloads.Deposit(Version8(), "A-1", 5m));

        Assert.Equal("commandId", (await ReservedAsync(response)).Field);
        Assert.Empty(spy.Calls);
        Assert.Equal(log, inner.Log.Count);
    }

    [Fact]
    public async Task X28_a_plan_with_a_version_8_plan_id_is_refused()
    {
        var spy = new SpyKernel(ToyKernel());
        await using var app = await StartAsync(spy);
        using var client = app.GetTestClient();
        var plan = Payloads.Plan(Payloads.Step("toy.deposit", Payloads.Deposit(Guid.NewGuid(), "A-1", 5m)));
        plan["planId"] = Version8();

        using var response = await PostAsync(client, "/plans", plan);

        Assert.Equal("planId", (await ReservedAsync(response)).Field);
        Assert.Empty(spy.Calls);
    }

    [Fact]
    public async Task X28_a_plan_step_with_a_version_8_command_id_is_refused()
    {
        var spy = new SpyKernel(ToyKernel());
        await using var app = await StartAsync(spy);
        using var client = app.GetTestClient();

        using var response = await PostAsync(client, "/plans", Payloads.Plan(
            Payloads.Step("toy.deposit", Payloads.Deposit(Guid.NewGuid(), "A-1", 5m)),
            Payloads.Step("toy.deposit", Payloads.Deposit(Version8(), "A-1", 6m))));

        Assert.EndsWith("commandId", (await ReservedAsync(response)).Field, StringComparison.Ordinal);
        Assert.Empty(spy.Calls);
    }

    [Fact]
    public async Task X28_an_mcp_tool_call_with_a_version_8_command_id_is_an_error_and_runs_nothing()
    {
        var inner = ToyKernel();
        var spy = new SpyKernel(inner);
        await using var app = await StartAsync(spy);
        await using var mcp = await McpTestClient.ConnectAsync(app);

        var result = await mcp.CallAsync("toy_deposit", Payloads.Deposit(Version8(), "A-1", 5m));

        Assert.True(result.IsError, McpTestClient.Text(result));
        Assert.Contains(KernelErrorCodes.ReservedId, ErrorCodes(McpTestClient.Structured(result)));
        Assert.Empty(spy.Calls);
    }

    [Theory]
    [InlineData("0d3c6a8e-5f2b-4c1d-9e7a-112233445566")] // version 4
    [InlineData("01933b6e-7c5a-7d2e-8f10-112233445566")] // version 7
    public async Task X28_version_4_and_7_ids_are_accepted(string id)
    {
        var inner = ToyKernel();
        await using var app = await StartAsync(inner);
        using var client = app.GetTestClient();

        using var response = await PostAsync(client, "/commands/toy.deposit", Payloads.Deposit(Guid.Parse(id), "A-1", 5m));

        Assert.Equal(System.Net.HttpStatusCode.OK, response.StatusCode);
        Assert.True((await ResultAsync(response)).Committed);
    }

    [Fact]
    public async Task X28_a_client_cannot_claim_a_scheduled_occurrences_plan_id_and_the_occurrence_still_runs()
    {
        // [SCENARIO] X28: before 16:00 a client sends a deposit under the 16:00 occurrence's plan id. It is refused
        // kernel.reserved-id; at 16:00:30 the scheduler runs the occurrence as usual (not kernel.command-id-reused).
        var clock = new ManualClock(Monday10);
        var kernel = new InMemoryKernel(ModuleCatalog.Build([new ToyModule(), new SchedulerModule()]), clock)
            .DefineNumberSeries(new NumberSeriesDefinition(ToyModule.InvoiceSeries, "INV-", 4))
            .Seed(ToyModule.Account("A-1"), new AccountOpened("A-1", "Alice", AccountKind.Current));
        var context = new CommandContext(DevelopmentCallerContext.Tenant, DevelopmentCallerContext.Company, new Actor("person-3", ActorKind.Person));
        var saved = kernel.Execute(context, CommandPlan.Of(new CreateSchedule(
            Guid.NewGuid(),
            Code,
            "Nightly deposit",
            [new ScheduledStep("toy.deposit", JsonSerializer.SerializeToElement(new JsonObject { ["accountNo"] = "A-1", ["amount"] = 10 }))],
            new Recurrence("0 17 * * 1-5", "Europe/Berlin"))));
        Assert.True(saved.Succeeded, "Test setup: the schedule must save; got " + string.Join("; ", saved.Errors.Select(e => e.Code)));
        var planId = Schedules.PlanId(DevelopmentCallerContext.Tenant, DevelopmentCallerContext.Company, Code, Occurrence);

        await using (var app = await StartAsync(kernel))
        {
            using var client = app.GetTestClient();
            clock.Now = Occurrence.AddMinutes(-5);
            using var response = await PostAsync(client, "/commands/toy.deposit", Payloads.Deposit(planId, "A-1", 1m));
            Assert.Equal("commandId", (await ReservedAsync(response)).Field);
        }

        clock.Now = Occurrence.AddSeconds(30);
        var runner = new ScheduleRunner(kernel, kernel.Catalog, kernel, kernel, new AllowAll(), clock);
        var report = Assert.Single(await runner.RunDueAsync(DevelopmentCallerContext.Tenant, Ct));

        Assert.Equal((Occurrence, ScheduleRunOutcome.Succeeded, (Guid?)planId), (report.Occurrence, report.Outcome, report.PlanId));
        Assert.Equal(10m, kernel.State<ToyAccount>(ToyModule.Account("A-1"))!.Balance);
    }

    private sealed class ManualClock(DateTimeOffset start) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = start;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class AllowAll : ISchedulePrincipals
    {
        public Task<AccessDecision> AuthorizeAsync(TenantId tenant, CompanyId company, Actor runAs, Actor? onBehalfOf, string contractName, CancellationToken cancellationToken = default) =>
            Task.FromResult(AccessDecision.Allow(new CommandContext(tenant, company, runAs, OnBehalfOf: onBehalfOf)));
    }
}
