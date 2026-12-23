using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Finance.Tests.TestData;

namespace NewDay.Modules.Finance.Tests;

/// <summary>
/// Slice 1 spec S1: company.create and company.open-fiscal-year. The company id is in the payload
/// (identity runs company.create at tenant level); periods are the kernel's, opened as
/// <c>period.open</c> steps of the same plan.
/// </summary>
public sealed class CompanyTests
{
    private static readonly CompanyId Other = new(new Guid("00000000-0000-0000-0000-0000000000c2"));

    private static readonly CommandContext OtherCompany = TestContexts.Default with { Company = Other };

    private static (DateOnly Start, DateOnly End) Month(int year, int month, int lastDay) =>
        (new DateOnly(year, month, 1), new DateOnly(year, month, lastDay));

    private static readonly (DateOnly Start, DateOnly End)[] CalendarYear2026 =
    [
        Month(2026, 1, 31), Month(2026, 2, 28), Month(2026, 3, 31), Month(2026, 4, 30),
        Month(2026, 5, 31), Month(2026, 6, 30), Month(2026, 7, 31), Month(2026, 8, 31),
        Month(2026, 9, 30), Month(2026, 10, 31), Month(2026, 11, 30), Month(2026, 12, 31),
    ];

    private static readonly (DateOnly Start, DateOnly End)[] JulyToJune =
    [
        Month(2026, 7, 31), Month(2026, 8, 31), Month(2026, 9, 30), Month(2026, 10, 31),
        Month(2026, 11, 30), Month(2026, 12, 31), Month(2027, 1, 31), Month(2027, 2, 28),
        Month(2027, 3, 31), Month(2027, 4, 30), Month(2027, 5, 31), Month(2027, 6, 30),
    ];

    private static CreateCompany Create(Guid companyId, DateOnly fiscalYearStart, string currency = "EUR", string country = "XX", int decimals = 2, string name = "Demo Ltd") =>
        new(Id(), companyId, name, "12345678", currency, country, fiscalYearStart, decimals);

    private static CompanyCreated Created(Guid companyId, DateOnly fiscalYearStart) =>
        new(companyId, "Demo Ltd", "12345678", "EUR", 2, "XX", fiscalYearStart);

    /// <summary>The company as if identity had created it at tenant level: no fiscal year, no periods.</summary>
    private static Scenario WithTenantLevelCompany() =>
        FinanceScenario().Given(FinanceStreams.Company(Company), Created(Company.Value, new DateOnly(2026, 1, 1)));

    /// <summary>
    /// Asserts the plan's follow-up steps open these months, with ids derived from the scenario's tenant
    /// (<see cref="TestContexts.Default"/>, spec kernel-ids-audit K4/K5), and the calendar holds them open.
    /// </summary>
    private static void AssertMonthsOpened(ScenarioResult result, (DateOnly Start, DateOnly End)[] months, IReadOnlyList<(DateOnly Start, DateOnly End)>? alreadyOpen = null)
    {
        Command[] expected = [.. months.Select(m => new OpenPeriod(FiscalYears.OpenPeriodCommandId(TestContexts.Default.Tenant, Company, m.Start), m.Start, m.End))];
        Assert.Equal(1 + months.Length, result.Simulated.Steps.Count);
        Assert.All(result.Simulated.Steps, s => Assert.True(s.Succeeded));
        Assert.Equal(Json(expected), Json(result.Simulated.Steps.Skip(1).Select(s => s.Command).ToArray()));
        result.ThenState(
            Periods.Calendar(Company),
            new PeriodCalendar([.. (alreadyOpen ?? []).Concat(months).Select(m => new AccountingPeriod(m.Start, m.End, PeriodStatus.Open, []))]));
    }

    // --- company.create in the company's own context (S1) -------------------------------------

    [Fact]
    public void Creating_a_company_in_its_own_context_records_it_opens_the_fiscal_year_and_its_twelve_months()
    {
        // S1: the company, then its first fiscal year Jan..Dec, then one kernel period.open per month.
        var start = new DateOnly(2026, 1, 1);

        var result = FinanceScenario()
            .When(Create(Company.Value, start))
            .ThenEventsIn(FinanceStreams.Company(Company), Created(Company.Value, start))
            .ThenEventsIn(FinanceStreams.FiscalYear(Company, 2026), new FiscalYearOpened(Company.Value, start, new DateOnly(2026, 12, 31)))
            .ThenState(FinanceStreams.Company(Company), new CompanyState(Company.Value, "Demo Ltd", "12345678", "EUR", 2, "XX", start, 1))
            .ThenState(FinanceStreams.FiscalYear(Company, 2026), new FiscalYearState(start, new DateOnly(2026, 12, 31)));

        Assert.Equal(
            Json(new Event[] { Created(Company.Value, start), new FiscalYearOpened(Company.Value, start, new DateOnly(2026, 12, 31)) }),
            Json(result.Simulated.Steps[0].Events.Select(e => e.Event).ToArray()));
        AssertMonthsOpened(result, CalendarYear2026);
    }

    [Fact]
    public void A_fiscal_year_starting_in_July_runs_to_the_end_of_June_and_is_keyed_by_its_start_year()
    {
        var start = new DateOnly(2026, 7, 1);

        var result = FinanceScenario()
            .When(Create(Company.Value, start))
            .ThenEventsIn(FinanceStreams.FiscalYear(Company, 2026), new FiscalYearOpened(Company.Value, start, new DateOnly(2027, 6, 30)));

        AssertMonthsOpened(result, JulyToJune);
    }

    // --- company.create at tenant level --------------------------------------------------------

    [Fact]
    public void Creating_a_company_at_tenant_level_records_only_the_company()
    {
        // Identity runs company.create with no company in the context: no fiscal year and no periods
        // yet; the fiscal year is opened later in the new company's own context.
        var result = FinanceScenario()
            .As(TenantLevel)
            .When(Create(Company.Value, new DateOnly(2026, 1, 1)))
            .ThenEvents(Created(Company.Value, new DateOnly(2026, 1, 1)));

        Assert.Single(result.Simulated.Steps);
        Assert.Null(result.Kernel.State<FiscalYearState>(FinanceStreams.FiscalYear(Company, 2026)));
        Assert.Null(result.Kernel.State<PeriodCalendar>(Periods.Calendar(Company)));
        result.ThenState(FinanceStreams.Company(Company), new CompanyState(Company.Value, "Demo Ltd", "12345678", "EUR", 2, "XX", new DateOnly(2026, 1, 1), 1));
    }

    [Fact]
    public void A_company_needs_an_id() =>
        FinanceScenario()
            .As(TenantLevel)
            .When(Create(Guid.Empty, new DateOnly(2026, 1, 1)))
            .ThenRefused("company.id-required", "companyId");

    [Fact]
    public void A_company_cannot_be_created_from_the_context_of_another_company() =>
        FinanceScenario()
            .As(OtherCompany)
            .When(Create(Company.Value, new DateOnly(2026, 1, 1)))
            .ThenRefused("company.context-mismatch", "companyId");

    [Fact]
    public void Each_company_can_be_created_in_its_own_context() =>
        FinanceScenario()
            .As(OtherCompany)
            .When(Create(Other.Value, new DateOnly(2026, 1, 1)))
            .ThenEventsIn(FinanceStreams.Company(Other), Created(Other.Value, new DateOnly(2026, 1, 1)));

    [Fact]
    public void Creating_the_company_twice_is_refused() =>
        WithCompany()
            .When(NewCompany())
            .ThenRefused("company.exists");

    [Fact]
    public void Creating_the_company_twice_at_tenant_level_is_refused() =>
        FinanceScenario()
            .As(TenantLevel)
            .GivenExecuted(Create(Company.Value, new DateOnly(2026, 1, 1)))
            .When(Create(Company.Value, new DateOnly(2026, 1, 1)))
            .ThenRefused("company.exists");

    // --- company.create field rules ------------------------------------------------------------

    [Theory]
    [InlineData(0)]
    [InlineData(4)]
    public void Base_currency_decimals_from_zero_to_four_are_accepted(int decimals) =>
        FinanceScenario()
            .When(Create(Company.Value, new DateOnly(2026, 1, 1), currency: "JPY", decimals: decimals))
            .ThenEventsIn(
                FinanceStreams.Company(Company),
                new CompanyCreated(Company.Value, "Demo Ltd", "12345678", "JPY", decimals, "XX", new DateOnly(2026, 1, 1)));

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void A_company_needs_a_name(string name) =>
        // A null name never reaches the handler: the kernel's JSON contract refuses null for a non-nullable field.
        FinanceScenario()
            .When(Create(Company.Value, new DateOnly(2026, 1, 1), name: name))
            .ThenRefused("company.name-required", "name");

    [Theory]
    [InlineData("eur")]
    [InlineData("EU")]
    [InlineData("EURO")]
    [InlineData("E1R")]
    [InlineData("EUR\n")]
    [InlineData("")]
    public void The_base_currency_must_be_three_uppercase_letters(string currency) =>
        FinanceScenario()
            .When(Create(Company.Value, new DateOnly(2026, 1, 1), currency: currency))
            .ThenRefused("company.currency-invalid", "baseCurrency");

    [Theory]
    [InlineData(-1)]
    [InlineData(5)]
    public void Base_currency_decimals_outside_zero_to_four_are_refused(int decimals) =>
        FinanceScenario()
            .When(Create(Company.Value, new DateOnly(2026, 1, 1), decimals: decimals))
            .ThenRefused("company.currency-invalid", "baseCurrencyDecimals");

    [Theory]
    [InlineData("xx")]
    [InlineData("X")]
    [InlineData("XXX")]
    [InlineData("X1")]
    [InlineData("XX\n")]
    [InlineData("")]
    public void The_country_must_be_two_uppercase_letters(string country) =>
        FinanceScenario()
            .When(Create(Company.Value, new DateOnly(2026, 1, 1), country: country))
            .ThenRefused("company.country-invalid", "country");

    [Theory]
    [InlineData("2026-01-02")]
    [InlineData("2026-07-15")]
    [InlineData("2026-12-31")]
    public void The_fiscal_year_must_start_on_the_first_day_of_a_month(string start) =>
        FinanceScenario()
            .When(Create(Company.Value, Day(start)))
            .ThenRefused("company.fiscal-year-start-invalid", "fiscalYearStart");

    // --- company.open-fiscal-year --------------------------------------------------------------

    [Fact]
    public void Opening_the_first_fiscal_year_of_a_tenant_level_company_opens_its_twelve_months()
    {
        var start = new DateOnly(2026, 1, 1);

        var result = WithTenantLevelCompany()
            .When(new OpenFiscalYear(Id(), start))
            .ThenEventsIn(FinanceStreams.FiscalYear(Company, 2026), new FiscalYearOpened(Company.Value, start, new DateOnly(2026, 12, 31)))
            .ThenState(FinanceStreams.FiscalYear(Company, 2026), new FiscalYearState(start, new DateOnly(2026, 12, 31)));

        AssertMonthsOpened(result, CalendarYear2026);
    }

    [Fact]
    public void The_next_fiscal_year_can_be_opened_after_the_first()
    {
        (DateOnly Start, DateOnly End)[] months2027 =
        [
            Month(2027, 1, 31), Month(2027, 2, 28), Month(2027, 3, 31), Month(2027, 4, 30),
            Month(2027, 5, 31), Month(2027, 6, 30), Month(2027, 7, 31), Month(2027, 8, 31),
            Month(2027, 9, 30), Month(2027, 10, 31), Month(2027, 11, 30), Month(2027, 12, 31),
        ];

        var result = WithCompany()
            .When(new OpenFiscalYear(Id(), new DateOnly(2027, 1, 1)))
            .ThenEventsIn(FinanceStreams.FiscalYear(Company, 2027), new FiscalYearOpened(Company.Value, new DateOnly(2027, 1, 1), new DateOnly(2027, 12, 31)));

        AssertMonthsOpened(result, months2027, alreadyOpen: CalendarYear2026);
    }

    [Fact]
    public void A_company_without_periods_may_open_any_aligned_year_first() =>
        // Contiguity binds only once there are periods: a company migrating history may start in 2024.
        WithTenantLevelCompany()
            .When(new OpenFiscalYear(Id(), new DateOnly(2024, 1, 1)))
            .ThenEventsIn(FinanceStreams.FiscalYear(Company, 2024), new FiscalYearOpened(Company.Value, new DateOnly(2024, 1, 1), new DateOnly(2024, 12, 31)));

    [Fact]
    public void The_same_fiscal_year_again_overlaps() =>
        WithCompany()
            .When(new OpenFiscalYear(Id(), new DateOnly(2026, 1, 1)))
            .ThenRefused("company.fiscal-year-overlaps", "start");

    [Fact]
    public void A_fiscal_year_overlapping_any_kernel_period_is_refused() =>
        // A June 2026 period opened directly with the kernel's period.open blocks the whole 2026 year.
        WithTenantLevelCompany()
            .GivenExecuted(new OpenPeriod(Id(), new DateOnly(2026, 6, 1), new DateOnly(2026, 6, 30)))
            .When(new OpenFiscalYear(Id(), new DateOnly(2026, 1, 1)))
            .ThenRefused("company.fiscal-year-overlaps", "start");

    [Fact]
    public void The_year_just_before_the_open_ones_adjoins_them() =>
        WithCompany()
            .When(new OpenFiscalYear(Id(), new DateOnly(2025, 1, 1)))
            .ThenEventsIn(FinanceStreams.FiscalYear(Company, 2025), new FiscalYearOpened(Company.Value, new DateOnly(2025, 1, 1), new DateOnly(2025, 12, 31)));

    [Theory]
    [InlineData("2028-01-01")] // 2027 would be left without periods
    [InlineData("2024-01-01")] // 2025 would be left without periods
    public void A_fiscal_year_that_leaves_a_gap_to_the_open_years_is_refused(string start) =>
        WithCompany()
            .When(new OpenFiscalYear(Id(), Day(start)))
            .ThenRefused("company.fiscal-year-gap", "start");

    [Fact]
    public void A_fiscal_year_must_start_on_the_first_day_of_a_month() =>
        WithTenantLevelCompany()
            .When(new OpenFiscalYear(Id(), new DateOnly(2026, 1, 15)))
            .ThenRefused("company.fiscal-year-start-invalid", "start");

    [Fact]
    public void A_fiscal_year_must_start_in_the_month_the_company_s_fiscal_years_start()
    {
        // The company's fiscal years run July..June; a January start is not one of its years. No periods
        // exist yet, so neither overlap nor gap can be what refuses it.
        var julyCompany = FinanceScenario().Given(
            FinanceStreams.Company(Company),
            new CompanyCreated(Company.Value, "Demo Ltd", "12345678", "EUR", 2, "XX", new DateOnly(2026, 7, 1)));

        julyCompany
            .When(new OpenFiscalYear(Id(), new DateOnly(2026, 1, 1)))
            .ThenRefused("company.fiscal-year-start-invalid", "start");
    }

    [Fact]
    public void A_fiscal_year_starting_in_the_company_s_month_of_another_year_is_aligned() =>
        FinanceScenario()
            .Given(FinanceStreams.Company(Company), new CompanyCreated(Company.Value, "Demo Ltd", "12345678", "EUR", 2, "XX", new DateOnly(2026, 7, 1)))
            .When(new OpenFiscalYear(Id(), new DateOnly(2027, 7, 1)))
            .ThenEventsIn(FinanceStreams.FiscalYear(Company, 2027), new FiscalYearOpened(Company.Value, new DateOnly(2027, 7, 1), new DateOnly(2028, 6, 30)));

    [Fact]
    public void Opening_a_fiscal_year_needs_a_company_in_the_context() =>
        // Fiscal years belong to one company; tenant-wide there is no company to open them for.
        WithTenantLevelCompany()
            .As(TenantLevel)
            .When(new OpenFiscalYear(Id(), new DateOnly(2026, 1, 1)))
            .ThenRefused("company.context-required");

    [Fact]
    public void A_company_created_at_tenant_level_then_opens_its_first_year_in_its_own_context()
    {
        // End to end, two plans as identity and then the user run them: no seeded events.
        var kernel = new InMemoryKernel(new FinanceModule(), new MadeUpCountries());
        Assert.True(kernel.Execute(TenantLevel, CommandPlan.Of(NewCompany())).Succeeded);
        Assert.Null(kernel.State<PeriodCalendar>(Periods.Calendar(Company)));

        var open = CommandPlan.Of(new OpenFiscalYear(Id(), new DateOnly(2026, 1, 1)));
        var simulated = kernel.Simulate(TestContexts.Default, open);
        var executed = kernel.Execute(TestContexts.Default, open);

        Assert.True(simulated.Succeeded);
        Assert.True(executed.Committed);
        Assert.Equal(Json(simulated.Steps.Select(s => s.Command).ToArray()), Json(executed.Steps.Select(s => s.Command).ToArray()));
        Assert.Equal(13, executed.Steps.Count);
        Assert.Equal(
            Json(new PeriodCalendar([.. CalendarYear2026.Select(m => new AccountingPeriod(m.Start, m.End, PeriodStatus.Open, []))])),
            Json(kernel.State<PeriodCalendar>(Periods.Calendar(Company))));
    }

    // --- every other command needs the company ------------------------------------------------

    [Theory]
    [InlineData("company.open-fiscal-year")]
    [InlineData("account.create")]
    [InlineData("account.update")]
    [InlineData("dimension.create")]
    [InlineData("dimension.create-value")]
    [InlineData("dimension.set-global")]
    [InlineData("posting.create-customer-group")]
    [InlineData("posting.update-customer-group")]
    [InlineData("posting.set-general-setup")]
    [InlineData("posting.create-product-group")]
    [InlineData("posting.update-product-group")]
    [InlineData("tax.create-category")]
    [InlineData("tax.update-category")]
    [InlineData("tax.set-rate")]
    [InlineData("countrypack.apply")]
    public void Every_setup_command_needs_the_company_to_exist_first(string contract)
    {
        // Setup without a company has nowhere to belong; the caller is told to create the company.
        var result = FinanceScenario(new TestPackModule(TestPacks.Version1()))
            .When(CommandFor(contract))
            .ThenRefused("company.not-found");

        Assert.Equal("company.create", Error(result, "company.not-found").Suggestion?.Command);
    }

    [Fact]
    public void Setup_of_one_company_does_not_see_another_company()
    {
        // Everything is per company: the default company exists, the other context's does not.
        var kernel = new InMemoryKernel(new FinanceModule(), new MadeUpCountries());
        Assert.True(kernel.Execute(TestContexts.Default, CommandPlan.Of(NewCompany())).Succeeded);

        var refused = kernel.Execute(OtherCompany, CommandPlan.Of(NewAccount("1200")));

        Assert.False(refused.Committed);
        Assert.Contains(refused.Errors, e => e.Code == "company.not-found");
    }

    private static Command CommandFor(string contract) => contract switch
    {
        "company.open-fiscal-year" => new OpenFiscalYear(Id(), new DateOnly(2026, 1, 1)),
        "account.create" => NewAccount("1200"),
        "account.update" => new UpdateAccount(Id(), "1200", Name: "Receivables"),
        "dimension.create" => new CreateDimension(Id(), "DEPT", "Department"),
        "dimension.create-value" => new CreateDimensionValue(Id(), "DEPT", "SALES", "Sales"),
        "dimension.set-global" => new SetGlobalDimensions(Id(), "DEPT", null, null, null),
        "posting.create-customer-group" => new CreateCustomerPostingGroup(Id(), "DOMESTIC", "Domestic customers"),
        "posting.update-customer-group" => new UpdateCustomerPostingGroup(Id(), "DOMESTIC", "Domestic"),
        "posting.set-general-setup" => new SetGeneralPostingSetup(Id(), "DOMESTIC", "SERVICES"),
        "posting.create-product-group" => new CreateProductPostingGroup(Id(), "SERVICES", "Services"),
        "posting.update-product-group" => new UpdateProductPostingGroup(Id(), "SERVICES", "Services"),
        "tax.create-category" => new CreateTaxCategory(Id(), "STD", "Standard", TaxTreatment.Normal, [TestPacks.Std2024], new TaxPointRule(TaxPointBasis.SupplyDate)),
        "tax.update-category" => new UpdateTaxCategory(Id(), "STD", Name: "Standard rate"),
        "tax.set-rate" => new SetTaxRate(Id(), "STD", new DateOnly(2026, 7, 1), 25m),
        "countrypack.apply" => new ApplyCountryPack(Id(), TestPacks.Code),
        _ => throw new ArgumentOutOfRangeException(nameof(contract), contract, "No sample command for this contract."),
    };
}
