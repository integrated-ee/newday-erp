using System.Text.Json;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using NewDay.Modules.Sales;
using static NewDay.Modules.Documents.Tests.AsPostedTestData;
using static NewDay.Modules.Documents.Tests.DocumentsTestData;

namespace NewDay.Modules.Documents.Tests;

/// <summary>
/// Spec <c>docs/specs/documents-as-posted.md</c> DP1–DP13 (#262): posting a sales invoice or credit memo records,
/// in the posting's own decision, what the document prints about the seller and its tax categories
/// (<c>documents.document-issued</c>); the model is built from that snapshot, never from the profile or the
/// categories as they are when the document is rendered.
/// </summary>
public sealed class AsPostedSnapshotTests
{
    // --- DP1, DP2: the snapshot is part of the posting; nothing is rendered ------------------------------

    [Fact]
    public void DP1_posting_an_invoice_records_the_seller_and_the_tax_texts_as_of_posting()
    {
        // [SCENARIO] DP1: the posting's decision carries documents.document-issued on documents.issued/{company}:sales-invoice:SI-1
        // with the company's name and registry code, every printed field of profile version 1 and STANDARD's texts.
        var result = WithCompany().When(V1Invoice());

        Assert.True(result.Executed.Committed, Json(result.Executed.Errors));
        var (stream, issued) = IssuedIn(result.Executed, DocumentTypes.SalesInvoice, "SI-1");
        Assert.Equal(IssuedStream(DocumentTypes.SalesInvoice, "SI-1"), stream);
        var expected = new DocumentIssued(
            DocumentTypes.SalesInvoice,
            "SI-1",
            Seller1(CompanyVersion(result.Kernel)),
            [new TaxCategoryText(EstonianTaxCategories.Standard, StandardName, null, CategoryVersion(result.Kernel, EstonianTaxCategories.Standard))]);
        Assert.Equal(Json(expected), Json(issued));
    }

    [Fact]
    public void DP2_the_posting_renders_nothing_its_only_documents_event_is_the_issue_snapshot()
    {
        // [SCENARIO] DP2 (amends D19): no rendered event, no attachment, no render state; the snapshot is the only documents.* event.
        var result = WithCompany().When(V1Invoice());

        var documentsEvents = result.Executed.Events.Where(e => e.Stream.Category.StartsWith("documents.", StringComparison.Ordinal)).ToArray();
        Assert.IsType<DocumentIssued>(Assert.Single(documentsEvents).Event);
        Assert.DoesNotContain(result.Executed.Events, e => e.Event is DocumentRendered or AttachmentAdded or DocumentRenderRequested);
        Assert.Null(result.Kernel.State<DocumentRenderState>(DocumentStreams.Document(Company, DocumentTypes.SalesInvoice, "SI-1")));
    }

    // --- DP3: simulate ------------------------------------------------------------------------------------

    [Fact]
    public void DP3_simulating_the_posting_shows_the_same_snapshot_and_writes_nothing()
    {
        // [SCENARIO] DP3: simulate runs the same contributor; the simulated snapshot equals the committed one.
        var result = WithCompany().When(V1Invoice());

        Assert.False(result.Simulated.Committed);
        var simulated = IssuedIn(result.Simulated, DocumentTypes.SalesInvoice, "SI-1");
        var executed = IssuedIn(result.Executed, DocumentTypes.SalesInvoice, "SI-1");
        Assert.Equal(executed.Stream, simulated.Stream);
        Assert.Equal(Json(executed.Issued), Json(simulated.Issued));

        var kernel = NewKernel();
        var dry = kernel.Simulate(TestContexts.Default, CommandPlan.Of(V1Invoice()));
        Assert.True(dry.Succeeded, Json(dry.Errors));
        Assert.Single(dry.Events, e => e.Event is DocumentIssued);
        Assert.DoesNotContain(kernel.Log, e => e.Event is DocumentIssued);
        Assert.DoesNotContain(kernel.Log, e => e.Stream.Category == "documents.issued");
    }

    // --- DP4, DP5: which texts ---------------------------------------------------------------------------

    [Fact]
    public void DP4_each_distinct_tax_category_is_recorded_once_in_order_of_first_appearance_with_its_note()
    {
        // [SCENARIO] DP4: STANDARD, EU-SERVICES, STANDARD lines: two texts, in the order of the posted tax lines; EU-SERVICES with its note.
        var kernel = NewKernel(null, new PostSalesInvoice(Id(), CustomerC, Nov5, [Line(1m, 10m, "A"), Line(1m, 20m, "B", EstonianTaxCategories.EuServices), Line(1m, 30m, "C")]));
        var posted = kernel.State<SalesInvoiceState>(SalesStreams.Invoice(Company, "SI-1"))!.Invoice;

        var issued = IssuedOf(kernel, DocumentTypes.SalesInvoice, "SI-1");

        var order = posted.TaxLines.Select(t => t.Category).Distinct(StringComparer.Ordinal).ToArray();
        Assert.Equal([EstonianTaxCategories.EuServices, EstonianTaxCategories.Standard], order.Order(StringComparer.Ordinal).ToArray());
        Assert.Equal(order, issued.TaxCategories.Select(t => t.Code).ToArray());
        var eu = Assert.Single(issued.TaxCategories, t => t.Code == EstonianTaxCategories.EuServices);
        var euState = kernel.State<TaxCategoryState>(FinanceStreams.TaxCategory(Company, EstonianTaxCategories.EuServices))!;
        Assert.Equal(new TaxCategoryText(EstonianTaxCategories.EuServices, euState.Name, EuServicesNote, euState.Version), eu);
        Assert.Equal(new TaxCategoryText(EstonianTaxCategories.Standard, StandardName, null, CategoryVersion(kernel, EstonianTaxCategories.Standard)), Assert.Single(issued.TaxCategories, t => t.Code == EstonianTaxCategories.Standard));
    }

    [Fact]
    public void DP5_without_a_profile_the_seller_is_the_company_name_and_registry_code_with_no_profile_version()
    {
        // [SCENARIO] DP5: nulls (never empty text), no bank accounts, profile version null.
        var kernel = new InMemoryKernel(ModuleCatalog.Build(AllModules()));
        Given(kernel, NewCompany(), ApplyPack(), NewCustomer(), V1Invoice());

        var issued = IssuedOf(kernel, DocumentTypes.SalesInvoice, "SI-1");

        Assert.Equal(
            Json(new SellerSnapshot(CompanyName, CompanyRegNo, null, null, null, null, null, [], CompanyVersion(kernel), null)),
            Json(issued.Seller));
    }

    // --- DP6, DP7, DP8: which version, recorded reads, retries -----------------------------------------------

    [Fact]
    public void DP6_a_profile_change_earlier_in_the_same_plan_is_what_the_invoice_names()
    {
        // [SCENARIO] DP6: the snapshot is read inside the plan, after the plan's own change.
        var result = WithCompany().As(TestContexts.SignedInNow).When(CompanyMoves(), V1Invoice()); // the move changes VAT and IBAN: step-up (#282 SM8a)

        var (_, issued) = IssuedIn(result.Executed, DocumentTypes.SalesInvoice, "SI-1");
        Assert.Equal(Json(Seller2(CompanyVersion(result.Kernel))), Json(issued.Seller));
    }

    [Fact]
    public void DP6_a_profile_change_later_in_the_same_plan_is_not_what_the_invoice_names()
    {
        var result = WithCompany().As(TestContexts.SignedInNow).When(V1Invoice(), CompanyMoves()); // step-up (#282 SM8a)

        var (_, issued) = IssuedIn(result.Executed, DocumentTypes.SalesInvoice, "SI-1");
        Assert.Equal(Json(Seller1(CompanyVersion(result.Kernel))), Json(issued.Seller));
    }

    [Fact]
    public void DP7_each_postings_plan_recorded_a_read_of_the_profile_at_its_snapshots_version()
    {
        // [SCENARIO] DP7: the snapshot is a recorded read (K7): a profile change between phase 1 and phase 2 reruns
        // the posting. The sales handler never reads the profile, so this read can only come from the snapshot.
        var kernel = NewKernel();
        var first = V1Invoice();
        var second = V1Invoice();

        Given(kernel, first, CompanyMoves(), second);

        AssertProfileReadAt(kernel, first.CommandId, "SI-1", 1);
        AssertProfileReadAt(kernel, second.CommandId, "SI-2", 2);
    }

    [Fact]
    public void DP8_a_retry_after_the_company_moved_returns_the_original_snapshot_and_writes_nothing()
    {
        // [SCENARIO] DP8 (K2): the same command id again is a duplicate with the stored result.
        var kernel = NewKernel();
        var invoice = V1Invoice();
        Given(kernel, invoice, CompanyMoves());
        var logged = kernel.Log.Count;

        var retry = kernel.Execute(TestContexts.Default, CommandPlan.Of(invoice));

        Assert.True(retry.Duplicate);
        var (_, issued) = IssuedIn(retry, DocumentTypes.SalesInvoice, "SI-1");
        Assert.Equal(Json(Seller1(CompanyVersion(kernel))), Json(issued.Seller));
        Assert.Equal(logged, kernel.Log.Count);
    }

    // --- DP9: the credit memo ----------------------------------------------------------------------------------

    [Fact]
    public void DP9_a_credit_memo_records_the_seller_and_tax_texts_at_its_own_posting()
    {
        // [SCENARIO] DP9: SI-1 posted on profile version 1; the company moves and STANDARD is renamed; SC-1 is its own
        // document, issued now: version 2's seller and the new name. (Its buyer stays SI-1's party snapshot, #247.)
        var kernel = NewKernel(null, V1Invoice(), CompanyMoves(), RenameStandard());

        var result = Run(kernel, CreditMemo("SI-1", Nov6));

        Assert.True(result.Committed, Json(result.Errors));
        var (stream, issued) = IssuedIn(result, DocumentTypes.SalesCreditMemo, "SC-1");
        Assert.Equal(IssuedStream(DocumentTypes.SalesCreditMemo, "SC-1"), stream);
        Assert.Equal(
            Json(new DocumentIssued(
                DocumentTypes.SalesCreditMemo,
                "SC-1",
                Seller2(CompanyVersion(kernel)),
                [new TaxCategoryText(EstonianTaxCategories.Standard, RenamedStandard, null, CategoryVersion(kernel, EstonianTaxCategories.Standard))])),
            Json(issued));
        Assert.Equal(Json(Seller1(CompanyVersion(kernel))), Json(IssuedOf(kernel, DocumentTypes.SalesInvoice, "SI-1").Seller));
    }

    // --- DP10: replay and stored JSON ------------------------------------------------------------------------------

    [Fact]
    public void DP10_replaying_the_log_also_through_stored_json_rebuilds_identical_state_and_keeps_the_snapshot()
    {
        // [SCENARIO] DP10: the snapshot is an event of the log like any other: replaying the kernel rebuilds identical
        // state, and folding the event streams again from their stored JSON gives the same snapshot and document
        // states; SI-1's snapshot still names profile version 1.
        var kernel = NewKernel(null, V1Invoice(), CompanyMoves(), RenameStandard(), CreditMemo("SI-1", Nov6), V1Invoice());
        Assert.Equal(typeof(DocumentIssued), kernel.Catalog.EventType("documents.document-issued"));

        ReplayAssert.RebuildsIdenticalState(kernel);

        var fromJson = new InMemoryKernel(kernel.Catalog);
        foreach (var recorded in kernel.Log)
        {
            var type = kernel.Catalog.EventType(recorded.ContractName)!;
            fromJson.Seed(recorded.Stream, (Event)JsonSerializer.Deserialize(KernelJson.Serialize(recorded.Event), type, KernelJson.Options)!);
        }

        Assert.Equal(Json(States(kernel)), Json(States(fromJson)));
        Assert.Equal(Json(Seller1(CompanyVersion(kernel))), Json(IssuedOf(fromJson, DocumentTypes.SalesInvoice, "SI-1").Seller));
        Assert.Equal(StandardName, Assert.Single(IssuedOf(fromJson, DocumentTypes.SalesInvoice, "SI-1").TaxCategories).Name);
        Assert.Equal(RenamedStandard, Assert.Single(IssuedOf(fromJson, DocumentTypes.SalesInvoice, "SI-2").TaxCategories).Name);
        Assert.True(States(kernel).Any(s => s.Stream.StartsWith("documents.issued/", StringComparison.Ordinal)), "The issue snapshots must have state (a projection) like every stream.");
    }

    // --- DP11-DP13: the model from the snapshot ------------------------------------------------------------------

    [Fact]
    public void DP11_the_invoice_model_built_from_the_snapshot_is_the_D10_model_after_the_company_moved_and_standard_was_renamed()
    {
        // [SCENARIO] DP11: the seller and the tax category name are what SI-1 was issued with, whatever the profile and
        // the categories are now.
        var kernel = NewKernel(null, V1Invoice(), CompanyMoves(), RenameStandard());
        var posted = kernel.State<SalesInvoiceState>(SalesStreams.Invoice(Company, "SI-1"))!.Invoice;

        var model = SalesDocumentModels.Invoice(
            posted,
            IssuedOf(kernel, DocumentTypes.SalesInvoice, "SI-1"),
            kernel.State<CompanyState>(FinanceStreams.Company(Company))!,
            PaymentReferenceOf(kernel, "SI-1"));

        Assert.Equal(Json(V1Model()), Json(model));
    }

    [Fact]
    public void DP12_the_credit_memo_model_built_from_the_snapshot_is_the_D12_model_after_the_changes()
    {
        // [SCENARIO] DP12: SC-1 posted before the changes keeps its seller and texts.
        var kernel = NewKernel(null, V1Invoice(), CreditMemo("SI-1", Nov6), CompanyMoves(), RenameStandard());
        var memo = kernel.State<SalesCreditMemoState>(SalesStreams.CreditMemo(Company, "SC-1"))!.CreditMemo;
        var invoice = kernel.State<SalesInvoiceState>(SalesStreams.Invoice(Company, "SI-1"))!.Invoice;

        var model = SalesDocumentModels.CreditMemo(
            memo,
            invoice,
            IssuedOf(kernel, DocumentTypes.SalesCreditMemo, "SC-1"),
            kernel.State<CompanyState>(FinanceStreams.Company(Company))!);

        Assert.Equal(Json(V1CreditMemoModel()), Json(model));
    }

    [Fact]
    public void DP13_a_category_missing_from_the_snapshot_shows_its_code_as_its_name_and_no_note()
    {
        // [SCENARIO] DP13: as D13 for a lookup without the category; the builder never falls back to today's category.
        var kernel = NewKernel(null, new PostSalesInvoice(Id(), CustomerC, Nov5, [Line(1m, 10m, "A", EstonianTaxCategories.EuServices), Line(1m, 20m, "B")]));
        var posted = kernel.State<SalesInvoiceState>(SalesStreams.Invoice(Company, "SI-1"))!.Invoice;
        var issued = IssuedOf(kernel, DocumentTypes.SalesInvoice, "SI-1");
        var withoutEu = issued with { TaxCategories = [.. issued.TaxCategories.Where(t => t.Code != EstonianTaxCategories.EuServices)] };

        var model = SalesDocumentModels.Invoice(posted, withoutEu, kernel.State<CompanyState>(FinanceStreams.Company(Company))!, null);

        var eu = Assert.Single(model.TaxLines, t => t.Category == EstonianTaxCategories.EuServices);
        Assert.Equal((EstonianTaxCategories.EuServices, (string?)null), (eu.CategoryName, eu.Note));
        Assert.DoesNotContain(EuServicesNote, model.Notes);
        Assert.Equal(StandardName, Assert.Single(model.TaxLines, t => t.Category == EstonianTaxCategories.Standard).CategoryName);
    }

    // --- helpers ------------------------------------------------------------------------------------------------------

    private static void AssertProfileReadAt(InMemoryKernel kernel, Guid postingCommandId, string documentNo, long version)
    {
        Assert.Equal(version, IssuedOf(kernel, DocumentTypes.SalesInvoice, documentNo).Seller.ProfileVersion);
        var posting = Assert.Single(kernel.Audit, a => a.CommandId == postingCommandId);
        var reads = kernel.Audit.Where(a => a.PlanId == posting.PlanId).SelectMany(a => a.Reads).ToArray();
        // #282: the seller's other fields come from the finance company details record, read at the snapshot's version.
        var details = FinanceStreams.CompanyDetails(Company);
        Assert.Contains(reads, r => r.Stream == details && r.Kind == AuditReadKind.Version && r.Version == version);
    }

    private sealed record StreamState(string Stream, long Version, object? State);

    /// <summary>
    /// The state of the event streams the snapshot touches: the issue snapshots and the posted documents. Master data
    /// (the profile, tax categories) are record versions, not log events, so a kernel seeded from the log alone has none.
    /// </summary>
    private static StreamState[] States(InMemoryKernel kernel) =>
        [.. kernel.Streams()
            .Where(s => s.Key.Category is "documents.issued" or SalesStreams.InvoiceCategory or SalesStreams.CreditMemoCategory)
            .OrderBy(s => s.Key.ToString(), StringComparer.Ordinal)
            .Select(s => new StreamState(s.Key.ToString(), s.Value.Version, s.Value.State))];
}
