using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using NewDay.Modules.Sales;
using static NewDay.Modules.Projects.Tests.ProjectsTestData;

namespace NewDay.Modules.Projects.Tests;

/// <summary>
/// Spec services §10 (#286, J69–J71, J74 and the invariant "the unbilled row is the unbilled work"): billing and WIP
/// read a per-project row of approved, billable, uninvoiced entries that shrinks when they are billed, instead of one row
/// holding every entry the project ever had. Billing and WIP outcomes stay those of J32–J60.
/// </summary>
public sealed class ProjectEntryIndexTests
{
    /// <summary>The category the per-project full index used (retired by #286, J71).</summary>
    private const string RetiredFullIndexCategory = "projects.entries";

    /// <summary>
    /// What the unbilled row keeps of an entry (open question 16, after review): no status, invoice number or invoice date,
    /// which are always Approved, none and none there. Compared by member name and value, whatever the row's element type.
    /// </summary>
    internal sealed record UnbilledEntry(Guid EntryId, ProjectEntryKind Kind, string TaskCode, DateOnly Date, bool Billable, decimal Quantity, decimal Cost, decimal Value);

    private static UnbilledEntry Approved(Guid entry, ProjectEntryKind kind, string task, DateOnly date, decimal quantity, decimal cost, decimal value) =>
        new(entry, kind, task, date, true, quantity, cost, value);

    private static readonly UnbilledEntry E1Unbilled = Approved(E1, ProjectEntryKind.Time, Analysis, Nov2, 6.5m, 195.00m, 520.00m);

    private static readonly UnbilledEntry X1Unbilled = Approved(X1, ProjectEntryKind.Expense, Analysis, Nov2, 1m, 18.40m, 18.40m);

    private static readonly UnbilledEntry E2Unbilled = Approved(E2, ProjectEntryKind.Time, Dev, Nov3, 8m, 204.00m, 520.00m);

    private static readonly UnbilledEntry E3Unbilled = Approved(E3, ProjectEntryKind.Time, Dev, Nov4, 7.25m, 184.88m, 471.25m);

    /// <summary>The project's unbilled row as written by the kernel, or null when it has none.</summary>
    private static ProjectUnbilledEntries? UnbilledRow(InMemoryKernel kernel, string project = Web1) =>
        kernel.State<ProjectUnbilledEntries>(ProjectStreams.Unbilled(Company, project));

    /// <summary>The unbilled row's entries (a missing row counts as none), normalised by <see cref="Normalized"/>.</summary>
    private static string UnbilledEntries(InMemoryKernel kernel, string project = Web1) =>
        Normalized(UnbilledRow(kernel, project)?.Entries);

    private static string Expected(params UnbilledEntry[] entries) => Normalized(entries);

    /// <summary>
    /// Entries as JSON objects with their members in name order, in entry id order: equal exactly when both have the same
    /// members with the same values, so an extra member (a status or invoice left in the row) fails the comparison.
    /// </summary>
    internal static string Normalized(object? entries)
    {
        var array = System.Text.Json.JsonElement.Parse(Json(entries ?? Array.Empty<object>()));
        var rows = array.EnumerateArray()
            .Select(e => new SortedDictionary<string, string>(e.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetRawText(), StringComparer.Ordinal), StringComparer.Ordinal))
            .OrderBy(d => d.GetValueOrDefault("entryId"), StringComparer.Ordinal)
            .ToArray();
        return Json(rows);
    }

    [Fact]
    public void J69_the_unbilled_row_holds_exactly_the_approved_billable_uninvoiced_entries_through_approval_billing_and_crediting()
    {
        var kernel = NewKernel([NewWeb1(), .. RecordMonth()]);
        Assert.Equal(Expected(), UnbilledEntries(kernel));

        Run(kernel, ApproveMonth());
        var row = UnbilledRow(kernel) ?? throw new Xunit.Sdk.XunitException("After approval WEB-1 has no unbilled row.");
        Assert.Equal(Web1, row.ProjectCode);
        // E4 is approved but not billable (PM): billing and WIP never take it, so it is not unbilled work.
        Assert.Equal(Expected(E1Unbilled, X1Unbilled, E2Unbilled, E3Unbilled), UnbilledEntries(kernel));

        Run(kernel, InvoiceTm(Nov3, Nov30)); // J34: SI-1 bills E1, X1, E2
        Assert.Equal(Expected(E3Unbilled), UnbilledEntries(kernel));

        Run(kernel, InvoiceTm(Nov30, Nov30)); // SI-2 bills E3
        Assert.Equal(Expected(), UnbilledEntries(kernel));

        Run(kernel, CreditMemo("SI-1", Dec2)); // J49: E1, X1, E2 can be billed again
        Assert.Equal(Expected(E1Unbilled, X1Unbilled, E2Unbilled), UnbilledEntries(kernel));

        Run(kernel, new ReverseProjectEntry(Id(), E2)); // J30: a reversed entry leaves
        Assert.Equal(Expected(E1Unbilled, X1Unbilled), UnbilledEntries(kernel));
    }

    [Fact]
    public void J69_rejected_and_reversed_entries_never_stay_in_the_unbilled_row()
    {
        var kernel = NewKernel([NewWeb1(), .. RecordMonth()]);
        Run(kernel, new RejectProjectEntry(Id(), E1));
        Run(kernel, Approve(X1, E2));
        Assert.Equal(Expected(X1Unbilled, E2Unbilled), UnbilledEntries(kernel));

        Run(kernel, new ReverseProjectEntry(Id(), X1));
        Assert.Equal(Expected(E2Unbilled), UnbilledEntries(kernel));

        // Billing reads the row: only E2 is billed, and the rejected and reversed entries are not candidates.
        var billed = Run(kernel, InvoiceTm(Nov30, Nov30));
        Assert.Equal(new[] { E2 }, Assert.Single(Events<ProjectInvoiced>(billed)).EntryIds);
        Assert.Equal(Expected(), UnbilledEntries(kernel));
    }

    [Fact]
    public void J69_entries_of_another_project_are_in_that_projects_row_only()
    {
        var web2 = "WEB-2";
        var other = new Guid("00000000-0000-4000-8000-0000000e0099");
        var kernel = NewKernel(
        [
            NewWeb1(),
            NewWeb1(code: web2),
            RecordE1(),
            Time(other, R2, Dev, Nov3, 3m, "Other shop", project: web2),
            Approve(E1, other),
        ]);

        Assert.Equal(Expected(E1Unbilled), UnbilledEntries(kernel));
        Assert.Equal(Expected(Approved(other, ProjectEntryKind.Time, Dev, Nov3, 3m, 76.50m, 195.00m)), UnbilledEntries(kernel, web2));
    }

    [Fact]
    public void J70_after_every_weekly_billing_the_unbilled_row_holds_only_what_is_dated_after_its_up_to()
    {
        var kernel = NewKernel(NewWeb1());
        var monday = new DateOnly(2026, 9, 7);
        Guid? carried = null; // last week's Saturday entry, billed this week
        var recorded = 0;
        for (var week = 0; week < 12; week++)
        {
            var days = Enumerable.Range(0, 6).Select(d => monday.AddDays((7 * week) + d)).ToArray(); // Monday..Saturday
            var ids = days.Select((_, d) => new Guid($"00000000-0000-4000-8000-0000{week + 1:D4}{d + 1:D4}")).ToArray();
            for (var d = 0; d < days.Length; d++)
            {
                Run(kernel, Time(ids[d], d % 2 == 0 ? R1 : R2, Dev, days[d], 1m, "Sprint work"));
                recorded++;
            }

            Run(kernel, Approve(ids));
            var friday = days[4];
            var billed = Assert.Single(Events<ProjectInvoiced>(Run(kernel, InvoiceTm(friday, friday))));
            Guid[] expectedBilled = [.. ids[..5], .. carried is { } c ? new[] { c } : []];
            Assert.Equal(expectedBilled.Order(), billed.EntryIds.Order());

            // Only this week's Saturday entry is left: the row does not grow with the weeks already billed.
            var left = Assert.Single(UnbilledRow(kernel)?.Entries ?? []);
            Assert.Equal((ids[5], days[5]), (left.EntryId, left.Date));
            carried = ids[5];
        }

        Assert.Equal(72, recorded);
        Assert.DoesNotContain(kernel.Streams().Keys, k => k.Category == RetiredFullIndexCategory);
    }

    [Fact]
    public void J71_no_row_keeps_every_entry_of_the_project()
    {
        var kernel = MonthKernel();

        Assert.DoesNotContain(kernel.Streams().Keys, k => k.Category == RetiredFullIndexCategory);

        // Implementation-neutral: no synchronous projection row names all five entries of the month (the unbilled row
        // has E1, X1, E2, E3; E4 is not billable; per-task or per-day rows hold fewer).
        var ids = new[] { E1, X1, E2, E3, E4 }.Select(e => e.ToString("D")).ToArray();
        var everyEntry = kernel.Streams()
            .Where(s => kernel.Catalog.IsSyncProjection(s.Key.Category))
            .Where(s => ids.All(id => Json(s.Value.State).Contains(id, StringComparison.OrdinalIgnoreCase)))
            .Select(s => s.Key.ToString())
            .ToArray();
        Assert.Empty(everyEntry);

        // J16 (a task with entries, rejected ones too, stays) keeps its own scenarios in ProjectTests; it must not need
        // the retired index either.
    }

    [Fact]
    public void J74_the_unbilled_rows_folded_from_the_log_equal_the_rows_kept_commit_by_commit()
    {
        var kernel = MonthKernel(
            InvoiceTm(Nov3, Nov30),
            CreditMemo("SI-1", Dec2),
            new ReverseProjectEntry(Id(), E2),
            RecordE4(Id()) with { EntryId = new Guid("00000000-0000-4000-8000-0000000e0077"), Date = Nov12 });

        var live = UnbilledRows(kernel);
        Assert.NotEmpty(live); // E1, X1, E3 are unbilled: an empty comparison proves nothing
        Assert.Equal(Expected(E1Unbilled, X1Unbilled, E3Unbilled), UnbilledEntries(kernel));

        // As replay and the first start of a database whose log predates the category (#271) fold it.
        var rebuilt = KernelRebuild.SyncProjectionRows(kernel.Catalog, kernel.Log, [ProjectStreams.UnbilledCategory]);
        Assert.Equal(Json(live), Json(rebuilt.OrderBy(r => r.Key.ToString()).Select(r => new { Row = r.Key.ToString(), r.Value.Version, r.Value.State })));
    }

    // ---- Property: the unbilled row is the unbilled work, and billing and WIP results are those of the entries ----

    private static readonly Guid[] EntryPool = [.. Enumerable.Range(1, 6).Select(i => new Guid($"00000000-0000-4000-8000-0000000d{i:D4}"))];

    private static readonly DateOnly[] Days = [Nov2, Nov3, Nov4, Nov5, new DateOnly(2026, 11, 6)];

    private static readonly Gen<Command> Commands = Gen.Frequency(
        (4, Gen.Select(Gen.Guid, Gen.OneOf(EntryPool), Gen.OneOf(R1, R2), Gen.OneOf(Analysis, Dev, Pm), Gen.OneOf(Days), Gen.OneOf(0.25m, 0.33m, 1m, 6.5m), (id, entry, resource, task, day, hours) =>
            (Command)new RecordProjectTime(id, entry, Web1, task, resource, day, hours, "Work"))),
        (2, Gen.Select(Gen.Guid, Gen.OneOf(EntryPool), Gen.OneOf(Days), Gen.OneOf(0.01m, 18.40m, 99.99m), (id, entry, day, amount) =>
            (Command)new RecordProjectExpense(id, entry, Web1, Analysis, day, "Expense", amount))),
        (4, Gen.Select(Gen.Guid, Gen.OneOf(EntryPool).Array[1, 3], (id, entries) => (Command)new ApproveProjectEntries(id, [.. entries.Distinct()]))),
        (1, Gen.Select(Gen.Guid, Gen.OneOf(EntryPool), (id, entry) => (Command)new RejectProjectEntry(id, entry))),
        (1, Gen.Select(Gen.Guid, Gen.OneOf(EntryPool), (id, entry) => (Command)new ReverseProjectEntry(id, entry))),
        (3, Gen.Select(Gen.Guid, Gen.OneOf(Nov3, Nov30), Gen.OneOf(Nov30, Dec2), Gen.OneOf(EntryPool).Array[0, 2], (id, upTo, posting, entries) =>
            (Command)new InvoiceProjectTimeAndExpenses(id, Web1, posting, upTo, entries.Length == 0 ? null : [.. entries.Distinct()]))),
        (1, Gen.Select(Gen.Guid, Gen.Int[1, 3], (id, no) => (Command)new PostSalesCreditMemo(id, FormattableString.Invariant($"SI-{no}"), new DateOnly(2026, 12, 5)))),
        (2, Gen.Select(Gen.Guid, Gen.OneOf(Nov3, Nov30, Dec2), (id, asOf) => (Command)new PostProjectWip(id, Web1, asOf))));

    [Fact]
    public void Random_months_keep_the_unbilled_row_equal_to_the_unbilled_work_and_billing_and_WIP_take_exactly_it() =>
        KernelProperties.Check(() => NewKernel([NewWeb1(), .. WipSetup()]), Commands, UnbilledInvariants, iterations: 60, maxLength: 20);

    private static void UnbilledInvariants(InMemoryKernel kernel)
    {
        var entries = kernel.Streams()
            .Where(s => s.Key.Category == ProjectStreams.EntryCategory)
            .Select(s => Assert.IsType<ProjectEntryState>(s.Value.State))
            .ToArray();
        var unbilled = entries
            .Where(e => e.ProjectCode == Web1 && e.Status == ProjectEntryStatus.Approved && e.Billable && e.InvoiceNo is null)
            .ToArray();

        // The row is the unbilled work: every approved, billable, uninvoiced entry as recorded, nothing else.
        Assert.Equal(
            Expected([.. unbilled.Select(e => new UnbilledEntry(e.EntryId, e.Kind, e.TaskCode, e.Date, e.Billable, e.Quantity, e.Cost, e.Value))]),
            UnbilledEntries(kernel));

        // Rebuilt from the log it is the same row, version included.
        var rebuilt = KernelRebuild.SyncProjectionRows(kernel.Catalog, kernel.Log, [ProjectStreams.UnbilledCategory]);
        Assert.Equal(Json(UnbilledRows(kernel)), Json(rebuilt.OrderBy(r => r.Key.ToString()).Select(r => new { Row = r.Key.ToString(), r.Value.Version, r.Value.State })));

        // Billing up to a date bills exactly the unbilled entries dated on or before it, for their value.
        foreach (var upTo in new[] { Nov3, Nov30 })
        {
            var due = unbilled.Where(e => e.Date <= upTo).ToArray();
            var simulated = kernel.Simulate(TestContexts.Default, CommandPlan.Of(InvoiceTm(upTo, Dec2)));
            if (due.Length == 0)
            {
                Assert.Contains(simulated.Errors, e => e.Code == ProjectErrors.NothingToBill);
                continue;
            }

            Assert.True(simulated.Succeeded, $"Billing up to {upTo} must succeed for {due.Length} unbilled entries, got {Json(simulated.Errors)}");
            var invoiced = Assert.Single(Events<ProjectInvoiced>(simulated));
            Assert.Equal(due.Select(e => e.EntryId).Order(), invoiced.EntryIds.Order());
            Assert.Equal(due.Sum(e => e.Value), invoiced.Net);
        }

        // WIP as of a date after every invoice and credit memo is the value of the unbilled work.
        var wip = kernel.Simulate(TestContexts.Default, CommandPlan.Of(Wip(Dec31)));
        Assert.True(wip.Succeeded, $"WIP as of 31 Dec must succeed, got {Json(wip.Errors)}");
        var posted = Events<ProjectWipPosted>(wip).SingleOrDefault()?.Wip ?? ProjectLedger(kernel)?.PostedWip ?? 0m;
        Assert.Equal(unbilled.Sum(e => e.Value), posted);
    }

    /// <summary>Every unbilled row with its version, in key order.</summary>
    private static object[] UnbilledRows(InMemoryKernel kernel) =>
    [
        .. kernel.Streams()
            .Where(s => s.Key.Category == ProjectStreams.UnbilledCategory)
            .OrderBy(s => s.Key.ToString())
            .Select(s => (object)new { Row = s.Key.ToString(), s.Value.Version, s.Value.State }),
    ];
}
