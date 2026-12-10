using NewDay.Kernel;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using NewDay.Modules.Sales;
using static NewDay.Modules.Projects.Tests.ProjectsTestData;

namespace NewDay.Modules.Projects.Tests;

/// <summary>Spec services §3 (J11–J17, #74): projects with tasks, budget, billing method, billing plan and dimensions.</summary>
public sealed class ProjectTests
{
    private static readonly Guid Unknown = new("00000000-0000-4000-8000-0000000000ff");

    [Fact]
    public void J11_a_project_is_a_versioned_record_with_its_budget_totals()
    {
        var result = WithResources().When(NewWeb1());

        result.ThenNoEvents();
        var saved = Assert.Single(result.Executed.Records);
        Assert.Equal((ProjectStreams.Project(Company, Web1), 1L), (saved.Record, saved.Version));
        var expected = new ProjectState(
            Web1, "Acme web shop", CustomerC, BillingMethod.TimeAndMaterials, EstonianPostingGroups.Services, EstonianTaxCategories.Standard,
            Web1Tasks(), Web1Budget(), [], [], [], null, null, 2640.00m, 6800.00m, 1);
        Assert.Equal(Json(expected), Json(Project(result.Kernel)));
    }

    [Fact]
    public void J11_budget_amounts_are_rounded_per_line_half_away_from_zero()
    {
        // 0.15 × 25.50 = 3.825 → 3.83 and 0.15 × 65.00 = 9.75; plus 1 × 0.005 = 0.005 → 0.01 (banker's would give 0.00).
        var result = WithResources().When(NewWeb1() with
        {
            Budget = [new ProjectBudgetLine(Dev, R2, "Review", 0.15m, 25.50m, 65.00m), new ProjectBudgetLine(Dev, null, "Licence", 1m, 0.005m, 0.005m)],
        });

        var state = Project(result.Kernel)!;
        Assert.Equal((3.84m, 9.76m), (state.BudgetCost, state.BudgetValue));
    }

    [Fact]
    public void J12_header_errors_come_together()
    {
        var result = WithResources().When(NewWeb1(code: "web 1") with
        {
            Name = " ",
            CustomerId = Unknown,
            ProductGroup = "NOPE",
            TaxCategory = "NOPE",
        });

        result.ThenRefused(ProjectErrors.ProjectCodeInvalid, "projectCode")
            .ThenRefused(ProjectErrors.ProjectNameRequired, "name")
            .ThenRefused(SalesErrors.CustomerNotFound, "customerId")
            .ThenRefused(FinanceErrors.PostingGroupNotFound, "productGroup")
            .ThenRefused(FinanceErrors.TaxCategoryNotFound, "taxCategory");
    }

    [Theory]
    [InlineData("")]
    [InlineData("TOO-LONG-PROJECT-CODE")]
    [InlineData("web-1")]
    [InlineData("WEB/1")]
    public void J12_a_malformed_project_code_is_refused(string code) =>
        WithResources().When(NewWeb1(code: code)).ThenRefused(ProjectErrors.ProjectCodeInvalid, "projectCode");

    [Fact]
    public void J12_a_20_character_code_with_dots_dashes_and_underscores_is_valid() =>
        WithResources().When(NewWeb1(code: "P_2026.001-ACME-WEB1")).ThenNoEvents();

    [Fact]
    public void J12_task_errors_come_together_on_their_lines()
    {
        var result = WithResources().When(NewWeb1() with
        {
            Tasks = [new(Analysis, "Analysis"), new(Analysis, "Again"), new("bad code", "Bad"), new("OK", " ")],
            Budget = null,
        });

        result.ThenRefused(ProjectErrors.TaskDuplicate, "tasks[1].code")
            .ThenRefused(ProjectErrors.TaskCodeInvalid, "tasks[2].code")
            .ThenRefused(ProjectErrors.TaskNameRequired, "tasks[3].name");
    }

    [Fact]
    public void J12_a_project_needs_a_task() =>
        WithResources().When(NewWeb1() with { Tasks = [], Budget = null }).ThenRefused(ProjectErrors.TasksRequired, "tasks");

    [Fact]
    public void J12_budget_errors_come_together_on_their_lines()
    {
        var result = WithResources().When(NewWeb1() with
        {
            Budget =
            [
                new("NOTASK", null, "x", 1m, 1m, 1m),
                new(Analysis, Unknown, "x", 1m, 1m, 1m),
                new(Analysis, null, "x", 0m, 1m, 1m),
                new(Analysis, null, "x", 1m, 1m, -1m),
                new(Analysis, null, "x", 1m, -1m, 1m),
            ],
        });

        result.ThenRefused(ProjectErrors.BudgetTaskNotFound, "budget[0].taskCode")
            .ThenRefused(ProjectErrors.ResourceNotFound, "budget[1].resourceId")
            .ThenRefused(ProjectErrors.BudgetQuantityInvalid, "budget[2].quantity")
            .ThenRefused(ProjectErrors.BudgetPriceInvalid, "budget[3].unitPrice")
            .ThenRefused(ProjectErrors.BudgetPriceInvalid, "budget[4].unitCost");
    }

    [Fact]
    public void J12_resource_prices_name_known_resources_once_each()
    {
        WithResources()
            .When(NewWeb1(resourcePrices: [new(R1, 70m), new(R1, 75m)]))
            .ThenRefused(ProjectErrors.ResourcePriceDuplicate, "resourcePrices[1].resourceId");
        WithResources()
            .When(NewWeb1(resourcePrices: [new(Unknown, 70m)]))
            .ThenRefused(ProjectErrors.ResourceNotFound, "resourcePrices[0].resourceId");
        WithResources()
            .When(NewWeb1(resourcePrices: [new(R1, -1m)]))
            .ThenRefused(ProjectErrors.ResourcePriceInvalid, "resourcePrices[0].unitPrice");
    }

    [Fact]
    public void J12_the_end_date_may_not_be_before_the_start_date_but_may_equal_it()
    {
        WithResources().When(NewWeb1(startDate: Dec2, endDate: Nov30)).ThenRefused(ProjectErrors.EndBeforeStart, "endDate");
        WithResources().When(NewWeb1(startDate: Nov30, endDate: Nov30)).ThenNoEvents();
    }

    [Fact]
    public void J12_an_unknown_dimension_value_is_refused_on_the_dimensions()
    {
        var result = WithResources()
            .GivenExecuted(new CreateDimension(Id(), "PROJECT", "Project"))
            .When(NewWeb1(dimensions: [new DimensionValueRef("PROJECT", "NOPE")]));

        Assert.False(result.Executed.Committed);
        var error = Error(result, FinanceErrors.DimensionValueNotFound);
        Assert.StartsWith("dimensions", error.Field, StringComparison.Ordinal);
    }

    // --- J13 billing plan ---------------------------------------------------------------------------

    [Fact]
    public void J13_a_time_and_materials_project_has_no_billing_plan() =>
        WithResources()
            .When(NewWeb1() with { BillingPlan = [new("F1", "Instalment", 100m, Nov30)] })
            .ThenRefused(ProjectErrors.BillingPlanNotAllowed, "billingPlan");

    [Fact]
    public void J13_fixed_price_and_milestone_projects_need_a_billing_plan()
    {
        WithPack().When(NewFix1() with { BillingPlan = null }).ThenRefused(ProjectErrors.BillingPlanRequired, "billingPlan");
        WithPack().When(NewMs1() with { BillingPlan = [] }).ThenRefused(ProjectErrors.BillingPlanRequired, "billingPlan");
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("1.005")]
    public void J13_a_plan_line_amount_must_be_positive_at_currency_precision(string amount) =>
        WithPack()
            .When(NewFix1() with { BillingPlan = [new("F1", "Instalment", decimal.Parse(amount, System.Globalization.CultureInfo.InvariantCulture), Nov30)] })
            .ThenRefused(ProjectErrors.PlanLineAmountInvalid, "billingPlan[0].amount");

    [Fact]
    public void J13_plan_line_codes_are_unique_and_lines_need_a_description()
    {
        var result = WithPack().When(NewFix1() with
        {
            BillingPlan = [new("F1", "One", 100m, Nov30), new("F1", "Two", 100m, Dec31), new("F3", " ", 100m, Dec31)],
        });

        result.ThenRefused(ProjectErrors.PlanLineDuplicate, "billingPlan[1].code")
            .ThenRefused(ProjectErrors.PlanLineDescriptionRequired, "billingPlan[2].description");
    }

    [Fact]
    public void J13_a_fixed_price_project_keeps_its_plan()
    {
        var result = WithPack().When(NewFix1());

        var state = Project(result.Kernel, Fix1)!;
        Assert.Equal(BillingMethod.FixedPrice, state.BillingMethod);
        Assert.Equal(["F1", "F2"], state.BillingPlan.Select(l => l.Code).ToArray());
        Assert.Equal(10000.00m, state.BillingPlan.Sum(l => l.Amount));
    }

    // --- J14, J15 ------------------------------------------------------------------------------------

    [Fact]
    public void J14_an_existing_project_code_is_refused_suggesting_project_update()
    {
        var result = WithWeb1().When(NewWeb1());

        result.ThenRefused(ProjectErrors.ProjectExists, "projectCode");
        Assert.Equal("project.update", Error(result, ProjectErrors.ProjectExists).Suggestion?.Command);
    }

    [Fact]
    public void J15_an_update_adds_a_task_and_keeps_what_it_leaves_out()
    {
        var tasks = Web1Tasks().Append(new ProjectTask("TEST", "Testing")).ToArray();

        var result = WithWeb1().When(new UpdateProject(Id(), Web1, Name: "Acme web shop 2", Tasks: tasks, ExpectedVersion: 1));

        Assert.Equal(2L, Assert.Single(result.Executed.Records).Version);
        var state = Project(result.Kernel)!;
        Assert.Equal("Acme web shop 2", state.Name);
        Assert.Equal(Json(tasks), Json(state.Tasks));
        Assert.Equal(Json(Web1Budget()), Json(state.Budget));
        Assert.Equal((2640.00m, 6800.00m), (state.BudgetCost, state.BudgetValue));
        Assert.Equal(2L, state.Version);
    }

    [Fact]
    public void J15_an_empty_budget_clears_it_and_the_totals_follow()
    {
        var result = WithWeb1().When(new UpdateProject(Id(), Web1, Budget: []));

        var state = Project(result.Kernel)!;
        Assert.Empty(state.Budget);
        Assert.Equal((0m, 0m), (state.BudgetCost, state.BudgetValue));
    }

    [Fact]
    public void J15_dates_are_cleared_by_explicit_null_and_kept_when_left_out()
    {
        var kernel = NewKernel(NewWeb1(startDate: new DateOnly(2026, 11, 1), endDate: Dec31));

        Run(kernel, new UpdateProject(Id(), Web1, Name: "Renamed"));
        Assert.Equal((new DateOnly(2026, 11, 1), Dec31), (Project(kernel)!.StartDate, Project(kernel)!.EndDate));

        Run(kernel, new UpdateProject(Id(), Web1, EndDate: new Optional<DateOnly?>(null)));
        Assert.Equal((new DateOnly(2026, 11, 1), (DateOnly?)null), (Project(kernel)!.StartDate, Project(kernel)!.EndDate));
    }

    [Fact]
    public void J15_nothing_changed_saves_nothing_and_stale_or_unknown_is_refused()
    {
        var unchanged = WithWeb1().When(new UpdateProject(Id(), Web1, Name: "Acme web shop", Tasks: Web1Tasks()));
        Assert.Empty(unchanged.Executed.Records);

        WithWeb1()
            .GivenExecuted(new UpdateProject(Id(), Web1, Name: "Renamed"))
            .When(new UpdateProject(Id(), Web1, Name: "Again", ExpectedVersion: 1))
            .ThenRefused(ProjectErrors.ProjectVersionConflict, "expectedVersion");

        var unknown = WithWeb1().When(new UpdateProject(Id(), "NOPE", Name: "x"));
        unknown.ThenRefused(ProjectErrors.ProjectNotFound, "projectCode");
        Assert.Equal("project.create", Error(unknown, ProjectErrors.ProjectNotFound).Suggestion?.Command);
    }

    [Fact]
    public void J15_an_update_is_checked_like_a_create()
    {
        WithWeb1()
            .When(new UpdateProject(Id(), Web1, Tasks: [new(Analysis, "A"), new(Analysis, "B")]))
            .ThenRefused(ProjectErrors.TaskDuplicate, "tasks[1].code");
        WithWeb1()
            .When(new UpdateProject(Id(), Web1, BillingPlan: [new("F1", "Instalment", 100m, Nov30)]))
            .ThenRefused(ProjectErrors.BillingPlanNotAllowed, "billingPlan");
    }

    // --- J16, J17 --------------------------------------------------------------------------------------

    [Fact]
    public void J16_a_task_with_entries_cannot_be_removed_but_one_without_can()
    {
        WithWeb1()
            .GivenExecuted(RecordE1())
            .When(new UpdateProject(Id(), Web1, Tasks: [new(Dev, "Development"), new(Pm, "Project management", false)], Budget: [Web1Budget()[1]]))
            .ThenRefused(ProjectErrors.TaskInUse, "tasks");

        var removed = WithWeb1()
            .GivenExecuted(RecordE1())
            .When(new UpdateProject(Id(), Web1, Tasks: [new(Analysis, "Analysis"), new(Dev, "Development")]));
        Assert.Equal([Analysis, Dev], Project(removed.Kernel)!.Tasks.Select(t => t.Code).ToArray());
    }

    [Fact]
    public void J16_a_rejected_entry_still_keeps_its_task()
    {
        // The entry stays in the project ledger after rejection; its task must stay so the entry still makes sense.
        WithWeb1()
            .GivenExecuted(RecordE1(), new RejectProjectEntry(Id(), E1))
            .When(new UpdateProject(Id(), Web1, Tasks: [new(Dev, "Development"), new(Pm, "Project management", false)], Budget: []))
            .ThenRefused(ProjectErrors.TaskInUse, "tasks");
    }

    [Fact]
    public void J17_an_invoiced_plan_line_cannot_change_but_an_uninvoiced_one_can()
    {
        var invoiced = WithPack().GivenExecuted(NewFix1(), InvoicePlan(Fix1, Nov30, "F1"));

        invoiced
            .When(new UpdateProject(Id(), Fix1, BillingPlan: [new("F1", "November instalment", 5500.00m, Nov30), new("F2", "December instalment", 5000.00m, Dec31)]))
            .ThenRefused(ProjectErrors.PlanLineLocked, "billingPlan");
        WithPack().GivenExecuted(NewFix1(), InvoicePlan(Fix1, Nov30, "F1"))
            .When(new UpdateProject(Id(), Fix1, BillingPlan: [new("F2", "December instalment", 5000.00m, Dec31)]))
            .ThenRefused(ProjectErrors.PlanLineLocked, "billingPlan");

        var changed = WithPack().GivenExecuted(NewFix1(), InvoicePlan(Fix1, Nov30, "F1"))
            .When(new UpdateProject(Id(), Fix1, BillingPlan: [new("F1", "November instalment", 5000.00m, Nov30), new("F2", "December instalment", 6000.00m, Dec31)]));
        Assert.Equal(6000.00m, Project(changed.Kernel, Fix1)!.BillingPlan.Single(l => l.Code == "F2").Amount);
    }

    [Fact]
    public void J17_a_completed_milestone_is_locked_too()
    {
        WithPack()
            .GivenExecuted(NewMs1(), Complete("M1", Nov12))
            .When(new UpdateProject(Id(), Ms1, BillingPlan: [new("M1", "Design approved", 4500.00m, new DateOnly(2026, 11, 15)), new("M2", "Go-live", 12400.00m, Dec15)]))
            .ThenRefused(ProjectErrors.PlanLineLocked, "billingPlan");
    }
}
