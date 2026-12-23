using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Finance.Tests.TestData;

namespace NewDay.Modules.Finance.Tests;

/// <summary>
/// Slice 1 spec S2 (country-neutral version) and the pack rules: countrypack.apply records the
/// application, and a same-transaction reactor adds one step per pack record, so a simulation
/// shows every record and execution commits all of them or none.
/// </summary>
public sealed class CountryPackApplyTests
{
    private static Command[] StepCommands(ExecutionResult result) => result.Steps.Skip(1).Select(s => s.Command).ToArray();

    private static Command[] Expected(SetupPack pack, params string[] keys) => pack.Steps
        .Where(s => keys.Length == 0 || keys.Contains(s.Key))
        .Select(s => s.Create(SetupPacks.StepCommandId(TestContexts.Default.Tenant, Company, pack.Code, pack.Version, s.Key)))
        .ToArray();

    /// <summary>A kernel with the same modules after only the givens of <see cref="TestData.WithCompany"/>: the baseline a refused plan must leave unchanged.</summary>
    private static InMemoryKernel GivensOnly(params IModule[] more)
    {
        var kernel = new InMemoryKernel([new FinanceModule(), new MadeUpCountries(), .. more]);
        Assert.True(kernel.Execute(TestContexts.Default, CommandPlan.Of(NewCompany())).Succeeded);
        Assert.NotEmpty(kernel.Log);
        return kernel;
    }

    /// <summary>A scenario over a new kernel whose history is <paramref name="earlier"/>'s committed events.</summary>
    private static Scenario Continuing(ScenarioResult earlier, params IModule[] modules)
    {
        var scenario = FinanceScenario(modules);
        foreach (var recorded in earlier.Kernel.Log)
        {
            scenario.Given(recorded.Stream, recorded.Event);
        }

        return scenario;
    }

    [Fact]
    public void Applying_a_pack_simulates_every_record_as_a_step_and_then_commits_them_all()
    {
        var pack = TestPacks.Version1();
        var apply = new ApplyCountryPack(Id(), TestPacks.Code);

        var result = WithCompany(new TestPackModule(pack)).When(apply);

        // Step 0 is the apply command itself, recording which version was applied.
        var steps = result.Simulated.Steps;
        Assert.Equal(1 + TestPacks.Version1FreshKeys.Count, steps.Count);
        Assert.All(steps, s => Assert.True(s.Succeeded));
        Assert.Equal(Json(apply), Json(steps[0].Command));
        Assert.Equal(
            Json(new[] { new EmittedEvent(FinanceStreams.SetupPack(Company, "XX"), new CountryPackApplied("XX", 1, "XX")) }),
            Json(steps[0].Events.ToArray()));

        // Then one step per pack record, in pack order, each with an id derived from company, pack, version and key.
        Assert.Equal(TestPacks.Version1Keys, pack.Steps.Select(s => s.Key).ToArray());
        Assert.Equal(Json(Expected(pack, [.. TestPacks.Version1FreshKeys])), Json(StepCommands(result.Simulated)));

        // S2 as amended by docs/specs/reservation-due-date-numbering-rules.md (RDN74, #549): the simulation also lists the
        // kernel record number-series.prefixes/{company}, which the pack's number-series.define writes.
        Assert.Contains(result.Simulated.Records, r => r.Record == StreamId.For("number-series.prefixes", Company.ToString()));

        // Execution committed every record.
        Assert.True(result.Executed.Committed);
        result
            .ThenState(FinanceStreams.SetupPack(Company, "XX"), new AppliedSetupPackState("XX", 1))
            .ThenState(FinanceStreams.Account(Company, "1000"), new AccountState("1000", "Cash", AccountCategory.Asset, true, false, 1))
            .ThenState(FinanceStreams.Account(Company, "1200"), new AccountState("1200", "Receivables", AccountCategory.Asset, true, false, 1))
            .ThenState(FinanceStreams.Account(Company, "2400"), new AccountState("2400", "Tax payable", AccountCategory.Liability, false, false, 1))
            .ThenState(FinanceStreams.Account(Company, "3000"), new AccountState("3000", "Revenue", AccountCategory.Income, true, false, 1))
            .ThenState(
                FinanceStreams.TaxCategory(Company, "STD"),
                new TaxCategoryState("STD", "Standard rate", TaxTreatment.Normal, [TestPacks.Std2024], new TaxPointRule(TaxPointBasis.SupplyDate), "2400", null, null, "S1", null, 1))
            .ThenState(FinanceStreams.CustomerPostingGroup(Company, "DOMESTIC"), new CustomerPostingGroupState("DOMESTIC", "Domestic customers", "1200", 1))
            .ThenState(FinanceStreams.GeneralPostingSetup(Company, "DOMESTIC", "SERVICES"), new GeneralPostingSetupState("DOMESTIC", "SERVICES", "3000", null, 1))
            .ThenState(NumberSeries.Definition(Company, "SI"), new NumberSeriesState("SI", "SI-", 0));
    }

    [Fact]
    public void An_account_from_the_pack_cannot_be_created_again_and_the_caller_is_told_to_update_it()
    {
        // Spec S3.
        var result = WithCompany(new TestPackModule(TestPacks.Version1()))
            .GivenExecuted(new ApplyCountryPack(Id(), TestPacks.Code))
            .When(new CreateAccount(Id(), "1200", "Receivables again", AccountCategory.Asset))
            .ThenRefused("account.duplicate", "no");

        Assert.Equal("account.update", Error(result, "account.duplicate").Suggestion?.Command);
    }

    [Fact]
    public void A_pack_no_module_supplies_is_refused() =>
        WithCompany(new TestPackModule(TestPacks.Version1()))
            .When(new ApplyCountryPack(Id(), "ZZ"))
            .ThenRefused("countrypack.not-installed", "packCode");

    [Fact]
    public void A_pack_for_another_country_is_refused() =>
        FinanceScenario(new TestPackModule(TestPacks.Version1()))
            .GivenExecuted(NewCompany(country: "YY"))
            .When(new ApplyCountryPack(Id(), TestPacks.Code))
            .ThenRefused("countrypack.country-mismatch", "packCode");

    [Fact]
    public void A_pack_without_a_country_applies_to_a_company_of_any_country() =>
        FinanceScenario(new TestPackModule(TestPacks.Regional()))
            .GivenExecuted(NewCompany(country: "YY"))
            .When(new ApplyCountryPack(Id(), TestPacks.RegionalCode))
            .ThenEventsIn(FinanceStreams.SetupPack(Company, TestPacks.RegionalCode), new CountryPackApplied(TestPacks.RegionalCode, 1, null))
            .ThenState(FinanceStreams.Account(Company, "1900"), new AccountState("1900", "Regional clearing", AccountCategory.Liability, true, false, 1));

    [Fact]
    public void Applying_the_same_pack_version_twice_is_refused() =>
        WithCompany(new TestPackModule(TestPacks.Version1()))
            .GivenExecuted(new ApplyCountryPack(Id(), TestPacks.Code))
            .When(new ApplyCountryPack(Id(), TestPacks.Code))
            .ThenRefused("countrypack.already-applied", "packCode");

    [Fact]
    public void Applying_an_older_version_after_a_newer_one_is_refused()
    {
        var newer = WithCompany(new TestPackModule(TestPacks.Version2())).When(new ApplyCountryPack(Id(), TestPacks.Code));

        Continuing(newer, new TestPackModule(TestPacks.Version1()))
            .When(new ApplyCountryPack(Id(), TestPacks.Code))
            .ThenRefused("countrypack.already-applied", "packCode");
    }

    [Fact]
    public void A_refused_pack_step_refuses_the_whole_plan_and_commits_nothing()
    {
        // The broken pack creates account 1000, then a posting group pointing at 9999, which does not exist.
        var result = WithCompany(new TestPackModule(TestPacks.Broken()))
            .When(new ApplyCountryPack(Id(), TestPacks.BrokenCode))
            .ThenRefused("account.not-found", "receivablesAccount");

        Assert.False(result.Executed.Committed);
        Assert.Null(result.Kernel.State<AccountState>(FinanceStreams.Account(Company, "1000")));
        Assert.Null(result.Kernel.State<AppliedSetupPackState>(FinanceStreams.SetupPack(Company, TestPacks.BrokenCode)));
        Assert.Equal(GivensOnly(new TestPackModule(TestPacks.Broken())).Log.Count, result.Kernel.Log.Count);
        Assert.Empty(result.Kernel.Journal);
    }

    [Fact]
    public void A_record_the_company_already_has_is_skipped_and_kept_while_the_rest_is_created()
    {
        // Merge, not overwrite: the tenant's own receivables account stays as they made it.
        var pack = TestPacks.Version1();

        var result = WithCompany(new TestPackModule(pack))
            .GivenExecuted(new CreateAccount(Id(), "1200", "Our receivables", AccountCategory.Asset))
            .When(new ApplyCountryPack(Id(), TestPacks.Code));

        Assert.DoesNotContain(result.Simulated.Steps, s => s.Command is CreateAccount { No: "1200" });
        Assert.Equal(
            Json(Expected(pack, [.. TestPacks.Version1FreshKeys.Where(k => k != "account:1200")])),
            Json(StepCommands(result.Simulated)));
        result
            .ThenState(FinanceStreams.Account(Company, "1200"), new AccountState("1200", "Our receivables", AccountCategory.Asset, true, false, 1))
            .ThenState(FinanceStreams.Account(Company, "1000"), new AccountState("1000", "Cash", AccountCategory.Asset, true, false, 1))
            .ThenState(FinanceStreams.CustomerPostingGroup(Company, "DOMESTIC"), new CustomerPostingGroupState("DOMESTIC", "Domestic customers", "1200", 1))
            .ThenState(FinanceStreams.SetupPack(Company, "XX"), new AppliedSetupPackState("XX", 1));
    }

    [Fact]
    public void Upgrading_to_a_newer_version_runs_only_the_new_records_and_keeps_the_tenants_changes()
    {
        // Version 1 applied, then the tenant renames a pack account; version 2 adds account 1100 and a 25% rate.
        var renamed = WithCompany(new TestPackModule(TestPacks.Version1()))
            .GivenExecuted(new ApplyCountryPack(Id(), TestPacks.Code))
            .When(new UpdateAccount(Id(), "1200", Name: "Customers"));
        var version2 = TestPacks.Version2();

        var result = Continuing(renamed, new TestPackModule(version2)).When(new ApplyCountryPack(Id(), TestPacks.Code));

        Assert.Equal(Json(Expected(version2, "account:1100", "tax-rate:STD:2026-07-01")), Json(StepCommands(result.Simulated)));
        result
            .ThenEventsIn(FinanceStreams.SetupPack(Company, "XX"), new CountryPackApplied("XX", 2, "XX"))
            .ThenState(FinanceStreams.SetupPack(Company, "XX"), new AppliedSetupPackState("XX", 2))
            .ThenState(FinanceStreams.Account(Company, "1100"), new AccountState("1100", "Bank", AccountCategory.Asset, true, false, 1))
            .ThenState(FinanceStreams.Account(Company, "1200"), new AccountState("1200", "Customers", AccountCategory.Asset, true, false, 2));

        var std = result.Kernel.State<TaxCategoryState>(FinanceStreams.TaxCategory(Company, "STD"));
        Assert.NotNull(std);
        Assert.Equal(Json(new[] { TestPacks.Std2024, TestPacks.Std2026 }), Json(std.Rates.ToArray()));
    }

    // --- rate rows of a category merge into a category the company already has ----------------

    [Fact]
    public void A_pack_adds_the_rate_rows_a_hand_made_category_lacks_and_leaves_its_settings_alone()
    {
        // The tenant made STD by hand with only the 2024 row; the pack's table also has 1 Jul 2026.
        var pack = TestPacks.RateTable();
        var bySupply = new TaxPointRule(TaxPointBasis.SupplyDate);

        var result = WithCompany(new TestPackModule(pack))
            .GivenExecuted(new CreateTaxCategory(Id(), "STD", "Our standard", TaxTreatment.Normal, [TestPacks.Std2024], bySupply))
            .When(new ApplyCountryPack(Id(), TestPacks.RateTableCode));

        Assert.Equal(Json(Expected(pack, "account:2400", "tax-rate:STD:2026-07-01")), Json(StepCommands(result.Simulated)));
        result.ThenState(
            FinanceStreams.TaxCategory(Company, "STD"),
            new TaxCategoryState("STD", "Our standard", TaxTreatment.Normal, [TestPacks.Std2024, TestPacks.Std2026], bySupply, null, null, null, null, null, 2));
    }

    [Fact]
    public void A_rate_added_to_a_category_table_in_a_newer_pack_version_reaches_companies_that_have_the_category()
    {
        // Version 2 only edits STD's table (no explicit rate step): the 2026 row still reaches the company.
        var first = WithCompany(new TestPackModule(TestPacks.Version1())).When(new ApplyCountryPack(Id(), TestPacks.Code));
        var version2 = TestPacks.Version2ByTable();

        var result = Continuing(first, new TestPackModule(version2)).When(new ApplyCountryPack(Id(), TestPacks.Code));

        Assert.Equal(Json(Expected(version2, "tax-rate:STD:2026-07-01")), Json(StepCommands(result.Simulated)));
        result.ThenEventsIn(FinanceStreams.SetupPack(Company, "XX"), new CountryPackApplied("XX", 2, "XX"));
        var std = result.Kernel.State<TaxCategoryState>(FinanceStreams.TaxCategory(Company, "STD"));
        Assert.NotNull(std);
        Assert.Equal(Json(new[] { TestPacks.Std2024, TestPacks.Std2026 }), Json(std.Rates.ToArray()));
    }

    [Fact]
    public void A_pack_never_overwrites_a_rate_row_the_company_has_on_the_same_date()
    {
        // The tenant's own 24% from 1 Jul 2026 stays, although the pack says 25%; the missing 2024 row is added.
        var pack = TestPacks.RateTable();
        var own2026 = new TaxRate(TestPacks.Std2026.ValidFrom, 24m);

        var result = WithCompany(new TestPackModule(pack))
            .GivenExecuted(new CreateTaxCategory(Id(), "STD", "Our standard", TaxTreatment.Normal, [own2026], new TaxPointRule(TaxPointBasis.SupplyDate)))
            .When(new ApplyCountryPack(Id(), TestPacks.RateTableCode));

        Assert.Equal(Json(Expected(pack, "account:2400", "tax-rate:STD:2024-01-01")), Json(StepCommands(result.Simulated)));
        var std = result.Kernel.State<TaxCategoryState>(FinanceStreams.TaxCategory(Company, "STD"));
        Assert.NotNull(std);
        Assert.Equal(Json(new[] { TestPacks.Std2024, own2026 }), Json(std.Rates.ToArray()));
    }

    // --- number series are the kernel's -------------------------------------------------------

    [Fact]
    public void A_number_series_the_company_already_defined_is_skipped_and_kept()
    {
        // Merge, not overwrite: the tenant's own SI series (another prefix and width) stays.
        var pack = TestPacks.Version1();

        var result = WithCompany(new TestPackModule(pack))
            .GivenExecuted(new DefineNumberSeries(Id(), "SI", "INV-", 4))
            .When(new ApplyCountryPack(Id(), TestPacks.Code));

        Assert.DoesNotContain(result.Simulated.Steps, s => s.Command is DefineNumberSeries);
        Assert.Equal(
            Json(Expected(pack, [.. TestPacks.Version1FreshKeys.Where(k => k != "number-series:SI")])),
            Json(StepCommands(result.Simulated)));
        result.ThenState(NumberSeries.Definition(Company, "SI"), new NumberSeriesState("SI", "INV-", 4));
    }

    // --- pack size ----------------------------------------------------------------------------

    [Fact]
    public void A_pack_larger_than_one_plan_is_refused_before_anything_runs()
    {
        // The kernel takes at most CommandPlan.DefaultMaxSteps steps per plan and the apply command is one of them.
        var result = WithCompany(new TestPackModule(TestPacks.Accounts(SetupPacks.MaxSteps + 1)))
            .When(new ApplyCountryPack(Id(), TestPacks.LargeCode))
            .ThenRefused("countrypack.too-large", "packCode");

        Assert.Equal(GivensOnly(new TestPackModule(TestPacks.Accounts(SetupPacks.MaxSteps + 1))).Log.Count, result.Kernel.Log.Count);
    }

    [Fact]
    public void A_pack_of_exactly_the_maximum_size_applies()
    {
        Assert.Equal(CommandPlan.DefaultMaxSteps - 1, SetupPacks.MaxSteps);
        Assert.Equal(249, SetupPacks.MaxSteps);

        var result = WithCompany(new TestPackModule(TestPacks.Accounts(SetupPacks.MaxSteps)))
            .When(new ApplyCountryPack(Id(), TestPacks.LargeCode));

        Assert.True(result.Executed.Committed);
        Assert.Equal(CommandPlan.DefaultMaxSteps, result.Simulated.Steps.Count);
        Assert.NotNull(result.Kernel.State<AccountState>(FinanceStreams.Account(Company, "1248")));
    }
}
