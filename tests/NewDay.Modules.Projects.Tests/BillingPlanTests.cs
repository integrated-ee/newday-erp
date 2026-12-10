using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Sales;
using static NewDay.Modules.Projects.Tests.ProjectsTestData;

namespace NewDay.Modules.Projects.Tests;

/// <summary>
/// Spec services §5, fixed price and milestones (J41–J48, #76): billing plan lines invoiced once through
/// <c>sales.post-invoice</c>, a milestone only once completed, with the plan line's date or the completion date as the
/// tax point.
/// </summary>
public sealed class BillingPlanTests
{
    private static Scenario WithFix1() => WithPack().GivenExecuted(NewFix1());

    private static Scenario WithMs1() => WithPack().GivenExecuted(NewMs1());

    // --- fixed price ------------------------------------------------------------------------------------

    [Fact]
    public void J41_a_fixed_price_instalment_is_one_invoice_line_with_its_date_as_tax_point()
    {
        var result = WithFix1().When(InvoicePlan(Fix1, Nov30, "F1"));

        result.ThenNumbers("SI-1");
        result.ThenLines((EstonianAccounts.Receivables, 6200.00m), (EstonianAccounts.Revenue, -5000.00m), (EstonianAccounts.VatPayable, -1200.00m));
        var invoice = Invoice(result.Executed);
        var line = Assert.Single(invoice.Lines);
        Assert.Equal(("November instalment", 1m, 5000.00m), (line.Description, line.Quantity, line.UnitPrice));
        Assert.Equal((Nov30, CustomerC), (invoice.VatDate, invoice.CustomerId));
        Assert.Contains(result.Executed.Steps, s => s.Command is PostSalesInvoice && s.Succeeded);
        Assert.Equal(Json(new ProjectInvoiced(Fix1, "SI-1", Nov30, 5000.00m, [], ["F1"])), Json(Assert.Single(Events<ProjectInvoiced>(result.Executed))));
        Assert.Equal(Json(new PlanLineProgress("F1", null, "SI-1", Nov30)), Json(ProjectLedger(result.Kernel, Fix1)!.PlanLines.Single(l => l.Code == "F1")));
        Assert.DoesNotContain(ProjectLedger(result.Kernel, Fix1)!.PlanLines, l => l.Code == "F2" && l.InvoiceNo is not null);
        Assert.Equal(5000.00m, Position(result.Kernel, Fix1).InvoicedNet);
    }

    [Fact]
    public void J42_plan_line_errors()
    {
        WithFix1().GivenExecuted(InvoicePlan(Fix1, Nov30, "F1")).When(InvoicePlan(Fix1, Nov30, "F1")).ThenRefused(ProjectErrors.PlanLineInvoiced, "lineCodes[0]");
        WithFix1().When(InvoicePlan(Fix1, Nov30, "ZZ")).ThenRefused(ProjectErrors.PlanLineNotFound, "lineCodes[0]");
        WithFix1().When(InvoicePlan(Fix1, Nov30)).ThenRefused(ProjectErrors.PlanLinesRequired, "lineCodes");
        WithFix1().When(InvoicePlan(Fix1, Nov30, "F2", "F2")).ThenRefused(ProjectErrors.PlanLineDuplicate, "lineCodes[1]");
        WithResources().GivenExecuted(NewWeb1()).When(InvoicePlan(Web1, Nov30, "F1")).ThenRefused(ProjectErrors.BillingMethodMismatch, "projectCode");
        WithFix1().When(InvoicePlan("NOPE", Nov30, "F1")).ThenRefused(ProjectErrors.ProjectNotFound, "projectCode");
    }

    [Fact]
    public void J42_an_invoiced_line_draws_no_second_number()
    {
        var kernel = new InMemoryKernel(ModuleCatalog.Build(AllModules()));
        Given(kernel, TestContexts.Default, [.. Setup(), NewFix1(), InvoicePlan(Fix1, Nov30, "F1")]);

        AssertError(kernel.Execute(TestContexts.Default, CommandPlan.Of(InvoicePlan(Fix1, Nov30, "F1"))), ProjectErrors.PlanLineInvoiced, "lineCodes[0]");

        Assert.Equal(1L, kernel.LastSequence(Company, SalesNumberSeries.Invoice));
    }

    [Fact]
    public void J43_an_instalment_invoiced_early_keeps_its_billing_period_end_as_tax_point()
    {
        var result = WithFix1().When(InvoicePlan(Fix1, Nov30, "F2"));

        var invoice = Invoice(result.Executed);
        Assert.Equal(Dec31, invoice.VatDate);
        Assert.Equal(Nov30, invoice.PostingDate);
    }

    [Fact]
    public void J48_lines_with_one_tax_point_share_an_invoice()
    {
        var both = NewFix1() with { BillingPlan = [new("F1", "Licence", 1000.00m, Nov30), new("F2", "Setup", 500.00m, Nov30)] };

        var result = WithPack().GivenExecuted(both).When(InvoicePlan(Fix1, Nov30, "F1", "F2"));

        var invoice = Invoice(result.Executed);
        Assert.Equal(["Licence", "Setup"], invoice.Lines.Select(l => l.Description).ToArray());
        Assert.Equal(1500.00m, invoice.Net);
        Assert.Equal(["F1", "F2"], Assert.Single(Events<ProjectInvoiced>(result.Executed)).PlanLineCodes);
    }

    [Fact]
    public void J48_lines_with_different_tax_points_cannot_share_an_invoice()
    {
        WithFix1().When(InvoicePlan(Fix1, Nov30, "F1", "F2")).ThenRefused(ProjectErrors.PlanLineDatesDiffer, "lineCodes");
        WithMs1().GivenExecuted(Complete("M1", Nov12), Complete("M2", Dec15))
            .When(InvoicePlan(Ms1, Dec15, "M1", "M2"))
            .ThenRefused(ProjectErrors.PlanLineDatesDiffer, "lineCodes");
    }

    // --- milestones ---------------------------------------------------------------------------------------

    [Fact]
    public void J44_a_milestone_is_invoiced_only_once_completed()
    {
        var result = WithMs1().When(InvoicePlan(Ms1, Nov20, "M1"));

        result.ThenRefused(ProjectErrors.MilestoneNotCompleted, "lineCodes[0]");
        Assert.Equal("project.complete-milestone", Error(result, ProjectErrors.MilestoneNotCompleted).Suggestion?.Command);
    }

    [Fact]
    public void J45_completing_a_milestone_records_its_date()
    {
        var result = WithMs1().When(Complete("M1", Nov12));

        result.ThenEvents(new ProjectMilestoneCompleted(Ms1, "M1", Nov12));
        result.ThenLines();
        Assert.Equal(Json(new PlanLineProgress("M1", Nov12, null, null)), Json(ProjectLedger(result.Kernel, Ms1)!.PlanLines.Single(l => l.Code == "M1")));
    }

    [Fact]
    public void J45_completion_errors()
    {
        WithMs1().GivenExecuted(Complete("M1", Nov12)).When(Complete("M1", Nov20)).ThenRefused(ProjectErrors.MilestoneAlreadyCompleted, "lineCode");
        WithMs1().When(Complete("M9", Nov12)).ThenRefused(ProjectErrors.PlanLineNotFound, "lineCode");
        WithFix1().When(Complete("F1", Nov12, project: Fix1)).ThenRefused(ProjectErrors.BillingMethodMismatch, "projectCode");
        WithResources().GivenExecuted(NewWeb1()).When(Complete("M1", Nov12, project: Web1)).ThenRefused(ProjectErrors.BillingMethodMismatch, "projectCode");
        WithMs1().When(Complete("M1", Nov12, project: "NOPE")).ThenRefused(ProjectErrors.ProjectNotFound, "projectCode");
    }

    [Fact]
    public void J46_the_completion_date_is_the_milestone_invoices_tax_point()
    {
        var result = WithMs1().GivenExecuted(Complete("M1", Nov12)).When(InvoicePlan(Ms1, Nov20, "M1"));

        result.ThenLines((EstonianAccounts.Receivables, 4960.00m), (EstonianAccounts.Revenue, -4000.00m), (EstonianAccounts.VatPayable, -960.00m));
        var invoice = Invoice(result.Executed);
        Assert.Equal((Nov12, Nov20), (invoice.VatDate, invoice.PostingDate));
        Assert.Equal(("Design approved", 4000.00m), (Assert.Single(invoice.Lines).Description, invoice.Net));
        Assert.Equal(Json(new PlanLineProgress("M1", Nov12, "SI-1", Nov20)), Json(ProjectLedger(result.Kernel, Ms1)!.PlanLines.Single(l => l.Code == "M1")));
    }

    [Fact]
    public void J47_milestone_2_reached_bill_12400_is_one_plan_that_simulates_first()
    {
        // [SCENARIO] The design doc's proposal: "Milestone 2 reached, bill €12,400". Completing and invoicing run as one
        // plan; the simulation shows the number preview and the revenue and writes nothing (the DSL checks), then the
        // execution commits exactly that.
        var result = WithMs1().When(Complete("M2", Dec15), InvoicePlan(Ms1, Dec15, "M2"));

        Assert.False(result.Simulated.Committed);
        Assert.Equal("SI-1", Assert.Single(result.Simulated.Numbers).Value);
        Assert.Equal(-12400.00m, result.Simulated.JournalEntries.Single().Lines.Single(l => l.Account == EstonianAccounts.Revenue).Amount.Amount);
        Assert.True(result.Executed.Committed);
        Assert.Equal((12400.00m, Dec15), (Invoice(result.Executed).Net, Invoice(result.Executed).VatDate));
        Assert.Equal(Json(new PlanLineProgress("M2", Dec15, "SI-1", Dec15)), Json(ProjectLedger(result.Kernel, Ms1)!.PlanLines.Single(l => l.Code == "M2")));
    }

    [Fact]
    public void J47_if_the_invoice_is_refused_the_completion_in_the_same_plan_is_not_kept()
    {
        var kernel = new InMemoryKernel(ModuleCatalog.Build(AllModules()));
        Given(kernel, TestContexts.Default, [.. Setup(), NewMs1(), new ClosePeriod(Id(), new DateOnly(2026, 11, 1))]);

        var result = kernel.Execute(TestContexts.Default, new CommandPlan(Guid.NewGuid(), [Complete("M2", Nov20), InvoicePlan(Ms1, Nov20, "M2")]));

        Assert.False(result.Committed);
        Assert.Contains(result.Errors, e => e.Code == "period.closed");
        Assert.DoesNotContain(ProjectLedger(kernel, Ms1)?.PlanLines ?? [], l => l.Code == "M2" && l.CompletedOn is not null);
    }
}
