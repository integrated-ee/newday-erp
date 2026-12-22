namespace NewDay.DemoData.Tests;

/// <summary>
/// DD87, last sentence (docs/specs/demo-data.md 4.2, 9.9): D2 adds the stock stage, the quantity model and the costing pass
/// to the engine, but <c>projects-company@2</c> moves no stock, so the small run's plan, ledger and state fingerprints stay
/// those of main 23ea3a50, pinned here (taken by the test author from the D1 engine on 23ea3a50, before any D2 code).
/// </summary>
[Collection(SmallRunGroup.Name)]
public sealed class ProjectsCompanyBaselineTests(SmallRunFixture fixture)
{
    /// <summary>The small run's fingerprints on <c>memory</c> at main 23ea3a50.</summary>
    private static readonly DemoFingerprints Baseline = new(
        // Plan and State re-pinned after #58 (#717, main ad2860a8): it added an optional PostingGroup to resource.create and ResourceState; KernelJson writes it as
        // "postingGroup":null, so the plan hash of every resource.create and the state hash of every resource move. Ledger
        // unchanged; with that null member left out of the JSON, ad2860a8 gives the old values exactly (#746, not #736/#327).
        // Plan was 16c17a2accffd92c4fdfcc447b538e5ee7ca96b6a0261327593485b87a54ede6.
        Plan: "492c42046895d4287fb2bf7c9f0a1134725e149deff2111874478228e20a4814",
        Ledger: "5c514a1adca02cc409df7cb2fbe48d619e277727b6500ae4b3a9855c711948e7",
        // State re-pinned for EE pack v22 (#599): its PRODUCTS mapping rows and EU/FOREIGN × PRODUCTS setups are new setup
        // records; plan and ledger unchanged. Was 5e21c27c51c37c4b824cb75bf38181e1d554c88af1addccfcc9418eee72a6600.
        // Re-pinned again after merging main 893afbd7 (#630 and earlier): main alone, without v22, already moves State to
        // 9bc9e10255500c2da341f49f724900d79cf67262cd67ab5087792a0c9ebac279 (main 6fff2a91); with v22 it is the value below.
        // Was 054c407a7ada52c492b3666c90731041ea4427e7f7616543bee850990ff96d8b, then 0c954012507f8a31fa51732be7e92514bd09f7a778bba8fd66654cc15840a552
        // before #58 (see Plan).
        // Re-pinned for #503 (the buyer's address): a customer's record gains street2 and region, and the party snapshot of a
        // posted document gains both and printedAddress, the line the document prints. Plan and ledger unchanged; with only
        // these members left out of the JSON, #503 gives the old value exactly.
        // Was ccb6a94f4f23c31275882227922da673a50b59b7d33a10c1d07a034f940ba395.
        // Re-pinned for #503 increment B (the logo): the issue snapshot of a posted document gains logo, null here. Plan and
        // ledger unchanged; with only that null member left out of the JSON, the old value comes back exactly.
        // Was 04879dcfde7fd477e74a6a7ee08483e5818aa1d46dd4b5a3a3a92642cc279eb7.
        State: "d7ab61baa84e296bec690ea28852b6ea0fcdf587ac6362c6ee74ff946ec19d82");

    [Fact]
    public void DD87_projects_company_2_s_fingerprints_equal_the_baseline_of_main_23ea3a50()
    {
        // [SCENARIO] DD87: a company without CA entries has the same ledger fingerprint as before (2.6), and no stock stage
        // or costing pass runs for a scenario that moves no stock.
        var run = fixture.Run.AssertComplete();
        Assert.Equal(Baseline, run.Report.Fingerprints);
        Assert.DoesNotContain(run.Plans, p => p.Lane == Trading.StockLane);
        Assert.DoesNotContain(run.Kernel.Audit, a => a.Actor.Id == Trading.CostingActor);
    }
}
