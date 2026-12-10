using NewDay.Kernel;
using NewDay.Modules.Inventory;
using NewDay.Modules.Planning;

namespace NewDay.DemoData.Tests;

/// <summary>
/// DD115 on <c>memory</c> (docs/specs/demo-data.md 4b.6, 9.10, erratum DME4): an add-on after <c>manufacturing@1</c> creates
/// made items with their planning parameters at <c>PLANT</c> in the setup stage, so the weekly read's scope (every product)
/// has 21 items, more than <c>planning.proposals</c> takes (<c>itemNo</c> at most 20). The read is refused, and the run
/// stops with <c>demo.planning-read-refused</c> on Start's first working day. The local half is in
/// <see cref="ManufacturingLocalTests"/>, the api half (a refusing route) in <see cref="ManufacturingApiTests"/>.
/// </summary>
public sealed class ManufacturingPlanningScopeTests
{
    [Fact]
    public async Task DD115_on_memory_a_21st_product_in_the_scope_stops_the_run_with_planning_read_refused_on_Start_s_first_working_day()
    {
        // [SCENARIO] DD115, memory.
        var module = new PlanningScopeModule();

        var run = await Demo.RunAsync(PlanningScopeModule.Options(Manufacturing.SmallRun()), configure: PlanningScopeModule.Configure(module));

        PlanningScopeModule.AssertRefused(run.Report, run.Sends, module);
    }
}

/// <summary>
/// DD115's add-on (erratum DME4, the vehicle of DTE12): in the setup stage, after <c>manufacturing@1</c>, it creates 17
/// made items (standard, group <c>PRODUCTS</c>) with planning parameters at <c>PLANT</c> (replenishment
/// <c>production</c>), so the small scale's 4 products become 21 in the read's scope.
/// </summary>
internal sealed class PlanningScopeModule() : EmptyModule("planning-scope", 1, Manufacturing.Module)
{
    /// <summary>The small scale's products (4) plus these make 21, one more than the read takes.</summary>
    public const int Extra = 17;

    public static IReadOnlyList<string> Items { get; } = [.. Enumerable.Range(1, Extra).Select(i => $"XDESK-{i:D2}")];

    public IReadOnlyList<Guid> Created { get; private set; } = [];

    public override IReadOnlyList<string> Lanes { get; } = [Trading.StockLane];

    public static DemoOptions Options(DemoOptions scenario) => scenario with { Modules = ["planning-scope@1"] };

    public static Func<DemoRunSettings, DemoRunSettings> Configure(IDemoModule module) => s => s with { Catalog = s.Catalog.With(module) };

    public override void Setup(DemoModuleContext context)
    {
        List<Command> commands = [];
        foreach (var no in Items)
        {
            commands.Add(new CreateItem(context.Id($"item/{no}"), no, $"Test desk {no}", "PCS", "PRODUCTS", CostingMethod: CostingMethod.Standard));
            commands.Add(new SetItemPlanningParameters(context.Id($"planning/{no}"), no, Manufacturing.Plant, PlanningReplenishment.Production, LeadTimeDays: 3, MinimumQuantity: 20m, OrderMultiple: 10m));
        }

        Created = [.. commands.Select(c => c.CommandId)];
        context.Plan("setup", Trading.StockLane, DemoStage.Setup, DemoActorRole.Owner, "setup", "Seventeen more desk models", commands);
    }

    /// <summary>
    /// DD115's outcome: the add-on's setup committed; then <c>demo.planning-read-refused</c> carrying the read's error
    /// (<c>query.parameter-invalid</c> on <c>itemNo</c>, max 20) on Start's first working day; no set saved; nothing of
    /// that day's stock stage after the read (no release, consumption or sales order) and nothing later was sent.
    /// </summary>
    public static void AssertRefused(DemoRunReport report, IReadOnlyList<Sent> sends, PlanningScopeModule module)
    {
        Assert.Equal(DemoRunStatus.Failed, report.Status);
        var error = Assert.IsType<TypedError>(report.Error);
        Assert.Equal("demo.planning-read-refused", error.Code);

        Assert.NotEmpty(module.Created);
        var created = sends.Where(s => s.Mode == ExecutionMode.Execute && s.Result.Committed).SelectMany(s => s.Plan.Plan.Commands).Select(c => c.CommandId).ToHashSet();
        Assert.All(module.Created, id => Assert.Contains(id, created));
        var canonical = Demo.Canonical(error);
        Assert.Contains("query.parameter-invalid", canonical, StringComparison.Ordinal);
        Assert.Contains("itemNo", canonical, StringComparison.Ordinal);

        Assert.DoesNotContain(sends, s => s.Plan.Plan.Commands.Any(c => Demo.ContractName(c) == "planning.save-proposals"));
        Assert.DoesNotContain(sends, s => s.Plan.BusinessDate > Manufacturing.Start);
        Assert.DoesNotContain(sends, s => s.Plan.BusinessDate == Manufacturing.Start && (s.Plan.Stage is DemoStage.Bank or DemoStage.Close
            || s.Plan.Plan.Commands.Any(c => Demo.ContractName(c) is "production.release-order" or "production.post-consumption" or "sales.create-order")));
    }
}
