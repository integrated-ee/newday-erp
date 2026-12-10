using NewDay.Kernel;

namespace NewDay.Localization.EE.Tests;

/// <summary>
/// ADR 0027 item 6 (#370): <c>countrypack.apply</c> counts only the steps a company lacks. ADR 0032 (consequences): the
/// plan limit is <see cref="CommandPlan.DefaultMaxSteps"/> (250) since pack version 12, whose content no longer fit with
/// every shipped module in 100. The Estonian pack (version 22, 144 steps: version 21's 140 plus the PRODUCTS rows of the
/// eu and non-eu mappings and the general setups EU × PRODUCTS and FOREIGN × PRODUCTS, spec ee-products-vat-mapping (#599),
/// all four gated on inventory, which this kernel has, and all four run on a new company (the mapping steps set version
/// 2 of the mappings the base steps made in the same apply); version 21's 140 steps: version 20's 139 plus the planning proposal
/// set series PLN, spec planning P3 (#492), skipped here because this kernel has no planning module; version 20's 139
/// steps: version 19's 138 plus one, spec
/// vat-returns-history "EE pack v20" (#499): PRESS's rate row from 2022-08-01 replaces the one from 2022-01-01, and the
/// correction of the 2022-01-01 row to 9 % comes last; both are skipped on a new company, which gets PRESS's v20 table;
/// version 19's 138 steps: version 18's 137 plus version 19's 1, spec
/// year-end-close YE4, the year-end result account on an existing ledger setup, skipped on a new company, which gets 2990
/// from the ledger slot; version 18's 137 steps: version 17's 133 plus version 18's 4, spec
/// manufacturing M2: account 4080 and the PRODUCTS adjustment update in the inventory step, the capitalisation update of
/// the settings and the GOODS consumption pair in the manufacturing step; version 17's 133 steps: version 12's 103 plus the orders content, the
/// PO- and GR- series of version 13, the SO- and SH- series of version 14, spec orders, the CA series of version 15,
/// spec costing, the PRT- and SRT- series of version 16, spec orders O3, and version 17's 20 steps, spec manufacturing
/// "Localization": the inventory step's 10 (accounts 1530, 4030, 4040, 4060; group PRODUCTS and its tax default; the
/// DOMESTIC × PRODUCTS general posting setup; the PRODUCTS inventory setup; the PPV and revaluation update of GOODS;
/// series SV), the orders step's 1 (the PRODUCTS order setup) and the manufacturing step's 9 (accounts 1520, 4050, 4070,
/// 4400; the GOODS and PRODUCTS manufacturing setups; the settings; series MO and MP)) runs 106 steps on a new company in
/// this kernel. It has the inventory module but no orders or manufacturing module, so the order posting setups and the
/// manufacturing step are skipped (decisions 71 and 81), and a new company gets GOODS complete (1500 / 4000 / 4040 /
/// 4060), so the guarded update of an existing GOODS setup is skipped too; with v22's four steps the apply runs 110, and
/// with an in-company <c>company.create</c> the plan takes 124 of the 250 steps.
/// This pins that headroom, so a pack step that would break the plan fails here first, with the numbers.
/// </summary>
public sealed class EstonianPackHeadroomTests
{
    [Fact]
    public void A_new_company_runs_110_pack_steps_of_version_22_and_create_plus_apply_takes_124_of_the_250_plan_steps()
    {
        var missing = EstonianPackTests.Estonian().GivenExecuted(EstonianPackTests.NewCompany()).When(EstonianPackTests.ApplyPack()).Simulated.Steps.Count - 1;
        var plan = EstonianPackTests.Estonian().When(EstonianPackTests.NewCompany(), EstonianPackTests.ApplyPack());

        Assert.Equal(250, CommandPlan.DefaultMaxSteps);
        Assert.Equal(144, EstonianSetup.Pack.Steps.Count);
        Assert.Equal(110, missing);
        Assert.True(plan.Executed.Committed);
        Assert.Equal(124, plan.Simulated.Steps.Count); // 13 (company.create with its periods) + 1 (the apply) + 110
    }
}
