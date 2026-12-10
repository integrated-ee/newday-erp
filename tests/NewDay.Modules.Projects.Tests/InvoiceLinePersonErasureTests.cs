using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Sales;
using static NewDay.Modules.Projects.Tests.Il;
using static NewDay.Modules.Projects.Tests.ProjectsTestData;

namespace NewDay.Modules.Projects.Tests;

/// <summary>
/// docs/specs/invoice-line-person-names.md §3, erasure (in memory, with personal-data keys): an erased resource never
/// stops billing (IL20, decision 11); the display text falls back from the placeholder (IL21); a credit memo of an
/// invoice drops the person text of an erased subject (IL22, IL22b, M2); a standalone credit memo refuses it (IL22c).
/// The e-invoice half of IL21/IL21b is in NewDay.Modules.EInvoicing.Tests, the PostgreSQL race IL22d in
/// <see cref="InvoiceLinePersonPostgresTests"/>.
/// </summary>
public sealed class InvoiceLinePersonErasureTests
{
    private static readonly PersonalDataSubject R1Subject = new(ProjectReadNames.Resource, R1);

    private static PostedSalesLine[] Lines(InMemoryKernel kernel, string no = "SI-1") =>
        [.. kernel.State<SalesInvoiceState>(SalesStreams.Invoice(Company, no))!.Invoice.Lines];

    /// <summary>IL13c committed (SI-1 under name), then R1 erased on 1 Feb 2027 during SI-1's retention.</summary>
    private static (InMemoryKernel Kernel, IlClock Clock, PersonalDataErased Erased) Il21()
    {
        var clock = new IlClock(Start);
        var kernel = Erasable(clock, AllModules(), InvoiceLinePerson.Name);
        Run(kernel, InvoiceWeb1(), Ann);
        clock.Now = Feb2027;
        var erased = Erase(kernel, clock, R1);
        return (kernel, clock, erased);
    }

    [Fact]
    public async Task IL20_an_erased_resource_is_still_billed_with_the_role_text_and_nothing_is_sealed_for_it()
    {
        // [SCENARIO] IL20
        var clock = new IlClock(Start);
        var kernel = Erasable(clock, AllModules(), InvoiceLinePerson.Name);
        var erased = Erase(kernel, clock, R1);
        Assert.Null(erased.RestrictedUntil); // full: R1 had no posting that named R1

        var result = Bill(kernel, InvoiceWeb1());

        Assert.DoesNotContain(result.Errors, e => e.Code == PersonalDataErrorCodes.SubjectErased);
        var lines = Invoice(result).Lines;
        Assert.Equal(("2026-11-02 Analüütik: Requirements workshop", (LinePersonText?)null), (lines[0].Description, lines[0].PersonText));
        Assert.Equal(NameColumn[2..], Texts(lines.Skip(2)));
        Assert.Equal(new LinePersonText(ProjectReadNames.Resource, R2, "2026-11-03 Jaan Tamm: Checkout page"), lines[2].PersonText);
        Assert.Null(lines[1].PersonText);
        Assert.NotEqual(PersonalDataKeyStatus.Active, await kernel.PersonalDataKeys!.StatusAsync(TestContexts.Default.Tenant, R1Subject, PersonalDataKeyKind.Document, Ct));
        Assert.Equal("SI-1", Entry(kernel, E1).InvoiceNo);
    }

    [Fact]
    public async Task IL21_after_the_resources_erasure_the_invoice_reads_the_role_text_and_the_restricted_export_keeps_the_name()
    {
        // [SCENARIO] IL21
        var (kernel, _, erased) = Il21();

        Assert.Equal(new PersonalDataErased(ProjectReadNames.Resource, R1, new DateOnly(2027, 2, 1), new DateOnly(2033, 12, 31)), erased);
        var lines = Lines(kernel);
        Assert.Equal(ErasedPersonalData.Placeholder, lines[0].PersonText?.Text);
        Assert.Equal("2026-11-02 Analüütik: Requirements workshop", SalesLineText.Display(lines[0].Description, lines[0].PersonText));
        Assert.Equal("2026-11-03 Jaan Tamm: Checkout page", SalesLineText.Display(lines[2].Description, lines[2].PersonText));
        Assert.Equal("2026-11-04 Jaan Tamm: Checkout page", SalesLineText.Display(lines[3].Description, lines[3].PersonText));

        var view = await InvoiceLinePersonSettingsTests.View<SalesInvoiceView>(kernel, SalesReadNames.Invoice, "SI-1");
        Assert.Equal(
            new[] { "2026-11-02 Analüütik: Requirements workshop", "2026-11-02 Taxi to client", "2026-11-03 Jaan Tamm: Checkout page", "2026-11-04 Jaan Tamm: Checkout page" },
            view.Lines.Select(l => l.Description));

        var restricted = await kernel.ExportPersonalDataAsync(TestContexts.Default.Tenant, [R1Subject], includeRestricted: true, Ct);
        Assert.Contains(
            restricted.Items,
            i => i.Contract == "sales.invoice-posted"
                && i.Member.EndsWith("personText.text", StringComparison.Ordinal)
                && i.Value == "2026-11-02 Mari Maasikas: Requirements workshop"
                && i.Restricted);
        var ordinary = await kernel.ExportPersonalDataAsync(TestContexts.Default.Tenant, [R1Subject], includeRestricted: false, Ct);
        Assert.DoesNotContain(ordinary.Items, i => i.Value.Contains("Mari Maasikas", StringComparison.Ordinal));
    }

    [Fact]
    public void IL22_a_credit_memo_copies_the_person_texts_and_the_entries_can_be_billed_again_by_the_setting_then()
    {
        // [SCENARIO] IL22
        var clock = new IlClock(Start);
        var kernel = Erasable(clock, AllModules(), InvoiceLinePerson.Name);
        Run(kernel, InvoiceWeb1(), Ann);

        var credit = Bill(kernel, new PostSalesCreditMemo(Id(), "SI-1", Nov30, Reason: "wrong rates"), TestContexts.Default);

        var memo = Assert.Single(Events<SalesCreditMemoPosted>(credit));
        Assert.Equal(("SC-1", "SI-1"), (memo.No, memo.InvoiceNo));
        Assert.Equal(NameColumn, Texts(memo.Lines));
        AssertSubjects(memo.Lines, NameSubjects);
        Assert.Equal(
            Json(new ProjectInvoiceCredited(Web1, "SI-1", "SC-1", Nov30, 1529.65m, [E1, X1, E2, E3], [])),
            Json(Assert.Single(Events<ProjectInvoiceCredited>(credit))));

        Given(kernel, Ann, Settings(InvoiceLinePerson.Role));
        var again = Bill(kernel, InvoiceWeb1());

        Assert.Equal("SI-2", Invoice(again).No);
        Assert.Equal(RoleColumn, Texts(Invoice(again).Lines));
    }

    [Fact]
    public void IL22b_a_credit_memo_after_the_erasure_drops_the_erased_subjects_person_text_only()
    {
        // [SCENARIO] IL22b
        var (kernel, _, _) = Il21();

        var credit = Bill(kernel, new PostSalesCreditMemo(Id(), "SI-1", Nov30, Reason: "wrong rates"), TestContexts.Default);

        Assert.DoesNotContain(credit.Errors, e => e.Code == PersonalDataErrorCodes.SubjectErased);
        var memo = Assert.Single(Events<SalesCreditMemoPosted>(credit));
        Assert.Equal(("2026-11-02 Analüütik: Requirements workshop", (LinePersonText?)null), (memo.Lines[0].Description, memo.Lines[0].PersonText));
        Assert.Null(memo.Lines[1].PersonText);
        Assert.Equal(new LinePersonText(ProjectReadNames.Resource, R2, "2026-11-03 Jaan Tamm: Checkout page"), memo.Lines[2].PersonText);
        Assert.Equal(new LinePersonText(ProjectReadNames.Resource, R2, "2026-11-04 Jaan Tamm: Checkout page"), memo.Lines[3].PersonText);
        Assert.Equal(1529.65m, memo.Net);
    }

    [Fact]
    public void IL22b_a_project_invoice_is_credited_whole_so_the_dropped_person_text_covers_every_copied_line()
    {
        // Decision 9 (M2) with services: a project invoice cannot be credited in part (project.partial-credit-not-allowed),
        // so the credit memo of SI-1 is always whole and drops R1's person text on its line.
        var (kernel, _, _) = Il21();

        var partial = kernel.Execute(TestContexts.Default, CommandPlan.Of(new PostSalesCreditMemo(Id(), "SI-1", Nov30, Reason: "one hour too many", Lines: [new SalesCreditMemoLine(1, 1m)])));
        Assert.False(partial.Committed);
        Assert.Contains(partial.Errors, e => e.Code == "project.partial-credit-not-allowed");

        var credit = Bill(kernel, new PostSalesCreditMemo(Id(), "SI-1", Nov30, Reason: "wrong rates"), TestContexts.Default);

        var lines = Assert.Single(Events<SalesCreditMemoPosted>(credit)).Lines;
        Assert.Equal(4, lines.Count);
        Assert.Equal(("2026-11-02 Analüütik: Requirements workshop", (LinePersonText?)null), (lines[0].Description, lines[0].PersonText));
        Assert.DoesNotContain(lines, l => l.PersonText?.SubjectId == R1);
    }

    [Fact]
    public void IL22c_a_standalone_credit_memo_with_an_erased_subjects_person_text_is_refused_not_dropped()
    {
        // [SCENARIO] IL22c
        var (kernel, _, _) = Il21();
        PostStandaloneSalesCreditMemo Memo(LinePersonText? p) => new(
            Id(), CustomerC, Nov30, "OLD-7",
            [new SalesLine("2026-10-01 Analüütik: Workshop", 2m, 80.00m, EstonianPostingGroups.Services, EstonianTaxCategories.Standard, PersonText: p)],
            Reason: "wrong rate");
        var before = Everything(kernel);

        var refused = kernel.Execute(TestContexts.Default, CommandPlan.Of(Memo(new LinePersonText(ProjectReadNames.Resource, R1, "2026-10-01 Mari Maasikas: Workshop"))));

        Assert.False(refused.Committed);
        Assert.Contains(refused.Errors, e => e.Code == PersonalDataErrorCodes.SubjectErased);
        Assert.Equal(before, Everything(kernel));

        var posted = Bill(kernel, Memo(null), TestContexts.Default);
        Assert.Null(Assert.Single(Assert.Single(Events<SalesCreditMemoPosted>(posted)).Lines).PersonText);
    }
}
