using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using NewDay.Modules.Sales;
using static NewDay.Modules.Projects.Tests.ProjectsTestData;

namespace NewDay.Modules.Projects.Tests;

/// <summary>
/// Spec services §5, time and materials (J32–J40, #76): approved, billable, uninvoiced entries become one sales invoice
/// posted by <c>sales.post-invoice</c> in the same plan, one line per entry, and are marked invoiced in the same commit.
/// </summary>
public sealed class TimeAndMaterialsBillingTests
{
    // #508 (spec invoice-line-person-names, Changes to other specs, J32): in the services givens R1 and R2 have no role and
    // no billing settings record exists, so the default `role` composes "{date} {description}"; no line names a person and
    // none carries a person text. The old text (with the name) is IL13c's personText under `name`.
    private static readonly (string, decimal, decimal, decimal)[] MonthLines =
    [
        ("2026-11-02 Requirements workshop", 6.5m, 80.00m, 520.00m),
        ("2026-11-02 Taxi to client", 1m, 18.40m, 18.40m),
        ("2026-11-03 Checkout page", 8m, 65.00m, 520.00m),
        ("2026-11-04 Checkout page", 7.25m, 65.00m, 471.25m),
    ];

    private static (string, decimal, decimal, decimal)[] Lines(SalesInvoicePosted invoice) =>
        [.. invoice.Lines.Select(l => (l.Description, l.Quantity, l.UnitPrice, l.Amount))];

    [Fact]
    public void J32_the_month_becomes_SI_1_through_sales_post_invoice_with_one_line_per_entry()
    {
        var result = WithMonthApproved().When(InvoiceTm(Nov30, Nov30));

        result.ThenNumbers("SI-1").ThenLedgerBalances();
        result.ThenLines((EstonianAccounts.Receivables, 1896.77m), (EstonianAccounts.Revenue, -1529.65m), (EstonianAccounts.VatPayable, -367.12m));
        Assert.Contains(result.Executed.Steps, s => s.Command is PostSalesInvoice p && p.CustomerId == CustomerC && s.Succeeded);

        var invoice = Invoice(result.Executed);
        Assert.Equal(("SI-1", CustomerC), (invoice.No, invoice.CustomerId));
        Assert.Equal(MonthLines, Lines(invoice));
        Assert.All(invoice.Lines, l => Assert.Null(l.PersonText));
        Assert.All(invoice.Lines, l => Assert.Equal((EstonianPostingGroups.Services, EstonianTaxCategories.Standard), (l.ProductGroup, l.TaxCategory)));
        Assert.Equal((1529.65m, 367.12m, 1896.77m), (invoice.Net, invoice.Tax, invoice.Total));
        Assert.Equal((Nov30, Nov30, new DateOnly(2026, 12, 14)), (invoice.VatDate, invoice.DocumentDate, invoice.DueDate));
        Assert.Equal(SalesStreams.Party(CustomerC), result.Executed.JournalEntries.Single().Lines[0].Party);
    }

    [Fact]
    public void J32_the_entries_and_the_project_are_marked_invoiced_in_the_same_commit()
    {
        var result = WithMonthApproved().When(InvoiceTm(Nov30, Nov30));

        Assert.Equal(
            Json(new ProjectInvoiced(Web1, "SI-1", Nov30, 1529.65m, [E1, X1, E2, E3], [])),
            Json(Assert.Single(Events<ProjectInvoiced>(result.Executed))));
        Assert.Equal(
            Json(new[] { E1, X1, E2, E3 }.Select(e => new ProjectEntryInvoiced(e, Web1, "SI-1", Nov30)).ToArray()),
            Json(Events<ProjectEntryInvoiced>(result.Executed).OrderBy(e => e.EntryId).ToArray()));
        foreach (var entry in new[] { E1, X1, E2, E3 })
        {
            Assert.Equal(("SI-1", (DateOnly?)Nov30), (Entry(result.Kernel, entry).InvoiceNo, Entry(result.Kernel, entry).InvoicedOn));
        }

        Assert.Null(Entry(result.Kernel, E4).InvoiceNo);
        Assert.Equal(Json(new ProjectPosition(Web1, 0m, 23.75m, 662.28m, 0m, 0m, 1529.65m, 0m)), Json(Position(result.Kernel)));
        Assert.Equal(Json(new[] { new ProjectInvoiceRef("SI-1", Nov30, 1529.65m, null) }), Json(ProjectLedger(result.Kernel)!.Invoices));
    }

    [Fact]
    public void J32_the_invoices_net_is_exactly_the_value_of_what_it_billed()
    {
        // [SCENARIO] One line per entry (open question 5): 3 × 0.33 h at 85.50 is 28.22 × 3 = 84.66 billed per entry, while
        // one grouped line of 0.99 h would be 84.65 and leave a cent between "unbilled value" and the invoice.
        var kernel = NewKernel(NewWeb1(resourcePrices: [new ProjectResourcePrice(R1, 85.50m)]));
        Guid[] entries = [Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid()];
        for (var i = 0; i < entries.Length; i++)
        {
            Run(kernel, Time(entries[i], R1, Analysis, Nov2.AddDays(i), 0.33m, "Call"));
        }

        Run(kernel, Approve(entries));
        Assert.Equal(84.66m, Position(kernel).UnbilledValue);

        var result = Run(kernel, InvoiceTm(Nov30, Nov30));

        Assert.Equal(84.66m, Invoice(result).Net);
        Assert.Equal(3, Invoice(result).Lines.Count);
        Assert.Equal(0m, Position(kernel).UnbilledValue);
        Assert.Equal(84.66m, Position(kernel).InvoicedNet);
    }

    [Fact]
    public void J33_simulating_the_invoice_previews_SI_1_and_writes_nothing()
    {
        // The scenario DSL simulates first and fails if anything changed or simulate and execute disagree.
        var result = WithMonthApproved().When(InvoiceTm(Nov30, Nov30));

        Assert.False(result.Simulated.Committed);
        Assert.Equal("SI-1", Assert.Single(result.Simulated.Numbers).Value);
        Assert.Equal(1529.65m, Assert.Single(Events<ProjectInvoiced>(result.Simulated)).Net);
        Assert.Equal(-1529.65m, result.Simulated.JournalEntries.Single().Lines.Single(l => l.Account == EstonianAccounts.Revenue).Amount.Amount);
    }

    [Fact]
    public void J33_after_a_simulation_the_next_real_invoice_still_gets_SI_1()
    {
        var kernel = MonthKernel();

        _ = kernel.Simulate(TestContexts.Default, CommandPlan.Of(InvoiceTm(Nov30, Nov30)));

        Assert.Null(Entry(kernel, E1).InvoiceNo);
        Assert.Equal("SI-1", Invoice(Run(kernel, InvoiceTm(Nov30, Nov30))).No);
    }

    [Fact]
    public void J34_billing_up_to_3_November_leaves_the_4th_unbilled_and_takes_its_tax_point_from_up_to()
    {
        var result = WithMonthApproved().When(InvoiceTm(Nov3, Nov30));

        var invoice = Invoice(result.Executed);
        Assert.Equal(MonthLines.Take(3).ToArray(), Lines(invoice));
        Assert.Equal((1058.40m, 254.02m), (invoice.Net, invoice.Tax));
        Assert.Equal(Nov3, invoice.VatDate);
        Assert.Null(Entry(result.Kernel, E3).InvoiceNo);
        Assert.Equal((7.25m, 471.25m), (Position(result.Kernel).UnbilledHours, Position(result.Kernel).UnbilledValue));
    }

    [Fact]
    public void J35_billing_named_entries_bills_only_those()
    {
        var result = WithMonthApproved().When(InvoiceTm(Nov30, Nov30, [E2]));

        var invoice = Invoice(result.Executed);
        Assert.Equal(MonthLines[2..3], Lines(invoice));
        Assert.Equal(520.00m, invoice.Net);
        Assert.Equal([E2], Assert.Single(Events<ProjectInvoiced>(result.Executed)).EntryIds);
        Assert.All(new[] { E1, X1, E3 }, e => Assert.Null(Entry(result.Kernel, e).InvoiceNo));
        Assert.Equal(1009.65m, Position(result.Kernel).UnbilledValue);
    }

    [Fact]
    public void J36_billing_again_finds_nothing_and_draws_no_number()
    {
        var kernel = MonthKernel(InvoiceTm(Nov30, Nov30));
        var before = Snapshot(kernel);

        var again = kernel.Execute(TestContexts.Default, CommandPlan.Of(InvoiceTm(Nov30, Nov30)));
        var named = kernel.Execute(TestContexts.Default, CommandPlan.Of(InvoiceTm(Nov30, Nov30, [E1])));

        AssertError(again, ProjectErrors.NothingToBill, "upTo");
        AssertError(named, ProjectErrors.EntryAlreadyInvoiced, "entryIds[0]");
        Assert.Contains("SI-1", Error(named, ProjectErrors.EntryAlreadyInvoiced).Message, StringComparison.Ordinal);
        Assert.Equal(before, Snapshot(kernel));
        Assert.Equal(1L, kernel.LastSequence(Company, SalesNumberSeries.Invoice));
    }

    [Fact]
    public void J36_nothing_approved_is_nothing_to_bill()
    {
        WithMonthRecorded().When(InvoiceTm(Nov30, Nov30)).ThenRefused(ProjectErrors.NothingToBill, "upTo");
        WithMonthApproved().When(InvoiceTm(new DateOnly(2026, 11, 1), Nov30)).ThenRefused(ProjectErrors.NothingToBill, "upTo");
    }

    [Fact]
    public void J37_named_entries_must_be_approved_billable_of_the_project_and_within_up_to()
    {
        var submitted = Guid.NewGuid();
        var other = Guid.NewGuid();
        var result = WithMonthApproved()
            .GivenExecuted(
                Time(submitted, R1, Analysis, Nov3, 1m, "Not approved yet"),
                NewWeb1(code: "WEB-2"),
                Time(other, R2, Dev, Nov3, 1m, "Other project", project: "WEB-2"),
                Approve(other))
            .When(InvoiceTm(Nov3, Nov30, [submitted, E4, other, E3]));

        result.ThenRefused(ProjectErrors.EntryNotApproved, "entryIds[0]")
            .ThenRefused(ProjectErrors.EntryNotBillable, "entryIds[1]")
            .ThenRefused(ProjectErrors.EntryNotInProject, "entryIds[2]")
            .ThenRefused(ProjectErrors.EntryAfterUpTo, "entryIds[3]");
    }

    [Fact]
    public void J37_rejected_and_reversed_entries_are_never_billed()
    {
        var rejected = Guid.NewGuid();
        var reversed = Guid.NewGuid();
        var result = WithMonthApproved()
            .GivenExecuted(
                Time(rejected, R1, Analysis, Nov3, 1m, "Rejected"),
                new RejectProjectEntry(Id(), rejected),
                Time(reversed, R1, Analysis, Nov3, 1m, "Reversed"),
                Approve(reversed),
                new ReverseProjectEntry(Id(), reversed))
            .When(InvoiceTm(Nov30, Nov30));

        Assert.Equal(1529.65m, Invoice(result.Executed).Net);
        Assert.DoesNotContain(rejected, Assert.Single(Events<ProjectInvoiced>(result.Executed)).EntryIds);
        Assert.DoesNotContain(reversed, Assert.Single(Events<ProjectInvoiced>(result.Executed)).EntryIds);
        WithMonthApproved()
            .GivenExecuted(Time(reversed, R1, Analysis, Nov3, 1m, "Reversed"), Approve(reversed), new ReverseProjectEntry(Id(), reversed))
            .When(InvoiceTm(Nov30, Nov30, [reversed]))
            .ThenRefused(ProjectErrors.EntryNotApproved, "entryIds[0]");
    }

    [Fact]
    public void J38_only_time_and_materials_projects_are_billed_for_time()
    {
        WithResources().GivenExecuted(NewFix1()).When(InvoiceTm(Nov30, Nov30, project: Fix1)).ThenRefused(ProjectErrors.BillingMethodMismatch, "projectCode");
        WithResources().When(InvoiceTm(Nov30, Nov30, project: "NOPE")).ThenRefused(ProjectErrors.ProjectNotFound, "projectCode");
    }

    [Fact]
    public void J39_in_a_closed_period_nothing_is_invoiced_marked_or_drawn()
    {
        var kernel = MonthKernel(new ClosePeriod(Id(), new DateOnly(2026, 11, 1)));
        var before = Snapshot(kernel);

        var result = kernel.Execute(TestContexts.Default, CommandPlan.Of(InvoiceTm(Nov30, Nov30)));

        Assert.False(result.Committed);
        Assert.Contains(result.Errors, e => e.Code == "period.closed");
        Assert.Equal(before, Snapshot(kernel));
        Assert.Null(Entry(kernel, E1).InvoiceNo);
        Assert.Equal(1529.65m, Position(kernel).UnbilledValue);
    }

    [Fact]
    public void J39_a_setup_refusal_of_the_sales_step_refuses_the_whole_plan()
    {
        // The sales step refuses a revenue group without posting setup; the project step must not commit on its own.
        var kernel = NewKernel(
            new CreateProductPostingGroup(Id(), "CONSULT", "Konsultatsioon"),
            NewWeb1() with { ProductGroup = "CONSULT" },
            RecordE1(),
            Approve(E1));

        var result = kernel.Execute(TestContexts.Default, CommandPlan.Of(InvoiceTm(Nov30, Nov30)));

        Assert.False(result.Committed);
        Assert.NotEmpty(result.Errors);
        Assert.Null(Entry(kernel, E1).InvoiceNo);
        Assert.Equal(0L, kernel.LastSequence(Company, SalesNumberSeries.Invoice));
    }

    [Fact]
    public void J40_the_projects_dimensions_go_onto_its_revenue_lines()
    {
        var result = WithResources()
            .GivenExecuted(
                new CreateDimension(Id(), "PROJECT", "Project"),
                new CreateDimensionValue(Id(), "PROJECT", Web1, "Acme web shop"),
                NewWeb1(dimensions: [new DimensionValueRef("PROJECT", Web1)]),
                RecordE1(),
                Approve(E1))
            .When(InvoiceTm(Nov30, Nov30));

        var revenue = result.Executed.JournalEntries.Single().Lines.Single(l => l.Account == EstonianAccounts.Revenue);
        Assert.NotEqual(0L, revenue.Dimensions.DimensionSetId);
        Assert.Equal(Json(revenue.Dimensions), Json(Assert.Single(Invoice(result.Executed).Lines).Dimensions));
    }

    [Fact]
    public void J32_in_the_shipped_distribution_the_month_is_billed_the_same_way()
    {
        // The server's module list (payments, CRM, documents, ...) contributes to sales.post-invoice too; the project
        // invoice must still be SI-1 with the same lines, and the projects module must be shipped.
        var kernel = new InMemoryKernel(ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules()));
        Given(kernel, TestContexts.Default, [.. Resources(), NewWeb1(), .. RecordMonth(), ApproveMonth()]);

        var result = Run(kernel, InvoiceTm(Nov30, Nov30));

        Assert.Equal(MonthLines, Lines(Invoice(result)));
        Assert.Equal(1896.77m, Invoice(result).Total);
        Assert.Equal(Json(new ProjectPosition(Web1, 0m, 23.75m, 662.28m, 0m, 0m, 1529.65m, 0m)), Json(Position(kernel)));
    }
}
