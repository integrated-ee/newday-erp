using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using NewDay.Modules.Sales;
using static NewDay.Modules.Projects.Tests.PeriodCloseCandidates;
using static NewDay.Modules.Projects.Tests.ProjectsTestData;

namespace NewDay.Modules.Projects.Tests;

/// <summary>
/// docs/specs/slice-4/period-close.md §7 (#318, decisions 19, 21 and 22): the candidate-based WIP blockers equal the full
/// scan's on random histories and every month end (PC81), and the candidate rows replay identically (PC83, in memory).
/// </summary>
public sealed class PeriodCloseCandidatePropertyTests
{
    /// <summary>
    /// The projects of a history. P-12 shares P-1's bucket (05) and P-10 shares P-3's (15) under decision 19's FNV-1a
    /// bucket (the reviewer's M2 on #318), so the folds keep two projects in one wip-open, invoiced-month, billing-plans and
    /// plan-invoiced row, and a project leaving a row must not take the other with it (or stay because the other did).
    /// </summary>
    private static readonly string[] Codes = ["P-1", "P-2", "P-3", "P-10", "P-12"];

    private static readonly Guid[] EntryPool = [.. Enumerable.Range(1, 6).Select(i => new Guid($"00000000-0000-4000-8000-0000000f{i:D4}"))];

    /// <summary>Days of September to December, on both sides of every month end.</summary>
    private static readonly DateOnly[] Days =
    [
        new(2026, 9, 3), new(2026, 9, 30), new(2026, 10, 1), new(2026, 10, 15), new(2026, 10, 31), new(2026, 11, 1),
        new(2026, 11, 12), new(2026, 11, 30), new(2026, 12, 1), new(2026, 12, 3), new(2026, 12, 31),
    ];

    private static readonly (DateOnly Start, DateOnly End)[] Periods =
    [
        (new(2026, 9, 1), new(2026, 9, 30)), (new(2026, 10, 1), new(2026, 10, 31)),
        (new(2026, 11, 1), new(2026, 11, 30)), (new(2026, 12, 1), new(2026, 12, 31)),
    ];

    private static readonly string[] LineCodes = ["L1", "L2", "L3"];

    private static readonly Gen<ProjectBillingPlanLine[]> Plans =
        Gen.Select(Gen.OneOf(Days), Gen.OneOf(Days), Gen.OneOf(Days), Gen.Int[1, 7], (d1, d2, d3, mask) =>
            new[] { new ProjectBillingPlanLine("L1", "Instalment 1", 1000.00m, d1), new ProjectBillingPlanLine("L2", "Instalment 2", 2500.00m, d2), new ProjectBillingPlanLine("L3", "Instalment 3", 400.00m, d3) }
                .Where((_, i) => (mask & (1 << i)) != 0)
                .ToArray());

    private static readonly Gen<RecordProjectTime> RecordTime = Gen.Select(Gen.OneOf(EntryPool), Gen.OneOf(Codes), Gen.OneOf(Days), Gen.OneOf(0.5m, 1m, 2.5m), Gen.Int[0, 4], (entry, code, day, hours, billable) =>
        Time(entry, R1, Dev, day, hours, "Work", project: code, billable: billable == 0 ? false : null));

    /// <summary>One plan of a history: mostly one command; recording and approving an entry may share a plan.</summary>
    private static readonly Gen<Command[]> Step = Gen.Frequency(
        (1, Gen.Select(Gen.OneOf(Codes), Plans, (code, plan) => new Command[] { new UpdateProject(Id(), code, BillingPlan: plan) })),
        (3, RecordTime.Select(t => new Command[] { t })),
        (4, RecordTime.Select(t => new Command[] { t, Approve(t.EntryId) })),
        (1, Gen.Select(Gen.OneOf(EntryPool), Gen.OneOf(Codes), Gen.OneOf(Days), Gen.OneOf(0.01m, 18.40m), (entry, code, day, amount) =>
            new Command[] { new RecordProjectExpense(Id(), entry, code, Dev, day, "Expense", amount), Approve(entry) })),
        (3, Gen.Select(Gen.OneOf(EntryPool).Array[1, 2], entries => new Command[] { Approve([.. entries.Distinct()]) })),
        (1, Gen.Select(Gen.OneOf(EntryPool), entry => new Command[] { new RejectProjectEntry(Id(), entry, "Not ours") })),
        (1, Gen.Select(Gen.OneOf(EntryPool), entry => new Command[] { new ReverseProjectEntry(Id(), entry) })),
        (2, Gen.Select(Gen.OneOf(Codes), Gen.OneOf(LineCodes), Gen.OneOf(Days), (code, line, date) => new Command[] { Complete(line, date, project: code) })),
        (5, Gen.Select(Gen.OneOf(Codes), Gen.OneOf(Days), Gen.OneOf(Days), (code, upTo, posting) => new Command[] { InvoiceTm(upTo, posting, project: code) })),
        (4, Gen.Select(Gen.OneOf(Codes), Gen.OneOf(LineCodes).Array[1, 2], Gen.OneOf(Days), (code, lines, posting) => new Command[] { InvoicePlan(code, posting, [.. lines.Distinct()]) })),
        (3, Gen.Select(Gen.Int[1, 6], Gen.OneOf(Days), (no, posting) => new Command[] { CreditMemo(FormattableString.Invariant($"SI-{no}"), posting) })),
        (3, Gen.Select(Gen.OneOf(Codes), Gen.OneOf(Days), (code, asOf) => new Command[] { Wip(asOf, project: code) })),
        (1, Gen.Bool.Select(moved => new Command[] { moved ? new SetProjectPostingSetup(Id(), "1260", "3060") : new SetProjectPostingSetup(Id(), WipAccount, WipRevenueAccount) })));

    /// <summary>
    /// A history: the five projects created first (each of a random method and plan), then 10 to 50 random plans. Erratum
    /// item 8 (#318): PC81 varies billing plans (<c>project.update</c> with a new plan), not billing methods, since
    /// <c>project.update</c> keeps the method a project was created with; the method is random only at creation.
    /// </summary>
    internal static readonly Gen<Command[][]> Histories = Gen.Select(
        Gen.OneOf(BillingMethod.TimeAndMaterials, BillingMethod.FixedPrice, BillingMethod.Milestones).Array[Codes.Length],
        Plans.Array[Codes.Length],
        Step.Array[10, 50],
        (methods, plans, steps) => Codes
            .Select((code, i) => new Command[] { methods[i] == BillingMethod.TimeAndMaterials ? Tm(code) : methods[i] == BillingMethod.FixedPrice ? Fixed(code, plans[i]) : Milestones(code, plans[i]) })
            .Concat(steps)
            .ToArray());

    /// <summary>The PC81 company's givens after <see cref="ProjectsTestData.Resources"/>: §3's posting setup (1250 / 3050) and the accounts it may move to (1260 / 3060).</summary>
    internal static Command[] CompanyGivens() =>
    [
        .. WipSetup(),
        new CreateAccount(Id(), "1260", "Projektide lõpetamata tööd", AccountCategory.Asset),
        new CreateAccount(Id(), "3060", "Projektide lõpetamata tööde muutus", AccountCategory.Income),
    ];

    /// <summary>The PC81 company.</summary>
    private static InMemoryKernel NewCompany() => NewKernel(CompanyGivens());

    [Fact]
    public void PC81_the_candidate_based_blockers_equal_the_full_scan_on_random_histories_and_every_month_end() =>
        // [PROPERTY] PC81 (decision 22): 150 random histories of five projects, two pairs of them sharing a bucket row
        // (P-1/P-12, P-3/P-10), with random methods and plans at creation, then random billing plan changes (erratum
        // item 8), and 10 to 50 plans over six entries and three plan lines reach
        // each candidate condition (a)-(d), each non-candidate path (invoiced in full, credited, reversed, rejected, moved
        // setup) and their combinations; CheckSequences also replays every history and compares every stream (the rows
        // included: PC83 in memory on PC81's givens, erratum item 2).
        KernelProperties.CheckSequences(NewCompany, Histories, CandidatesEqualFullScan, iterations: 150);

    [Fact]
    public void PC83_replay_rebuilds_the_candidate_rows_identically()
    {
        // [SCENARIO] PC83 (in memory, projects rows): PC78's givens and PC79's invoice and credit memo; replaying the log
        // gives every row of the five categories identical (key, content, version) to what the commits wrote.
        var kernel = PeriodCloseCandidateTests.Pc78Kernel();
        var invoice = Invoice(Run(kernel, InvoicePlan("P-5", Dec1, "F1")));
        _ = Run(kernel, CreditMemo(invoice.No, Dec2));

        var written = RowsJson(kernel);
        Assert.NotEqual("[]", written);
        foreach (var category in Categories)
        {
            Assert.True(kernel.Streams().Keys.Any(s => s.Category == category), $"PC78's givens and PC79's steps write a {category} row.");
        }

        Assert.Equal(written, RowsJson(kernel.Replay()));
    }

    private static void CandidatesEqualFullScan(InMemoryKernel kernel)
    {
        foreach (var (start, end) in Periods)
        {
            var expected = FullScan(kernel, Codes, end);
            var context = $"period ending {end:yyyy-MM-dd}; log: {Json(kernel.Log.Select(r => ContractNameAttribute.Of(r.Event.GetType())))}";

            // The blockers call, directly with the request's dates: codes, subjects, args and order.
            Assert.True(
                Json(expected.Select(p => ExpectedBlocker(p, end))) == Json(Blockers(kernel, start, end).Select(Shape)),
                $"Blockers differ from the full scan ({string.Join(",", expected)}) for the {context}");

            // The close's simulation gives the same project blockers.
            var close = kernel.Simulate(TestContexts.Default, CommandPlan.Of(new ClosePeriod(Id(), start)));
            var wipBlockers = close.Errors.Where(e => e.Code == ProjectErrors.WipNotPosted).Select(e => e.Args!["project"]).ToArray();
            Assert.True(expected.SequenceEqual(wipBlockers), $"period.close gave [{string.Join(",", wipBlockers)}], the full scan [{string.Join(",", expected)}], for the {context}");
            Assert.Equal(expected.Length == 0 && close.Errors.Count == 0, close.Succeeded);
        }

        // Every UnbilledEntries count equals the project's unbilled entries; a project is listed exactly while its count
        // is not 0 or its posted WIP is not 0; each in its own bucket.
        var listed = WipOpen(kernel).ToDictionary(e => e.Entry.ProjectCode, StringComparer.Ordinal);
        foreach (var code in Codes)
        {
            var unbilled = kernel.State<ProjectUnbilledEntries>(ProjectStreams.Unbilled(Company, code))?.Entries.Count ?? 0;
            var posted = (ProjectLedger(kernel, code)?.PostedWip ?? 0m) != 0m;
            if (unbilled == 0 && !posted)
            {
                Assert.False(listed.ContainsKey(code), $"{code} has no unbilled entries and no posted WIP, so is not in wip-open.");
                continue;
            }

            Assert.True(listed.TryGetValue(code, out var row), $"{code} has {unbilled} unbilled entries and posted WIP {posted}, so is in wip-open.");
            Assert.Equal((Bucket(code), new ProjectWipOpen(code, unbilled, posted)), (row.Bucket, row.Entry));
        }
    }
}
