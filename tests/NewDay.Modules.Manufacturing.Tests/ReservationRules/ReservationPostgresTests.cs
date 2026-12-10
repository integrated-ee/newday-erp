using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;
using static NewDay.Modules.Manufacturing.Tests.ReservationRules.ReservationKit;

namespace NewDay.Modules.Manufacturing.Tests.ReservationRules;

/// <summary>
/// docs/specs/reservation-due-date-numbering-rules.md RDN24 and RDN25 on PostgreSQL 17 (Testcontainers; every test makes
/// its own database; needs Docker): a provider read that changes between the phases reruns the release (RDN24, and
/// RDN210's "changing any before commit reruns it"), and unbound releases racing for one stock stream serialise, the first
/// commit taking the stock (RDN25, as MF240). A second kernel on the same database commits between phase 1 and phase 2 of
/// the target's first attempt.
/// </summary>
public sealed class ReservationPostgresTests(ManufacturingPostgres postgres) : IClassFixture<ManufacturingPostgres>, IAsyncDisposable
{
    private readonly List<PostgresKernel> _kernels = [];
    private readonly ReservationSpy _spy = new();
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

    private static async Task<ExecutionResult> OkAsync(IKernel kernel, Command command)
    {
        var result = await kernel.ExecuteAsync(P, CommandPlan.Of(command), Ct);
        Assert.True(result.Committed && result.Succeeded, $"{ContractNameAttribute.Of(command.GetType())}: {Json(result.Errors)}");
        return result;
    }

    /// <summary>G-RES on a new database: the kernel that runs the givens, and the kernel under test (with the hook).</summary>
    private async Task<(PostgresKernel Other, PostgresKernel Target, string Mo91, string Mo92)> GResAsync()
    {
        var database = await postgres.CreateDatabaseAsync();
        var other = await PostgresKernel.CreateAsync(database, ModulesWith(_spy), new PostgresKernelOptions(), Ct);
        _kernels.Add(other);
        foreach (var command in CoilGivens(Company))
        {
            await OkAsync(other, command);
        }

        var numbers = new List<string>();
        foreach (var order in GResOrders())
        {
            numbers.Add(No(await OkAsync(other, order), MoSeries));
        }

        var target = await PostgresKernel.CreateAsync(database, ModulesWith(_spy), new PostgresKernelOptions { Hooks = _between.Hooks }, Ct);
        _kernels.Add(target);
        return (other, target, numbers[0], numbers[1]);
    }

    private static async Task<ReservationState?> ReservationAsync(PostgresKernel kernel, string orderNo) =>
        (await kernel.GetStateAsync(P.Tenant, InventoryM2Streams.Reservation(Company, Coil1000, Plant, orderNo, 1), Ct))?.State as ReservationState;

    // ==== RDN24 ===============================================================================================================

    [Fact]
    public async Task RDN24_the_priority_record_moving_between_the_phases_reruns_the_release_which_then_reserves_30()
    {
        // [SCENARIO] RDN24: RDN10 on PostgreSQL.
        var (other, target, mo91, _) = await GResAsync();
        await OkAsync(other, new SetRuleBinding(Id(), Slot, ReservationToys.Priority));
        await OkAsync(other, new SetToyPriority(Id(), mo91, true));
        var reruns = target.Reruns;
        var release = ReleaseOf(mo91);
        _between.Target = release.CommandId;
        _between.Action = ct => OkAsync(other, new SetToyPriority(Id(), mo91, false));

        var result = await target.ExecuteAsync(P, CommandPlan.Of(release), Ct);

        Assert.True(result.Committed, Json(result.Errors));
        Assert.Equal(0, _between.Attempts[0]);
        Assert.True(target.Reruns > reruns, "The toy-priority record the decision read changed between the phases, so the kernel must decide again.");
        Assert.Contains(ReservationToys.PriorityOf(Company, mo91) + "@2", Reads(result));
        Assert.Equal(30m, (await ReservationAsync(target, mo91))!.Quantity);
        var e = Assert.Single(Emitted<ProductionMaterialReserved>(result));
        Assert.Equal((30m, 0m, (string?)ReservationToys.Priority), (e.Quantity, e.Shortage, PendingReservation.RuleOf(e)));
    }

    [Fact]
    public async Task RDN24_the_binding_moving_between_the_phases_reruns_the_release_under_the_new_provider()
    {
        // [INVARIANT] RDN210: "changing any before commit reruns it", for the binding stream itself.
        var (other, target, mo91, _) = await GResAsync();
        await OkAsync(other, new SetRuleBinding(Id(), Slot, ReservationToys.Priority));
        await OkAsync(other, new SetToyPriority(Id(), mo91, true));
        var release = ReleaseOf(mo91);
        _between.Target = release.CommandId;
        _between.Action = ct => OkAsync(other, new SetRuleBinding(Id(), Slot, RuleBindings.BuiltIn));

        var result = await target.ExecuteAsync(P, CommandPlan.Of(release), Ct);

        Assert.True(result.Committed, Json(result.Errors));
        Assert.Contains(BindingOf(Company) + "@2", Reads(result));
        var e = Assert.Single(Emitted<ProductionMaterialReserved>(result));
        Assert.Equal((30m, (string?)null), (e.Quantity, PendingReservation.RuleOf(e)));
    }

    // ==== RDN25 ===============================================================================================================

    [Fact]
    public async Task RDN25_unbound_concurrent_releases_both_commit_and_the_first_commit_takes_the_stock()
    {
        // [SCENARIO] RDN25 (as MF240)
        var (other, target, mo91, mo92) = await GResAsync();

        var results = await Task.WhenAll(
            Task.Run(() => other.ExecuteAsync(P, CommandPlan.Of(ReleaseOf(mo91)), Ct), Ct),
            Task.Run(() => target.ExecuteAsync(P, CommandPlan.Of(ReleaseOf(mo92)), Ct), Ct));

        Assert.All(results, r => Assert.True(r.Committed, Json(r.Errors)));
        var r91 = (await ReservationAsync(target, mo91))!;
        var r92 = (await ReservationAsync(target, mo92))!;
        var (first, second) = r91.CreationSequence < r92.CreationSequence ? (r91, r92) : (r92, r91);
        Assert.Equal((30m, 2m), (first.Quantity, second.Quantity));
        Assert.All(results, r => Assert.Contains(BindingOf(Company) + "@0", Reads(r)));
        Assert.All(results.SelectMany(r => r.Events).Select(e => e.Event).OfType<ProductionMaterialReserved>(), e => Assert.Null(PendingReservation.RuleOf(e)));
        Assert.Equal(0, _spy.AllCalls);
    }
}
