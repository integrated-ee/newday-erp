using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Inventory.Tests.B.CostingTestData;
using static NewDay.Modules.Inventory.Tests.InventoryTestData;

namespace NewDay.Modules.Inventory.Tests.B;

/// <summary>
/// Spec docs/specs/company-archive.md CA46 with CA25 and decision 3 (#699): the costing worker follows events, so a
/// movement committed before the archive is costed afterwards, as the system actor, and the company's costs stay what
/// recosting from scratch gives. The worker is stopped while the issue and the archive commit (the harness keeps the
/// backlog), then started, as <see cref="CostingHarness"/> drives it.
/// </summary>
public sealed class CompanyArchiveCostingTests
{
    private static CostingHarness IssuedThenArchived()
    {
        var costing = NewCosting([.. G10()]);
        costing.Stop();
        costing.Run(IssueF(Nov(4), 15m));
        costing.Run(new ArchiveCompany(Id()), TestContexts.Default);
        return costing;
    }

    [Fact]
    public void CA46_the_worker_costs_a_movement_committed_before_the_archive_as_the_system_actor()
    {
        var costing = IssuedThenArchived();
        var kernel = costing.Kernel;
        var audits = kernel.Audit.Count;

        var sent = costing.Start();

        Assert.Contains(sent, a => a.Outcome == CostBatchOutcome.Committed && a.ItemNo == F && a.LocationCode == Shop);
        var adjusts = kernel.Audit.Skip(audits).Where(a => a.CommandName == "cost.adjust").ToArray();
        Assert.NotEmpty(adjusts);
        Assert.All(adjusts, a => Assert.Equal((WorkerActor, Company), (a.Actor, a.Company)));
        CostingChecks.NothingPending(CostingChecks.Snapshot(kernel, Company));
    }

    [Fact]
    public void CA46_replaying_the_archived_companys_costs_gives_the_same_result_to_the_cent()
    {
        var costing = IssuedThenArchived();
        costing.Start();
        var kernel = costing.Kernel;

        CostOracle.AssertStoredCostsEqualRecosting(kernel, Company);
        CostOracle.AssertEventsRebuildCostState(kernel, Company);
        ReplayAssert.RebuildsIdenticalState(kernel);
    }

    [Fact]
    public void CA46_the_archive_still_holds_for_a_person_after_the_worker_has_costed()
    {
        // Control: the worker's commits are not a sign that the archive did not hold.
        var costing = IssuedThenArchived();
        costing.Start();

        var refused = costing.Execute(IssueF(Nov(5), 1m), TestContexts.Default);

        Assert.False(refused.Committed);
        Assert.Equal(CompanyArchiveErrorCodes.Archived, Assert.Single(refused.Errors).Code);
    }
}
