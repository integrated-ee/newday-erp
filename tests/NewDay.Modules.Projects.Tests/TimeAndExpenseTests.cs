using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Documents;
using static NewDay.Modules.Projects.Tests.ProjectsTestData;

namespace NewDay.Modules.Projects.Tests;

/// <summary>
/// Spec services §4 (J18–J31, #75): time and expense entries priced when recorded, approved by a person only, rejected or
/// reversed, receipts as attachments, and the project's unbilled hours and value (#75's done-when).
/// </summary>
public sealed class TimeAndExpenseTests
{
    // --- J18–J22 recording and pricing ---------------------------------------------------------------

    [Fact]
    public void J18_recording_time_prices_it_from_the_resource_and_leaves_it_waiting_for_approval()
    {
        var result = WithWeb1().When(RecordE1());

        result.ThenEvents(new ProjectTimeRecorded(E1, Web1, Analysis, R1, R1Name, Nov2, 6.5m, "Requirements workshop", true, 30.00m, 80.00m, 195.00m, 520.00m));
        result.ThenLines();
        var entry = Entry(result.Kernel, E1);
        Assert.Equal((ProjectEntryKind.Time, ProjectEntryStatus.Submitted, (string?)null), (entry.Kind, entry.Status, entry.InvoiceNo));
        Assert.Equal(Json(new ProjectPosition(Web1, 6.5m, 0m, 0m, 0m, 0m, 0m, 0m)), Json(Position(result.Kernel)));
    }

    [Fact]
    public void J18_the_entry_state_carries_what_billing_needs()
    {
        var result = WithWeb1().When(RecordE1());

        var expected = new ProjectEntryState(
            E1, ProjectEntryKind.Time, Web1, Analysis, R1, R1Name, Nov2, 6.5m, "Requirements workshop", true, 30.00m, 80.00m, 195.00m, 520.00m,
            ProjectEntryStatus.Submitted, null, null);
        Assert.Equal(Json(expected), Json(Entry(result.Kernel, E1)));
    }

    [Fact]
    public void J19_the_projects_resource_price_overrides_the_resources_sales_price_but_not_its_cost()
    {
        var result = WithResources().GivenExecuted(NewWeb1(resourcePrices: [new ProjectResourcePrice(R2, 70.00m)])).When(RecordE2());

        var recorded = Assert.Single(Events<ProjectTimeRecorded>(result.Executed));
        Assert.Equal((25.50m, 70.00m, 204.00m, 560.00m), (recorded.UnitCost, recorded.UnitPrice, recorded.Cost, recorded.Value));
    }

    [Fact]
    public void J20_the_price_of_the_entry_date_applies_and_is_kept_when_prices_change_later()
    {
        var friday = new DateOnly(2026, 11, 13);
        var monday = new DateOnly(2026, 11, 16);
        var kernel = NewKernel(NewWeb1(), new SetResourcePrice(Id(), R1, monday, 32.00m, 85.00m));
        var before = Guid.NewGuid();
        var after = Guid.NewGuid();

        Run(kernel, Time(before, R1, Analysis, friday, 1m, "Before"));
        Run(kernel, Time(after, R1, Analysis, monday, 1m, "After"));
        Run(kernel, new SetResourcePrice(Id(), R1, monday, 40.00m, 99.00m));

        Assert.Equal((30.00m, 80.00m), (Entry(kernel, before).UnitCost, Entry(kernel, before).UnitPrice));
        Assert.Equal((32.00m, 85.00m), (Entry(kernel, after).UnitCost, Entry(kernel, after).UnitPrice));
    }

    [Fact]
    public void J21_cost_and_value_are_rounded_per_entry_half_away_from_zero()
    {
        // 0.15 h × 25.50 = 3.825: half away from zero gives 3.83 (banker's rounding would give 3.82).
        var result = WithWeb1().When(Time(E2, R2, Dev, Nov3, 0.15m, "Review"));

        var recorded = Assert.Single(Events<ProjectTimeRecorded>(result.Executed));
        Assert.Equal((3.83m, 9.75m), (recorded.Cost, recorded.Value));
    }

    [Fact]
    public void J22_billable_defaults_to_the_task_and_may_be_turned_off()
    {
        var pm = WithWeb1().When(RecordE4());
        Assert.False(Assert.Single(Events<ProjectTimeRecorded>(pm.Executed)).Billable);

        var off = WithWeb1().When(Time(E1, R1, Analysis, Nov2, 1m, "Internal call", billable: false));
        Assert.False(Assert.Single(Events<ProjectTimeRecorded>(off.Executed)).Billable);

        var on = WithWeb1().When(Time(E4, R1, Pm, Nov5, 1m, "Status call billed on request", billable: true));
        Assert.True(Assert.Single(Events<ProjectTimeRecorded>(on.Executed)).Billable);
    }

    [Fact]
    public void J22_entries_on_fixed_price_and_milestone_projects_are_never_billable()
    {
        var fixedPrice = WithResources().GivenExecuted(NewFix1()).When(Time(E1, R1, Dev, Nov2, 2m, "Work", project: Fix1));
        Assert.False(Assert.Single(Events<ProjectTimeRecorded>(fixedPrice.Executed)).Billable);

        WithResources().GivenExecuted(NewMs1())
            .When(Time(E1, R1, Dev, Nov2, 2m, "Work", project: Ms1, billable: true))
            .ThenRefused(ProjectErrors.BillableNotAllowed, "billable");
    }

    // --- J23 errors ------------------------------------------------------------------------------------

    [Fact]
    public void J23_entry_field_errors_come_together()
    {
        var result = WithWeb1().When(new RecordProjectTime(Id(), Guid.Empty, Web1, Analysis, R1, Nov2, 0m, " "));

        result.ThenRefused(ProjectErrors.EntryIdRequired, "entryId")
            .ThenRefused(ProjectErrors.HoursInvalid, "hours")
            .ThenRefused(ProjectErrors.DescriptionRequired, "description");
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("24.5")]
    [InlineData("0.125")]
    public void J23_hours_are_above_0_at_most_24_with_2_decimals(string hours) =>
        WithWeb1()
            .When(Time(E1, R1, Analysis, Nov2, decimal.Parse(hours, System.Globalization.CultureInfo.InvariantCulture), "Work"))
            .ThenRefused(ProjectErrors.HoursInvalid, "hours");

    [Fact]
    public void J23_unknown_project_task_and_resource_are_refused_on_their_fields()
    {
        WithWeb1().When(Time(E1, R1, Analysis, Nov2, 1m, "Work", project: "NOPE")).ThenRefused(ProjectErrors.ProjectNotFound, "projectCode");
        WithWeb1().When(Time(E1, R1, "NOPE", Nov2, 1m, "Work")).ThenRefused(ProjectErrors.TaskNotFound, "taskCode");
        WithWeb1().When(Time(E1, Guid.NewGuid(), Analysis, Nov2, 1m, "Work")).ThenRefused(ProjectErrors.ResourceNotFound, "resourceId");
    }

    [Fact]
    public void J23_a_blocked_resource_records_no_time()
    {
        WithWeb1()
            .GivenExecuted(new UpdateResource(Id(), R1, Blocked: true))
            .When(RecordE1())
            .ThenRefused(ProjectErrors.ResourceBlocked, "resourceId");
    }

    [Fact]
    public void J23_an_existing_entry_id_is_refused()
    {
        WithWeb1().GivenExecuted(RecordE1()).When(Time(E1, R2, Dev, Nov3, 1m, "Other")).ThenRefused(ProjectErrors.EntryExists, "entryId");
    }

    [Fact]
    public void J23_entries_stay_within_the_projects_dates()
    {
        var dated = WithResources().GivenExecuted(NewWeb1(startDate: new DateOnly(2026, 11, 1), endDate: Nov30));

        dated.When(Time(E1, R1, Analysis, Dec2, 1m, "Late")).ThenRefused(ProjectErrors.OutsideProjectDates, "date");
        WithResources().GivenExecuted(NewWeb1(startDate: new DateOnly(2026, 11, 1), endDate: Nov30))
            .When(Time(E1, R1, Analysis, new DateOnly(2026, 10, 31), 1m, "Early"))
            .ThenRefused(ProjectErrors.OutsideProjectDates, "date");
        WithResources().GivenExecuted(NewWeb1(startDate: new DateOnly(2026, 11, 1), endDate: Nov30))
            .When(Time(E1, R1, Analysis, Nov30, 1m, "Last day"))
            .ThenEvents(new ProjectTimeRecorded(E1, Web1, Analysis, R1, R1Name, Nov30, 1m, "Last day", true, 30.00m, 80.00m, 30.00m, 80.00m));
    }

    [Fact]
    public void J23_a_resource_records_at_most_24_hours_a_day_across_entries_and_projects()
    {
        var full = WithResources()
            .GivenExecuted(NewWeb1(), NewWeb1(code: "WEB-2"), Time(Guid.NewGuid(), R1, Analysis, Nov2, 16m, "Long day"));

        full.When(Time(E1, R1, Dev, Nov2, 9m, "Too much", project: "WEB-2")).ThenRefused(ProjectErrors.DayOver24Hours, "hours");

        // Exactly 24 is accepted; another resource and another day are separate.
        WithResources()
            .GivenExecuted(NewWeb1(), Time(Guid.NewGuid(), R1, Analysis, Nov2, 16m, "Long day"))
            .When(Time(E1, R1, Dev, Nov2, 8m, "Still fine"))
            .ThenLines();
        WithResources()
            .GivenExecuted(NewWeb1(), Time(Guid.NewGuid(), R1, Analysis, Nov2, 16m, "Long day"))
            .When(Time(E1, R2, Dev, Nov2, 9m, "Someone else"))
            .ThenLines();
        WithResources()
            .GivenExecuted(NewWeb1(), Time(Guid.NewGuid(), R1, Analysis, Nov2, 16m, "Long day"))
            .When(Time(E1, R1, Dev, Nov3, 9m, "Next day"))
            .ThenLines();
    }

    [Fact]
    public void J23_rejected_hours_no_longer_count_towards_the_day()
    {
        var first = Guid.NewGuid();
        WithResources()
            .GivenExecuted(NewWeb1(), Time(first, R1, Analysis, Nov2, 16m, "Typo"), new RejectProjectEntry(Id(), first))
            .When(Time(E1, R1, Analysis, Nov2, 9m, "Corrected"))
            .ThenLines();
    }

    // --- J24, J25 expenses -----------------------------------------------------------------------------

    [Fact]
    public void J24_an_expense_costs_its_amount_and_is_worth_its_billable_amount()
    {
        WithWeb1().When(RecordX1())
            .ThenEvents(new ProjectExpenseRecorded(X1, Web1, Analysis, R1, Nov2, "Taxi to client", true, 18.40m, 18.40m));

        var marked = WithWeb1().When(RecordX1() with { BillableAmount = 25.00m });
        var recorded = Assert.Single(Events<ProjectExpenseRecorded>(marked.Executed));
        Assert.Equal((18.40m, 25.00m), (recorded.Cost, recorded.Value));
        var entry = Entry(marked.Kernel, X1);
        Assert.Equal((ProjectEntryKind.Expense, 1m, 18.40m, 25.00m), (entry.Kind, entry.Quantity, entry.UnitCost, entry.UnitPrice));
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-5")]
    [InlineData("1.005")]
    public void J24_an_expense_amount_is_positive_at_currency_precision(string amount) =>
        WithWeb1()
            .When(RecordX1() with { Amount = decimal.Parse(amount, System.Globalization.CultureInfo.InvariantCulture) })
            .ThenRefused(ProjectErrors.AmountInvalid, "amount");

    [Fact]
    public void J24_a_billable_amount_may_be_0_but_not_negative()
    {
        WithWeb1().When(RecordX1() with { BillableAmount = -1m }).ThenRefused(ProjectErrors.BillableAmountInvalid, "billableAmount");
        WithWeb1().When(RecordX1() with { BillableAmount = 0.001m }).ThenRefused(ProjectErrors.BillableAmountInvalid, "billableAmount");
        var free = WithWeb1().When(RecordX1() with { BillableAmount = 0m });
        Assert.Equal(0m, Assert.Single(Events<ProjectExpenseRecorded>(free.Executed)).Value);
    }

    [Fact]
    public void J25_a_receipt_is_attached_to_the_expense_in_the_same_plan()
    {
        var record = ProjectStreams.Entry(Company, X1).ToString();
        var receipt = new AddAttachment(Id(), record, new string('a', 64), 2048, "taxi.pdf", "application/pdf");

        var result = Scenario.For(WithDocuments()).GivenExecuted([.. Resources(), NewWeb1()]).When(RecordX1(), receipt);

        Assert.True(result.Executed.Committed);
        var attachments = result.Kernel.State<RecordAttachmentsState>(DocumentStreams.Attachments(Company, record));
        Assert.Equal("taxi.pdf", Assert.Single(attachments!.Attachments).FileName);
        Assert.Equal(ProjectEntryStatus.Submitted, Entry(result.Kernel, X1).Status);
    }

    // --- J26–J28 approval -------------------------------------------------------------------------------

    [Fact]
    public void J26_a_person_approves_entries_and_they_become_actual_cost_and_unbilled_value()
    {
        var result = WithWeb1().GivenExecuted(RecordE1(), RecordX1()).When(Approve(E1, X1));

        result.ThenEvents(new ProjectEntryApproved(E1, Web1), new ProjectEntryApproved(X1, Web1));
        result.ThenLines();
        Assert.Equal(ProjectEntryStatus.Approved, Entry(result.Kernel, E1).Status);
        Assert.Equal(ProjectEntryStatus.Approved, Entry(result.Kernel, X1).Status);
        Assert.Equal(Json(new ProjectPosition(Web1, 0m, 6.5m, 213.40m, 6.5m, 538.40m, 0m, 0m)), Json(Position(result.Kernel)));
    }

    [Theory]
    [InlineData(ActorKind.Agent)]
    [InlineData(ActorKind.Plugin)]
    [InlineData(ActorKind.System)]
    public void J27_only_a_person_approves(ActorKind kind)
    {
        var kernel = NewKernel(NewWeb1(), RecordE1());
        var before = Snapshot(kernel);

        var result = kernel.Execute(As(kind), CommandPlan.Of(Approve(E1)));

        AssertError(result, ProjectErrors.ApprovalNeedsPerson, null);
        Assert.Equal(before, Snapshot(kernel));
        Assert.Equal(ProjectEntryStatus.Submitted, Entry(kernel, E1).Status);
    }

    [Fact]
    public void J27_an_agent_acting_for_a_person_still_cannot_approve_but_may_record()
    {
        var kernel = NewKernel(NewWeb1());

        Run(kernel, RecordE1(), TestContexts.AgentForUser);
        AssertError(kernel.Execute(TestContexts.AgentForUser, CommandPlan.Of(Approve(E1))), ProjectErrors.ApprovalNeedsPerson, null);
        Assert.Equal(ProjectEntryStatus.Submitted, Entry(kernel, E1).Status);

        Run(kernel, Approve(E1));
        Assert.Equal(ProjectEntryStatus.Approved, Entry(kernel, E1).Status);
    }

    [Fact]
    public void J28_approval_errors_name_the_entry()
    {
        WithWeb1().When(Approve()).ThenRefused(ProjectErrors.EntriesRequired, "entryIds");
        WithWeb1().GivenExecuted(RecordE1()).When(Approve(E1, Guid.NewGuid())).ThenRefused(ProjectErrors.EntryNotFound, "entryIds[1]");
        WithWeb1().GivenExecuted(RecordE1(), Approve(E1)).When(Approve(E1)).ThenRefused(ProjectErrors.EntryNotSubmitted, "entryIds[0]");
        WithWeb1().GivenExecuted(RecordE1()).When(Approve(E1, E1)).ThenRefused(ProjectErrors.EntryDuplicate, "entryIds[1]");
    }

    [Fact]
    public void J28_one_bad_entry_refuses_the_whole_approval()
    {
        var kernel = NewKernel(NewWeb1(), RecordE1(), RecordE2(), Approve(E2));

        var result = kernel.Execute(TestContexts.Default, CommandPlan.Of(Approve(E1, E2)));

        AssertError(result, ProjectErrors.EntryNotSubmitted, "entryIds[1]");
        Assert.Equal(ProjectEntryStatus.Submitted, Entry(kernel, E1).Status);
    }

    // --- J29, J30 reject and reverse ---------------------------------------------------------------------

    [Fact]
    public void J29_a_rejected_entry_leaves_the_position_and_cannot_be_rejected_again()
    {
        var result = WithWeb1().GivenExecuted(RecordE1()).When(new RejectProjectEntry(Id(), E1, "Wrong task"));

        result.ThenEvents(new ProjectEntryRejected(E1, Web1, "Wrong task"));
        Assert.Equal(ProjectEntryStatus.Rejected, Entry(result.Kernel, E1).Status);
        Assert.Equal(Json(new ProjectPosition(Web1, 0m, 0m, 0m, 0m, 0m, 0m, 0m)), Json(Position(result.Kernel)));

        WithWeb1().GivenExecuted(RecordE1(), new RejectProjectEntry(Id(), E1))
            .When(new RejectProjectEntry(Id(), E1))
            .ThenRefused(ProjectErrors.EntryNotSubmitted, "entryId");
        WithWeb1().GivenExecuted(RecordE1(), Approve(E1))
            .When(new RejectProjectEntry(Id(), E1))
            .ThenRefused(ProjectErrors.EntryNotSubmitted, "entryId");
    }

    [Fact]
    public void J29_an_agent_may_reject()
    {
        var kernel = NewKernel(NewWeb1(), RecordE1());

        Run(kernel, new RejectProjectEntry(Id(), E1), TestContexts.AgentForUser);

        Assert.Equal(ProjectEntryStatus.Rejected, Entry(kernel, E1).Status);
    }

    [Fact]
    public void J30_reversing_an_approved_entry_takes_it_out_of_cost_and_unbilled_value()
    {
        var result = WithWeb1().GivenExecuted(RecordE1(), RecordE2(), Approve(E1, E2)).When(new ReverseProjectEntry(Id(), E1));

        result.ThenEvents(new ProjectEntryReversed(E1, Web1));
        Assert.Equal(ProjectEntryStatus.Reversed, Entry(result.Kernel, E1).Status);
        Assert.Equal(Json(new ProjectPosition(Web1, 0m, 8m, 204.00m, 8m, 520.00m, 0m, 0m)), Json(Position(result.Kernel)));
    }

    [Fact]
    public void J30_only_an_approved_uninvoiced_entry_is_reversed()
    {
        var submitted = WithWeb1().GivenExecuted(RecordE1()).When(new ReverseProjectEntry(Id(), E1));
        submitted.ThenRefused(ProjectErrors.EntryNotApproved, "entryId");
        Assert.Equal("project-entry.reject", Error(submitted, ProjectErrors.EntryNotApproved).Suggestion?.Command);

        var invoiced = WithMonthApproved().GivenExecuted(InvoiceTm(Nov30, Nov30)).When(new ReverseProjectEntry(Id(), E1));
        invoiced.ThenRefused(ProjectErrors.EntryInvoiced, "entryId");
        Assert.Equal("sales.post-credit-memo", Error(invoiced, ProjectErrors.EntryInvoiced).Suggestion?.Command);

        WithWeb1().GivenExecuted(RecordE1(), Approve(E1), new ReverseProjectEntry(Id(), E1))
            .When(new ReverseProjectEntry(Id(), E1))
            .ThenRefused(ProjectErrors.EntryNotApproved, "entryId");
        WithWeb1().When(new ReverseProjectEntry(Id(), E1)).ThenRefused(ProjectErrors.EntryNotFound, "entryId");
    }

    // --- J31 the month -------------------------------------------------------------------------------------

    [Fact]
    public void J31_the_months_unbilled_hours_and_value_leave_out_the_non_billable_entry()
    {
        var kernel = MonthKernel();

        Assert.Equal(Json(new ProjectPosition(Web1, 0m, 23.75m, 662.28m, 21.75m, 1529.65m, 0m, 0m)), Json(Position(kernel)));
        Assert.Equal(
            new[] { 195.00m, 18.40m, 204.00m, 184.88m, 60.00m },
            new[] { E1, X1, E2, E3, E4 }.Select(e => Entry(kernel, e).Cost).ToArray());
        Assert.Equal(
            new[] { 520.00m, 18.40m, 520.00m, 471.25m, 160.00m },
            new[] { E1, X1, E2, E3, E4 }.Select(e => Entry(kernel, e).Value).ToArray());
    }

    [Fact]
    public void J31_while_waiting_for_approval_the_month_is_only_submitted_hours()
    {
        var kernel = NewKernel([NewWeb1(), .. RecordMonth()]);

        Assert.Equal(Json(new ProjectPosition(Web1, 23.75m, 0m, 0m, 0m, 0m, 0m, 0m)), Json(Position(kernel)));
    }

    [Fact]
    public void J31_each_project_has_its_own_position()
    {
        var kernel = NewKernel([NewWeb1(), NewWeb1(code: "WEB-2"), RecordE1(), Time(E2, R2, Dev, Nov3, 8m, "Other project", project: "WEB-2"), Approve(E1, E2)]);

        Assert.Equal(6.5m, Position(kernel).ApprovedHours);
        Assert.Equal(8m, Position(kernel, "WEB-2").ApprovedHours);
        Assert.Equal(520.00m, Position(kernel, "WEB-2").UnbilledValue);
    }
}
