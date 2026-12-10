using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Sales;
using static NewDay.Modules.Projects.Tests.ProjectsTestData;

namespace NewDay.Modules.Projects.Tests;

/// <summary>
/// Spec services J49–J51: crediting a project invoice with the existing <c>sales.post-credit-memo</c> makes what it billed
/// billable again (corrections by reversal), and retrying a committed command returns its stored result instead of
/// billing, completing or approving twice.
/// </summary>
public sealed class ProjectCreditAndRetryTests
{
    // --- J49, J50 crediting ---------------------------------------------------------------------------------

    [Fact]
    public void J49_crediting_SI_1_makes_its_entries_unbilled_again()
    {
        var kernel = MonthKernel(InvoiceTm(Nov30, Nov30));

        var credit = Run(kernel, CreditMemo("SI-1", Dec2));

        Assert.Equal("SC-1", Assert.Single(credit.Numbers).Value);
        Assert.Equal(
            Json(new ProjectInvoiceCredited(Web1, "SI-1", "SC-1", Dec2, 1529.65m, [E1, X1, E2, E3], [])),
            Json(Assert.Single(Events<ProjectInvoiceCredited>(credit))));
        Assert.Equal(
            Json(new[] { E1, X1, E2, E3 }.Select(e => new ProjectEntryInvoiceCredited(e, Web1, "SI-1", "SC-1", Dec2)).ToArray()),
            Json(Events<ProjectEntryInvoiceCredited>(credit).OrderBy(e => e.EntryId).ToArray()));
        Assert.All(new[] { E1, X1, E2, E3 }, e => Assert.Equal(((string?)null, (DateOnly?)null), (Entry(kernel, e).InvoiceNo, Entry(kernel, e).InvoicedOn)));
        Assert.Equal(Json(new ProjectPosition(Web1, 0m, 23.75m, 662.28m, 21.75m, 1529.65m, 0m, 0m)), Json(Position(kernel)));
        Assert.Equal(Json(new[] { new ProjectInvoiceRef("SI-1", Nov30, 1529.65m, "SC-1") }), Json(ProjectLedger(kernel)!.Invoices));
    }

    [Fact]
    public void J49_the_credit_memo_reverses_the_invoice_through_sales_and_the_customer_owes_nothing()
    {
        var kernel = MonthKernel(InvoiceTm(Nov30, Nov30));

        var credit = Run(kernel, CreditMemo("SI-1", Dec2));

        Assert.Equal(
            new[] { (EstonianAccounts.Receivables, -1896.77m), (EstonianAccounts.Revenue, 1529.65m), (EstonianAccounts.VatPayable, 367.12m) },
            AccountsAndAmounts(credit.JournalEntries.Single()));
        Assert.Equal(0m, Balance(kernel, EstonianAccounts.Receivables, SalesStreams.Party(CustomerC)));
    }

    [Fact]
    public void J49_after_the_credit_the_month_is_billed_again_as_SI_2_with_the_same_lines()
    {
        var kernel = MonthKernel();
        var si1 = Invoice(Run(kernel, InvoiceTm(Nov30, Nov30)));
        Run(kernel, CreditMemo("SI-1", Dec2));

        var si2 = Invoice(Run(kernel, InvoiceTm(Nov30, Dec2)));

        Assert.Equal("SI-2", si2.No);
        Assert.Equal(
            Json(si1.Lines.Select(l => new { l.Description, l.Quantity, l.UnitPrice, l.Amount, l.TaxAmount })),
            Json(si2.Lines.Select(l => new { l.Description, l.Quantity, l.UnitPrice, l.Amount, l.TaxAmount })));
        Assert.All(new[] { E1, X1, E2, E3 }, e => Assert.Equal("SI-2", Entry(kernel, e).InvoiceNo));
        Assert.Equal(1529.65m, Position(kernel).InvoicedNet);
        Assert.Equal(
            Json(new[] { new ProjectInvoiceRef("SI-1", Nov30, 1529.65m, "SC-1"), new ProjectInvoiceRef("SI-2", Dec2, 1529.65m, null) }),
            Json(ProjectLedger(kernel)!.Invoices));
    }

    [Fact]
    public void J50_crediting_a_milestone_invoice_keeps_the_completion_and_frees_the_line()
    {
        var kernel = new InMemoryKernel(ModuleCatalog.Build(AllModules()));
        Given(kernel, TestContexts.Default, [.. Setup(), NewMs1(), Complete("M1", Nov12), InvoicePlan(Ms1, Nov20, "M1")]);

        var credit = Run(kernel, CreditMemo("SI-1", Nov30));

        Assert.Equal(
            Json(new ProjectInvoiceCredited(Ms1, "SI-1", "SC-1", Nov30, 4000.00m, [], ["M1"])),
            Json(Assert.Single(Events<ProjectInvoiceCredited>(credit))));
        Assert.Equal(Json(new PlanLineProgress("M1", Nov12, null, null)), Json(ProjectLedger(kernel, Ms1)!.PlanLines.Single(l => l.Code == "M1")));

        var again = Invoice(Run(kernel, InvoicePlan(Ms1, Nov30, "M1")));
        Assert.Equal(("SI-2", Nov12), (again.No, again.VatDate));
    }

    [Fact]
    public void J49_crediting_an_invoice_that_is_no_project_invoice_touches_no_project()
    {
        var kernel = MonthKernel(new PostSalesInvoice(Id(), CustomerC, Nov20, [new SalesLine("Hardware", 1m, 100m, EstonianPostingGroups.Services, EstonianTaxCategories.Standard)]));

        var credit = Run(kernel, CreditMemo("SI-1", Nov30));

        Assert.Empty(Events<ProjectInvoiceCredited>(credit));
        Assert.Empty(Events<ProjectEntryInvoiceCredited>(credit));
        Assert.Equal(1529.65m, Position(kernel).UnbilledValue);
    }

    // --- J51 retries ------------------------------------------------------------------------------------------

    /// <summary>The same command again: once as the same plan, once alone in a new plan (a client that lost the plan id).</summary>
    private static ExecutionResult[] Retry(InMemoryKernel kernel, Command command, CommandContext? context = null) =>
    [
        kernel.Execute(context ?? TestContexts.Default, CommandPlan.Of(command)),
        kernel.Execute(context ?? TestContexts.Default, new CommandPlan(Guid.NewGuid(), [command])),
    ];

    private static void AssertStoredResult(ExecutionResult first, ExecutionResult retry)
    {
        Assert.True(retry.Committed && retry.Succeeded, $"The retry must succeed, but got {Json(retry.Errors)}");
        Assert.True(retry.Duplicate, "The retry must be reported as a duplicate.");
        Assert.Equal(Json(first.Numbers), Json(retry.Numbers));
        Assert.Equal(Json(first.JournalEntries), Json(retry.JournalEntries));
    }

    [Fact]
    public void J51_retrying_the_billing_returns_SI_1_again_instead_of_nothing_to_bill()
    {
        var kernel = MonthKernel();
        var bill = InvoiceTm(Nov30, Nov30);
        var first = Run(kernel, bill);
        var before = Snapshot(kernel);

        foreach (var retry in Retry(kernel, bill))
        {
            AssertStoredResult(first, retry);
            Assert.Equal("SI-1", Assert.Single(retry.Numbers).Value);
        }

        Assert.Equal(before, Snapshot(kernel));
        Assert.Equal(1L, kernel.LastSequence(Company, SalesNumberSeries.Invoice));
        Assert.Equal(1529.65m, Position(kernel).InvoicedNet);
    }

    [Fact]
    public void J51_retrying_a_plan_line_invoice_and_a_completion_returns_their_stored_results()
    {
        var kernel = new InMemoryKernel(ModuleCatalog.Build(AllModules()));
        Given(kernel, TestContexts.Default, [.. Setup(), NewMs1()]);
        var complete = Complete("M1", Nov12);
        var bill = InvoicePlan(Ms1, Nov20, "M1");
        var completed = Run(kernel, complete);
        var billed = Run(kernel, bill);
        var before = Snapshot(kernel);

        foreach (var retry in Retry(kernel, complete))
        {
            AssertStoredResult(completed, retry);
        }

        foreach (var retry in Retry(kernel, bill))
        {
            AssertStoredResult(billed, retry);
        }

        Assert.Equal(before, Snapshot(kernel));
    }

    [Fact]
    public void J51_retrying_an_approval_and_a_credit_memo_returns_their_stored_results()
    {
        var kernel = NewKernel([NewWeb1(), .. RecordMonth()]);
        var approve = ApproveMonth();
        var approved = Run(kernel, approve);
        Run(kernel, InvoiceTm(Nov30, Nov30));
        var credit = CreditMemo("SI-1", Dec2);
        var credited = Run(kernel, credit);
        var before = Snapshot(kernel);

        foreach (var retry in Retry(kernel, approve))
        {
            AssertStoredResult(approved, retry);
        }

        foreach (var retry in Retry(kernel, credit))
        {
            AssertStoredResult(credited, retry);
        }

        Assert.Equal(before, Snapshot(kernel));
        Assert.Equal(1529.65m, Position(kernel).UnbilledValue);
    }

    [Fact]
    public void J51_an_agent_retrying_its_recorded_time_gets_the_stored_result_not_entry_exists()
    {
        var kernel = NewKernel(NewWeb1());
        var record = RecordE1();
        var first = Run(kernel, record, TestContexts.AgentForUser);
        var before = Snapshot(kernel);

        foreach (var retry in Retry(kernel, record, TestContexts.AgentForUser))
        {
            AssertStoredResult(first, retry);
        }

        Assert.Equal(before, Snapshot(kernel));
        Assert.Equal(6.5m, Position(kernel).SubmittedHours);
    }
}
