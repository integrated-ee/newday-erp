using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;

namespace NewDay.Modules.Manufacturing.Tests;

/// <summary>
/// docs/specs/manufacturing.md §1 "Work centers and overhead rules (M1)": MF1–MF3, MF5, MF6, and the rate rule through
/// the roll-up. MF4 (<c>work-center.no-rate</c> on a time posting) needs <c>production.post-time</c> and is deferred to M2.
/// </summary>
public sealed class WorkCenterTests
{
    // --- MF1 --------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task MF1_a_work_center_is_a_versioned_record_its_lookup_finds_it_and_the_rate_on_a_date_is_the_latest_version_on_or_before_it()
    {
        var kernel = BooksKernel(MasterSetupsOnly());

        RunSimulated(kernel, new CreateWorkCenter(Id(), Cnc, "CNC machining", Rates: [Rate(Oct(1), 30.00m, 50.00m)]));

        var stream = ManufacturingStreams.WorkCenter(Company, Cnc);
        Assert.Equal(Company.Value.ToString("D") + ":CNC", stream.Key);
        Assert.Equal(1L, kernel.Load(stream).Version);
        var state = kernel.State<WorkCenterState>(stream);
        Assert.NotNull(state);
        Assert.Equal((Cnc, "CNC machining", WorkCenterKind.Internal, (Guid?)null, false), (state.Code, state.Name, state.Kind, state.VendorId, state.Blocked));
        Assert.Equal(new[] { Rate(Oct(1), 30.00m, 50.00m) }, state.Rates);

        var options = await Lookup(kernel, ManufacturingReadNames.WorkCenter, "CNC");
        Assert.Contains(options, o => o.Id == Cnc);

        Assert.Equal(Rate(Oct(1), 30.00m, 50.00m), WorkCenterRates.On(state.Rates, Nov(3)));
        Assert.Equal(Rate(Oct(1), 30.00m, 50.00m), WorkCenterRates.On(state.Rates, Oct(1)));
        Assert.Null(WorkCenterRates.On(state.Rates, new DateOnly(2026, 9, 30)));
    }

    [Fact]
    public void MF1_a_retry_of_the_create_is_a_duplicate()
    {
        var kernel = BooksKernel(MasterSetupsOnly());
        var command = new CreateWorkCenter(Id(), Cnc, "CNC machining", Rates: [Rate(Oct(1), 30.00m, 50.00m)]);
        Run(kernel, command);
        var log = kernel.Log.Count;

        Assert.True(kernel.Execute(TestContexts.Default, CommandPlan.Of(command)).Duplicate);
        Assert.Equal(log, kernel.Log.Count);
        Assert.Equal(1L, kernel.Load(ManufacturingStreams.WorkCenter(Company, Cnc)).Version);
    }

    // --- MF2 --------------------------------------------------------------------------------------------------------------

    [Fact]
    public void MF2_a_new_rate_version_makes_version_2_and_a_version_not_after_the_last_is_refused()
    {
        var kernel = BooksKernel(MasterSetupsOnly());
        Run(kernel, new CreateWorkCenter(Id(), Assy, "Assembly", Rates: [Rate(Oct(1), 30.00m)]));

        RunSimulated(kernel, new UpdateWorkCenter(Id(), Assy, Rates: [Rate(Oct(1), 30.00m), Rate(Nov(4), 32.00m)]));

        var stream = ManufacturingStreams.WorkCenter(Company, Assy);
        Assert.Equal(2L, kernel.Load(stream).Version);
        var rates = kernel.State<WorkCenterState>(stream)!.Rates;
        Assert.Equal(30.00m, WorkCenterRates.On(rates, Nov(3))!.LabourRate);
        Assert.Equal(32.00m, WorkCenterRates.On(rates, Nov(4))!.LabourRate);
        Assert.Equal(32.00m, WorkCenterRates.On(rates, Dec(31))!.LabourRate);

        // "Then add one from 1 Nov": the whole list with a second version on 1 Nov, which is not after the last (4 Nov).
        var refused = Refuse(kernel, new UpdateWorkCenter(Id(), Assy, Rates: [Rate(Oct(1), 30.00m), Rate(Nov(1), 31.00m)]));
        Error(refused, "work-center.rate-version-past", "rates[1].validFrom");
        Assert.Equal(2L, kernel.Load(stream).Version);
    }

    [Fact]
    public void MF2_an_earlier_version_is_never_changed()
    {
        var kernel = BooksKernel(MasterSetupsOnly());
        Run(kernel, new CreateWorkCenter(Id(), Assy, "Assembly", Rates: [Rate(Oct(1), 30.00m), Rate(Nov(4), 32.00m)]));

        // Changing the stored 1 Oct version's rate is refused; so is dropping a stored version.
        Error(Refuse(kernel, new UpdateWorkCenter(Id(), Assy, Rates: [Rate(Oct(1), 29.00m), Rate(Nov(4), 32.00m)])), "work-center.rate-version-past");
        Error(Refuse(kernel, new UpdateWorkCenter(Id(), Assy, Rates: [Rate(Nov(4), 32.00m)])), "work-center.rate-version-past");
    }

    [Fact]
    public void MF2_the_roll_up_takes_the_rate_valid_on_the_cost_versions_effective_date()
    {
        // ASSY is 30.00 until 3 Nov and 32.00 from 4 Nov: T's labour is 9.00 + 0.5 × 30.00 = 24.00 in a version effective
        // 3 Nov and 9.00 + 0.5 × 32.00 = 25.00 in one effective 4 Nov.
        var kernel = MasterKernel(
            CostVersion("C-3N", Nov(3)), Set("C-3N", B, 4.00m), Set("C-3N", Sw, 0.10m), Set("C-3N", R, 7.60m),
            CostVersion("C-4N", Nov(4)), Set("C-4N", B, 4.00m), Set("C-4N", Sw, 0.10m), Set("C-4N", R, 7.60m));

        Run(kernel, RollUp("C-3N", T));
        Run(kernel, RollUp("C-4N", T));

        Assert.Equal(24.000000m, Entry(kernel, T, "C-3N").Elements.Labour);
        Assert.Equal(25.000000m, Entry(kernel, T, "C-4N").Elements.Labour);
    }

    // --- MF3 --------------------------------------------------------------------------------------------------------------

    public static TheoryData<string, string> Mf3Cases() => new()
    {
        { "code", "work-center.code-invalid" },
        { "name", "work-center.name-required" },
        { "vendor", "work-center.vendor-required" },
        { "rates-on-subcontract", "work-center.rates-not-used" },
        { "negative-rate", "work-center.rate-invalid" },
    };

    private static CreateWorkCenter Mf3Command(string variant) => variant switch
    {
        "code" => new CreateWorkCenter(Id(), "cnc 1", "CNC", Rates: [Rate(Oct(1), 30m)]),
        "name" => new CreateWorkCenter(Id(), "CNC2", " ", Rates: [Rate(Oct(1), 30m)]),
        "vendor" => new CreateWorkCenter(Id(), "SUB2", "Painting", WorkCenterKind.Subcontract),
        "rates-on-subcontract" => new CreateWorkCenter(Id(), "SUB3", "Painting", WorkCenterKind.Subcontract, V3, Rates: [Rate(Oct(1), 30m)]),
        "negative-rate" => new CreateWorkCenter(Id(), "CNC3", "CNC", Rates: [Rate(Oct(1), -1.00m, 50m)]),
        _ => throw new ArgumentOutOfRangeException(nameof(variant), variant, null),
    };

    private static readonly Dictionary<string, string> Mf3Fields = new(StringComparer.Ordinal)
    {
        ["code"] = "code",
        ["name"] = "name",
        ["vendor"] = "vendorId",
        ["rates-on-subcontract"] = "rates",
        ["negative-rate"] = "rates[0].labourRate",
    };

    [Theory]
    [MemberData(nameof(Mf3Cases))]
    public void MF3_invalid_work_centers_are_refused_with_the_field(string variant, string code)
    {
        var kernel = BooksKernel(MasterSetupsOnly());

        Error(Refuse(kernel, Mf3Command(variant)), code, Mf3Fields[variant]);
    }

    [Fact]
    public void MF3_a_rate_with_more_than_6_decimals_is_invalid_and_a_subcontract_work_center_needs_an_unblocked_vendor()
    {
        var kernel = BooksKernel(MasterSetupsOnly());

        Error(Refuse(kernel, new CreateWorkCenter(Id(), "CNC4", "CNC", Rates: [Rate(Oct(1), 30.0000001m)])), "work-center.rate-invalid", "rates[0].labourRate");
        Error(Refuse(kernel, new CreateWorkCenter(Id(), "SUB4", "Painting", WorkCenterKind.Subcontract, Guid.NewGuid())), "work-center.vendor-required", "vendorId");
    }

    // --- MF5 --------------------------------------------------------------------------------------------------------------

    [Fact]
    public void MF5_overhead_rules_are_set_per_basis_and_the_invalid_ones_are_refused()
    {
        var kernel = BooksKernel([.. MasterSetupsOnly(), .. WorkCenters()]);

        RunSimulated(kernel, new SetOverheadRule(Id(), OhCnc, Oct(1), OverheadBasis.WorkCenterHour, 20.00m, OverheadAbsorption, WorkCenterCode: Cnc));
        RunSimulated(kernel, new SetOverheadRule(Id(), MohT, Oct(1), OverheadBasis.MaterialPercent, 5m, OverheadAbsorption, Scope: new OverheadRuleScope(ItemNo: T)));

        var oh = kernel.State<OverheadRuleState>(ManufacturingStreams.OverheadRule(Company, OhCnc));
        Assert.NotNull(oh);
        Assert.Equal(new OverheadRuleVersion(Oct(1), OverheadBasis.WorkCenterHour, 20.00m, OverheadAbsorption, Cnc, null), Assert.Single(oh.Versions));
        var moh = kernel.State<OverheadRuleState>(ManufacturingStreams.OverheadRule(Company, MohT));
        Assert.NotNull(moh);
        Assert.Equal(new OverheadRuleVersion(Oct(1), OverheadBasis.MaterialPercent, 5m, OverheadAbsorption, null, new OverheadRuleScope(ItemNo: T)), Assert.Single(moh.Versions));

        Error(Refuse(kernel, new SetOverheadRule(Id(), "PU", Oct(1), OverheadBasis.PerUnit, 1.00m, OverheadAbsorption)), "overhead-rule.scope-required", "scope");
        Error(Refuse(kernel, new SetOverheadRule(Id(), "WCH", Oct(1), OverheadBasis.WorkCenterHour, 1.00m, OverheadAbsorption)), "overhead-rule.work-center-required", "workCenterCode");

        var wip = Error(Refuse(kernel, new SetOverheadRule(Id(), "OH-WIP", Oct(1), OverheadBasis.WorkCenterHour, 1.00m, Wip, WorkCenterCode: Cnc)), "account.in-use", "absorptionAccount");
        Assert.Equal("wip", Arg(wip, "use"));
    }

    [Fact]
    public void MF5_a_rule_gets_a_new_version_with_a_later_valid_from_and_keeps_the_earlier_one()
    {
        var kernel = MasterKernel();

        Run(kernel, new SetOverheadRule(Id(), OhCnc, Dec(1), OverheadBasis.WorkCenterHour, 25.00m, OverheadAbsorption, WorkCenterCode: Cnc));

        var versions = kernel.State<OverheadRuleState>(ManufacturingStreams.OverheadRule(Company, OhCnc))!.Versions;
        Assert.Equal(new[] { (Oct(1), 20.00m), (Dec(1), 25.00m) }, versions.Select(v => (v.ValidFrom, v.Rate)));
    }

    [Fact]
    public void MF5_an_absorption_account_that_allows_no_direct_posting_or_is_blocked_is_refused()
    {
        var kernel = MasterKernel(new UpdateAccount(Id(), AbnormalLoss, Blocked: true));

        Assert.Contains(Refuse(kernel, new SetOverheadRule(Id(), "OH-X", Oct(1), OverheadBasis.WorkCenterHour, 1m, Grni, WorkCenterCode: Cnc)).Errors, e => e.Field == "absorptionAccount");
        Assert.Contains(Refuse(kernel, new SetOverheadRule(Id(), "OH-Y", Oct(1), OverheadBasis.WorkCenterHour, 1m, AbnormalLoss, WorkCenterCode: Cnc)).Errors, e => e.Field == "absorptionAccount");
    }

    // --- MF6 --------------------------------------------------------------------------------------------------------------

    // The givens' 1520 comes from pack 17 without direct posting and is already PRODUCTS' WIP, so MF6 is run on its own
    // account 1525 and group PARTS: the same rules, the same order of refusals (see the report's spec questions).
    private const string Parts = "PARTS";
    private const string NewWip = "1525";
    private const string OtherWip = "1521";

    [Fact]
    public async Task MF6_the_WIP_account_allows_no_direct_posting_has_no_other_use_and_is_locked_once_set()
    {
        var kernel = BooksKernel(
            new CreateProductPostingGroup(Id(), Parts, "Parts"),
            new CreateAccount(Id(), NewWip, "Lõpetamata toodang (osad)", AccountCategory.Asset, DirectPosting: true),
            new CreateAccount(Id(), OtherWip, "Lõpetamata toodang 2", AccountCategory.Asset, DirectPosting: false));

        Error(Refuse(kernel, MfgSetup(Parts, NewWip)), "manufacturing.account-allows-direct-posting", "wipAccount");
        Assert.Equal("account.update", Error(Refuse(kernel, MfgSetup(Parts, NewWip)), "manufacturing.account-allows-direct-posting").Suggestion?.Command);

        var inUse = Error(Refuse(kernel, MfgSetup(Parts, InventoryAccount)), "account.in-use", "wipAccount");
        Assert.Equal("inventory", Arg(inUse, "use"));

        Run(kernel, new UpdateAccount(Id(), NewWip, DirectPosting: false));
        RunSimulated(kernel, MfgSetup(Parts, NewWip));
        var stream = ManufacturingStreams.PostingSetup(Company, Parts);
        Assert.Equal(1L, kernel.Load(stream).Version);
        var state = kernel.State<ManufacturingPostingSetupState>(stream);
        Assert.NotNull(state);
        Assert.Equal((Parts, NewWip, MaterialUsage, CostDifference, AbnormalLoss), (state.ProductGroup, state.WipAccount, state.MaterialUsageVarianceAccount, state.CostDifferenceAccount, state.AbnormalLossAccount));

        Error(Refuse(kernel, MfgSetup(Parts, OtherWip)), "manufacturing.account-locked", "wipAccount");

        var uses = await AccountUses(kernel);
        Assert.Contains(uses, u => u.Account == NewWip && u.Use == "wip" && u.Owner == ManufacturingModule.ModuleName);
    }

    [Fact]
    public void MF6_the_variance_accounts_may_change_and_one_WIP_account_may_serve_several_groups()
    {
        var kernel = BooksKernel(MasterSetupsOnly());
        var stream = ManufacturingStreams.PostingSetup(Company, Products);
        var before = kernel.Load(stream).Version;

        // Same WIP, another cost difference account: a new version.
        Run(kernel, MfgSetup(Products) with { CostDifferenceAccount = MaterialCost });
        Assert.Equal(before + 1, kernel.Load(stream).Version);
        Assert.Equal(MaterialCost, kernel.State<ManufacturingPostingSetupState>(stream)!.CostDifferenceAccount);

        // A third group on the same 1520: a repeated wip use is allowed.
        Run(kernel, new CreateProductPostingGroup(Id(), Parts, "Parts"));
        Run(kernel, MfgSetup(Parts));
        Assert.Equal(Wip, kernel.State<ManufacturingPostingSetupState>(ManufacturingStreams.PostingSetup(Company, Parts))!.WipAccount);
    }

    [Fact]
    public void MF6_once_named_as_WIP_an_account_cannot_take_direct_posting_again()
    {
        var kernel = BooksKernel(MasterSetupsOnly());

        var refused = Refuse(kernel, new UpdateAccount(Id(), Wip, DirectPosting: true));
        var error = Error(refused, "account.in-use", "directPosting");
        Assert.Equal("wip", Arg(error, "use"));
    }

    [Fact]
    public void MF6_the_settings_name_the_applied_labour_and_machine_accounts()
    {
        var kernel = BooksKernel(MasterSetupsOnly());

        var settings = kernel.State<ManufacturingSettingsState>(ManufacturingStreams.Settings(Company));
        Assert.Equal(new ManufacturingSettingsState(AppliedLabour, AppliedMachine), settings);
    }

    /// <summary>The givens' manufacturing setups and settings only.</summary>
    private static Command[] MasterSetupsOnly() => Setups();
}
