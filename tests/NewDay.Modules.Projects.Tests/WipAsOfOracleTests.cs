using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Sales;
using static NewDay.Modules.Projects.Tests.ProjectsTestData;

namespace NewDay.Modules.Projects.Tests;

/// <summary>
/// Spec services open question 16 (#286, orchestrator decisions after review): WIP as of D is the state as of D. An
/// invoice posted on or before D counts as invoiced even when a credit memo after D credits it, for entries and for
/// billing plan lines alike; and an oracle property over random histories of all three billing methods.
/// </summary>
public sealed class WipAsOfOracleTests
{
    private static readonly DateOnly Nov25 = new(2026, 11, 25);

    private static readonly DateOnly Dec5 = new(2026, 12, 5);

    [Fact]
    public void A_fixed_price_line_invoiced_on_or_before_the_as_of_date_and_credited_after_it_is_not_WIP_as_of_it()
    {
        // F1 (30 Nov) invoiced by SI-1 on 30 Nov, credited by SC-1 on 2 Dec; F2 is dated 31 Dec.
        var kernel = NewKernel([NewFix1(), .. WipSetup(), InvoicePlan(Fix1, Nov30, "F1"), CreditMemo("SI-1", Dec2)]);

        // As of 30 Nov F1 was invoiced and F2 not yet earned: no WIP, nothing posted (state-now would post 5000.00).
        var november = Run(kernel, Wip(Nov30, project: Fix1));
        Assert.Empty(Events<ProjectWipPosted>(november));
        Assert.Empty(november.JournalEntries);

        // As of 31 Dec the credit counts and F2 is earned; the previous WIP is 0, so 30 Nov really posted nothing.
        Assert.Equal(new ProjectWipPosted(Fix1, Dec31, Dec31, 10000.00m, 0m, 10000.00m), Assert.Single(Events<ProjectWipPosted>(Run(kernel, Wip(Dec31, project: Fix1)))));
    }

    [Fact]
    public void A_milestone_invoiced_on_or_before_the_as_of_date_and_credited_after_it_is_not_WIP_as_of_it()
    {
        // M1 completed 12 Nov and invoiced 20 Nov (SI-1), credited 2 Dec (SC-1); M2 completed 25 Nov, never invoiced.
        var kernel = NewKernel([NewMs1(), .. WipSetup(), Complete("M1", Nov12), Complete("M2", Nov25), InvoicePlan(Ms1, Nov20, "M1"), CreditMemo("SI-1", Dec2)]);

        Assert.Equal(new ProjectWipPosted(Ms1, Nov30, Nov30, 12400.00m, 0m, 12400.00m), Assert.Single(Events<ProjectWipPosted>(Run(kernel, Wip(Nov30, project: Ms1)))));
        Assert.Equal(new ProjectWipPosted(Ms1, Dec31, Dec31, 16400.00m, 12400.00m, 4000.00m), Assert.Single(Events<ProjectWipPosted>(Run(kernel, Wip(Dec31, project: Ms1)))));
    }

    // ---- Oracle property: WIP as of D over random histories ----

    private static readonly Guid[] EntryPool = [.. Enumerable.Range(1, 6).Select(i => new Guid($"00000000-0000-4000-8000-0000000c{i:D4}"))];

    private static readonly DateOnly[] Days = [Nov2, Nov3, Nov4, Nov12, Nov25];

    private static readonly DateOnly[] InvoiceDates = [Nov20, Nov30, Dec2];

    private static readonly DateOnly[] CreditDates = [Nov30, Dec2, Dec5];

    /// <summary>The as-of dates WIP is checked at: before, between and after every invoice and credit date.</summary>
    private static readonly DateOnly[] AsOfs = [Nov3, Nov20, Nov25, Nov30, new DateOnly(2026, 12, 1), Dec2, Dec5, Dec31];

    private static readonly (string Project, string Line, decimal Amount, DateOnly? Date)[] PlanLines =
    [
        (Fix1, "F1", 5000.00m, Nov30),
        (Fix1, "F2", 5000.00m, Dec31),
        (Ms1, "M1", 4000.00m, null), // milestones earn by completion date
        (Ms1, "M2", 12400.00m, null),
    ];

    private static readonly Gen<Command> Commands = Gen.Frequency(
        (4, Gen.Select(Gen.Guid, Gen.OneOf(EntryPool), Gen.OneOf(R1, R2), Gen.OneOf(Analysis, Dev, Pm), Gen.OneOf(Days), Gen.OneOf(0.25m, 1m, 6.5m), (id, entry, resource, task, day, hours) =>
            (Command)new RecordProjectTime(id, entry, Web1, task, resource, day, hours, "Work"))),
        (1, Gen.Select(Gen.Guid, Gen.OneOf(EntryPool), Gen.OneOf(Days), Gen.OneOf(0.01m, 18.40m), (id, entry, day, amount) =>
            (Command)new RecordProjectExpense(id, entry, Web1, Analysis, day, "Expense", amount))),
        (4, Gen.Select(Gen.Guid, Gen.OneOf(EntryPool).Array[1, 3], (id, entries) => (Command)new ApproveProjectEntries(id, [.. entries.Distinct()]))),
        (1, Gen.Select(Gen.Guid, Gen.OneOf(EntryPool), (id, entry) => (Command)new ReverseProjectEntry(id, entry))),
        (3, Gen.Select(Gen.Guid, Gen.OneOf(Nov3, Nov30), Gen.OneOf(InvoiceDates), (id, upTo, posting) => (Command)new InvoiceProjectTimeAndExpenses(id, Web1, posting, upTo))),
        (2, Gen.Select(Gen.Guid, Gen.OneOf("F1", "F2"), Gen.OneOf(InvoiceDates), (id, line, posting) => (Command)new InvoiceProjectBillingPlan(id, Fix1, posting, [line]))),
        (2, Gen.Select(Gen.Guid, Gen.OneOf("M1", "M2"), Gen.OneOf(Nov12, Nov25, Dec2), (id, line, date) => (Command)new CompleteProjectMilestone(id, Ms1, line, date))),
        (2, Gen.Select(Gen.Guid, Gen.OneOf("M1", "M2"), Gen.OneOf(InvoiceDates), (id, line, posting) => (Command)new InvoiceProjectBillingPlan(id, Ms1, posting, [line]))),
        (3, Gen.Select(Gen.Guid, Gen.Int[1, 4], Gen.OneOf(CreditDates), (id, no, posting) => (Command)new PostSalesCreditMemo(id, FormattableString.Invariant($"SI-{no}"), posting))),
        (1, Gen.Select(Gen.Guid, Gen.OneOf(Web1, Fix1, Ms1), Gen.OneOf(Nov3, Nov20), (id, project, asOf) => (Command)new PostProjectWip(id, project, asOf))));

    [Fact]
    public void WIP_as_of_any_date_is_the_earned_work_not_invoiced_as_of_that_date() =>
        KernelProperties.Check(() => NewKernel([NewWeb1(), NewFix1(), NewMs1(), .. WipSetup()]), Commands, WipEqualsOracle, iterations: 60, maxLength: 20);

    private static void WipEqualsOracle(InMemoryKernel kernel)
    {
        var events = kernel.Log.Select(r => r.Event).ToArray();
        var invoices = events.OfType<ProjectInvoiced>().ToArray();
        var credits = events.OfType<ProjectInvoiceCredited>().ToArray();
        var completions = events.OfType<ProjectMilestoneCompleted>().ToArray();
        var entries = kernel.Streams()
            .Where(s => s.Key.Category == ProjectStreams.EntryCategory)
            .Select(s => Assert.IsType<ProjectEntryState>(s.Value.State))
            .ToArray();

        // Invoiced as of D: an invoice posted on or before D bills it and no credit memo posted on or before D credits that invoice.
        bool InvoicedAsOf(string project, Func<ProjectInvoiced, bool> bills, DateOnly asOf) =>
            invoices.Any(i => i.ProjectCode == project && i.PostingDate <= asOf && bills(i)
                && !credits.Any(c => c.ProjectCode == project && c.InvoiceNo == i.InvoiceNo && c.PostingDate <= asOf));

        decimal Oracle(string project, DateOnly asOf) => project == Web1
            ? entries
                .Where(e => e.ProjectCode == Web1 && e.Status == ProjectEntryStatus.Approved && e.Billable && e.Date <= asOf)
                .Where(e => !InvoicedAsOf(Web1, i => i.EntryIds.Contains(e.EntryId), asOf))
                .Sum(e => e.Value)
            : PlanLines
                .Where(l => l.Project == project)
                .Where(l => (l.Date ?? completions.Where(c => c.ProjectCode == project && c.LineCode == l.Line).Select(c => (DateOnly?)c.CompletionDate).FirstOrDefault()) is { } earned && earned <= asOf)
                .Where(l => !InvoicedAsOf(project, i => i.PlanLineCodes.Contains(l.Line), asOf))
                .Sum(l => l.Amount);

        var checkedOne = false;
        foreach (var project in new[] { Web1, Fix1, Ms1 })
        {
            foreach (var asOf in AsOfs)
            {
                var simulated = kernel.Simulate(TestContexts.Default, CommandPlan.Of(Wip(asOf, project: project)));
                if (simulated.Errors.Any(e => e.Code == ProjectErrors.WipAsOfBeforeLast))
                {
                    continue; // the as-of date may not go back (J59)
                }

                Assert.True(simulated.Succeeded, $"WIP of {project} as of {asOf} must succeed, got {Json(simulated.Errors)}");
                var wip = Events<ProjectWipPosted>(simulated).SingleOrDefault()?.Wip ?? ProjectLedger(kernel, project)?.PostedWip ?? 0m;
                Assert.True(Oracle(project, asOf) == wip, $"WIP of {project} as of {asOf:yyyy-MM-dd}: expected {Oracle(project, asOf)}, got {wip}. Log: {Json(events.Select(e => ContractNameAttribute.Of(e.GetType())))}");
                checkedOne = true;
            }
        }

        Assert.True(checkedOne, "At least the 31 Dec WIP of each project must be checked.");
    }
}
