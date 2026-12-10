using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using static NewDay.Modules.Orders.Tests.NumberingRules.NumberingKit;
using static NewDay.Modules.Orders.Tests.OrdersTestData;
using static NewDay.Modules.Orders.Tests.SalesOrdersTestData;

namespace NewDay.Modules.Orders.Tests.NumberingRules;

/// <summary>
/// docs/specs/reservation-due-date-numbering-rules.md on PostgreSQL 17 (Testcontainers; every test makes its own database;
/// needs Docker): RDN75 (concurrent member definitions in two families, one company), RDN85 (100 concurrent orders in two
/// series with retries: gapless and unique, RDN206), RDN89 (a toy-series record that moves between the phases reruns the
/// order, RDN210) and RDN90 (a number-only conflict reruns under the series lock and keeps the series). A second kernel on
/// the same database commits between phase 1 and phase 2 of the target's first attempt where the scenario needs an
/// interleaving.
/// </summary>
public sealed class NumberingPostgresTests(OrdersPostgres postgres) : IClassFixture<OrdersPostgres>, IAsyncDisposable
{
    private readonly List<PostgresKernel> _kernels = [];
    private readonly NumberingSpy _spy = new();
    private readonly Between _between = new();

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

    public async ValueTask DisposeAsync()
    {
        foreach (var kernel in _kernels)
        {
            await kernel.DisposeAsync();
        }
    }

    private static async Task<ExecutionResult> OkAsync(IKernel kernel, Command command, CommandContext? context = null)
    {
        var result = await kernel.ExecuteAsync(context ?? Person, CommandPlan.Of(command), Ct);
        Assert.True(result.Committed && result.Succeeded, $"{ContractNameAttribute.Of(command.GetType())}: {Json(result.Errors)}");
        return result;
    }

    /// <summary>G-NUM (with G-TOY-NUM) on a new database: the kernel that runs the givens and the kernel under test (with the hook).</summary>
    private async Task<(PostgresKernel Other, PostgresKernel Target)> GNumAsync(params Command[] more)
    {
        var database = await postgres.CreateDatabaseAsync();
        var other = await PostgresKernel.CreateAsync(database, ModulesWith(_spy), new PostgresKernelOptions(), Ct);
        _kernels.Add(other);
        var givens = SalesGivens();
        await OkAsync(other, givens[0]);
        await OkAsync(other, PendingNumbering.IndexPrefixes(Id(), []), HostContext(Company));
        foreach (var command in givens.Skip(1).Concat(more))
        {
            await OkAsync(other, command);
        }

        var target = await PostgresKernel.CreateAsync(database, ModulesWith(_spy), new PostgresKernelOptions { Hooks = _between.Hooks }, Ct);
        _kernels.Add(target);
        return (other, target);
    }

    /// <summary>RDN84 on PostgreSQL: SO.SHOP, <c>toy-series/{A}:SHOP</c> = SO.SHOP (version 1), bound to toy.by-location.</summary>
    private async Task<(PostgresKernel Other, PostgresKernel Target)> Rdn84Async()
    {
        var kernels = await GNumAsync(Define("SO.SHOP", "SO-SHOP-"), new SetToySeries(Id(), Shop, "SO.SHOP"), new SetRuleBinding(Id(), Slot, NumberingToys.ByLocation));
        _spy.Reset();
        return kernels;
    }

    // ==== RDN75 ===============================================================================================================

    [Fact]
    public async Task RDN75_a_member_committed_between_the_phases_makes_the_other_family_rerun_and_be_refused_prefix_collides()
    {
        // [SCENARIO] RDN75: both definitions read and write number-series.prefixes/{A}; the second reruns against it.
        var (other, target) = await GNumAsync();
        var reruns = target.Reruns;
        var so = Define("SO.B", "A-");
        _between.Target = so.CommandId;
        _between.Action = ct => OkAsync(other, Define("SI.A", "A-"));

        var result = await target.ExecuteAsync(Person, CommandPlan.Of(so), Ct);

        Assert.False(result.Committed);
        var error = Assert.Single(result.Errors);
        Assert.Equal((PendingNumbering.PrefixCollides, "prefix", "SI.A"), (error.Code, error.Field, ArgOf(error, "series")));
        Assert.Equal(0, _between.Attempts[0]);
        Assert.True(target.Reruns > reruns, "The prefixes record the definition read changed between the phases, so the kernel must decide again.");
    }

    [Fact]
    public async Task RDN75_two_concurrent_definitions_with_one_prefix_commit_exactly_one()
    {
        // [SCENARIO] RDN75 without an arranged interleaving.
        var (other, target) = await GNumAsync();

        var results = await Task.WhenAll(
            Task.Run(() => other.ExecuteAsync(Person, CommandPlan.Of(Define("SI.A", "A-")), Ct), Ct),
            Task.Run(() => target.ExecuteAsync(Person, CommandPlan.Of(Define("SO.B", "A-")), Ct), Ct));

        Assert.Single(results, r => r.Committed);
        var refused = Assert.Single(results, r => !r.Committed);
        Assert.Equal(PendingNumbering.PrefixCollides, Assert.Single(refused.Errors).Code);
    }

    // ==== RDN85 ===============================================================================================================

    [Fact]
    public async Task RDN85_fifty_SHOP_and_fifty_MAIN_orders_created_concurrently_with_retries_are_gapless_and_unique_per_series()
    {
        // [SCENARIO] RDN85, [INVARIANT] RDN206 under concurrency and retries: two kernels, 100 orders at once, then every
        // tenth sent again with its command id (an idempotent retry: no second number).
        var (other, target) = await Rdn84Async();
        var orders = Enumerable.Range(0, 100).Select(i => (Location: i % 2 == 0 ? Shop : Main, Command: OrderAt(i % 2 == 0 ? Shop : Main))).ToArray();

        var results = await Task.WhenAll(orders.Select((o, i) =>
            Task.Run(() => (i % 3 == 0 ? other : target).ExecuteAsync(Person, CommandPlan.Of(o.Command), Ct), Ct)));
        var retries = await Task.WhenAll(orders.Where((_, i) => i % 10 == 0).Select(o =>
            Task.Run(() => target.ExecuteAsync(Person, CommandPlan.Of(o.Command), Ct), Ct)));

        Assert.All(results, r => Assert.True(r.Committed, Json(r.Errors)));
        Assert.All(retries, r => Assert.True(r.Duplicate || r.Numbers.Count == 0 || results.Any(x => x.Numbers.SequenceEqual(r.Numbers)), "A retry must not draw a new number."));
        var drawn = results.Select(r => Drawn(r)).ToArray();
        Assert.Equal(
            Enumerable.Range(1, 50).Select(i => "SO-SHOP-" + i).Order(StringComparer.Ordinal),
            drawn.Where(d => d.Series == "SO.SHOP").Select(d => d.Value).Order(StringComparer.Ordinal));
        Assert.Equal(
            Enumerable.Range(1, 50).Select(i => "SO-" + i).Order(StringComparer.Ordinal),
            drawn.Where(d => d.Series == "SO").Select(d => d.Value).Order(StringComparer.Ordinal));
        for (var i = 0; i < orders.Length; i++)
        {
            Assert.Equal(orders[i].Location == Shop ? "SO.SHOP" : "SO", drawn[i].Series);
        }

        Assert.Equal(50L, await target.LastNumberAsync(Person.Tenant, Company, "SO.SHOP", Ct));
        Assert.Equal(50L, await target.LastNumberAsync(Person.Tenant, Company, "SO", Ct));
    }

    // ==== RDN89 ===============================================================================================================

    [Fact]
    public async Task RDN89_the_toy_series_record_moving_to_SO_between_the_phases_reruns_the_order_which_is_numbered_SO_1()
    {
        // [SCENARIO] RDN89 and RDN210's "changing any before commit reruns it".
        var (other, target) = await Rdn84Async();
        var reruns = target.Reruns;
        var order = OrderAt(Shop);
        _between.Target = order.CommandId;
        _between.Action = ct => OkAsync(other, new SetToySeries(Id(), Shop, "SO"));

        var result = await target.ExecuteAsync(Person, CommandPlan.Of(order), Ct);

        Assert.True(result.Committed, Json(result.Errors));
        Assert.True(target.Reruns > reruns, "The toy-series record the decision read changed between the phases, so the kernel must decide again.");
        Assert.Contains(NumberingToys.SeriesOf(Company, Shop) + "@2", Reads(result));
        Assert.Equal(("SO", "SO-1"), (Drawn(result).Series, Drawn(result).Value));
        Assert.Equal(0L, await target.LastNumberAsync(Person.Tenant, Company, "SO.SHOP", Ct) ?? 0L);
    }

    [Fact]
    public async Task RDN89_the_binding_moving_between_the_phases_reruns_the_order_under_the_new_provider()
    {
        // [INVARIANT] RDN210 for the binding stream itself.
        var (other, target) = await Rdn84Async();
        var order = OrderAt(Shop);
        _between.Target = order.CommandId;
        _between.Action = ct => OkAsync(other, new SetRuleBinding(Id(), Slot, RuleBindings.BuiltIn));

        var result = await target.ExecuteAsync(Person, CommandPlan.Of(order), Ct);

        Assert.True(result.Committed, Json(result.Errors));
        Assert.Contains(BindingOf(Company) + "@2", Reads(result));
        Assert.Equal(("SO", "SO-1"), (Drawn(result).Series, Drawn(result).Value));
    }

    // ==== RDN90 ===============================================================================================================

    [Fact]
    public async Task RDN90_a_number_only_conflict_reruns_under_the_series_lock_and_keeps_the_series()
    {
        // [SCENARIO] RDN90 (decision 18): the other kernel draws SO-SHOP-1 between the phases; only the number read changed,
        // so the target keeps SO.SHOP and draws the next sequence.
        var (other, target) = await Rdn84Async();
        var order = OrderAt(Shop);
        _between.Target = order.CommandId;
        _between.Action = ct => OkAsync(other, OrderAt(Shop));

        var result = await target.ExecuteAsync(Person, CommandPlan.Of(order), Ct);

        Assert.True(result.Committed, Json(result.Errors));
        Assert.Equal(("SO.SHOP", 2L, "SO-SHOP-2"), (Drawn(result).Series, Drawn(result).Sequence, Drawn(result).Value));
        Assert.Contains(NumberingToys.SeriesOf(Company, Shop) + "@1", Reads(result));
        Assert.Equal(2L, await target.LastNumberAsync(Person.Tenant, Company, "SO.SHOP", Ct));
        Assert.Equal(0L, await target.LastNumberAsync(Person.Tenant, Company, "SO", Ct) ?? 0L);
    }
}
