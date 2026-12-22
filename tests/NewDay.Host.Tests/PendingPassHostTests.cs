using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NewDay.Host.Identity;
using NewDay.Host.Tests.Identity.InviteLinks;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using NewDay.Modules.Inventory;
using Npgsql;

namespace NewDay.Host.Tests;

/// <summary>
/// docs/specs/costing.md, "Pending items are tried again" (#924, #927), in the server's own host: the pass takes the companies of the
/// tenants the host serves, each as its own tenant, and whatever fails or is refused on an event or in a pass is logged by item and
/// location. In every test receipts of FILTER wait to be costed and the costing subscriber has passed their events. Needs Docker.
/// </summary>
public sealed class PendingPassHostTests(Postgres postgres) : IClassFixture<Postgres>
{
    private const string F = "FILTER";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_pass_takes_the_companies_of_the_tenants_the_host_serves_each_as_its_own_tenant()
    {
        // In Testing one database may hold several tenants (#449). The host serves those of its identity store: the seeded one and
        // the one added here. The third company's tenant is not among them; its id sorts first, so a pass that took it would take
        // it before the others.
        var stranger = Context(Guid.NewGuid(), 1);
        CommandContext[] served = [Context(DevTenant.TenantId, 2), Context(Guid.NewGuid(), 3)];
        var database = await PendingAsync([stranger, .. served], "SHOP");
        await using var app = await StartAsync(database, "00:00:00.200");
        await using (var scope = app.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
            db.Tenants.Add(new TenantRecord { Id = served[1].Tenant.Value, Slug = "contoso", Name = "Contoso Ltd" });
            await db.SaveChangesAsync(Ct);
        }

        var kernel = KernelOf(app);
        await UntilAsync(async () => await PositionAsync(kernel, served[0], "SHOP") == 1 && await PositionAsync(kernel, served[1], "SHOP") == 1, "The served companies were not costed");

        Assert.Equal(0L, await PositionAsync(kernel, stranger, "SHOP"));
        var batches = (await kernel.ReadLogAsync(Ct)).Where(e => e.Event is CostApplied).Select(e => e.CommandId).ToArray();
        Assert.Equal(
            served.Select(c => (c.Tenant, c.Company)),
            (await kernel.FindAuditAsync(default, batches, Ct)).Select(a => (a.Tenant, a.Company)).OrderBy(a => a.Company.Value));
        await app.StopAsync(Ct);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Whatever_fails_or_is_refused_on_one_event_or_in_one_pass_is_logged_and_the_rest_is_costed(bool byEvent)
    {
        // BAD-1 and BAD-2 throw, NO is refused, FINE is fine. One period event, with no pass, or the pass at the start, with no event.
        var context = Context(DevTenant.TenantId, 1);
        var database = await PendingAsync([context], "BAD-1", "NO", "FINE", "BAD-2");
        var logs = new CapturedLogs();
        await using var app = await StartAsync(database, byEvent ? "00:00:00" : "01:00:00", logs, new Trouble());
        var kernel = KernelOf(app);
        if (byEvent)
        {
            await RunAsync(kernel, context, new SoftClosePeriod(Guid.NewGuid(), new DateOnly(2026, 11, 1), ["cost.adjust"]));
        }

        string[] Of(string level) => [.. logs.Messages.Where(m => m.StartsWith($"[{level} NewDay.Modules.Inventory.CostingService]", StringComparison.Ordinal))];
        int Costed() => Of("Information").Count(m => m.Contains("the pass over pending items costed 1 batch(es)", StringComparison.Ordinal));
        await UntilAsync(() => Task.FromResult(Of("Error").Length >= 2 && Of("Warning").Length >= 1 && (byEvent || Costed() >= 1)), "The failures and what was costed were not logged");

        var where = byEvent ? "failed on period.soft-closed" : "failed in the pass over pending items";
        Assert.Collection(
            Of("Error"),
            m => Assert.Contains($"{F} at BAD-1 {where}", m, StringComparison.Ordinal),
            m => Assert.Contains($"{F} at BAD-2 {where}", m, StringComparison.Ordinal));
        Assert.Contains($"cost.adjust for {F} at NO, versions 1–1, was refused test.refused", Assert.Single(Of("Warning")), StringComparison.Ordinal);
        Assert.Equal(byEvent ? 0 : 1, Costed());
        Assert.Equal((0L, 0L, 1L, 0L), (await PositionAsync(kernel, context, "BAD-1"), await PositionAsync(kernel, context, "NO"), await PositionAsync(kernel, context, "FINE"), await PositionAsync(kernel, context, "BAD-2")));
        await app.StopAsync(Ct);
    }

    // --- the kit --------------------------------------------------------------------------------------------------------------

    /// <summary>A person of the tenant in a company of its own; the companies' ids sort by <paramref name="company"/>.</summary>
    private static CommandContext Context(Guid tenant, int company) =>
        new(new TenantId(tenant), new CompanyId(new Guid(company, 0, 0, new byte[8])), new Actor("person-1", ActorKind.Person));

    /// <summary>A database in which each company received 10 FILTER at each location, and the costing subscriber has passed all of it.</summary>
    private async Task<string> PendingAsync(CommandContext[] contexts, params string[] locations)
    {
        var database = await postgres.CreateDatabaseAsync();
        await using var kernel = await PostgresKernel.CreateAsync(database, global::NewDay.Server.Distribution.Modules(), new PostgresKernelOptions(), Ct);
        foreach (var context in contexts)
        {
            await RunAsync(
                kernel,
                context,
                [
                    new CreateCompany(Guid.NewGuid(), context.Company.Value, "Demo OÜ", "12345678", "EUR", "EE", new DateOnly(2026, 1, 1)),
                    new ApplyCountryPack(Guid.NewGuid(), EstonianLocalizationModule.PackCode),
                    new CreateItem(Guid.NewGuid(), F, "Filter", "PCS", "GOODS", ItemTracking.None, CostingMethod.Fifo),
                    .. locations.Select(l => new CreateLocation(Guid.NewGuid(), l, l)),
                    .. locations.Select(l => new PostStockReceipt(Guid.NewGuid(), new DateOnly(2026, 11, 2), l, [new StockReceiptLine(F, 10m, 2.00m)])),
                ]);
        }

        await using var source = NpgsqlDataSource.Create(database);
        await using var passed = source.CreateCommand(
            """
            INSERT INTO subscriber_position (name, tx_id, position, updated_at)
            SELECT 'inventory.costing', tx_id, position, clock_timestamp() FROM event ORDER BY tx_id DESC, position DESC LIMIT 1
            """);
        Assert.Equal(1, await passed.ExecuteNonQueryAsync(Ct));
        return database;
    }

    private static async Task<WebApplication> StartAsync(string database, string pass, ILoggerProvider? logs = null, params IModule[] extra)
    {
        var builder = NewDayHost.CreateBuilder(
            [
                "--environment=Testing", $"--ConnectionStrings:{NewDayHost.DatabaseName}={database}",
                "--Costing:PollInterval=00:00:00.050", "--Costing:CyclePassInterval=00:00:00", $"--Costing:PendingPassInterval={pass}",
            ],
            [.. global::NewDay.Server.Distribution.Modules(), .. extra]);
        builder.WebHost.UseTestServer();
        if (logs is not null)
        {
            builder.Logging.AddProvider(logs);
        }

        var app = builder.Build();
        app.MapNewDay();
        await app.StartAsync(Ct);
        return app;
    }

    private static PostgresKernel KernelOf(WebApplication app) => Assert.IsType<PostgresKernel>(app.Services.GetRequiredService<IKernel>());

    private static async Task RunAsync(PostgresKernel kernel, CommandContext context, params Command[] commands)
    {
        foreach (var command in commands)
        {
            var result = await kernel.ExecuteAsync(context, CommandPlan.Of(command), Ct);
            Assert.True(result.Committed, $"{ContractNameAttribute.Of(command.GetType())}: {string.Join("; ", result.Errors.Select(e => e.Code))}");
        }
    }

    private static async Task<long> PositionAsync(PostgresKernel kernel, CommandContext context, string location) =>
        ((await kernel.GetStateAsync(context.Tenant, InventoryStreams.Cost(context.Company, F, location), Ct))?.State as CostState)?.Position ?? 0;

    private static async Task UntilAsync(Func<Task<bool>> done, string otherwise)
    {
        for (var until = DateTimeOffset.UtcNow.AddSeconds(30); !await done(); await Task.Delay(50, Ct))
        {
            Assert.True(DateTimeOffset.UtcNow < until, otherwise + " within 30 s.");
        }
    }

    /// <summary>A module whose <c>cost.adjust</c> validator throws at BAD-1 and BAD-2 and refuses at NO.</summary>
    private sealed class Trouble : IModule, ICommandValidator<AdjustCost>
    {
        public string Name => "test-cost-trouble";

        public void Register(IModuleBuilder builder) => builder.Validate<AdjustCost>(this);

        public IEnumerable<TypedError> Validate(AdjustCost command, IReadContext reads) => command.LocationCode switch
        {
            "BAD-1" or "BAD-2" => throw new InvalidOperationException("injected"),
            "NO" => [new TypedError("test.refused", "Refused by the test.")],
            _ => [],
        };
    }
}
