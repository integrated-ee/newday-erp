using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using static NewDay.Modules.Projects.Tests.ProjectsTestData;

namespace NewDay.Modules.Projects.Tests;

/// <summary>
/// Spec services §6 (J53–J60): project work in progress is the sales value of earned, unbilled work as of a date, posted as
/// the change since the project's last WIP posting to the WIP account (party <c>project:{code}</c>) against the WIP
/// revenue account.
/// </summary>
public sealed class WipTests
{
    private static readonly PartyRef Web1Party = ProjectStreams.Party(Web1);

    // --- J53 setup ----------------------------------------------------------------------------------------

    [Fact]
    public void J53_the_project_posting_setup_is_a_versioned_record()
    {
        var result = WithPack().GivenExecuted(WipSetup()[..2]).When(WipSetup()[2]);

        result.ThenNoEvents();
        Assert.Equal(1L, Assert.Single(result.Executed.Records).Version);
        Assert.Equal(
            Json(new ProjectPostingSetupState(WipAccount, WipRevenueAccount, 1)),
            Json(result.Kernel.State<ProjectPostingSetupState>(ProjectStreams.Setup(Company))));
    }

    [Fact]
    public void J53_the_accounts_must_exist_be_open_allow_direct_posting_and_differ()
    {
        var accounts = WithPack().GivenExecuted(WipSetup()[..2]);

        accounts.When(new SetProjectPostingSetup(Id(), "9999", WipRevenueAccount)).ThenRefused(FinanceErrors.AccountNotFound, "wipAccount");
        WithPack().GivenExecuted(WipSetup()[..2])
            .When(new SetProjectPostingSetup(Id(), EstonianAccounts.Receivables, WipRevenueAccount))
            .ThenRefused(FinanceErrors.AccountNoDirectPosting, "wipAccount");
        WithPack().GivenExecuted([.. WipSetup()[..2], new UpdateAccount(Id(), WipRevenueAccount, Blocked: true)])
            .When(new SetProjectPostingSetup(Id(), WipAccount, WipRevenueAccount))
            .ThenRefused(FinanceErrors.AccountBlocked, "wipRevenueAccount");
        WithPack().GivenExecuted(WipSetup()[..2])
            .When(new SetProjectPostingSetup(Id(), WipAccount, WipAccount))
            .ThenRefused(ProjectErrors.WipAccountsSame, "wipRevenueAccount");
    }

    // --- J54–J56 posting ----------------------------------------------------------------------------------

    [Fact]
    public void J54_the_unbilled_month_is_posted_as_WIP_on_30_November()
    {
        var result = WithMonthApproved().GivenExecuted(WipSetup()).When(Wip(Nov30));

        result.ThenEvents(new ProjectWipPosted(Web1, Nov30, Nov30, 1529.65m, 0m, 1529.65m));
        result.ThenLines((WipAccount, 1529.65m), (WipRevenueAccount, -1529.65m));
        var entry = result.Executed.JournalEntries.Single();
        Assert.Equal((Nov30, Web1), (entry.PostingDate, entry.DocumentNo));
        Assert.Equal(Web1Party, entry.Lines[0].Party);
        Assert.Equal(1529.65m, Position(result.Kernel).PostedWip);
        Assert.Equal((1529.65m, (DateOnly?)Nov30), (ProjectLedger(result.Kernel)!.PostedWip, ProjectLedger(result.Kernel)!.WipAsOf));
    }

    [Fact]
    public void J54_the_posting_date_may_differ_from_the_as_of_date()
    {
        var result = WithMonthApproved().GivenExecuted(WipSetup()).When(Wip(Nov30, posting: Dec2));

        Assert.Equal(Dec2, result.Executed.JournalEntries.Single().PostingDate);
        Assert.Equal(new ProjectWipPosted(Web1, Nov30, Dec2, 1529.65m, 0m, 1529.65m), Assert.Single(Events<ProjectWipPosted>(result.Executed)));
    }

    [Fact]
    public void J55_posting_WIP_again_for_the_same_date_writes_nothing()
    {
        var kernel = MonthKernel([.. WipSetup(), Wip(Nov30)]);
        var before = DataSnapshot(kernel);
        var auditBefore = kernel.Audit.Count;
        var command = Wip(Nov30);

        var again = Run(kernel, command);

        // No event and no journal entry; the accepted command keeps its own audit record (kernel invariant).
        Assert.Empty(again.Events);
        Assert.Empty(again.JournalEntries);
        Assert.Equal(before, DataSnapshot(kernel));
        Assert.Equal(auditBefore + 1, kernel.Audit.Count);
        Assert.Equal(command.CommandId, kernel.Audit[^1].CommandId);
        Assert.Equal(1529.65m, Balance(kernel, WipAccount, Web1Party));
        Assert.Equal((1529.65m, (DateOnly?)Nov30), (ProjectLedger(kernel)!.PostedWip, ProjectLedger(kernel)!.WipAsOf));
    }

    [Fact]
    public void J55a_posting_WIP_again_for_the_same_date_after_the_setup_moved_moves_the_WIP_to_the_new_accounts()
    {
        // [SCENARIO] J54, then the posting setup moves to 1260/3060; WIP as of 30 Nov again. The amount is unchanged but
        // the accounts are not, so the posting reverses the WIP on 1250/3050 and posts it on 1260/3060.
        var kernel = MonthKernel(
        [
            .. WipSetup(),
            Wip(Nov30),
            new CreateAccount(Id(), "1260", "Projektide lõpetamata tööd", AccountCategory.Asset),
            new CreateAccount(Id(), "3060", "Projektide lõpetamata tööde muutus", AccountCategory.Income),
            new SetProjectPostingSetup(Id(), "1260", "3060"),
        ]);

        var moved = Run(kernel, Wip(Nov30));

        Assert.Equal(new ProjectWipPosted(Web1, Nov30, Nov30, 1529.65m, 1529.65m, 0m), Assert.Single(Events<ProjectWipPosted>(moved)));
        Assert.Equal(
            new[] { (WipAccount, -1529.65m), (WipRevenueAccount, 1529.65m), ("1260", 1529.65m), ("3060", -1529.65m) },
            AccountsAndAmounts(Assert.Single(moved.JournalEntries)));
        Assert.Equal((0m, 1529.65m), (Balance(kernel, WipAccount, Web1Party), Balance(kernel, "1260", Web1Party)));
        Assert.Equal((1529.65m, (DateOnly?)Nov30), (ProjectLedger(kernel)!.PostedWip, ProjectLedger(kernel)!.WipAsOf));

        // Now neither the amount nor the accounts change: J55 holds again.
        var again = Run(kernel, Wip(Nov30));
        Assert.Empty(again.Events);
        Assert.Empty(again.JournalEntries);
    }

    [Fact]
    public void J56_an_invoice_after_the_as_of_date_does_not_change_its_WIP_and_the_next_month_reverses_it()
    {
        var kernel = MonthKernel([.. WipSetup(), Wip(Nov30), InvoiceTm(Nov30, Dec2)]);

        var sameDay = Run(kernel, Wip(Nov30));
        Assert.Empty(sameDay.JournalEntries);

        var december = Run(kernel, Wip(Dec31));
        Assert.Equal(new[] { (WipAccount, -1529.65m), (WipRevenueAccount, 1529.65m) }, AccountsAndAmounts(december.JournalEntries.Single()));
        Assert.Equal(new ProjectWipPosted(Web1, Dec31, Dec31, 0m, 1529.65m, -1529.65m), Assert.Single(Events<ProjectWipPosted>(december)));
        Assert.Equal(0m, Balance(kernel, WipAccount, Web1Party));
        Assert.Equal(0m, Position(kernel).PostedWip);
    }

    [Fact]
    public void J56_an_invoice_on_or_before_the_as_of_date_takes_its_work_out_of_WIP()
    {
        var result = WithMonthApproved().GivenExecuted([.. WipSetup(), InvoiceTm(Nov3, Nov20)]).When(Wip(Nov30));

        // E1, X1, E2 billed on 20 Nov; E3 (471.25) is the only unbilled billable work.
        Assert.Equal(471.25m, Assert.Single(Events<ProjectWipPosted>(result.Executed)).Wip);
    }

    // --- J57, J58 what counts -----------------------------------------------------------------------------

    [Fact]
    public void J57_only_approved_billable_work_dated_up_to_the_as_of_date_counts()
    {
        var submitted = Guid.NewGuid();
        var reversed = Guid.NewGuid();
        var result = WithMonthApproved()
            .GivenExecuted([
                .. WipSetup(),
                Time(submitted, R1, Analysis, Nov3, 1m, "Waiting"),
                Time(reversed, R2, Analysis, Nov2, 1m, "Reversed"),
                Approve(reversed),
                new ReverseProjectEntry(Id(), reversed)])
            .When(Wip(Nov3));

        Assert.Equal(1058.40m, Assert.Single(Events<ProjectWipPosted>(result.Executed)).Wip);
    }

    [Fact]
    public void J58_a_completed_milestone_and_an_instalment_due_are_WIP_until_invoiced()
    {
        var kernel = new InMemoryKernel(ModuleCatalog.Build(AllModules()));
        Given(kernel, TestContexts.Default, [.. Setup(), .. WipSetup(), NewMs1(), NewFix1(), Complete("M1", Nov12)]);

        var milestones = Run(kernel, Wip(Nov30, project: Ms1));
        var fixedPrice = Run(kernel, Wip(Nov30, project: Fix1));

        Assert.Equal(4000.00m, Assert.Single(Events<ProjectWipPosted>(milestones)).Wip);
        Assert.Equal(5000.00m, Assert.Single(Events<ProjectWipPosted>(fixedPrice)).Wip);
        Assert.Equal(4000.00m, Balance(kernel, WipAccount, ProjectStreams.Party(Ms1)));
        Assert.Equal(5000.00m, Balance(kernel, WipAccount, ProjectStreams.Party(Fix1)));

        // Invoicing M1 on 20 Dec and F1 on 30 Nov: as of 31 Dec both are billed. M1's WIP is reversed; for FIX-1 the
        // now earned F2 (31 Dec) replaces F1, so its WIP stays 5000.00 and nothing is written.
        Run(kernel, InvoicePlan(Ms1, new DateOnly(2026, 12, 20), "M1"));
        Run(kernel, InvoicePlan(Fix1, Nov30, "F1"));
        Assert.Equal(new ProjectWipPosted(Ms1, Dec31, Dec31, 0m, 4000.00m, -4000.00m), Assert.Single(Events<ProjectWipPosted>(Run(kernel, Wip(Dec31, project: Ms1)))));
        Assert.Empty(Run(kernel, Wip(Dec31, project: Fix1)).Events);
        Assert.Equal(5000.00m, Balance(kernel, WipAccount, ProjectStreams.Party(Fix1)));
    }

    [Fact]
    public void J58_a_credited_invoice_puts_its_work_back_into_WIP()
    {
        var kernel = MonthKernel([.. WipSetup(), InvoiceTm(Nov5, Nov20), CreditMemo("SI-1", Nov20)]);

        Assert.Equal(1529.65m, Assert.Single(Events<ProjectWipPosted>(Run(kernel, Wip(Nov30)))).Wip);
    }

    // --- J59 errors --------------------------------------------------------------------------------------------

    [Fact]
    public void J59_without_a_posting_setup_WIP_is_refused_suggesting_the_setup()
    {
        var result = WithMonthApproved().When(Wip(Nov30));

        result.ThenRefused(FinanceErrors.SetupMissingAccount);
        Assert.Equal("project.set-posting-setup", Error(result, FinanceErrors.SetupMissingAccount).Suggestion?.Command);
    }

    [Fact]
    public void J59_the_as_of_date_does_not_go_back()
    {
        WithMonthApproved().GivenExecuted([.. WipSetup(), Wip(Nov30)])
            .When(Wip(new DateOnly(2026, 10, 31)))
            .ThenRefused(ProjectErrors.WipAsOfBeforeLast, "asOf");
    }

    [Fact]
    public void J59_a_closed_period_and_an_unknown_project_are_refused()
    {
        // Since #70 (spec period-close PC30) November cannot close while WEB-1's WIP is unposted, so it closes before
        // the company sets up WIP posting (then nothing could post: no blocker) and the setup follows (decision 9).
        WithMonthApproved().GivenExecuted([new ClosePeriod(Id(), new DateOnly(2026, 11, 1)), .. WipSetup()])
            .When(Wip(Nov30))
            .ThenRefused("period.closed");
        WithMonthApproved().GivenExecuted(WipSetup()).When(Wip(Nov30, project: "NOPE")).ThenRefused(ProjectErrors.ProjectNotFound, "projectCode");
    }

    [Fact]
    public void J59_a_project_with_nothing_earned_posts_nothing_and_is_not_refused()
    {
        var result = WithWeb1().GivenExecuted(WipSetup()).When(Wip(Nov30));

        result.ThenNoEvents();
        result.ThenLines();
    }

    // --- J60 ledger and explain ----------------------------------------------------------------------------

    [Fact]
    public async Task J60_the_projects_WIP_balance_is_read_from_the_ledger_and_traced_to_its_command()
    {
        var kernel = MonthKernel([.. WipSetup(), Wip(Nov30)]);

        var balances = await ((IKernelHistory)kernel).SummarizePartyBalancesAsync(TestContexts.Default.Tenant, Company, [Web1Party], Ct);

        Assert.Equal(1529.65m, balances[Web1Party]);
        var posted = Assert.Single(kernel.Journal, e => e.Entry.Lines.Any(l => l.Account == WipAccount));
        Assert.Equal("project.post-wip", Assert.Single(kernel.Audit, a => a.CommandId == posted.CommandId).CommandName);
    }

    [Fact]
    public void J54_the_projects_dimensions_go_onto_both_WIP_lines()
    {
        var result = WithResources()
            .GivenExecuted([
                .. WipSetup(),
                new CreateDimension(Id(), "PROJECT", "Project"),
                new CreateDimensionValue(Id(), "PROJECT", Web1, "Acme web shop"),
                NewWeb1(dimensions: [new DimensionValueRef("PROJECT", Web1)]),
                RecordE1(),
                Approve(E1)])
            .When(Wip(Nov30));

        var lines = result.Executed.JournalEntries.Single().Lines;
        Assert.NotEqual(0L, lines[0].Dimensions.DimensionSetId);
        Assert.Equal(Json(lines[0].Dimensions), Json(lines[1].Dimensions));
        Assert.Null(lines[1].Party);
    }
}
