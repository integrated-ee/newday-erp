using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using static NewDay.Modules.Orders.Tests.OrdersTestData;
using static NewDay.Modules.Orders.Tests.PriceRules.PriceKit;

namespace NewDay.Modules.Orders.Tests.PriceRules;

/// <summary>
/// docs/specs/price-rules.md §6 on PostgreSQL: PR42 (a price-list record that changes between the order's phases
/// conflicts its read set and the kernel reruns it at the new price) and PR43 (the same for the binding), and PR106's
/// second half (changing a stream the decision read reruns the command). A second kernel on the same database commits
/// between phase 1 and phase 2 of the order's first attempt. Needs Docker (Testcontainers); every test makes its own
/// database.
/// </summary>
public sealed class PricePostgresTests(OrdersPostgres postgres) : IClassFixture<OrdersPostgres>, IAsyncDisposable
{
    private readonly List<PostgresKernel> _kernels = [];

    /// <summary>Runs <see cref="Action"/> between the phases of <see cref="Target"/>'s first attempt.</summary>
    private sealed class Between
    {
        public Guid Target { get; set; }

        public Func<CancellationToken, Task>? Action { get; set; }

        public List<int> Attempts { get; } = [];

        public KernelTestHooks Hooks => new()
        {
            BetweenPhases = async (plan, attempt, ct) =>
            {
                if (plan.PlanId != Target)
                {
                    return;
                }

                lock (Attempts)
                {
                    Attempts.Add(attempt);
                }

                if (attempt == 0 && Action is { } action)
                {
                    await action(ct);
                }
            },
        };
    }

    private readonly Between _between = new();

    public async ValueTask DisposeAsync()
    {
        foreach (var kernel in _kernels)
        {
            await kernel.DisposeAsync();
        }
    }

    private async Task<PostgresKernel> KernelAsync(string connectionString, PostgresKernelOptions? options = null)
    {
        var kernel = await PostgresKernel.CreateAsync(connectionString, PriceModules(new PriceSpy()), options ?? new PostgresKernelOptions(), Ct);
        _kernels.Add(kernel);
        return kernel;
    }

    private static async Task OkAsync(PostgresKernel kernel, Command command)
    {
        var result = await kernel.ExecuteAsync(Person, CommandPlan.Of(command), Ct);
        Assert.True(result.Committed && result.Succeeded, $"{ContractNameAttribute.Of(command.GetType())}: {Json(result.Errors)}");
    }

    /// <summary>PR10's given on PostgreSQL: G-PRICE, <c>sales.price</c> bound to toy.list-price, W listed at 20.00 EUR (version 1).</summary>
    private async Task<(PostgresKernel Other, PostgresKernel Target)> Pr10Async()
    {
        var connectionString = await postgres.CreateDatabaseAsync();
        var other = await KernelAsync(connectionString);
        foreach (var command in PriceGivens())
        {
            await OkAsync(other, command);
        }

        await OkAsync(other, new SetRuleBinding(Id(), SalesSlot, PriceToys.ListPrice));
        await OkAsync(other, new SetToyPrice(Id(), W, 20.00m, "EUR"));
        var target = await KernelAsync(connectionString, new PostgresKernelOptions { Hooks = _between.Hooks });
        return (other, target);
    }

    private static SalesOrderLine OnlyLine(ExecutionResult result)
    {
        Assert.True(result.Committed, Json(result.Errors));
        return Assert.Single(SalesLines(result));
    }

    [Fact]
    public async Task PR42_a_price_list_change_before_the_order_commits_reruns_it_at_the_new_price()
    {
        // [SCENARIO] PR42
        var (other, target) = await Pr10Async();
        var order = SalesOrder(Nov(12), SLine(W, 8m));
        _between.Target = order.CommandId;
        _between.Action = async ct => Assert.True((await other.ExecuteAsync(Person, CommandPlan.Of(new SetToyPrice(Id(), W, 21.00m, "EUR")), ct)).Committed);
        var reruns = target.Reruns;

        var result = await target.ExecuteAsync(Person, CommandPlan.Of(order), Ct);

        var line = OnlyLine(result);
        Assert.Equal((21.000000m, 168.00m, PriceToys.ListPrice), (line.UnitPrice, line.Amount, PendingPrice.PriceRuleOf(line)));
        Assert.True(target.Reruns > reruns, "The price record read in phase 1 changed before phase 2, so the order must rerun.");
        var toyPrice = PriceToys.PriceOf(A, W);
        var audit = Assert.Single(await target.FindAuditAsync(Person.Tenant, [order.CommandId], Ct));
        Assert.Contains(audit.Reads, r => r.Stream == toyPrice && r.Version == 2);
        Assert.DoesNotContain(audit.Reads, r => r.Stream == toyPrice && r.Version == 1);
        var created = (await target.ReadLogAsync(Ct)).Select(e => e.Event).OfType<SalesOrderCreated>().ToArray();
        Assert.Equal([21.000000m], created.SelectMany(c => c.Lines).Select(l => l.UnitPrice));
    }

    [Fact]
    public async Task PR43_a_binding_change_before_the_order_commits_reruns_it_on_the_new_provider()
    {
        // [SCENARIO] PR43
        var (other, target) = await Pr10Async();
        var order = SalesOrder(Nov(12), SLine(W, 8m));
        _between.Target = order.CommandId;
        _between.Action = async ct => Assert.True((await other.ExecuteAsync(Person, CommandPlan.Of(new SetRuleBinding(Id(), SalesSlot, PriceToys.QuantityBreak)), ct)).Committed);
        var reruns = target.Reruns;

        var result = await target.ExecuteAsync(Person, CommandPlan.Of(order), Ct);

        var line = OnlyLine(result);
        Assert.Equal((20.000000m, PriceToys.QuantityBreak), (line.UnitPrice, PendingPrice.PriceRuleOf(line)));
        // The kernel reruns a conflict inside phase 2 (no new attempt), so the rerun shows in Reruns, as PR42.
        Assert.True(target.Reruns > reruns, "The binding read in phase 1 changed before phase 2, so the order must rerun.");
        var audit = Assert.Single(await target.FindAuditAsync(Person.Tenant, [order.CommandId], Ct));
        Assert.Contains(audit.Reads, r => r.Stream == RuleBindings.RecordOf(A, SalesSlot) && r.Version == 2);
    }

    [Fact]
    public async Task PR106_an_unrelated_change_between_the_phases_does_not_rerun_a_price_ruled_order()
    {
        // The read set holds exactly what decided: a price record of another item is not in it, so no rerun.
        var (other, target) = await Pr10Async();
        var order = SalesOrder(Nov(12), SLine(W, 8m));
        _between.Target = order.CommandId;
        _between.Action = async ct => Assert.True((await other.ExecuteAsync(Person, CommandPlan.Of(new SetToyPrice(Id(), K, 9.00m, "EUR")), ct)).Committed);
        var reruns = target.Reruns;

        var result = await target.ExecuteAsync(Person, CommandPlan.Of(order), Ct);

        Assert.Equal(20.000000m, OnlyLine(result).UnitPrice);
        Assert.Equal(reruns, target.Reruns);
    }
}
