using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using NewDay.Modules.Orders;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.M3Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;
using static NewDay.Modules.Planning.Tests.DraftOrderKit;
using static NewDay.Modules.Planning.Tests.PlanningKit;

namespace NewDay.Modules.Planning.Tests.Proposals;

/// <summary>
/// C1-3 on PostgreSQL (Testcontainers; the test makes its own database): which drafts were created by an acceptance is
/// decided from Planning's own projections, so rebuilding every projection (synchronous rows included) from the event log
/// gives MRP94's read unchanged, change proposal included.
/// </summary>
public sealed class ChangeProposalPostgresTests(PlanningPostgres postgres) : IClassFixture<PlanningPostgres>
{
    private static ReadScope ScopeOf(PostgresKernel pg) =>
        new(TestContexts.Default.Tenant, TestContexts.Default.Company, pg, pg.ReadModels, new ExplainService(pg.Catalog, pg))
        {
            Committed = pg,
            Today = AsOf,
        };

    private static ExecutionResult MustCommit(PostgresKernel pg, Command command) =>
        Task.Run(async () =>
        {
            var result = await pg.ExecuteAsync(TestContexts.Default, CommandPlan.Of(command), PlanningKit.Ct);
            Assert.True(result.Committed && result.Succeeded, $"{ContractNameAttribute.Of(command.GetType())}: {Json(result.Errors)}");
            return result;
        }).GetAwaiter().GetResult();

    [Fact]
    public async Task MRP105_edge_rebuilding_every_projection_keeps_MRP94s_read_and_its_change_proposal()
    {
        // G-DRAFT-PO on PostgreSQL: PO-2 created by accepting S0' and left a draft, COIL-1000 joinDraftOrders with a 7-day
        // window, SO-3 COIL-1000 80 requested 20 Dec. MRP94: P-1 changes PO-2/1 from 30 to 60.
        var database = await postgres.CreateDatabaseAsync();
        await using var pg = await PostgresKernel.CreateAsync(database, PlanningKit.Modules(), new PostgresKernelOptions { Time = new FixedClock(ClockNow) }, PlanningKit.Ct);
        foreach (var command in Givens().Concat(PlanningBase()))
        {
            MustCommit(pg, command);
        }

        var docs = BuildOn(
            c => MustCommit(pg, c),
            Made.AsGPlan,
            Made.ByAcceptance,
            po2Issued: false,
            p => p.ItemNo == Coil1000 ? p with { JoinDraftOrders = true, BatchWindowDays = 7 } : p,
            []);
        var so3 = No(MustCommit(pg, new CreateSalesOrder(Id(), C1, Dec(3), Plant, [new SalesOrderLineInput(Coil1000, 80m, 100.00m)], RequestedDate: Dec(20))), "SO");
        MustCommit(pg, new ReleaseSalesOrder(Id(), so3));

        var before = await ReadInAsync(ScopeOf(pg), Coil1000);
        var p1 = before.Proposal("P-1");
        Assert.Equal((docs.Po2, 30m, 60m), (Opt(p1, "changesOrder"), NumOpt(p1, "quantityBefore") ?? 0m, Num(p1, "quantity")));

        await pg.RebuildProjectionsAsync(PlanningKit.Ct);
        var after = await ReadInAsync(ScopeOf(pg), Coil1000);

        Assert.Equal(before.AllRows, after.AllRows);
        Assert.Equal(WithChanges(before), WithChanges(after));
        Assert.Equal(before.Basis, after.Basis);
    }
}
