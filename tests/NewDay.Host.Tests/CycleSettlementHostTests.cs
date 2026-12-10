using System.Collections.Concurrent;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using NewDay.Modules.Inventory;

namespace NewDay.Host.Tests;

/// <summary>
/// docs/specs/manufacturing.md, "Cyclic production (M3b)", erratum E61 (#522): the hosted <c>CostingService</c> runs the
/// period-end cycle settlement pass on its own schedule, so cycles settle in a running system and the close is not
/// left blocked. Today is the host clock's date in the company's time zone. A test module answers
/// <see cref="InventorySlots.CyclePlans"/> with one plan and records what the pass asked and sent. Needs Docker.
/// </summary>
public sealed class CycleSettlementHostTests(Postgres postgres) : IClassFixture<Postgres>
{
    private const string F = "FILTER";
    private const string Shop = "SHOP";

    /// <summary>23:30 UTC on 31 December: already 1 January in Tallinn (UTC+2).</summary>
    private static readonly DateTimeOffset Now = new(2026, 12, 31, 23, 30, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task E61_the_hosted_costing_service_settles_cycles_with_each_companys_today_in_its_time_zone()
    {
        var plans = new RecordingCyclePlans();
        var builder = NewDayHost.CreateBuilder(
            [
                "--environment=Testing",
                $"--ConnectionStrings:{NewDayHost.DatabaseName}={await postgres.CreateDatabaseAsync()}",
                "--Costing:PollInterval=00:00:00.100",
                "--Costing:CyclePassInterval=00:00:00.200",
            ],
            [.. global::NewDay.Server.Distribution.Modules(), plans]);
        builder.WebHost.UseTestServer();
        builder.Services.AddSingleton<TimeProvider>(new FixedTime(Now));
        await using var app = builder.Build();
        app.MapNewDay();
        await app.StartAsync(Ct);
        var kernel = Assert.IsType<PostgresKernel>(app.Services.GetRequiredService<IKernel>());

        var context = new CommandContext(new TenantId(Guid.NewGuid()), new CompanyId(Guid.NewGuid()), new Actor("person-1", ActorKind.Person));
        plans.Company = context.Company;
        foreach (var command in new Command[]
        {
            new CreateCompany(Guid.NewGuid(), context.Company.Value, "Demo OÜ", "12345678", "EUR", "EE", new DateOnly(2026, 1, 1), TimeZone: "Europe/Tallinn"),
            new ApplyCountryPack(Guid.NewGuid(), EstonianLocalizationModule.PackCode),
            new CreateItem(Guid.NewGuid(), F, "Filter", "PCS", "GOODS", ItemTracking.None, CostingMethod.Average),
            new CreateLocation(Guid.NewGuid(), Shop, "Shop"),
            new PostStockReceipt(Guid.NewGuid(), new DateOnly(2026, 12, 2), Shop, [new StockReceiptLine(F, 10m, 2.00m)]),
        })
        {
            var result = await kernel.ExecuteAsync(context, CommandPlan.Of(command), Ct);
            Assert.True(result.Committed, string.Join("; ", result.Errors.Select(e => e.Code)));
        }

        // Nobody sends cost.settle-cycle: the hosted pass does, once it has seen the company.
        var until = DateTimeOffset.UtcNow + TimeSpan.FromSeconds(10);
        while (plans.Sent.IsEmpty)
        {
            Assert.True(DateTimeOffset.UtcNow < until, "The hosted costing service sent no cost.settle-cycle within 10 s.");
            await Task.Delay(50, Ct);
        }

        Assert.Contains(new DateOnly(2027, 1, 1), plans.Asked);
        Assert.DoesNotContain(new DateOnly(2026, 12, 31), plans.Asked);
        var (sent, actor) = plans.Sent.First();
        Assert.Equal((RecordingCyclePlans.Key, new DateOnly(2026, 12, 1)), (sent.CycleKey, sent.Period));
        Assert.Equal(CostingWorker.Actor, actor);
    }

    /// <summary>A clock that always says <paramref name="now"/>; timers still run in real time.</summary>
    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    /// <summary>Answers the cycle plans of <see cref="Company"/> with one plan; records each today asked and each settlement sent.</summary>
    private sealed class RecordingCyclePlans : IModule, IChainedProvider<CyclePlanRequest, IReadOnlyList<CyclePlan>>, ICommandValidator<SettleCostCycle>
    {
        public const string Key = "HOST-CYCLE";

        private readonly Lock _gate = new();
        private CompanyId? _company;

        public CompanyId? Company
        {
            get
            {
                lock (_gate)
                {
                    return _company;
                }
            }

            set
            {
                lock (_gate)
                {
                    _company = value;
                }
            }
        }

        public ConcurrentBag<DateOnly> Asked { get; } = [];

        public ConcurrentQueue<(SettleCostCycle Command, Actor Actor)> Sent { get; } = new();

        public string Name => "test-recording-cycle-plans";

        public void Register(IModuleBuilder builder) => builder
            .Provide(InventorySlots.CyclePlans, this)
            .Validate<SettleCostCycle>(this);

        public IReadOnlyList<CyclePlan> Provide(CyclePlanRequest request, IReadOnlyList<CyclePlan> previous, IReadContext reads)
        {
            if (request.Company != Company)
            {
                return previous;
            }

            Asked.Add(request.Today);
            return [.. previous, new CyclePlan(Key, new DateOnly(2026, 12, 1), null, "host-test", null)];
        }

        public IEnumerable<TypedError> Validate(SettleCostCycle command, IReadContext reads)
        {
            if (command.CycleKey == Key)
            {
                Sent.Enqueue((command, reads.Context.Actor));
            }

            return [];
        }
    }
}
