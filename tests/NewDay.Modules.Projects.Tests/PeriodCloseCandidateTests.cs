using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Localization.EU;
using NewDay.Modules.Finance;
using NewDay.Modules.Ledger;
using NewDay.Modules.Payments;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Sales;
using static NewDay.Modules.Projects.Tests.PeriodCloseCandidates;
using static NewDay.Modules.Projects.Tests.ProjectsTestData;

namespace NewDay.Modules.Projects.Tests;

/// <summary>
/// docs/specs/slice-4/period-close.md §7 (#318, decision 19) in memory: the projects provider reads only the projects that
/// can still block at the period end (candidates: posted WIP, unbilled entries, an invoice after the end, an uninvoiced
/// plan line), found through 16-bucket rows; the per-project rule is unchanged, so the blockers equal the full scan's.
/// PC77–PC80 and PC93. Givens: §3's posting setup (1250 / 3050), customer C, resource R1; projects time and materials
/// unless stated; the months of 2026 open.
/// </summary>
public sealed class PeriodCloseCandidateTests
{
    private static ClosePeriod Close(DateOnly start) => new(Id(), start);

    /// <summary>PC78's givens: each condition (a) to (d) alone, on P-1 to P-5.</summary>
    internal static Command[] Pc78Givens() =>
    [
        .. WipSetup(),

        // (a) P-1: posted WIP not 0, WIP as of 30 Nov 0.
        Tm("P-1"), .. ApprovedTime("P-1", Oct2), Wip(Oct5, project: "P-1"), InvoiceTm(Oct10, Oct10, project: "P-1"),

        // (b) P-2: an unbilled entry.
        Tm("P-2"), .. ApprovedTime("P-2", Nov12),

        // (c) P-3: invoiced after the end (unbilled empty now).
        Tm("P-3"), .. ApprovedTime("P-3", Nov12), InvoiceTm(Dec3, Dec3, project: "P-3"),

        // (d) P-4: a completed milestone not invoiced; P-5: a fixed-price line never invoiced, no event at all.
        Milestones("P-4", new ProjectBillingPlanLine("M1", "Design approved", 2000.00m, Nov20)), Complete("M1", Nov20, project: "P-4"),
        Fixed("P-5", new ProjectBillingPlanLine("F1", "November instalment", 5000.00m, Nov30)),
    ];

    internal static InMemoryKernel Pc78Kernel() => NewKernel(Pc78Givens());

    private static readonly string[] Pc78Projects = ["P-1", "P-2", "P-3", "P-4", "P-5"];

    // ---- PC77 ----------------------------------------------------------------------------------------------------------

    [Fact]
    public void PC77_projects_that_cannot_block_are_not_read_and_the_directory_is_not_read()
    {
        // [SCENARIO] PC77: P-1 idle; P-2 time approved 2 Oct, invoiced in full 20 Oct, no WIP posted; P-3 fixed price F1
        // 1000.00 dated 15 Oct, invoiced 20 Oct; P-4 time approved 3 Nov, WIP posted as of 30 Nov. Closing November closes
        // with the warnings it has without P-1 to P-3 (none); its recorded reads hold P-4's project, ledger, unbilled and
        // wip-accounts streams, none of P-1's, P-2's or P-3's, and no projects.directory row.
        var kernel = NewKernel(
        [
            .. WipSetup(),
            Tm("P-1"),
            Tm("P-2"), .. ApprovedTime("P-2", Oct2), InvoiceTm(Oct20, Oct20, project: "P-2"),
            Fixed("P-3", new ProjectBillingPlanLine("F1", "October instalment", 1000.00m, Oct15)), InvoicePlan("P-3", Oct20, "F1"),
            Tm("P-4"), .. ApprovedTime("P-4", Nov3), Wip(Nov30, project: "P-4"),
        ]);

        var simulated = kernel.Simulate(TestContexts.Default, CommandPlan.Of(Close(Nov1)));

        AssertClosed(simulated, Nov1);
        var reads = simulated.Steps.SelectMany(s => s.Reads).Select(r => r.Stream).ToHashSet();
        Assert.Contains(ProjectStreams.Project(Company, "P-4"), reads);
        Assert.Contains(ProjectStreams.Ledger(Company, "P-4"), reads);
        Assert.Contains(ProjectStreams.Unbilled(Company, "P-4"), reads);
        Assert.Contains(ProjectStreams.WipAccounts(Company, "P-4"), reads);
        foreach (var idle in new[] { "P-1", "P-2", "P-3" })
        {
            Assert.DoesNotContain(reads, r => r == ProjectStreams.Project(Company, idle) || r == ProjectStreams.Ledger(Company, idle)
                || r == ProjectStreams.Unbilled(Company, idle) || r == ProjectStreams.WipAccounts(Company, idle) || r == ProjectStreams.Position(Company, idle));
        }

        Assert.DoesNotContain(reads, r => r.Category == ProjectStreams.DirectoryCategory);
        AssertClosed(kernel.Execute(TestContexts.Default, CommandPlan.Of(Close(Nov1))), Nov1);
    }

    // ---- PC78 ----------------------------------------------------------------------------------------------------------

    [Fact]
    public void PC78_each_candidate_condition_alone_makes_its_project_block_as_the_full_scan_does()
    {
        // [SCENARIO] PC78: (a) P-1 posted WIP not 0; (b) P-2 an unbilled entry; (c) P-3 invoiced 3 Dec (unbilled empty
        // now); (d) P-4 a completed milestone not invoiced and P-5 a fixed-price line never invoiced with no event at all.
        // Closing November is refused: count 5, project.wip-not-posted five times, P-1 to P-5 in order; exactly what the
        // full scan (the #70 provider) gives.
        var kernel = NewKernel(Pc78Givens());

        Assert.Equal(Pc78Projects, FullScan(kernel, Pc78Projects, Nov30)); // The givens are what the spec says they are.
        var simulated = kernel.Simulate(TestContexts.Default, CommandPlan.Of(Close(Nov1)));
        var executed = kernel.Execute(TestContexts.Default, CommandPlan.Of(Close(Nov1)));

        AssertBlocked(simulated, Nov30, Pc78Projects);
        AssertBlocked(executed, Nov30, Pc78Projects);
        Assert.Equal(
            Json(Pc78Projects.Select(p => ExpectedBlocker(p, Nov30))),
            Json(Blockers(kernel, Nov1, Nov30).Select(Shape)));
    }

    // ---- PC79 ----------------------------------------------------------------------------------------------------------

    [Fact]
    public void PC79_the_candidate_rows_after_each_step()
    {
        // [SCENARIO] PC79: PC78's givens; then F1 of P-5 invoiced 1 Dec; then that invoice credited 2 Dec. The rows after
        // each step, read by key (the unsigned 64-bit FNV-1a bucket of the code, computed here, not by the module).
        var kernel = NewKernel(Pc78Givens());

        // Before: wip-open lists P-1 (0, posted) and P-2 (1, not posted), each in its bucket.
        var wipOpen = WipOpen(kernel);
        Assert.Equal(
            Json(new[] { (Bucket("P-1"), new ProjectWipOpen("P-1", 0, true)), (Bucket("P-2"), new ProjectWipOpen("P-2", 1, false)) }.OrderBy(e => e.Item2.ProjectCode, StringComparer.Ordinal).Select(e => new { Bucket = e.Item1, e.Item2 })),
            Json(wipOpen.OrderBy(e => e.Entry.ProjectCode, StringComparer.Ordinal).Select(e => new { e.Bucket, Item2 = e.Entry })));
        Assert.All(wipOpen, e => Assert.Equal(
            kernel.State<ProjectUnbilledEntries>(ProjectStreams.Unbilled(Company, e.Entry.ProjectCode))?.Entries.Count ?? 0,
            e.Entry.UnbilledEntries));

        // invoiced-month 2026-10 lists P-1 (10 Oct), 2026-12 lists P-3 (3 Dec); their buckets' invoiced-months list the months.
        Assert.Contains(new ProjectInvoicedInMonth("P-1", Oct10), InvoicedIn(kernel, "2026-10", Bucket("P-1")));
        Assert.Contains(new ProjectInvoicedInMonth("P-3", Dec3), InvoicedIn(kernel, "2026-12", Bucket("P-3")));
        Assert.DoesNotContain(InvoicedIn(kernel, "2026-12", Bucket("P-3")), p => p.ProjectCode != "P-3" && Bucket(p.ProjectCode) != Bucket("P-3"));
        Assert.Contains("2026-10", MonthsOf(kernel, Bucket("P-1")));
        Assert.Contains("2026-12", MonthsOf(kernel, Bucket("P-3")));
        Assert.Equal(
            ["2026-10", "2026-12"],
            Enumerable.Range(0, 16).SelectMany(b => MonthsOf(kernel, b)).Distinct().Order(StringComparer.Ordinal));

        // billing-plans lists P-4 [M1] and P-5 [F1]; plan-invoiced lists nothing.
        Assert.Equal(
            Json(new[] { new { Bucket = Bucket("P-4"), Entry = new ProjectPlanLines("P-4", ["M1"]) }, new { Bucket = Bucket("P-5"), Entry = new ProjectPlanLines("P-5", ["F1"]) } }),
            Json(PlanLines(kernel, BillingPlansRow).OrderBy(e => e.Entry.ProjectCode, StringComparer.Ordinal).Select(e => new { e.Bucket, e.Entry })));
        Assert.Empty(PlanLines(kernel, PlanInvoicedRow));

        // After F1 of P-5 is invoiced on 1 Dec: plan-invoiced lists P-5 [F1] (no longer (d)); 2026-12 also lists P-5 (1 Dec).
        var invoice = Invoice(Run(kernel, InvoicePlan("P-5", Dec1, "F1")));
        Assert.Equal(
            Json(new[] { new { Bucket = Bucket("P-5"), Entry = new ProjectPlanLines("P-5", ["F1"]) } }),
            Json(PlanLines(kernel, PlanInvoicedRow).Select(e => new { e.Bucket, e.Entry })));
        Assert.Contains(new ProjectInvoicedInMonth("P-5", Dec1), InvoicedIn(kernel, "2026-12", Bucket("P-5")));
        Assert.Contains("2026-12", MonthsOf(kernel, Bucket("P-5")));

        // After the credit memo of 2 Dec: P-5 leaves plan-invoiced; invoiced-month never shrinks.
        _ = Run(kernel, CreditMemo(invoice.No, Dec2));
        Assert.Empty(PlanLines(kernel, PlanInvoicedRow));
        Assert.Contains(new ProjectInvoicedInMonth("P-5", Dec1), InvoicedIn(kernel, "2026-12", Bucket("P-5")));

        // No row holds a name or an amount.
        var rows = RowsJson(kernel);
        Assert.Contains("P-5", rows, StringComparison.Ordinal);
        Assert.DoesNotContain("Project P-", rows, StringComparison.Ordinal);
        Assert.DoesNotContain(CustomerName, rows, StringComparison.Ordinal);
        Assert.DoesNotContain("instalment", rows, StringComparison.Ordinal);
        Assert.DoesNotContain("Design approved", rows, StringComparison.Ordinal);
        Assert.DoesNotContain("5000", rows, StringComparison.Ordinal);
        Assert.DoesNotContain("2000", rows, StringComparison.Ordinal);
    }

    [Fact]
    public void PC79_the_rows_have_the_keys_of_decision_19()
    {
        // [SCENARIO] PC79 (keys): every row of the new categories is keyed {company}:{bucket} (or {company}:{yyyy-MM}:{bucket}
        // for invoiced-month), the bucket two digits 00 to 15; the row a project is listed in is its own bucket's.
        var kernel = NewKernel(Pc78Givens());

        var rows = kernel.Streams().Keys.Where(s => Categories.Contains(s.Category)).ToArray();
        Assert.NotEmpty(rows);
        var company = Company.Value.ToString("D");
        Assert.All(rows, row =>
        {
            var parts = row.Key.Split(':');
            Assert.Equal(company, parts[0]);
            var bucket = parts[^1];
            Assert.Matches("^(0[0-9]|1[0-5])$", bucket);
            Assert.Equal(row.Category == ProjectCloseRows.InvoicedMonthCategory ? 3 : 2, parts.Length);
        });
        Assert.All(WipOpen(kernel), e => Assert.Equal(Bucket(e.Entry.ProjectCode), e.Bucket));
        Assert.All(PlanLines(kernel, BillingPlansRow), e => Assert.Equal(Bucket(e.Entry.ProjectCode), e.Bucket));
    }

    // ---- PC79 with two projects in one row (reviewer M2 on #318) -------------------------------------------------------

    private static readonly DateOnly Nov25 = new(2026, 11, 25);
    private static readonly DateOnly Nov28 = new(2026, 11, 28);

    /// <summary>The leaver's own close streams: none of them may be read once it can no longer block.</summary>
    private static void AssertNotRead(ExecutionResult close, string project)
    {
        var reads = close.Steps.SelectMany(s => s.Reads).Select(r => r.Stream).ToHashSet();
        Assert.DoesNotContain(reads, r => r == ProjectStreams.Project(Company, project) || r == ProjectStreams.Ledger(Company, project)
            || r == ProjectStreams.Unbilled(Company, project) || r == ProjectStreams.WipAccounts(Company, project));
    }

    public static TheoryData<string, string> WipOpenLeavers => new()
    {
        { "P-1", "invoiced" }, { "P-12", "invoiced" }, { "P-1", "reversed" }, { "P-12", "reversed" },
    };

    [Theory]
    [MemberData(nameof(WipOpenLeavers))]
    public void PC79_two_projects_in_one_wip_open_row_one_leaves_and_the_other_still_blocks(string leaver, string how)
    {
        // [SCENARIO] PC79 / decision 19 with a shared bucket: P-1 and P-12 (both bucket 05) each have time dated 12 Nov,
        // approved, nothing posted: both are listed in wip-open 05 (count 1, flag clear), ordinal order, and both block
        // November. Then one leaves (its time invoiced on 20 Nov, or the entry reversed): the row lists exactly the other,
        // which still blocks the close with project.wip-not-posted, as the full scan says; the leaver no longer blocks and
        // is no longer read. Both orders (the first and the second entry of the row leaving). Finally the other leaves too
        // and the row is empty and the close commits.
        var stayer = leaver == "P-1" ? "P-12" : "P-1";
        var bucket = Bucket("P-1");
        Assert.Equal(bucket, Bucket("P-12")); // The givens are what the scenario needs: one row.
        var entries = new Dictionary<string, Guid>(StringComparer.Ordinal) { ["P-1"] = Id(), ["P-12"] = Id() };
        var kernel = NewKernel(
        [
            .. WipSetup(),
            Tm("P-1"), Time(entries["P-1"], R1, Dev, Nov12, 1m, "Work", project: "P-1"), Approve(entries["P-1"]),
            Tm("P-12"), Time(entries["P-12"], R1, Dev, Nov12, 1m, "Work", project: "P-12"), Approve(entries["P-12"]),
        ]);

        // Before: one row, both projects, ordinal order; both block.
        Assert.Equal(
            Json(new[] { new ProjectWipOpen("P-1", 1, false), new ProjectWipOpen("P-12", 1, false) }),
            Json(kernel.State<ProjectWipOpenRow>(WipOpenRow(bucket))?.Projects));
        AssertBlocked(kernel.Simulate(TestContexts.Default, CommandPlan.Of(Close(Nov1))), Nov30, "P-1", "P-12");

        // One leaves.
        _ = how == "invoiced"
            ? Run(kernel, InvoiceTm(Nov20, Nov20, project: leaver))
            : Run(kernel, new ReverseProjectEntry(Id(), entries[leaver]));

        Assert.Equal(
            Json(new[] { new ProjectWipOpen(stayer, 1, false) }),
            Json(kernel.State<ProjectWipOpenRow>(WipOpenRow(bucket))?.Projects));
        Assert.Equal(
            Json(new[] { new { Bucket = bucket, Entry = new ProjectWipOpen(stayer, 1, false) } }),
            Json(WipOpen(kernel).Select(e => new { e.Bucket, e.Entry })));
        Assert.Equal([stayer], FullScan(kernel, ["P-1", "P-12"], Nov30));

        var simulated = kernel.Simulate(TestContexts.Default, CommandPlan.Of(Close(Nov1)));
        AssertBlocked(simulated, Nov30, stayer);
        AssertNotRead(simulated, leaver);
        Assert.Equal(Json(new[] { ExpectedBlocker(stayer, Nov30) }), Json(Blockers(kernel, Nov1, Nov30).Select(Shape)));
        AssertBlocked(kernel.Execute(TestContexts.Default, CommandPlan.Of(Close(Nov1))), Nov30, stayer);

        // The other leaves too: the row lists nobody and November closes.
        _ = Run(kernel, InvoiceTm(Nov20, Nov20, project: stayer));
        Assert.Empty(kernel.State<ProjectWipOpenRow>(WipOpenRow(bucket))?.Projects ?? []);
        Assert.Empty(WipOpen(kernel));
        AssertClosed(kernel.Execute(TestContexts.Default, CommandPlan.Of(Close(Nov1))), Nov1);
    }

    [Theory]
    [InlineData("P-5")]
    [InlineData("P-16")]
    public void PC79_two_projects_in_one_plan_invoiced_row_one_leaves_and_only_it_blocks(string leaver)
    {
        // [SCENARIO] PC79 / decision 19 (d) with a shared bucket: P-5 and P-16 (both bucket 09) are fixed price with F1
        // 5000.00 dated 20 Nov, each invoiced on 25 Nov: billing-plans 09 and plan-invoiced 09 list both, ordinal order, and
        // neither blocks November. Then the leaver's invoice is credited on 28 Nov: plan-invoiced 09 lists exactly the other
        // (billing-plans unchanged); the leaver now meets (d) and blocks the close, as the full scan says; the other still
        // does not block and, not being a candidate, is not read. Both orders.
        var stayer = leaver == "P-5" ? "P-16" : "P-5";
        var bucket = Bucket("P-5");
        Assert.Equal(bucket, Bucket("P-16")); // The givens are what the scenario needs: one row.
        var kernel = NewKernel(
        [
            .. WipSetup(),
            Fixed("P-5", new ProjectBillingPlanLine("F1", "November instalment", 5000.00m, Nov20)),
            Fixed("P-16", new ProjectBillingPlanLine("F1", "November instalment", 5000.00m, Nov20)),
        ]);
        var invoices = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["P-5"] = Invoice(Run(kernel, InvoicePlan("P-5", Nov25, "F1"))).No,
            ["P-16"] = Invoice(Run(kernel, InvoicePlan("P-16", Nov25, "F1"))).No,
        };
        var both = Json(new[] { new ProjectPlanLines("P-16", ["F1"]), new ProjectPlanLines("P-5", ["F1"]) });

        // Before: both listed in one row of each category; nobody blocks.
        Assert.Equal(both, Json(kernel.State<ProjectPlanLinesRow>(BillingPlansRow(bucket))?.Projects));
        Assert.Equal(both, Json(kernel.State<ProjectPlanLinesRow>(PlanInvoicedRow(bucket))?.Projects));
        Assert.Empty(FullScan(kernel, ["P-5", "P-16"], Nov30));
        AssertClosed(kernel.Simulate(TestContexts.Default, CommandPlan.Of(Close(Nov1))), Nov1);

        // The leaver's invoice is credited: it leaves plan-invoiced (its F1 is uninvoiced now), the other stays.
        _ = Run(kernel, CreditMemo(invoices[leaver], Nov28));

        Assert.Equal(both, Json(kernel.State<ProjectPlanLinesRow>(BillingPlansRow(bucket))?.Projects));
        Assert.Equal(
            Json(new[] { new ProjectPlanLines(stayer, ["F1"]) }),
            Json(kernel.State<ProjectPlanLinesRow>(PlanInvoicedRow(bucket))?.Projects));
        Assert.Equal(
            Json(new[] { new { Bucket = bucket, Entry = new ProjectPlanLines(stayer, ["F1"]) } }),
            Json(PlanLines(kernel, PlanInvoicedRow).Select(e => new { e.Bucket, e.Entry })));
        Assert.Equal([leaver], FullScan(kernel, ["P-5", "P-16"], Nov30));

        var simulated = kernel.Simulate(TestContexts.Default, CommandPlan.Of(Close(Nov1)));
        AssertBlocked(simulated, Nov30, leaver);
        AssertNotRead(simulated, stayer);
        Assert.Equal(Json(new[] { ExpectedBlocker(leaver, Nov30) }), Json(Blockers(kernel, Nov1, Nov30).Select(Shape)));
        AssertBlocked(kernel.Execute(TestContexts.Default, CommandPlan.Of(Close(Nov1))), Nov30, leaver);
    }

    // ---- PC80 ----------------------------------------------------------------------------------------------------------

    [Fact]
    public void PC80_a_candidate_whose_work_is_dated_after_the_end_does_not_block()
    {
        // [SCENARIO] PC80: PC78's (c) and P-5 only; closing October closes: P-3's time (12 Nov) and P-5's F1 (30 Nov) are
        // candidates but dated after 31 Oct, so the per-project rule (as in the full scan) gives no blocker.
        var kernel = NewKernel(
        [
            .. WipSetup(),
            Tm("P-3"), .. ApprovedTime("P-3", Nov12), InvoiceTm(Dec3, Dec3, project: "P-3"),
            Fixed("P-5", new ProjectBillingPlanLine("F1", "November instalment", 5000.00m, Nov30)),
        ]);

        Assert.Empty(FullScan(kernel, ["P-3", "P-5"], Oct31));
        AssertClosed(kernel.Simulate(TestContexts.Default, CommandPlan.Of(Close(Oct1))), Oct1);
        AssertClosed(kernel.Execute(TestContexts.Default, CommandPlan.Of(Close(Oct1))), Oct1);
    }

    // ---- PC93 ----------------------------------------------------------------------------------------------------------

    private static readonly DateOnly Feb10Of2027 = new(2027, 2, 10);
    private static readonly DateOnly Feb15Of2027 = new(2027, 2, 15);

    private static IModule[] WithLedger() =>
    [
        new FinanceModule(), new SalesModule(), new PurchasingModule(), new PaymentsModule(), new PurchasePaymentsModule(),
        new LedgerModule(), new ProjectsModule(), new EuLocalizationModule(), new EstonianLocalizationModule(),
    ];

    private static readonly CommandContext TenantLevel = TestContexts.Default with { Company = new CompanyId(Guid.Empty) };

    [Fact]
    public void PC93_candidates_are_found_through_the_months_indexes_even_for_months_no_period_covers()
    {
        // [SCENARIO] PC93: company K without a period calendar (any date posts): SI-1 (120.00 USD) posted 5 Nov at 0.92 and
        // paid in full by a payment dated 10 Feb 2027; P-1 time dated 12 Nov, approved, invoiced 15 Feb 2027; then the
        // calendar of 2026 is created. The revaluation of 30 Nov lists SI-1 (remaining 120.00 as of 30 Nov); the close of
        // November is refused with project.wip-not-posted P-1 and revaluation.not-posted, as the full scan: both candidates
        // are found through the months indexes, which list 2027-02 although no period covers it (erratum item 2: the
        // revaluation half finds SI-1 through #301's open row's Months entry and that month's activity row).
        var kernel = new InMemoryKernel(ModuleCatalog.Build(WithLedger()));
        var created = kernel.Execute(TenantLevel, CommandPlan.Of(NewCompany()));
        Assert.True(created.Committed && created.Succeeded, Json(created.Errors));
        Given(kernel, TestContexts.Default,
        [
            ApplyPack(), NewCustomer(), NewCalendar(), NewR1(), .. WipSetup(),
            new CreateCurrency(Id(), "USD", "US dollar", 2),
            new SetExchangeRate(Id(), "USD", new DateOnly(2026, 11, 1), 0.92m),
            new SetExchangeRate(Id(), "USD", Nov30, 0.95m),
        ]);
        Assert.Empty(kernel.State<PeriodCalendar>(Periods.Calendar(Company))?.Periods ?? []);

        var si1 = Invoice(Run(kernel, new PostSalesInvoice(Id(), CustomerC, Nov5, [new SalesLine("Consulting", 1m, 120.00m, EstonianPostingGroups.Services, EstonianTaxCategories.Exempt)], Currency: "USD"))).No;
        _ = Run(kernel, new RecordReceivedPayment(Id(), CustomerC, Feb10Of2027, EstonianAccounts.Bank, 120.00m, "USD", null, [new PaymentApplication(si1)]));
        Given(kernel, TestContexts.Default, [Tm("P-1"), .. ApprovedTime("P-1", Nov12), InvoiceTm(Feb15Of2027, Feb15Of2027, project: "P-1")]);
        _ = Run(kernel, new OpenFiscalYear(Id(), new DateOnly(2026, 1, 1)));

        var revaluation = kernel.Simulate(TestContexts.Default, CommandPlan.Of(new PostRevaluation(Id(), Nov30)));
        Assert.True(revaluation.Succeeded, Json(revaluation.Errors));
        var item = Assert.Single(Assert.Single(Events<RevaluationPosted>(revaluation)).Items);
        Assert.Equal((si1, 120.00m), (item.DocumentNo, item.Remaining));

        Assert.Equal(["P-1"], FullScan(kernel, ["P-1"], Nov30));
        var close = kernel.Simulate(TestContexts.Default, CommandPlan.Of(Close(Nov1)));
        Assert.False(close.Succeeded);
        Assert.Equal(PeriodErrorCodes.CloseBlocked, close.Errors[0].Code);
        Assert.Equal(("2", "project.wip-not-posted,revaluation.not-posted"), (close.Errors[0].Args!["count"], close.Errors[0].Args!["blockers"]));
        Assert.Equal("P-1", close.Errors[1].Args!["project"]);
        Assert.Equal(LedgerErrors.RevaluationNotPosted, close.Errors[2].Code);

        // P-1 was found through the month index of its bucket, which lists 2027-02, a month no period covers.
        Assert.Contains("2027-02", MonthsOf(kernel, Bucket("P-1")));
    }
}
